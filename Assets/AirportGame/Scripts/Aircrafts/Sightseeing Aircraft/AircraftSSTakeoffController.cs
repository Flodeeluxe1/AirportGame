using UnityEngine;

/// <summary>
/// Handles takeoff for sightseeing aircraft only.
/// Pays the airport's sightseeing commission after successful climb.
/// </summary>
[DisallowMultipleComponent]
public class AircraftSSTakeoffController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    public enum TakeoffState
    {
        WaitingForLineUp,
        TakeoffRoll,
        Rotating,
        Climbing,
        Completed
    }

    [Header("References")]
    [SerializeField] private AircraftSSDepartureTaxiController departureController;
    [SerializeField] private AircraftSSTurnaroundController turnaroundController;
    [SerializeField] private AircraftRunwayTrafficManager trafficManager;
    [SerializeField] private GameTimeManager gameTimeManager;
    [SerializeField] private GridManager gridManager;
    [SerializeField] private BoxCollider aircraftCollider;

    [Header("Takeoff Speed")]
    [Min(1f)]
    [SerializeField] private float takeoffSpeedKnots = 80f;

    [Min(0.1f)]
    [SerializeField] private float groundAccelerationKnotsPerSecond = 15f;

    [Min(0.1f)]
    [SerializeField] private float airborneAccelerationKnotsPerSecond = 3f;

    private float worldUnitsPerSecondPerKnot =>
        AircraftStatus.WorldUnitsPerSecondPerKnot;

    [Header("Rotation")]
    [Range(0.1f, 1f)]
    [SerializeField] private float rotationStartSpeedFraction = 0.8f;

    [Min(0.1f)]
    [SerializeField] private float rotationRateDegreesPerSecond = 3f;

    [Range(1f, 45f)]
    [SerializeField] private float targetNoseUpDegrees = 13f;

    [Range(1f, 24f)]
    [SerializeField] private float liftoffStartNoseUpDegrees = 2f;

    [Tooltip("Adjust if the aircraft model's nose is not local +Z.")]
    [SerializeField] private Vector3 modelRotationOffset;

    [Header("Climb")]
    [Min(1f)]
    [SerializeField] private float targetAltitudeAboveRunway = 60f;

    [Header("Sightseeing Cruise")]
    [Min(1)]
    [SerializeField] private int sightseeingFlightDurationMinutes = 30;
    [Min(10f)]
    [SerializeField] private float cruiseOrbitRadius = 80f;
    [Min(0.1f)]
    [SerializeField] private float cruiseOrbitDegreesPerGameMinute = 18f;

    [Min(0f)]
    [SerializeField] private float runwayClearanceBuffer = 1f;

    [Header("Runtime Status")]
    [SerializeField]
    private TakeoffState currentState =
        TakeoffState.WaitingForLineUp;

    [SerializeField] private float currentSpeedKnots;
    [SerializeField] private float currentNoseUpDegrees;
    [SerializeField] private float currentAltitudeAboveRunway;
    [SerializeField] private int passengersOnBoard;
    [SerializeField] private int commissionPaid;
    [SerializeField] private bool revenuePaid;
    [SerializeField] private bool runwayReservationReleased;
    [SerializeField] private string debugStatus = "Waiting for line-up";

    private SightseeingFlightEconomy sightseeingEconomy;
    private BoxCollider rootBoxCollider;
    private AircraftRunway selectedRunway;
    private Vector3 takeoffDirection;
    private Vector3 runwayCenter;
    private float runwayLength;
    private float runwaySurfaceY;
    private float rotationTriggerSpeedKnots;
    private bool sightseeingCruiseActive;
    private bool returnLandingStarted;
    private long returnLandingGameSecond;
    private Vector3 cruiseCenter;
    private float cruiseAngleDegrees;
    private AircraftSSLandingController landingController;
    private AircraftSSLandingTaxiController landingTaxiController;

    public TakeoffState CurrentState => currentState;
    public bool HasStartedReturnLanding => returnLandingStarted;

    public bool IsTakingOff =>
        currentState == TakeoffState.TakeoffRoll ||
        currentState == TakeoffState.Rotating ||
        currentState == TakeoffState.Climbing;

    public bool IsCompleted => currentState == TakeoffState.Completed;
    public int PassengersOnBoard => passengersOnBoard;
    public int CommissionPaid => commissionPaid;

    private void Awake()
    {
        ResolveReferences();
        landingController = GetComponent<AircraftSSLandingController>();
        landingTaxiController = GetComponent<AircraftSSLandingTaxiController>();
    }

    private void OnEnable()
    {
        if (gameTimeManager == null)
            gameTimeManager = FindAnyObjectByType<GameTimeManager>();
        if (gameTimeManager != null)
            gameTimeManager.GameTimeAdvanced += HandleGameTimeAdvanced;
    }

    private void OnDisable()
    {
        if (gameTimeManager != null)
            gameTimeManager.GameTimeAdvanced -= HandleGameTimeAdvanced;
    }

    private void Update()
    {
        if (currentState == TakeoffState.Completed)
        {
            UpdateSightseeingCruise();
            return;
        }

        ResolveReferences();

        if (currentState == TakeoffState.WaitingForLineUp)
        {
            if (departureController == null ||
                !departureController.IsLinedUp)
                return;

            if (!BeginTakeoff())
                return;
        }

        float remainingSimulationTime = GetSimulationDeltaTime();
        if (remainingSimulationTime <= 0f)
            return;

        const float maximumSubstep = 0.25f;
        const int maximumSubstepsPerFrame = 512;
        int substeps = 0;

        while (remainingSimulationTime > 0.0001f &&
               currentState != TakeoffState.Completed &&
               substeps < maximumSubstepsPerFrame)
        {
            float step = Mathf.Min(remainingSimulationTime, maximumSubstep);

            switch (currentState)
            {
                case TakeoffState.TakeoffRoll:
                    UpdateTakeoffRoll(step);
                    break;

                case TakeoffState.Rotating:
                    UpdateRotationAndLiftoff(step);
                    break;

                case TakeoffState.Climbing:
                    UpdateClimb(step);
                    break;

                default:
                    remainingSimulationTime = 0f;
                    continue;
            }

            remainingSimulationTime -= step;
            substeps++;
        }

        AircraftStatus status = GetComponent<AircraftStatus>();

        if (status != null)
        {
            status.SetCurrentSpeedKnots(currentSpeedKnots);

            if (currentState == TakeoffState.Climbing)
                status.SetFlying(true);
        }
    }

    private void ResolveReferences()
    {
        if (rootBoxCollider == null)
            rootBoxCollider = GetComponent<BoxCollider>();

        if (departureController == null)
            departureController =
                GetComponent<AircraftSSDepartureTaxiController>();

        if (turnaroundController == null)
            turnaroundController =
                GetComponent<AircraftSSTurnaroundController>();

        if (trafficManager == null)
            trafficManager =
                FindAnyObjectByType<AircraftRunwayTrafficManager>();

        if (gameTimeManager == null)
            gameTimeManager = FindAnyObjectByType<GameTimeManager>();

        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (aircraftCollider == null)
            aircraftCollider = GetComponentInChildren<BoxCollider>(true);

        if (sightseeingEconomy == null)
            sightseeingEconomy = SightseeingFlightEconomy.Instance;
    }

    private float GetRootColliderBottomOffset()
    {
        BoxCollider collider = rootBoxCollider;
        if (collider == null || !collider.enabled)
            return 0f;

        Vector3 worldCenter = transform.TransformPoint(collider.center);
        Vector3 halfSize = collider.size * 0.5f;
        Vector3 halfX = transform.TransformVector(Vector3.right * halfSize.x);
        Vector3 halfY = transform.TransformVector(Vector3.up * halfSize.y);
        Vector3 halfZ = transform.TransformVector(Vector3.forward * halfSize.z);

        return worldCenter.y -
            Mathf.Abs(halfX.y) -
            Mathf.Abs(halfY.y) -
            Mathf.Abs(halfZ.y) -
            transform.position.y;
    }

    private float GetRootColliderBottomHeight()
    {
        return transform.position.y + GetRootColliderBottomOffset();
    }

    private void SetRootColliderBottomHeight(float targetBottomY)
    {
        if (float.IsNaN(targetBottomY) || float.IsInfinity(targetBottomY))
            return;

        float currentBottomY = GetRootColliderBottomHeight();
        if (float.IsNaN(currentBottomY) || float.IsInfinity(currentBottomY))
            return;

        Vector3 position = transform.position;
        position.y += targetBottomY - currentBottomY;
        if (float.IsNaN(position.y) || float.IsInfinity(position.y))
            return;

        transform.position = position;
    }

    private float GetSimulationDeltaTime()
    {
        return GameTimeManager.SimulationDeltaTime;
    }

    private bool BeginTakeoff()
    {
        if (departureController == null ||
            trafficManager == null ||
            gridManager == null ||
            turnaroundController == null ||
            !turnaroundController.IsBoardingComplete)
        {
            debugStatus =
                "Cannot take off: required references or boarding are missing.";

            LogError($"{name}: {debugStatus}", this);
            return false;
        }

        selectedRunway = departureController.SelectedRunway;

        if (selectedRunway == null ||
            !selectedRunway.TryGetGeometry(
                gridManager,
                out runwayCenter,
                out Vector3 runwayAxis,
                out runwayLength,
                out runwaySurfaceY))
        {
            debugStatus = "Cannot take off: runway geometry is unavailable.";
            LogError($"{name}: {debugStatus}", this);
            return false;
        }

        if (rootBoxCollider == null)
        {
            debugStatus = "Cannot take off: root BoxCollider is missing.";
            LogError($"{name}: {debugStatus}", this);
            return false;
        }

        if (rootBoxCollider == null)
        {
            debugStatus = "Cannot take off: root BoxCollider is missing.";
            LogError($"{name}: {debugStatus}", this);
            return false;
        }

        takeoffDirection = departureController.TakeoffDirection;
        takeoffDirection.y = 0f;

        if (takeoffDirection.sqrMagnitude < 0.0001f)
        {
            debugStatus = "Cannot take off: invalid takeoff direction.";
            LogError($"{name}: {debugStatus}", this);
            return false;
        }

        takeoffDirection.Normalize();

        // Use the passenger count allocated when boarding completed.
        passengersOnBoard = turnaroundController.PassengersOnBoard;

        currentSpeedKnots = 0f;
        currentNoseUpDegrees = 0f;

        rotationTriggerSpeedKnots =
            takeoffSpeedKnots * rotationStartSpeedFraction;

        currentAltitudeAboveRunway = 0f;

        runwayReservationReleased = false;

        ApplyTakeoffOrientation(0f);
        SetRootColliderBottomHeight(runwaySurfaceY);

        AircraftStatus groundHeightStatus = GetComponent<AircraftStatus>();
        if (groundHeightStatus != null)
            groundHeightStatus.ReleaseGroundHeightLock();
        currentState = TakeoffState.TakeoffRoll;

        int ticketPrice = sightseeingEconomy != null
            ? sightseeingEconomy.TicketPrice
            : 0;

        debugStatus =
            $"Takeoff roll started with {passengersOnBoard} passengers.";

        
        return true;
    }

    private void UpdateTakeoffRoll(float deltaTime)
    {
        float previousSpeed = currentSpeedKnots;

        currentSpeedKnots = Mathf.MoveTowards(
            currentSpeedKnots,
            rotationTriggerSpeedKnots,
            groundAccelerationKnotsPerSecond * deltaTime);

        float averageSpeed = (previousSpeed + currentSpeedKnots) * 0.5f;

        MoveAlongRunway(averageSpeed, deltaTime, false);
        ApplyTakeoffOrientation(0f);
        SetRootColliderBottomHeight(runwaySurfaceY);
        UpdateRunwayReservation();

        debugStatus = $"Takeoff roll: {currentSpeedKnots:F1} knots.";

        if (currentSpeedKnots >= rotationTriggerSpeedKnots - 0.001f)
        {
            currentSpeedKnots = rotationTriggerSpeedKnots;
            currentState = TakeoffState.Rotating;

                    }
    }

    private void UpdateRotationAndLiftoff(float deltaTime)
    {
        float previousSpeed = currentSpeedKnots;

        currentSpeedKnots = Mathf.MoveTowards(
            currentSpeedKnots,
            takeoffSpeedKnots,
            airborneAccelerationKnotsPerSecond * deltaTime);

        float averageSpeed = (previousSpeed + currentSpeedKnots) * 0.5f;

        currentNoseUpDegrees = Mathf.MoveTowards(
            currentNoseUpDegrees,
            targetNoseUpDegrees,
            rotationRateDegreesPerSecond * deltaTime);

        float horizontalDistance =
            KnotsToWorldSpeed(averageSpeed) * deltaTime;

        float verticalDistance = 0f;

        if (currentNoseUpDegrees > liftoffStartNoseUpDegrees)
        {
            float progress = Mathf.InverseLerp(
                liftoffStartNoseUpDegrees,
                targetNoseUpDegrees,
                currentNoseUpDegrees);

            progress = Mathf.SmoothStep(0f, 1f, progress);

            verticalDistance =
                horizontalDistance *
                Mathf.Tan(currentNoseUpDegrees * Mathf.Deg2Rad) *
                progress;
        }

        MoveAlongRunway(
            averageSpeed,
            deltaTime,
            true,
            verticalDistance);

        ApplyTakeoffOrientation(currentNoseUpDegrees);
        SetRootColliderBottomHeight(runwaySurfaceY + currentAltitudeAboveRunway + verticalDistance);
        UpdateAltitude();
        UpdateRunwayReservation();

        if (currentNoseUpDegrees >= targetNoseUpDegrees - 0.001f)
        {
            currentNoseUpDegrees = targetNoseUpDegrees;
            ApplyTakeoffOrientation(currentNoseUpDegrees);
            SetRootColliderBottomHeight(runwaySurfaceY + currentAltitudeAboveRunway);
            currentState = TakeoffState.Climbing;

                    }

        CheckTargetAltitude();
    }

    private void UpdateClimb(float deltaTime)
    {
        float previousSpeed = currentSpeedKnots;

        currentSpeedKnots = Mathf.MoveTowards(
            currentSpeedKnots,
            takeoffSpeedKnots,
            airborneAccelerationKnotsPerSecond * deltaTime);

        float averageSpeed = (previousSpeed + currentSpeedKnots) * 0.5f;

        float horizontalDistance =
            KnotsToWorldSpeed(averageSpeed) * deltaTime;

        float verticalDistance =
            horizontalDistance *
            Mathf.Tan(targetNoseUpDegrees * Mathf.Deg2Rad);

        float targetY = runwaySurfaceY + targetAltitudeAboveRunway;
        float remainingAltitude = targetY - GetRootColliderBottomHeight();

        if (verticalDistance >= remainingAltitude)
        {
            float slope = Mathf.Max(
                0.001f,
                Mathf.Tan(targetNoseUpDegrees * Mathf.Deg2Rad));

            horizontalDistance =
                Mathf.Max(0f, remainingAltitude / slope);

            verticalDistance = Mathf.Max(0f, remainingAltitude);
        }

        MoveAlongRunway(
            averageSpeed,
            deltaTime,
            true,
            verticalDistance,
            horizontalDistance);

        ApplyTakeoffOrientation(targetNoseUpDegrees);
        SetRootColliderBottomHeight(runwaySurfaceY + currentAltitudeAboveRunway + verticalDistance);
        UpdateAltitude();
        UpdateRunwayReservation();

        debugStatus =
            $"Climbing: {currentAltitudeAboveRunway:F1}/" +
            $"{targetAltitudeAboveRunway:F1} altitude units.";

        CheckTargetAltitude();
    }

    private void MoveAlongRunway(
        float averageSpeedKnots,
        float deltaTime,
        bool allowVerticalMovement,
        float verticalDistance = 0f,
        float? horizontalDistanceOverride = null)
    {
        float horizontalDistance = horizontalDistanceOverride ??
            KnotsToWorldSpeed(averageSpeedKnots) * deltaTime;

        Vector3 position = transform.position +
            takeoffDirection * horizontalDistance;

        if (allowVerticalMovement)
            position.y += verticalDistance;
        // Ground height is corrected from the root collider after orientation is applied.

        transform.position = position;
    }

    private void ApplyTakeoffOrientation(float noseUpDegrees)
    {
        Quaternion heading = Quaternion.LookRotation(
            takeoffDirection,
            Vector3.up);

        Quaternion pitch = Quaternion.Euler(-noseUpDegrees, 0f, 0f);

        transform.rotation =
            heading * pitch * Quaternion.Euler(modelRotationOffset);
    }

    private float KnotsToWorldSpeed(float knots)
    {
        return knots * worldUnitsPerSecondPerKnot;
    }

    private void UpdateAltitude()
    {
        currentAltitudeAboveRunway =
            Mathf.Max(0f, GetRootColliderBottomHeight() - runwaySurfaceY);
    }

    private void CheckTargetAltitude()
    {
        if (currentAltitudeAboveRunway >= targetAltitudeAboveRunway - 0.001f)
            CompleteTakeoff();
    }

    private void UpdateRunwayReservation()
    {
        if (runwayReservationReleased ||
            selectedRunway == null ||
            aircraftCollider == null ||
            departureController == null)
            return;

        Vector3 offset = transform.position - runwayCenter;
        offset.y = 0f;

        float distanceAlongRunway =
            Vector3.Dot(offset, takeoffDirection);

        Bounds bounds = aircraftCollider.bounds;

        float forwardExtent =
            Mathf.Abs(takeoffDirection.x) * bounds.extents.x +
            Mathf.Abs(takeoffDirection.z) * bounds.extents.z;

        float runwayEnd = runwayLength * 0.5f;
        float requiredDistance =
            runwayEnd + forwardExtent + runwayClearanceBuffer;

        if (distanceAlongRunway >= requiredDistance)
            ReleaseRunwayReservations();
    }

    private void ReleaseRunwayReservations()
    {
        if (runwayReservationReleased)
            return;

        if (trafficManager != null && departureController != null)
        {
            trafficManager.ReleaseRunwayLineUpReservation(departureController);
            trafficManager.ReleaseDepartureReservation(departureController);
        }

        runwayReservationReleased = true;
    }

    private void CompleteTakeoff()
    {
        if (currentState == TakeoffState.Completed)
            return;

        UpdateAltitude();
        currentState = TakeoffState.Completed;

        PaySightseeingCommissionOnce();
        ReleaseRunwayReservations();

        debugStatus = "Takeoff complete. Beginning sightseeing cruise.";

        BeginSightseeingCruise();
    }

    private void BeginSightseeingCruise()
    {
        if (gameTimeManager == null)
            gameTimeManager = FindAnyObjectByType<GameTimeManager>();

        if (gameTimeManager == null || landingController == null ||
            landingTaxiController == null)
        {
            LogError(
                $"{name}: Cannot start the return flight because GameTimeManager " +
                "or a sightseeing landing controller is missing. Aircraft remains parked in flight state.",
                this);
            return;
        }

        long now = GetAbsoluteGameSecond();
        returnLandingGameSecond = now + Mathf.Max(1, sightseeingFlightDurationMinutes) * 60L;
        // Start the orbit at the aircraft's exact current position and
        // with its tangent aligned to the takeoff direction. This avoids a
        // visible teleport when the climb transitions into cruise.
        cruiseAngleDegrees =
            Mathf.Atan2(takeoffDirection.z, takeoffDirection.x) *
            Mathf.Rad2Deg - 90f;

        float initialAngle = cruiseAngleDegrees * Mathf.Deg2Rad;
        Vector3 initialOrbitOffset = new Vector3(
            Mathf.Cos(initialAngle) * cruiseOrbitRadius,
            0f,
            Mathf.Sin(initialAngle) * cruiseOrbitRadius);

        cruiseCenter = transform.position - initialOrbitOffset;
        sightseeingCruiseActive = true;
        debugStatus = $"Sightseeing cruise. Return in {sightseeingFlightDurationMinutes} in-game minutes.";
    }

    private void UpdateSightseeingCruise()
    {
        if (!sightseeingCruiseActive || gameTimeManager == null)
            return;

        // GameTimeManager.SimulationDeltaTime follows GameTimeManager's time scale, so the
        // orbit stays smooth while still advancing in in-game time.
        cruiseAngleDegrees +=
            GameTimeManager.SimulationDeltaTime / 60f * cruiseOrbitDegreesPerGameMinute;

        float angle = cruiseAngleDegrees * Mathf.Deg2Rad;
        Vector3 orbitPosition = cruiseCenter + new Vector3(
            Mathf.Cos(angle) * cruiseOrbitRadius,
            0f,
            Mathf.Sin(angle) * cruiseOrbitRadius);
        orbitPosition.y = cruiseCenter.y;
        transform.position = orbitPosition;

        Vector3 tangent = new Vector3(-Mathf.Sin(angle), 0f, Mathf.Cos(angle));
        if (tangent.sqrMagnitude > 0.001f)
        {
            Quaternion target = Quaternion.LookRotation(tangent, Vector3.up) *
                                Quaternion.Euler(modelRotationOffset);
            transform.rotation = Quaternion.Slerp(
                transform.rotation, target, rotationRateDegreesPerSecond * GameTimeManager.SimulationDeltaTime);
        }
    }

    private void HandleGameTimeAdvanced(long previousSecond, long currentSecond)
    {
        if (!sightseeingCruiseActive || currentSecond < returnLandingGameSecond)
            return;

        sightseeingCruiseActive = false;
        if (landingTaxiController != null)
            landingTaxiController.ResetForReturnLanding();

        if (landingController == null || !landingController.BeginReturnLanding(currentSpeedKnots))
        {
            LogError(
                $"{name}: Could not initialize the return landing. The aircraft will remain in the cruise state.",
                this);
            sightseeingCruiseActive = true;
            returnLandingGameSecond = currentSecond + 60L;
        }
        else
        {
            returnLandingStarted = true;
            debugStatus = "Return flight complete. Beginning approach to the airport.";
        }
    }

    private long GetAbsoluteGameSecond()
    {
        return (gameTimeManager.CurrentDay - 1) * 86400L +
               gameTimeManager.GetGameTimeSeconds();
    }

    private void PaySightseeingCommissionOnce()
    {
        if (revenuePaid)
            return;

        // Set the guard first so this aircraft cannot pay twice.
        revenuePaid = true;

        if (passengersOnBoard <= 0)
        {
            commissionPaid = 0;

            
            return;
        }

        if (sightseeingEconomy == null)
        {
            LogError(
                $"{name}: SightseeingFlightEconomy is missing. " +
                "Commission was not paid.",
                this);
            return;
        }

        AircraftAirportFees airportFees =
            GetComponent<AircraftAirportFees>();

        if (airportFees == null)
        {
            LogError(
                $"{name}: AircraftAirportFees is missing. Commission was not paid.",
                this);
            return;
        }

        commissionPaid =
            sightseeingEconomy.CalculateAirportCommission(passengersOnBoard);

        if (commissionPaid <= 0)
            return;

        bool paid = airportFees.RecordCharge(
                commissionPaid,
                $"Sightseeing flight ({passengersOnBoard} passengers)",
                AirportFinancialCategory.SightseeingFlights);

        if (!paid)
        {
            commissionPaid = 0;

            LogWarning(
                $"{name}: Sightseeing commission payment failed.",
                this);
        }
    }

    public void ResetForNextFlight()
    {
        ReleaseRunwayReservations();
        selectedRunway = null;
        takeoffDirection = Vector3.zero;
        runwayCenter = Vector3.zero;
        runwayLength = 0f;
        runwaySurfaceY = 0f;
        rotationTriggerSpeedKnots = 0f;
        sightseeingCruiseActive = false;
        returnLandingStarted = false;
        returnLandingGameSecond = 0L;
        cruiseCenter = Vector3.zero;
        cruiseAngleDegrees = 0f;
        currentState = TakeoffState.WaitingForLineUp;
        currentSpeedKnots = 0f;
        currentNoseUpDegrees = 0f;
        currentAltitudeAboveRunway = 0f;
        passengersOnBoard = 0;
        commissionPaid = 0;
        revenuePaid = false;
        runwayReservationReleased = false;
        debugStatus = "Waiting for line-up";
    }

    private void OnDestroy()
    {
        ReleaseRunwayReservations();
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}