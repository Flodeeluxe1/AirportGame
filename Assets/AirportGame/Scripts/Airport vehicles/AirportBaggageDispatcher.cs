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
        IncomingCommercialCargo,
        IncomingPassengerBaggage,
        OutgoingLoadPackages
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

    private sealed class StagedVehicle
    {
        public string OperationId;
        public CargoZone CargoZone;
        public AircraftTurnaroundController Aircraft;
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

    // Incoming tugs wait at their delivery zone while other incoming trips
    // finish. They can then be reused for outgoing cargo without an empty
    // return-to-lot and re-dispatch cycle.
    private readonly Dictionary<AirportCargoVehicleController, StagedVehicle>
        stagedVehicles =
            new Dictionary<AirportCargoVehicleController, StagedVehicle>();

    private readonly List<AirportCargoVehicleController> stagedVehicleOrder =
        new List<AirportCargoVehicleController>();

    // One cargo zone is assigned to each aircraft operation so inbound and
    // outbound baggage for that flight are staged and collected together.
    private readonly Dictionary<string, CargoZone> operationCargoZones =
        new Dictionary<string, CargoZone>();

    // Passenger baggage uses a separate passenger-facing claim destination.
    // Reservations include bags still in transit so simultaneous flights do
    // not all select the same apparently-empty claim.
    private readonly Dictionary<string, BaggageZone> operationBaggageClaimZones =
        new Dictionary<string, BaggageZone>();
    private readonly Dictionary<string, int> reservedBaggagePackagesByOperation =
        new Dictionary<string, int>();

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

    public CargoZone GetCargoZoneForOperation(string operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId) ||
            !operationCargoZones.TryGetValue(operationId, out CargoZone zone) ||
            zone == null)
        {
            return null;
        }

        return zone;
    }

    public BaggageZone GetOrReserveBaggageClaimZoneForOperation(
        string operationId,
        int packageCount,
        Vector3 searchOrigin)
    {
        if (string.IsNullOrWhiteSpace(operationId) || packageCount <= 0)
            return null;

        if (operationBaggageClaimZones.TryGetValue(
                operationId, out BaggageZone assignedZone))
        {
            if (assignedZone != null && assignedZone.isActiveAndEnabled)
                return assignedZone;

            if (assignedZone != null &&
                reservedBaggagePackagesByOperation.TryGetValue(
                    operationId, out int staleReservation))
            {
                assignedZone.ReleaseReservedPackages(staleReservation);
            }

            reservedBaggagePackagesByOperation.Remove(operationId);
            operationBaggageClaimZones.Remove(operationId);
        }

        IReadOnlyList<BaggageZone> zones = BaggageZone.ActiveZones;
        BaggageZone bestFreeZone = null;
        float bestFreeDistance = float.PositiveInfinity;
        BaggageZone bestLoadedZone = null;
        int lowestAssignedLoad = int.MaxValue;
        float bestLoadedDistance = float.PositiveInfinity;

        for (int i = 0; i < zones.Count; i++)
        {
            BaggageZone candidate = zones[i];
            if (candidate == null || !candidate.isActiveAndEnabled)
                continue;

            Vector3 candidatePosition = candidate.PassengerAccessPosition;
            float dx = candidatePosition.x - searchOrigin.x;
            float dz = candidatePosition.z - searchOrigin.z;
            float distanceSquared = dx * dx + dz * dz;
            int assignedLoad = candidate.TotalAssignedLoad;

            if (assignedLoad == 0)
            {
                if (distanceSquared < bestFreeDistance)
                {
                    bestFreeDistance = distanceSquared;
                    bestFreeZone = candidate;
                }

                continue;
            }

            if (assignedLoad < lowestAssignedLoad ||
                (assignedLoad == lowestAssignedLoad &&
                 distanceSquared < bestLoadedDistance))
            {
                lowestAssignedLoad = assignedLoad;
                bestLoadedDistance = distanceSquared;
                bestLoadedZone = candidate;
            }
        }

        BaggageZone selectedZone =
            bestFreeZone != null ? bestFreeZone : bestLoadedZone;

        if (selectedZone == null)
            return null;

        selectedZone.ReservePackages(packageCount);
        operationBaggageClaimZones[operationId] = selectedZone;
        reservedBaggagePackagesByOperation[operationId] = packageCount;

        Log(
            $"{name}: Assigned Baggage Claim '{selectedZone.name}' to " +
            $"{operationId}. Incoming passenger bags: {packageCount}.",
            selectedZone);

        return selectedZone;
    }

    public BaggageZone GetBaggageClaimZoneForOperation(string operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId) ||
            !operationBaggageClaimZones.TryGetValue(
                operationId, out BaggageZone zone))
            return null;

        return zone;
    }

    public void NotifyIncomingPassengerBaggageTransferred(string operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId) ||
            !reservedBaggagePackagesByOperation.TryGetValue(
                operationId, out int remaining))
            return;

        remaining = Mathf.Max(0, remaining - 1);
        if (remaining == 0)
            reservedBaggagePackagesByOperation.Remove(operationId);
        else
            reservedBaggagePackagesByOperation[operationId] = remaining;
    }

    public void ReleaseBaggageClaimZoneAssignment(string operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId))
            return;

        if (operationBaggageClaimZones.TryGetValue(
                operationId, out BaggageZone zone) &&
            zone != null &&
            reservedBaggagePackagesByOperation.TryGetValue(
                operationId, out int remaining))
        {
            zone.ReleaseReservedPackages(remaining);
        }

        reservedBaggagePackagesByOperation.Remove(operationId);
        operationBaggageClaimZones.Remove(operationId);
    }

    public CargoZone GetOrReserveCargoZoneForOperation(
        string operationId,
        Vector3 searchOrigin)
    {
        if (string.IsNullOrWhiteSpace(operationId))
            return null;

        CargoZone assignedZone = GetCargoZoneForOperation(operationId);
        if (assignedZone != null)
        {
            if (assignedZone.TryReserveForFlight(operationId))
                return assignedZone;

            operationCargoZones.Remove(operationId);
        }

        List<CargoZone> zones =
            CargoZone.GetZonesSortedByDistance(searchOrigin);

        foreach (CargoZone zone in zones)
        {
            if (zone == null ||
                zone.AirportVehicleStopPoint == null ||
                zone.CargoAreaPoint == null ||
                !zone.TryReserveForFlight(operationId))
            {
                continue;
            }

            operationCargoZones[operationId] = zone;
            Log(
                $"{name}: Assigned cargo zone '{zone.name}' to operation " +
                $"{operationId}; incoming commercial cargo, incoming passenger baggage, and outgoing load packages will use this zone.",
                zone
            );
            return zone;
        }

        return null;
    }

    private void ClearCargoZoneAssignmentIfComplete(
        string operationId,
        AircraftLoadingManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(operationId) ||
            (manifest != null && manifest.IsInitialized &&
             (manifest.HasIncomingCommercialCargoRemaining ||
              manifest.HasIncomingPassengerBaggageRemaining ||
              manifest.HasOutgoingLoadPackagesRemaining)) ||
            HasActiveRequests(operationId, RequestType.IncomingCommercialCargo) ||
            HasActiveRequests(operationId, RequestType.IncomingPassengerBaggage) ||
            HasActiveRequests(operationId, RequestType.OutgoingLoadPackages))
        {
            return;
        }

        if (operationCargoZones.Remove(operationId))
        {
            Log(
                $"{name}: Released cargo-zone assignment for completed " +
                $"{operationId}.",
                this
            );
        }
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
        RemoveStagedVehicle(vehicle);
    }

    public bool RequestIncomingCommercialCargoService(
        AircraftTurnaroundController aircraft,
        AircraftGate actualGate)
    {
        if (!TryValidateAircraftRequest(aircraft, actualGate, out AircraftFlightIdentity identity))
            return false;

        AircraftLoadingManifest manifest = aircraft.LoadingManifest;
        if (manifest == null || !manifest.IsInitialized ||
            !manifest.HasIncomingCommercialCargoRemaining)
            return false;

        EnsureIncomingCommercialCargoRequests(aircraft, identity, actualGate);
        ProcessQueue();
        RefreshRuntimeStatus();
        return HasActiveRequests(identity.OperationId, RequestType.IncomingCommercialCargo);
    }

    public bool RequestIncomingPassengerBaggageService(
        AircraftTurnaroundController aircraft,
        AircraftGate actualGate)
    {
        if (!TryValidateAircraftRequest(aircraft, actualGate, out AircraftFlightIdentity identity))
            return false;

        AircraftLoadingManifest manifest = aircraft.LoadingManifest;

        if (manifest == null || !manifest.IsInitialized ||
            !manifest.HasIncomingPassengerBaggageRemaining)
        {
            return false;
        }

        EnsureIncomingPassengerBaggageRequests(aircraft, identity, actualGate);
        ProcessQueue();
        RefreshRuntimeStatus();
        return HasActiveRequests(identity.OperationId, RequestType.IncomingPassengerBaggage);
    }

    public bool RequestOutgoingCargoAndPassengerBaggageService(
        AircraftTurnaroundController aircraft,
        AircraftGate actualGate)
    {
        if (!TryValidateAircraftRequest(aircraft, actualGate, out AircraftFlightIdentity identity))
            return false;

        AircraftLoadingManifest manifest = aircraft.LoadingManifest;

        if (manifest == null || !manifest.IsInitialized ||
            !manifest.HasOutgoingLoadPackagesRemaining)
        {
            return false;
        }

        // The final incoming tug completes its own incoming stream before
        // its delivery callback. Defer outgoing dispatch until that assignment
        // has been released, allowing that same tug to take outgoing cargo
        // directly from the cargo zone.
        if (manifest.HasIncomingCommercialCargoRemaining ||
            manifest.HasIncomingPassengerBaggageRemaining ||
            HasActiveRequests(identity.OperationId, RequestType.IncomingCommercialCargo) ||
            HasActiveRequests(identity.OperationId, RequestType.IncomingPassengerBaggage))
        {
            Log(
                $"{name}: Deferring outgoing commercial cargo and passenger baggage for {identity.OperationId} " +
                "until all incoming tug assignments have completed.",
                aircraft
            );
            return true;
        }

        EnsureOutgoingLoadPackageRequests(aircraft, identity, actualGate);
        ProcessQueue();
        RefreshRuntimeStatus();
        return HasActiveRequests(identity.OperationId, RequestType.OutgoingLoadPackages);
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
        string typeCode =
            type == RequestType.IncomingCommercialCargo ? "IC" :
            type == RequestType.IncomingPassengerBaggage ? "PB" : "OUT";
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
            $"{name}: Queued {type} load-package trip {requestKey} for " +
            $"{identity.FlightNumber}. Packages: {packageCount}.",
            aircraft
        );
    }

    private void EnsureIncomingCommercialCargoRequests(
        AircraftTurnaroundController aircraft,
        AircraftFlightIdentity identity,
        AircraftGate actualGate)
    {
        if (aircraft == null || identity == null || actualGate == null)
            return;

        AircraftLoadingManifest manifest = aircraft.LoadingManifest;
        if (manifest == null || !manifest.IsInitialized ||
            !manifest.HasIncomingCommercialCargoRemaining)
            return;

        int outstanding = GetOutstandingRequestedCount(
            identity.OperationId,
            RequestType.IncomingCommercialCargo
        );

        int unassignedPackages = Mathf.Max(
            0,
            manifest.RemainingIncomingCommercialCargo - outstanding
        );
        if (unassignedPackages <= 0)
            return;

        int capacity = GetLargestAvailableVehicleCapacity();
        if (capacity <= 0)
            capacity = unassignedPackages;

        QueueRequest(
            aircraft,
            identity,
            actualGate,
            RequestType.IncomingCommercialCargo,
            Mathf.Min(unassignedPackages, capacity)
        );
    }

    private void EnsureIncomingPassengerBaggageRequests(
        AircraftTurnaroundController aircraft,
        AircraftFlightIdentity identity,
        AircraftGate actualGate)
    {
        if (aircraft == null || identity == null || actualGate == null)
            return;

        AircraftLoadingManifest manifest = aircraft.LoadingManifest;

        if (manifest == null || !manifest.IsInitialized ||
            !manifest.HasIncomingPassengerBaggageRemaining)
        {
            return;
        }

        int outstanding = GetOutstandingRequestedCount(
            identity.OperationId,
            RequestType.IncomingPassengerBaggage
        );

        int unassignedPackages =
            Mathf.Max(0, manifest.RemainingIncomingPassengerBaggage - outstanding);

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
                RequestType.IncomingPassengerBaggage,
                requestedCount
            );

            unassignedPackages -= requestedCount;
            requestsCreated++;
        }
    }

    private void EnsureOutgoingLoadPackageRequests(
        AircraftTurnaroundController aircraft,
        AircraftFlightIdentity identity,
        AircraftGate actualGate)
    {
        if (aircraft == null || identity == null || actualGate == null)
            return;

        AircraftLoadingManifest manifest = aircraft.LoadingManifest;

        if (manifest == null || !manifest.IsInitialized ||
            !manifest.HasOutgoingLoadPackagesRemaining ||
            manifest.HasIncomingCommercialCargoRemaining ||
            manifest.HasIncomingPassengerBaggageRemaining ||
            HasActiveRequests(identity.OperationId, RequestType.IncomingCommercialCargo) ||
            HasActiveRequests(identity.OperationId, RequestType.IncomingPassengerBaggage))
        {
            return;
        }

        int outstanding = GetOutstandingRequestedCount(
            identity.OperationId,
            RequestType.OutgoingLoadPackages
        );

        int unassignedPackages =
            Mathf.Max(0, manifest.RemainingOutgoingLoadPackages - outstanding);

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
                RequestType.OutgoingLoadPackages,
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
        HashSet<string> incomingCommercialOperations = new HashSet<string>();
        HashSet<string> incomingPassengerOperations = new HashSet<string>();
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

            if (request.Type == RequestType.IncomingCommercialCargo)
            {
                if (incomingCommercialOperations.Add(request.OperationId))
                {
                    EnsureIncomingCommercialCargoRequests(
                        request.Aircraft,
                        request.FlightIdentity,
                        request.ActualGate
                    );
                }
            }
            else if (request.Type == RequestType.IncomingPassengerBaggage)
            {
                if (incomingPassengerOperations.Add(request.OperationId))
                {
                    EnsureIncomingPassengerBaggageRequests(
                        request.Aircraft,
                        request.FlightIdentity,
                        request.ActualGate
                    );
                }
            }
            else if (outgoingOperations.Add(request.OperationId))
            {
                EnsureOutgoingLoadPackageRequests(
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

        if (request.Type == RequestType.IncomingCommercialCargo)
        {
            AirportIncomingCommercialCargoJob incomingCommercialJob =
                vehicle.GetComponent<AirportIncomingCommercialCargoJob>();

            jobStarted = incomingCommercialJob != null &&
                incomingCommercialJob.BeginIncomingCommercialCargoJob(
                    request.Aircraft,
                    request.OperationId,
                    Mathf.Min(
                        request.RequestedPackageCount,
                        vehicle.AvailableCargoCapacity
                    ),
                    request.RequestKey
                );
        }
        else if (request.Type == RequestType.IncomingPassengerBaggage)
        {
            AirportIncomingPassengerBaggageJob incomingJob =
                vehicle.GetComponent<AirportIncomingPassengerBaggageJob>();

            jobStarted = incomingJob != null &&
                incomingJob.BeginIncomingPassengerBaggageJob(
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
            AircraftLoadingManifest outgoingManifest =
                request.Aircraft != null
                    ? request.Aircraft.LoadingManifest
                    : null;

            if (outgoingManifest != null &&
                outgoingManifest.HasOutgoingCommercialCargoRemaining)
            {
                AirportOutgoingCommercialCargoJob commercialJob =
                    vehicle.GetComponent<AirportOutgoingCommercialCargoJob>();

                jobStarted = commercialJob != null &&
                    commercialJob.BeginOutgoingCommercialCargoJob(
                        request.Aircraft,
                        request.ActualGate,
                        request.OperationId,
                        null,
                        request.RequestKey
                    );
            }
            else
            {
                AirportOutgoingPassengerBaggageJob passengerJob =
                    vehicle.GetComponent<AirportOutgoingPassengerBaggageJob>();

                jobStarted = passengerJob != null &&
                    passengerJob.BeginOutgoingPassengerBaggageJob(
                        request.Aircraft,
                        request.ActualGate,
                        request.OperationId,
                        null,
                        request.RequestKey
                    );
            }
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

    public void NotifyIncomingCommercialCargoPackagesReserved(
        AirportCargoVehicleController vehicle,
        string requestKey,
        int reservedCount)
    {
        if (!TryGetOwnedRequest(
                vehicle, requestKey, RequestType.IncomingCommercialCargo,
                out BaggageRequest request))
            return;

        request.RequestedPackageCount = Mathf.Max(0, reservedCount);
        EnsureIncomingCommercialCargoRequests(
            request.Aircraft,
            request.FlightIdentity,
            request.ActualGate
        );
        ProcessQueue();
        RefreshRuntimeStatus();
    }

    public void NotifyIncomingPackagesReserved(
        AirportCargoVehicleController vehicle,
        string requestKey,
        int reservedCount)
    {
        if (!TryGetOwnedRequest(vehicle, requestKey, RequestType.IncomingPassengerBaggage, out BaggageRequest request))
            return;

        request.RequestedPackageCount = Mathf.Max(0, reservedCount);

        EnsureIncomingPassengerBaggageRequests(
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
        if (!TryGetOwnedRequest(vehicle, requestKey, RequestType.OutgoingLoadPackages, out BaggageRequest request))
            return;

        request.RequestedPackageCount = Mathf.Max(0, reservedCount);

        EnsureOutgoingLoadPackageRequests(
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
        if (!TryGetOwnedRequest(vehicle, requestKey, RequestType.OutgoingLoadPackages, out BaggageRequest request))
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

        AircraftLoadingManifest manifest =
            request.Aircraft != null
                ? request.Aircraft.LoadingManifest
                : null;

        bool hasMoreWork = manifest != null &&
            (manifest.HasIncomingCommercialCargoRemaining ||
             manifest.HasIncomingPassengerBaggageRemaining ||
             manifest.HasOutgoingLoadPackagesRemaining);

        request.Aircraft?.CancelCargoDoorParticipant(
            requestKey,
            hasMoreWork
        );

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
            RequestType.IncomingPassengerBaggage
        );

        if (!string.IsNullOrEmpty(requestKey))
            CompleteRequest(vehicle, requestKey, RequestType.IncomingPassengerBaggage);
    }

    public void NotifyIncomingRequestCompletedAtCargoZone(
        AirportCargoVehicleController vehicle,
        string operationId,
        CargoZone completedCargoZone,
        string requestKey)
    {
        CompleteIncomingRequestAtCargoZone(
            vehicle, operationId, completedCargoZone, requestKey,
            RequestType.IncomingPassengerBaggage);
    }

    public void NotifyIncomingCommercialCargoRequestCompletedAtCargoZone(
        AirportCargoVehicleController vehicle,
        string operationId,
        CargoZone completedCargoZone,
        string requestKey)
    {
        CompleteIncomingRequestAtCargoZone(
            vehicle, operationId, completedCargoZone, requestKey,
            RequestType.IncomingCommercialCargo);
    }

    private void CompleteIncomingRequestAtCargoZone(
        AirportCargoVehicleController vehicle,
        string operationId,
        CargoZone completedCargoZone,
        string requestKey,
        RequestType expectedType)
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
            incomingRequest.Type != expectedType ||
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

        int remaining = 0;
        if (manifest != null)
        {
            remaining = expectedType == RequestType.IncomingCommercialCargo
                ? manifest.RemainingIncomingCommercialCargo
                : manifest.RemainingIncomingPassengerBaggage;
        }

        Log(
            $"{name}: {expectedType} trip {requestKey} delivered at " +
            $"'{completedCargoZone.name}'. Remaining on aircraft: {remaining}.",
            vehicle
        );

        if (manifest == null || !manifest.IsInitialized)
        {
            availableVehicles.Add(vehicle);
            ProcessQueue();
            vehicle.BeginReturnHomeIfIdle();
            ClearCargoZoneAssignmentIfComplete(operationId, manifest);
            RefreshRuntimeStatus();
            return;
        }

        // A tug can have two incoming streams assigned concurrently only
        // when separate requests were dispatched before either job started.
        // Do not stage or advertise it as free until every job component has
        // returned to Idle; all jobs share this tug's movement controller.
        if (IsVehicleRunningCargoJob(vehicle))
        {
            Log(
                $"{name}: Tug '{vehicle.name}' completed {expectedType}, but " +
                "another cargo job is still active. Keeping it unavailable " +
                "until that trip completes.",
                vehicle
            );
        }
        else
        {
            StageVehicleAtCargoZone(
                vehicle,
                operationId,
                completedCargoZone,
                aircraft
            );
            availableVehicles.Add(vehicle);
        }

        // Keep both incoming streams independent, but finish both before
        // allowing the outgoing load phase to begin.
        if (manifest.HasIncomingCommercialCargoRemaining)
        {
            EnsureIncomingCommercialCargoRequests(
                aircraft, identity, actualGate);
        }

        if (manifest.HasIncomingPassengerBaggageRemaining)
        {
            EnsureIncomingPassengerBaggageRequests(
                aircraft, identity, actualGate);
        }

        if (manifest.HasIncomingCommercialCargoRemaining ||
            manifest.HasIncomingPassengerBaggageRemaining ||
            HasActiveRequests(operationId, RequestType.IncomingCommercialCargo) ||
            HasActiveRequests(operationId, RequestType.IncomingPassengerBaggage))
        {
            ProcessQueue();
            RefreshRuntimeStatus();
            return;
        }

        if (manifest.HasOutgoingLoadPackagesRemaining)
            EnsureOutgoingLoadPackageRequests(aircraft, identity, actualGate);

        ProcessQueue();
        ReturnUnusedStagedVehicles(operationId);
        ClearCargoZoneAssignmentIfComplete(operationId, manifest);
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
            RequestType.IncomingPassengerBaggage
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

        CompleteRequest(vehicle, requestKey, RequestType.OutgoingLoadPackages);
    }

    public void NotifyOutgoingRequestCompleted(
        AirportCargoVehicleController vehicle,
        string operationId)
    {
        string requestKey = FindActiveRequestKey(
            vehicle,
            operationId,
            RequestType.OutgoingLoadPackages
        );

        if (!string.IsNullOrEmpty(requestKey))
            CompleteRequest(vehicle, requestKey, RequestType.OutgoingLoadPackages);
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

        if (request.Type == RequestType.IncomingPassengerBaggage &&
            manifest != null && manifest.IsInitialized &&
            manifest.HasIncomingPassengerBaggageRemaining)
        {
            EnsureIncomingPassengerBaggageRequests(
                request.Aircraft,
                request.FlightIdentity,
                request.ActualGate
            );
        }
        else if (request.Type == RequestType.OutgoingLoadPackages &&
                 manifest != null && manifest.IsInitialized &&
                 manifest.HasOutgoingLoadPackagesRemaining)
        {
            EnsureOutgoingLoadPackageRequests(
                request.Aircraft,
                request.FlightIdentity,
                request.ActualGate
            );
        }

        ProcessQueue();
        vehicle.BeginReturnHomeIfIdle();
        ClearCargoZoneAssignmentIfComplete(request.OperationId, manifest);
        RefreshRuntimeStatus();
    }

    private void ProcessQueue()
    {
        availableVehicles.RemoveWhere(vehicle => vehicle == null);
        skippedVehicles.Clear();

        while (requestQueue.Count > 0)
        {
            BaggageRequest request = requestQueue.Peek();
            AirportCargoVehicleController vehicle =
                FindAvailableVehicle(request);

            if (vehicle == null)
                break;

            requestQueue.Dequeue();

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

            bool movementStarted = false;
            StagedVehicle stagedVehicle = null;
            bool startsDirectlyAtCargoZone =
                request.Type == RequestType.OutgoingLoadPackages &&
                stagedVehicles.TryGetValue(
                    vehicle,
                    out stagedVehicle) &&
                stagedVehicle != null &&
                stagedVehicle.OperationId == request.OperationId &&
                stagedVehicle.CargoZone != null;

            if (request.Type == RequestType.OutgoingLoadPackages)
            {
                // Outgoing work always starts at the cargo zone. A tug that
                // just finished an incoming trip can use its current zone;
                // otherwise the outgoing job routes directly to the assigned
                // zone instead of making an unnecessary visit to the aircraft.
                CargoZone startingZone = startsDirectlyAtCargoZone
                    ? stagedVehicle.CargoZone
                    : null;

                request.Status = RequestStatus.AtPickup;

                AircraftLoadingManifest outgoingManifest =
                    request.Aircraft != null
                        ? request.Aircraft.LoadingManifest
                        : null;

                if (outgoingManifest != null &&
                    outgoingManifest.HasOutgoingCommercialCargoRemaining)
                {
                    AirportOutgoingCommercialCargoJob commercialJob =
                        vehicle.GetComponent<AirportOutgoingCommercialCargoJob>();

                    movementStarted = commercialJob != null &&
                        commercialJob.BeginOutgoingCommercialCargoJob(
                            request.Aircraft,
                            request.ActualGate,
                            request.OperationId,
                            startingZone,
                            request.RequestKey
                        );
                }
                else
                {
                    AirportOutgoingPassengerBaggageJob passengerJob =
                        vehicle.GetComponent<AirportOutgoingPassengerBaggageJob>();

                    movementStarted = passengerJob != null &&
                        passengerJob.BeginOutgoingPassengerBaggageJob(
                            request.Aircraft,
                            request.ActualGate,
                            request.OperationId,
                            startingZone,
                            request.RequestKey
                        );
                }

                if (movementStarted)
                    RemoveStagedVehicle(vehicle);
            }
            else
            {
                // Incoming work must visit the aircraft first to unload it.
                // Keep staged tugs available for another incoming run while either
                // incoming commercial cargo or passenger baggage remains aboard.
                RemoveStagedVehicle(vehicle);
                request.Status = RequestStatus.Assigned;
                movementStarted = registration.MoveToGate(
                    request.ActualGate,
                    request.RequestKey
                );
            }

            if (!movementStarted)
            {
                request.Status = RequestStatus.Cancelled;
                request.AssignedVehicle = null;
                requestsByRequestKey.Remove(request.RequestKey);
                availableVehicles.Add(vehicle);
                skippedVehicles.Add(vehicle);
                RemoveStagedVehicle(vehicle);
                vehicle.BeginReturnHomeIfIdle();

                LogWarning(
                    $"{name}: Could not start vehicle movement for " +
                    $"{request.Type} trip {request.RequestKey}.",
                    vehicle
                );
                continue;
            }

            request.Aircraft?.RegisterCargoDoorParticipant(
                request.RequestKey
            );

            if (request.Type == RequestType.IncomingCommercialCargo)
            {
                EnsureIncomingCommercialCargoRequests(
                    request.Aircraft,
                    request.FlightIdentity,
                    request.ActualGate
                );
            }
            else if (request.Type == RequestType.IncomingPassengerBaggage)
            {
                EnsureIncomingPassengerBaggageRequests(
                    request.Aircraft,
                    request.FlightIdentity,
                    request.ActualGate
                );
            }
            else
            {
                EnsureOutgoingLoadPackageRequests(
                    request.Aircraft,
                    request.FlightIdentity,
                    request.ActualGate
                );
            }
        }

        skippedVehicles.Clear();
        RefreshRuntimeStatus();
    }

    private AirportCargoVehicleController FindAvailableVehicle(
        BaggageRequest request)
    {
        // During incoming handling, prefer a different idle tug first so a tug
        // that has delivered cargo can remain staged at the cargo zone.
        // Reuse a staged tug only when no other tug is available.
        if (request != null && request.Type == RequestType.OutgoingLoadPackages)
        {
            AirportCargoVehicleController stagedForOutgoing =
                FindAvailableStagedVehicle(request.OperationId);

            if (stagedForOutgoing != null)
                return stagedForOutgoing;
        }

        foreach (AirportCargoVehicleController vehicle in availableVehicles)
        {
            if (vehicle == null ||
                skippedVehicles.Contains(vehicle) ||
                stagedVehicles.ContainsKey(vehicle) ||
                IsVehicleRunningCargoJob(vehicle))
            {
                continue;
            }

            if (!vehicle.IsMoving || vehicle.IsReturningHome)
                return vehicle;
        }

        // If every non-staged tug is busy, an incoming request may reuse a tug
        // waiting at a cargo zone for this same aircraft operation.
        if (request != null &&
            (request.Type == RequestType.IncomingCommercialCargo ||
             request.Type == RequestType.IncomingPassengerBaggage))
            return FindAvailableStagedVehicle(request.OperationId);

        return null;
    }

    private AirportCargoVehicleController FindAvailableStagedVehicle(
        string operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId))
            return null;

        for (int i = 0; i < stagedVehicleOrder.Count; i++)
        {
            AirportCargoVehicleController stagedVehicle =
                stagedVehicleOrder[i];

            if (stagedVehicle == null ||
                skippedVehicles.Contains(stagedVehicle) ||
                !availableVehicles.Contains(stagedVehicle) ||
                !stagedVehicles.TryGetValue(
                    stagedVehicle,
                    out StagedVehicle staged) ||
                staged.OperationId != operationId ||
                IsVehicleRunningCargoJob(stagedVehicle))
            {
                continue;
            }

            if (!stagedVehicle.IsMoving || stagedVehicle.IsReturningHome)
                return stagedVehicle;
        }

        return null;
    }

    private static bool IsVehicleRunningCargoJob(
        AirportCargoVehicleController vehicle)
    {
        if (vehicle == null)
            return false;

        AirportIncomingCommercialCargoJob incomingCommercial =
            vehicle.GetComponent<AirportIncomingCommercialCargoJob>();
        AirportIncomingPassengerBaggageJob incomingPassenger =
            vehicle.GetComponent<AirportIncomingPassengerBaggageJob>();
        AirportOutgoingCommercialCargoJob outgoingCommercial =
            vehicle.GetComponent<AirportOutgoingCommercialCargoJob>();
        AirportOutgoingPassengerBaggageJob outgoingPassenger =
            vehicle.GetComponent<AirportOutgoingPassengerBaggageJob>();

        return (incomingCommercial != null && incomingCommercial.IsBusy) ||
               (incomingPassenger != null && incomingPassenger.IsBusy) ||
               (outgoingCommercial != null && outgoingCommercial.IsBusy) ||
               (outgoingPassenger != null && outgoingPassenger.IsBusy);
    }

    private void StageVehicleAtCargoZone(
        AirportCargoVehicleController vehicle,
        string operationId,
        CargoZone cargoZone,
        AircraftTurnaroundController aircraft)
    {
        if (vehicle == null ||
            string.IsNullOrWhiteSpace(operationId) ||
            cargoZone == null ||
            aircraft == null)
        {
            return;
        }

        stagedVehicles[vehicle] = new StagedVehicle
        {
            OperationId = operationId,
            CargoZone = cargoZone,
            Aircraft = aircraft
        };

        stagedVehicleOrder.Remove(vehicle);
        stagedVehicleOrder.Add(vehicle);

        Log(
            $"{name}: Tug '{vehicle.name}' staged at cargo zone " +
            $"'{cargoZone.name}' for operation {operationId}.",
            vehicle
        );
    }

    private void RemoveStagedVehicle(AirportCargoVehicleController vehicle)
    {
        if (vehicle == null)
            return;

        stagedVehicles.Remove(vehicle);
        stagedVehicleOrder.Remove(vehicle);
    }

    private void ReturnUnusedStagedVehicles(string operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId))
            return;

        AircraftLoadingManifest manifest = null;

        for (int i = 0; i < stagedVehicleOrder.Count; i++)
        {
            AirportCargoVehicleController stagedVehicle =
                stagedVehicleOrder[i];

            if (stagedVehicle != null &&
                stagedVehicles.TryGetValue(
                    stagedVehicle,
                    out StagedVehicle staged) &&
                staged.OperationId == operationId &&
                staged.Aircraft != null)
            {
                manifest = staged.Aircraft.LoadingManifest;
                break;
            }
        }

        if (manifest != null &&
            manifest.IsInitialized &&
            (manifest.HasIncomingCommercialCargoRemaining ||
             manifest.HasIncomingPassengerBaggageRemaining ||
             HasActiveRequests(operationId, RequestType.IncomingCommercialCargo) ||
             HasActiveRequests(operationId, RequestType.IncomingPassengerBaggage)))
        {
            return;
        }

        if (manifest != null && manifest.IsInitialized)
        {
            int outstandingOutgoing = GetOutstandingRequestedCount(
                operationId,
                RequestType.OutgoingLoadPackages
            );

            // Keep spare tugs staged if any outgoing packages still need an
            // assignment. Otherwise send every unused tug back to its own lot.
            if (manifest.RemainingOutgoingLoadPackages > outstandingOutgoing)
                return;
        }

        List<AirportCargoVehicleController> returning =
            new List<AirportCargoVehicleController>();

        for (int i = stagedVehicleOrder.Count - 1; i >= 0; i--)
        {
            AirportCargoVehicleController stagedVehicle =
                stagedVehicleOrder[i];

            if (stagedVehicle == null ||
                !stagedVehicles.TryGetValue(
                    stagedVehicle,
                    out StagedVehicle staged) ||
                staged.OperationId != operationId)
            {
                continue;
            }

            stagedVehicles.Remove(stagedVehicle);
            stagedVehicleOrder.RemoveAt(i);
            returning.Add(stagedVehicle);
        }

        for (int i = 0; i < returning.Count; i++)
        {
            AirportCargoVehicleController stagedVehicle = returning[i];

            if (stagedVehicle != null &&
                availableVehicles.Contains(stagedVehicle))
            {
                stagedVehicle.BeginReturnHomeIfIdle();
            }
        }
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