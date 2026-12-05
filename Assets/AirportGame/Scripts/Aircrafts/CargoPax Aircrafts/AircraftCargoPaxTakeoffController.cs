
using UnityEngine;

public class AircraftCargoPaxTakeoffController : MonoBehaviour
{
    public static event System.Action<AircraftFlightIdentity> ContractFlightDepartureCompleted;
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
    [SerializeField] private AircraftCargoPaxDepartureTaxiController departureController;
    [SerializeField] private AircraftRunwayTrafficManager trafficManager;
    [SerializeField] private GameTimeManager gameTimeManager;
    [SerializeField] private GridManager gridManager;
    [SerializeField] private AircraftStatus aircraftStatus;

    [Tooltip("BoxCollider enclosing the aircraft.")]
    [SerializeField] private BoxCollider aircraftCollider;

    [Header("Takeoff Speed")]
    [Tooltip("Target takeoff speed in knots.")]
    [Min(1f)]
    [SerializeField] private float takeoffSpeedKnots = 90f;

    [Tooltip("Acceleration along the runway before rotation, in knots per second.")]
    [Min(0.1f)]
    [SerializeField] private float groundAccelerationKnotsPerSecond = 20f;

    [Tooltip("Acceleration during rotation and climb, in knots per second.")]
    [Min(0.1f)]
    [SerializeField] private float airborneAccelerationKnotsPerSecond = 3f;

    [Header("Rotation")]
    [Tooltip("Rotation begins at this fraction of takeoff speed.")]
    [Range(0.1f, 1f)]
    [SerializeField] private float rotationStartSpeedFraction = 0.8f;

    [Tooltip("Rate at which the aircraft's nose rotates upward.")]
    [Min(0.1f)]
    [SerializeField] private float rotationRateDegreesPerSecond = 3f;

    [Tooltip("Final nose-up attitude.")]
    [Range(1f, 45f)]
    [SerializeField] private float targetNoseUpDegrees = 15f;

    [Tooltip("The aircraft starts gaining altitude gradually after reaching this nose-up angle.")]
    [Range(1f, 24f)]
    [SerializeField] private float liftoffStartNoseUpDegrees = 2f;

    [Tooltip("Use this if the aircraft model's nose isn't its local +Z axis.")]
    [SerializeField] private Vector3 modelRotationOffset;

    [Header("Climb")]
    [Tooltip("Target altitude above the runway surface, in Unity world units.")]
    [Min(1f)]
    [SerializeField] private float targetAltitudeAboveRunway = 60f;

    [Header("Runway Clearance")]
    [Tooltip("Extra distance beyond the runway end before releasing reservations.")]
    [Min(0f)]
    [SerializeField] private float runwayClearanceBuffer = 1f;

    [Header("Runtime Status")]
    [SerializeField]
    private TakeoffState currentState =
        TakeoffState.WaitingForLineUp;

    [SerializeField] private float currentSpeedKnots;
    [SerializeField] private float currentNoseUpDegrees;
    [SerializeField] private float rotationTriggerSpeedKnots;
    [SerializeField] private float currentAltitudeAboveRunway;
    [SerializeField] private bool runwayReservationReleased;
    [SerializeField] private string debugStatus = "Waiting for line-up";

    private BoxCollider rootBoxCollider;
    private AircraftRunway selectedRunway;
    private Vector3 takeoffDirection;
    private Vector3 runwayCenter;
    private float runwayLength;
    private float runwaySurfaceY;

    public TakeoffState CurrentState => currentState;

    public bool IsTakingOff =>
        currentState == TakeoffState.TakeoffRoll ||
        currentState == TakeoffState.Rotating ||
        currentState == TakeoffState.Climbing;

    public bool IsCompleted => currentState == TakeoffState.Completed;

    private void Awake()
    {
        ResolveReferences();
    }


    private void SetOperationalState(TakeoffState newState)
    {
        if (currentState == newState)
            return;

        currentState = newState;

        AircraftFlightIdentity identity =
            GetComponent<AircraftFlightIdentity>();

        if (identity != null)
            identity.NotifyAircraftChanged();
    }

