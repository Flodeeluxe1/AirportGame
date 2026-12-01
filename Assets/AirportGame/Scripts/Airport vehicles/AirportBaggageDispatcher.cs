using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
public class AirportBaggageDispatcher : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    public static AirportBaggageDispatcher Instance { get; private set; }

    public enum RequestStatus
    {
        Queued,
        Assigned,
        AtPickup,
        Completed,
        Cancelled
    }

    private enum RequestType
    {
        Incoming,
        Outgoing
    }

    private sealed class BaggageRequest
    {
        public string RequestKey;
        public string OperationId;
        public RequestType Type;
        public AircraftTurnaroundController Aircraft;
        public AircraftFlightIdentity FlightIdentity;
        public AircraftGate ActualGate;
        public int RequestedPackageCount;
        public RequestStatus Status;
        public AirportCargoVehicleController AssignedVehicle;
    }

    [Header("Runtime Status")]
    [SerializeField] private int queuedRequestCount;
    [SerializeField] private int activeRequestCount;
    [SerializeField] private string dispatcherStatus = "Initializing";

    private readonly Queue<BaggageRequest> requestQueue =
        new Queue<BaggageRequest>();

    private readonly Dictionary<string, BaggageRequest> requestsByRequestKey =
        new Dictionary<string, BaggageRequest>();

    private readonly HashSet<AirportCargoVehicleController> availableVehicles =
        new HashSet<AirportCargoVehicleController>();

    private readonly HashSet<AirportCargoVehicleController> skippedVehicles =
        new HashSet<AirportCargoVehicleController>();

    private int nextRequestSequence;

    public int QueuedRequestCount => queuedRequestCount;
    public int ActiveRequestCount => activeRequestCount;
    public string DispatcherStatus => dispatcherStatus;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            LogError(
                $"{name}: Another AirportBaggageDispatcher already exists. " +
                "Only one dispatcher is allowed.",
                this
            );

            enabled = false;
            return;
        }

        Instance = this;
        dispatcherStatus = "Ready";
        Log($"{name}: Baggage dispatcher initialized.", this);
    }

    private void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
    }

    public void RegisterVehicle(AirportCargoVehicleController vehicle)
    {
        if (vehicle == null)
            return;

        availableVehicles.Add(vehicle);
        Log($"{name}: Registered cargo vehicle '{vehicle.name}'.", this);

        EnsureRequestsForActiveOperations();
        ProcessQueue();
    }

    public void UnregisterVehicle(AirportCargoVehicleController vehicle)
    {
        if (vehicle == null)
            return;

        availableVehicles.Remove(vehicle);
    }

    public bool RequestBaggageService(
        AircraftTurnaroundController aircraft,
        AircraftGate actualGate)
    {
        if (!TryValidateAircraftRequest(aircraft, actualGate, out AircraftFlightIdentity identity))
            return false;

        AircraftLoadingManifest manifest = aircraft.LoadingManifest;

        if (manifest == null || !manifest.IsInitialized ||
            !manifest.HasIncomingBaggageRemaining)
        {
            return false;
        }

        EnsureIncomingRequests(aircraft, identity, actualGate);
        ProcessQueue();
        RefreshRuntimeStatus();
        return HasActiveRequests(identity.OperationId, RequestType.Incoming);
    }

    public bool RequestOutgoingBaggageService(
        AircraftTurnaroundController aircraft,
        AircraftGate actualGate)
    {
        if (!TryValidateAircraftRequest(aircraft, actualGate, out AircraftFlightIdentity identity))
            return false;

        AircraftLoadingManifest manifest = aircraft.LoadingManifest;

        if (manifest == null || !manifest.IsInitialized ||
            !manifest.HasOutgoingBaggageRemaining)
        {
            return false;
        }

        // The last incoming tug calls CompleteIncomingBaggageTransfer before
        // its delivery callback. Defer outgoing dispatch until that assignment
        // has been released, allowing that same tug to take outgoing cargo
        // directly from the cargo zone.
        if (manifest.HasIncomingBaggageRemaining ||
            HasActiveRequests(identity.OperationId, RequestType.Incoming))
        {
            Log(
                $"{name}: Deferring outgoing baggage for {identity.OperationId} " +
                "until all incoming tug assignments have completed.",
                aircraft
            );
            return true;
        }

        EnsureOutgoingRequests(aircraft, identity, actualGate);
        ProcessQueue();
        RefreshRuntimeStatus();
        return HasActiveRequests(identity.OperationId, RequestType.Outgoing);
    }

    private bool TryValidateAircraftRequest(
        AircraftTurnaroundController aircraft,
        AircraftGate actualGate,
        out AircraftFlightIdentity identity)
    {
        identity = null;

        if (aircraft == null || actualGate == null ||
            !aircraft.TurnaroundStarted)
        {
            return false;
        }

        identity = aircraft.GetComponent<AircraftFlightIdentity>();

        if (identity == null ||
            !identity.IsInitialized ||
            !identity.HasActualGate ||
            identity.ActualGateStableId != actualGate.StableId)
        {
            LogWarning(
                $"{name}: The aircraft's actual gate assignment is invalid.",
                aircraft
            );
            identity = null;
            return false;
        }

        return true;
    }

    private string CreateRequestKey(string operationId, RequestType type)
    {
        string typeCode = type == RequestType.Incoming ? "IN" : "OUT";
        nextRequestSequence++;
        return $"{operationId}:{typeCode}:{nextRequestSequence}";
    }

    private void QueueRequest(
        AircraftTurnaroundController aircraft,
        AircraftFlightIdentity identity,
        AircraftGate actualGate,
        RequestType type,
        int packageCount)
    {
        if (aircraft == null || identity == null || actualGate == null ||
            packageCount <= 0)
        {
            return;
        }

        string requestKey = CreateRequestKey(identity.OperationId, type);
        BaggageRequest request = new BaggageRequest
        {
            RequestKey = requestKey,
            OperationId = identity.OperationId,
            Type = type,
            Aircraft = aircraft,
            FlightIdentity = identity,
            ActualGate = actualGate,
            RequestedPackageCount = packageCount,
            Status = RequestStatus.Queued
        };

        requestsByRequestKey.Add(requestKey, request);
        requestQueue.Enqueue(request);

        Log(
            $"{name}: Queued {type} baggage trip {requestKey} for " +
            $"{identity.FlightNumber}. Packages: {packageCount}.",
            aircraft
        );
    }

    private void EnsureIncomingRequests(
        AircraftTurnaroundController aircraft,
        AircraftFlightIdentity identity,
        AircraftGate actualGate)
    {
        if (aircraft == null || identity == null || actualGate == null)
            return;

        AircraftLoadingManifest manifest = aircraft.LoadingManifest;

        if (manifest == null || !manifest.IsInitialized ||
            !manifest.HasIncomingBaggageRemaining)
        {
            return;
        }

        int outstanding = GetOutstandingRequestedCount(
            identity.OperationId,
            RequestType.Incoming
        );

        int unassignedPackages =
            Mathf.Max(0, manifest.RemainingIncomingBaggage - outstanding);

        if (unassignedPackages <= 0)
            return;

        // Queue one capacity-sized trip at a time. ProcessQueue assigns it,
        // then creates the next trip using the remaining vehicles' actual
        // trailer capacity. This avoids underusing a larger tug when capacities differ.
        const int requestSlots = 1;
        int capacity = GetLargestAvailableVehicleCapacity();

        // With no currently free tug, leave one capacity-neutral request
        // waiting. It is clamped to the actual tug capacity when assigned.
        if (capacity <= 0)
            capacity = unassignedPackages;

        int requestsCreated = 0;

        while (unassignedPackages > 0 && requestsCreated < requestSlots)
        {
            int requestedCount = Mathf.Min(unassignedPackages, capacity);

            QueueRequest(
                aircraft,
                identity,
                actualGate,
                RequestType.Incoming,
                requestedCount
            );

            unassignedPackages -= requestedCount;
            requestsCreated++;
        }
    }

    private void EnsureOutgoingRequests(
        AircraftTurnaroundController aircraft,
        AircraftFlightIdentity identity,
        AircraftGate actualGate)
    {
        if (aircraft == null || identity == null || actualGate == null)
            return;

        AircraftLoadingManifest manifest = aircraft.LoadingManifest;

        if (manifest == null || !manifest.IsInitialized ||
            !manifest.HasOutgoingBaggageRemaining ||
            manifest.HasIncomingBaggageRemaining ||
            HasActiveRequests(identity.OperationId, RequestType.Incoming))
        {
            return;
        }

        int outstanding = GetOutstandingRequestedCount(
            identity.OperationId,
            RequestType.Outgoing
        );

        int unassignedPackages =
            Mathf.Max(0, manifest.RemainingOutgoingBaggage - outstanding);

        if (unassignedPackages <= 0)
            return;

        // Queue one capacity-sized trip at a time. ProcessQueue assigns it,
        // then creates the next trip using the remaining vehicles' actual
        // trailer capacity. This avoids underusing a larger tug when capacities differ.
        const int requestSlots = 1;
        int capacity = GetLargestAvailableVehicleCapacity();

        if (capacity <= 0)
            capacity = unassignedPackages;

        int requestsCreated = 0;

        while (unassignedPackages > 0 && requestsCreated < requestSlots)
        {
            int requestedCount = Mathf.Min(unassignedPackages, capacity);

            QueueRequest(
                aircraft,
                identity,
                actualGate,
                RequestType.Outgoing,
                requestedCount
            );

            unassignedPackages -= requestedCount;
            requestsCreated++;
        }
    }

    private int GetLargestAvailableVehicleCapacity()
    {
        int maximumCapacity = 0;

        foreach (AirportCargoVehicleController vehicle in availableVehicles)
        {
            if (vehicle == null)
                continue;

            AirportCargoVehicleDispatcherRegistration registration =
                vehicle.GetComponent<AirportCargoVehicleDispatcherRegistration>();

            int dispatchCapacity = registration != null
                ? registration.AvailableCargoCapacityForDispatch
                : vehicle.AvailableCargoCapacity;

            maximumCapacity = Mathf.Max(
                maximumCapacity,
                dispatchCapacity
            );
        }

        return maximumCapacity;
    }

    private int GetOutstandingRequestedCount(
        string operationId,
        RequestType type)
    {
        int count = 0;

        foreach (BaggageRequest request in requestsByRequestKey.Values)
        {
            if (request == null ||
                request.OperationId != operationId ||
                request.Type != type ||
                (request.Status != RequestStatus.Queued &&
                 request.Status != RequestStatus.Assigned &&
                 request.Status != RequestStatus.AtPickup))
            {
                continue;
            }

            count += Mathf.Max(0, request.RequestedPackageCount);
        }

        return count;
    }

    private bool HasActiveRequests(string operationId, RequestType type)
    {
        foreach (BaggageRequest request in requestsByRequestKey.Values)
        {
            if (request != null &&
                request.OperationId == operationId &&
                request.Type == type &&
                (request.Status == RequestStatus.Queued ||
                 request.Status == RequestStatus.Assigned ||
                 request.Status == RequestStatus.AtPickup))
            {
                return true;
            }
        }

        return false;
    }

    private void EnsureRequestsForActiveOperations()
    {
        HashSet<string> incomingOperations = new HashSet<string>();
        HashSet<string> outgoingOperations = new HashSet<string>();
        List<BaggageRequest> snapshot =
            new List<BaggageRequest>(requestsByRequestKey.Values);

        foreach (BaggageRequest request in snapshot)
        {
            if (request == null ||
                (request.Status != RequestStatus.Queued &&
                 request.Status != RequestStatus.Assigned &&
                 request.Status != RequestStatus.AtPickup) ||
                request.Aircraft == null ||
                request.FlightIdentity == null ||
                request.ActualGate == null)
            {
                continue;
            }

            if (request.Type == RequestType.Incoming)
            {
                if (incomingOperations.Add(request.OperationId))
                {
                    EnsureIncomingRequests(
                        request.Aircraft,
                        request.FlightIdentity,
                        request.ActualGate
                    );
                }
            }
            else if (outgoingOperations.Add(request.OperationId))
            {
                EnsureOutgoingRequests(
                    request.Aircraft,
                    request.FlightIdentity,
                    request.ActualGate
                );
            }
        }
    }

    public void NotifyVehicleArrivedAtPickup(
        AirportCargoVehicleController vehicle,
        string requestKey)
    {
        if (vehicle == null || string.IsNullOrWhiteSpace(requestKey))
            return;

        if (!requestsByRequestKey.TryGetValue(requestKey, out BaggageRequest request))
        {
            LogWarning(
                $"{name}: Arrival received for unknown request '{requestKey}'.",
                vehicle
            );
            return;
        }

        if (request.Status != RequestStatus.Assigned ||
            request.AssignedVehicle != vehicle)
        {
            LogWarning(
                $"{name}: Vehicle '{vehicle.name}' reported an arrival " +
                $"for an assignment it does not own: {requestKey}.",
                vehicle
            );
            return;
        }

        request.Status = RequestStatus.AtPickup;

        Log(
            $"{name}: Vehicle '{vehicle.name}' arrived at gate " +
            $"{request.ActualGate.StableId} for {request.Type} trip " +
            $"{request.OperationId}.",
            vehicle
        );

        bool jobStarted;

        if (request.Type == RequestType.Incoming)
        {
            AirportCargoIncomingBaggageJob incomingJob =
                vehicle.GetComponent<AirportCargoIncomingBaggageJob>();

            jobStarted = incomingJob != null &&
                incomingJob.BeginIncomingBaggageJob(
                    request.Aircraft,
                    request.OperationId,
                    Mathf.Min(
                        request.RequestedPackageCount,
                        vehicle.AvailableCargoCapacity
                    ),
                    request.RequestKey
                );
        }
        else
        {
            AirportCargoOutgoingBaggageJob outgoingJob =
                vehicle.GetComponent<AirportCargoOutgoingBaggageJob>();

            jobStarted = outgoingJob != null &&
                outgoingJob.BeginOutgoingBaggageJob(
                    request.Aircraft,
                    request.ActualGate,
                    request.OperationId,
                    null,
                    request.RequestKey
                );
        }

        if (!jobStarted)
        {
            NotifyAssignmentFailed(
                vehicle,
                requestKey,
                $"The {request.Type.ToString().ToLowerInvariant()} baggage job could not be started."
            );
        }

        RefreshRuntimeStatus();
    }

    public void NotifyIncomingPackagesReserved(
        AirportCargoVehicleController vehicle,
        string requestKey,
        int reservedCount)
    {
        if (!TryGetOwnedRequest(vehicle, requestKey, RequestType.Incoming, out BaggageRequest request))
            return;

        request.RequestedPackageCount = Mathf.Max(0, reservedCount);

        EnsureIncomingRequests(
            request.Aircraft,
            request.FlightIdentity,
            request.ActualGate
        );

        ProcessQueue();
        RefreshRuntimeStatus();
    }

    public void NotifyOutgoingPackagesReserved(
        AirportCargoVehicleController vehicle,
        string requestKey,
        int reservedCount)
    {
        if (!TryGetOwnedRequest(vehicle, requestKey, RequestType.Outgoing, out BaggageRequest request))
            return;

        request.RequestedPackageCount = Mathf.Max(0, reservedCount);

        EnsureOutgoingRequests(
            request.Aircraft,
            request.FlightIdentity,
            request.ActualGate
        );

        ProcessQueue();
        RefreshRuntimeStatus();
    }

    public void NotifyOutgoingPackageLoaded(
        AirportCargoVehicleController vehicle,
        string requestKey)
    {
        if (!TryGetOwnedRequest(vehicle, requestKey, RequestType.Outgoing, out BaggageRequest request))
            return;

        request.RequestedPackageCount =
            Mathf.Max(0, request.RequestedPackageCount - 1);

        RefreshRuntimeStatus();
    }

    private bool TryGetOwnedRequest(
        AirportCargoVehicleController vehicle,
        string requestKey,
        RequestType expectedType,
        out BaggageRequest request)
    {
        request = null;

        if (vehicle == null || string.IsNullOrWhiteSpace(requestKey) ||
            !requestsByRequestKey.TryGetValue(requestKey, out request))
        {
            return false;
        }

        return request.Type == expectedType &&
               request.AssignedVehicle == vehicle &&
               request.Status == RequestStatus.AtPickup;
    }

    public void NotifyAssignmentFailed(
        AirportCargoVehicleController vehicle,
        string requestKey,
        string reason)
    {
        if (vehicle == null || string.IsNullOrWhiteSpace(requestKey) ||
            !requestsByRequestKey.TryGetValue(requestKey, out BaggageRequest request))
        {
            return;
        }

        if ((request.Status != RequestStatus.Assigned &&
             request.Status != RequestStatus.AtPickup) ||
            request.AssignedVehicle != vehicle)
        {
            return;
        }

        request.Status = RequestStatus.Cancelled;
        request.AssignedVehicle = null;
        requestsByRequestKey.Remove(requestKey);
        availableVehicles.Add(vehicle);

        LogWarning(
            $"{name}: {request.Type} assignment failed for " +
            $"{request.OperationId}. Reason: {reason}",
            vehicle
        );

        ProcessQueue();
        vehicle.BeginReturnHomeIfIdle();
        RefreshRuntimeStatus();
    }

    public void NotifyRequestCompleted(
        AirportCargoVehicleController vehicle,
        string operationId)
    {
        string requestKey = FindActiveRequestKey(
            vehicle,
            operationId,
            RequestType.Incoming
        );

        if (!string.IsNullOrEmpty(requestKey))
            CompleteRequest(vehicle, requestKey, RequestType.Incoming);
    }

    public void NotifyIncomingRequestCompletedAtCargoZone(
        AirportCargoVehicleController vehicle,
        string operationId,
        CargoZone completedCargoZone,
        string requestKey)
    {
        if (vehicle == null || string.IsNullOrWhiteSpace(operationId) ||
            completedCargoZone == null ||
            string.IsNullOrWhiteSpace(requestKey) ||
            !requestsByRequestKey.TryGetValue(requestKey, out BaggageRequest incomingRequest))
        {
            LogWarning(
                $"{name}: Incoming completion could not be matched to an active tug assignment.",
                this
            );
            return;
        }

        if (incomingRequest.Status != RequestStatus.AtPickup ||
            incomingRequest.AssignedVehicle != vehicle ||
            incomingRequest.Type != RequestType.Incoming ||
            incomingRequest.OperationId != operationId)
        {
            LogWarning(
                $"{name}: Vehicle '{vehicle.name}' attempted to complete " +
                $"an incoming assignment it does not own: {requestKey}.",
                vehicle
            );
            return;
        }

        incomingRequest.Status = RequestStatus.Completed;
        incomingRequest.AssignedVehicle = null;
        requestsByRequestKey.Remove(requestKey);

        AircraftTurnaroundController aircraft = incomingRequest.Aircraft;
        AircraftFlightIdentity identity = incomingRequest.FlightIdentity;
        AircraftGate actualGate = incomingRequest.ActualGate;
        AircraftLoadingManifest manifest =
            aircraft != null ? aircraft.LoadingManifest : null;

        Log(
            $"{name}: Incoming trip {requestKey} delivered at " +
            $"'{completedCargoZone.name}'. Remaining on aircraft: " +
            $"{(manifest != null ? manifest.RemainingIncomingBaggage : 0)}.",
            vehicle
        );

        if (manifest == null || !manifest.IsInitialized)
        {
            availableVehicles.Add(vehicle);
            ProcessQueue();
            vehicle.BeginReturnHomeIfIdle();
            RefreshRuntimeStatus();
            return;
        }

        if (manifest.HasIncomingBaggageRemaining)
        {
            availableVehicles.Add(vehicle);

            EnsureIncomingRequests(aircraft, identity, actualGate);
            ProcessQueue();

            // If another tug already owns all remaining incoming packages,
            // this tug is finished for now and returns to its own lot.
            vehicle.BeginReturnHomeIfIdle();
            RefreshRuntimeStatus();
            return;
        }

        if (HasActiveRequests(operationId, RequestType.Incoming))
        {
            availableVehicles.Add(vehicle);
            ProcessQueue();
            vehicle.BeginReturnHomeIfIdle();
            RefreshRuntimeStatus();
            return;
        }

        if (!manifest.HasOutgoingBaggageRemaining)
        {
            availableVehicles.Add(vehicle);
            ProcessQueue();
            vehicle.BeginReturnHomeIfIdle();
            RefreshRuntimeStatus();
            return;
        }

        // Incoming is fully complete. The last tug is already at a cargo
        // zone, so give it the first outgoing load without returning to the
        // aircraft gate or going home.
        string outgoingKey = CreateRequestKey(operationId, RequestType.Outgoing);
        BaggageRequest outgoingRequest = new BaggageRequest
        {
            RequestKey = outgoingKey,
            OperationId = operationId,
            Type = RequestType.Outgoing,
            Aircraft = aircraft,
            FlightIdentity = identity,
            ActualGate = actualGate,
            RequestedPackageCount = Mathf.Min(
                vehicle.AvailableCargoCapacity,
                manifest.RemainingOutgoingBaggage
            ),
            Status = RequestStatus.AtPickup,
            AssignedVehicle = vehicle
        };

        requestsByRequestKey.Add(outgoingKey, outgoingRequest);

        AirportCargoOutgoingBaggageJob outgoingJob =
            vehicle.GetComponent<AirportCargoOutgoingBaggageJob>();

        if (outgoingJob == null ||
            !outgoingJob.BeginOutgoingBaggageJob(
                aircraft,
                actualGate,
                operationId,
                completedCargoZone,
                outgoingKey
            ))
        {
            if (requestsByRequestKey.ContainsKey(outgoingKey))
            {
                NotifyAssignmentFailed(
                    vehicle,
                    outgoingKey,
                    "The outgoing baggage job could not start at the incoming cargo zone."
                );
            }

            RefreshRuntimeStatus();
            return;
        }

        EnsureOutgoingRequests(aircraft, identity, actualGate);
        ProcessQueue();
        RefreshRuntimeStatus();
    }

    // Compatibility overload for any older caller that only has an operation ID.
    public void NotifyIncomingRequestCompletedAtCargoZone(
        AirportCargoVehicleController vehicle,
        string operationId,
        CargoZone completedCargoZone)
    {
        string requestKey = FindActiveRequestKey(
            vehicle,
            operationId,
            RequestType.Incoming
        );

        if (!string.IsNullOrEmpty(requestKey))
        {
            NotifyIncomingRequestCompletedAtCargoZone(
                vehicle,
                operationId,
                completedCargoZone,
                requestKey
            );
        }
    }

    public void NotifyOutgoingRequestCompleted(
        AirportCargoVehicleController vehicle,
        string operationId,
        string requestKey)
    {
        if (string.IsNullOrWhiteSpace(operationId) ||
            !requestsByRequestKey.TryGetValue(requestKey, out BaggageRequest request) ||
            request.OperationId != operationId)
        {
            return;
        }

        CompleteRequest(vehicle, requestKey, RequestType.Outgoing);
    }

    public void NotifyOutgoingRequestCompleted(
        AirportCargoVehicleController vehicle,
        string operationId)
    {
        string requestKey = FindActiveRequestKey(
            vehicle,
            operationId,
            RequestType.Outgoing
        );

        if (!string.IsNullOrEmpty(requestKey))
            CompleteRequest(vehicle, requestKey, RequestType.Outgoing);
    }

    public void NotifyOutgoingAssignmentFailed(
        AirportCargoVehicleController vehicle,
        string requestKey,
        string reason)
    {
        NotifyAssignmentFailed(vehicle, requestKey, reason);
    }

    private string FindActiveRequestKey(
        AirportCargoVehicleController vehicle,
        string operationId,
        RequestType type)
    {
        foreach (BaggageRequest request in requestsByRequestKey.Values)
        {
            if (request != null &&
                request.OperationId == operationId &&
                request.Type == type &&
                request.AssignedVehicle == vehicle &&
                (request.Status == RequestStatus.Assigned ||
                 request.Status == RequestStatus.AtPickup))
            {
                return request.RequestKey;
            }
        }

        return null;
    }

    private void CompleteRequest(
        AirportCargoVehicleController vehicle,
        string requestKey,
        RequestType expectedType)
    {
        if (vehicle == null || string.IsNullOrWhiteSpace(requestKey) ||
            !requestsByRequestKey.TryGetValue(requestKey, out BaggageRequest request))
        {
            return;
        }

        if (request.Status != RequestStatus.AtPickup ||
            request.AssignedVehicle != vehicle ||
            request.Type != expectedType)
        {
            LogWarning(
                $"{name}: Vehicle '{vehicle.name}' attempted to complete " +
                $"an assignment it does not own: {requestKey}.",
                vehicle
            );
            return;
        }

        request.Status = RequestStatus.Completed;
        request.AssignedVehicle = null;
        requestsByRequestKey.Remove(requestKey);
        availableVehicles.Add(vehicle);

        Log(
            $"{name}: {request.Type} trip completed for {request.OperationId}. " +
            $"Vehicle '{vehicle.name}' is available.",
            vehicle
        );

        AircraftLoadingManifest manifest =
            request.Aircraft != null ? request.Aircraft.LoadingManifest : null;

        if (request.Type == RequestType.Incoming &&
            manifest != null && manifest.IsInitialized &&
            manifest.HasIncomingBaggageRemaining)
        {
            EnsureIncomingRequests(
                request.Aircraft,
                request.FlightIdentity,
                request.ActualGate
            );
        }
        else if (request.Type == RequestType.Outgoing &&
                 manifest != null && manifest.IsInitialized &&
                 manifest.HasOutgoingBaggageRemaining)
        {
            EnsureOutgoingRequests(
                request.Aircraft,
                request.FlightIdentity,
                request.ActualGate
            );
        }

        ProcessQueue();
        vehicle.BeginReturnHomeIfIdle();
        RefreshRuntimeStatus();
    }

    private void ProcessQueue()
    {
        availableVehicles.RemoveWhere(vehicle => vehicle == null);
        skippedVehicles.Clear();

        while (requestQueue.Count > 0)
        {
            AirportCargoVehicleController vehicle = FindAvailableVehicle();

            if (vehicle == null)
                break;

            BaggageRequest request = requestQueue.Dequeue();

            if (request == null || request.Status != RequestStatus.Queued)
                continue;

            if (request.Aircraft == null ||
                request.FlightIdentity == null ||
                request.ActualGate == null)
            {
                request.Status = RequestStatus.Cancelled;
                requestsByRequestKey.Remove(request.RequestKey);
                continue;
            }

            AirportCargoVehicleDispatcherRegistration registration =
                vehicle.GetComponent<AirportCargoVehicleDispatcherRegistration>();

            if (registration == null)
            {
                request.Status = RequestStatus.Cancelled;
                requestsByRequestKey.Remove(request.RequestKey);
                skippedVehicles.Add(vehicle);

                LogError(
                    $"{name}: Vehicle '{vehicle.name}' has no " +
                    "AirportCargoVehicleDispatcherRegistration component.",
                    vehicle
                );
                continue;
            }

            // Use the live trailer capacity, or the lot's purchased-trailer
            // capacity before those trailers are physically attached. The
            // incoming/outgoing job clamps to live capacity once it arrives.
            int dispatchCapacity =
                registration.AvailableCargoCapacityForDispatch;

            if (dispatchCapacity > 0)
            {
                request.RequestedPackageCount = Mathf.Min(
                    request.RequestedPackageCount,
                    dispatchCapacity
                );
            }

            request.Status = RequestStatus.Assigned;
            request.AssignedVehicle = vehicle;
            availableVehicles.Remove(vehicle);

            Log(
                $"{name}: Assigned '{vehicle.name}' to {request.Type} trip " +
                $"{request.RequestKey}. Packages: {request.RequestedPackageCount}.",
                vehicle
            );

            bool movementStarted = registration.MoveToGate(
                request.ActualGate,
                request.RequestKey
            );

            if (!movementStarted)
            {
                request.Status = RequestStatus.Cancelled;
                request.AssignedVehicle = null;
                requestsByRequestKey.Remove(request.RequestKey);
                availableVehicles.Add(vehicle);
                skippedVehicles.Add(vehicle);
                vehicle.BeginReturnHomeIfIdle();

                LogWarning(
                    $"{name}: Could not start vehicle movement for "
                    $"{request.Type} trip {request.RequestKey}.",
                    vehicle
                );
                continue;
            }

            if (request.Type == RequestType.Incoming)
            {
                EnsureIncomingRequests(
                    request.Aircraft,
                    request.FlightIdentity,
                    request.ActualGate
                );
            }
            else
            {
                EnsureOutgoingRequests(
                    request.Aircraft,
                    request.FlightIdentity,
                    request.ActualGate
                );
            }
        }

        skippedVehicles.Clear();
        RefreshRuntimeStatus();
    }

    private AirportCargoVehicleController FindAvailableVehicle()
    {
        foreach (AirportCargoVehicleController vehicle in availableVehicles)
        {
            if (vehicle == null || skippedVehicles.Contains(vehicle))
                continue;

            if (!vehicle.IsMoving || vehicle.IsReturningHome)
                return vehicle;
        }

        return null;
    }

    private void RefreshRuntimeStatus()
    {
        queuedRequestCount = 0;
        activeRequestCount = 0;

        foreach (BaggageRequest request in requestsByRequestKey.Values)
        {
            if (request == null)
                continue;

            if (request.Status == RequestStatus.Queued)
                queuedRequestCount++;
            else if (request.Status == RequestStatus.Assigned ||
                     request.Status == RequestStatus.AtPickup)
                activeRequestCount++;
        }

        if (activeRequestCount > 0)
            dispatcherStatus = "Assignments active";
        else if (queuedRequestCount > 0)
            dispatcherStatus = "Requests waiting for a vehicle";
        else
            dispatcherStatus = "Ready";
    }

    private void Log(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.Log(message, context); else Debug.Log(message);
    }

    private void LogWarning(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message);
    }

    private void LogError(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogError(message, context); else Debug.LogError(message);
    }

    private void LogException(System.Exception exception, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception);
    }
}