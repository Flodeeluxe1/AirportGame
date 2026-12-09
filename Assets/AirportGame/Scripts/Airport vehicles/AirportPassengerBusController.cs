using System;
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(AirportGroundVehicleMovement))]
[RequireComponent(typeof(AirportVehicleTrafficFollowing))]
public class AirportPassengerBusController : MonoBehaviour
{
    private enum ShuttleState
    {
        Idle,
        DrivingToTerminalStop,
        LoadingPassengers,
        DrivingToAircraftGate,
        UnloadingPassengers,
        ReturningHome,
        DrivingToArrivalAircraftGate,
        LoadingArrivingPassengers,
        DrivingToArrivalTerminal,
        UnloadingArrivingPassengers,
        ReturningToArrivalAircraftGate
    }

    [Header("Debug")]
    [SerializeField] private bool logToConsole;

    [Header("Movement")]
    [SerializeField] private AirportGroundVehicleMovement groundVehicleMovement;
    [SerializeField] private PedestrianPathfinder pedestrianPathfinder;
    [SerializeField, Min(0.1f)] private float passengerBoardingIntervalSeconds = 1f;
    [SerializeField, Min(0.1f)] private float passengerDisembarkingIntervalSeconds = 1f;

    [Header("Passenger Capacity")]
    [SerializeField, Min(1)] private int passengerCapacity = 20;
    [SerializeField, Min(60f)] private float passengerArrivalTimeoutSeconds = 1800f;

    [Header("Runtime Status")]
    [SerializeField] private string currentStatus = "Idle";
    [SerializeField] private string assignedOperationId;
    [SerializeField] private int passengersWaitingOrApproaching;
    [SerializeField] private int passengersOnboard;
    [SerializeField] private int passengersDelivered;

    private static readonly List<AirportPassengerBusController> activeBuses =
        new List<AirportPassengerBusController>();

    private readonly List<AirlinePassengerAgent> assignedPassengers =
        new List<AirlinePassengerAgent>();
    private readonly List<AirlinePassengerAgent> onboardPassengers =
        new List<AirlinePassengerAgent>();
    private readonly HashSet<AirlinePassengerAgent> onboardPassengerSet =
        new HashSet<AirlinePassengerAgent>();
    private readonly Dictionary<AirlinePassengerAgent, PassengerJourneyController>
        passengerJourneys =
            new Dictionary<AirlinePassengerAgent, PassengerJourneyController>();
    private readonly HashSet<AirlinePassengerAgent> deliveredPassengers =
        new HashSet<AirlinePassengerAgent>();
    private readonly HashSet<AirlinePassengerAgent> assignedPassengerSet =
        new HashSet<AirlinePassengerAgent>();
    private readonly Queue<AirlinePassengerAgent> readyPassengers =
        new Queue<AirlinePassengerAgent>();
    private readonly HashSet<AirlinePassengerAgent> readyPassengerSet =
        new HashSet<AirlinePassengerAgent>();
    private readonly List<Transform> leftSideBusDoors = new List<Transform>();
    private readonly List<Transform> rightSideBusDoors = new List<Transform>();
    private readonly List<Transform> selectedBusDoors = new List<Transform>();
    private readonly List<Transform> aircraftDoors = new List<Transform>();
    private IReadOnlyList<AirlinePassengerAgent> passengerSource;
    private int passengerSourceSyncedCount;
    private double nextRuntimeCountsRefreshTime;
    private int expectedPassengerCount;
    private double passengerArrivalDeadline = double.PositiveInfinity;
    private bool isArrivalOperation;
    private bool passengerSourceComplete;
    private double nextArrivalMovementRetryTime;
    private bool hasStarted;
    private bool boardingDoorSideSelected;
    private int nextDisembarkingDoorIndex;

    private ShuttleState state;
    private AircraftTurnaroundController assignedAircraft;
    private AircraftGate assignedGate;
    private Transform terminalPickupPoint;
    private PlacedBuilding terminalPickupBuilding;
    private Transform aircraftStopPoint;
    private PlacedBuilding aircraftGateFootprint;
    private Transform homeSpawnPoint;
    private GameObject runtimeHomeAnchor;
    private float boardingIntervalRemaining;
    private float disembarkingIntervalRemaining;

    public event Action<AirportPassengerBusController> ReadyAtTerminalStop;
    public event Action<AirportPassengerBusController> PassengersDeliveredToAircraft;
    public event Action<AirportPassengerBusController> ReadyAtAircraftGate;
    public event Action<AirportPassengerBusController, AirlinePassengerAgent> PassengerDeliveredToTerminal;
    public event Action<AirportPassengerBusController> PassengersDeliveredToTerminal;
    public event Action<AirportPassengerBusController> ArrivalDispatchFailed;

    public bool IsBusy => state != ShuttleState.Idle;
    public bool IsReadyAtTerminalStop =>
        state == ShuttleState.LoadingPassengers;
    public bool IsWaitingAtAircraftGate =>
        isArrivalOperation &&
        state == ShuttleState.LoadingArrivingPassengers;
    public string CurrentStatus => currentStatus;
    public string AssignedOperationId => assignedOperationId;
    public AircraftTurnaroundController AssignedAircraft => assignedAircraft;
    public Transform TerminalPickupPoint => terminalPickupPoint;
    public PlacedBuilding TerminalStopBuilding => terminalPickupBuilding;
    public int PassengerCapacity => Mathf.Max(1, passengerCapacity);
    public int PassengersOnboard => onboardPassengers.Count;
    public int PassengersDelivered => passengersDelivered;
    public static IReadOnlyList<AirportPassengerBusController> ActiveBuses => activeBuses;

    private void Awake()
    {
        ResolveComponents();
        CacheBusDoors();

        if (groundVehicleMovement == null)
        {
            LogError("AirportGroundVehicleMovement is missing.", this);
            enabled = false;
            return;
        }

        if (runtimeHomeAnchor == null)
        {
            runtimeHomeAnchor = new GameObject(name + "_PassengerBusHome");
            runtimeHomeAnchor.hideFlags = HideFlags.HideAndDontSave;
            runtimeHomeAnchor.transform.SetPositionAndRotation(
                transform.position,
                transform.rotation);
            homeSpawnPoint = runtimeHomeAnchor.transform;
            groundVehicleMovement.SetHomeArea(homeSpawnPoint);
        }

        passengerCapacity = Mathf.Max(1, passengerCapacity);
        passengerBoardingIntervalSeconds =
            Mathf.Max(0.1f, passengerBoardingIntervalSeconds);
        passengerDisembarkingIntervalSeconds =
            Mathf.Max(0.1f, passengerDisembarkingIntervalSeconds);
    }

