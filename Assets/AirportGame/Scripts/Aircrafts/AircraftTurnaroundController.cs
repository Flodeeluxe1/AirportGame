
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

public enum AircraftTurnaroundTaskStatus
{
    NotStarted,
    InProgress,
    Completed
}

public class AircraftTurnaroundController : MonoBehaviour
{
    public static event Action<AircraftTurnaroundController> PassengersDeboardingStarted;
    public static event Action<AircraftTurnaroundController> PassengersDeboarded;
    public static event Action<AircraftTurnaroundController> BoardingReadyForDesk;

    private const float DeboardingStartDelaySeconds = 120f;
    private const float DeparturePreparationTimeSeconds = 5f * 60f;

    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    private interface ITaskProgress
    {
        float DurationMinutes { get; }
        float DurationSeconds { get; }
        AircraftTurnaroundTaskStatus Status { get; }
        void ResetTask();
        void StartTask();
        bool Advance(float deltaGameSeconds);
        void MarkCompleted();
    }

    [Serializable]
    private sealed class TaskProgress : ITaskProgress
    {
        [SerializeField, Min(0f)]
        private float durationMinutes;

        [SerializeField]
        private AircraftTurnaroundTaskStatus status =
            AircraftTurnaroundTaskStatus.NotStarted;

        [SerializeField, Min(0f)]
        private float elapsedGameSeconds;

        public float DurationMinutes => Mathf.Max(0f, durationMinutes);
        public float DurationSeconds => DurationMinutes * 60f;
        public AircraftTurnaroundTaskStatus Status => status;

        public TaskProgress(float defaultDurationMinutes)
        {
            durationMinutes = defaultDurationMinutes;
        }

        public void ResetTask()
        {
            status = AircraftTurnaroundTaskStatus.NotStarted;
            elapsedGameSeconds = 0f;
        }

        public void StartTask()
        {
            if (status != AircraftTurnaroundTaskStatus.NotStarted)
                return;

            status = AircraftTurnaroundTaskStatus.InProgress;
            elapsedGameSeconds = 0f;
        }

        public bool Advance(float deltaGameSeconds)
        {
            if (status != AircraftTurnaroundTaskStatus.InProgress)
                return false;

            elapsedGameSeconds = Mathf.Min(
                elapsedGameSeconds + deltaGameSeconds,
                DurationSeconds
            );

            return elapsedGameSeconds >= DurationSeconds;
        }

        public void MarkCompleted()
        {
            status = AircraftTurnaroundTaskStatus.Completed;
            elapsedGameSeconds = DurationSeconds;
        }
    }

    [Serializable]
    private sealed class BaggageUnloadingProgress : ITaskProgress
    {
        [SerializeField, HideInInspector, Min(0f)]
        private float durationMinutes = 10f;

        [SerializeField]
        private AircraftTurnaroundTaskStatus status =
            AircraftTurnaroundTaskStatus.NotStarted;

        [SerializeField, HideInInspector, Min(0f)]
        private float elapsedGameSeconds;

        public float DurationMinutes => Mathf.Max(0f, durationMinutes);
        public float DurationSeconds => DurationMinutes * 60f;
        public AircraftTurnaroundTaskStatus Status => status;

        public BaggageUnloadingProgress(float defaultDurationMinutes)
        {
            durationMinutes = defaultDurationMinutes;
        }

        public void ResetTask()
        {
            status = AircraftTurnaroundTaskStatus.NotStarted;
            elapsedGameSeconds = 0f;
        }

        public void StartTask()
        {
            if (status != AircraftTurnaroundTaskStatus.NotStarted)
                return;

            status = AircraftTurnaroundTaskStatus.InProgress;
            elapsedGameSeconds = 0f;
        }

        public bool Advance(float deltaGameSeconds)
        {
            if (status != AircraftTurnaroundTaskStatus.InProgress)
                return false;

            elapsedGameSeconds = Mathf.Min(
                elapsedGameSeconds + deltaGameSeconds,
                DurationSeconds
            );

            return elapsedGameSeconds >= DurationSeconds;
        }

        public void MarkCompleted()
        {
            status = AircraftTurnaroundTaskStatus.Completed;
            elapsedGameSeconds = DurationSeconds;
        }
    }

    [Serializable]
    private sealed class BaggageLoadingProgress : ITaskProgress
    {
        [SerializeField, HideInInspector, Min(0f)]
        private float durationMinutes = 10f;

        [SerializeField]
        private AircraftTurnaroundTaskStatus status =
            AircraftTurnaroundTaskStatus.NotStarted;

        [SerializeField, HideInInspector, Min(0f)]
        private float elapsedGameSeconds;

        public float DurationMinutes => Mathf.Max(0f, durationMinutes);
        public float DurationSeconds => DurationMinutes * 60f;
        public AircraftTurnaroundTaskStatus Status => status;

        public BaggageLoadingProgress(float defaultDurationMinutes)
        {
            durationMinutes = defaultDurationMinutes;
        }

        public void ResetTask()
        {
            status = AircraftTurnaroundTaskStatus.NotStarted;
            elapsedGameSeconds = 0f;
        }

        public void StartTask()
        {
            if (status != AircraftTurnaroundTaskStatus.NotStarted)
                return;

            status = AircraftTurnaroundTaskStatus.InProgress;
            elapsedGameSeconds = 0f;
        }

        public bool Advance(float deltaGameSeconds)
        {
            if (status != AircraftTurnaroundTaskStatus.InProgress)
                return false;

            elapsedGameSeconds = Mathf.Min(
                elapsedGameSeconds + deltaGameSeconds,
                DurationSeconds
            );

            return elapsedGameSeconds >= DurationSeconds;
        }

        public void MarkCompleted()
        {
            status = AircraftTurnaroundTaskStatus.Completed;
            elapsedGameSeconds = DurationSeconds;
        }
    }

    [Serializable]
    private sealed class FuelingProgress : ITaskProgress
    {
        [SerializeField, Min(0f)]
        private float actualFuelLitres;

        [SerializeField, Min(0f)]
        private float maximumFuelLitres;

        [SerializeField]
        private AircraftTurnaroundTaskStatus status =
            AircraftTurnaroundTaskStatus.NotStarted;

        public float DurationMinutes => 0f;
        public float DurationSeconds => 0f;
        public AircraftTurnaroundTaskStatus Status => status;

        public void UpdateFuel(AircraftFuelTank tank)
        {
            if (tank == null)
                return;

            actualFuelLitres = tank.CurrentFuelLitres;
            maximumFuelLitres = tank.MaximumFuelLitres;
        }

        public void ResetTask()
        {
            status = AircraftTurnaroundTaskStatus.NotStarted;
        }

        public void StartTask()
        {
            if (status == AircraftTurnaroundTaskStatus.NotStarted)
                status = AircraftTurnaroundTaskStatus.InProgress;
        }

        public bool Advance(float deltaGameSeconds) => false;

        public void MarkCompleted()
        {
            status = AircraftTurnaroundTaskStatus.Completed;
            actualFuelLitres = maximumFuelLitres;
        }
    }

    private enum TaskType
    {
        Deboarding,
        BaggageUnloading,
        Cleaning,
        Fueling,
        BaggageLoading,
        Boarding
    }

