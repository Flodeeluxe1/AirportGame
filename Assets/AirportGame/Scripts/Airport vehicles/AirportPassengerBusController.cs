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
        ReturningHome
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
    private readonly HashSet<AirlinePassengerAgent> deliveredPassengers =
        new HashSet<AirlinePassengerAgent>();
    private readonly HashSet<AirlinePassengerAgent> routedPassengers =
        new HashSet<AirlinePassengerAgent>();
    private readonly HashSet<AirlinePassengerAgent> assignedPassengerSet =
        new HashSet<AirlinePassengerAgent>();
    private readonly Dictionary<AirlinePassengerAgent, double>
        nextPassengerRouteRetryTimes =
            new Dictionary<AirlinePassengerAgent, double>();
    private IReadOnlyList<AirlinePassengerAgent> passengerSource;
    private int expectedPassengerCount;
    private double passengerArrivalDeadline = double.PositiveInfinity;

    private ShuttleState state;
    private AircraftTurnaroundController assignedAircraft;
    private AircraftGate assignedGate;
    private Transform terminalStopPoint;
    private PlacedBuilding terminalStopBuilding;
    private Transform aircraftStopPoint;
    private PlacedBuilding aircraftGateFootprint;
    private Transform homeSpawnPoint;
    private GameObject runtimeHomeAnchor;
    private float boardingIntervalRemaining;
    private float disembarkingIntervalRemaining;

    public event Action<AirportPassengerBusController> ReadyAtTerminalStop;
    public event Action<AirportPassengerBusController> PassengersDeliveredToAircraft;

    public bool IsBusy => state != ShuttleState.Idle;
    public bool IsReadyAtTerminalStop =>
        state == ShuttleState.LoadingPassengers;
    public string CurrentStatus => currentStatus;
    public string AssignedOperationId => assignedOperationId;
    public AircraftTurnaroundController AssignedAircraft => assignedAircraft;
    public int PassengerCapacity => Mathf.Max(1, passengerCapacity);
    public int PassengersOnboard => onboardPassengers.Count;
    public int PassengersDelivered => passengersDelivered;
    public static IReadOnlyList<AirportPassengerBusController> ActiveBuses => activeBuses;

    private void Awake()
    {
        ResolveComponents();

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
    }

    private void OnDisable()
    {
        activeBuses.Remove(this);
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
        Transform terminalStop,
        PlacedBuilding terminalStopFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers,
        int expectedPassengers = 0)
    {
        if (IsBusy || aircraft == null || boardingDesk == null ||
            terminalStop == null || passengers == null ||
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

        aircraftStopPoint = FindChildPoint(
            assignedGate.transform,
            "PassengerBusStopPoint");

        if (aircraftStopPoint == null)
        {
            LogWarning(
                $"Gate '{assignedGate.name}' has no PassengerBusStopPoint child.",
                assignedGate);
            return false;
        }

        assignedAircraft = aircraft;
        assignedOperationId = identity.OperationId;
        terminalStopPoint = terminalStop;
        terminalStopBuilding = terminalStopFootprint;
        aircraftGateFootprint = assignedGate.GetComponentInParent<PlacedBuilding>();

        assignedPassengers.Clear();
        assignedPassengerSet.Clear();
        nextPassengerRouteRetryTimes.Clear();
        onboardPassengers.Clear();
        deliveredPassengers.Clear();
        routedPassengers.Clear();
        passengerSource = passengers;
        expectedPassengerCount = Mathf.Max(passengers.Count, expectedPassengers);
        passengerArrivalDeadline = double.PositiveInfinity;
        SyncPassengerSource();

        if (assignedPassengers.Count == 0)
        {
            ClearAssignment();
            return false;
        }

        if (!groundVehicleMovement.MoveTo(
                terminalStopPoint.position,
                terminalStopPoint,
                terminalStopBuilding != null
                    ? terminalStopBuilding.gameObject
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
        Transform terminalStop,
        PlacedBuilding terminalStopFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers)
    {
        return TryDispatch(
            aircraft,
            boardingDesk,
            terminalStop,
            terminalStopFootprint,
            passengers,
            out _);
    }

    public static bool TryDispatch(
        AircraftTurnaroundController aircraft,
        PlacedBuilding boardingDesk,
        Transform terminalStop,
        PlacedBuilding terminalStopFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers,
        out AirportPassengerBusController dispatchedBus)
    {
        return TryDispatch(
            aircraft, boardingDesk, terminalStop, terminalStopFootprint,
            passengers, passengers != null ? passengers.Count : 0,
            out dispatchedBus);
    }

    public static bool TryDispatch(
        AircraftTurnaroundController aircraft,
        PlacedBuilding boardingDesk,
        Transform terminalStop,
        PlacedBuilding terminalStopFootprint,
        IReadOnlyList<AirlinePassengerAgent> passengers,
        int expectedPassengers,
        out AirportPassengerBusController dispatchedBus)
    {
        dispatchedBus = null;

        if (terminalStop == null || passengers == null ||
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
                (bus.transform.position - terminalStop.position).sqrMagnitude;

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
                terminalStop,
                terminalStopFootprint,
                passengers,
                expectedPassengers))
            return false;

        dispatchedBus = selectedBus;
        return true;
    }

    private void Update()
    {
        if (state == ShuttleState.Idle)
            return;

        SyncPassengerSource();
        if (double.IsPositiveInfinity(passengerArrivalDeadline) &&
            assignedAircraft != null &&
            assignedAircraft.AreGroundOperationsCompleted)
        {
            passengerArrivalDeadline =
                GameTimeManager.SimulationTime +
                Mathf.Max(60f, passengerArrivalTimeoutSeconds);
        }

        if (!double.IsPositiveInfinity(passengerArrivalDeadline) &&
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

        RoutePassengersWhoReachedTerminal();

        switch (state)
        {
            case ShuttleState.DrivingToTerminalStop:
                if (HandleMovementResult())
                {
                    state = ShuttleState.LoadingPassengers;
                    currentStatus = "Waiting for passengers at terminal stop";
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
        }

        RefreshRuntimeCounts();
    }

    private void SyncPassengerSource()
    {
        if (passengerSource == null)
            return;

        for (int i = 0; i < passengerSource.Count; i++)
        {
            AirlinePassengerAgent passenger = passengerSource[i];
            if (passenger == null ||
                passenger.FlightOperationId != assignedOperationId ||
                !assignedPassengerSet.Add(passenger))
                continue;

            assignedPassengers.Add(passenger);
        }
    }

    private void RoutePassengersWhoReachedTerminal()
    {
        // Only release passengers towards the stop while the bus is
        // physically waiting there. During later trips, remaining passengers
        // stay at their gate until the bus returns and is ready again.
        if (state != ShuttleState.LoadingPassengers ||
            terminalStopPoint == null)
            return;

        for (int i = 0; i < assignedPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = assignedPassengers[i];
            if (!IsEligibleDeparturePassenger(passenger) ||
                deliveredPassengers.Contains(passenger) ||
                onboardPassengers.Contains(passenger))
                continue;

            if (passenger.State == AirlinePassengerAgent.JourneyState.WalkingToBusStop ||
                passenger.State == AirlinePassengerAgent.JourneyState.WaitingForBus)
            {
                routedPassengers.Add(passenger);
                nextPassengerRouteRetryTimes.Remove(passenger);
                continue;
            }

            PassengerJourneyController journey =
                passenger.GetComponent<PassengerJourneyController>();
            bool approachingBoardingGate =
                passenger.State == AirlinePassengerAgent.JourneyState.WalkingToTerminal &&
                journey != null &&
                journey.CurrentStage ==
                    PassengerJourneyController.JourneyStage.TravellingToBoardingGate;
            bool alreadyAtBoardingGate =
                passenger.State == AirlinePassengerAgent.JourneyState.AtTerminal &&
                journey != null &&
                journey.CurrentStage ==
                    PassengerJourneyController.JourneyStage.AtBoardingGate;

            if (!approachingBoardingGate && !alreadyAtBoardingGate)
            {
                routedPassengers.Remove(passenger);
                nextPassengerRouteRetryTimes.Remove(passenger);
                continue;
            }

            // Intercept the gate-bound walk while it is still in progress.
            // If the shuttle-stop route fails, retry it after a short delay.
            routedPassengers.Remove(passenger);
            if (nextPassengerRouteRetryTimes.TryGetValue(
                    passenger, out double retryAt) &&
                GameTimeManager.SimulationTime < retryAt)
                continue;

            if (!pedestrianPathfinder.TryFindBusStopWaitingPosition(
                    terminalStopPoint.position,
                    UnityEngine.Random.Range(-2.5f, 2.5f),
                    UnityEngine.Random.Range(1.1f, 2.2f),
                    8,
                    out Vector3 waitingPosition))
            {
                nextPassengerRouteRetryTimes[passenger] =
                    GameTimeManager.SimulationTime + 10d;
                continue;
            }

            if (passenger.WalkToAirportShuttleStop(
                    waitingPosition,
                    terminalStopBuilding))
            {
                routedPassengers.Add(passenger);
                nextPassengerRouteRetryTimes.Remove(passenger);
            }
            else
            {
                nextPassengerRouteRetryTimes[passenger] =
                    GameTimeManager.SimulationTime + 10d;
            }
        }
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

        AirlinePassengerAgent passengerToBoard = null;

        for (int i = 0; i < assignedPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = assignedPassengers[i];
            if (passenger != null &&
                !deliveredPassengers.Contains(passenger) &&
                !onboardPassengers.Contains(passenger) &&
                passenger.CanBoardBus)
            {
                passengerToBoard = passenger;
                break;
            }
        }

        if (passengerToBoard != null)
        {
            passengerToBoard.PauseWaitingForBusNeedsForBoarding();
            passengerToBoard.BeginBoarding();

            if (passengerToBoard.BoardBus(transform))
            {
                onboardPassengers.Add(passengerToBoard);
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
            PassengersDeliveredToAircraft?.Invoke(this);
            BeginReturnHome();
        }
    }

    private bool HasPassengersStillApproachingStop()
    {
        for (int i = 0; i < assignedPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = assignedPassengers[i];
            if (!IsEligibleDeparturePassenger(passenger) ||
                deliveredPassengers.Contains(passenger) ||
                onboardPassengers.Contains(passenger))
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
                !onboardPassengers.Contains(passenger))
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

        PassengerJourneyController journey =
            passenger.GetComponent<PassengerJourneyController>();

        return journey != null &&
               journey.Direction == PassengerJourneyController.JourneyDirection.Departure;
    }

    private void BeginDriveToAircraft()
    {
        if (onboardPassengers.Count == 0)
            return;

        if (assignedGate == null || aircraftStopPoint == null)
        {
            LogWarning("Cannot reach the aircraft: the assigned gate stop point is missing.", this);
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
                PassengersDeliveredToAircraft?.Invoke(this);
                BeginReturnHome();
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
            onboardPassengers.RemoveAt(0);
            disembarkingIntervalRemaining = 0f;
            return;
        }

        if (!pedestrianPathfinder.TryFindBusStopWaitingPosition(
                aircraftStopPoint.position,
                UnityEngine.Random.Range(-2.5f, 2.5f),
                UnityEngine.Random.Range(1.1f, 2.2f),
                8,
                out Vector3 passengerDisembarkPosition))
        {
            disembarkingIntervalRemaining = 0.25f;
            return;
        }

        if (passenger.DisembarkAtAircraftGate(
                passengerDisembarkPosition,
                aircraftGateFootprint))
        {
            onboardPassengers.RemoveAt(0);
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
        if (terminalStopPoint == null ||
            !groundVehicleMovement.MoveTo(
                terminalStopPoint.position,
                terminalStopPoint,
                terminalStopBuilding != null
                    ? terminalStopBuilding.gameObject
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
            LogWarning(
                "Passenger bus movement failed: " +
                groundVehicleMovement.MovementStatus,
                this);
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
        assignedPassengers.Clear();
        assignedPassengerSet.Clear();
        nextPassengerRouteRetryTimes.Clear();
        onboardPassengers.Clear();
        deliveredPassengers.Clear();
        routedPassengers.Clear();
        passengerSource = null;
        expectedPassengerCount = 0;
        passengerArrivalDeadline = double.PositiveInfinity;
        assignedAircraft = null;
        assignedGate = null;
        terminalStopPoint = null;
        terminalStopBuilding = null;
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

        Vector3 returnPosition = terminalStopPoint != null
            ? terminalStopPoint.position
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
        deliveredPassengers.Clear();
        passengersDelivered = 0;
        BeginReturnHome();
    }

    private void ClearAssignment()
    {
        if (groundVehicleMovement != null)
            groundVehicleMovement.StopMovement();

        FinishAssignment();
        currentStatus = "Idle";
    }

    private static Transform FindChildPoint(Transform root, string pointName)
    {
        if (root == null)
            return null;

        if (root.name == pointName)
            return root;

        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindChildPoint(root.GetChild(i), pointName);
            if (found != null)
                return found;
        }

        return null;
    }

    private void RefreshRuntimeCounts()
    {
        int waitingOrApproaching = 0;
        for (int i = 0; i < assignedPassengers.Count; i++)
        {
            AirlinePassengerAgent passenger = assignedPassengers[i];
            if (passenger != null &&
                !deliveredPassengers.Contains(passenger) &&
                !onboardPassengers.Contains(passenger))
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