    private void OnEnable()
    {
        if (!activeBuses.Contains(this))
            activeBuses.Add(this);

        for (int i = 0; i < assignedPassengers.Count; i++)
            SubscribeToPassengerReadiness(assignedPassengers[i]);

        if (hasStarted &&
            AirportPassengerBusDispatcher.Instance != null)
            AirportPassengerBusDispatcher.Instance.RegisterBus(this);
    }

    private void Start()
    {
        // Start runs after Instantiate returns, allowing the depot spawner to
        // finish ground alignment and set the home point before dispatch.
        hasStarted = true;
        if (AirportPassengerBusDispatcher.Instance != null)
            AirportPassengerBusDispatcher.Instance.RegisterBus(this);
    }

    private void OnDisable()
    {
        activeBuses.Remove(this);
        UnsubscribeFromPassengerReadiness();

        if (AirportPassengerBusDispatcher.Instance != null)
            AirportPassengerBusDispatcher.Instance.UnregisterBus(this);
    }

    private void OnDestroy()
    {
        activeBuses.Remove(this);

        // A destroyed bus must not destroy passengers that are temporarily
        // parented to it while travelling.
        for (int i = onboardPassengers.Count - 1; i >= 0; i--)
        {
            AirlinePassengerAgent passenger = onboardPassengers[i];
            if (passenger != null)
            {
                passenger.DisembarkAtAircraftGate(
                    transform.position,
                    aircraftGateFootprint);
            }
        }

        if (runtimeHomeAnchor != null)
            Destroy(runtimeHomeAnchor);
    }

    private void ResolveComponents()
    {
        if (groundVehicleMovement == null)
            groundVehicleMovement = GetComponent<AirportGroundVehicleMovement>();

        if (pedestrianPathfinder == null)
            pedestrianPathfinder = FindAnyObjectByType<PedestrianPathfinder>();
    }

    /// <summary>
    /// Supplies the live depot transform. Called by the depot spawner after
    /// instantiating the bus so the home position follows a moved depot.
    /// </summary>
    public void SetHomeSpawnPoint(Transform spawnPoint)
    {
        if (spawnPoint == null)
            return;

        homeSpawnPoint = spawnPoint;

        if (runtimeHomeAnchor != null)
        {
            Destroy(runtimeHomeAnchor);
            runtimeHomeAnchor = null;
        }

        if (groundVehicleMovement == null)
            ResolveComponents();

        if (groundVehicleMovement != null)
        {
            groundVehicleMovement.SetHomeArea(spawnPoint);
            groundVehicleMovement.RefreshMovementHeight();
        }
    }

    /// <summary>
    /// Dispatches this bus for one aircraft operation. Passengers are routed
    /// to the terminal stop as they reach the end of their existing departure
    /// journey. The coordinator starts aircraft boarding after the bus has
    /// delivered the complete passenger group to the gate.
    /// </summary>
    public bool Dispatch(
        AircraftTurnaroundController aircraft,
        PlacedBuilding boardingDesk,
        Transform terminalPickup,
        PlacedBuilding terminalPickupFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers,
        int expectedPassengers = 0)
    {
        if (IsBusy || aircraft == null || boardingDesk == null ||
            terminalPickup == null || passengers == null ||
            passengers.Count == 0)
        {
            return false;
        }

        ResolveComponents();

        if (groundVehicleMovement == null || pedestrianPathfinder == null)
        {
            LogWarning(
                "Cannot dispatch: airport movement or pedestrian pathfinding is unavailable.",
                this);
            return false;
        }

        AircraftFlightIdentity identity =
            aircraft.GetComponent<AircraftFlightIdentity>();

        if (identity == null || !identity.IsInitialized ||
            !identity.HasActualGate ||
            !boardingDesk.UsesPassengerBusForAircraftGate(
                identity.ActualGateStableId))
        {
            return false;
        }

        AircraftGateRegistry registry =
            FindAnyObjectByType<AircraftGateRegistry>();

        if (registry == null ||
            !registry.TryGetGate(identity.ActualGateStableId, out assignedGate) ||
            assignedGate == null)
        {
            LogWarning(
                "Cannot dispatch: the aircraft's actual gate could not be resolved.",
                aircraft);
            return false;
        }

        aircraftStopPoint = assignedGate.PassengerBusStopPoint;

        if (aircraftStopPoint == null)
        {
            LogWarning(
                $"Gate '{assignedGate.name}' has no PassengerBusStopPoint child.",
                assignedGate);
            return false;
        }

        assignedAircraft = aircraft;
        assignedOperationId = identity.OperationId;
        terminalPickupPoint = terminalPickup;
        terminalPickupBuilding = terminalPickupFootprint;
        aircraftGateFootprint = assignedGate.GetComponentInParent<PlacedBuilding>();
        CacheAircraftDoors();

        assignedPassengers.Clear();
        assignedPassengerSet.Clear();
        selectedBusDoors.Clear();
        boardingDoorSideSelected = false;
        nextDisembarkingDoorIndex = 0;

        onboardPassengers.Clear();
        onboardPassengerSet.Clear();
        deliveredPassengers.Clear();
        passengerJourneys.Clear();
        passengerSource = passengers;
        passengerSourceSyncedCount = 0;
        nextRuntimeCountsRefreshTime = 0d;
        expectedPassengerCount = Mathf.Max(passengers.Count, expectedPassengers);
        passengerArrivalDeadline = double.PositiveInfinity;
        passengerSourceComplete = false;
        isArrivalOperation = false;
        passengersDelivered = 0;
        nextArrivalMovementRetryTime = 0d;
        SyncPassengerSource();

        if (assignedPassengers.Count == 0)
        {
            ClearAssignment();
            return false;
        }

        if (!groundVehicleMovement.MoveTo(
                terminalPickupPoint.position,
                terminalPickupPoint,
                terminalPickupBuilding != null
                    ? terminalPickupBuilding.gameObject
                    : null))
        {
            LogWarning(
                "Could not start the route to the terminal passenger bus stop. " +
                groundVehicleMovement.MovementStatus,
                this);
            ClearAssignment();
            return false;
        }

        state = ShuttleState.DrivingToTerminalStop;
        currentStatus = "Driving to terminal bus stop";
        boardingIntervalRemaining = 0f;
        disembarkingIntervalRemaining = 0f;

        Log(
            $"Dispatched for flight {assignedOperationId}; " +
            $"{assignedPassengers.Count} passenger(s), capacity {PassengerCapacity}.",
            this);

        return true;
    }

