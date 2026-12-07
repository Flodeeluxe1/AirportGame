using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Queues arriving and departing passenger shuttle jobs and assigns them to
/// idle airport passenger buses in FIFO order.
/// </summary>
[DisallowMultipleComponent]
public class AirportPassengerBusDispatcher : MonoBehaviour
{
    public static AirportPassengerBusDispatcher Instance { get; private set; }

    public enum RequestStatus
    {
        Queued,
        Assigned,
        Completed,
        Cancelled
    }

    private enum RequestType
    {
        ArrivingPassengers,
        DepartingPassengers
    }

    private sealed class ShuttleRequest
    {
        public string OperationId;
        public RequestType Type;
        public AircraftTurnaroundController Aircraft;
        public PlacedBuilding BoardingDesk;
        public Transform TerminalStop;
        public PlacedBuilding TerminalStopFootprint;
        public IReadOnlyList<AirlinePassengerAgent> Passengers;
        public int ExpectedPassengerCount;
        public RequestStatus Status;
    }

    [Header("Debug")]
    [SerializeField] private bool logToConsole;

    [Header("Runtime Status")]
    [SerializeField] private int queuedRequestCount;
    [SerializeField] private int activeRequestCount;
    [SerializeField] private string dispatcherStatus = "Initializing";

    private readonly Queue<ShuttleRequest> requestQueue =
        new Queue<ShuttleRequest>();

    private readonly Dictionary<string, ShuttleRequest> requestsByKey =
        new Dictionary<string, ShuttleRequest>();

    private readonly Dictionary<AirportPassengerBusController, ShuttleRequest>
        activeRequestsByBus =
            new Dictionary<AirportPassengerBusController, ShuttleRequest>();

    private readonly HashSet<AirportPassengerBusController> registeredBuses =
        new HashSet<AirportPassengerBusController>();
    private double nextQueueRetrySimulationTime;

    public event Action<AirportPassengerBusController, string, bool> BusAssigned;