    [Header("Time")]
    [SerializeField]
    private GameTimeManager gameTimeManager;

    [Header("Aircraft Inventory")]
    [SerializeField]
    private AircraftLoadingManifest loadingManifest;

    [Header("Task Durations (In-Game Minutes)")]

    [SerializeField]
    private TaskProgress deboarding = new TaskProgress(10f);

    [Header("Baggage Unloading")]
    [SerializeField]
    private BaggageUnloadingProgress baggageUnloading =
        new BaggageUnloadingProgress(10f);

    [SerializeField]
    private TaskProgress cleaning = new TaskProgress(10f);

    [SerializeField]
    private FuelingProgress fueling = new FuelingProgress();

    [Header("Baggage Loading")]
    [SerializeField]
    private BaggageLoadingProgress baggageLoading =
        new BaggageLoadingProgress(10f);

    [SerializeField]
    private TaskProgress boarding = new TaskProgress(15f);

    [Header("Incoming Commercial Cargo Transfer Progress")]
    [SerializeField]
    private int incomingCommercialCargoTransferTotal;
    [SerializeField]
    private int incomingCommercialCargoTransferred;
    [SerializeField]
    private bool incomingCommercialCargoTransferControlled;

    public string IncomingCommercialCargoProgressText =>
        $"{incomingCommercialCargoTransferred}/{incomingCommercialCargoTransferTotal}";

    public int IncomingCommercialCargoTransferTotal =>
        incomingCommercialCargoTransferTotal;

    public int IncomingCommercialCargoTransferred =>
        incomingCommercialCargoTransferred;

    [Header("Incoming Passenger Baggage Transfer Progress")]

    [FormerlySerializedAs("incomingBaggageTransferTotal")]
    [SerializeField]
    private int incomingPassengerBaggageTransferTotal;

    [FormerlySerializedAs("incomingBaggageTransferred")]
    [SerializeField]
    private int incomingPassengerBaggageTransferred;

    [FormerlySerializedAs("incomingBaggageTransferControlled")]
    [SerializeField]
    private bool incomingPassengerBaggageTransferControlled;

    /// <summary>
    /// Progress for unloading incoming passenger baggage from the aircraft.
    /// Example: "2/10".
    /// </summary>
    public string IncomingPassengerBaggageProgressText =>
        $"{incomingPassengerBaggageTransferred}/{incomingPassengerBaggageTransferTotal}";

    public int IncomingPassengerBaggageTransferTotal =>
        incomingPassengerBaggageTransferTotal;

    public int IncomingPassengerBaggageTransferred =>
        incomingPassengerBaggageTransferred;

    [Header("Outgoing Cargo and Passenger Baggage Transfer Progress")]

    [FormerlySerializedAs("outgoingBaggageTransferTotal")]
    [SerializeField]
    private int outgoingLoadPackageTransferTotal;

    [FormerlySerializedAs("outgoingBaggageTransferred")]
    [SerializeField]
    private int outgoingLoadPackagesTransferred;

    [FormerlySerializedAs("outgoingBaggageTransferControlled")]
    [SerializeField]
    private bool outgoingLoadPackageTransferControlled;

    /// <summary>
    /// Progress for loading outgoing commercial cargo and passenger baggage.
    /// Example: "2/10".
    /// </summary>
    public string OutgoingCargoAndPassengerBaggageProgressText =>
        $"{outgoingLoadPackagesTransferred}/{outgoingLoadPackageTransferTotal}";

    public int OutgoingLoadPackageTransferTotal =>
        outgoingLoadPackageTransferTotal;

    public int OutgoingLoadPackagesTransferred =>
        outgoingLoadPackagesTransferred;

    [Header("Departure Readiness")]

    [Tooltip(
        "When enabled, Ready To Depart is set automatically when all six tasks finish. " +
        "Disable this to control Ready To Depart manually in the Inspector."
    )]
    [SerializeField]
    private bool setReadyToDepartAutomatically = true;

    [Tooltip(
        "The departure-readiness flag. When automatic mode is disabled, " +
        "you can set this to true or false manually."
    )]
    [SerializeField]
    private bool readyToDepart;

    [Header("Runtime Status")]
    [SerializeField]
    private bool turnaroundStarted;

    [SerializeField, HideInInspector]
    private bool externalFuelingControlled;

    [SerializeField, HideInInspector]
    private float fuelTruckRequestRetryTimer;

    [SerializeField, HideInInspector]
    private bool externalCleaningControlled;

    [SerializeField, HideInInspector]
    private bool externalDeboardingControlled;

    [SerializeField, HideInInspector]
    private bool externalBoardingControlled;

    [SerializeField, HideInInspector]
    private float deboardingStartDelayRemaining;

    [SerializeField, HideInInspector]
    private bool deboardingStartPending;

    [SerializeField, HideInInspector]
    private bool departurePreparationStarted;

    [SerializeField, HideInInspector]
    private float departurePreparationRemainingSeconds =
        DeparturePreparationTimeSeconds;

    [SerializeField, HideInInspector]
    private bool arrivalPassengerBusRequired;

    [SerializeField, HideInInspector]
    private bool arrivalPassengerBusRequestAccepted;

    [SerializeField, HideInInspector]
    private bool arrivalPassengerBusReady;

    [SerializeField, HideInInspector]
    private float arrivalPassengerBusRequestRetryTimer;

    [SerializeField, HideInInspector]
    private float cleaningVehicleRequestRetryTimer;

    [SerializeField, HideInInspector]
    private float baggageVehicleRequestRetryTimer;

    private long baggageServiceRetryEventId;

    private enum CargoDoorState
    {
        Closed,
        Opening,
        Open,
        Closing
    }

    private const float CargoDoorOperationSeconds = 120f;
    private readonly HashSet<string> cargoDoorParticipants =
        new HashSet<string>();
    private CargoDoorState cargoDoorState = CargoDoorState.Closed;
    private float cargoDoorElapsedGameSeconds;
    private string cargoDoorClosingOwnerRequestKey;

    public bool IsCargoDoorOpen =>
        cargoDoorState == CargoDoorState.Open;

    public bool IsCargoDoorOperating =>
        cargoDoorState == CargoDoorState.Opening ||
        cargoDoorState == CargoDoorState.Closing;


    public bool TurnaroundStarted => turnaroundStarted;
    public bool ReadyToDepart =>
        readyToDepart &&
        departurePreparationStarted &&
        departurePreparationRemainingSeconds <= 0f;

    public float DeparturePreparationRemainingSeconds =>
        departurePreparationRemainingSeconds;
    public bool IsTurnaroundComplete => AllTasksCompleted();

    public AircraftTurnaroundTaskStatus DeboardingStatus =>
        deboarding.Status;

    public AircraftTurnaroundTaskStatus BaggageUnloadingStatus =>
        baggageUnloading.Status;

    public AircraftTurnaroundTaskStatus CleaningStatus =>
        cleaning.Status;

    public AircraftTurnaroundTaskStatus FuelingStatus =>
        fueling.Status;

    public AircraftTurnaroundTaskStatus BaggageLoadingStatus =>
        baggageLoading.Status;

    public AircraftTurnaroundTaskStatus BoardingStatus =>
        boarding.Status;