    /// <summary>
    /// Selects the nearest idle airport passenger bus and dispatches it.
    /// Returns false when no suitable bus is available.
    /// </summary>
    public static bool TryDispatch(
        AircraftTurnaroundController aircraft,
        PlacedBuilding boardingDesk,
        Transform terminalPickup,
        PlacedBuilding terminalPickupFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers)
    {
        return TryDispatch(
            aircraft,
            boardingDesk,
            terminalPickup,
            terminalPickupFootprint,
            passengers,
            out _);
    }

    public static bool TryDispatch(
        AircraftTurnaroundController aircraft,
        PlacedBuilding boardingDesk,
        Transform terminalPickup,
        PlacedBuilding terminalPickupFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers,
        out AirportPassengerBusController dispatchedBus)
    {
        return TryDispatch(
            aircraft, boardingDesk, terminalPickup, terminalPickupFootprint,
            passengers, passengers != null ? passengers.Count : 0,
            out dispatchedBus);
    }

    public static bool TryDispatch(
        AircraftTurnaroundController aircraft,
        PlacedBuilding boardingDesk,
        Transform terminalPickup,
        PlacedBuilding terminalPickupFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers,
        int expectedPassengers,
        out AirportPassengerBusController dispatchedBus)
    {
        dispatchedBus = null;

        if (terminalPickup == null || passengers == null ||
            passengers.Count == 0)
            return false;

        AirportPassengerBusController selectedBus = null;
        float bestDistance = float.MaxValue;

        for (int i = activeBuses.Count - 1; i >= 0; i--)
        {
            AirportPassengerBusController bus = activeBuses[i];
            if (bus == null || !bus.isActiveAndEnabled)
            {
                activeBuses.RemoveAt(i);
                continue;
            }

            if (bus.IsBusy)
                continue;

            float distance =
                (bus.transform.position - terminalPickup.position).sqrMagnitude;

            if (distance < bestDistance)
            {
                bestDistance = distance;
                selectedBus = bus;
            }
        }

        if (selectedBus == null ||
            !selectedBus.Dispatch(
                aircraft,
                boardingDesk,
                terminalPickup,
                terminalPickupFootprint,
                passengers,
                expectedPassengers))
            return false;

        dispatchedBus = selectedBus;
        return true;
    }

    /// <summary>
    /// Dispatches an idle airport bus to collect arriving passengers from an
    /// aircraft. The passenger list is a live list populated by the
    /// coordinator as the aircraft deboarding job spawns passengers.
    /// </summary>
    public bool DispatchArrival(
        AircraftTurnaroundController aircraft,
        Transform terminalStop,
        PlacedBuilding terminalStopFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers,
        int expectedPassengers)
    {
        if (IsBusy || aircraft == null || terminalStop == null ||
            passengers == null || expectedPassengers <= 0)
            return false;

        ResolveComponents();
        if (groundVehicleMovement == null || pedestrianPathfinder == null)
            return false;

        AircraftFlightIdentity identity =
            aircraft.GetComponent<AircraftFlightIdentity>();
        if (identity == null || !identity.IsInitialized ||
            !identity.HasActualGate)
            return false;

        AircraftGateRegistry registry =
            FindAnyObjectByType<AircraftGateRegistry>();
        if (registry == null ||
            !registry.TryGetGate(identity.ActualGateStableId, out assignedGate) ||
            assignedGate == null)
            return false;

        aircraftStopPoint = assignedGate.PassengerBusStopPoint;
        if (aircraftStopPoint == null)
            return false;

        assignedAircraft = aircraft;
        assignedOperationId = identity.OperationId;
        terminalPickupPoint = terminalStop;
        terminalPickupBuilding = terminalStopFootprint;
        aircraftGateFootprint =
            assignedGate.GetComponentInParent<PlacedBuilding>();
        passengerSource = passengers;
        passengerSourceSyncedCount = 0;
        nextRuntimeCountsRefreshTime = 0d;
        expectedPassengerCount = expectedPassengers;
        passengerArrivalDeadline = double.PositiveInfinity;
        passengerSourceComplete = false;
        isArrivalOperation = true;
        passengersDelivered = 0;
        nextArrivalMovementRetryTime = 0d;
        assignedPassengers.Clear();
        assignedPassengerSet.Clear();
        selectedBusDoors.Clear();
        boardingDoorSideSelected = false;
        nextDisembarkingDoorIndex = 0;

        onboardPassengers.Clear();
        onboardPassengerSet.Clear();
        deliveredPassengers.Clear();
        passengerJourneys.Clear();
        SyncPassengerSource();

        if (!groundVehicleMovement.MoveTo(
                aircraftStopPoint.position,
                aircraftStopPoint,
                assignedGate.gameObject))
        {
            ClearAssignment();
            return false;
        }

        state = ShuttleState.DrivingToArrivalAircraftGate;
        currentStatus = "Driving to aircraft to collect arriving passengers";
        boardingIntervalRemaining = 0f;
        disembarkingIntervalRemaining = 0f;
        return true;
    }

    /// <summary>Marks the live arriving passenger source as complete for this flight.</summary>
    public void MarkArrivalPassengerSourceComplete(string operationId)
    {
        if (!isArrivalOperation ||
            !string.Equals(assignedOperationId, operationId))
            return;

        passengerSourceComplete = true;
    }

    public static bool TryDispatchArrival(
        AircraftTurnaroundController aircraft,
        Transform terminalStop,
        PlacedBuilding terminalStopFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers,
        int expectedPassengers,
        out AirportPassengerBusController dispatchedBus)
    {
        dispatchedBus = null;
        if (aircraft == null || terminalStop == null ||
            passengers == null || expectedPassengers <= 0)
            return false;

        AircraftGateRegistry registry =
            FindAnyObjectByType<AircraftGateRegistry>();
        AircraftFlightIdentity identity =
            aircraft.GetComponent<AircraftFlightIdentity>();
        AircraftGate gate = null;

        if (registry == null || identity == null ||
            !identity.IsInitialized || !identity.HasActualGate ||
            !registry.TryGetGate(identity.ActualGateStableId, out gate) ||
            gate == null)
            return false;

        AirportPassengerBusController selectedBus = null;
        float bestDistance = float.MaxValue;
        for (int i = activeBuses.Count - 1; i >= 0; i--)
        {
            AirportPassengerBusController bus = activeBuses[i];
            if (bus == null || !bus.isActiveAndEnabled)
            {
                activeBuses.RemoveAt(i);
                continue;
            }

            if (bus.IsBusy)
                continue;

            float distance =
                (bus.transform.position - gate.transform.position).sqrMagnitude;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                selectedBus = bus;
            }
        }

