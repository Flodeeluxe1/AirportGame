using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Calculates passenger demand for scheduled passenger flights.
/// </summary>
[DisallowMultipleComponent]
public class PassengerCoordinator : MonoBehaviour
{
    private const double MissedFlightGracePeriodSeconds = 30.0 * 60.0;
    [Header("Demand Settings")]
    [SerializeField, Range(0f, 1f)] private float baseOccupancy = 0.30f;
    [SerializeField] private float minimumRandomVariation = 0.85f;
    [SerializeField] private float maximumRandomVariation = 1.15f;
    [SerializeField] private bool logToConsole;

    [Header("Passenger Transport Distribution")]
    [Min(0f)] [SerializeField] private float trainTransportWeight = 1f;
    [Min(0f)] [SerializeField] private float busTransportWeight = 1f;
    [Min(0f)] [SerializeField] private float undergroundTransportWeight = 1f;
    [Min(0f)] [SerializeField] private float carTransportWeight = 1f;
    [Min(1)] [SerializeField] private int busCapacityPerDeparture = 50;
    [Min(1)] [SerializeField] private int targetHourlyPassengerDemand = 150;
    [Min(1)] [SerializeField] private int targetParkingSpaceCount = 20;
    [Min(0f)] [SerializeField] private float passengerCarParkingFeePerMinute;
    [Min(0.01f)] [SerializeField] private float referenceParkingCost = 5f;

    private ParkingSpace[] cachedParkingSpaces;
    private bool parkingSpaceCacheDirty = true;
    private bool parkingOccupancyDirty = true;
    private int cachedParkingSpaceCount;
    private int cachedOccupiedParkingSpaceCount;
    private int busPassengersTransported;
    private int carPassengersTransported;
    private double cumulativeBusPeakLoadRatio;
    private int completedBusLoadMeasurements;
    private float lastBusPeakLoadPercent;
    private readonly Dictionary<BusController, int> busPeakLoads =
        new Dictionary<BusController, int>();
    private double cumulativeBusWaitSeconds;
    private int completedBusWaitMeasurements;
    private readonly Dictionary<AirlinePassengerAgent, double> busWaitStartTimes =
        new Dictionary<AirlinePassengerAgent, double>();
    private readonly Dictionary<string, int> pendingOutgoingBusPassengerCounts =
        new Dictionary<string, int>();
    private readonly Dictionary<string, string> pendingOutgoingBusGateIds =
        new Dictionary<string, string>();
    private readonly Dictionary<string, double> pendingOutgoingBusQueueStartTimes =
        new Dictionary<string, double>();
    private readonly Queue<string> pendingOutgoingBusOperationIds =
        new Queue<string>();
    private readonly HashSet<string> pendingOutgoingBusQueuedOperationIds =
        new HashSet<string>();
    private readonly HashSet<string> missedFlightOperationIds =
        new HashSet<string>();
    private readonly HashSet<string> checkInClosedOperationIds =
        new HashSet<string>();

    public event System.Action TransportStatisticsChanged;
    public int BusPassengersTransported => busPassengersTransported;
    public int CarPassengersTransported => carPassengersTransported;
    public int TotalPassengersTransported => busPassengersTransported + carPassengersTransported;
    public float BusModeSharePercent => TotalPassengersTransported > 0
        ? busPassengersTransported * 100f / TotalPassengersTransported
        : 0f;
    public float CarModeSharePercent => TotalPassengersTransported > 0
        ? carPassengersTransported * 100f / TotalPassengersTransported
        : 0f;
    public float AverageBusPeakLoadPercent => completedBusLoadMeasurements > 0
        ? (float)(cumulativeBusPeakLoadRatio / completedBusLoadMeasurements * 100.0)
        : 0f;
    public float LastBusPeakLoadPercent => lastBusPeakLoadPercent;
    public int CompletedBusLoadMeasurements => completedBusLoadMeasurements;
    public int WaitingForBusPassengers
    {
        get
        {
            int count = waitingReturnPassengerSet.Count;
            foreach (KeyValuePair<string, int> pair in pendingOutgoingBusPassengerCounts)
                count += Mathf.Max(0, pair.Value);
            return count;
        }
    }
    public int TotalParkingSpaces
    {
        get
        {
            EnsureParkingSpaceCache();
            return cachedParkingSpaceCount;
        }
    }
    public int OccupiedParkingSpaces
    {
        get
        {
            if (parkingOccupancyDirty)
                RefreshParkingSpaceCache();
            return cachedOccupiedParkingSpaceCount;
        }
    }
    public float AverageBusWaitMinutes =>
        completedBusWaitMeasurements > 0
            ? (float)(cumulativeBusWaitSeconds / completedBusWaitMeasurements / 60.0)
            : 0f;

    [Header("Airline Bus Transport")]
    [SerializeField] private GameObject airlinePassengerPrefab;
    [SerializeField] private ScheduledAircraftSpawner scheduledAircraftSpawner;
    [SerializeField] private BusSpawner busSpawner;
    [SerializeField] private PublicTransportManager publicTransportManager;
    [SerializeField] private TrafficTestSpawner trafficSpawner;
    [SerializeField] private GameObject airlinePassengerCarPrefab;
    [SerializeField] private GridManager gridManager;
    [SerializeField] private RoadNetwork roadNetwork;

    private Vector3 cachedPassengerRoadsideDropoffPosition;
    private bool hasCachedPassengerRoadsideDropoffPosition;
    private int cachedRoadTopologyVersion = -1;
    [SerializeField] private AircraftGateRegistry gateRegistry;
    [SerializeField] private PedestrianPathfinder pedestrianPathfinder;
    [Tooltip("Reference point used to choose the closest terminal passenger bus stop. Defaults to this coordinator's transform when left empty.")]
    [SerializeField] private Transform terminalCentralPoint;

    private readonly List<ScheduledPassengerFlight> dispatchFlights =
        new List<ScheduledPassengerFlight>();
    private readonly Dictionary<string, int> bookedPassengerCounts =
        new Dictionary<string, int>();
    private readonly Dictionary<string, int> registeredPassengerCounts =
        new Dictionary<string, int>();
    private readonly Dictionary<string, FlightOperationType> registeredOperationTypes =
        new Dictionary<string, FlightOperationType>();
    private readonly Dictionary<string, PassengerBaggageAssignmentManifest> outgoingPassengerBaggageAssignments =
        new Dictionary<string, PassengerBaggageAssignmentManifest>();
    private readonly Dictionary<string, PassengerBaggageAssignmentManifest> incomingPassengerBaggageAssignments =
        new Dictionary<string, PassengerBaggageAssignmentManifest>();
    private readonly Dictionary<string, BaggageZone> incomingBaggageClaimZonesByOperationId =
        new Dictionary<string, BaggageZone>();
    private readonly Dictionary<string, PendingCheckedBaggageTransfer> pendingCheckedBaggageTransfers =
        new Dictionary<string, PendingCheckedBaggageTransfer>();
    private readonly Dictionary<string, int> registeredIncomingPassengerCounts =
        new Dictionary<string, int>();
    private readonly Dictionary<string, int> spawnedOutgoingCarPassengerCounts =
        new Dictionary<string, int>();
    private readonly HashSet<string> outgoingCarDispatchProcessedOperationIds =
        new HashSet<string>();
    private readonly List<ScheduledPassengerFlight> registrationFlights =
        new List<ScheduledPassengerFlight>();
    private readonly HashSet<string> currentRegistrationIds =
        new HashSet<string>();
    private GameTimeManager subscribedGameTimeManager;
    private bool subscribedToScheduleReload;
    private readonly Dictionary<string, List<AirlinePassengerAgent>> terminalPassengersByOperationId =
        new Dictionary<string, List<AirlinePassengerAgent>>();
    private readonly HashSet<string> boardingReadyOperationIds =
        new HashSet<string>();
    private readonly HashSet<string> airportShuttleOperationsByOperationId =
        new HashSet<string>();
    private readonly HashSet<string> airportShuttleReadyOperationIds =
        new HashSet<string>();
    private readonly Dictionary<BusController, List<BusPassengerRecord>> busManifests =
        new Dictionary<BusController, List<BusPassengerRecord>>();
    private readonly Queue<AirlinePassengerAgent> waitingReturnPassengers =
        new Queue<AirlinePassengerAgent>();
    private readonly HashSet<AirlinePassengerAgent> waitingReturnPassengerSet =
        new HashSet<AirlinePassengerAgent>();
    private readonly Dictionary<BusController, List<AirlinePassengerAgent>> returnPassengersByBus =
        new Dictionary<BusController, List<AirlinePassengerAgent>>();
    private readonly HashSet<AirlinePassengerAgent> queuedForBusDisembarking =
        new HashSet<AirlinePassengerAgent>();
    private readonly HashSet<BusController> subscribedBuses =
        new HashSet<BusController>();
    private readonly HashSet<AirlinePassengerAgent> walkingToBusStopPassengers =
        new HashSet<AirlinePassengerAgent>();
    private readonly Queue<IncomingCarPickupGroup> pendingIncomingCarPickups =
        new Queue<IncomingCarPickupGroup>();
    private readonly Dictionary<TrafficTestVehicle, IncomingCarPickupGroup> incomingCarGroupsByVehicle =
        new Dictionary<TrafficTestVehicle, IncomingCarPickupGroup>();
    private readonly Dictionary<TrafficTestVehicle, OutgoingCarDropoffGroup> outgoingCarGroupsByVehicle =
        new Dictionary<TrafficTestVehicle, OutgoingCarDropoffGroup>();
    private readonly Dictionary<AirlinePassengerAgent, IncomingCarPickupGroup> incomingCarGroupsByPassenger =
        new Dictionary<AirlinePassengerAgent, IncomingCarPickupGroup>();
    private readonly Dictionary<AirlinePassengerAgent, PlacedBuilding>
        incomingCarPassengerSourceFootprints =
            new Dictionary<AirlinePassengerAgent, PlacedBuilding>();
    private bool spawningIncomingCar;
    private bool busSpawnerSubscribed;

    private readonly Dictionary<AirlinePassengerAgent, IncomingPassengerRoute>
        incomingPassengersWaitingForBaggage =
            new Dictionary<AirlinePassengerAgent, IncomingPassengerRoute>();

    private readonly Queue<IncomingPassengerSpawnJob> incomingPassengerSpawnJobs =
        new Queue<IncomingPassengerSpawnJob>();
    private IncomingPassengerSpawnJob activeIncomingPassengerSpawnJob;
    private float incomingPassengerSpawnIntervalRemaining;
    private readonly Dictionary<string, IncomingPassengerSpawnJob>
        pendingArrivalAirportShuttleJobs =
            new Dictionary<string, IncomingPassengerSpawnJob>();
    private readonly Dictionary<string, AirportPassengerBusController>
        arrivalAirportShuttleBusesByOperationId =
            new Dictionary<string, AirportPassengerBusController>();
    private readonly Dictionary<AirlinePassengerAgent, IncomingPassengerRoute>
        incomingPassengersOnAirportShuttle =
            new Dictionary<AirlinePassengerAgent, IncomingPassengerRoute>();

    private readonly Queue<OutgoingPassengerBoardingJob> outgoingPassengerBoardingJobs =
        new Queue<OutgoingPassengerBoardingJob>();
    private OutgoingPassengerBoardingJob activeOutgoingPassengerBoardingJob;
    private float outgoingPassengerBoardingIntervalRemaining;
    private readonly Dictionary<string, PendingAirportShuttleBoarding>
        pendingAirportShuttleBoardings =
            new Dictionary<string, PendingAirportShuttleBoarding>();
    private readonly List<string> pendingAirportShuttleOperationIds =
        new List<string>();
    private double nextPendingShuttleRetryScanSimulationTime;
    private double nextShuttleDeadlineScanSimulationTime;
    private double nextQueuedBoardingDeadlineScanSimulationTime;
    private readonly Dictionary<string, OutgoingPassengerBoardingJob>
        airportShuttleBoardingJobsByOperationId =
            new Dictionary<string, OutgoingPassengerBoardingJob>();
    private readonly Dictionary<string, AirportPassengerBusController>
        airportShuttleBusesByOperationId =
            new Dictionary<string, AirportPassengerBusController>();

    private sealed class OutgoingPassengerBoardingJob
    {
        public AircraftTurnaroundController Turnaround;
        public Transform AircraftTransform;
        public Transform[] AircraftDoors;
        public string OperationId;
        public int RequestedPassengerCount;
        public double BoardingDeadlineSimulationTime;
        public readonly List<AirlinePassengerAgent> Passengers =
            new List<AirlinePassengerAgent>();
        public readonly HashSet<AirlinePassengerAgent> AddedPassengers =
            new HashSet<AirlinePassengerAgent>();
        public int BoardedCount;
        public int LastCollectedTerminalPassengerIndex;
    }

    private sealed class PendingAirportShuttleBoarding
    {
        public AircraftTurnaroundController Turnaround;
        public PlacedBuilding BoardingDesk;
        public OutgoingPassengerBoardingJob BoardingJob;
        public double NextRetrySimulationTime;
        public bool LoggedDispatchUnavailable;
    }

    private sealed class IncomingPassengerSpawnJob
    {
        public AircraftTurnaroundController Turnaround;
        public string OperationId;
        public string FlightNumber;
        public int PassengerCount;
        public int CarPassengerCount;
        public readonly List<AirlinePassengerAgent> CarPassengers =
            new List<AirlinePassengerAgent>();
        public readonly List<AirlinePassengerAgent> Passengers =
            new List<AirlinePassengerAgent>();
        public bool UsesAirportPassengerShuttle;
        public AirportPassengerBusController ArrivalBus;
        public Transform GatePassengerBusStopPoint;
        public PlacedBuilding TerminalPassengerBusStop;
        public int NextPassengerIndex;
        public int SpawnedCount;
        public int RoutedCount;
        public int FailedCount;
        public bool[] PassengerBaggageAssignments;
        public BaggageZone BaggageClaimZone;
        public bool SpawnCompleted;
        public int NextCarPassengerToQueue;
        public AircraftGate Gate;
        public Transform[] AircraftDoors;
        public PlacedBuilding GateFootprint;
        public PlacedBuilding FirstStop;
    }


    private sealed class IncomingPassengerRoute
    {
        public IncomingPassengerSpawnJob Job;
        public bool IsCarPassenger;
        public bool HasPassengerBaggage;
    }

    private sealed class IncomingCarPickupGroup
    {
        public readonly List<AirlinePassengerAgent> Passengers =
            new List<AirlinePassengerAgent>();
        public AircraftGate Gate;
        public PlacedBuilding GateFootprint;
        public TrafficTestVehicle Vehicle;
        public int BoardedCount;
    }

    private sealed class OutgoingCarDropoffGroup
    {
        public string OperationId;
        public AircraftGate Gate;
        public PlacedBuilding GateFootprint;
        public int PassengerCount;
        public TrafficTestVehicle Vehicle;
        public bool PassengersSpawned;
    }

    private sealed class BusPassengerRecord
    {
        public AirlinePassengerAgent Agent;
        public string GateStableId;
    }

    private sealed class PassengerBaggageAssignmentManifest
    {
        public bool[] Assignments;
        public int NextPassengerIndex;
    }

    private sealed class PendingCheckedBaggageTransfer
    {
        public ScheduledPassengerFlight Flight;
        public AircraftGate Gate;
    }

    public float PassengerCarParkingFeePerMinute => passengerCarParkingFeePerMinute;
    public PublicTransportManager TransportManager => publicTransportManager;
    private int EffectiveBusCapacityPerDeparture =>
        busSpawner != null
            ? Mathf.Max(1, busSpawner.PassengerCapacityPerBus)
            : Mathf.Max(1, busCapacityPerDeparture);

    public float BusServiceCapacityPerHour =>
        publicTransportManager != null
            ? publicTransportManager.GetServiceCapacityPerHour(
                PassengerIdentity.TransportMode.Bus, EffectiveBusCapacityPerDeparture)
            : 0f;
    public float TrainServiceCapacityPerHour =>
        publicTransportManager != null
            ? publicTransportManager.TrainCapacityPerHour
            : 0f;
    public float UndergroundServiceCapacityPerHour =>
        publicTransportManager != null
            ? publicTransportManager.UndergroundCapacityPerHour
            : 0f;

    public void SetPassengerCarParkingFeePerMinute(float feePerMinute)
    {
        float updatedFee = Mathf.Max(0f, feePerMinute);
        if (Mathf.Approximately(passengerCarParkingFeePerMinute, updatedFee))
            return;

        passengerCarParkingFeePerMinute = updatedFee;
        NotifyTransportStatisticsChanged();
    }

    private void NotifyTransportStatisticsChanged()
    {
        TransportStatisticsChanged?.Invoke();
    }

    private void EnsureParkingSpaceCache()
    {
        if (parkingSpaceCacheDirty || cachedParkingSpaces == null)
        {
            cachedParkingSpaces = FindObjectsByType<ParkingSpace>();
            cachedParkingSpaceCount = cachedParkingSpaces.Length;
            parkingSpaceCacheDirty = false;
        }
    }

    private void RefreshParkingSpaceCache()
    {
        EnsureParkingSpaceCache();
        int occupied = 0;
        for (int i = 0; i < cachedParkingSpaces.Length; i++)
        {
            ParkingSpace space = cachedParkingSpaces[i];
            if (space != null && (space.IsOccupied || space.IsReserved))
                occupied++;
        }

        cachedOccupiedParkingSpaceCount = occupied;
        parkingOccupancyDirty = false;
    }

    private static PassengerCoordinator instance;
    private GameTimeManager simulationStepGameTimeManager;
    private const float SimulationUpdateIntervalSeconds = 0.1f;
    private float simulationUpdateAccumulator;

    public static PassengerCoordinator Instance
    {
        get
        {
            if (instance == null)
                instance = FindAnyObjectByType<PassengerCoordinator>();
            return instance;
        }
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Debug.LogError("Only one PassengerCoordinator may be active.", this);
            enabled = false;
            return;
        }