    public AircraftLoadingManifest LoadingManifest => loadingManifest;

    public bool IsBaggageReadyForCollection =>
        turnaroundStarted &&
        baggageUnloading.Status ==
            AircraftTurnaroundTaskStatus.InProgress &&
        loadingManifest != null &&
        loadingManifest.IsInitialized &&
        (loadingManifest.HasIncomingCommercialCargoRemaining ||
         loadingManifest.HasIncomingPassengerBaggageRemaining);

    private AircraftFuelTank aircraftFuelTank;

    private void Awake()
    {
        aircraftFuelTank = GetComponent<AircraftFuelTank>();

        if (gameTimeManager == null)
            gameTimeManager = FindAnyObjectByType<GameTimeManager>();

        if (loadingManifest == null)
            loadingManifest = GetComponent<AircraftLoadingManifest>();
    }

    private void Update()
    {
        ApplyScheduledDepartureCargoGraceTimeout();
        UpdateCargoDoorOperation();

        if (aircraftFuelTank == null)
            aircraftFuelTank = GetComponent<AircraftFuelTank>();

        fueling.UpdateFuel(aircraftFuelTank);

        if (!turnaroundStarted)
            return;

        if (fueling.Status == AircraftTurnaroundTaskStatus.InProgress &&
            externalFuelingControlled)
        {
            fuelTruckRequestRetryTimer -= GameTimeManager.SimulationDeltaTime;
            if (fuelTruckRequestRetryTimer <= 0f)
                RequestExternalFuelServiceIfAvailable();
        }

        if (cleaning.Status == AircraftTurnaroundTaskStatus.InProgress &&
            externalCleaningControlled)
        {
            cleaningVehicleRequestRetryTimer -= GameTimeManager.SimulationDeltaTime;
            if (cleaningVehicleRequestRetryTimer <= 0f)
                RequestExternalCleaningServiceIfAvailable();
        }

        if (NeedsExternalBaggageService())
        {
            if (gameTimeManager == null || gameTimeManager.EventScheduler == null)
            {
                baggageVehicleRequestRetryTimer -= GameTimeManager.SimulationDeltaTime;
                if (baggageVehicleRequestRetryTimer <= 0f)
                    RequestExternalBaggageServiceIfAvailable();
            }
            else if (baggageServiceRetryEventId == 0)
            {
                ScheduleBaggageServiceRetry();
            }
        }
        else
        {
            baggageVehicleRequestRetryTimer = 0f;
            CancelBaggageServiceRetry();
        }

        float deltaGameSeconds = GameTimeManager.SimulationDeltaTime;

        if (arrivalPassengerBusRequired &&
            !arrivalPassengerBusReady &&
            !arrivalPassengerBusRequestAccepted &&
            deltaGameSeconds > 0f)
        {
            arrivalPassengerBusRequestRetryTimer -= deltaGameSeconds;
            if (arrivalPassengerBusRequestRetryTimer <= 0f)
                TryRequestArrivalPassengerBus();
        }

        if (deboardingStartPending && deltaGameSeconds > 0f)
        {
            deboardingStartDelayRemaining -= deltaGameSeconds;
            if (deboardingStartDelayRemaining <= 0f)
            {
                deboardingStartPending = false;
                deboardingStartDelayRemaining = 0f;
                StartTask(TaskType.Deboarding);
            }
        }

        if (deltaGameSeconds > 0f)
        {

            bool tickBaggageUnloading =
                !incomingCommercialCargoTransferControlled &&
                !incomingPassengerBaggageTransferControlled &&
                baggageUnloading.Status ==
                    AircraftTurnaroundTaskStatus.InProgress;

            // Cleaning is completed by the dispatched cleaning vehicle,
            // not by the generic turnaround timer.
            bool tickCleaning =
                cleaning.Status == AircraftTurnaroundTaskStatus.InProgress &&
                !externalCleaningControlled;

            // Aircraft fueling is completed only by an airport fuel truck.
            // It is never advanced by the turnaround timer.
            bool tickFueling = false;

            bool tickBaggageLoading =
                !outgoingLoadPackageTransferControlled &&
                baggageLoading.Status ==
                    AircraftTurnaroundTaskStatus.InProgress;

            if (tickBaggageUnloading)
                AdvanceTask(TaskType.BaggageUnloading, deltaGameSeconds);

            if (tickCleaning)
                AdvanceTask(TaskType.Cleaning, deltaGameSeconds);

            if (tickBaggageLoading)
                AdvanceTask(TaskType.BaggageLoading, deltaGameSeconds);

        }

        if (setReadyToDepartAutomatically)
            readyToDepart = AllTasksCompleted();

        UpdateDeparturePreparation(deltaGameSeconds);
    }

    private void UpdateDeparturePreparation(float deltaGameSeconds)
    {
        if (!readyToDepart || !AllTasksCompleted())
        {
            departurePreparationStarted = false;
            departurePreparationRemainingSeconds =
                DeparturePreparationTimeSeconds;
            return;
        }

        if (!departurePreparationStarted)
        {
            departurePreparationStarted = true;
            departurePreparationRemainingSeconds =
                DeparturePreparationTimeSeconds;

            Log(
                $"{name}: Turnaround complete. Starting five-minute departure preparation.",
                this);
        }

        if (departurePreparationRemainingSeconds <= 0f ||
            deltaGameSeconds <= 0f)
            return;

        departurePreparationRemainingSeconds = Mathf.Max(
            0f,
            departurePreparationRemainingSeconds - deltaGameSeconds);

        if (departurePreparationRemainingSeconds <= 0f)
        {
            Log(
                $"{name}: Departure preparation complete. Aircraft is ready to request startup/taxi.",
                this);
        }
    }

    /// <summary>
    /// After the scheduled departure grace period, waive outgoing packages
    /// that have not already been reserved by a cargo tug. Other turnaround
    /// operations remain mandatory.
    /// </summary>
    private void ApplyScheduledDepartureCargoGraceTimeout()
    {
        if (!turnaroundStarted)
            return;

        if (loadingManifest == null)
            loadingManifest = GetComponent<AircraftLoadingManifest>();

        AircraftFlightIdentity identity = GetComponent<AircraftFlightIdentity>();
        if (loadingManifest == null || identity == null ||
            !identity.IsInitialized || identity.Definition == null)
            return;

        const double secondsPerDay = 86400.0;
        double scheduledDepartureTime =
            identity.ScheduledDayIndex * secondsPerDay +
            (identity.PlannedStartMinute +
             identity.Definition.TurnaroundMinutes) * 60.0;
        double graceDeadline = scheduledDepartureTime + 30.0 * 60.0;

        if (GameTimeManager.SimulationTime < graceDeadline)
            return;

        bool wasAlreadyWaived = loadingManifest.HasOutgoingPackagesWaived;
        if (!loadingManifest.WaiveUnreservedOutgoingPackages())
            return;

        if (!wasAlreadyWaived)
        {
            LogWarning(
                $"{name}: Scheduled departure grace period expired. " +
                "Unreserved outgoing commercial cargo and passenger baggage " +
                "have been waived; active tug reservations may still finish.",
                this);
        }

        if (baggageLoading.Status !=
            AircraftTurnaroundTaskStatus.InProgress)
            return;

        outgoingLoadPackageTransferControlled = true;
        outgoingLoadPackageTransferTotal =
            loadingManifest.ExpectedOutgoingLoadPackageCount;
        outgoingLoadPackagesTransferred = Mathf.Clamp(
            loadingManifest.TotalOutgoingLoadPackagesLoaded,
            0,
            outgoingLoadPackageTransferTotal);

        if (!loadingManifest.HasOutgoingLoadPackagesRemaining)
            CompleteOutgoingLoadPackageTransfer();
    }