    private void Update()
    {
        if (currentState == TakeoffState.Completed)
            return;

        if (currentState == TakeoffState.WaitingForLineUp)
        {
            ResolveReferences();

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

        PublishCurrentSpeed();
    }

    private void ResolveReferences()
    {
        if (rootBoxCollider == null)
            rootBoxCollider = GetComponent<BoxCollider>();

        if (departureController == null)
            departureController =
                GetComponent<AircraftCargoPaxDepartureTaxiController>();

        if (trafficManager == null)
            trafficManager =
                FindAnyObjectByType<AircraftRunwayTrafficManager>();

        if (gameTimeManager == null)
            gameTimeManager =
                FindAnyObjectByType<GameTimeManager>();

        if (gridManager == null)
            gridManager =
                FindAnyObjectByType<GridManager>();

        if (aircraftStatus == null)
            aircraftStatus = GetComponent<AircraftStatus>();

        if (rootBoxCollider == null)
            rootBoxCollider = GetComponent<BoxCollider>();

        if (aircraftCollider == null)
            aircraftCollider =
                GetComponentInChildren<BoxCollider>(true);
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
            gridManager == null)
        {
            debugStatus =
                "Cannot take off: a required controller is missing.";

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
            debugStatus =
                "Cannot take off: selected runway geometry is unavailable.";

            LogError($"{name}: {debugStatus}", this);
            return false;
        }

        if (rootBoxCollider == null)
        {
            debugStatus = "Cannot take off: root BoxCollider is missing.";
            LogError($"{name}: {debugStatus}", this);
            return false;
        }

        if (aircraftCollider == null)
        {
            debugStatus =
                "Cannot take off: aircraft-sized BoxCollider is missing.";

            LogError($"{name}: {debugStatus}", this);
            return false;
        }

        takeoffDirection = departureController.TakeoffDirection;
        takeoffDirection.y = 0f;

        if (takeoffDirection.sqrMagnitude < 0.0001f)
        {
            debugStatus = "Cannot take off: takeoff direction is invalid.";

            LogError($"{name}: {debugStatus}", this);
            return false;
        }

        takeoffDirection.Normalize();

        currentSpeedKnots = 0f;
        currentNoseUpDegrees = 0f;

        PublishCurrentSpeed();

        rotationTriggerSpeedKnots =
            takeoffSpeedKnots * rotationStartSpeedFraction;

        currentAltitudeAboveRunway = 0f;

        runwayReservationReleased = false;

        ApplyTakeoffOrientation(0f);
        SetRootColliderBottomHeight(runwaySurfaceY);

        AircraftStatus groundHeightStatus = GetComponent<AircraftStatus>();
        if (groundHeightStatus != null)
            groundHeightStatus.ReleaseGroundHeightLock();

        SetOperationalState(TakeoffState.TakeoffRoll);
        debugStatus =
            $"Accelerating on runway. Rotation begins at " +
            $"{rotationTriggerSpeedKnots:F1} knots.";


        return true;
    }

    private void UpdateTakeoffRoll(float deltaTime)
    {
        float previousSpeed = currentSpeedKnots;

        currentSpeedKnots = Mathf.MoveTowards(
            currentSpeedKnots,
            rotationTriggerSpeedKnots,
            groundAccelerationKnotsPerSecond * deltaTime
        );

        float averageSpeed =
            (previousSpeed + currentSpeedKnots) * 0.5f;

        MoveAlongRunway(averageSpeed, deltaTime, false);

        ApplyTakeoffOrientation(0f);
        SetRootColliderBottomHeight(runwaySurfaceY);
        UpdateRunwayReservation();

        debugStatus =
            $"Takeoff roll: {currentSpeedKnots:F1} knots. " +
            $"Rotation begins at {rotationTriggerSpeedKnots:F1} knots.";

        if (currentSpeedKnots >= rotationTriggerSpeedKnots - 0.001f)
        {
            currentSpeedKnots = rotationTriggerSpeedKnots;
            SetOperationalState(TakeoffState.Rotating);
            debugStatus =
                $"Rotation started at {currentSpeedKnots:F1} knots.";

        }
    }