        instance = this;
    }

    private void Update()
    {
        EnsureSimulationStepSubscription();
        if (simulationStepGameTimeManager == null)
            UpdateSimulation(GameTimeManager.SimulationDeltaTime);
    }

    private void SubscribeToSimulationSteps()
    {
        EnsureSimulationStepSubscription();
    }

    private void EnsureSimulationStepSubscription()
    {
        GameTimeManager currentManager = GameTimeManager.Instance;
        if (simulationStepGameTimeManager == currentManager)
            return;

        if (simulationStepGameTimeManager != null)
            simulationStepGameTimeManager.SimulationStepAdvanced -= HandleSimulationStepAdvanced;

        simulationStepGameTimeManager = currentManager;
        if (simulationStepGameTimeManager != null)
            simulationStepGameTimeManager.SimulationStepAdvanced += HandleSimulationStepAdvanced;
    }

    private void UnsubscribeFromSimulationSteps()
    {
        if (simulationStepGameTimeManager != null)
            simulationStepGameTimeManager.SimulationStepAdvanced -= HandleSimulationStepAdvanced;
        simulationStepGameTimeManager = null;
    }

    private void HandleSimulationStepAdvanced(float stepDeltaTime)
    {
        simulationUpdateAccumulator += stepDeltaTime;
        while (simulationUpdateAccumulator >= SimulationUpdateIntervalSeconds)
        {
            simulationUpdateAccumulator -= SimulationUpdateIntervalSeconds;
            UpdateSimulation(SimulationUpdateIntervalSeconds);
        }
    }

    private void UpdateSimulation(float deltaGameSeconds)
    {

        if (activeIncomingPassengerSpawnJob == null &&
            incomingPassengerSpawnJobs.Count > 0)
        {
            activeIncomingPassengerSpawnJob = incomingPassengerSpawnJobs.Dequeue();
            incomingPassengerSpawnIntervalRemaining = 1f;
        }

        if (activeIncomingPassengerSpawnJob != null)
        {
            incomingPassengerSpawnIntervalRemaining -= deltaGameSeconds;
            const int maxSpawnsPerUpdate = 32;
            for (int i = 0; i < maxSpawnsPerUpdate &&
                            activeIncomingPassengerSpawnJob != null &&
                            incomingPassengerSpawnIntervalRemaining <= 0f; i++)
            {
                SpawnNextIncomingPassenger(activeIncomingPassengerSpawnJob);
                if (activeIncomingPassengerSpawnJob != null &&
                    activeIncomingPassengerSpawnJob.NextPassengerIndex >=
                    activeIncomingPassengerSpawnJob.PassengerCount)
                {
                    CompleteIncomingPassengerSpawnJob();
                }

                if (activeIncomingPassengerSpawnJob != null)
                    incomingPassengerSpawnIntervalRemaining += 1f;
                else if (incomingPassengerSpawnJobs.Count > 0)
                {
                    activeIncomingPassengerSpawnJob = incomingPassengerSpawnJobs.Dequeue();
                    incomingPassengerSpawnIntervalRemaining += 1f;
                }
            }
        }

        ProcessPendingAirportShuttleBoardings();
        ProcessAirportShuttleBoardingTimeouts();
        ProcessQueuedPassengerBoardingJobs();
        ProcessOutgoingPassengerBoarding(deltaGameSeconds);
    }

    private static double GetScheduledDepartureGraceDeadline(
        AircraftTurnaroundController turnaround)
    {
        if (turnaround == null)
            return double.PositiveInfinity;

        AircraftFlightIdentity identity =
            turnaround.GetComponent<AircraftFlightIdentity>();
        if (identity == null || !identity.IsInitialized ||
            identity.Definition == null)
            return double.PositiveInfinity;

        const double secondsPerDay = 86400.0;
        double scheduledDepartureTime =
            identity.ScheduledDayIndex * secondsPerDay +
            (identity.PlannedStartMinute +
             identity.Definition.TurnaroundMinutes) * 60.0;

        return scheduledDepartureTime + MissedFlightGracePeriodSeconds;
    }

    private void ProcessQueuedPassengerBoardingJobs()
    {
        double now = GameTimeManager.SimulationTime;
        if (outgoingPassengerBoardingJobs.Count == 0 ||
            now < nextQueuedBoardingDeadlineScanSimulationTime)
            return;

        nextQueuedBoardingDeadlineScanSimulationTime = now + 1d;
        int queuedCount = outgoingPassengerBoardingJobs.Count;
        for (int i = 0; i < queuedCount; i++)
        {
            OutgoingPassengerBoardingJob job =
                outgoingPassengerBoardingJobs.Dequeue();

            if (!double.IsPositiveInfinity(job.BoardingDeadlineSimulationTime) &&
                now >= job.BoardingDeadlineSimulationTime)
            {
                HandleMissedFlightBoardingTimeout(job, false);
                continue;
            }

            outgoingPassengerBoardingJobs.Enqueue(job);
        }
    }

    private void ProcessOutgoingPassengerBoarding(float deltaGameSeconds)
    {
        if (activeOutgoingPassengerBoardingJob == null)
        {
            if (outgoingPassengerBoardingJobs.Count == 0)
                return;

            activeOutgoingPassengerBoardingJob =
                outgoingPassengerBoardingJobs.Dequeue();
            outgoingPassengerBoardingIntervalRemaining = 1f;
        }

        OutgoingPassengerBoardingJob job =
            activeOutgoingPassengerBoardingJob;

        CollectPassengersForBoarding(job);

        if (!double.IsPositiveInfinity(job.BoardingDeadlineSimulationTime) &&
            GameTimeManager.SimulationTime >=
            job.BoardingDeadlineSimulationTime)
        {
            HandleMissedFlightBoardingTimeout(job, true);
            return;
        }

        outgoingPassengerBoardingIntervalRemaining -= deltaGameSeconds;
        const int maxBoardingsPerUpdate = 32;
        for (int i = 0; i < maxBoardingsPerUpdate &&
                        activeOutgoingPassengerBoardingJob == job &&
                        job.BoardedCount < job.RequestedPassengerCount &&
                        outgoingPassengerBoardingIntervalRemaining <= 0f; i++)
        {
            // Board anyone who has reached the terminal. A passenger still
            // travelling through the terminal must not hold up others.
            AirlinePassengerAgent passenger = null;
            for (int j = 0; j < job.Passengers.Count; j++)
            {
                AirlinePassengerAgent candidate = job.Passengers[j];
                if (candidate != null &&
                    candidate.State == AirlinePassengerAgent.JourneyState.AtTerminal)
                {
                    passenger = candidate;
                    break;
                }
            }

            if (passenger == null)
            {
                outgoingPassengerBoardingIntervalRemaining = 0f;
                return;
            }

            Transform aircraftDoor = GetClosestAircraftDoor(
                job.AircraftDoors, passenger.transform.position);
            if (!passenger.BoardAircraft(job.AircraftTransform, aircraftDoor))
            {
                outgoingPassengerBoardingIntervalRemaining = 0f;
                return;
            }

            job.BoardedCount++;
            if (job.BoardedCount >= job.RequestedPassengerCount)
            {
                CompleteOutgoingPassengerBoardingJob(job);
                return;
            }

            outgoingPassengerBoardingIntervalRemaining += 1f;
        }
    }

    private void CompleteOutgoingPassengerBoardingJob(
        OutgoingPassengerBoardingJob job)
    {
        if (job == null)
            return;

        if (job.Turnaround != null)
            job.Turnaround.CompleteExternalBoarding();

        terminalPassengersByOperationId.Remove(job.OperationId);
        boardingReadyOperationIds.Remove(job.OperationId);

        if (activeOutgoingPassengerBoardingJob == job)
            activeOutgoingPassengerBoardingJob = null;

        if (outgoingPassengerBoardingJobs.Count > 0)
        {
            activeOutgoingPassengerBoardingJob =
                outgoingPassengerBoardingJobs.Dequeue();
            outgoingPassengerBoardingIntervalRemaining = 1f;
        }
    }

    private void HandleMissedFlightBoardingTimeout(
        OutgoingPassengerBoardingJob job,
        bool isActiveJob)
    {
        if (job == null)
            return;

        int boardedCount = Mathf.Max(0, job.BoardedCount);
        ReturnMissedFlightPassengers(job);

        if (job.Turnaround != null)
        {
            AircraftStats stats = job.Turnaround.GetComponent<AircraftStats>();
            if (stats != null)
                stats.SetOutgoingPassengers(boardedCount);
        }

        bookedPassengerCounts[job.OperationId] = boardedCount;

        if (logToConsole)
        {
            Debug.Log(
                $"PassengerCoordinator: Flight {job.OperationId} reached its 30-minute boarding limit. {boardedCount} passenger(s) boarded; remaining passengers are returning by their assigned transport.",
                job.Turnaround);
        }

        if (isActiveJob)
            CompleteOutgoingPassengerBoardingJob(job);
        else
            CompleteQueuedOutgoingPassengerBoardingJob(job);
    }

    private void CompleteQueuedOutgoingPassengerBoardingJob(
        OutgoingPassengerBoardingJob job)
    {
        if (job == null)
            return;

        if (job.Turnaround != null)
            job.Turnaround.CompleteExternalBoarding();

        terminalPassengersByOperationId.Remove(job.OperationId);
        boardingReadyOperationIds.Remove(job.OperationId);
    }

    private void ReturnMissedFlightPassengers(
        OutgoingPassengerBoardingJob job)
    {
        string operationId = job.OperationId;
        missedFlightOperationIds.Add(operationId);
        pendingOutgoingBusQueuedOperationIds.Add(operationId);
        pendingOutgoingBusPassengerCounts.Remove(operationId);
        pendingOutgoingBusGateIds.Remove(operationId);
        pendingOutgoingBusQueueStartTimes.Remove(operationId);
        outgoingCarDispatchProcessedOperationIds.Add(operationId);

        // Passengers still inside their original bus stay onboard and leave
        // with it. Remove them from this flight's stop manifest so they are
        // not unloaded into the terminal after the aircraft has departed.
        List<BusController> emptyBusManifests = null;
        foreach (KeyValuePair<BusController, List<BusPassengerRecord>> pair
                 in busManifests)
        {
            List<BusPassengerRecord> manifest = pair.Value;
            for (int i = manifest.Count - 1; i >= 0; i--)
            {
                BusPassengerRecord record = manifest[i];
                AirlinePassengerAgent passenger =
                    record != null ? record.Agent : null;

                if (passenger == null)
                {
                    manifest.RemoveAt(i);
                    continue;
                }

                if (passenger.FlightOperationId != operationId)
                    continue;

                passenger.SetVisitorExperienceToZero();
                if (pair.Key != null)
                    pair.Key.CancelPassengerDisembarking(passenger);
                queuedForBusDisembarking.Remove(passenger);
                manifest.RemoveAt(i);
            }

            if (manifest.Count == 0)
            {
                if (emptyBusManifests == null)
                    emptyBusManifests = new List<BusController>();
                emptyBusManifests.Add(pair.Key);
            }
        }

        if (emptyBusManifests != null)
        {
            for (int i = 0; i < emptyBusManifests.Count; i++)
                busManifests.Remove(emptyBusManifests[i]);
        }

        // If an original car has not dropped its passengers off yet, keep
        // them in that vehicle. It will leave normally without spawning
        // terminal passengers for a flight that has already departed.
        foreach (KeyValuePair<TrafficTestVehicle, OutgoingCarDropoffGroup> pair
                 in outgoingCarGroupsByVehicle)
        {
            OutgoingCarDropoffGroup group = pair.Value;
            if (group != null && group.OperationId == operationId &&
                !group.PassengersSpawned)
                group.PassengersSpawned = true;
        }

        PlacedBuilding gateFootprint =
            GetGateFootprintForTurnaround(job.Turnaround);
        PlacedBuilding firstStop = busSpawner != null
            ? busSpawner.GetNextFirstStop()
            : null;

        List<AirlinePassengerAgent> carPassengers =
            new List<AirlinePassengerAgent>();

        if (terminalPassengersByOperationId.TryGetValue(
            operationId, out List<AirlinePassengerAgent> terminalPassengers))
        {
            for (int i = 0; i < terminalPassengers.Count; i++)
            {
                AirlinePassengerAgent passenger = terminalPassengers[i];
                if (passenger == null ||
                    passenger.State == AirlinePassengerAgent.JourneyState.OnAircraft ||
                    passenger.State == AirlinePassengerAgent.JourneyState.Completed ||
                    passenger.State == AirlinePassengerAgent.JourneyState.Abandoned)
                    continue;

                // Bus passengers still onboard are handled by the bus
                // manifest above and must not be detached from their vehicle.
                if (passenger.State == AirlinePassengerAgent.JourneyState.OnBus)
                {
                    passenger.SetVisitorExperienceToZero();
                    continue;
                }

                if (!passenger.PrepareForMissedFlightReturn())
                    continue;

                PassengerIdentity identity =
                    passenger.GetComponent<PassengerIdentity>();
                PassengerIdentity.TransportMode mode = identity != null
                    ? identity.ArrivalTransportMode
                    : PassengerIdentity.TransportMode.Bus;

                if (mode == PassengerIdentity.TransportMode.Car)
                {
                    carPassengers.Add(passenger);
                }
                else if (!TryReturnMissedPassengerByBus(
                    passenger, firstStop, gateFootprint))
                {
                    passenger.AbandonJourney();
                    Destroy(passenger.gameObject);
                }
            }
        }

        // Reuse the established arriving-car pickup flow. A pickup car can
        // collect up to four passengers, matching the existing car grouping.
        for (int i = 0; i < carPassengers.Count; i += 4)
        {
            IncomingCarPickupGroup group = new IncomingCarPickupGroup
            {
                GateFootprint = gateFootprint
            };

            int count = Mathf.Min(4, carPassengers.Count - i);
            for (int j = 0; j < count; j++)
                group.Passengers.Add(carPassengers[i + j]);

            pendingIncomingCarPickups.Enqueue(group);
        }

        TrySpawnPendingIncomingCarPickups();
    }

    private bool TryReturnMissedPassengerByBus(
        AirlinePassengerAgent passenger,
        PlacedBuilding firstStop,
        PlacedBuilding gateFootprint)
    {
        if (passenger == null || firstStop == null ||
            pedestrianPathfinder == null ||
            !pedestrianPathfinder.TryFindBusStopWaitingPosition(
                firstStop.transform.position,
                Random.Range(-2.5f, 2.5f),
                Random.Range(1.1f, 2.2f),
                8,
                out Vector3 waitingPosition))
            return false;

        passenger.ReachedBusStop -= HandlePassengerReachedBusStop;
        passenger.ReachedBusStop += HandlePassengerReachedBusStop;
        walkingToBusStopPassengers.Add(passenger);

        if (passenger.WalkToBusStop(
            waitingPosition, gateFootprint, firstStop))
            return true;

        passenger.ReachedBusStop -= HandlePassengerReachedBusStop;
        walkingToBusStopPassengers.Remove(passenger);
        return false;
    }

    private PlacedBuilding GetGateFootprintForTurnaround(
        AircraftTurnaroundController turnaround)
    {
        if (turnaround == null || gateRegistry == null)
            return null;

        AircraftFlightIdentity identity =
            turnaround.GetComponent<AircraftFlightIdentity>();
        if (identity == null || !identity.IsInitialized)
            return null;

        string gateId = identity.HasActualGate
            ? identity.ActualGateStableId
            : identity.PlannedGateStableId;

        if (string.IsNullOrWhiteSpace(gateId) ||
            !gateRegistry.TryGetGate(gateId, out AircraftGate gate) ||
            gate == null)
            return null;

        PlacedBuilding footprint = gate.GetComponent<PlacedBuilding>();
        return footprint != null
            ? footprint
            : gate.GetComponentInParent<PlacedBuilding>();
    }

    private void CollectPassengersForBoarding(OutgoingPassengerBoardingJob job)
    {
        if (job == null ||
            !terminalPassengersByOperationId.TryGetValue(
                job.OperationId,
                out List<AirlinePassengerAgent> terminalPassengers))
            return;

        // Terminal passenger lists are append-only for an operation. Resume
        // from the last processed index instead of rescanning earlier arrivals.
        if (terminalPassengers.Count < job.LastCollectedTerminalPassengerIndex)
            job.LastCollectedTerminalPassengerIndex = 0;

        while (job.LastCollectedTerminalPassengerIndex < terminalPassengers.Count &&
               job.Passengers.Count < job.RequestedPassengerCount)
        {
            AirlinePassengerAgent passenger =
                terminalPassengers[job.LastCollectedTerminalPassengerIndex++];
            if (passenger != null && job.AddedPassengers.Add(passenger))
                job.Passengers.Add(passenger);
        }
    }

    private void HandleBoardingCallIssued(
        PassengerJourneyServicePoint boardingDesk,
        AircraftTurnaroundController turnaround)
    {
        if (boardingDesk == null || turnaround == null)
            return;

        AircraftFlightIdentity identity =
            turnaround.GetComponent<AircraftFlightIdentity>();
        AircraftStats stats = turnaround.GetComponent<AircraftStats>();

        if (identity == null || !identity.IsInitialized ||
            stats == null)
        {
            turnaround.CompleteExternalBoarding();
            return;
        }

        // Multiple desks may be assigned to the same gate and all receive
        // the aircraft readiness message. Only the first call starts boarding.
        if (!boardingReadyOperationIds.Add(identity.OperationId))
            return;

        if (stats.OutgoingPassengers <= 0)
        {
            turnaround.CompleteExternalBoarding();
            return;
        }
        OutgoingPassengerBoardingJob job =
            new OutgoingPassengerBoardingJob
            {
                Turnaround = turnaround,
                AircraftTransform = turnaround.transform,
                AircraftDoors = FindAircraftDoors(turnaround.transform),
                OperationId = identity.OperationId,
                RequestedPassengerCount = stats.OutgoingPassengers,
                BoardingDeadlineSimulationTime =
                    GetScheduledDepartureGraceDeadline(turnaround)
            };

        CollectPassengersForBoarding(job);

        PlacedBuilding deskBuilding =
            boardingDesk.GetComponentInParent<PlacedBuilding>();
        if (deskBuilding != null &&
            identity.HasActualGate &&
            deskBuilding.UsesPassengerBusForAircraftGate(
                identity.ActualGateStableId))
        {
            // Keep passengers at their boarding desks until the dispatched
            // airport shuttle has reached its terminal stop and is ready.
            airportShuttleOperationsByOperationId.Add(identity.OperationId);

            pendingAirportShuttleBoardings[identity.OperationId] =
                new PendingAirportShuttleBoarding
                {
                    Turnaround = turnaround,
                    BoardingDesk = deskBuilding,
                    BoardingJob = job,
                    NextRetrySimulationTime = GameTimeManager.SimulationTime
                };

            TryStartPendingAirportShuttleBoarding(identity.OperationId);
            return;
        }

        // Walking passengers only start their normal boarding route when the
        // assigned gate is not configured for airport shuttle transport.
        if (terminalPassengersByOperationId.TryGetValue(
            identity.OperationId, out List<AirlinePassengerAgent> waitingPassengers))
        {
            for (int i = 0; i < waitingPassengers.Count; i++)
                if (waitingPassengers[i] != null)
                    waitingPassengers[i].NotifyBoardingStarted();
        }

        outgoingPassengerBoardingJobs.Enqueue(job);
    }

    private void ProcessPendingAirportShuttleBoardings()
    {
        double now = GameTimeManager.SimulationTime;
        if (pendingAirportShuttleBoardings.Count == 0 ||
            now < nextPendingShuttleRetryScanSimulationTime)
            return;

        nextPendingShuttleRetryScanSimulationTime = now + 1d;
        pendingAirportShuttleOperationIds.Clear();

        foreach (KeyValuePair<string, PendingAirportShuttleBoarding> pair
                 in pendingAirportShuttleBoardings)
        {
            if (pair.Value != null &&
                now >= pair.Value.NextRetrySimulationTime)
                pendingAirportShuttleOperationIds.Add(pair.Key);
        }

        for (int i = 0; i < pendingAirportShuttleOperationIds.Count; i++)
            TryStartPendingAirportShuttleBoarding(
                pendingAirportShuttleOperationIds[i]);
    }

    private void ProcessAirportShuttleBoardingTimeouts()
    {
        double now = GameTimeManager.SimulationTime;
        if (airportShuttleBoardingJobsByOperationId.Count == 0 ||
            now < nextShuttleDeadlineScanSimulationTime)
            return;

        nextShuttleDeadlineScanSimulationTime = now + 1d;
        pendingAirportShuttleOperationIds.Clear();

        foreach (KeyValuePair<string, OutgoingPassengerBoardingJob> pair
                 in airportShuttleBoardingJobsByOperationId)
        {
            OutgoingPassengerBoardingJob job = pair.Value;
            if (job != null &&
                !double.IsPositiveInfinity(job.BoardingDeadlineSimulationTime) &&
                now >= job.BoardingDeadlineSimulationTime)
                pendingAirportShuttleOperationIds.Add(pair.Key);
        }

        for (int i = 0; i < pendingAirportShuttleOperationIds.Count; i++)
        {
            string operationId = pendingAirportShuttleOperationIds[i];
            if (!airportShuttleBoardingJobsByOperationId.TryGetValue(
                    operationId, out OutgoingPassengerBoardingJob job))
                continue;

            airportShuttleBoardingJobsByOperationId.Remove(operationId);
            AirportPassengerBusDispatcher.Instance?.CancelRequest(operationId, false);
            airportShuttleOperationsByOperationId.Remove(operationId);
            airportShuttleReadyOperationIds.Remove(operationId);
            if (airportShuttleBusesByOperationId.TryGetValue(
                    operationId, out AirportPassengerBusController bus))
            {
                airportShuttleBusesByOperationId.Remove(operationId);
                if (bus != null)
                {
                    bus.ReadyAtTerminalStop -=
                        HandleAirportPassengerBusReadyAtTerminalStop;
                    bus.PassengersDeliveredToAircraft -=
                        HandleAirportPassengerBusDelivered;
                    bus.AbortForMissedFlight();
                }
            }

            HandleMissedFlightBoardingTimeout(job, false);
        }
    }

    private void TryStartPendingAirportShuttleBoarding(string operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId) ||
            !pendingAirportShuttleBoardings.TryGetValue(
                operationId, out PendingAirportShuttleBoarding pending))
            return;

        if (pending == null || pending.Turnaround == null)
        {
            pendingAirportShuttleBoardings.Remove(operationId);
            return;
        }

        if (pending.BoardingJob != null &&
            !double.IsPositiveInfinity(
                pending.BoardingJob.BoardingDeadlineSimulationTime) &&
            GameTimeManager.SimulationTime >=
                pending.BoardingJob.BoardingDeadlineSimulationTime)
        {
            pendingAirportShuttleBoardings.Remove(operationId);
            airportShuttleOperationsByOperationId.Remove(operationId);
            airportShuttleReadyOperationIds.Remove(operationId);
            HandleMissedFlightBoardingTimeout(
                pending.BoardingJob, false);
            return;
        }

        if (pending.BoardingDesk == null)
        {
            pendingAirportShuttleBoardings.Remove(operationId);
            ReleaseShuttleBoardingToWalking(operationId, pending.BoardingJob);
            return;
        }

        AircraftFlightIdentity identity =
            pending.Turnaround.GetComponent<AircraftFlightIdentity>();
        if (identity == null || !identity.IsInitialized ||
            !identity.HasActualGate ||
            !pending.BoardingDesk.UsesPassengerBusForAircraftGate(
                identity.ActualGateStableId))
        {
            pendingAirportShuttleBoardings.Remove(operationId);
            ReleaseShuttleBoardingToWalking(
                operationId, pending.BoardingJob);
            return;
        }

        if (!terminalPassengersByOperationId.TryGetValue(
                operationId, out List<AirlinePassengerAgent> passengers) ||
            passengers.Count == 0)
        {
            pending.NextRetrySimulationTime =
                GameTimeManager.SimulationTime + 5d;
            return;
        }

        PlacedBuilding terminalStop = FindPassengerBusTerminalStop(
            pending.BoardingDesk.transform.position);
        if (terminalStop == null)
        {
            pending.NextRetrySimulationTime =
                GameTimeManager.SimulationTime + 10d;
            Debug.LogWarning(
                $"PassengerCoordinator: Flight {operationId} is waiting for a placed Passenger Bus Stop building.",
                pending.BoardingDesk);
            return;
        }

        AircraftStats stats =
            pending.Turnaround.GetComponent<AircraftStats>();
        int expectedPassengerCount = stats != null
            ? Mathf.Max(0, stats.OutgoingPassengers)
            : pending.BoardingJob.RequestedPassengerCount;

        airportShuttleBoardingJobsByOperationId[operationId] =
            pending.BoardingJob;

        AirportPassengerBusDispatcher dispatcher =
            AirportPassengerBusDispatcher.GetOrCreateInstance();
        bool queued = dispatcher.RequestDepartingPassengers(
            pending.Turnaround,
            pending.BoardingDesk,
            terminalStop.transform,
            terminalStop,
            passengers,
            expectedPassengerCount);

        if (!queued && !dispatcher.HasRequest(operationId, false))
        {
            airportShuttleBoardingJobsByOperationId.Remove(operationId);
            if (!pending.LoggedDispatchUnavailable)
            {
                int activeBusCount = AirportPassengerBusController.ActiveBuses.Count;
                Debug.LogWarning(
                    activeBusCount == 0
                        ? $"PassengerCoordinator: Shuttle boarding for flight {operationId} is waiting because no active AirportPassengerBusController is registered. Check that the bus depot spawned the airport passenger bus."
                        : $"PassengerCoordinator: Shuttle boarding for flight {operationId} is queued but no bus can currently start its route. Active airport buses: {activeBusCount}.",
                    pending.BoardingDesk);
                pending.LoggedDispatchUnavailable = true;
            }

            pending.NextRetrySimulationTime =
                GameTimeManager.SimulationTime + 5d;
            return;
        }

        pendingAirportShuttleBoardings.Remove(operationId);
        if (logToConsole)
        {
            Debug.Log(
                $"PassengerCoordinator: Airport passenger shuttle request queued for flight {operationId}; " +
                $"terminal stop '{terminalStop.name}', passengers expected {expectedPassengerCount}.",
                pending.BoardingDesk);
        }
    }

    private void ReleaseShuttleBoardingToWalking(
        string operationId,
        OutgoingPassengerBoardingJob job)
    {
        airportShuttleOperationsByOperationId.Remove(operationId);
        airportShuttleReadyOperationIds.Remove(operationId);

        if (terminalPassengersByOperationId.TryGetValue(
                operationId, out List<AirlinePassengerAgent> passengers))
        {
            for (int i = 0; i < passengers.Count; i++)
            {
                if (passengers[i] != null)
                    passengers[i].NotifyBoardingStarted();
            }
        }

        if (job != null)
            outgoingPassengerBoardingJobs.Enqueue(job);
    }

    /// <summary>
    /// Checks the actual arrival gate's assigned boarding desks for an
    /// enabled airport passenger shuttle preference.
    /// </summary>
    public bool RequiresArrivalPassengerShuttle(
        AircraftTurnaroundController turnaround)
    {
        if (turnaround == null)
            return false;

        AircraftFlightIdentity identity =
            turnaround.GetComponent<AircraftFlightIdentity>();
        AircraftStats stats = turnaround.GetComponent<AircraftStats>();
        if (identity == null || !identity.IsInitialized ||
            !identity.HasActualGate || stats == null ||
            stats.IncomingPassengers <= 0)
            return false;

        string gateId = identity.ActualGateStableId;
        IReadOnlyList<PlacedBuilding> buildings = PlacedBuilding.ActiveBuildings;
        for (int i = 0; i < buildings.Count; i++)
        {
            PlacedBuilding building = buildings[i];
            if (building == null ||
                building.AssignedAircraftGateIds == null)
                continue;

            bool assignedToGate = false;
            IReadOnlyList<string> assignedGateIds =
                building.AssignedAircraftGateIds;
            for (int gateIndex = 0; gateIndex < assignedGateIds.Count; gateIndex++)
            {
                if (assignedGateIds[gateIndex] == gateId)
                {
                    assignedToGate = true;
                    break;
                }
            }

            if (assignedToGate &&
                building.UsesPassengerBusForAircraftGate(gateId))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Requests an airport bus for an arriving flight. A pending spawn job is
    /// created once and passed as a live passenger list to the bus.
    /// </summary>
    public bool TryRequestArrivalPassengerShuttle(
        AircraftTurnaroundController turnaround)
    {
        if (!RequiresArrivalPassengerShuttle(turnaround))
            return false;

        AircraftFlightIdentity identity =
            turnaround.GetComponent<AircraftFlightIdentity>();
        if (identity == null)
            return false;

        if (arrivalAirportShuttleBusesByOperationId.TryGetValue(
                identity.OperationId, out AirportPassengerBusController activeBus) &&
            activeBus != null && activeBus.AssignedOperationId == identity.OperationId)
            return true;

        if (!pendingArrivalAirportShuttleJobs.TryGetValue(
                identity.OperationId, out IncomingPassengerSpawnJob job))
        {
            AircraftStats stats = turnaround.GetComponent<AircraftStats>();
            job = CreateIncomingPassengerSpawnJob(turnaround, identity, stats, true);
            if (job == null)
                return false;

            job.UsesAirportPassengerShuttle = true;
            pendingArrivalAirportShuttleJobs.Add(identity.OperationId, job);
        }

        if (job.TerminalPassengerBusStop == null)
        {
            Vector3 centralPosition = terminalCentralPoint != null
                ? terminalCentralPoint.position
                : transform.position;
            job.TerminalPassengerBusStop =
                FindPassengerBusTerminalStop(centralPosition);
        }

        if (job.TerminalPassengerBusStop == null)
        {
            if (logToConsole)
                Debug.LogWarning(
                    $"PassengerCoordinator: No terminal passenger bus stop is available for arriving flight {identity.FlightNumber}; the aircraft will keep waiting.",
                    turnaround);
            return false;
        }

        if (job.GatePassengerBusStopPoint == null && job.Gate != null)
            job.GatePassengerBusStopPoint =
                job.Gate.PassengerBusStopPoint;

        if (job.Gate == null || job.GatePassengerBusStopPoint == null)
            return false;

        AirportPassengerBusDispatcher dispatcher =
            AirportPassengerBusDispatcher.GetOrCreateInstance();
        bool queued = dispatcher.RequestArrivingPassengers(
            turnaround,
            job.TerminalPassengerBusStop.transform,
            job.TerminalPassengerBusStop,
            job.Passengers,
            job.PassengerCount);

        return queued || dispatcher.HasRequest(identity.OperationId, true);
    }

    private IncomingPassengerSpawnJob CreateIncomingPassengerSpawnJob(
        AircraftTurnaroundController turnaround,
        AircraftFlightIdentity identity,
        AircraftStats stats,
        bool requireActualGate)
    {
        if (turnaround == null || identity == null || stats == null)
            return null;

        string gateId = requireActualGate
            ? identity.ActualGateStableId
            : identity.HasActualGate
                ? identity.ActualGateStableId
                : identity.PlannedGateStableId;

        AircraftGate gate = null;
        if (gateRegistry != null &&
            !string.IsNullOrEmpty(gateId) &&
            gateRegistry.TryGetGate(gateId, out AircraftGate resolvedGate))
            gate = resolvedGate;

        if (gate == null && requireActualGate)
            return null;

        int incomingCarCount =
            CalculateCarPassengerCount(stats.IncomingPassengers);
        int incomingBusCount =
            Mathf.Max(0, stats.IncomingPassengers - incomingCarCount);
        PlacedBuilding firstStop = incomingBusCount > 0 && busSpawner != null
            ? busSpawner.GetNextFirstStop()
            : null;

        PlacedBuilding gateFootprint = gate != null
            ? gate.GetComponentInParent<PlacedBuilding>()
            : null;

        bool[] passengerBaggageAssignments = null;
        BaggageZone baggageClaimZone = null;
        if (incomingPassengerBaggageAssignments.TryGetValue(
                identity.OperationId,
                out PassengerBaggageAssignmentManifest baggageManifest))
        {
            passengerBaggageAssignments = baggageManifest.Assignments;
            incomingPassengerBaggageAssignments.Remove(identity.OperationId);
        }

        if (incomingBaggageClaimZonesByOperationId.TryGetValue(
                identity.OperationId, out baggageClaimZone))
            incomingBaggageClaimZonesByOperationId.Remove(identity.OperationId);

        if (passengerBaggageAssignments == null || baggageClaimZone == null)
        {
            passengerBaggageAssignments = null;
            baggageClaimZone = null;
        }

        return new IncomingPassengerSpawnJob
        {
            Turnaround = turnaround,
            OperationId = identity.OperationId,
            FlightNumber = identity.FlightNumber,
            PassengerCount = stats.IncomingPassengers,
            CarPassengerCount = Mathf.Clamp(incomingCarCount, 0, stats.IncomingPassengers),
            PassengerBaggageAssignments = passengerBaggageAssignments,
            BaggageClaimZone = baggageClaimZone,
            Gate = gate,
            AircraftDoors = FindAircraftDoors(turnaround.transform),
            GateFootprint = gateFootprint,
            FirstStop = firstStop,
            GatePassengerBusStopPoint =
                gate != null ? gate.PassengerBusStopPoint : null
        };
    }

    private void HandleAirportPassengerBusAssigned(
        AirportPassengerBusController bus,
        string operationId,
        bool isArrival)
    {
        if (bus == null || string.IsNullOrWhiteSpace(operationId))
            return;

        if (isArrival)
        {
            if (!pendingArrivalAirportShuttleJobs.TryGetValue(
                    operationId, out IncomingPassengerSpawnJob arrivalJob) ||
                arrivalJob == null)
            {
                bus.AbortForMissedFlight();
                return;
            }

            arrivalJob.ArrivalBus = bus;
            arrivalAirportShuttleBusesByOperationId[operationId] = bus;
            bus.ReadyAtAircraftGate -= HandleArrivalAirportBusReadyAtAircraftGate;
            bus.ReadyAtAircraftGate += HandleArrivalAirportBusReadyAtAircraftGate;
            bus.PassengerDeliveredToTerminal -= HandleArrivalAirportBusPassengerDelivered;
            bus.PassengerDeliveredToTerminal += HandleArrivalAirportBusPassengerDelivered;
            bus.PassengersDeliveredToTerminal -= HandleArrivalAirportBusDelivered;
            bus.PassengersDeliveredToTerminal += HandleArrivalAirportBusDelivered;
            bus.ArrivalDispatchFailed -= HandleArrivalAirportBusDispatchFailed;
            bus.ArrivalDispatchFailed += HandleArrivalAirportBusDispatchFailed;

            if (bus.IsWaitingAtAircraftGate)
                HandleArrivalAirportBusReadyAtAircraftGate(bus);
            return;
        }

        airportShuttleBusesByOperationId[operationId] = bus;
        bus.ReadyAtTerminalStop -= HandleAirportPassengerBusReadyAtTerminalStop;
        bus.ReadyAtTerminalStop += HandleAirportPassengerBusReadyAtTerminalStop;
        bus.PassengersDeliveredToAircraft -= HandleAirportPassengerBusDelivered;
        bus.PassengersDeliveredToAircraft += HandleAirportPassengerBusDelivered;

        if (bus.IsReadyAtTerminalStop)
            HandleAirportPassengerBusReadyAtTerminalStop(bus);
    }

    private void HandleArrivalAirportBusReadyAtAircraftGate(
        AirportPassengerBusController bus)
    {
        if (bus == null ||
            !arrivalAirportShuttleBusesByOperationId.TryGetValue(
                bus.AssignedOperationId, out AirportPassengerBusController assignedBus) ||
            assignedBus != bus)
            return;

        if (pendingArrivalAirportShuttleJobs.TryGetValue(
                bus.AssignedOperationId, out IncomingPassengerSpawnJob job) &&
            job.Turnaround != null)
        {
            job.Turnaround.NotifyArrivalPassengerBusReady(bus);
        }
    }

    private void HandleArrivalAirportBusPassengerDelivered(
        AirportPassengerBusController bus,
        AirlinePassengerAgent passenger)
    {
        if (bus == null || passenger == null ||
            !incomingPassengersOnAirportShuttle.TryGetValue(
                passenger, out IncomingPassengerRoute route))
            return;

        incomingPassengersOnAirportShuttle.Remove(passenger);
        IncomingPassengerSpawnJob job = route.Job;
        if (job == null)
            return;

        if (route.HasPassengerBaggage)
        {
            incomingPassengersWaitingForBaggage[passenger] = route;
            passenger.ReachedBaggageClaim -= HandlePassengerReachedBaggageClaim;
            passenger.ReachedBaggageClaim += HandlePassengerReachedBaggageClaim;
            if (!passenger.WalkToBaggageClaim(job.BaggageClaimZone))
            {
                passenger.ReachedBaggageClaim -= HandlePassengerReachedBaggageClaim;
                incomingPassengersWaitingForBaggage.Remove(passenger);
                job.FailedCount++;
            }
            return;
        }

        if (route.IsCarPassenger)
        {
            job.CarPassengers.Add(passenger);
            incomingCarPassengerSourceFootprints[passenger] =
                job.TerminalPassengerBusStop;
            if (job.SpawnCompleted)
                QueueIncomingCarPickupGroups(job);
            return;
        }

        RouteIncomingPassengerToBusStop(
            job, passenger, job.TerminalPassengerBusStop);
    }

    private void HandleArrivalAirportBusDelivered(
        AirportPassengerBusController bus)
    {
        if (bus == null ||
            !pendingArrivalAirportShuttleJobs.TryGetValue(
                bus.AssignedOperationId, out IncomingPassengerSpawnJob job) ||
            job.ArrivalBus != bus)
            return;

        UnsubscribeFromArrivalAirportBus(bus);
        arrivalAirportShuttleBusesByOperationId.Remove(bus.AssignedOperationId);
        pendingArrivalAirportShuttleJobs.Remove(bus.AssignedOperationId);
        for (int i = 0; i < job.Passengers.Count; i++)
        {
            AirlinePassengerAgent passenger = job.Passengers[i];
            if (passenger == null ||
                passenger.State == AirlinePassengerAgent.JourneyState.Completed ||
                passenger.State == AirlinePassengerAgent.JourneyState.Abandoned)
                incomingPassengersOnAirportShuttle.Remove(passenger);
        }
        if (job.SpawnCompleted)
            QueueIncomingCarPickupGroups(job);
    }

    private void HandleArrivalAirportBusDispatchFailed(
        AirportPassengerBusController bus)
    {
        if (bus == null ||
            !arrivalAirportShuttleBusesByOperationId.TryGetValue(
                bus.AssignedOperationId, out AirportPassengerBusController assignedBus) ||
            assignedBus != bus)
            return;

        UnsubscribeFromArrivalAirportBus(bus);
        arrivalAirportShuttleBusesByOperationId.Remove(bus.AssignedOperationId);
        if (pendingArrivalAirportShuttleJobs.TryGetValue(
                bus.AssignedOperationId, out IncomingPassengerSpawnJob job) &&
            job.Turnaround != null)
            job.Turnaround.NotifyArrivalPassengerBusDispatchFailed(bus);
    }

    private void UnsubscribeFromArrivalAirportBus(
        AirportPassengerBusController bus)
    {
        if (bus == null)
            return;
        bus.ReadyAtAircraftGate -= HandleArrivalAirportBusReadyAtAircraftGate;
        bus.PassengerDeliveredToTerminal -= HandleArrivalAirportBusPassengerDelivered;
        bus.PassengersDeliveredToTerminal -= HandleArrivalAirportBusDelivered;
        bus.ArrivalDispatchFailed -= HandleArrivalAirportBusDispatchFailed;
    }

    private static Transform[] FindAircraftDoors(Transform aircraftRoot)
    {
        if (aircraftRoot == null)
            return new Transform[0];

        Transform[] children =
            aircraftRoot.GetComponentsInChildren<Transform>(true);
        List<Transform> doors = new List<Transform>();
        for (int i = 0; i < children.Length; i++)
        {
            Transform child = children[i];
            if (child == null)
                continue;

            string childName = child.name;
            if (childName == "AircraftDoor" ||
                childName.StartsWith("AircraftDoor (") ||
                childName.StartsWith("AircraftDoor_"))
                doors.Add(child);
        }

        return doors.ToArray();
    }

    private static Transform GetClosestAircraftDoor(
        Transform[] aircraftDoors,
        Vector3 referencePosition)
    {
        if (aircraftDoors == null || aircraftDoors.Length == 0)
            return null;

        Transform closestDoor = null;
        float closestDistanceSquared = float.PositiveInfinity;
        for (int i = 0; i < aircraftDoors.Length; i++)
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

    private PlacedBuilding FindPassengerBusTerminalStop(Vector3 referencePosition)
    {
        const string passengerBusStopBuildableId =
            "airport.passenger..busstop";

        IReadOnlyList<PlacedBuilding> buildings =
            PlacedBuilding.ActiveBuildings;
        PlacedBuilding nearestStop = null;
        float nearestDistanceSquared = float.PositiveInfinity;

        for (int i = 0; i < buildings.Count; i++)
        {
            PlacedBuilding building = buildings[i];
            if (building == null ||
                building.Definition == null ||
                building.Definition.id != passengerBusStopBuildableId)
                continue;

            float distanceSquared =
                (building.transform.position - referencePosition).sqrMagnitude;
            if (distanceSquared >= nearestDistanceSquared)
                continue;

            nearestDistanceSquared = distanceSquared;
            nearestStop = building;
        }

        return nearestStop;
    }

    private void NotifyPassengerBoardingStartedIfReady(
        string operationId,
        AirlinePassengerAgent passenger)
    {
        if (passenger == null ||
            !boardingReadyOperationIds.Contains(operationId))
            return;

        if (airportShuttleOperationsByOperationId.Contains(operationId))
        {
            if (!airportShuttleReadyOperationIds.Contains(operationId) ||
                !airportShuttleBusesByOperationId.TryGetValue(
                    operationId, out AirportPassengerBusController bus) ||
                bus == null || bus.TerminalPickupPoint == null)
                return;

            Vector3 boardingDoorPosition =
                bus.GetBoardingDoorPosition(passenger.transform.position);
            passenger.ConfigureAirportShuttleRoute(
                boardingDoorPosition,
                bus.TerminalStopBuilding);
        }

        passenger.NotifyBoardingStarted();
    }

    private void HandleAirportPassengerBusReadyAtTerminalStop(
        AirportPassengerBusController bus)
    {
        if (bus == null || !bus.IsReadyAtTerminalStop ||
            string.IsNullOrWhiteSpace(bus.AssignedOperationId))
            return;

        string operationId = bus.AssignedOperationId;
        if (!airportShuttleOperationsByOperationId.Contains(operationId) ||
            !airportShuttleReadyOperationIds.Add(operationId))
            return;

        if (!terminalPassengersByOperationId.TryGetValue(
                operationId, out List<AirlinePassengerAgent> passengers))
            return;

        for (int i = 0; i < passengers.Count; i++)
            NotifyPassengerBoardingStartedIfReady(operationId, passengers[i]);

        if (logToConsole)
        {
            Debug.Log(
                $"PassengerCoordinator: Shuttle for flight {operationId} is at the terminal stop; passenger boarding is now released.",
                bus);
        }
    }

    private void HandleAirportPassengerBusDelivered(
        AirportPassengerBusController bus)
    {
        if (bus == null ||
            string.IsNullOrWhiteSpace(bus.AssignedOperationId))
            return;

        string operationId = bus.AssignedOperationId;
        bus.ReadyAtTerminalStop -= HandleAirportPassengerBusReadyAtTerminalStop;
        bus.PassengersDeliveredToAircraft -=
            HandleAirportPassengerBusDelivered;
        airportShuttleBusesByOperationId.Remove(operationId);

        if (!airportShuttleBoardingJobsByOperationId.TryGetValue(
                operationId, out OutgoingPassengerBoardingJob job) ||
            job == null)
            return;

        airportShuttleBoardingJobsByOperationId.Remove(operationId);
        airportShuttleOperationsByOperationId.Remove(operationId);
        airportShuttleReadyOperationIds.Remove(operationId);
        if (!double.IsPositiveInfinity(job.BoardingDeadlineSimulationTime) &&
            GameTimeManager.SimulationTime >=
                job.BoardingDeadlineSimulationTime)
        {
            HandleMissedFlightBoardingTimeout(job, false);
            return;
        }

        CollectPassengersForBoarding(job);
        outgoingPassengerBoardingJobs.Enqueue(job);

        if (logToConsole)
        {
            Debug.Log(
                $"PassengerCoordinator: Airport shuttle delivered passengers for flight {operationId}; aircraft boarding queue released.",
                bus);
        }
    }

    private void SpawnNextIncomingPassenger(IncomingPassengerSpawnJob job)
    {
        int passengerIndex = job.NextPassengerIndex;
        if (job.Turnaround == null)
        {
            job.FailedCount++;
            job.NextPassengerIndex++;
            return;
        }

        Transform aircraftDoor = job.AircraftDoors != null &&
            job.AircraftDoors.Length > 0
                ? job.AircraftDoors[passengerIndex % job.AircraftDoors.Length]
                : null;
        Vector3 spawnPosition = aircraftDoor != null
            ? aircraftDoor.position
            : job.Gate != null
                ? job.Gate.transform.position
                : job.Turnaround.transform.position;
        Quaternion spawnRotation = aircraftDoor != null
            ? aircraftDoor.rotation
            : Quaternion.identity;
        GameObject passengerObject = Instantiate(
            airlinePassengerPrefab, spawnPosition, spawnRotation);
        AirlinePassengerAgent passenger =
            passengerObject.GetComponent<AirlinePassengerAgent>();

        bool isCarPassenger = passengerIndex < job.CarPassengerCount;
        bool hasPassengerBaggage =
            job.PassengerBaggageAssignments != null &&
            passengerIndex >= 0 &&
            passengerIndex < job.PassengerBaggageAssignments.Length &&
            job.PassengerBaggageAssignments[passengerIndex];

        PassengerIdentity.TransportMode transportMode = isCarPassenger
            ? PassengerIdentity.TransportMode.Car
            : PassengerIdentity.TransportMode.Bus;
        if (passenger == null || !passenger.Initialize(
            job.OperationId,
            transportMode,
            true,
            hasPassengerBaggage,
            job.BaggageClaimZone))
        {
            job.FailedCount++;
            job.NextPassengerIndex++;
            Debug.LogWarning(
                $"PassengerCoordinator: Failed to initialize arriving passenger {passengerIndex + 1}/{job.PassengerCount} for flight {job.FlightNumber}. " +
                $"Prefab: '{airlinePassengerPrefab.name}'. Check that it has a working AirlinePassengerAgent.",
                passengerObject);
            Destroy(passengerObject);
            return;
        }

        job.NextPassengerIndex++;
        job.SpawnedCount++;
        job.Passengers.Add(passenger);
        // Aircraft doors and legacy gate fallbacks both provide ground
        // positions. Align the passenger's body bounds at either spawn point
        // so the root pivot height does not place the passenger below ground.
        if (passenger.Movement != null)
            passenger.Movement.AlignFeetToGround(spawnPosition);

        if (job.UsesAirportPassengerShuttle)
        {
            AirportPassengerBusController arrivalBus = job.ArrivalBus;
            if (arrivalBus == null || !arrivalBus.IsWaitingAtAircraftGate)
            {
                job.FailedCount++;
                Debug.LogWarning(
                    $"PassengerCoordinator: Arrival shuttle was not ready for passenger on flight {job.FlightNumber}.",
                    passenger);
                return;
            }

            // Route to the physical door selected on the aircraft-facing side,
            // not to the gate's PassengerBusStopPoint helper transform.
            Vector3 boardingDoorPosition =
                arrivalBus.GetBoardingDoorPosition(passenger.transform.position);

            incomingPassengersOnAirportShuttle[passenger] =
                new IncomingPassengerRoute
                {
                    Job = job,
                    IsCarPassenger = isCarPassenger,
                    HasPassengerBaggage = hasPassengerBaggage
                };

            if (!passenger.WalkToArrivalAirportShuttleStop(
                    boardingDoorPosition, job.GateFootprint))
            {
                Debug.LogWarning(
                    $"PassengerCoordinator: Arriving passenger for flight {job.FlightNumber} could not start walking to the aircraft shuttle stop.",
                    passenger);
            }
            else
            {
                job.RoutedCount++;
            }
            return;
        }

        if (hasPassengerBaggage)
        {
            incomingPassengersWaitingForBaggage[passenger] =
                new IncomingPassengerRoute
                {
                    Job = job,
                    IsCarPassenger = isCarPassenger,
                    HasPassengerBaggage = true
                };
            passenger.ReachedBaggageClaim += HandlePassengerReachedBaggageClaim;
            if (!passenger.WalkToBaggageClaim(job.BaggageClaimZone))
            {
                passenger.ReachedBaggageClaim -= HandlePassengerReachedBaggageClaim;
                incomingPassengersWaitingForBaggage.Remove(passenger);
                job.FailedCount++;
                Debug.LogWarning(
                    $"PassengerCoordinator: Passenger for flight {job.FlightNumber} could not start walking to Baggage Claim '{job.BaggageClaimZone.name}'.",
                    passengerObject);
            }
            return;
        }

        if (isCarPassenger)
        {
            job.CarPassengers.Add(passenger);
            incomingCarPassengerSourceFootprints[passenger] =
                job.GateFootprint;
            return;
        }

        RouteIncomingPassengerToBusStop(job, passenger);
    }

    private bool RouteIncomingPassengerToBusStop(
        IncomingPassengerSpawnJob job,
        AirlinePassengerAgent passenger,
        PlacedBuilding sourceFootprint = null)
    {
        if (job == null || passenger == null || job.FirstStop == null)
            return false;

        Vector3 waitingPosition;
        if (pedestrianPathfinder == null ||
            !pedestrianPathfinder.TryFindBusStopWaitingPosition(
                job.FirstStop.transform.position,
                Random.Range(-2.5f, 2.5f),
                Random.Range(1.1f, 2.2f),
                8,
                out waitingPosition))
        {
            job.FailedCount++;
            Debug.LogWarning(
                $"PassengerCoordinator: Arriving passenger for flight {job.FlightNumber} was created but no walkable waiting position could be found at bus stop '{job.FirstStop.name}'.",
                passenger);
            return false;
        }

        if (sourceFootprint == null)
            sourceFootprint = job.GateFootprint;

        walkingToBusStopPassengers.Add(passenger);
        passenger.ReachedBusStop -= HandlePassengerReachedBusStop;
        passenger.ReachedBusStop += HandlePassengerReachedBusStop;
        if (!passenger.WalkToBusStop(
                waitingPosition,
                sourceFootprint,
                job.FirstStop))
        {
            passenger.ReachedBusStop -= HandlePassengerReachedBusStop;
            walkingToBusStopPassengers.Remove(passenger);
            job.FailedCount++;
            Debug.LogWarning(
                $"PassengerCoordinator: Passenger for flight {job.FlightNumber} could not start walking from '{(sourceFootprint != null ? sourceFootprint.name : (job.Gate != null ? job.Gate.name : job.Turnaround.name))}' to bus stop '{job.FirstStop.name}'.",
                passenger);
            return false;
        }

        job.RoutedCount++;
        return true;
    }

    private void HandlePassengerReachedBaggageClaim(
        AirlinePassengerAgent passenger)
    {
        if (passenger == null ||
            !incomingPassengersWaitingForBaggage.TryGetValue(
                passenger, out IncomingPassengerRoute route))
            return;

        passenger.ReachedBaggageClaim -= HandlePassengerReachedBaggageClaim;
        incomingPassengersWaitingForBaggage.Remove(passenger);

        IncomingPassengerSpawnJob job = route != null ? route.Job : null;
        if (job == null)
            return;

        if (route.IsCarPassenger)
        {
            job.CarPassengers.Add(passenger);
            incomingCarPassengerSourceFootprints[passenger] =
                job.BaggageClaimZone != null
                    ? job.BaggageClaimZone.Building
                    : job.GateFootprint;
            if (job.SpawnCompleted)
                QueueIncomingCarPickupGroups(job);
            return;
        }

        RouteIncomingPassengerToBusStop(
            job,
            passenger,
            job.BaggageClaimZone != null
                ? job.BaggageClaimZone.Building
                : job.GateFootprint);
    }

    private void CompleteIncomingPassengerSpawnJob()
    {
        IncomingPassengerSpawnJob job = activeIncomingPassengerSpawnJob;
        if (job == null)
            return;

        Debug.Log(
            $"PassengerCoordinator: Arriving passenger result for flight {job.FlightNumber}: " +
            $"requested {job.PassengerCount}, spawned {job.SpawnedCount}, walking to bus stop {job.RoutedCount}, failed {job.FailedCount}.",
            job.Turnaround);

        job.SpawnCompleted = true;
        if (job.UsesAirportPassengerShuttle)
            job.ArrivalBus?.MarkArrivalPassengerSourceComplete(job.OperationId);
        else
            QueueIncomingCarPickupGroups(job);
        activeIncomingPassengerSpawnJob = null;
        if (job.Turnaround != null)
            job.Turnaround.CompleteExternalDeboarding();
    }

    private void Start()
    {
        if (scheduledAircraftSpawner == null)
            scheduledAircraftSpawner = FindAnyObjectByType<ScheduledAircraftSpawner>();
        if (busSpawner == null)
            busSpawner = FindAnyObjectByType<BusSpawner>();
        if (publicTransportManager == null)
            publicTransportManager = FindAnyObjectByType<PublicTransportManager>();
        SubscribeToTransportManager();
        RefreshParkingSpaceCache();
        if (gateRegistry == null)
            gateRegistry = FindAnyObjectByType<AircraftGateRegistry>();
        if (pedestrianPathfinder == null)
            pedestrianPathfinder = FindAnyObjectByType<PedestrianPathfinder>();
        ResolvePassengerRoadsideDependencies();
        if (trafficSpawner == null)
            trafficSpawner = FindAnyObjectByType<TrafficTestSpawner>();
        if (airlinePassengerCarPrefab == null)
        {
            SightseeingPassengerManager sightseeingManager =
                FindAnyObjectByType<SightseeingPassengerManager>();
            if (sightseeingManager != null)
                airlinePassengerCarPrefab = sightseeingManager.PassengerCarPrefab;
            if (trafficSpawner == null && sightseeingManager != null)
                trafficSpawner = sightseeingManager.TrafficSpawner;
        }

        SubscribeToBusSpawner();
        SubscribeToScheduleAndTime();
        RefreshScheduledPassengerRegistrations();
        DispatchOutgoingCarsForCurrentDeparture();
        if (busSpawner == null)
            Debug.LogError("PassengerCoordinator: BusSpawner is missing; airline bus manifests cannot be loaded.", this);

        if (gateRegistry == null)
            Debug.LogError("PassengerCoordinator: AircraftGateRegistry is missing; arriving passengers cannot be routed from their gate.", this);

        if (airlinePassengerPrefab == null)
            Debug.LogError("PassengerCoordinator: Assign the airline Passenger prefab. SS_Passenger is reserved for sightseeing.", this);

        if (trafficSpawner == null || airlinePassengerCarPrefab == null)
            Debug.LogWarning(
                "PassengerCoordinator: Passenger car traffic requires the shared TrafficTestSpawner and passenger car prefab. The car prefab is normally read from SightseeingPassengerManager.",
                this);

        if (airlinePassengerPrefab != null &&
            airlinePassengerPrefab.GetComponent<AirlinePassengerAgent>() == null)
        {
            Debug.LogError(
                "PassengerCoordinator: The assigned Passenger prefab must contain AirlinePassengerAgent.",
                airlinePassengerPrefab);
        }

        TrySpawnPendingIncomingCarPickups();
    }

    private void SubscribeToScheduleAndTime()
    {
        if (scheduledAircraftSpawner != null && !subscribedToScheduleReload)
        {
            scheduledAircraftSpawner.PassengerScheduleReloaded +=
                HandlePassengerScheduleReloaded;
            subscribedToScheduleReload = true;
        }

        if (subscribedGameTimeManager == null)
            subscribedGameTimeManager = GameTimeManager.Instance;
        if (subscribedGameTimeManager != null)
            subscribedGameTimeManager.GameTimeAdvanced -= HandlePassengerRegistrationTimeAdvanced;
        if (subscribedGameTimeManager != null)
            subscribedGameTimeManager.GameTimeAdvanced += HandlePassengerRegistrationTimeAdvanced;
    }

    private void HandlePassengerScheduleReloaded()
    {
        registeredPassengerCounts.Clear();
        registeredOperationTypes.Clear();
        outgoingPassengerBaggageAssignments.Clear();
        incomingPassengerBaggageAssignments.Clear();
        AirportBaggageDispatcher baggageDispatcher =
            AirportBaggageDispatcher.Instance;
        if (baggageDispatcher != null)
        {
            foreach (string operationId in incomingBaggageClaimZonesByOperationId.Keys)
                baggageDispatcher.ReleaseBaggageClaimZoneAssignment(operationId);
        }
        incomingBaggageClaimZonesByOperationId.Clear();
        pendingCheckedBaggageTransfers.Clear();
        bookedPassengerCounts.Clear();
        boardingReadyOperationIds.Clear();
        registeredIncomingPassengerCounts.Clear();
        spawnedOutgoingCarPassengerCounts.Clear();
        outgoingCarDispatchProcessedOperationIds.Clear();
        pendingOutgoingBusPassengerCounts.Clear();
        pendingOutgoingBusGateIds.Clear();
        pendingOutgoingBusQueueStartTimes.Clear();
        pendingOutgoingBusOperationIds.Clear();
        pendingOutgoingBusQueuedOperationIds.Clear();
        missedFlightOperationIds.Clear();
        checkInClosedOperationIds.Clear();
        RefreshScheduledPassengerRegistrations();
        NotifyTransportStatisticsChanged();
    }

    private void HandlePassengerRegistrationTimeAdvanced(long previousAbsoluteSecond, long currentAbsoluteSecond)
    {
        if (currentAbsoluteSecond / 86400L != previousAbsoluteSecond / 86400L)
            RefreshScheduledPassengerRegistrations();

        ProcessScheduledCheckInClosures(currentAbsoluteSecond);
        ProcessScheduledOutgoingCarDispatches(previousAbsoluteSecond, currentAbsoluteSecond);
    }

    private void ProcessScheduledCheckInClosures(long currentAbsoluteSecond)
    {
        for (int i = 0; i < registrationFlights.Count; i++)
        {
            ScheduledPassengerFlight flight = registrationFlights[i];
            if (string.IsNullOrWhiteSpace(flight.OperationId) ||
                checkInClosedOperationIds.Contains(flight.OperationId))
                continue;

            // StartMinute is the scheduled aircraft arrival/spawn time.
            // Passenger check-in closes 20 minutes before departure, which
            // occurs after the flight definition's turnaround duration.
            long departureAbsoluteSecond =
                flight.ScheduledDayIndex * 86400L +
                (flight.StartMinute + flight.Definition.TurnaroundMinutes) * 60L;
            long checkInCloseAbsoluteSecond =
                departureAbsoluteSecond - 20L * 60L;
            if (currentAbsoluteSecond < checkInCloseAbsoluteSecond)
                continue;

            if (checkInClosedOperationIds.Add(flight.OperationId))
                CloseCheckInForFlight(flight);
        }
    }

    private void CloseCheckInForFlight(ScheduledPassengerFlight flight)
    {
        string operationId = flight.OperationId;

        // Prevent passengers who have not yet boarded their inbound bus from
        // being spawned after this flight's check-in cutoff.
        pendingOutgoingBusPassengerCounts.Remove(operationId);
        pendingOutgoingBusGateIds.Remove(operationId);
        pendingOutgoingBusQueueStartTimes.Remove(operationId);
        pendingOutgoingBusQueuedOperationIds.Remove(operationId);

        // Passengers still on their original bus remain aboard and leave with it.
        List<BusController> emptyBusManifests = null;
        foreach (KeyValuePair<BusController, List<BusPassengerRecord>> pair in busManifests)
        {
            List<BusPassengerRecord> manifest = pair.Value;
            for (int i = manifest.Count - 1; i >= 0; i--)
            {
                BusPassengerRecord record = manifest[i];
                AirlinePassengerAgent passenger = record != null ? record.Agent : null;
                if (passenger == null)
                {
                    manifest.RemoveAt(i);
                    continue;
                }

                if (passenger.FlightOperationId != operationId ||
                    passenger.HasCompletedCheckIn)
                    continue;

                passenger.SetVisitorExperienceToZero();
                if (pair.Key != null)
                    pair.Key.CancelPassengerDisembarking(passenger);
                queuedForBusDisembarking.Remove(passenger);
                manifest.RemoveAt(i);
            }

            if (manifest.Count == 0)
            {
                if (emptyBusManifests == null)
                    emptyBusManifests = new List<BusController>();
                emptyBusManifests.Add(pair.Key);
            }
        }

        if (emptyBusManifests != null)
        {
            for (int i = 0; i < emptyBusManifests.Count; i++)
                busManifests.Remove(emptyBusManifests[i]);
        }

        // Cancel car drop-offs that have not spawned their passengers yet.
        foreach (KeyValuePair<TrafficTestVehicle, OutgoingCarDropoffGroup> pair
                 in outgoingCarGroupsByVehicle)
        {
            OutgoingCarDropoffGroup group = pair.Value;
            if (group != null && group.OperationId == operationId &&
                !group.PassengersSpawned)
                group.PassengersSpawned = true;
        }

        AircraftGate actualGate = null;
        PlacedBuilding gateFootprint = null;
        if (gateRegistry != null &&
            gateRegistry.TryGetGate(flight.GateStableId, out AircraftGate gate) &&
            gate != null)
        {
            actualGate = gate;
            gateFootprint = gate.GetComponentInParent<PlacedBuilding>();
        }

        PlacedBuilding firstStop = busSpawner != null
            ? busSpawner.GetNextFirstStop()
            : null;
        List<AirlinePassengerAgent> carPassengers =
            new List<AirlinePassengerAgent>();

        if (terminalPassengersByOperationId.TryGetValue(
            operationId, out List<AirlinePassengerAgent> terminalPassengers))
        {
            for (int i = 0; i < terminalPassengers.Count; i++)
            {
                AirlinePassengerAgent passenger = terminalPassengers[i];
                if (passenger == null || passenger.HasCompletedCheckIn ||
                    passenger.State == AirlinePassengerAgent.JourneyState.OnAircraft ||
                    passenger.State == AirlinePassengerAgent.JourneyState.Completed ||
                    passenger.State == AirlinePassengerAgent.JourneyState.Abandoned)
                    continue;

                // On-bus passengers are handled by their bus manifest above.
                if (passenger.State == AirlinePassengerAgent.JourneyState.OnBus)
                {
                    passenger.SetVisitorExperienceToZero();
                    continue;
                }

                if (!passenger.PrepareForMissedFlightReturn())
                    continue;

                PassengerIdentity identity = passenger.GetComponent<PassengerIdentity>();
                PassengerIdentity.TransportMode mode = identity != null
                    ? identity.ArrivalTransportMode
                    : PassengerIdentity.TransportMode.Bus;

                if (mode == PassengerIdentity.TransportMode.Car)
                {
                    carPassengers.Add(passenger);
                }
                else if (!TryReturnMissedPassengerByBus(
                    passenger, firstStop, gateFootprint))
                {
                    passenger.AbandonJourney();
                    Destroy(passenger.gameObject);
                }
            }
        }

        // Return car-arrival passengers through the existing shared pickup flow.
        for (int i = 0; i < carPassengers.Count; i += 4)
        {
            IncomingCarPickupGroup group = new IncomingCarPickupGroup
            {
                GateFootprint = gateFootprint
            };
            int count = Mathf.Min(4, carPassengers.Count - i);
            for (int j = 0; j < count; j++)
                group.Passengers.Add(carPassengers[i + j]);
            pendingIncomingCarPickups.Enqueue(group);
        }

        TrySpawnPendingIncomingCarPickups();

        TransferCheckedBaggageAtCheckInClosure(flight, actualGate);

        if (logToConsole)
        {
            Debug.Log(
                $"PassengerCoordinator: Check-in closed for flight {operationId} (20 minutes before scheduled departure). Passengers who had not checked in were sent home.",
                this);
        }
    }

    /// <summary>
    /// Completes checked-baggage transfers that reached check-in closure
    /// before the assigned aircraft had landed and begun its turnaround.
    /// </summary>
    /// <summary>
    /// Prepares the arriving flight's passenger-baggage distribution before
    /// the aircraft dispatcher requests any incoming tug work.
    /// </summary>
    public bool PrepareIncomingPassengerBaggage(
        string operationId,
        AircraftLoadingManifest manifest,
        int passengerCount,
        Vector3 searchOrigin)
    {
        if (string.IsNullOrWhiteSpace(operationId) || manifest == null)
            return false;

        incomingPassengerBaggageAssignments.Remove(operationId);
        incomingBaggageClaimZonesByOperationId.Remove(operationId);

        if (!manifest.ConfigureIncomingPassengerBaggageCount(0))
            return false;

        AircraftFlightIdentity identity =
            manifest.GetComponent<AircraftFlightIdentity>();
        if (passengerCount <= 0 ||
            identity == null ||
            !identity.IsInitialized ||
            identity.Definition == null ||
            identity.Definition.OperationType !=
                FlightOperationType.CargoAndPassengers)
        {
            return true;
        }

        bool[] assignments = CreatePassengerBaggageAssignments(
            passengerCount,
            out int baggageCount);

        if (baggageCount <= 0)
            return true;

        AirportBaggageDispatcher dispatcher =
            AirportBaggageDispatcher.Instance;
        BaggageZone claimZone = dispatcher != null
            ? dispatcher.GetOrReserveBaggageClaimZoneForOperation(
                operationId, baggageCount, searchOrigin)
            : null;

        if (claimZone == null)
        {
            Debug.LogWarning(
                $"PassengerCoordinator: Flight {identity.FlightNumber} has " +
                $"{baggageCount} arriving passenger bag(s), but no Baggage " +
                "Claim zone is available. This flight will arrive without " +
                "checked passenger baggage.",
                this);
            return false;
        }

        if (!manifest.ConfigureIncomingPassengerBaggageCount(baggageCount))
        {
            dispatcher.ReleaseBaggageClaimZoneAssignment(operationId);
            return false;
        }

        incomingPassengerBaggageAssignments[operationId] =
            new PassengerBaggageAssignmentManifest
            {
                Assignments = assignments,
                NextPassengerIndex = 0
            };
        incomingBaggageClaimZonesByOperationId[operationId] = claimZone;
        return true;
    }

    private static bool[] CreatePassengerBaggageAssignments(
        int passengerCount,
        out int baggageCount)
    {
        passengerCount = Mathf.Max(0, passengerCount);
        baggageCount = 0;

        bool[] assignments = new bool[passengerCount];
        if (passengerCount == 0)
            return assignments;

        int targetPercentage = Random.Range(75, 101);
        baggageCount = Mathf.Clamp(
            Mathf.CeilToInt(passengerCount * targetPercentage / 100f),
            0,
            passengerCount);

        int[] shuffledIndices = new int[passengerCount];
        for (int i = 0; i < passengerCount; i++)
            shuffledIndices[i] = i;

        // Partial Fisher-Yates assigns the exact flight-wide target without
        // allocating per passenger or randomizing independently per spawn.
        for (int i = 0; i < baggageCount; i++)
        {
            int swapIndex = Random.Range(i, passengerCount);
            int temporary = shuffledIndices[i];
            shuffledIndices[i] = shuffledIndices[swapIndex];
            shuffledIndices[swapIndex] = temporary;
            assignments[shuffledIndices[i]] = true;
        }

        return assignments;
    }

    public void ReleaseIncomingPassengerBaggageAssignment(
        string operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId))
            return;

        incomingPassengerBaggageAssignments.Remove(operationId);
        incomingBaggageClaimZonesByOperationId.Remove(operationId);
        AirportBaggageDispatcher.Instance?
            .ReleaseBaggageClaimZoneAssignment(operationId);
    }

    public void NotifyAircraftTurnaroundStarted(string operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId) ||
            !pendingCheckedBaggageTransfers.TryGetValue(
                operationId,
                out PendingCheckedBaggageTransfer pending))
        {
            return;
        }

        pendingCheckedBaggageTransfers.Remove(operationId);

        if (pending != null && pending.Gate != null)
            TransferCheckedBaggageAtCheckInClosure(
                pending.Flight,
                pending.Gate);
    }

    private void TransferCheckedBaggageAtCheckInClosure(
        ScheduledPassengerFlight flight,
        AircraftGate actualGate)
    {
        if (string.IsNullOrWhiteSpace(flight.OperationId) ||
            actualGate == null ||
            AirportBaggageDispatcher.Instance == null ||
            flight.Definition == null ||
            flight.Definition.OperationType !=
                FlightOperationType.CargoAndPassengers)
        {
            return;
        }

        string operationId = flight.OperationId;

        AircraftTurnaroundController matchingAircraft = null;
        AircraftTurnaroundController[] aircraft =
            FindObjectsByType<AircraftTurnaroundController>();

        for (int i = 0; i < aircraft.Length; i++)
        {
            AircraftTurnaroundController candidate = aircraft[i];
            if (candidate == null)
                continue;

            AircraftFlightIdentity identity =
                candidate.GetComponent<AircraftFlightIdentity>();

            if (identity != null &&
                identity.IsInitialized &&
                identity.OperationId == operationId)
            {
                matchingAircraft = candidate;
                break;
            }
        }

        if (matchingAircraft == null)
        {
            pendingCheckedBaggageTransfers[operationId] =
                new PendingCheckedBaggageTransfer
                {
                    Flight = flight,
                    Gate = actualGate
                };

            if (logToConsole)
            {
                Debug.Log(
                    $"PassengerCoordinator: Checked-baggage transfer for " +
                    $"{operationId} is waiting for the aircraft to arrive " +
                    "at its gate.",
                    this);
            }

            return;
        }

        AircraftLoadingManifest manifest =
            matchingAircraft.LoadingManifest;

        if (manifest == null)
        {
            if (logToConsole)
            {
                Debug.LogWarning(
                    $"PassengerCoordinator: Aircraft for {operationId} " +
                    "arrived without an AircraftLoadingManifest component.",
                    matchingAircraft);
            }

            return;
        }

        if (!manifest.IsInitialized && !manifest.InitializeManifest())
            return;

        AirportBaggageDispatcher dispatcher =
            AirportBaggageDispatcher.Instance;

        CargoZone cargoZone =
            dispatcher.GetOrReserveCargoZoneForOperation(
                operationId,
                actualGate.transform.position);

        if (cargoZone == null)
        {
            if (logToConsole)
            {
                Debug.LogWarning(
                    $"PassengerCoordinator: No cargo zone could be reserved " +
                    $"for checked baggage on {operationId}.",
                    this);
            }

            return;
        }

        int transferred =
            CheckinLuggageVisualDropOff.TransferFlightBaggageToCargoZone(
                operationId,
                cargoZone,
                manifest);

        if (transferred <= 0)
            return;

        // Checked bags are registered at check-in closure, which can be
        // later than the aircraft's normal baggage-loading task. Reopen that
        // task if its timer already completed, then request the tug service.
        if (!matchingAircraft.RequestLateOutgoingCargoAndPassengerBaggageService() &&
            logToConsole)
        {
            Debug.LogWarning(
                $"PassengerCoordinator: Checked baggage was staged for " +
                $"{operationId}, but the aircraft could not start outgoing " +
                "baggage loading.",
                matchingAircraft);
        }

        if (logToConsole)
        {
            Debug.Log(
                $"PassengerCoordinator: Transferred {transferred} checked " +
                $"bag(s) for {operationId} to cargo zone '{cargoZone.name}'.",
                this);
        }
    }

    private void ProcessScheduledOutgoingCarDispatches(
        long previousAbsoluteSecond,
        long currentAbsoluteSecond)
    {
        if (scheduledAircraftSpawner == null || publicTransportManager == null)
            return;

        double intervalSeconds = System.Math.Max(
            60.0, publicTransportManager.BusFrequencyMinutes * 60.0);
        double nextDeparture =
            (System.Math.Floor(previousAbsoluteSecond / intervalSeconds) + 1.0) *
            intervalSeconds;

        while (nextDeparture <= currentAbsoluteSecond)
        {
            scheduledAircraftSpawner.GetPassengerFlightsForBusDeparture(
                nextDeparture,
                publicTransportManager.BusFrequencyMinutes,
                dispatchFlights);

            for (int i = 0; i < dispatchFlights.Count; i++)
            {
                ScheduledPassengerFlight flight = dispatchFlights[i];
                int totalDemand = registeredPassengerCounts.TryGetValue(
                    flight.OperationId, out int demand) ? demand : 0;
                int carPassengers = EnsureOutgoingCarDropoffGroupsSpawned(flight);
                QueueOutgoingBusPassengers(
                    flight, Mathf.Max(0, totalDemand - carPassengers));
            }

            nextDeparture += intervalSeconds;
        }
    }

    private void DispatchOutgoingCarsForCurrentDeparture()
    {
        if (scheduledAircraftSpawner == null || publicTransportManager == null)
            return;

        double intervalSeconds = System.Math.Max(
            60.0, publicTransportManager.BusFrequencyMinutes * 60.0);
        double departureSecond =
            System.Math.Floor(GameTimeManager.SimulationTime / intervalSeconds) *
            intervalSeconds;

        scheduledAircraftSpawner.GetPassengerFlightsForBusDeparture(
            departureSecond,
            publicTransportManager.BusFrequencyMinutes,
            dispatchFlights);

        for (int i = 0; i < dispatchFlights.Count; i++)
        {
            ScheduledPassengerFlight flight = dispatchFlights[i];
            int totalDemand = registeredPassengerCounts.TryGetValue(
                flight.OperationId, out int demand) ? demand : 0;
            int carPassengers = EnsureOutgoingCarDropoffGroupsSpawned(flight);
            QueueOutgoingBusPassengers(
                flight, Mathf.Max(0, totalDemand - carPassengers));
        }
    }

    private void RefreshScheduledPassengerRegistrations()
    {
        if (scheduledAircraftSpawner == null || publicTransportManager == null)
            return;

        long currentDayIndex = GameTimeManager.Instance != null
            ? GameTimeManager.Instance.CurrentDay - 1
            : (long)System.Math.Floor(GameTimeManager.SimulationTime / 86400.0);
        double now = GameTimeManager.SimulationTime;
        double intervalSeconds = System.Math.Max(60.0, publicTransportManager.BusFrequencyMinutes * 60.0);
        float airportRanking = AirportRatingManager.Instance != null
            ? AirportRatingManager.Instance.AirportRating
            : 50f;

        scheduledAircraftSpawner.GetUpcomingPassengerFlights(
            currentDayIndex, currentDayIndex + 2, registrationFlights);

        currentRegistrationIds.Clear();
        for (int i = 0; i < registrationFlights.Count; i++)
        {
            ScheduledPassengerFlight flight = registrationFlights[i];
            if (string.IsNullOrWhiteSpace(flight.OperationId))
                continue;

            long flightAbsoluteSecond =
                flight.ScheduledDayIndex * 86400L + flight.StartMinute * 60L;
            double assignedBusDeparture =
                System.Math.Floor((flightAbsoluteSecond - 3600L) / intervalSeconds) * intervalSeconds;
            if (assignedBusDeparture + 0.01 < now)
                continue;

            currentRegistrationIds.Add(flight.OperationId);
            registeredOperationTypes[flight.OperationId] =
                flight.Definition.OperationType;
            if (registeredPassengerCounts.ContainsKey(flight.OperationId))
                continue;

            GameObject aircraftPrefab =
                flight.Definition.OperationType == FlightOperationType.PassengerOnly
                    ? scheduledAircraftSpawner.PassengerAircraftPrefab
                    : scheduledAircraftSpawner.CargoAndPassengersAircraftPrefab;
            AircraftStats aircraftStats = aircraftPrefab != null
                ? aircraftPrefab.GetComponent<AircraftStats>()
                : null;
            int capacity = aircraftStats != null ? aircraftStats.maxPassengers : 0;
            int outgoingDemand =
                CalculateBookedPassengers(capacity, airportRanking, flight.StartMinute);
            registeredPassengerCounts[flight.OperationId] = outgoingDemand;
            bookedPassengerCounts[flight.OperationId] = outgoingDemand;
            int incomingDemand =
                CalculateBookedPassengers(capacity, airportRanking, flight.StartMinute);
            registeredIncomingPassengerCounts[flight.OperationId] = incomingDemand;
            // Recalculate the inbound split when the aircraft arrives, using
            // the parking and public-transport infrastructure at that time.
        }

        RemoveStalePassengerRegistrations(currentRegistrationIds);
        ProcessScheduledCheckInClosures((long)System.Math.Floor(now));
    }

    private bool transportManagerSubscribed;

    private void SubscribeToTransportManager()
    {
        if (transportManagerSubscribed || publicTransportManager == null)
            return;

        publicTransportManager.BusFrequencyChanged += HandleTransportCapacityChanged;
        publicTransportManager.TrainServiceChanged += HandleTransportCapacityChanged;
        publicTransportManager.UndergroundServiceChanged += HandleTransportCapacityChanged;
        publicTransportManager.FleetChanged += HandleTransportCapacityChanged;
        publicTransportManager.StopsChanged += HandleTransportCapacityChanged;
        transportManagerSubscribed = true;
    }

    private void HandleTransportCapacityChanged()
    {
        NotifyTransportStatisticsChanged();
    }

    private void SubscribeToBusSpawner()
    {
        if (busSpawnerSubscribed || busSpawner == null)
            return;

        busSpawner.BusDispatched += HandleBusDispatched;
        busSpawnerSubscribed = true;
        foreach (KeyValuePair<BusController, List<BusPassengerRecord>> pair in busManifests)
            if (pair.Key != null)
                SubscribeToBus(pair.Key);
        foreach (KeyValuePair<BusController, List<AirlinePassengerAgent>> pair in returnPassengersByBus)
            if (pair.Key != null)
                SubscribeToBus(pair.Key);
    }

    private void OnDisable()
    {
        UnsubscribeFromSimulationSteps();
        ParkingSpace.AvailabilityChanged -= HandleParkingAvailabilityChanged;
        if (transportManagerSubscribed && publicTransportManager != null)
        {
            publicTransportManager.BusFrequencyChanged -= HandleTransportCapacityChanged;
            publicTransportManager.TrainServiceChanged -= HandleTransportCapacityChanged;
            publicTransportManager.UndergroundServiceChanged -= HandleTransportCapacityChanged;
            publicTransportManager.FleetChanged -= HandleTransportCapacityChanged;
            publicTransportManager.StopsChanged -= HandleTransportCapacityChanged;
        }
        transportManagerSubscribed = false;
        PlacedBuilding.BuildingChanged -= HandleParkingBuildingChanged;
        if (busSpawnerSubscribed && busSpawner != null)
            busSpawner.BusDispatched -= HandleBusDispatched;
        busSpawnerSubscribed = false;
        AircraftTurnaroundController.PassengersDeboardingStarted -= HandlePassengersDeboardingStarted;
        PassengerJourneyServicePoint.BoardingCallIssued -= HandleBoardingCallIssued;
        if (AirportPassengerBusDispatcher.Instance != null)
            AirportPassengerBusDispatcher.Instance.BusAssigned -=
                HandleAirportPassengerBusAssigned;

        foreach (KeyValuePair<string, AirportPassengerBusController> pair
                 in airportShuttleBusesByOperationId)
        {
            if (pair.Value == null)
                continue;

            pair.Value.ReadyAtTerminalStop -=
                HandleAirportPassengerBusReadyAtTerminalStop;
            pair.Value.PassengersDeliveredToAircraft -=
                HandleAirportPassengerBusDelivered;
        }

        foreach (KeyValuePair<string, AirportPassengerBusController> pair
                 in arrivalAirportShuttleBusesByOperationId)
            UnsubscribeFromArrivalAirportBus(pair.Value);

        if (subscribedToScheduleReload && scheduledAircraftSpawner != null)
            scheduledAircraftSpawner.PassengerScheduleReloaded -= HandlePassengerScheduleReloaded;
        subscribedToScheduleReload = false;
        if (subscribedGameTimeManager != null)
            subscribedGameTimeManager.GameTimeAdvanced -= HandlePassengerRegistrationTimeAdvanced;
        subscribedGameTimeManager = null;

        foreach (BusController bus in subscribedBuses)
        {
            if (bus == null)
                continue;
            bus.StopReached -= HandleBusStopReached;
            bus.JourneyCompleted -= HandleBusJourneyCompleted;
            bus.StopServiceCompleted -= HandleBusStopServiceCompleted;
            bus.PassengerBoardingFailed -= HandlePassengerBoardingFailed;
            bus.PassengerBoarded -= HandleBusPassengerBoarded;
            bus.PassengerDisembarked -= HandleBusPassengerDisembarked;
            bus.DisembarkingCompleted -= HandleBusDisembarkingCompleted;
        }

        foreach (AirlinePassengerAgent passenger in walkingToBusStopPassengers)
            if (passenger != null)
                passenger.ReachedBusStop -= HandlePassengerReachedBusStop;

        foreach (KeyValuePair<AirlinePassengerAgent, IncomingPassengerRoute> pair
                 in incomingPassengersWaitingForBaggage)
        {
            if (pair.Key != null)
                pair.Key.ReachedBaggageClaim -= HandlePassengerReachedBaggageClaim;
        }

        foreach (KeyValuePair<TrafficTestVehicle, OutgoingCarDropoffGroup> pair in outgoingCarGroupsByVehicle)
        {
            if (pair.Key == null)
                continue;
            pair.Key.Parked -= HandleOutgoingPassengerCarParked;
            pair.Key.RoadsideDropoffStarted -= HandleOutgoingPassengerCarRoadsideDropoff;
            pair.Key.Exited -= HandleOutgoingPassengerCarExited;
        }

        foreach (KeyValuePair<TrafficTestVehicle, IncomingCarPickupGroup> pair in incomingCarGroupsByVehicle)
        {
            if (pair.Key == null)
                continue;
            pair.Key.Parked -= HandleIncomingPickupCarParked;
            pair.Key.Exited -= HandleIncomingPickupCarExited;
        }

        foreach (KeyValuePair<AirlinePassengerAgent, IncomingCarPickupGroup> pair in incomingCarGroupsByPassenger)
            if (pair.Key != null)
                pair.Key.ReachedCarPickup -= HandlePassengerReachedIncomingCar;
    }

    private void OnEnable()
    {
        SubscribeToSimulationSteps();
        ParkingSpace.AvailabilityChanged += HandleParkingAvailabilityChanged;
        parkingSpaceCacheDirty = true;
        parkingOccupancyDirty = true;
        if (publicTransportManager == null)
            publicTransportManager = FindAnyObjectByType<PublicTransportManager>();
        SubscribeToTransportManager();
        RefreshParkingSpaceCache();
        ResolvePassengerRoadsideDependencies();
        PlacedBuilding.BuildingChanged += HandleParkingBuildingChanged;
        if (instance == this)
        {
            AircraftTurnaroundController.PassengersDeboardingStarted += HandlePassengersDeboardingStarted;
            PassengerJourneyServicePoint.BoardingCallIssued += HandleBoardingCallIssued;
            AirportPassengerBusDispatcher dispatcher =
                AirportPassengerBusDispatcher.GetOrCreateInstance();
            dispatcher.BusAssigned -= HandleAirportPassengerBusAssigned;
            dispatcher.BusAssigned += HandleAirportPassengerBusAssigned;

            foreach (KeyValuePair<string, AirportPassengerBusController> pair
                     in airportShuttleBusesByOperationId)
            {
                if (pair.Value == null)
                    continue;

                pair.Value.ReadyAtTerminalStop -=
                    HandleAirportPassengerBusReadyAtTerminalStop;
                pair.Value.ReadyAtTerminalStop +=
                    HandleAirportPassengerBusReadyAtTerminalStop;
                pair.Value.PassengersDeliveredToAircraft -=
                    HandleAirportPassengerBusDelivered;
                pair.Value.PassengersDeliveredToAircraft +=
                    HandleAirportPassengerBusDelivered;
                if (pair.Value.IsReadyAtTerminalStop)
                    HandleAirportPassengerBusReadyAtTerminalStop(pair.Value);
            }

            foreach (KeyValuePair<string, AirportPassengerBusController> pair
                     in arrivalAirportShuttleBusesByOperationId)
            {
                AirportPassengerBusController bus = pair.Value;
                if (bus == null)
                    continue;

                bus.ReadyAtAircraftGate -= HandleArrivalAirportBusReadyAtAircraftGate;
                bus.ReadyAtAircraftGate += HandleArrivalAirportBusReadyAtAircraftGate;
                bus.PassengerDeliveredToTerminal -= HandleArrivalAirportBusPassengerDelivered;
                bus.PassengerDeliveredToTerminal += HandleArrivalAirportBusPassengerDelivered;
                bus.PassengersDeliveredToTerminal -= HandleArrivalAirportBusDelivered;
                bus.PassengersDeliveredToTerminal += HandleArrivalAirportBusDelivered;
                bus.ArrivalDispatchFailed -= HandleArrivalAirportBusDispatchFailed;
                bus.ArrivalDispatchFailed += HandleArrivalAirportBusDispatchFailed;
                if (bus.IsWaitingAtAircraftGate)
                    HandleArrivalAirportBusReadyAtAircraftGate(bus);
            }

            if (logToConsole)
                Debug.Log("PassengerCoordinator: Subscribed to aircraft passenger deboarding and boarding events.", this);
            SubscribeToBusSpawner();
            SubscribeToScheduleAndTime();

            foreach (BusController bus in subscribedBuses)
            {
                if (bus == null)
                    continue;
                bus.StopReached += HandleBusStopReached;
                bus.JourneyCompleted += HandleBusJourneyCompleted;
                bus.StopServiceCompleted += HandleBusStopServiceCompleted;
                bus.PassengerBoardingFailed += HandlePassengerBoardingFailed;
                bus.PassengerBoarded += HandleBusPassengerBoarded;
                bus.PassengerDisembarked += HandleBusPassengerDisembarked;
                bus.DisembarkingCompleted += HandleBusDisembarkingCompleted;
            }

            List<AirlinePassengerAgent> alreadyWaiting = new List<AirlinePassengerAgent>();
            foreach (AirlinePassengerAgent passenger in walkingToBusStopPassengers)
            {
                if (passenger == null)
                    continue;

                passenger.ReachedBusStop += HandlePassengerReachedBusStop;
                if (passenger.State == AirlinePassengerAgent.JourneyState.WaitingForBus)
                    alreadyWaiting.Add(passenger);
            }

            for (int i = 0; i < alreadyWaiting.Count; i++)
                HandlePassengerReachedBusStop(alreadyWaiting[i]);

            foreach (KeyValuePair<AirlinePassengerAgent, IncomingPassengerRoute> pair
                     in incomingPassengersWaitingForBaggage)
            {
                if (pair.Key != null)
                {
                    pair.Key.ReachedBaggageClaim -=
                        HandlePassengerReachedBaggageClaim;
                    pair.Key.ReachedBaggageClaim +=
                        HandlePassengerReachedBaggageClaim;
                }
            }

            foreach (KeyValuePair<TrafficTestVehicle, OutgoingCarDropoffGroup> pair in outgoingCarGroupsByVehicle)
            {
                if (pair.Key == null)
                    continue;
                pair.Key.Parked -= HandleOutgoingPassengerCarParked;
                pair.Key.RoadsideDropoffStarted -= HandleOutgoingPassengerCarRoadsideDropoff;
                pair.Key.Exited -= HandleOutgoingPassengerCarExited;
                pair.Key.Parked += HandleOutgoingPassengerCarParked;
                pair.Key.RoadsideDropoffStarted += HandleOutgoingPassengerCarRoadsideDropoff;
                pair.Key.Exited += HandleOutgoingPassengerCarExited;

                if (!pair.Value.PassengersSpawned)
                {
                    if (pair.Key.IsParked)
                        HandleOutgoingPassengerCarParked(pair.Key);
                    else if (pair.Key.CurrentState ==
                             TrafficTestVehicle.VehicleState.WaitingAtRoadsideDropoff)
                        HandleOutgoingPassengerCarRoadsideDropoff(pair.Key);
                }
            }

            foreach (KeyValuePair<TrafficTestVehicle, IncomingCarPickupGroup> pair in incomingCarGroupsByVehicle)
            {
                if (pair.Key == null)
                    continue;
                pair.Key.Parked -= HandleIncomingPickupCarParked;
                pair.Key.Exited -= HandleIncomingPickupCarExited;
                pair.Key.Parked += HandleIncomingPickupCarParked;
                pair.Key.Exited += HandleIncomingPickupCarExited;
                if (pair.Key.IsParked)
                    HandleIncomingPickupCarParked(pair.Key);
            }

            List<AirlinePassengerAgent> alreadyAtCarPickup =
                new List<AirlinePassengerAgent>();
            foreach (KeyValuePair<AirlinePassengerAgent, IncomingCarPickupGroup> pair in incomingCarGroupsByPassenger)
            {
                if (pair.Key == null)
                    continue;
                pair.Key.ReachedCarPickup -= HandlePassengerReachedIncomingCar;
                pair.Key.ReachedCarPickup += HandlePassengerReachedIncomingCar;
                if (pair.Key.State == AirlinePassengerAgent.JourneyState.AtCarPickup)
                    alreadyAtCarPickup.Add(pair.Key);
            }

            for (int i = 0; i < alreadyAtCarPickup.Count; i++)
                HandlePassengerReachedIncomingCar(alreadyAtCarPickup[i]);

            TrySpawnPendingIncomingCarPickups();
        }
    }

    private void SubscribeToBus(BusController bus)
    {
        if (bus == null || !subscribedBuses.Add(bus))
            return;

        bus.StopReached += HandleBusStopReached;
        bus.JourneyCompleted += HandleBusJourneyCompleted;
        bus.StopServiceCompleted += HandleBusStopServiceCompleted;
        bus.PassengerBoardingFailed += HandlePassengerBoardingFailed;
        bus.PassengerBoarded += HandleBusPassengerBoarded;
        bus.PassengerDisembarked += HandleBusPassengerDisembarked;
        bus.DisembarkingCompleted += HandleBusDisembarkingCompleted;
    }

    private void HandleBusDispatched(BusController bus)
    {
        if (bus == null)
            return;

        SubscribeToBus(bus);
        if (airlinePassengerPrefab == null)
            return;

        if (scheduledAircraftSpawner != null && publicTransportManager != null)
        {
            double intervalSeconds = System.Math.Max(
                60.0, publicTransportManager.BusFrequencyMinutes * 60.0);
            double now = GameTimeManager.SimulationTime;
            double departureSecond =
                System.Math.Floor(now / intervalSeconds + 1e-7) * intervalSeconds;
            scheduledAircraftSpawner.GetPassengerFlightsForBusDeparture(
                departureSecond,
                publicTransportManager.BusFrequencyMinutes,
                dispatchFlights);

            for (int i = 0; i < dispatchFlights.Count; i++)
            {
                ScheduledPassengerFlight flight = dispatchFlights[i];
                int totalDemand = registeredPassengerCounts.TryGetValue(
                    flight.OperationId, out int demand) ? demand : 0;
                int carPassengers = EnsureOutgoingCarDropoffGroupsSpawned(flight);
                QueueOutgoingBusPassengers(
                    flight, Mathf.Max(0, totalDemand - carPassengers));
            }
        }

        // Older flight manifests are served first. Overflow remains queued
        // until a later timetable departure has capacity.
        List<BusPassengerRecord> manifest = new List<BusPassengerRecord>();
        LoadPendingOutgoingBusPassengers(bus, manifest);
        if (manifest.Count > 0)
            busManifests[bus] = manifest;
        busPeakLoads[bus] = bus.OnboardPassengerCount;

        NotifyTransportStatisticsChanged();
    }

    private void QueueOutgoingBusPassengers(
        ScheduledPassengerFlight flight,
        int passengerCount)
    {
        if (passengerCount <= 0 ||
            string.IsNullOrWhiteSpace(flight.OperationId) ||
            missedFlightOperationIds.Contains(flight.OperationId) ||
            checkInClosedOperationIds.Contains(flight.OperationId) ||
            !pendingOutgoingBusQueuedOperationIds.Add(flight.OperationId))
            return;

        pendingOutgoingBusPassengerCounts[flight.OperationId] = passengerCount;
        pendingOutgoingBusGateIds[flight.OperationId] = flight.GateStableId;
        pendingOutgoingBusQueueStartTimes[flight.OperationId] =
            GameTimeManager.SimulationTime;
        pendingOutgoingBusOperationIds.Enqueue(flight.OperationId);
        NotifyTransportStatisticsChanged();
    }

    private void LoadPendingOutgoingBusPassengers(
        BusController bus,
        List<BusPassengerRecord> manifest)
    {
        while (bus != null && bus.AvailablePassengerCapacity > 0 &&
               pendingOutgoingBusOperationIds.Count > 0)
        {
            string operationId = pendingOutgoingBusOperationIds.Peek();
            if (!pendingOutgoingBusPassengerCounts.TryGetValue(
                operationId, out int remaining) || remaining <= 0)
            {
                pendingOutgoingBusOperationIds.Dequeue();
                pendingOutgoingBusQueuedOperationIds.Remove(operationId);
                pendingOutgoingBusPassengerCounts.Remove(operationId);
                pendingOutgoingBusGateIds.Remove(operationId);
                pendingOutgoingBusQueueStartTimes.Remove(operationId);
                continue;
            }

            pendingOutgoingBusGateIds.TryGetValue(
                operationId, out string gateStableId);
            Vector3 spawnPosition = bus.transform.position + Vector3.up * 0.1f;
            GameObject passengerObject = Instantiate(
                airlinePassengerPrefab, spawnPosition, Quaternion.identity);
            AirlinePassengerAgent agent =
                passengerObject.GetComponent<AirlinePassengerAgent>();

            if (agent == null || !agent.Initialize(
                operationId, PassengerIdentity.TransportMode.Bus))
            {
                Destroy(passengerObject);
                Debug.LogWarning(
                    $"PassengerCoordinator: Could not create a queued bus passenger for flight {operationId}; they will remain queued for the next bus.",
                    this);
                break;
            }

            agent.SetDepartureGateStableId(gateStableId);
            agent.SetCheckedBaggage(
                GetNextCheckedBaggageAssignment(operationId));

            if (agent.Movement != null)
                agent.Movement.AlignFeetToGround(spawnPosition);

            if (!bus.TryBoardPassenger(agent))
            {
                Destroy(passengerObject);
                break;
            }

            manifest.Add(new BusPassengerRecord
            {
                Agent = agent,
                GateStableId = gateStableId
            });
            if (pendingOutgoingBusQueueStartTimes.TryGetValue(
                operationId, out double queuedAt))
            {
                cumulativeBusWaitSeconds += System.Math.Max(
                    0.0, GameTimeManager.SimulationTime - queuedAt);
                completedBusWaitMeasurements++;
            }
            remaining--;
            if (remaining > 0)
            {
                pendingOutgoingBusPassengerCounts[operationId] = remaining;
            }
            else
            {
                pendingOutgoingBusPassengerCounts.Remove(operationId);
                pendingOutgoingBusGateIds.Remove(operationId);
                pendingOutgoingBusQueueStartTimes.Remove(operationId);
                pendingOutgoingBusQueuedOperationIds.Remove(operationId);
                pendingOutgoingBusOperationIds.Dequeue();
            }
        }

        NotifyTransportStatisticsChanged();
    }

    private void HandleBusStopReached(BusController bus, PlacedBuilding stop)
    {
        if (bus == null || stop == null || bus.FirstStop != stop)
            return;

        if (!busManifests.TryGetValue(bus, out List<BusPassengerRecord> manifest))
            return;

        for (int i = manifest.Count - 1; i >= 0; i--)
        {
            BusPassengerRecord record = manifest[i];
            if (record == null || record.Agent == null)
            {
                manifest.RemoveAt(i);
                continue;
            }

            AirlinePassengerAgent passenger = record.Agent;
            if (queuedForBusDisembarking.Contains(passenger))
                continue;

            if (gateRegistry == null ||
                !gateRegistry.TryGetGate(record.GateStableId, out AircraftGate gate) ||
                gate == null)
            {
                Debug.LogWarning(
                    $"PassengerCoordinator: Could not find gate '{record.GateStableId}' for flight {passenger.FlightOperationId}; passenger remains on the bus.",
                    this);
                continue;
            }

            if (pedestrianPathfinder == null ||
                !pedestrianPathfinder.TryFindBusStopWaitingPosition(
                    stop.transform.position,
                    Random.Range(-2.5f, 2.5f),
                    Random.Range(1.1f, 2.2f),
                    8,
                    out Vector3 disembarkPosition))
            {
                Debug.LogWarning(
                    $"PassengerCoordinator: Could not find a walkable disembark position beside stop {stop.name} for flight {passenger.FlightOperationId}.",
                    this);
                continue;
            }

            PlacedBuilding gateFootprint = gate.GetComponent<PlacedBuilding>();
            if (gateFootprint == null)
                gateFootprint = gate.GetComponentInParent<PlacedBuilding>();

            if (bus.QueuePassengerForDisembarking(
                passenger, disembarkPosition, gate.transform.position,
                stop, gateFootprint))
                queuedForBusDisembarking.Add(passenger);
        }

        if (manifest.Count == 0)
            busManifests.Remove(bus);
    }

    private void HandleBusPassengerDisembarked(
        BusController bus, AirlinePassengerAgent passenger, bool succeeded)
    {
        if (passenger == null)
            return;

        queuedForBusDisembarking.Remove(passenger);
        if (!succeeded)
        {
            Debug.LogWarning(
                $"PassengerCoordinator: Passenger for flight {passenger.FlightOperationId} could not disembark and remains assigned to the bus.",
                passenger);
            return;
        }

        busPassengersTransported++;
        NotifyTransportStatisticsChanged();

        if (busManifests.TryGetValue(bus, out List<BusPassengerRecord> manifest))
        {
            for (int i = manifest.Count - 1; i >= 0; i--)
            {
                if (manifest[i] != null && manifest[i].Agent == passenger)
                    manifest.RemoveAt(i);
            }
            if (manifest.Count == 0)
                busManifests.Remove(bus);
        }

        string operationId = passenger.FlightOperationId;
        if (!terminalPassengersByOperationId.TryGetValue(
            operationId, out List<AirlinePassengerAgent> flightPassengers))
        {
            flightPassengers = new List<AirlinePassengerAgent>();
            terminalPassengersByOperationId.Add(operationId, flightPassengers);
        }
        flightPassengers.Add(passenger);
        NotifyPassengerBoardingStartedIfReady(operationId, passenger);
    }

    private void HandleBusDisembarkingCompleted(BusController bus)
    {
        // Arriving passengers are released to board only after every queued
        // onboard passenger has finished leaving this bus.
        BoardWaitingReturnPassengers(bus);
    }

    private void BoardWaitingReturnPassengers(BusController bus)
    {
        if (bus == null || waitingReturnPassengers.Count == 0 ||
            !bus.IsBoardingOpen)
            return;

        int passengersToCheck = waitingReturnPassengers.Count;
        while (passengersToCheck-- > 0 && bus.IsBoardingOpen &&
               waitingReturnPassengers.Count > 0)
        {
            AirlinePassengerAgent passenger = waitingReturnPassengers.Dequeue();
            if (passenger == null)
                continue;

            if (passenger.State != AirlinePassengerAgent.JourneyState.WaitingForBus)
            {
                waitingReturnPassengerSet.Remove(passenger);
                continue;
            }

            // Keep the passenger's FIFO place while they briefly leave the stop
            // to satisfy a need. They can board on a later bus once they return.
            if (!passenger.CanBoardBus)
            {
                waitingReturnPassengers.Enqueue(passenger);
                continue;
            }

            if (!QueueReturnPassengerForBus(bus, passenger))
            {
                waitingReturnPassengers.Enqueue(passenger);
                break;
            }
        }
    }

    private void HandleBusJourneyCompleted(BusController bus)
    {
        if (bus == null)
            return;

        if (busPeakLoads.TryGetValue(bus, out int peakLoad))
        {
            lastBusPeakLoadPercent = Mathf.Clamp(
                peakLoad * 100f / Mathf.Max(1, bus.PassengerCapacity), 0f, 100f);
            cumulativeBusPeakLoadRatio += lastBusPeakLoadPercent / 100.0;
            completedBusLoadMeasurements++;
            busPeakLoads.Remove(bus);
            NotifyTransportStatisticsChanged();
        }

        // Homebound passengers are delivered when the bus reaches its exit.
        // Do not return early: an unfinished departing manifest must also be
        // cleaned up, and the bus event subscriptions must always be released.
        if (returnPassengersByBus.TryGetValue(bus, out List<AirlinePassengerAgent> passengers))
        {
            for (int i = 0; i < passengers.Count; i++)
                if (passengers[i] != null)
                {
                    waitingReturnPassengerSet.Remove(passengers[i]);
                    busPassengersTransported++;
                    passengers[i].CompleteReturnBusJourney();
                }
            returnPassengersByBus.Remove(bus);
            NotifyTransportStatisticsChanged();
        }

        if (busManifests.TryGetValue(bus, out List<BusPassengerRecord> unfinishedManifest))
        {
            for (int i = 0; i < unfinishedManifest.Count; i++)
            {
                AirlinePassengerAgent passenger = unfinishedManifest[i] != null
                    ? unfinishedManifest[i].Agent
                    : null;
                if (passenger == null)
                    continue;

                Debug.LogWarning(
                    $"PassengerCoordinator: Flight passenger {passenger.FlightOperationId} could not reach its assigned gate before the bus exited.",
                    passenger);
                passenger.SetVisitorExperienceToZero();
                passenger.AbandonJourney();
                Destroy(passenger.gameObject);
            }
            busManifests.Remove(bus);
        }

        bus.StopReached -= HandleBusStopReached;
        bus.JourneyCompleted -= HandleBusJourneyCompleted;
        bus.StopServiceCompleted -= HandleBusStopServiceCompleted;
        bus.PassengerBoardingFailed -= HandlePassengerBoardingFailed;
        bus.PassengerBoarded -= HandleBusPassengerBoarded;
        bus.PassengerDisembarked -= HandleBusPassengerDisembarked;
        bus.DisembarkingCompleted -= HandleBusDisembarkingCompleted;
        subscribedBuses.Remove(bus);
    }

    private void HandlePassengersDeboardingStarted(AircraftTurnaroundController turnaround)
    {
        if (turnaround == null)
            return;

        AircraftFlightIdentity identity =
            turnaround.GetComponent<AircraftFlightIdentity>();
        AircraftStats stats = turnaround.GetComponent<AircraftStats>();
        if (identity == null || !identity.IsInitialized ||
            identity.Definition == null || stats == null ||
            (identity.Definition.OperationType != FlightOperationType.PassengerOnly &&
             identity.Definition.OperationType != FlightOperationType.CargoAndPassengers))
        {
            Debug.LogError(
                $"PassengerCoordinator: Cannot resolve the passenger flight manifest for '{turnaround.name}'. Deboarding remains in progress.",
                turnaround);
            return;
        }

        if (stats.IncomingPassengers <= 0)
        {
            turnaround.CompleteExternalDeboarding();
            return;
        }

        if (airlinePassengerPrefab == null)
        {
            Debug.LogError(
                $"PassengerCoordinator: Airline passenger prefab is missing. Deboarding for flight {identity.FlightNumber} remains in progress.",
                turnaround);
            return;
        }

        IncomingPassengerSpawnJob job;
        if (pendingArrivalAirportShuttleJobs.TryGetValue(
                identity.OperationId, out job))
        {
            // Keep the job registered until the bus has delivered every
            // arriving passenger, including passengers on later trips.
        }
        else
        {
            job = CreateIncomingPassengerSpawnJob(
                turnaround, identity, stats, false);
        }

        if (job == null)
        {
            Debug.LogError(
                $"PassengerCoordinator: Could not create the incoming passenger spawn job for flight {identity.FlightNumber}.",
                turnaround);
            return;
        }

        if (logToConsole)
            Debug.Log(
                $"PassengerCoordinator: Starting deboarding for flight {identity.FlightNumber}: {job.PassengerCount} real passenger agent(s), one per simulated second.",
                turnaround);

        incomingPassengerSpawnJobs.Enqueue(job);
    }

    private void HandlePassengerReachedBusStop(AirlinePassengerAgent passenger)
    {
        if (passenger == null)
            return;

        passenger.ReachedBusStop -= HandlePassengerReachedBusStop;
        walkingToBusStopPassengers.Remove(passenger);
        if (passenger.State != AirlinePassengerAgent.JourneyState.WaitingForBus ||
            waitingReturnPassengerSet.Contains(passenger))
            return;

        // If a bus is still boarding at the stop, late arrivals join that
        // bus immediately. Otherwise they wait for the next bus.
        foreach (BusController bus in subscribedBuses)
        {
            if (bus == null || !bus.IsBoardingOpen)
                continue;

            if (QueueReturnPassengerForBus(bus, passenger))
                return;
        }

        if (waitingReturnPassengerSet.Add(passenger))
        {
            busWaitStartTimes[passenger] = GameTimeManager.SimulationTime;
            waitingReturnPassengers.Enqueue(passenger);
            NotifyTransportStatisticsChanged();
        }
    }

    private bool QueueReturnPassengerForBus(
        BusController bus,
        AirlinePassengerAgent passenger)
    {
        if (bus == null || passenger == null || !passenger.CanBoardBus ||
            !bus.QueuePassengerForBoarding(passenger))
            return false;

        // Once assigned to an open bus, stop optional detours so the passenger
        // stays at the stop and is ready for the bus's boarding callback.
        passenger.PauseWaitingForBusNeedsForBoarding();

        if (!busWaitStartTimes.ContainsKey(passenger))
            busWaitStartTimes[passenger] = GameTimeManager.SimulationTime;

        waitingReturnPassengerSet.Add(passenger);
        if (!returnPassengersByBus.TryGetValue(
            bus, out List<AirlinePassengerAgent> onboardReturnPassengers))
        {
            onboardReturnPassengers = new List<AirlinePassengerAgent>();
            returnPassengersByBus.Add(bus, onboardReturnPassengers);
        }

        onboardReturnPassengers.Add(passenger);
        NotifyTransportStatisticsChanged();
        return true;
    }

    private void HandleBusPassengerBoarded(
        BusController bus,
        AirlinePassengerAgent passenger)
    {
        if (passenger == null)
            return;

        if (bus != null && busPeakLoads.TryGetValue(bus, out int peakLoad))
        {
            int currentLoad = bus.OnboardPassengerCount;
            if (currentLoad > peakLoad)
                busPeakLoads[bus] = currentLoad;
        }

        waitingReturnPassengerSet.Remove(passenger);
        if (busWaitStartTimes.TryGetValue(passenger, out double waitStartedAt))
        {
            cumulativeBusWaitSeconds += System.Math.Max(
                0.0, GameTimeManager.SimulationTime - waitStartedAt);
            completedBusWaitMeasurements++;
            busWaitStartTimes.Remove(passenger);
        }

        NotifyTransportStatisticsChanged();
    }

    private void HandleBusStopServiceCompleted(BusController bus)
    {
        // The bus has closed boarding. Passengers who arrive from this point
        // remain in the shared waiting queue for the next bus.
    }

    private void HandlePassengerBoardingFailed(
        BusController bus,
        AirlinePassengerAgent passenger)
    {
        if (bus == null || passenger == null)
            return;

        if (returnPassengersByBus.TryGetValue(
            bus, out List<AirlinePassengerAgent> assignedPassengers))
        {
            assignedPassengers.Remove(passenger);
            if (assignedPassengers.Count == 0)
                returnPassengersByBus.Remove(bus);
        }

        // Keep a passenger in the shared queue only if they are still in a
        // state where another bus can accept them.
        if (passenger.State == AirlinePassengerAgent.JourneyState.WaitingForBus)
        {
            // Remove the marker created when this passenger first joined the
            // queue so a failed boarding attempt can enqueue them again.
            waitingReturnPassengerSet.Remove(passenger);
            if (waitingReturnPassengerSet.Add(passenger))
            {
                passenger.ResumeWaitingForBusNeeds();
                waitingReturnPassengers.Enqueue(passenger);
                NotifyTransportStatisticsChanged();
            }
        }
        else
        {
            waitingReturnPassengerSet.Remove(passenger);
        }
    }

    private void OnDestroy()
    {
        if (instance == this)
            instance = null;
    }

    /// <summary>
    /// Calculates and assigns the booked outgoing passengers for a scheduled
    /// PassengerOnly or CargoAndPassengers flight. Flight-level passenger
    /// setup is owned by this coordinator rather than the aircraft spawner.
    /// </summary>
    public bool ConfigureScheduledFlightPassengers(
        AircraftStats aircraftStats,
        AircraftFlightIdentity flightIdentity)
    {
        if (aircraftStats == null || flightIdentity == null ||
            !flightIdentity.IsInitialized ||
            flightIdentity.Definition == null ||
            (flightIdentity.Definition.OperationType != FlightOperationType.PassengerOnly &&
             flightIdentity.Definition.OperationType != FlightOperationType.CargoAndPassengers))
        {
            return false;
        }

        if (!bookedPassengerCounts.TryGetValue(flightIdentity.OperationId, out int bookedPassengers))
        {
            bookedPassengers = 0;
            Debug.LogWarning(
                $"PassengerCoordinator: No bus manifest was registered for flight {flightIdentity.FlightNumber}; outgoing passenger count is set to zero.",
                aircraftStats);
        }

        aircraftStats.SetOutgoingPassengers(bookedPassengers);
        if (registeredIncomingPassengerCounts.TryGetValue(
            flightIdentity.OperationId, out int incomingPassengers))
        {
            aircraftStats.SetIncomingPassengers(incomingPassengers);
        }
        else
        {
            Debug.LogWarning(
                $"PassengerCoordinator: No incoming passenger demand was registered for flight {flightIdentity.FlightNumber}; incoming passengers set to zero.",
                aircraftStats);
            aircraftStats.SetIncomingPassengers(0);
        }
        return true;
    }

    public void UpdateScheduledFlightGate(AircraftFlightIdentity flightIdentity)
    {
        if (flightIdentity == null || !flightIdentity.IsInitialized ||
            !flightIdentity.HasActualGate || gateRegistry == null)
        {
            return;
        }

        if (!gateRegistry.TryGetGate(
            flightIdentity.ActualGateStableId, out AircraftGate actualGate) ||
            actualGate == null)
        {
            return;
        }

        string operationId = flightIdentity.OperationId;
        string actualGateStableId = actualGate.StableId;
        PlacedBuilding actualGateFootprint =
            actualGate.GetComponent<PlacedBuilding>();
        if (actualGateFootprint == null)
            actualGateFootprint = actualGate.GetComponentInParent<PlacedBuilding>();

        // Update passengers that are still waiting for a bus.
        if (pendingOutgoingBusGateIds.ContainsKey(operationId))
            pendingOutgoingBusGateIds[operationId] = actualGateStableId;

        // Update passengers already loaded onto buses. The manifest's gate
        // identity is also used when the bus releases them at the terminal.
        foreach (KeyValuePair<BusController, List<BusPassengerRecord>> pair
                 in busManifests)
        {
            List<BusPassengerRecord> manifest = pair.Value;
            for (int i = 0; i < manifest.Count; i++)
            {
                BusPassengerRecord record = manifest[i];
                if (record == null || record.Agent == null ||
                    record.Agent.FlightOperationId != operationId)
                {
                    continue;
                }

                record.GateStableId = actualGateStableId;
                record.Agent.SetDepartureGateStableId(actualGateStableId);
            }
        }

        // Car groups may still be en route and have not spawned their
        // passengers yet, so update their destination as well.
        foreach (KeyValuePair<TrafficTestVehicle, OutgoingCarDropoffGroup> pair
                 in outgoingCarGroupsByVehicle)
        {
            OutgoingCarDropoffGroup group = pair.Value;
            if (group == null || group.OperationId != operationId)
                continue;

            group.Gate = actualGate;
            group.GateFootprint = actualGateFootprint;
        }

        if (terminalPassengersByOperationId.TryGetValue(
            operationId, out List<AirlinePassengerAgent> passengers))
        {
            for (int i = 0; i < passengers.Count; i++)
            {
                AirlinePassengerAgent passenger = passengers[i];
                if (passenger == null)
                    continue;

                passenger.SetDepartureGateStableId(actualGateStableId);
                passenger.RedirectToTerminal(actualGate.transform.position);
            }
        }

        // Keep the terminal passenger list until the aircraft's boarding task
        // consumes it. These visible agents are the outbound flight manifest.
    }

    public void ForgetScheduledFlightPassengerCount(string operationId)
    {
        if (!string.IsNullOrWhiteSpace(operationId))
            bookedPassengerCounts.Remove(operationId);
    }

    private void RemoveStalePassengerRegistrations(HashSet<string> activeOperationIds)
    {
        List<string> staleOperationIds = null;
        foreach (string operationId in registeredPassengerCounts.Keys)
        {
            if (activeOperationIds.Contains(operationId))
                continue;
            if (staleOperationIds == null)
                staleOperationIds = new List<string>();
            staleOperationIds.Add(operationId);
        }

        if (staleOperationIds == null)
            return;
        for (int i = 0; i < staleOperationIds.Count; i++)
        {
            registeredPassengerCounts.Remove(staleOperationIds[i]);
            registeredOperationTypes.Remove(staleOperationIds[i]);
            outgoingPassengerBaggageAssignments.Remove(staleOperationIds[i]);
            incomingPassengerBaggageAssignments.Remove(staleOperationIds[i]);
            if (incomingBaggageClaimZonesByOperationId.Remove(
                    staleOperationIds[i]) &&
                AirportBaggageDispatcher.Instance != null)
            {
                AirportBaggageDispatcher.Instance
                    .ReleaseBaggageClaimZoneAssignment(staleOperationIds[i]);
            }
            registeredIncomingPassengerCounts.Remove(staleOperationIds[i]);
            spawnedOutgoingCarPassengerCounts.Remove(staleOperationIds[i]);
            outgoingCarDispatchProcessedOperationIds.Remove(staleOperationIds[i]);
            pendingOutgoingBusPassengerCounts.Remove(staleOperationIds[i]);
            pendingOutgoingBusGateIds.Remove(staleOperationIds[i]);
            pendingOutgoingBusQueueStartTimes.Remove(staleOperationIds[i]);
            pendingOutgoingBusQueuedOperationIds.Remove(staleOperationIds[i]);
            missedFlightOperationIds.Remove(staleOperationIds[i]);
            checkInClosedOperationIds.Remove(staleOperationIds[i]);
        }

        NotifyTransportStatisticsChanged();
    }

    private int CalculateCarPassengerCount(int totalPassengers)
    {
        if (totalPassengers <= 0)
            return 0;

        float busCapacityPerHour = publicTransportManager != null
            ? publicTransportManager.GetServiceCapacityPerHour(
                PassengerIdentity.TransportMode.Bus, EffectiveBusCapacityPerDeparture)
            : 0f;
        float trainCapacityPerHour = publicTransportManager != null
            ? publicTransportManager.GetServiceCapacityPerHour(
                PassengerIdentity.TransportMode.Train, EffectiveBusCapacityPerDeparture)
            : 0f;
        float undergroundCapacityPerHour = publicTransportManager != null
            ? publicTransportManager.GetServiceCapacityPerHour(
                PassengerIdentity.TransportMode.Underground, EffectiveBusCapacityPerDeparture)
            : 0f;

        float demandTarget = Mathf.Max(1, targetHourlyPassengerDemand);
        float busScore = busTransportWeight *
            Mathf.Clamp01(busCapacityPerHour / demandTarget);
        // Keep calculating potential rail scores for diagnostics and the
        // future mode allocator, but do not allocate passengers until those
        // passenger journeys have been implemented.
        float trainPotentialScore = trainTransportWeight *
            Mathf.Clamp01(trainCapacityPerHour / demandTarget);
        float undergroundPotentialScore = undergroundTransportWeight *
            Mathf.Clamp01(undergroundCapacityPerHour / demandTarget);
        float trainScore = 0f;
        float undergroundScore = 0f;

        EnsureParkingSpaceCache();
        int totalParkingSpaces = cachedParkingSpaceCount;
        float parkingCapacityFactor = Mathf.Clamp01(
            (float)totalParkingSpaces / Mathf.Max(1, targetParkingSpaceCount));

        // A passenger car is expected to occupy the space for the mean of the
        // configured 2–15 minute dwell range.
        const float expectedParkingMinutes = 8.5f;
        float expectedParkingCost =
            Mathf.Max(0f, passengerCarParkingFeePerMinute) * expectedParkingMinutes;
        float parkingPriceFactor = 1f /
            (1f + expectedParkingCost / Mathf.Max(0.01f, referenceParkingCost));

        float carScore =
            carTransportWeight * parkingCapacityFactor * parkingPriceFactor;

        float totalScore = busScore + trainScore + undergroundScore + carScore;
        if (totalScore <= 0.0001f)
        {
            // If no public-transport service can carry passengers, use cars
            // as the fallback; their vehicles can use the roadside drop-off.
            return carTransportWeight > 0f ? totalPassengers : 0;
        }

        int carPassengers = Mathf.RoundToInt(
            totalPassengers * carScore / totalScore);

        if (logToConsole)
        {
            Debug.Log(
                $"Passenger transport split | Demand: {totalPassengers} | " +
                $"Bus capacity/h: {busCapacityPerHour:F1} | Train capacity/h: {trainCapacityPerHour:F1} | " +
                $"Underground capacity/h: {undergroundCapacityPerHour:F1} | " +
                $"Scores B/T/U/C: {busScore:F2}/{trainScore:F2}/{undergroundScore:F2}/{carScore:F2} | " +
                $"Potential rail scores T/U: {trainPotentialScore:F2}/{undergroundPotentialScore:F2} | " +
                $"Parking spaces: {totalParkingSpaces} | Fee/min: {passengerCarParkingFeePerMinute:F2} | " +
                $"Cars: {carPassengers} | Bus: {totalPassengers - carPassengers}",
                this);
        }

        return Mathf.Clamp(carPassengers, 0, totalPassengers);
    }

    private void QueueIncomingCarPickupGroups(IncomingPassengerSpawnJob job)
    {
        if (job == null || !job.SpawnCompleted ||
            job.NextCarPassengerToQueue >= job.CarPassengers.Count)
            return;

        while (job.NextCarPassengerToQueue < job.CarPassengers.Count)
        {
            int remaining =
                job.CarPassengers.Count - job.NextCarPassengerToQueue;
            int groupSize = Mathf.Min(Random.Range(1, 5), remaining);

            IncomingCarPickupGroup group = new IncomingCarPickupGroup
            {
                Gate = job.Gate,
                GateFootprint = job.GateFootprint
            };

            for (int i = 0; i < groupSize; i++)
            {
                AirlinePassengerAgent passenger =
                    job.CarPassengers[job.NextCarPassengerToQueue++];
                if (passenger != null)
                    group.Passengers.Add(passenger);
            }

            if (group.Passengers.Count > 0)
                pendingIncomingCarPickups.Enqueue(group);
        }

        TrySpawnPendingIncomingCarPickups();
    }

    /// <summary>
    /// Creates one randomized checked-baggage assignment for the complete
    /// departing flight manifest. Car and bus passengers consume the same
    /// sequence so the percentage is applied across the flight, not per mode.
    /// </summary>
    private bool GetNextCheckedBaggageAssignment(string operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId) ||
            !registeredOperationTypes.TryGetValue(
                operationId, out FlightOperationType operationType) ||
            operationType != FlightOperationType.CargoAndPassengers)
            return false;

        if (!outgoingPassengerBaggageAssignments.TryGetValue(
            operationId, out PassengerBaggageAssignmentManifest manifest))
        {
            if (!registeredPassengerCounts.TryGetValue(
                operationId, out int passengerCount) || passengerCount <= 0)
                return false;

            bool[] assignments = CreatePassengerBaggageAssignments(
                passengerCount,
                out _);

            manifest = new PassengerBaggageAssignmentManifest
            {
                Assignments = assignments,
                NextPassengerIndex = 0
            };
            outgoingPassengerBaggageAssignments.Add(operationId, manifest);
        }

        int passengerIndex = manifest.NextPassengerIndex++;
        return passengerIndex >= 0 &&
               passengerIndex < manifest.Assignments.Length &&
               manifest.Assignments[passengerIndex];
    }

    private int EnsureOutgoingCarDropoffGroupsSpawned(
        ScheduledPassengerFlight flight)
    {
        if (string.IsNullOrWhiteSpace(flight.OperationId) ||
            checkInClosedOperationIds.Contains(flight.OperationId))
            return 0;

        if (outgoingCarDispatchProcessedOperationIds.Contains(flight.OperationId))
            return spawnedOutgoingCarPassengerCounts.TryGetValue(
                flight.OperationId, out int alreadySpawned)
                ? alreadySpawned
                : 0;

        int totalPassengers =
            registeredPassengerCounts.TryGetValue(
                flight.OperationId, out int registeredCount)
                ? registeredCount
                : 0;
        int requestedPassengers = CalculateCarPassengerCount(totalPassengers);
        int spawnedPassengers =
            SpawnOutgoingCarDropoffGroups(flight, requestedPassengers);

        outgoingCarDispatchProcessedOperationIds.Add(flight.OperationId);
        spawnedOutgoingCarPassengerCounts[flight.OperationId] = spawnedPassengers;
        // Keep the full flight demand. Car failures fall back into the bus queue.
        bookedPassengerCounts[flight.OperationId] = totalPassengers;
        return spawnedPassengers;
    }

    private void ResolvePassengerRoadsideDependencies()
    {
        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();
        if (roadNetwork == null)
            roadNetwork = FindAnyObjectByType<RoadNetwork>();
    }

    private void InvalidatePassengerRoadsideDropoff()
    {
        hasCachedPassengerRoadsideDropoffPosition = false;
    }

    private bool TryGetPassengerRoadsideDropoffPosition(out Vector3 position)
    {
        ResolvePassengerRoadsideDependencies();
        position = Vector3.zero;

        if (gridManager == null || roadNetwork == null || trafficSpawner == null)
        {
            Debug.LogWarning(
                "PassengerCoordinator: Cannot resolve passenger roadside drop-off because a dependency is missing. " +
                $"GridManager={(gridManager != null ? gridManager.name : "NULL")}, " +
                $"RoadNetwork={(roadNetwork != null ? roadNetwork.name : "NULL")}, " +
                $"TrafficSpawner={(trafficSpawner != null ? trafficSpawner.name : "NULL")}.",
                this);
            return false;
        }

        if (hasCachedPassengerRoadsideDropoffPosition &&
            cachedRoadTopologyVersion == roadNetwork.TopologyVersion)
        {
            position = cachedPassengerRoadsideDropoffPosition;
            return true;
        }

        Vector2Int spawnerGridCell =
            gridManager.WorldToGrid(trafficSpawner.transform.position);
        Vector2Int entryCell = roadNetwork.GetRoadAnchor(spawnerGridCell);
        RoadNetwork.RoadPathTree reachableRoads =
            roadNetwork.BuildForwardPathTree(entryCell);
        List<Vector2Int> roadPositions = roadNetwork.GetRoadPositions();
        List<Vector2Int> terminalFoundationCells = new List<Vector2Int>();
        IReadOnlyList<PlacedBuilding> placedBuildings = PlacedBuilding.ActiveBuildings;
        for (int i = 0; i < placedBuildings.Count; i++)
        {
            PlacedBuilding building = placedBuildings[i];
            if (building == null || building.Definition == null ||
                building.Definition.id != "floor.foundation.raw")
                continue;

            for (int x = 0; x < Mathf.Max(1, building.Width); x++)
            {
                for (int z = 0; z < Mathf.Max(1, building.Depth); z++)
                    terminalFoundationCells.Add(building.Origin + new Vector2Int(x, z));
            }
        }

        int foundationCount = terminalFoundationCells.Count;
        if (foundationCount == 0)
        {
            Debug.LogWarning(
                "PassengerCoordinator: No placed terminal foundation buildings were found. " +
                "Expected BuildableDefinition id 'floor.foundation.raw'. " +
                $"Active placed buildings={placedBuildings.Count}.",
                this);
            return false;
        }

        float bestDistance = float.MaxValue;
        bool found = false;
        int reachableRoadCount = 0;

        foreach (Vector2Int roadCell in roadPositions)
        {
            // Only choose road modules the passenger spawner can actually reach.
            if (reachableRoads.GetPath(roadCell).Count == 0)
                continue;

            reachableRoadCount++;
            Vector2Int roadCenterCell = roadCell + Vector2Int.one;
            float nearestFoundationDistance = float.MaxValue;
            for (int foundationIndex = 0; foundationIndex < terminalFoundationCells.Count; foundationIndex++)
            {
                Vector2Int foundationCell = terminalFoundationCells[foundationIndex];
                float dx = roadCenterCell.x - (foundationCell.x + 0.5f);
                float dz = roadCenterCell.y - (foundationCell.y + 0.5f);
                float distance = dx * dx + dz * dz;
                if (distance < nearestFoundationDistance)
                    nearestFoundationDistance = distance;
            }

            if (nearestFoundationDistance >= bestDistance)
                continue;

            bestDistance = nearestFoundationDistance;
            cachedPassengerRoadsideDropoffPosition =
                roadNetwork.GetRoadCenterWorldPosition(roadCell, gridManager);
            found = true;
        }

        if (!found)
        {
            Debug.LogWarning(
                "PassengerCoordinator: Could not find a reachable road module for passenger drop-off. " +
                $"Spawner world position={trafficSpawner.transform.position}, spawner grid cell={spawnerGridCell}, " +
                $"resolved road entry cell={entryCell}, road modules={roadPositions.Count}, " +
                $"reachable road modules={reachableRoadCount}, terminal foundation tiles={foundationCount}. " +
                "Check that the TrafficTestSpawner is positioned on/next to the connected road network and that the road network reaches the terminal.",
                this);
            return false;
        }

        Debug.Log(
            "PassengerCoordinator: Resolved passenger roadside drop-off. " +
            $"Entry cell={entryCell}, reachable road modules={reachableRoadCount}/{roadPositions.Count}, " +
            $"terminal foundation tiles={foundationCount}, drop-off world position={cachedPassengerRoadsideDropoffPosition}.",
            this);

        cachedRoadTopologyVersion = roadNetwork.TopologyVersion;
        hasCachedPassengerRoadsideDropoffPosition = true;
        position = cachedPassengerRoadsideDropoffPosition;
        return true;
    }

    private int SpawnOutgoingCarDropoffGroups(
        ScheduledPassengerFlight flight,
        int requestedPassengers)
    {
        if (requestedPassengers <= 0)
            return 0;

        if (trafficSpawner == null)
        {
            Debug.LogWarning(
                $"PassengerCoordinator: Outbound car dispatch failed for flight {flight.OperationId}: TrafficTestSpawner reference is NULL.",
                this);
            return 0;
        }

        if (airlinePassengerPrefab == null)
        {
            Debug.LogWarning(
                $"PassengerCoordinator: Outbound car dispatch failed for flight {flight.OperationId}: Airline Passenger Prefab is NULL.",
                this);
            return 0;
        }

        if (airlinePassengerCarPrefab == null)
        {
            Debug.LogWarning(
                $"PassengerCoordinator: Outbound car dispatch failed for flight {flight.OperationId}: Passenger Car Prefab is NULL.",
                this);
            return 0;
        }

        if (!TryGetPassengerRoadsideDropoffPosition(out Vector3 roadsideDropoffPosition))
        {
            Debug.LogWarning(
                $"PassengerCoordinator: Outbound car dispatch failed for flight {flight.OperationId}: no valid roadside drop-off position could be resolved. See the preceding roadside diagnostic for the exact reason.",
                this);
            return 0;
        }

        if (gateRegistry == null)
        {
            Debug.LogWarning(
                $"PassengerCoordinator: Outbound car dispatch failed for flight {flight.OperationId}: AircraftGateRegistry reference is NULL.",
                this);
            return 0;
        }

        if (!gateRegistry.TryGetGate(flight.GateStableId, out AircraftGate gate) ||
            gate == null)
        {
            Debug.LogWarning(
                $"PassengerCoordinator: Outbound car dispatch failed for flight {flight.OperationId}: gate lookup failed. " +
                $"GateStableId='{flight.GateStableId}', registry='{gateRegistry.name}'. " +
                "Check that this flight's gate stable ID matches a currently registered gate.",
                this);
            return 0;
        }

        PlacedBuilding gateFootprint = gate.GetComponent<PlacedBuilding>();
        if (gateFootprint == null)
            gateFootprint = gate.GetComponentInParent<PlacedBuilding>();

        int assignedPassengers = 0;
        while (assignedPassengers < requestedPassengers)
        {
            int groupSize = Mathf.Min(
                Random.Range(1, 5), requestedPassengers - assignedPassengers);

            TrafficTestVehicle car = trafficSpawner.SpawnPassengerArrivalVehicle(
                airlinePassengerCarPrefab,
                roadsideDropoffPosition,
                Random.Range(120f, 900f),
                120f);

            if (car == null)
            {
                Debug.LogWarning(
                    $"PassengerCoordinator: Could not spawn an outbound passenger car for flight {flight.OperationId}. Remaining car passengers will use the bus manifest.",
                    this);
                break;
            }

            OutgoingCarDropoffGroup group = new OutgoingCarDropoffGroup
            {
                OperationId = flight.OperationId,
                Gate = gate,
                GateFootprint = gateFootprint,
                PassengerCount = groupSize,
                Vehicle = car
            };

            outgoingCarGroupsByVehicle.Add(car, group);
            car.Parked += HandleOutgoingPassengerCarParked;
            car.RoadsideDropoffStarted += HandleOutgoingPassengerCarRoadsideDropoff;
            car.Exited += HandleOutgoingPassengerCarExited;
            assignedPassengers += groupSize;
        }

        return assignedPassengers;
    }

    private void HandleOutgoingPassengerCarParked(TrafficTestVehicle car)
    {
        HandleOutgoingPassengerCarArrived(car, true);
    }

    private void HandleOutgoingPassengerCarRoadsideDropoff(TrafficTestVehicle car)
    {
        HandleOutgoingPassengerCarArrived(car, false);
    }

    private void HandleOutgoingPassengerCarArrived(
        TrafficTestVehicle car,
        bool isParked)
    {
        if (car == null ||
            !outgoingCarGroupsByVehicle.TryGetValue(
                car, out OutgoingCarDropoffGroup group) ||
            group.PassengersSpawned)
            return;

        group.PassengersSpawned = true;
        if (group.Gate == null)
        {
            ReduceBookedOutgoingPassengers(group.OperationId, group.PassengerCount);
            Debug.LogWarning(
                $"PassengerCoordinator: Gate was removed before outbound passengers for flight {group.OperationId} could leave their car.",
                car);
            return;
        }

        PlacedBuilding carFootprint = isParked && car.CurrentParkingSpace != null
            ? car.CurrentParkingSpace.GetComponent<PlacedBuilding>()
            : null;

        for (int i = 0; i < group.PassengerCount; i++)
        {
            Vector3 desiredPosition =
                car.transform.position + car.transform.right * 1.5f;
            Vector3 passengerGroundPosition = desiredPosition;
            if (pedestrianPathfinder != null &&
                !pedestrianPathfinder.TryFindNearestWalkablePosition(
                    desiredPosition, 8, out passengerGroundPosition))
            {
                ReduceBookedOutgoingPassengers(group.OperationId, 1);
                continue;
            }

            Vector3 spawnPosition =
                passengerGroundPosition + Vector3.up * 0.1f;
            GameObject passengerObject = Instantiate(
                airlinePassengerPrefab, spawnPosition, Quaternion.identity);
            AirlinePassengerAgent passenger =
                passengerObject.GetComponent<AirlinePassengerAgent>();

            if (passenger == null ||
                !passenger.Initialize(
                    group.OperationId, PassengerIdentity.TransportMode.Car))
            {
                Destroy(passengerObject);
                ReduceBookedOutgoingPassengers(group.OperationId, 1);
                continue;
            }

            passenger.SetDepartureGateStableId(group.Gate.StableId);
            passenger.SetCheckedBaggage(
                GetNextCheckedBaggageAssignment(group.OperationId));

            if (passenger.Movement != null)
                passenger.Movement.AlignFeetToGround(spawnPosition);

            if (!passenger.WalkToTerminalFromCar(
                group.Gate.transform.position,
                carFootprint,
                group.GateFootprint))
            {
                Debug.LogWarning(
                    $"PassengerCoordinator: Outbound car passenger for flight {group.OperationId} could not find a walking route to gate {group.Gate.name}.",
                    passenger);
                passenger.AbandonJourney();
                Destroy(passengerObject);
                ReduceBookedOutgoingPassengers(group.OperationId, 1);
                continue;
            }

            if (!terminalPassengersByOperationId.TryGetValue(
                group.OperationId, out List<AirlinePassengerAgent> passengers))
            {
                passengers = new List<AirlinePassengerAgent>();
                terminalPassengersByOperationId.Add(group.OperationId, passengers);
            }
            passengers.Add(passenger);
            NotifyPassengerBoardingStartedIfReady(group.OperationId, passenger);
            carPassengersTransported++;
        }

        NotifyTransportStatisticsChanged();
    }

    private void ReduceBookedOutgoingPassengers(string operationId, int amount)
    {
        if (amount <= 0 ||
            !bookedPassengerCounts.TryGetValue(operationId, out int booked))
            return;

        bookedPassengerCounts[operationId] = Mathf.Max(0, booked - amount);
    }

    private void HandleOutgoingPassengerCarExited(TrafficTestVehicle car)
    {
        if (car == null ||
            !outgoingCarGroupsByVehicle.TryGetValue(
                car, out OutgoingCarDropoffGroup group))
            return;

        outgoingCarGroupsByVehicle.Remove(car);
        car.Parked -= HandleOutgoingPassengerCarParked;
        car.RoadsideDropoffStarted -= HandleOutgoingPassengerCarRoadsideDropoff;
        car.Exited -= HandleOutgoingPassengerCarExited;
    }

    private void HandleParkingAvailabilityChanged()
    {
        parkingOccupancyDirty = true;
        NotifyTransportStatisticsChanged();
        TrySpawnPendingIncomingCarPickups();
    }

    private void HandleParkingBuildingChanged(PlacedBuilding building)
    {
        // Placed foundation tiles are the authoritative terminal footprint.
        // Any placement/removal may change the nearest valid roadside stop.
        InvalidatePassengerRoadsideDropoff();
        parkingSpaceCacheDirty = true;
        parkingOccupancyDirty = true;
        RefreshParkingSpaceCache();
        NotifyTransportStatisticsChanged();

        if (building != null && building.GetComponent<ParkingSpace>() != null)
            TrySpawnPendingIncomingCarPickups();
    }

    private bool HasFreePassengerParkingSpace()
    {
        EnsureParkingSpaceCache();
        for (int i = 0; i < cachedParkingSpaces.Length; i++)
        {
            ParkingSpace space = cachedParkingSpaces[i];
            if (space != null && !space.IsOccupied && !space.IsReserved)
                return true;
        }
        return false;
    }

    private void TrySpawnPendingIncomingCarPickups()
    {
        if (spawningIncomingCar || !isActiveAndEnabled ||
            pendingIncomingCarPickups.Count == 0 ||
            trafficSpawner == null || airlinePassengerCarPrefab == null)
            return;

        spawningIncomingCar = true;
        try
        {
            while (pendingIncomingCarPickups.Count > 0 &&
                   HasFreePassengerParkingSpace())
            {
                IncomingCarPickupGroup group =
                    pendingIncomingCarPickups.Dequeue();

                TrafficTestVehicle car =
                    trafficSpawner.SpawnExternallyControlledVehicle(
                        airlinePassengerCarPrefab);

                // SpawnExternallyControlledVehicle reserves a free space
                // synchronously. Reject a vehicle that could not reserve one.
                if (car == null || car.CurrentParkingSpace == null)
                {
                    if (car != null)
                        Destroy(car.gameObject);
                    pendingIncomingCarPickups.Enqueue(group);
                    break;
                }

                car.SetIntendedPurpose(
                    TrafficTestVehicle.IntendedPurpose.Arriving);
                group.Vehicle = car;
                incomingCarGroupsByVehicle.Add(car, group);
                car.Parked += HandleIncomingPickupCarParked;
                car.Exited += HandleIncomingPickupCarExited;
            }
        }
        finally
        {
            spawningIncomingCar = false;
        }
    }

    private void HandleIncomingPickupCarParked(TrafficTestVehicle car)
    {
        if (car == null ||
            !incomingCarGroupsByVehicle.TryGetValue(
                car, out IncomingCarPickupGroup group))
            return;

        ParkingSpace parking = car.CurrentParkingSpace;
        PlacedBuilding parkingFootprint = parking != null
            ? parking.GetComponent<PlacedBuilding>()
            : null;
        Vector3 desiredPosition =
            car.ParkingPosition + car.transform.right * 1.5f;

        if (pedestrianPathfinder == null ||
            !pedestrianPathfinder.TryFindNearestWalkablePosition(
                desiredPosition, 8, out Vector3 pickupPosition))
        {
            Debug.LogWarning(
                $"PassengerCoordinator: Could not find a pedestrian pickup position beside car {car.name}.",
                car);
            AbandonIncomingPickupGroup(group);
            car.RequestDeparture();
            return;
        }

        int routedPassengers = 0;
        for (int i = 0; i < group.Passengers.Count; i++)
        {
            AirlinePassengerAgent passenger = group.Passengers[i];
            if (passenger == null)
                continue;

            passenger.ReachedCarPickup += HandlePassengerReachedIncomingCar;
            incomingCarGroupsByPassenger[passenger] = group;

            PlacedBuilding passengerSourceFootprint =
                incomingCarPassengerSourceFootprints.TryGetValue(
                    passenger, out PlacedBuilding resolvedSourceFootprint)
                    ? resolvedSourceFootprint
                    : group.GateFootprint;

            if (passenger.WalkToCarPickup(
                pickupPosition, passengerSourceFootprint, parkingFootprint))
            {
                routedPassengers++;
            }
            else
            {
                passenger.ReachedCarPickup -= HandlePassengerReachedIncomingCar;
                incomingCarGroupsByPassenger.Remove(passenger);
                incomingCarPassengerSourceFootprints.Remove(passenger);
                passenger.AbandonJourney();
                Destroy(passenger.gameObject);
                group.Passengers[i] = null;
            }
        }

        if (routedPassengers == 0)
            car.RequestDeparture();
    }

    private void HandlePassengerReachedIncomingCar(
        AirlinePassengerAgent passenger)
    {
        if (passenger == null ||
            !incomingCarGroupsByPassenger.TryGetValue(
                passenger, out IncomingCarPickupGroup group))
            return;

        passenger.ReachedCarPickup -= HandlePassengerReachedIncomingCar;
        incomingCarGroupsByPassenger.Remove(passenger);
        incomingCarPassengerSourceFootprints.Remove(passenger);

        if (group.Vehicle == null ||
            !passenger.BoardCar(group.Vehicle.transform))
        {
            passenger.AbandonJourney();
            Destroy(passenger.gameObject);
            return;
        }

        group.BoardedCount++;
        int remainingPassengers = 0;
        for (int i = 0; i < group.Passengers.Count; i++)
            if (group.Passengers[i] != null)
                remainingPassengers++;

        carPassengersTransported++;
        NotifyTransportStatisticsChanged();

        if (group.BoardedCount >= remainingPassengers &&
            group.Vehicle.IsParked)
            group.Vehicle.RequestDeparture();
    }

    private void HandleIncomingPickupCarExited(TrafficTestVehicle car)
    {
        if (car == null ||
            !incomingCarGroupsByVehicle.TryGetValue(
                car, out IncomingCarPickupGroup group))
            return;

        car.Parked -= HandleIncomingPickupCarParked;
        car.Exited -= HandleIncomingPickupCarExited;
        incomingCarGroupsByVehicle.Remove(car);

        for (int i = 0; i < group.Passengers.Count; i++)
        {
            AirlinePassengerAgent passenger = group.Passengers[i];
            if (passenger == null)
                continue;

            passenger.ReachedCarPickup -= HandlePassengerReachedIncomingCar;
            incomingCarGroupsByPassenger.Remove(passenger);
            incomingCarPassengerSourceFootprints.Remove(passenger);
            if (passenger.State == AirlinePassengerAgent.JourneyState.OnCar)
                passenger.CompleteReturnCarJourney();
            else
            {
                passenger.AbandonJourney();
                Destroy(passenger.gameObject);
            }
        }

        HandleParkingAvailabilityChanged();
    }

    private void AbandonIncomingPickupGroup(IncomingCarPickupGroup group)
    {
        if (group == null)
            return;

        for (int i = 0; i < group.Passengers.Count; i++)
        {
            AirlinePassengerAgent passenger = group.Passengers[i];
            if (passenger == null)
                continue;

            passenger.ReachedCarPickup -= HandlePassengerReachedIncomingCar;
            incomingCarGroupsByPassenger.Remove(passenger);
            incomingCarPassengerSourceFootprints.Remove(passenger);
            passenger.AbandonJourney();
            Destroy(passenger.gameObject);
        }
    }

    public int CalculateBookedPassengers(int capacity, float airportRanking, int scheduledStartMinute)
    {
        if (capacity <= 0)
            return 0;

        float ranking = Mathf.Clamp(airportRanking, 0f, 100f);
        float rankingOccupancy = baseOccupancy + 0.005625f * ranking;
        float timeMultiplier = GetTimeOfDayMultiplier(scheduledStartMinute);
        float variation = Random.Range(
            minimumRandomVariation,
            maximumRandomVariation);

        float demand = capacity * rankingOccupancy * timeMultiplier * variation;
        int bookedPassengers = Mathf.Clamp(Mathf.RoundToInt(demand), 0, capacity);

        if (logToConsole)
        {
            Debug.Log(
                $"Passenger demand | Capacity: {capacity} | Ranking: {ranking:0.0} | " +
                $"Base occupancy: {rankingOccupancy:P1} | Time multiplier: {timeMultiplier:0.00} | " +
                $"Variation: {variation:0.00} | Booked: {bookedPassengers}",
                this);
        }

        return bookedPassengers;
    }

    private float GetTimeOfDayMultiplier(int minuteOfDay)
    {
        int minute = ((minuteOfDay % 1440) + 1440) % 1440;
        int hour = minute / 60;

        if (hour >= 5 && hour < 8) return 1.15f;   // Early morning
        if (hour >= 8 && hour < 11) return 1.25f;  // Morning
        if (hour >= 11 && hour < 14) return 1.50f; // Midday
        if (hour >= 14 && hour < 17) return 1.00f; // Afternoon
        if (hour >= 17 && hour < 22) return 1.10f; // Evening
        return 0.50f;                               // Late night
    }
}