    /// <summary>
    /// Called when the aircraft has finished taxiing and is parked at its gate.
    /// Safe to call more than once.
    /// </summary>
    public void BeginTurnaround()
    {
        if (turnaroundStarted)
            return;

        if (loadingManifest == null)
            loadingManifest = GetComponent<AircraftLoadingManifest>();

        if (loadingManifest != null)
        {
            loadingManifest.InitializeManifest();

            AircraftFlightIdentity incomingIdentity =
                GetComponent<AircraftFlightIdentity>();

            bool supportsCommercialCargo =
                incomingIdentity != null &&
                incomingIdentity.IsInitialized &&
                incomingIdentity.Definition != null &&
                (incomingIdentity.Definition.OperationType ==
                    FlightOperationType.CargoOnly ||
                 incomingIdentity.Definition.OperationType ==
                    FlightOperationType.CargoAndPassengers);

            loadingManifest.ConfigureIncomingCommercialCargoCount(
                supportsCommercialCargo
                    ? loadingManifest.ConfiguredIncomingCommercialCargoCount
                    : 0);

            AircraftStats incomingStats = GetComponent<AircraftStats>();
            bool incomingBaggagePrepared =
                incomingIdentity != null &&
                incomingIdentity.IsInitialized &&
                PassengerCoordinator.Instance != null &&
                PassengerCoordinator.Instance.PrepareIncomingPassengerBaggage(
                    incomingIdentity.OperationId,
                    loadingManifest,
                    incomingStats != null ? incomingStats.IncomingPassengers : 0,
                    transform.position);

            if (!incomingBaggagePrepared)
                loadingManifest.ConfigureIncomingPassengerBaggageCount(0);
        }
        else
        {
            LogWarning(
                $"{name}: No AircraftLoadingManifest is attached. " +
                "Baggage collection will not be available.",
                this
            );
        }

        incomingCommercialCargoTransferred = 0;
        incomingCommercialCargoTransferTotal =
            loadingManifest != null
                ? loadingManifest.TotalIncomingCommercialCargo
                : 0;
        incomingCommercialCargoTransferControlled =
            loadingManifest != null &&
            loadingManifest.HasIncomingCommercialCargoRemaining;

        incomingPassengerBaggageTransferred = 0;
        incomingPassengerBaggageTransferTotal = 0;
        incomingPassengerBaggageTransferControlled =
            loadingManifest != null &&
            loadingManifest.HasIncomingPassengerBaggageRemaining;

        if (incomingPassengerBaggageTransferControlled)
        {
            incomingPassengerBaggageTransferTotal =
                loadingManifest.TotalIncomingPassengerBaggage;
        }

        outgoingLoadPackagesTransferred = 0;
        outgoingLoadPackageTransferTotal =
            loadingManifest != null
                ? loadingManifest.ExpectedOutgoingLoadPackageCount
                : 0;

        // Outgoing commercial cargo and passenger baggage loading is controlled by the cargo vehicle job,
        // rather than by the normal task-duration timer.
        outgoingLoadPackageTransferControlled =
            loadingManifest != null &&
            loadingManifest.ExpectedOutgoingLoadPackageCount > 0;

        AircraftFlightIdentity identity =
            GetComponent<AircraftFlightIdentity>();

        bool isCargoOnlyFlight =
            identity != null &&
            identity.IsInitialized &&
            identity.Definition != null &&
            identity.Definition.OperationType == FlightOperationType.CargoOnly;

        if (isCargoOnlyFlight)
        {
            // Cargo-only flights do not perform passenger turnaround tasks.
            deboarding.MarkCompleted();
            cleaning.MarkCompleted();
            boarding.MarkCompleted();
        }

        turnaroundStarted = true;

        Log(
            $"{name}: Turnaround started.",
            this
        );

        if (isCargoOnlyFlight)
        {
            // Fueling still applies to cargo-only aircraft.
            StartTask(TaskType.Fueling);
            RequestExternalFuelServiceIfAvailable();
        }
        else
        {
            // If this gate has an enabled passenger shuttle assignment, keep
            // the aircraft closed until the airport bus reaches the gate.
            PassengerCoordinator coordinator = PassengerCoordinator.Instance;
            arrivalPassengerBusRequired =
                coordinator != null &&
                coordinator.RequiresArrivalPassengerShuttle(this);

            if (arrivalPassengerBusRequired)
            {
                arrivalPassengerBusRequestAccepted = false;
                arrivalPassengerBusReady = false;
                arrivalPassengerBusRequestRetryTimer = 0f;
                TryRequestArrivalPassengerBus();
            }
            else
            {
                // Non-shuttle flights retain the existing two-minute delay.
                deboardingStartPending = true;
                deboardingStartDelayRemaining = DeboardingStartDelaySeconds;
            }
        }

        StartTask(TaskType.BaggageUnloading);

        if (setReadyToDepartAutomatically)
            readyToDepart = AllTasksCompleted();

        RequestExternalBaggageServiceIfAvailable();

        // Check-in can close before a CargoPax aircraft has landed. Notify
        // the passenger system now that this operation's manifest is ready.
        if (identity != null && identity.IsInitialized)
        {
            PassengerCoordinator.Instance?.NotifyAircraftTurnaroundStarted(
                identity.OperationId);
        }
    }

    /// <summary>
    /// Called when checked passenger bags are staged at check-in closure.
    /// Reopens baggage loading if the normal turnaround timer completed it
    /// before the late checked bags were registered, then requests tug service.
    /// </summary>
    public bool RequestLateOutgoingCargoAndPassengerBaggageService()
    {
        if (!turnaroundStarted || loadingManifest == null ||
            !loadingManifest.IsInitialized ||
            !loadingManifest.HasOutgoingLoadPackagesRemaining)
        {
            return false;
        }

        if (baggageLoading.Status == AircraftTurnaroundTaskStatus.Completed)
            baggageLoading.ResetTask();

        if (baggageLoading.Status == AircraftTurnaroundTaskStatus.NotStarted)
        {
            outgoingLoadPackageTransferControlled = true;
            StartTask(TaskType.BaggageLoading);
        }
        else if (baggageLoading.Status == AircraftTurnaroundTaskStatus.InProgress)
        {
            outgoingLoadPackageTransferControlled = true;
        }

        outgoingLoadPackageTransferTotal =
            loadingManifest.ExpectedOutgoingLoadPackageCount;
        outgoingLoadPackagesTransferred = Mathf.Clamp(
            loadingManifest.TotalOutgoingLoadPackagesLoaded,
            0,
            outgoingLoadPackageTransferTotal);

        RequestExternalBaggageServiceIfAvailable();
        return baggageLoading.Status == AircraftTurnaroundTaskStatus.InProgress;
    }