    private void UpdateRotationAndLiftoff(float deltaTime)
    {
        float previousSpeed = currentSpeedKnots;

        currentSpeedKnots = Mathf.MoveTowards(
            currentSpeedKnots,
            takeoffSpeedKnots,
            airborneAccelerationKnotsPerSecond * deltaTime
        );

        float averageSpeed =
            (previousSpeed + currentSpeedKnots) * 0.5f;

        currentNoseUpDegrees = Mathf.MoveTowards(
            currentNoseUpDegrees,
            targetNoseUpDegrees,
            rotationRateDegreesPerSecond * deltaTime
        );

        float horizontalDistance =
            AircraftStatus.KnotsToWorldSpeed(averageSpeed) * deltaTime;

        float verticalDistance = 0f;

        if (currentNoseUpDegrees > liftoffStartNoseUpDegrees)
        {
            float liftoffProgress = Mathf.InverseLerp(
                liftoffStartNoseUpDegrees,
                targetNoseUpDegrees,
                currentNoseUpDegrees
            );

            liftoffProgress = Mathf.SmoothStep(
                0f,
                1f,
                liftoffProgress
            );

            float climbSlope = Mathf.Tan(
                currentNoseUpDegrees * Mathf.Deg2Rad
            );

            verticalDistance =
                horizontalDistance *
                climbSlope *
                liftoffProgress;
        }

        MoveAlongRunway(
            averageSpeed,
            deltaTime,
            true,
            verticalDistance
        );

        ApplyTakeoffOrientation(currentNoseUpDegrees);
        SetRootColliderBottomHeight(runwaySurfaceY + currentAltitudeAboveRunway + verticalDistance);
        UpdateAltitude();
        UpdateRunwayReservation();

        debugStatus =
            $"Rotating: {currentNoseUpDegrees:F1} degrees nose-up, " +
            $"{currentSpeedKnots:F1} knots.";

        if (currentNoseUpDegrees >= targetNoseUpDegrees - 0.001f)
        {
            currentNoseUpDegrees = targetNoseUpDegrees;
            ApplyTakeoffOrientation(currentNoseUpDegrees);
            SetRootColliderBottomHeight(runwaySurfaceY + currentAltitudeAboveRunway);

            SetOperationalState(TakeoffState.Climbing);
            debugStatus =
                $"Climbing at {targetNoseUpDegrees:F1} degrees nose-up.";

        }

        CheckTargetAltitude();
    }

    private void UpdateClimb(float deltaTime)
    {
        float previousSpeed = currentSpeedKnots;

        currentSpeedKnots = Mathf.MoveTowards(
            currentSpeedKnots,
            takeoffSpeedKnots,
            airborneAccelerationKnotsPerSecond * deltaTime
        );

        float averageSpeed =
            (previousSpeed + currentSpeedKnots) * 0.5f;

        float horizontalDistance =
            AircraftStatus.KnotsToWorldSpeed(averageSpeed) * deltaTime;

        float verticalDistance =
            horizontalDistance *
            Mathf.Tan(targetNoseUpDegrees * Mathf.Deg2Rad);

        float targetY =
            runwaySurfaceY + targetAltitudeAboveRunway;

        float remainingAltitude =
            targetY - GetRootColliderBottomHeight();

        if (verticalDistance >= remainingAltitude)
        {
            float climbSlope = Mathf.Max(
                0.001f,
                Mathf.Tan(targetNoseUpDegrees * Mathf.Deg2Rad)
            );

            horizontalDistance =
                Mathf.Max(0f, remainingAltitude / climbSlope);

            verticalDistance = Mathf.Max(0f, remainingAltitude);
        }

        MoveAlongRunway(
            averageSpeed,
            deltaTime,
            true,
            verticalDistance,
            horizontalDistance
        );

        ApplyTakeoffOrientation(targetNoseUpDegrees);
        SetRootColliderBottomHeight(runwaySurfaceY + currentAltitudeAboveRunway + verticalDistance);
        UpdateAltitude();
        UpdateRunwayReservation();

        debugStatus =
            $"Climbing: {currentSpeedKnots:F1} knots, " +
            $"{currentAltitudeAboveRunway:F1}/" +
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
        float horizontalDistance =
            horizontalDistanceOverride ??
            AircraftStatus.KnotsToWorldSpeed(averageSpeedKnots) * deltaTime;

        Vector3 position =
            transform.position +
            takeoffDirection * horizontalDistance;

        if (allowVerticalMovement)
            position.y += verticalDistance;
        // Ground height is corrected from the root collider after orientation is applied.

        transform.position = position;
    }

