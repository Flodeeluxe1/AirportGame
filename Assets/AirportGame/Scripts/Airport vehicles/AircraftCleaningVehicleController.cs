using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(AirportGroundVehicleMovement))]
public class AircraftCleaningVehicleController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    private enum CleaningState
    {
        Idle,
        DrivingToAircraft,
        PreparingAndEntering,
        CleaningPassengers,
        LeavingAircraft,
        DrivingHome
    }

    private const float PreparationSeconds = 120f;
    private const float SecondsPerPassenger = 6f;
    private const float LeavingSeconds = 120f;
    private const float WastePerPassenger = 0.5f;

    private static readonly List<AircraftCleaningVehicleController> activeVehicles =
        new List<AircraftCleaningVehicleController>();

    private static readonly Queue<AircraftTurnaroundController> cleaningRequestQueue =
        new Queue<AircraftTurnaroundController>();

    private static readonly HashSet<AircraftTurnaroundController> requestedAircraft =
        new HashSet<AircraftTurnaroundController>();

    [Header("References")]
    [SerializeField] private AirportGroundVehicleMovement groundVehicleMovement;
    [SerializeField] private GameTimeManager gameTimeManager;
    [SerializeField] private WasteCollectionManager wasteCollectionManager;

    [Header("Home Parking")]
    [SerializeField] private Transform homeParkingPoint;
    [SerializeField, Min(0.05f)] private float homeArrivalTolerance = 0.3f;

    [Header("Runtime Status")]
    [SerializeField] private string currentStatus = "Idle";
    [SerializeField] private string assignedAircraftName;
    [SerializeField] private int passengersToClean;
    [SerializeField] private float pendingWasteUnits;
    [SerializeField] private float phaseElapsedGameSeconds;

    private CleaningState state = CleaningState.Idle;
    private bool parkedAtHome;
    private AircraftTurnaroundController assignedAircraft;
    private Transform aircraftStopPoint;

    public bool IsBusy => state != CleaningState.Idle || !parkedAtHome ||
                          pendingWasteUnits > 0.001f;
    public string CurrentStatus => currentStatus;
    public static int ActiveVehicleCount => activeVehicles.Count;

    private void Awake()
    {
        if (groundVehicleMovement == null)
            groundVehicleMovement = GetComponent<AirportGroundVehicleMovement>();

        if (gameTimeManager == null)
            gameTimeManager = FindAnyObjectByType<GameTimeManager>();

        if (wasteCollectionManager == null)
            wasteCollectionManager = FindAnyObjectByType<WasteCollectionManager>();

        if (!activeVehicles.Contains(this))
            activeVehicles.Add(this);
    }

    private void OnDestroy()
    {
        activeVehicles.Remove(this);

        if (assignedAircraft != null)
        {
            requestedAircraft.Remove(assignedAircraft);
            assignedAircraft.CancelExternalCleaning();
        }

        ProcessCleaningQueue();
    }

    public void SetHomeParkingPoint(Transform parkingPoint)
    {
        homeParkingPoint = parkingPoint;
        parkedAtHome = homeParkingPoint != null &&
                       state == CleaningState.Idle &&
                       pendingWasteUnits <= 0.001f;

        if (groundVehicleMovement == null)
            groundVehicleMovement = GetComponent<AirportGroundVehicleMovement>();

        if (groundVehicleMovement != null && homeParkingPoint != null)
            groundVehicleMovement.SetHomeArea(homeParkingPoint);
    }

    public static bool RequestCleaning(AircraftTurnaroundController aircraft)
    {
        if (aircraft == null)
            return false;

        if (requestedAircraft.Contains(aircraft))
            return true;

        requestedAircraft.Add(aircraft);
        cleaningRequestQueue.Enqueue(aircraft);
        ProcessCleaningQueue();
        return true;
    }

    private static void ProcessCleaningQueue()
    {
        while (cleaningRequestQueue.Count > 0)
        {
            AircraftTurnaroundController aircraft = cleaningRequestQueue.Peek();
            if (aircraft == null)
            {
                cleaningRequestQueue.Dequeue();
                continue;
            }

            AircraftCleaningVehicleController selected = null;
            float bestDistance = float.MaxValue;

            for (int i = activeVehicles.Count - 1; i >= 0; i--)
            {
                AircraftCleaningVehicleController vehicle = activeVehicles[i];
                if (vehicle == null || !vehicle.isActiveAndEnabled)
                {
                    activeVehicles.RemoveAt(i);
                    continue;
                }

                if (vehicle.IsBusy || vehicle.groundVehicleMovement == null ||
                    vehicle.homeParkingPoint == null || !vehicle.parkedAtHome)
                    continue;

                float distance = (vehicle.transform.position -
                    aircraft.transform.position).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    selected = vehicle;
                }
            }

            if (selected == null)
                return;

            cleaningRequestQueue.Dequeue();
            if (!selected.BeginCleaningJob(aircraft))
            {
                requestedAircraft.Remove(aircraft);
                aircraft.CancelExternalCleaning();
                continue;
            }
        }
    }

    private bool BeginCleaningJob(AircraftTurnaroundController aircraft)
    {
        if (state != CleaningState.Idle || aircraft == null ||
            !parkedAtHome || pendingWasteUnits > 0.001f)
            return false;

        AircraftFlightIdentity identity =
            aircraft.GetComponent<AircraftFlightIdentity>();

        if (identity == null || !identity.IsInitialized ||
            !identity.HasActualGate)
        {
            LogWarning(
                $"{name}: Cannot dispatch because the aircraft's actual gate is unavailable.",
                this);
            return false;
        }

        AircraftGateRegistry registry =
            FindAnyObjectByType<AircraftGateRegistry>();

        if (registry == null ||
            !registry.TryGetGate(identity.ActualGateStableId, out AircraftGate gate) ||
            gate == null)
        {
            LogWarning(
                $"{name}: Could not resolve gate '{identity.ActualGateStableId}' for cleaning.",
                this);
            return false;
        }

        Transform stopPoint =
            gate.transform.Find("CleaningVehicleStopPoint");

        if (stopPoint == null)
        {
            LogWarning(
                $"{name}: Gate '{gate.name}' has no child named CleaningVehicleStopPoint.",
                gate);
            return false;
        }

        AircraftStats aircraftStats =
            aircraft.GetComponent<AircraftStats>();

        int passengerCount =
            aircraftStats != null ? aircraftStats.IncomingPassengers : 0;

        parkedAtHome = false;
        assignedAircraft = aircraft;
        aircraftStopPoint = stopPoint;
        passengersToClean = Mathf.Max(0, passengerCount);
        phaseElapsedGameSeconds = 0f;
        assignedAircraftName = aircraft.name;

        bool routeStarted = groundVehicleMovement.MoveTo(
            stopPoint.position,
            stopPoint,
            gate.gameObject);

        if (!routeStarted)
        {
            ClearAssignment();
            parkedAtHome = true;
            LogWarning(
                $"{name}: Could not start route to aircraft {aircraft.name}. " +
                groundVehicleMovement.MovementStatus,
                this);
            return false;
        }

        state = CleaningState.DrivingToAircraft;
        currentStatus = "Driving to aircraft";

        Log(
            $"{name}: Dispatched to {aircraft.name} for {passengersToClean} passenger(s).",
            this);

        return true;
    }

    private void Update()
    {
        if (state == CleaningState.Idle)
        {
            if (!parkedAtHome && pendingWasteUnits > 0.001f)
                TryDepositPendingWaste();

            return;
        }

        if (assignedAircraft == null && state != CleaningState.DrivingHome)
        {
            BeginReturnHome();
            return;
        }

        switch (state)
        {
            case CleaningState.DrivingToAircraft:
                UpdateDrivingToAircraft();
                break;

            case CleaningState.PreparingAndEntering:
                UpdateTimedPhase(PreparationSeconds, CleaningState.CleaningPassengers);
                break;

            case CleaningState.CleaningPassengers:
                UpdateTimedPhase(
                    passengersToClean * SecondsPerPassenger,
                    CleaningState.LeavingAircraft);
                break;

            case CleaningState.LeavingAircraft:
                UpdateLeavingAircraft();
                break;

            case CleaningState.DrivingHome:
                UpdateDrivingHome();
                break;
        }
    }

    private void UpdateDrivingToAircraft()
    {
        if (groundVehicleMovement.IsMoving)
            return;

        if (groundVehicleMovement.MovementStatus.StartsWith("Failed:"))
        {
            LogWarning(
                $"{name}: Cleaning route failed. {groundVehicleMovement.MovementStatus}",
                this);
            AircraftTurnaroundController failedAircraft = assignedAircraft;
            assignedAircraft = null;
            failedAircraft?.CancelExternalCleaning();
            BeginReturnHome();
            return;
        }

        if (groundVehicleMovement.MovementStatus != "Arrived")
            return;

        state = CleaningState.PreparingAndEntering;
        currentStatus = "Preparing and entering aircraft";
        phaseElapsedGameSeconds = 0f;
    }

    private void UpdateTimedPhase(float durationSeconds, CleaningState nextState)
    {
        phaseElapsedGameSeconds += GameTimeManager.SimulationDeltaTime;

        if (phaseElapsedGameSeconds < durationSeconds)
            return;

        phaseElapsedGameSeconds = 0f;
        state = nextState;

        currentStatus = nextState == CleaningState.CleaningPassengers
            ? "Cleaning passenger cabin"
            : "Cleaning passengers completed";
    }

    private void UpdateLeavingAircraft()
    {
        phaseElapsedGameSeconds += GameTimeManager.SimulationDeltaTime;

        if (phaseElapsedGameSeconds < LeavingSeconds)
            return;

        // Generate waste only after the cleaning process has completed.
        pendingWasteUnits += passengersToClean * WastePerPassenger;

        if (assignedAircraft != null)
            assignedAircraft.CompleteExternalCleaning();

        if (assignedAircraft != null)
            requestedAircraft.Remove(assignedAircraft);

        assignedAircraft = null;
        assignedAircraftName = string.Empty;
        BeginReturnHome();
    }

    private void BeginReturnHome()
    {
        if (homeParkingPoint == null || groundVehicleMovement == null)
        {
            state = CleaningState.Idle;
            parkedAtHome = false;
            currentStatus = "Idle - home parking unavailable";
            ClearAssignment();
            return;
        }

        bool routeStarted = groundVehicleMovement.MoveTo(
            homeParkingPoint.position,
            homeParkingPoint);

        if (!routeStarted)
        {
            state = CleaningState.Idle;
            parkedAtHome = false;
            currentStatus = "Idle - return route failed";
            ClearAssignment();
            LogWarning(
                $"{name}: Could not start return route to cleaning lot. " +
                groundVehicleMovement.MovementStatus,
                this);
            return;
        }

        state = CleaningState.DrivingHome;
        currentStatus = "Returning to cleaning lot";
    }

    private void UpdateDrivingHome()
    {
        if (groundVehicleMovement.IsMoving)
            return;

        if (groundVehicleMovement.MovementStatus == "Arrived")
        {
            transform.SetPositionAndRotation(
                homeParkingPoint.position,
                homeParkingPoint.rotation);

            state = CleaningState.Idle;
            phaseElapsedGameSeconds = 0f;
            aircraftStopPoint = null;
            ClearAssignment();
            TryDepositPendingWaste();
            ProcessCleaningQueue();
            return;
        }

        if (groundVehicleMovement.MovementStatus.StartsWith("Failed:"))
        {
            state = CleaningState.Idle;
            parkedAtHome = false;
            currentStatus = "Idle - return route failed";
            ClearAssignment();
        }
    }

    private void TryDepositPendingWaste()
    {
        if (pendingWasteUnits <= 0.001f)
        {
            pendingWasteUnits = 0f;
            parkedAtHome = true;
            currentStatus = "Idle";
            ProcessCleaningQueue();
            return;
        }

        if (wasteCollectionManager == null)
            wasteCollectionManager = FindAnyObjectByType<WasteCollectionManager>();

        if (wasteCollectionManager == null)
        {
            parkedAtHome = false;
            currentStatus = "At lot - waste manager unavailable";
            return;
        }

        float accepted = wasteCollectionManager.AddWasteToAirport(pendingWasteUnits);
        pendingWasteUnits = Mathf.Max(0f, pendingWasteUnits - accepted);

        if (pendingWasteUnits <= 0.001f)
        {
            pendingWasteUnits = 0f;
            parkedAtHome = true;
            currentStatus = "Idle";
            ProcessCleaningQueue();
            Log(
                $"{name}: Deposited cleaning waste. Total added: "
                $"{accepted:F1} units.",
                this);
        }
        else
        {
            parkedAtHome = false;
            currentStatus = $"At lot - waiting for waste capacity ({pendingWasteUnits:F1} remaining)";
            LogWarning(
                $"{name}: Only {accepted:F1} waste units could be stored. " +
                $"{pendingWasteUnits:F1} units remain on the vehicle until disposal capacity is available.",
                this);
        }
    }

    private void ClearAssignment()
    {
        assignedAircraft = null;
        aircraftStopPoint = null;
        assignedAircraftName = string.Empty;
        passengersToClean = 0;
        phaseElapsedGameSeconds = 0f;
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}