    private bool NeedsExternalBaggageService()
    {
        if (!turnaroundStarted ||
            loadingManifest == null ||
            !loadingManifest.IsInitialized)
        {
            return false;
        }

        bool incomingNeeded =
            baggageUnloading.Status ==
                AircraftTurnaroundTaskStatus.InProgress &&
            (loadingManifest.HasIncomingCommercialCargoRemaining ||
             loadingManifest.HasIncomingPassengerBaggageRemaining);

        bool outgoingNeeded =
            baggageLoading.Status ==
                AircraftTurnaroundTaskStatus.InProgress &&
            loadingManifest.HasOutgoingLoadPackagesRemaining;

        return incomingNeeded || outgoingNeeded;
    }

    private void ScheduleBaggageServiceRetry()
    {
        if (baggageServiceRetryEventId != 0 || gameTimeManager == null ||
            gameTimeManager.EventScheduler == null)
            return;

        baggageServiceRetryEventId = gameTimeManager.EventScheduler.ScheduleAfter(
            5.0,
            HandleScheduledBaggageServiceRetry);
    }

    private void HandleScheduledBaggageServiceRetry()
    {
        baggageServiceRetryEventId = 0;
        if (NeedsExternalBaggageService())
            RequestExternalBaggageServiceIfAvailable();
        else
            baggageVehicleRequestRetryTimer = 0f;
    }

    private void CancelBaggageServiceRetry()
    {
        if (baggageServiceRetryEventId == 0)
            return;

        if (gameTimeManager != null && gameTimeManager.EventScheduler != null)
            gameTimeManager.EventScheduler.Cancel(baggageServiceRetryEventId);

        baggageServiceRetryEventId = 0;
    }

    private void OnDisable()
    {
        CancelBaggageServiceRetry();
    }

    private void OnEnable()
    {
        if (turnaroundStarted && NeedsExternalBaggageService())
            ScheduleBaggageServiceRetry();
    }

    private void RequestExternalBaggageServiceIfAvailable()
    {
        if (!NeedsExternalBaggageService())
        {
            baggageVehicleRequestRetryTimer = 0f;
            CancelBaggageServiceRetry();
            return;
        }

        ScheduleBaggageServiceRetry();
        baggageVehicleRequestRetryTimer = 5f;

        AirportBaggageDispatcher dispatcher =
            AirportBaggageDispatcher.Instance;

        if (dispatcher == null)
        {
            LogWarning(
                $"${name}: Cannot request incoming cargo or outgoing load service because the baggage dispatcher is unavailable. Retrying.",
                this
            );
            return;
        }

        AircraftFlightIdentity identity =
            GetComponent<AircraftFlightIdentity>();

        if (identity == null ||
            !identity.IsInitialized ||
            !identity.HasActualGate)
        {
            LogWarning(
                $"${name}: Cannot request incoming cargo or outgoing load service because the aircraft has no valid actual gate. Retrying.",
                this
            );
            return;
        }

        AircraftGateRegistry gateRegistry =
            FindAnyObjectByType<AircraftGateRegistry>();

        if (gateRegistry == null ||
            !gateRegistry.TryGetGate(
                identity.ActualGateStableId,
                out AircraftGate actualGate))
        {
            LogWarning(
                $"${name}: Cannot request incoming cargo or outgoing load service because actual gate '${identity.ActualGateStableId}' could not be found. Retrying.",
                this
            );
            return;
        }

        bool incomingCommercialCargoNeeded =
            baggageUnloading.Status ==
                AircraftTurnaroundTaskStatus.InProgress &&
            loadingManifest.HasIncomingCommercialCargoRemaining;

        bool incomingPassengerBaggageNeeded =
            baggageUnloading.Status ==
                AircraftTurnaroundTaskStatus.InProgress &&
            loadingManifest.HasIncomingPassengerBaggageRemaining;

        bool requestAccepted = false;

        if (incomingCommercialCargoNeeded)
        {
            requestAccepted |=
                dispatcher.RequestIncomingCommercialCargoService(this, actualGate);
        }

        if (incomingPassengerBaggageNeeded)
        {
            requestAccepted |=
                dispatcher.RequestIncomingPassengerBaggageService(this, actualGate);
        }

        if (!incomingCommercialCargoNeeded &&
            !incomingPassengerBaggageNeeded)
        {
            requestAccepted =
                dispatcher.RequestOutgoingCargoAndPassengerBaggageService(
                    this, actualGate);
        }

        if (!requestAccepted)
        {
            LogWarning(
                $"${name}: Cargo or baggage service request was not accepted. It will be retried.",
                this
            );
        }
    }

    public void RegisterCargoDoorParticipant(string requestKey)
    {
        if (string.IsNullOrWhiteSpace(requestKey))
            return;

        cargoDoorParticipants.Add(requestKey);

        // A newly assigned tug can join while closing is underway.
        // Cancel closing and keep the doors open for the additional work.
        if (cargoDoorState == CargoDoorState.Closing)
        {
            cargoDoorState = CargoDoorState.Open;
            cargoDoorElapsedGameSeconds = 0f;
            cargoDoorClosingOwnerRequestKey = null;
        }
    }

    public void ArriveAtCargoDoors(string requestKey)
    {
        if (string.IsNullOrWhiteSpace(requestKey))
            return;

        cargoDoorParticipants.Add(requestKey);

        if (cargoDoorState == CargoDoorState.Closed)
        {
            cargoDoorState = CargoDoorState.Opening;
            cargoDoorElapsedGameSeconds = 0f;
        }
    }

    public bool AreCargoDoorsOpen => IsCargoDoorOpen;

    public bool CompleteCargoDoorParticipant(
        string requestKey,
        bool hasMoreWork)
    {
        if (string.IsNullOrWhiteSpace(requestKey))
            return false;

        cargoDoorParticipants.Remove(requestKey);

        if (cargoDoorParticipants.Count > 0 || hasMoreWork)
        {
            if (cargoDoorState != CargoDoorState.Closed)
                cargoDoorState = CargoDoorState.Open;

            cargoDoorElapsedGameSeconds = 0f;
            cargoDoorClosingOwnerRequestKey = null;
            return false;
        }

        cargoDoorState = CargoDoorState.Closing;
        cargoDoorElapsedGameSeconds = 0f;
        cargoDoorClosingOwnerRequestKey = requestKey;
        return true;
    }

    public bool CanDepartAfterCargoDoorsClose(string requestKey)
    {
        return cargoDoorState == CargoDoorState.Closed ||
               cargoDoorClosingOwnerRequestKey != requestKey;
    }

    public void CancelCargoDoorParticipant(
        string requestKey,
        bool hasMoreWork)
    {
        if (string.IsNullOrWhiteSpace(requestKey))
            return;

        cargoDoorParticipants.Remove(requestKey);

        if (cargoDoorParticipants.Count > 0 || hasMoreWork)
        {
            if (cargoDoorState == CargoDoorState.Closing)
            {
                cargoDoorState = CargoDoorState.Open;
                cargoDoorElapsedGameSeconds = 0f;
                cargoDoorClosingOwnerRequestKey = null;
            }

            return;
        }

        if (cargoDoorState != CargoDoorState.Closed)
        {
            cargoDoorState = CargoDoorState.Closing;
            cargoDoorElapsedGameSeconds = 0f;
            cargoDoorClosingOwnerRequestKey = requestKey;
        }
    }