        if (selectedBus == null ||
            !selectedBus.DispatchArrival(
                aircraft, terminalStop, terminalStopFootprint,
                passengers, expectedPassengers))
            return false;

        dispatchedBus = selectedBus;
        return true;
    }

    private void Update()
    {
        if (state == ShuttleState.Idle)
            return;

        SyncPassengerSource();
        if (!isArrivalOperation &&
            double.IsPositiveInfinity(passengerArrivalDeadline) &&
            assignedAircraft != null &&
            assignedAircraft.AreGroundOperationsCompleted)
        {
            passengerArrivalDeadline =
                GameTimeManager.SimulationTime +
                Mathf.Max(60f, passengerArrivalTimeoutSeconds);
        }

        if (!isArrivalOperation &&
            !double.IsPositiveInfinity(passengerArrivalDeadline) &&
            GameTimeManager.SimulationTime >= passengerArrivalDeadline &&
            assignedPassengers.Count < expectedPassengerCount)
        {
            LogWarning(
                $"Passenger arrival wait expired for flight {assignedOperationId}; " +
                $"continuing with {assignedPassengers.Count}/{expectedPassengerCount} available passenger(s).",
                this);
            expectedPassengerCount = assignedPassengers.Count;
            passengerArrivalDeadline = double.PositiveInfinity;
        }

        switch (state)
        {
            case ShuttleState.DrivingToTerminalStop:
                if (HandleMovementResult())
                {
                    state = ShuttleState.LoadingPassengers;
                    currentStatus = "Waiting for passengers at terminal stop";
                    SelectBusDoorSide(GetPassengerGroupCenter());
                    boardingDoorSideSelected = true;
                    boardingIntervalRemaining = 0f;
                    ReadyAtTerminalStop?.Invoke(this);
                }
                break;

            case ShuttleState.LoadingPassengers:
                UpdatePassengerLoading();
                break;

            case ShuttleState.DrivingToAircraftGate:
                if (HandleMovementResult())
                {
                    state = ShuttleState.UnloadingPassengers;
                    currentStatus = "Unloading passengers at aircraft";
                    SelectBusDoorSide(
                        assignedAircraft != null
                            ? assignedAircraft.transform.position
                            : aircraftStopPoint.position);
                    nextDisembarkingDoorIndex = 0;
                    disembarkingIntervalRemaining = 0f;
                }
                break;

            case ShuttleState.UnloadingPassengers:
                UpdatePassengerUnloading();
                break;

            case ShuttleState.ReturningHome:
                if (HandleMovementResult())
                    CompleteReturnHome();
                break;

            case ShuttleState.DrivingToArrivalAircraftGate:
                if (HandleMovementResult())
                {
                    state = ShuttleState.LoadingArrivingPassengers;
                    currentStatus = "Waiting for arriving passengers at aircraft";
                    SelectBusDoorSide(
                        assignedAircraft != null
                            ? assignedAircraft.transform.position
                            : aircraftStopPoint.position);
                    boardingDoorSideSelected = true;
                    boardingIntervalRemaining = 0f;
                    ReadyAtAircraftGate?.Invoke(this);
                }
                break;

            case ShuttleState.LoadingArrivingPassengers:
                UpdateArrivalPassengerLoading();
                break;

            case ShuttleState.DrivingToArrivalTerminal:
                if (HandleMovementResult())
                {
                    state = ShuttleState.UnloadingArrivingPassengers;
                    currentStatus = "Unloading arriving passengers at terminal";
                    SelectBusDoorSide(
                        terminalPickupBuilding != null
                            ? terminalPickupBuilding.transform.position
                            : terminalPickupPoint.position);
                    nextDisembarkingDoorIndex = 0;
                    disembarkingIntervalRemaining = 0f;
                }
                break;

            case ShuttleState.UnloadingArrivingPassengers:
                UpdateArrivalPassengerUnloading();
                break;

            case ShuttleState.ReturningToArrivalAircraftGate:
                if (HandleMovementResult())
                {
                    state = ShuttleState.LoadingArrivingPassengers;
                    currentStatus = "Waiting for next arriving passenger group";
                    boardingIntervalRemaining = 0f;
                }
                break;
        }

        RefreshRuntimeCounts();
    }

    private void CacheBusDoors()
    {
        leftSideBusDoors.Clear();
        rightSideBusDoors.Clear();

        Transform[] childTransforms = GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < childTransforms.Length; i++)
        {
            Transform child = childTransforms[i];
            if (child == null || child == transform)
                continue;

            string childName = child.name;
            bool isBusDoor =
                string.Equals(childName, "BusDoor", StringComparison.OrdinalIgnoreCase) ||
                childName.StartsWith("BusDoor (", StringComparison.OrdinalIgnoreCase) ||
                childName.StartsWith("BusDoor_", StringComparison.OrdinalIgnoreCase);

            if (!isBusDoor)
                continue;

            // Unity local +X is the vehicle's right-hand side when looking
            // forward along its local +Z axis.
            if (child.localPosition.x < 0f)
                leftSideBusDoors.Add(child);
            else
                rightSideBusDoors.Add(child);
        }

        if (leftSideBusDoors.Count == 0 && rightSideBusDoors.Count == 0)
        {
            LogWarning(
                "No child transforms named BusDoor (or BusDoor_*) were found. " +
                "Passenger boarding will use the legacy bus-centre position.",
                this);
        }
    }

    private Vector3 GetPassengerGroupCenter()
    {
        Vector3 total = Vector3.zero;
        int count = 0;

        for (int i = 0; i < assignedPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = assignedPassengers[i];
            if (passenger == null ||
                passenger.State == AirlinePassengerAgent.JourneyState.OnBus ||
                passenger.State == AirlinePassengerAgent.JourneyState.Completed ||
                passenger.State == AirlinePassengerAgent.JourneyState.Abandoned)
                continue;

            total += passenger.transform.position;
            count++;
        }

        return count > 0 ? total / count : transform.position;
    }

    private void SelectBusDoorSide(Vector3 referencePosition)
    {
        selectedBusDoors.Clear();

        if (leftSideBusDoors.Count == 0 && rightSideBusDoors.Count == 0)
            return;

        float leftDistance = GetAverageDoorDistance(leftSideBusDoors, referencePosition);
        float rightDistance = GetAverageDoorDistance(rightSideBusDoors, referencePosition);

        List<Transform> closestSide =
            leftDistance <= rightDistance ? leftSideBusDoors : rightSideBusDoors;

        for (int i = 0; i < closestSide.Count; i++)
        {
            if (closestSide[i] != null)
                selectedBusDoors.Add(closestSide[i]);
        }

        nextDisembarkingDoorIndex = 0;
    }

    private float GetAverageDoorDistance(
        List<Transform> doors,
        Vector3 referencePosition)
    {
        if (doors.Count == 0)
            return float.MaxValue;

        float totalDistance = 0f;
        int count = 0;
        for (int i = 0; i < doors.Count; i++)
        {
            if (doors[i] == null)
                continue;

            totalDistance +=
                (doors[i].position - referencePosition).sqrMagnitude;
            count++;
        }

        return count > 0 ? totalDistance / count : float.MaxValue;
    }

    /// <summary>
    /// Returns the nearest door on the side selected for this boarding stop.
    /// The coordinator uses this as the passenger's actual walking destination.
    /// </summary>
    public Vector3 GetBoardingDoorPosition(Vector3 passengerPosition)
    {
        Transform door = GetClosestSelectedDoor(passengerPosition);
        return door != null ? door.position : transform.position;
    }

    private Transform GetClosestSelectedDoor(Vector3 position)
    {
        Transform closest = null;
        float bestDistance = float.MaxValue;

        for (int i = 0; i < selectedBusDoors.Count; i++)
        {
            Transform door = selectedBusDoors[i];
            if (door == null)
                continue;

            float distance = (door.position - position).sqrMagnitude;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                closest = door;
            }
        }

        return closest;
    }

    private Transform GetNextSelectedDoor()
    {
        while (nextDisembarkingDoorIndex < selectedBusDoors.Count &&
               selectedBusDoors[nextDisembarkingDoorIndex] == null)
            nextDisembarkingDoorIndex++;

        if (selectedBusDoors.Count == 0)
            return null;

        if (nextDisembarkingDoorIndex >= selectedBusDoors.Count)
            nextDisembarkingDoorIndex = 0;

        Transform door = selectedBusDoors[nextDisembarkingDoorIndex];
        nextDisembarkingDoorIndex =
            (nextDisembarkingDoorIndex + 1) % selectedBusDoors.Count;
        return door;
    }

    private void CacheAircraftDoors()
    {
        aircraftDoors.Clear();
        if (assignedAircraft == null)
            return;

        Transform[] children =
            assignedAircraft.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < children.Length; i++)
        {
            Transform child = children[i];
            if (child == null)
                continue;

            string childName = child.name;
            if (childName == "AircraftDoor" ||
                childName.StartsWith("AircraftDoor (") ||
                childName.StartsWith("AircraftDoor_"))
                aircraftDoors.Add(child);
        }
    }

    private Transform GetClosestAircraftDoor(Vector3 referencePosition)
    {
        Transform closestDoor = null;
        float closestDistanceSquared = float.PositiveInfinity;

        for (int i = 0; i < aircraftDoors.Count; i++)
        {
            Transform door = aircraftDoors[i];
            if (door == null)
                continue;

            float distanceSquared =
                (door.position - referencePosition).sqrMagnitude;
            if (distanceSquared >= closestDistanceSquared)
                continue;

            closestDistanceSquared = distanceSquared;
            closestDoor = door;
        }

        return closestDoor;
    }

    private void SyncPassengerSource()
    {
        if (passengerSource == null)
            return;

        int sourceCount = passengerSource.Count;

        // Both coordinator-owned passenger sources are append-only for the
        // lifetime of a shuttle request. Process only passengers added since
        // the previous sync instead of rescanning the complete list every frame.
        // Reset defensively if a source is ever shortened.
        if (sourceCount < passengerSourceSyncedCount)
            passengerSourceSyncedCount = 0;

        for (int i = passengerSourceSyncedCount; i < sourceCount; i++)
        {
            AirlinePassengerAgent passenger = passengerSource[i];
            if (passenger == null ||
                passenger.FlightOperationId != assignedOperationId ||
                !assignedPassengerSet.Add(passenger))
            {
                continue;
            }

            assignedPassengers.Add(passenger);
            passengerJourneys[passenger] =
                passenger.GetComponent<PassengerJourneyController>();

            SubscribeToPassengerReadiness(passenger);
        }

        passengerSourceSyncedCount = sourceCount;
    }

    private void SubscribeToPassengerReadiness(
        AirlinePassengerAgent passenger)
    {
        if (passenger == null)
            return;

        passenger.ReachedBusStop -= HandlePassengerReachedBusStop;
        passenger.ReachedBusStop += HandlePassengerReachedBusStop;

        // A passenger can reach the stop before the live source is synced.
        // Capture that case so the event-driven queue cannot miss them.
        if (passenger.CanBoardBus)
            QueueReadyPassenger(passenger);
    }

    private void HandlePassengerReachedBusStop(
        AirlinePassengerAgent passenger)
    {
        QueueReadyPassenger(passenger);
    }

    private void QueueReadyPassenger(AirlinePassengerAgent passenger)
    {
        if (passenger == null ||
            !assignedPassengerSet.Contains(passenger) ||
            deliveredPassengers.Contains(passenger) ||
            onboardPassengerSet.Contains(passenger) ||
            !passenger.CanBoardBus ||
            !readyPassengerSet.Add(passenger))
            return;

        readyPassengers.Enqueue(passenger);
    }

    private bool TryGetNextReadyPassenger(
        out AirlinePassengerAgent passengerToBoard)
    {
        while (readyPassengers.Count > 0)
        {
            AirlinePassengerAgent candidate = readyPassengers.Dequeue();
            readyPassengerSet.Remove(candidate);

            if (candidate == null ||
                !assignedPassengerSet.Contains(candidate) ||
                deliveredPassengers.Contains(candidate) ||
                onboardPassengerSet.Contains(candidate) ||
                !candidate.CanBoardBus)
                continue;

            passengerToBoard = candidate;
            return true;
        }

        passengerToBoard = null;
        return false;
    }

    private void UnsubscribeFromPassengerReadiness()
    {
        for (int i = 0; i < assignedPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = assignedPassengers[i];
            if (passenger != null)
                passenger.ReachedBusStop -= HandlePassengerReachedBusStop;
        }

        readyPassengers.Clear();
        readyPassengerSet.Clear();
    }

    private void UpdatePassengerLoading()
    {
        if (onboardPassengers.Count >= PassengerCapacity)
        {
            BeginDriveToAircraft();
            return;
        }

        boardingIntervalRemaining -= GameTimeManager.SimulationDeltaTime;
        if (boardingIntervalRemaining > 0f)
            return;

        if (TryGetNextReadyPassenger(
                out AirlinePassengerAgent passengerToBoard))
        {
            passengerToBoard.PauseWaitingForBusNeedsForBoarding();
            passengerToBoard.BeginBoarding();

            if (!boardingDoorSideSelected)
            {
                SelectBusDoorSide(GetPassengerGroupCenter());
                boardingDoorSideSelected = true;
            }

            Transform boardingDoor =
                GetClosestSelectedDoor(passengerToBoard.transform.position);

            if (passengerToBoard.BoardBus(transform, boardingDoor))
            {
                onboardPassengers.Add(passengerToBoard);
                onboardPassengerSet.Add(passengerToBoard);
                boardingIntervalRemaining = passengerBoardingIntervalSeconds;
            }
            else
            {
                boardingIntervalRemaining = 0.25f;
            }

            if (onboardPassengers.Count >= PassengerCapacity)
            {
                BeginDriveToAircraft();
                return;
            }
        }

        bool allPassengersRegistered =
            assignedPassengers.Count >= expectedPassengerCount;

        if (onboardPassengers.Count > 0 &&
            allPassengersRegistered &&
            !HasPassengersStillApproachingStop())
        {
            BeginDriveToAircraft();
            return;
        }

        if (onboardPassengers.Count == 0 &&
            allPassengersRegistered &&
            !HasAnyPassengerStillExpected())
        {
            CompletePassengerJob(false);
        }
    }

    private bool HasPassengersStillApproachingStop()
    {
        for (int i = 0; i < assignedPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = assignedPassengers[i];
            if (!IsEligibleDeparturePassenger(passenger) ||
                deliveredPassengers.Contains(passenger) ||
                onboardPassengerSet.Contains(passenger))
                continue;

            // Every remaining passenger must be onboard before the bus
            // leaves, unless capacity was reached in UpdatePassengerLoading.
            return true;
        }

        return false;
    }

    private bool HasAnyPassengerStillExpected()
    {
        for (int i = 0; i < assignedPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = assignedPassengers[i];
            if (IsEligibleDeparturePassenger(passenger) &&
                !deliveredPassengers.Contains(passenger) &&
                !onboardPassengerSet.Contains(passenger))
                return true;
        }

        return false;
    }

    private bool IsEligibleDeparturePassenger(AirlinePassengerAgent passenger)
    {
        if (passenger == null ||
            passenger.FlightOperationId != assignedOperationId ||
            passenger.State == AirlinePassengerAgent.JourneyState.OnAircraft ||
            passenger.State == AirlinePassengerAgent.JourneyState.Completed ||
            passenger.State == AirlinePassengerAgent.JourneyState.Abandoned)
            return false;

        if (!passengerJourneys.TryGetValue(
                passenger, out PassengerJourneyController journey))
            return false;

        return journey != null &&
               journey.Direction == PassengerJourneyController.JourneyDirection.Departure;
    }

    private void UpdateArrivalPassengerLoading()
    {
        if (onboardPassengers.Count >= PassengerCapacity)
        {
            BeginDriveToArrivalTerminal();
            return;
        }

        boardingIntervalRemaining -= GameTimeManager.SimulationDeltaTime;
        if (boardingIntervalRemaining > 0f)
            return;

        if (TryGetNextReadyPassenger(
                out AirlinePassengerAgent passengerToBoard))
        {
            passengerToBoard.PauseWaitingForBusNeedsForBoarding();
            passengerToBoard.BeginBoarding();
            if (!boardingDoorSideSelected)
            {
                SelectBusDoorSide(GetPassengerGroupCenter());
                boardingDoorSideSelected = true;
            }

            Transform boardingDoor =
                GetClosestSelectedDoor(passengerToBoard.transform.position);

            if (passengerToBoard.BoardBus(transform, boardingDoor))
            {
                onboardPassengers.Add(passengerToBoard);
                onboardPassengerSet.Add(passengerToBoard);
                boardingIntervalRemaining = passengerBoardingIntervalSeconds;
            }
            else
            {
                boardingIntervalRemaining = 0.25f;
            }
        }

        if (onboardPassengers.Count >= PassengerCapacity)
        {
            BeginDriveToArrivalTerminal();
            return;
        }

        if (!passengerSourceComplete || HasArrivalPassengersStillApproachingStop())
            return;

        if (onboardPassengers.Count > 0)
            BeginDriveToArrivalTerminal();
        else if (AreAllArrivalPassengersAccountedFor())
            CompleteArrivalDelivery();
    }

    private bool HasArrivalPassengersStillApproachingStop()
    {
        for (int i = 0; i < assignedPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = assignedPassengers[i];
            if (passenger == null ||
                deliveredPassengers.Contains(passenger) ||
                onboardPassengerSet.Contains(passenger))
                continue;

            if (passenger.State == AirlinePassengerAgent.JourneyState.Completed ||
                passenger.State == AirlinePassengerAgent.JourneyState.Abandoned)
                continue;

            return true;
        }

        return false;
    }

    private bool AreAllArrivalPassengersAccountedFor()
    {
        for (int i = 0; i < assignedPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = assignedPassengers[i];
            if (passenger == null ||
                deliveredPassengers.Contains(passenger) ||
                passenger.State == AirlinePassengerAgent.JourneyState.Completed ||
                passenger.State == AirlinePassengerAgent.JourneyState.Abandoned)
                continue;

            return false;
        }

        return true;
    }

    private void BeginDriveToArrivalTerminal()
    {
        if (onboardPassengers.Count == 0 ||
            GameTimeManager.SimulationTime < nextArrivalMovementRetryTime)
            return;

        if (terminalPickupPoint == null ||
            !groundVehicleMovement.MoveTo(
                terminalPickupPoint.position,
                terminalPickupPoint,
                terminalPickupBuilding != null
                    ? terminalPickupBuilding.gameObject
                    : null))
        {
            nextArrivalMovementRetryTime =
                GameTimeManager.SimulationTime + 10d;
            LogWarning("Could not start the route to the terminal bus stop for arriving passengers; retrying.", this);
            return;
        }

        nextArrivalMovementRetryTime = 0d;
        state = ShuttleState.DrivingToArrivalTerminal;
        currentStatus = "Driving arriving passengers to terminal";
    }

    private void UpdateArrivalPassengerUnloading()
    {
        if (onboardPassengers.Count == 0)
        {
            if (passengerSourceComplete &&
                AreAllArrivalPassengersAccountedFor())
            {
                CompleteArrivalDelivery();
            }
            else
            {
                BeginNextArrivalPickupTrip();
            }

            return;
        }

        disembarkingIntervalRemaining -= GameTimeManager.SimulationDeltaTime;
        if (disembarkingIntervalRemaining > 0f)
            return;

        AirlinePassengerAgent passenger = onboardPassengers[0];
        if (passenger == null)
        {
            onboardPassengerSet.Remove(passenger);
            onboardPassengers.RemoveAt(0);
            disembarkingIntervalRemaining = 0f;
            return;
        }

        Transform exitDoor = GetNextSelectedDoor();
        Vector3 disembarkPosition = exitDoor != null
            ? exitDoor.position
            : terminalPickupPoint.position;

        if (passenger.DisembarkAtArrivalTerminal(
                disembarkPosition, terminalPickupBuilding))
        {
            onboardPassengers.RemoveAt(0);
            onboardPassengerSet.Remove(passenger);
            deliveredPassengers.Add(passenger);
            passengersDelivered++;
            PassengerDeliveredToTerminal?.Invoke(this, passenger);
            disembarkingIntervalRemaining = passengerDisembarkingIntervalSeconds;
        }
        else
        {
            disembarkingIntervalRemaining = 0.25f;
        }
    }

    private void BeginNextArrivalPickupTrip()
    {
        if (GameTimeManager.SimulationTime < nextArrivalMovementRetryTime)
            return;

        if (aircraftStopPoint == null ||
            assignedGate == null ||
            !groundVehicleMovement.MoveTo(
                aircraftStopPoint.position,
                aircraftStopPoint,
                assignedGate.gameObject))
        {
            nextArrivalMovementRetryTime =
                GameTimeManager.SimulationTime + 10d;
            LogWarning("Could not start the return route to the aircraft for the next arriving passenger group; retrying.", this);
            return;
        }

        nextArrivalMovementRetryTime = 0d;
        state = ShuttleState.ReturningToArrivalAircraftGate;
        currentStatus = "Returning to aircraft for next passenger group";
    }

    private void CompleteArrivalDelivery()
    {
        CompletePassengerJob(true);
    }

    private void CompletePassengerJob(bool arrivingPassengers)
    {
        // Release the bus at its current position before notifying the
        // dispatcher. The dispatcher can immediately assign the next FIFO
        // request without an unnecessary depot round trip.
        state = ShuttleState.Idle;
        currentStatus = "Available for next passenger shuttle";

        if (arrivingPassengers)
            PassengersDeliveredToTerminal?.Invoke(this);
        else
            PassengersDeliveredToAircraft?.Invoke(this);

        AirportPassengerBusDispatcher dispatcher =
            AirportPassengerBusDispatcher.Instance;
        if (dispatcher != null)
            dispatcher.NotifyBusJobCompleted(this);
        else
            ReturnHomeIfIdle();
    }

    /// <summary>
    /// Sends an idle bus home only after the dispatcher has confirmed that
    /// no queued passenger shuttle request is waiting for it.
    /// </summary>
    public void ReturnHomeIfIdle()
    {
        if (state != ShuttleState.Idle || onboardPassengers.Count > 0)
            return;

        FinishAssignment();
        BeginReturnHome();
    }

    private void BeginDriveToAircraft()
    {
        if (onboardPassengers.Count == 0)
            return;

        if (assignedGate == null || aircraftStopPoint == null)
        {
            LogWarning("Cannot reach the aircraft: the assigned gate stop point is missing.", this);
            AirportPassengerBusDispatcher.Instance?.NotifyBusJobFailed(this);
            BeginReturnHome();
            return;
        }

        if (!groundVehicleMovement.MoveTo(
                aircraftStopPoint.position,
                aircraftStopPoint,
                assignedGate.gameObject))
        {
            LogWarning(
                "Could not start the route to the aircraft gate. " +
                groundVehicleMovement.MovementStatus,
                this);
            AirportPassengerBusDispatcher.Instance?.NotifyBusJobFailed(this);
            BeginReturnHome();
            return;
        }

        state = ShuttleState.DrivingToAircraftGate;
        currentStatus = "Driving to aircraft gate";
    }

    private void UpdatePassengerUnloading()
    {
        if (onboardPassengers.Count == 0)
        {
            if (passengersDelivered >= expectedPassengerCount ||
                (assignedPassengers.Count >= expectedPassengerCount &&
                 !HasAnyPassengerStillExpected()))
            {
                CompletePassengerJob(false);
            }
            else
            {
                BeginNextPickupTrip();
            }

            return;
        }

        disembarkingIntervalRemaining -= GameTimeManager.SimulationDeltaTime;
        if (disembarkingIntervalRemaining > 0f)
            return;

        AirlinePassengerAgent passenger = onboardPassengers[0];
        if (passenger == null)
        {
            onboardPassengerSet.Remove(passenger);
            onboardPassengers.RemoveAt(0);
            disembarkingIntervalRemaining = 0f;
            return;
        }

        Transform exitDoor = GetNextSelectedDoor();
        Vector3 busExitPosition = exitDoor != null
            ? exitDoor.position
            : aircraftStopPoint.position;
        Transform aircraftDoor = GetClosestAircraftDoor(busExitPosition);
        Vector3 aircraftDoorPosition = aircraftDoor != null
            ? aircraftDoor.position
            : aircraftStopPoint.position;

        if (passenger.DisembarkAtAircraftGateAndWalk(
                busExitPosition,
                aircraftDoorPosition,
                aircraftGateFootprint))
        {
            onboardPassengers.RemoveAt(0);
            onboardPassengerSet.Remove(passenger);
            deliveredPassengers.Add(passenger);
            passengersDelivered++;
            disembarkingIntervalRemaining = passengerDisembarkingIntervalSeconds;
        }
        else
        {
            disembarkingIntervalRemaining = 0.25f;
        }
    }

    private void BeginNextPickupTrip()
    {
        if (terminalPickupPoint == null ||
            !groundVehicleMovement.MoveTo(
                terminalPickupPoint.position,
                terminalPickupPoint,
                terminalPickupBuilding != null
                    ? terminalPickupBuilding.gameObject
                    : null))
        {
            LogWarning(
                "Could not start the next pickup trip to the terminal bus stop.",
                this);
            BeginReturnHome();
            return;
        }

        state = ShuttleState.DrivingToTerminalStop;
        currentStatus = "Returning to terminal for next passenger group";
    }

    private bool HandleMovementResult()
    {
        if (groundVehicleMovement == null || groundVehicleMovement.IsMoving)
            return false;

        if (groundVehicleMovement.MovementStatus == "Arrived")
            return true;

        if (groundVehicleMovement.MovementStatus.StartsWith("Failed:"))
        {
            if (isArrivalOperation &&
                (state == ShuttleState.DrivingToArrivalTerminal ||
                 state == ShuttleState.ReturningToArrivalAircraftGate))
            {
                if (GameTimeManager.SimulationTime <
                    nextArrivalMovementRetryTime)
                    return false;

                Transform retryTarget =
                    state == ShuttleState.DrivingToArrivalTerminal
                        ? terminalPickupPoint
                        : aircraftStopPoint;
                GameObject retryFootprintOwner =
                    state == ShuttleState.DrivingToArrivalTerminal
                        ? (terminalPickupBuilding != null
                            ? terminalPickupBuilding.gameObject
                            : null)
                        : (assignedGate != null ? assignedGate.gameObject : null);

                if (retryTarget != null &&
                    groundVehicleMovement.MoveTo(
                        retryTarget.position,
                        retryTarget,
                        retryFootprintOwner))
                {
                    nextArrivalMovementRetryTime = 0d;
                    return false;
                }

                nextArrivalMovementRetryTime =
                    GameTimeManager.SimulationTime + 10d;
                return false;
            }

            LogWarning(
                "Passenger bus movement failed: " +
                groundVehicleMovement.MovementStatus,
                this);

            if (isArrivalOperation &&
                state == ShuttleState.DrivingToArrivalAircraftGate)
                ArrivalDispatchFailed?.Invoke(this);

            AirportPassengerBusDispatcher.Instance?.NotifyBusJobFailed(this);
            BeginReturnHome();
        }

        return false;
    }

    private void BeginReturnHome()
    {
        if (homeSpawnPoint == null)
        {
            LogWarning("Cannot return to depot: home spawn point is missing.", this);
            FinishAssignment();
            return;
        }

        if (groundVehicleMovement == null ||
            !groundVehicleMovement.MoveTo(
                homeSpawnPoint.position,
                homeSpawnPoint))
        {
            LogWarning("Could not start the return route to the passenger bus depot.", this);
            FinishAssignment();
            return;
        }

        state = ShuttleState.ReturningHome;
        currentStatus = "Returning to passenger bus depot";
    }

    private void CompleteReturnHome()
    {
        currentStatus = "Idle at passenger bus depot";
        FinishAssignment();
    }

    private void FinishAssignment()
    {
        UnsubscribeFromPassengerReadiness();
        assignedPassengers.Clear();
        assignedPassengerSet.Clear();
        onboardPassengers.Clear();
        onboardPassengerSet.Clear();
        deliveredPassengers.Clear();
        passengerJourneys.Clear();
        passengerSource = null;
        passengerSourceSyncedCount = 0;
        nextRuntimeCountsRefreshTime = 0d;
        expectedPassengerCount = 0;
        passengerArrivalDeadline = double.PositiveInfinity;
        passengerSourceComplete = false;
        nextArrivalMovementRetryTime = 0d;
        isArrivalOperation = false;
        assignedAircraft = null;
        assignedGate = null;
        terminalPickupPoint = null;
        terminalPickupBuilding = null;
        aircraftStopPoint = null;
        aircraftGateFootprint = null;
        assignedOperationId = null;
        state = ShuttleState.Idle;
    }

    /// <summary>
    /// Cancels a shuttle run when its flight has passed the departure grace
    /// period. Passengers are returned to the terminal before the bus goes home.
    /// </summary>
    public void AbortForMissedFlight()
    {
        if (state == ShuttleState.Idle)
            return;

        if (groundVehicleMovement != null)
            groundVehicleMovement.StopMovement();

        Vector3 returnPosition = terminalPickupPoint != null
            ? terminalPickupPoint.position
            : transform.position;

        for (int i = 0; i < onboardPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = onboardPassengers[i];
            if (passenger == null)
                continue;

            Vector3 offset = new Vector3(
                (i % 3 - 1) * 1.5f,
                0f,
                (i / 3) * 1.5f);
            passenger.DisembarkAtAircraftGate(
                returnPosition + offset,
                null);
        }

        onboardPassengers.Clear();
        onboardPassengerSet.Clear();
        deliveredPassengers.Clear();
        passengersDelivered = 0;
        AirportPassengerBusDispatcher.Instance?.NotifyBusJobFailed(this);
        BeginReturnHome();
    }

    private void ClearAssignment()
    {
        if (groundVehicleMovement != null)
            groundVehicleMovement.StopMovement();

        FinishAssignment();
        currentStatus = "Idle";
    }

    private void RefreshRuntimeCounts()
    {
        double now = GameTimeManager.SimulationTime;
        if (now < nextRuntimeCountsRefreshTime)
            return;

        // These values are inspector diagnostics, not simulation inputs.
        // Refresh twice per simulated second rather than scanning passengers
        // every rendered frame.
        nextRuntimeCountsRefreshTime = now + 0.5d;

        int waitingOrApproaching = 0;
        for (int i = 0; i < assignedPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = assignedPassengers[i];
            if (passenger != null &&
                !deliveredPassengers.Contains(passenger) &&
                !onboardPassengerSet.Contains(passenger))
                waitingOrApproaching++;
        }

        passengersWaitingOrApproaching = waitingOrApproaching;
        passengersOnboard = onboardPassengers.Count;
        passengersDelivered = deliveredPassengers.Count;
    }

    private void Log(object message, UnityEngine.Object context = null)
    {
        if (logToConsole)
            Debug.Log(message, context != null ? context : this);
    }

    private void LogWarning(object message, UnityEngine.Object context = null)
    {
        Debug.LogWarning(message, context != null ? context : this);
    }

    private void LogError(object message, UnityEngine.Object context = null)
    {
        Debug.LogError(message, context != null ? context : this);
    }
}