    private void ApplyTakeoffOrientation(float noseUpDegrees)
    {
        Quaternion headingRotation =
            Quaternion.LookRotation(takeoffDirection, Vector3.up);

        Quaternion pitchRotation =
            Quaternion.Euler(-noseUpDegrees, 0f, 0f);

        transform.rotation =
            headingRotation *
            pitchRotation *
            Quaternion.Euler(modelRotationOffset);
    }

    private void PublishCurrentSpeed()
    {
        if (aircraftStatus != null)
            aircraftStatus.SetCurrentSpeedKnots(currentSpeedKnots);
    }

    private void UpdateAltitude()
    {
        currentAltitudeAboveRunway =
            Mathf.Max(0f, GetRootColliderBottomHeight() - runwaySurfaceY);
    }

    private void CheckTargetAltitude()
    {
        if (currentAltitudeAboveRunway >=
            targetAltitudeAboveRunway - 0.001f)
        {
            CompleteTakeoff();
        }
    }

    private void UpdateRunwayReservation()
    {
        if (runwayReservationReleased ||
            selectedRunway == null ||
            aircraftCollider == null ||
            departureController == null)
        {
            return;
        }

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
            runwayEnd +
            forwardExtent +
            runwayClearanceBuffer;

        if (distanceAlongRunway < requiredDistance)
            return;

        ReleaseRunwayReservations();

    }

    private void ReleaseRunwayReservations()
    {
        if (runwayReservationReleased)
            return;

        if (trafficManager != null &&
            departureController != null)
        {
            trafficManager.ReleaseRunwayLineUpReservation(
                departureController
            );

            trafficManager.ReleaseDepartureReservation(
                departureController
            );
        }

        runwayReservationReleased = true;
    }

    private void CompleteTakeoff()
    {
        if (currentState == TakeoffState.Completed)
            return;

        UpdateAltitude();

        SetOperationalState(TakeoffState.Completed);
        PublishCurrentSpeed();

        ReleaseRunwayReservations();

        debugStatus = "Target altitude reached. Aircraft despawning.";


        PassengerFlightRevenue passengerRevenue =
            GetComponent<PassengerFlightRevenue>();

        if (passengerRevenue != null)
            passengerRevenue.RecordSuccessfulDeparture();

        AircraftFlightIdentity flightIdentity =
            GetComponent<AircraftFlightIdentity>();

        if (flightIdentity != null && flightIdentity.IsInitialized &&
            !string.IsNullOrWhiteSpace(flightIdentity.Definition != null ? flightIdentity.Definition.ContractId : null))
        {
            ContractFlightDepartureCompleted?.Invoke(flightIdentity);
        }

        if (FlightOperationsBoardUI.Instance != null)
        {
            FlightOperationsBoardUI.Instance.MarkDeparted(flightIdentity);
        }

        FlightScheduleBoardPanel.RecordDeparture(
            GetComponent<AircraftFlightIdentity>());

        if (flightIdentity != null && flightIdentity.IsInitialized)
        {
            IncomingCommercialCargoCollectionSpawner.QueueOutgoingCargoAndPassengerBaggageRecoveryForFlight(
                flightIdentity.OperationId);
        }

        Destroy(gameObject);
    }

    private void OnDestroy()
    {
        if (runwayReservationReleased)
            return;

        ReleaseRunwayReservations();
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}