    private void UpdateCargoDoorOperation()
    {
        if (!IsCargoDoorOperating)
            return;

        float deltaGameSeconds = GameTimeManager.SimulationDeltaTime;
        if (deltaGameSeconds <= 0f)
            return;

        cargoDoorElapsedGameSeconds += deltaGameSeconds;
        if (cargoDoorElapsedGameSeconds < CargoDoorOperationSeconds)
            return;

        cargoDoorElapsedGameSeconds = 0f;

        if (cargoDoorState == CargoDoorState.Opening)
        {
            cargoDoorState = CargoDoorState.Open;
        }
        else if (cargoDoorState == CargoDoorState.Closing)
        {
            cargoDoorState = CargoDoorState.Closed;
            cargoDoorClosingOwnerRequestKey = null;
        }
    }

    public List<string> ReserveIncomingCommercialCargo(int maximumCount)
    {
        if (!IsBaggageReadyForCollection || loadingManifest == null)
            return new List<string>();

        return loadingManifest.ReserveIncomingCommercialCargo(maximumCount);
    }

    public bool ConfirmIncomingCommercialCargoTransferred(string packageId)
    {
        if (loadingManifest == null ||
            baggageUnloading.Status !=
                AircraftTurnaroundTaskStatus.InProgress ||
            !incomingCommercialCargoTransferControlled)
        {
            return false;
        }

        bool confirmed =
            loadingManifest.ConfirmIncomingCommercialCargoTransferred(packageId);

        if (!confirmed)
            return false;

        incomingCommercialCargoTransferred = Mathf.Clamp(
            incomingCommercialCargoTransferTotal -
                loadingManifest.RemainingIncomingCommercialCargo,
            0,
            incomingCommercialCargoTransferTotal
        );

        return true;
    }

    public bool ReleaseIncomingCommercialCargoReservation(string packageId)
    {
        return loadingManifest != null &&
            loadingManifest.ReleaseIncomingCommercialCargoReservation(packageId);
    }

    public bool CompleteIncomingCommercialCargoTransfer()
    {
        if (!incomingCommercialCargoTransferControlled ||
            loadingManifest == null ||
            loadingManifest.HasIncomingCommercialCargoRemaining ||
            baggageUnloading.Status !=
                AircraftTurnaroundTaskStatus.InProgress)
        {
            return false;
        }

        incomingCommercialCargoTransferred =
            incomingCommercialCargoTransferTotal;

        TryCompleteIncomingUnloadingTask();
        return true;
    }

    public List<string> ReserveIncomingPassengerBaggage(int maximumCount)
    {
        if (!IsBaggageReadyForCollection || loadingManifest == null)
            return new List<string>();

        return loadingManifest.ReserveIncomingPassengerBaggage(maximumCount);
    }

    public bool ConfirmIncomingPassengerBaggageTransferred(string packageId)
    {
        if (loadingManifest == null ||
            baggageUnloading.Status !=
                AircraftTurnaroundTaskStatus.InProgress)
        {
            return false;
        }

        bool confirmed =
            loadingManifest.ConfirmIncomingPassengerBaggageTransferred(packageId);

        if (!confirmed)
            return false;

        incomingPassengerBaggageTransferred = Mathf.Clamp(
            incomingPassengerBaggageTransferTotal -
                loadingManifest.RemainingIncomingPassengerBaggage,
            0,
            incomingPassengerBaggageTransferTotal
        );

        return true;
    }

    public bool ReleaseIncomingPassengerBaggageReservation(string packageId)
    {
        if (loadingManifest == null)
            return false;

        return loadingManifest.ReleaseIncomingPassengerBaggageReservation(packageId);
    }

    /// <summary>
    /// Called by the incoming baggage job after all bags have been transferred
    /// and the aircraft cargo doors have finished closing.
    /// </summary>
    public bool CompleteIncomingPassengerBaggageTransfer()
    {
        if (!incomingPassengerBaggageTransferControlled)
            return false;

        if (loadingManifest == null ||
            loadingManifest.HasIncomingPassengerBaggageRemaining)
        {
            LogWarning(
                $"{name}: Cannot complete baggage unloading because " +
                "incoming baggage remains on the aircraft.",
                this
            );

            return false;
        }

        if (baggageUnloading.Status !=
            AircraftTurnaroundTaskStatus.InProgress)
        {
            return false;
        }

        incomingPassengerBaggageTransferred = incomingPassengerBaggageTransferTotal;

        TryCompleteIncomingUnloadingTask();
        return true;
    }

    private bool TryCompleteIncomingUnloadingTask()
    {
        if (loadingManifest == null ||
            loadingManifest.HasIncomingCommercialCargoRemaining ||
            loadingManifest.HasIncomingPassengerBaggageRemaining ||
            baggageUnloading.Status !=
                AircraftTurnaroundTaskStatus.InProgress)
        {
            return false;
        }

        CompleteTask(TaskType.BaggageUnloading);
        return true;
    }

    /// <summary>
    /// Called by the outgoing baggage job when the cargo vehicle reaches
    /// the aircraft and is ready to begin its timed loading sequence.
    /// </summary>
    public bool BeginOutgoingLoadPackageTransfer()
    {
        if (!turnaroundStarted || loadingManifest == null)
            return false;

        if (baggageLoading.Status !=
            AircraftTurnaroundTaskStatus.InProgress)
        {
            LogWarning(
                $"{name}: Cannot begin outgoing baggage transfer because " +
                "the baggage-loading task is not in progress.",
                this
            );

            return false;
        }

        outgoingLoadPackageTransferTotal =
            loadingManifest.ExpectedOutgoingLoadPackageCount;

        outgoingLoadPackagesTransferred = Mathf.Clamp(
            loadingManifest.TotalOutgoingLoadPackagesLoaded,
            0,
            outgoingLoadPackageTransferTotal
        );

        outgoingLoadPackageTransferControlled = true;

        return true;
    }

    /// <summary>
    /// Confirms one outgoing bag as loaded and updates aircraft progress.
    /// </summary>
    public bool ConfirmOutgoingLoadPackageTransferred(
        string packageId,
        string operationId)
    {
        if (loadingManifest == null ||
            baggageLoading.Status !=
                AircraftTurnaroundTaskStatus.InProgress ||
            !outgoingLoadPackageTransferControlled)
        {
            return false;
        }

        bool confirmed =
            loadingManifest.ConfirmOutgoingLoadPackageLoaded(
                packageId,
                operationId
            );

        if (!confirmed)
            return false;

        outgoingLoadPackagesTransferred = Mathf.Clamp(
            loadingManifest.TotalOutgoingLoadPackagesLoaded,
            0,
            outgoingLoadPackageTransferTotal
        );

        return true;
    }