    public int QueuedRequestCount => queuedRequestCount;
    public int ActiveRequestCount => activeRequestCount;
    public string DispatcherStatus => dispatcherStatus;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogError(
                $"{name}: Another AirportPassengerBusDispatcher already exists. " +
                "Only one dispatcher is allowed.", this);
            enabled = false;
            return;
        }

        Instance = this;
        dispatcherStatus = "Ready";

        IReadOnlyList<AirportPassengerBusController> activeBuses =
            AirportPassengerBusController.ActiveBuses;
        for (int i = 0; i < activeBuses.Count; i++)
            RegisterBus(activeBuses[i]);

        ProcessQueue();
    }

    private void Update()
    {
        if (requestQueue.Count == 0 ||
            GameTimeManager.SimulationTime < nextQueueRetrySimulationTime)
            return;

        nextQueueRetrySimulationTime =
            GameTimeManager.SimulationTime + 5d;
        ProcessQueue();
    }

    private void OnDestroy()
    {
        registeredBuses.Clear();

        if (Instance == this)
            Instance = null;
    }

    public static AirportPassengerBusDispatcher GetOrCreateInstance()
    {
        if (Instance != null)
            return Instance;

        Instance = FindAnyObjectByType<AirportPassengerBusDispatcher>();
        if (Instance != null)
            return Instance;

        GameObject dispatcherObject =
            new GameObject("AirportPassengerBusDispatcher");
        return dispatcherObject.AddComponent<AirportPassengerBusDispatcher>();
    }

    public void RegisterBus(AirportPassengerBusController bus)
    {
        if (bus == null || !registeredBuses.Add(bus))
            return;

        ProcessQueue();
    }

    public void UnregisterBus(AirportPassengerBusController bus)
    {
        if (bus == null)
            return;

        registeredBuses.Remove(bus);

        if (activeRequestsByBus.TryGetValue(
                bus, out ShuttleRequest activeRequest))
        {
            activeRequestsByBus.Remove(bus);
            activeRequest.Status = RequestStatus.Queued;
            EnqueueAtFront(activeRequest);
        }

        ProcessQueue();
    }

    public bool RequestDepartingPassengers(
        AircraftTurnaroundController aircraft,
        PlacedBuilding boardingDesk,
        Transform terminalPickup,
        PlacedBuilding terminalPickupFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers,
        int expectedPassengerCount)
    {
        if (aircraft == null || boardingDesk == null ||
            terminalPickup == null || passengers == null ||
            passengers.Count == 0)
            return false;

        AircraftFlightIdentity identity =
            aircraft.GetComponent<AircraftFlightIdentity>();
        if (identity == null || !identity.IsInitialized ||
            string.IsNullOrWhiteSpace(identity.OperationId))
            return false;

        return EnqueueRequest(new ShuttleRequest
        {
            OperationId = identity.OperationId,
            Type = RequestType.DepartingPassengers,
            Aircraft = aircraft,
            BoardingDesk = boardingDesk,
            TerminalStop = terminalPickup,
            TerminalStopFootprint = terminalPickupFootprint,
            Passengers = passengers,
            ExpectedPassengerCount = Mathf.Max(
                passengers.Count, expectedPassengerCount),
            Status = RequestStatus.Queued
        });
    }

    public bool RequestArrivingPassengers(
        AircraftTurnaroundController aircraft,
        Transform terminalStop,
        PlacedBuilding terminalStopFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers,
        int expectedPassengerCount)
    {
        if (aircraft == null || terminalStop == null ||
            passengers == null || expectedPassengerCount <= 0)
            return false;

        AircraftFlightIdentity identity =
            aircraft.GetComponent<AircraftFlightIdentity>();
        if (identity == null || !identity.IsInitialized ||
            string.IsNullOrWhiteSpace(identity.OperationId))
            return false;

        return EnqueueRequest(new ShuttleRequest
        {
            OperationId = identity.OperationId,
            Type = RequestType.ArrivingPassengers,
            Aircraft = aircraft,
            TerminalStop = terminalStop,
            TerminalStopFootprint = terminalStopFootprint,
            Passengers = passengers,
            ExpectedPassengerCount = expectedPassengerCount,
            Status = RequestStatus.Queued
        });
    }

    public bool HasRequest(string operationId)
    {
        return HasRequest(operationId, true) || HasRequest(operationId, false);
    }

    public bool HasRequest(string operationId, bool arrivingPassengers)
    {
        if (string.IsNullOrWhiteSpace(operationId))
            return false;

        RequestType type = arrivingPassengers
            ? RequestType.ArrivingPassengers
            : RequestType.DepartingPassengers;
        return requestsByKey.ContainsKey(GetRequestKey(type, operationId));
    }

    public void CancelRequest(string operationId)
    {
        CancelRequest(operationId, true);
        CancelRequest(operationId, false);
    }

    public void CancelRequest(string operationId, bool arrivingPassengers)
    {
        if (string.IsNullOrWhiteSpace(operationId))
            return;

        RequestType type = arrivingPassengers
            ? RequestType.ArrivingPassengers
            : RequestType.DepartingPassengers;
        string key = GetRequestKey(type, operationId);
        if (!requestsByKey.TryGetValue(key, out ShuttleRequest request) ||
            request.Status == RequestStatus.Assigned)
            return;

        request.Status = RequestStatus.Cancelled;
        requestsByKey.Remove(key);
        ProcessQueue();
    }

    private bool EnqueueRequest(ShuttleRequest request)
    {
        if (request == null)
            return false;

        string requestKey = GetRequestKey(request.Type, request.OperationId);
        if (requestsByKey.ContainsKey(requestKey))
            return false;

        requestsByKey.Add(requestKey, request);
        requestQueue.Enqueue(request);
        Log(
            $"Queued {request.Type} shuttle request for {request.OperationId}.",
            request.Aircraft);
        RefreshRuntimeStatus();
        ProcessQueue();
        return true;
    }

    private void ProcessQueue(
        AirportPassengerBusController preferredBus = null)
    {
        if (!isActiveAndEnabled)
            return;

        RemoveInvalidBuses();

        while (requestQueue.Count > 0)
        {
            ShuttleRequest request = requestQueue.Peek();
            if (request == null ||
                request.Status != RequestStatus.Queued ||
                request.Aircraft == null ||
                request.Passengers == null)
            {
                requestQueue.Dequeue();
                if (request != null)
                {
                    request.Status = RequestStatus.Cancelled;
                    requestsByKey.Remove(GetRequestKey(request.Type, request.OperationId));
                }
                continue;
            }

            AirportPassengerBusController bus =
                preferredBus != null &&
                registeredBuses.Contains(preferredBus) &&
                preferredBus.isActiveAndEnabled &&
                !preferredBus.IsBusy &&
                !activeRequestsByBus.ContainsKey(preferredBus)
                    ? preferredBus
                    : FindAvailableBus(request);
            if (bus == null)
                break;

            if (bus == preferredBus)
                preferredBus = null;

            requestQueue.Dequeue();
            request.Status = RequestStatus.Assigned;
            activeRequestsByBus[bus] = request;

            bool started = request.Type == RequestType.ArrivingPassengers
                ? bus.DispatchArrival(
                    request.Aircraft,
                    request.TerminalStop,
                    request.TerminalStopFootprint,
                    request.Passengers,
                    request.ExpectedPassengerCount)
                : bus.Dispatch(
                    request.Aircraft,
                    request.BoardingDesk,
                    request.TerminalStop,
                    request.TerminalStopFootprint,
                    request.Passengers,
                    request.ExpectedPassengerCount);

            if (!started)
            {
                activeRequestsByBus.Remove(bus);
                request.Status = RequestStatus.Queued;
                EnqueueAtFront(request);
                nextQueueRetrySimulationTime =
                    GameTimeManager.SimulationTime + 5d;
                break;
            }

            BusAssigned?.Invoke(
                bus,
                request.OperationId,
                request.Type == RequestType.ArrivingPassengers);

            Log(
                $"Assigned bus '{bus.name}' to {request.Type} request " +
                $"{request.OperationId}.", bus);
        }

        RefreshRuntimeStatus();
    }

    private AirportPassengerBusController FindAvailableBus(
        ShuttleRequest request)
    {
        AirportPassengerBusController bestBus = null;
        float bestDistance = float.PositiveInfinity;
        Vector3 target = request.Type == RequestType.ArrivingPassengers
            ? request.Aircraft.transform.position
            : request.TerminalStop.position;

        foreach (AirportPassengerBusController bus in registeredBuses)
        {
            if (bus == null || !bus.isActiveAndEnabled || bus.IsBusy ||
                activeRequestsByBus.ContainsKey(bus))
                continue;

            float distance =
                (bus.transform.position - target).sqrMagnitude;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestBus = bus;
            }
        }

        return bestBus;
    }

    public void NotifyBusJobCompleted(AirportPassengerBusController bus)
    {
        if (bus == null)
            return;

        if (!activeRequestsByBus.TryGetValue(bus, out ShuttleRequest request))
        {
            ProcessQueue(bus);
            if (!bus.IsBusy && requestQueue.Count == 0)
                bus.ReturnHomeIfIdle();
            return;
        }

        activeRequestsByBus.Remove(bus);
        request.Status = RequestStatus.Completed;
        requestsByKey.Remove(GetRequestKey(request.Type, request.OperationId));
        Log(
            $"Completed {request.Type} shuttle request {request.OperationId}; " +
            "checking the FIFO queue before returning the bus home.", bus);

        ProcessQueue();

        if (!bus.IsBusy &&
            !activeRequestsByBus.ContainsKey(bus) &&
            requestQueue.Count == 0)
            bus.ReturnHomeIfIdle();

        RefreshRuntimeStatus();
    }

    public void NotifyBusJobFailed(AirportPassengerBusController bus)
    {
        if (bus == null ||
            !activeRequestsByBus.TryGetValue(bus, out ShuttleRequest request))
            return;

        activeRequestsByBus.Remove(bus);
        request.Status = RequestStatus.Cancelled;
        requestsByKey.Remove(GetRequestKey(request.Type, request.OperationId));
        Log($"Cancelled failed {request.Type} shuttle request {request.OperationId}.", bus);
        ProcessQueue();
    }

    private static string GetRequestKey(RequestType type, string operationId)
    {
        return ((int)type).ToString() + ":" + operationId;
    }

    private void EnqueueAtFront(ShuttleRequest request)
    {
        if (request == null)
            return;

        Queue<ShuttleRequest> reordered =
            new Queue<ShuttleRequest>(requestQueue.Count + 1);
        reordered.Enqueue(request);
        while (requestQueue.Count > 0)
            reordered.Enqueue(requestQueue.Dequeue());
        while (reordered.Count > 0)
            requestQueue.Enqueue(reordered.Dequeue());
    }

    private void RemoveInvalidBuses()
    {
        registeredBuses.RemoveWhere(bus => bus == null);
    }


    private void RefreshRuntimeStatus()
    {
        queuedRequestCount = 0;
        activeRequestCount = activeRequestsByBus.Count;

        foreach (ShuttleRequest request in requestsByKey.Values)
        {
            if (request != null && request.Status == RequestStatus.Queued)
                queuedRequestCount++;
        }

        dispatcherStatus = activeRequestCount > 0
            ? "Assignments active"
            : queuedRequestCount > 0
                ? "Requests waiting for a bus"
                : "Ready";
    }

    private void Log(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole)
            return;

        if (context != null)
            Debug.Log($"{name}: {message}", context);
        else
            Debug.Log($"{name}: {message}");
    }
}