    /// <summary>
    /// Called by the outgoing baggage job after all outgoing bags have been
    /// loaded and the aircraft cargo doors have finished closing.
    /// </summary>
    public bool CompleteOutgoingLoadPackageTransfer()
    {
        if (!outgoingLoadPackageTransferControlled ||
            loadingManifest == null)
        {
            return false;
        }

        if (loadingManifest.HasOutgoingLoadPackagesRemaining)
        {
            LogWarning(
                $"{name}: Cannot complete baggage loading because " +
                "outgoing baggage remains to be loaded.",
                this
            );

            return false;
        }

        if (baggageLoading.Status !=
            AircraftTurnaroundTaskStatus.InProgress)
        {
            return false;
        }

        outgoingLoadPackagesTransferred =
            loadingManifest.TotalOutgoingLoadPackagesLoaded;

        outgoingLoadPackageTransferTotal =
            loadingManifest.ExpectedOutgoingLoadPackageCount;

        outgoingLoadPackageTransferControlled = false;

        CompleteTask(TaskType.BaggageLoading);
        return true;
    }

    /// <summary>
    /// Keeps boarding under passenger-coordinator control until every
    /// terminal passenger has boarded the aircraft.
    /// </summary>
    public void CompleteExternalDeboarding()
    {
        if (!externalDeboardingControlled ||
            deboarding.Status != AircraftTurnaroundTaskStatus.InProgress)
            return;

        externalDeboardingControlled = false;
        CompleteTask(TaskType.Deboarding);
    }

    public void CompleteExternalBoarding()
    {
        if (!externalBoardingControlled ||
            boarding.Status != AircraftTurnaroundTaskStatus.InProgress)
            return;

        externalBoardingControlled = false;
        CompleteTask(TaskType.Boarding);
    }

    /// <summary>
    /// Keeps cleaning under vehicle control until a cleaning vehicle
    /// completes its preparation, passenger cleaning and exit phases.
    /// </summary>
    public void EnableExternalCleaning()
    {
        if (cleaning.Status == AircraftTurnaroundTaskStatus.InProgress)
        {
            externalCleaningControlled = true;
            cleaningVehicleRequestRetryTimer = 0f;
        }
    }

    public void CompleteExternalCleaning()
    {
        if (cleaning.Status != AircraftTurnaroundTaskStatus.InProgress)
            return;

        ChargeCleaningFee();

        externalCleaningControlled = false;
        cleaningVehicleRequestRetryTimer = 0f;
        CompleteTask(TaskType.Cleaning);
    }

    /// <summary>
    /// Keeps cleaning under external vehicle control after an assignment fails.
    /// The turnaround retries the request instead of completing a simulated task.
    /// </summary>
    public void CancelExternalCleaning()
    {
        externalCleaningControlled =
            cleaning.Status == AircraftTurnaroundTaskStatus.InProgress;
        cleaningVehicleRequestRetryTimer = 5f;
    }

    /// <summary>
    /// Requests an available cleaning vehicle. If none is available,
    /// Update retries the request after the configured delay.
    /// </summary>
    private void RequestExternalCleaningServiceIfAvailable()
    {
        if (cleaning.Status != AircraftTurnaroundTaskStatus.InProgress)
            return;

        externalCleaningControlled = true;
        cleaningVehicleRequestRetryTimer = 5f;
        AircraftCleaningVehicleController.RequestCleaning(this);
    }

    private void ChargeCleaningFee()
    {
        AircraftStats aircraftStats =
            GetComponent<AircraftStats>();

        if (aircraftStats == null)
        {
            LogWarning(
                name + ": Cannot determine the cleaning fee because AircraftStats is missing.",
                this);
            return;
        }

        AircraftAirportFees airportFees =
            GetComponent<AircraftAirportFees>();

        if (airportFees == null)
        {
            LogError(
                name + ": AircraftAirportFees is missing; cleaning revenue could not be recorded.",
                this);
            return;
        }

        airportFees.ChargeCleaningFee(aircraftStats.maxPassengers);
    }

    /// <summary>
    /// Pauses the normal timed fueling task while the airport fuel truck
    /// performs the actual fuel transfer.
    /// </summary>
    public void EnableExternalFueling()
    {
        if (fueling.Status == AircraftTurnaroundTaskStatus.InProgress)
        {
            externalFuelingControlled = true;
            fuelTruckRequestRetryTimer = 5f;
        }
    }

    /// <summary>
    /// Completes the aircraft fueling task after the truck fills its tank.
    /// </summary>
    public void CompleteExternalFueling()
    {
        if (fueling.Status != AircraftTurnaroundTaskStatus.InProgress)
            return;

        externalFuelingControlled = false;
        fuelTruckRequestRetryTimer = 0f;
        CompleteTask(TaskType.Fueling);
    }

    /// <summary>
    /// Restores the normal timed fueling fallback if a truck assignment fails.
    /// </summary>
    public void CancelExternalFueling()
    {
        // A failed or unavailable truck must never restore simulated fueling.
        externalFuelingControlled =
            fueling.Status == AircraftTurnaroundTaskStatus.InProgress;
        fuelTruckRequestRetryTimer = 5f;
    }

    private void TryRequestArrivalPassengerBus()
    {
        if (!arrivalPassengerBusRequired ||
            arrivalPassengerBusReady ||
            arrivalPassengerBusRequestAccepted)
            return;

        arrivalPassengerBusRequestRetryTimer = 5f;
        PassengerCoordinator coordinator = PassengerCoordinator.Instance;
        if (coordinator == null)
            return;

        arrivalPassengerBusRequestAccepted =
            coordinator.TryRequestArrivalPassengerShuttle(this);

        if (!arrivalPassengerBusRequestAccepted && logToConsole)
        {
            Log(
                $"{name}: Waiting for an available passenger bus for arriving passengers.",
                this);
        }
    }

    /// <summary>
    /// Called by PassengerCoordinator when the assigned airport bus has
    /// reached the actual aircraft gate and is waiting for arriving passengers.
    /// </summary>
    public void NotifyArrivalPassengerBusReady(
        AirportPassengerBusController bus)
    {
        if (!arrivalPassengerBusRequired || bus == null)
            return;

        AircraftFlightIdentity identity =
            GetComponent<AircraftFlightIdentity>();
        if (identity == null || !identity.IsInitialized ||
            identity.OperationId != bus.AssignedOperationId)
            return;

        arrivalPassengerBusReady = true;
        arrivalPassengerBusRequestAccepted = true;
        deboardingStartPending = true;
        deboardingStartDelayRemaining = DeboardingStartDelaySeconds;

        Log(
            $"{name}: Passenger bus is waiting at the gate; deboarding delay has started.",
            this);
    }

    /// <summary>
    /// Allows the request loop to dispatch another bus if the previous bus
    /// could not reach the aircraft gate.
    /// </summary>
    public void NotifyArrivalPassengerBusDispatchFailed(
        AirportPassengerBusController bus)
    {
        if (!arrivalPassengerBusRequired || bus == null)
            return;

        AircraftFlightIdentity identity =
            GetComponent<AircraftFlightIdentity>();
        if (identity == null || !identity.IsInitialized ||
            identity.OperationId != bus.AssignedOperationId)
            return;

        arrivalPassengerBusRequestAccepted = false;
        arrivalPassengerBusRequestRetryTimer = 0f;
        LogWarning(
            $"{name}: Passenger bus could not reach the aircraft gate; another bus will be requested.",
            this);
    }

    private void RequestExternalFuelServiceIfAvailable()
    {
        if (fueling.Status != AircraftTurnaroundTaskStatus.InProgress)
            return;

        externalFuelingControlled = true;
        fuelTruckRequestRetryTimer = 5f;
        AirportFuelTruckController.RequestRefuelling(this);
    }

    private void AdvanceTask(TaskType taskType, float deltaGameSeconds)
    {
        ITaskProgress task = GetTask(taskType);

        if (task.Advance(deltaGameSeconds))
            CompleteTask(taskType);
    }

    private void StartTask(TaskType taskType)
    {
        ITaskProgress task = GetTask(taskType);

        if (task.Status != AircraftTurnaroundTaskStatus.NotStarted)
            return;

        task.StartTask();

        if (taskType == TaskType.Deboarding)
        {
            externalDeboardingControlled = true;
            PassengersDeboardingStarted?.Invoke(this);
        }
        else if (taskType == TaskType.Boarding)
        {
            externalBoardingControlled = true;

            AircraftStats stats = GetComponent<AircraftStats>();
            if (stats == null || stats.OutgoingPassengers <= 0)
                CompleteExternalBoarding();
            else
                BoardingReadyForDesk?.Invoke(this);
        }

        Log(
            $"{name}: {GetTaskName(taskType)} started " +
            $"({task.DurationMinutes:0.#} in-game minutes).",
            this
        );

        // External baggage transfers must not auto-complete from their
        // simulated duration, even when that duration is configured as zero.
        bool externallyControlledBaggage =
            (taskType == TaskType.BaggageUnloading &&
             incomingPassengerBaggageTransferControlled) ||
            (taskType == TaskType.BaggageLoading &&
             outgoingLoadPackageTransferControlled);
        bool externallyControlledPassengers =
            taskType == TaskType.Deboarding ||
            taskType == TaskType.Boarding;

        // Fueling and externally controlled baggage tasks are completed
        // only by their corresponding airport vehicles.
        if (taskType != TaskType.Fueling &&
            !externallyControlledBaggage &&
            !externallyControlledPassengers &&
            task.DurationSeconds <= 0f)
        {
            CompleteTask(taskType);
        }
    }

    private void CompleteTask(TaskType taskType)
    {
        ITaskProgress task = GetTask(taskType);

        if (task.Status == AircraftTurnaroundTaskStatus.Completed)
            return;

        task.MarkCompleted();

        if (taskType == TaskType.Deboarding)
            externalDeboardingControlled = false;

        if (taskType == TaskType.Boarding)
            externalBoardingControlled = false;

        if (taskType == TaskType.Deboarding)
        {
            int listenerCount = PassengersDeboarded != null
                ? PassengersDeboarded.GetInvocationList().Length
                : 0;
            Log(
                $"{name}: Deboarding completed; raising PassengersDeboarded event to {listenerCount} listener(s).",
                this);
            PassengersDeboarded?.Invoke(this);
        }

        Log(
            $"{name}: {GetTaskName(taskType)} completed.",
            this
        );

        switch (taskType)
        {
            case TaskType.Deboarding:
                PassengerFlightRevenue passengerRevenue =
                    GetComponent<PassengerFlightRevenue>();

                if (passengerRevenue == null ||
                    passengerRevenue.IncomingPassengers <= 0)
                {
                    // No passengers were carried, so no cleaning vehicle is needed.
                    CompleteTask(TaskType.Cleaning);
                }
                else
                {
                    StartTask(TaskType.Cleaning);
                    EnableExternalCleaning();
                    RequestExternalCleaningServiceIfAvailable();
                }

                StartTask(TaskType.Fueling);
                RequestExternalFuelServiceIfAvailable();
                break;

            case TaskType.BaggageUnloading:
                StartTask(TaskType.BaggageLoading);
                RequestExternalBaggageServiceIfAvailable();
                break;

            case TaskType.Cleaning:
                StartTask(TaskType.Boarding);
                break;
        }

        if (setReadyToDepartAutomatically)
            readyToDepart = AllTasksCompleted();
    }

    private ITaskProgress GetTask(TaskType taskType)
    {
        switch (taskType)
        {
            case TaskType.Deboarding:
                return deboarding;

            case TaskType.BaggageUnloading:
                return baggageUnloading;

            case TaskType.Cleaning:
                return cleaning;

            case TaskType.Fueling:
                return fueling;

            case TaskType.BaggageLoading:
                return baggageLoading;

            case TaskType.Boarding:
                return boarding;

            default:
                throw new ArgumentOutOfRangeException(nameof(taskType));
        }
    }

    private string GetTaskName(TaskType taskType)
    {
        switch (taskType)
        {
            case TaskType.Deboarding:
                return "Deboarding";

            case TaskType.BaggageUnloading:
                return "Baggage unloading";

            case TaskType.Cleaning:
                return "Cleaning";

            case TaskType.Fueling:
                return "Fueling";

            case TaskType.BaggageLoading:
                return "Baggage loading";

            case TaskType.Boarding:
                return "Boarding";

            default:
                return taskType.ToString();
        }
    }

    /// <summary>
    /// True once every non-boarding turnaround operation has completed.
    /// Passenger boarding may continue during this period.
    /// </summary>
    public bool AreGroundOperationsCompleted =>
        deboarding.Status == AircraftTurnaroundTaskStatus.Completed &&
        baggageUnloading.Status == AircraftTurnaroundTaskStatus.Completed &&
        cleaning.Status == AircraftTurnaroundTaskStatus.Completed &&
        fueling.Status == AircraftTurnaroundTaskStatus.Completed &&
        baggageLoading.Status == AircraftTurnaroundTaskStatus.Completed;

    private bool AllTasksCompleted()
    {
        return AreGroundOperationsCompleted &&
               boarding.Status == AircraftTurnaroundTaskStatus.Completed;
    }

    [ContextMenu("Debug/Begin Turnaround")]
    private void DebugBeginTurnaround()
    {
        BeginTurnaround();
    }

    [ContextMenu("Debug/Reset Turnaround")]
    private void DebugResetTurnaround()
    {
        turnaroundStarted = false;
        deboardingStartPending = false;
        deboardingStartDelayRemaining = 0f;
        externalDeboardingControlled = false;
        externalFuelingControlled = false;
        fuelTruckRequestRetryTimer = 0f;
        externalCleaningControlled = false;
        externalBoardingControlled = false;
        cleaningVehicleRequestRetryTimer = 0f;
        baggageVehicleRequestRetryTimer = 0f;

        deboarding.ResetTask();
        baggageUnloading.ResetTask();
        cleaning.ResetTask();
        fueling.ResetTask();
        baggageLoading.ResetTask();
        boarding.ResetTask();

        incomingCommercialCargoTransferTotal = 0;
        incomingCommercialCargoTransferred = 0;
        incomingCommercialCargoTransferControlled = false;

        incomingPassengerBaggageTransferTotal = 0;
        incomingPassengerBaggageTransferred = 0;
        incomingPassengerBaggageTransferControlled = false;

        outgoingLoadPackageTransferTotal = 0;
        outgoingLoadPackagesTransferred = 0;
        outgoingLoadPackageTransferControlled = false;

        readyToDepart = false;
        departurePreparationStarted = false;
        departurePreparationRemainingSeconds =
            DeparturePreparationTimeSeconds;

        Log($"{name}: Turnaround reset.", this);
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}
