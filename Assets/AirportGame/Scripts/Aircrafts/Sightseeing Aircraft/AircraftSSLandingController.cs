using UnityEngine;

/// <summary>
/// Sightseeing aircraft landing controller.
/// Uses the airport's existing runway, weather and runway-traffic systems.
/// Does not depend on hobby-aircraft parking.
/// </summary>
[DisallowMultipleComponent]
public class AircraftSSLandingController : MonoBehaviour
{
    private BoxCollider rootBoxCollider;
    private float movementStepDeltaTime;

    private void Awake()
    {
        rootBoxCollider = GetComponent<BoxCollider>();
    }

    private float GetColliderBottomOffset()
    {
        if (rootBoxCollider == null || !rootBoxCollider.enabled)
            return 0f;

        // Calculate the lowest world-space point of the root BoxCollider
        // from its local box and transformed axes. Avoid Collider.bounds,
        // which asks Unity to build a world AABB.
        Vector3 worldCenter = transform.TransformPoint(rootBoxCollider.center);
        Vector3 halfSize = rootBoxCollider.size * 0.5f;
        Vector3 halfAxisX = transform.TransformVector(Vector3.right * halfSize.x);
        Vector3 halfAxisY = transform.TransformVector(Vector3.up * halfSize.y);
        Vector3 halfAxisZ = transform.TransformVector(Vector3.forward * halfSize.z);

        float bottomY = worldCenter.y -
            Mathf.Abs(halfAxisX.y) -
            Mathf.Abs(halfAxisY.y) -
            Mathf.Abs(halfAxisZ.y);

        return bottomY - transform.position.y;
    }

    private void SetColliderBottomHeight(float targetBottomY)
    {
        if (float.IsNaN(targetBottomY) || float.IsInfinity(targetBottomY))
            return;

        Vector3 position = transform.position;
        float currentBottomY = position.y + GetColliderBottomOffset();
        if (float.IsNaN(currentBottomY) || float.IsInfinity(currentBottomY))
            return;

        position.y += targetBottomY - currentBottomY;
        if (float.IsNaN(position.y) || float.IsInfinity(position.y))
            return;

        transform.position = position;
    }

    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;

    private enum LandingState
    {
        Initializing,
        Aligning,
        FinalApproach,
        Flare,
        Rollout,
        LandingComplete,
        GoAround,
        Failed
    }

    [Header("References")]
    [SerializeField] private GridManager gridManager;
    [SerializeField] private Weather weather;

    [Header("Approach")]
    [Min(1f)]
    [SerializeField] private float approachDistance = 60f;
    [Range(1f, 6f)]
    [SerializeField] private float glideAngleDegrees = 3f;
    [SerializeField] private float touchdownOffset = 7f;

    [Header("Speeds")]
    [Min(1f)]
    [SerializeField] private float approachSpeedKnots = 90f;
    [Min(1f)]
    [SerializeField] private float touchdownSpeedKnots = 70f;
    [Min(1f)]
    [SerializeField] private float rolloutTargetSpeedKnots = 15f;
    private float worldUnitsPerSecondPerKnot =>
        AircraftStatus.WorldUnitsPerSecondPerKnot;
    [Min(0.1f)]
    [SerializeField] private float speedChangeRate = 3f;
    [Min(0.1f)]
    [SerializeField] private float rolloutDeceleration = 1f;

    [Header("Flare")]
    [Min(0.1f)]
    [SerializeField] private float flareHeight = 1.5f;
    [Range(0f, 10f)]
    [SerializeField] private float noseRaiseDegrees = 7f;
    [Min(0.1f)]
    [SerializeField] private float noseLoweringDuration = 1.5f;

    [Header("Crosswind")]
    [Min(0f)]
    [SerializeField] private float maximumSidewindComponentKnots = 15f;
    [Range(1f, 45f)]
    [SerializeField] private float goAroundNoseUpDegrees = 13f;
    [Min(1f)]
    [SerializeField] private float goAroundAltitudeAboveRunway = 30f;

    [Header("Steering")]
    [Min(0.1f)]
    [SerializeField] private float rotationSpeed = 2f;
    [SerializeField] private Vector3 modelRotationOffset;

    [Header("Debug")]

    public string debugLandingState = "Initializing";
    public string debugSelectedRunway = "None";
    public string debugLandingHeading = "None";
    public string debugStatus = "Waiting for initialization";
    public float debugHeadwindComponentKnots;
    public float debugSidewindComponentKnots;
    public float debugCurrentSpeedKnots;
    public float debugDistanceToThreshold;
    public float debugGoAroundTargetAltitude;

    public bool IsLandingComplete =>
        state == LandingState.LandingComplete;

    public bool IsGoingAround =>
        state == LandingState.GoAround;

    public AircraftRunway SelectedRunway => selectedRunway;
    public Vector3 LandingDirection => runwayDirection;

    public bool IsLandingTrafficActive =>
        selectedRunway != null &&
        (state == LandingState.Aligning ||
         state == LandingState.FinalApproach ||
         state == LandingState.Flare ||
         state == LandingState.Rollout ||
         state == LandingState.GoAround);

    private LandingState state = LandingState.Initializing;
    private AircraftRunway selectedRunway;
    private AircraftRunwayTrafficManager trafficManager;

    private Vector3 runwayDirection;
    private Vector3 touchdownPoint;
    private Vector3 alignmentPoint;

    private float runwaySurfaceY;
    private float currentSpeed;
    private Vector3 rolloutStartPosition;
    private float rolloutStartSpeed;
    private float rolloutIntegratedTime;
    private float rolloutElapsed;
    private bool flareDecisionMade;

    private void Start()
    {
        InitializeLanding(approachSpeedKnots);
    }

    public bool BeginReturnLanding(float incomingSpeedKnots)
    {
        if (state != LandingState.LandingComplete && state != LandingState.Failed)
            return false;

        if (trafficManager != null)
            trafficManager.UnregisterLandingTraffic(this);

        incomingSpeedKnots = Mathf.Max(1f, incomingSpeedKnots);

        AircraftStatus aircraftStatus = GetComponent<AircraftStatus>();
        if (aircraftStatus != null)
            aircraftStatus.ResetForReturnFlight(incomingSpeedKnots);

        selectedRunway = null;
        runwayDirection = Vector3.zero;
        touchdownPoint = Vector3.zero;
        alignmentPoint = Vector3.zero;
        flareDecisionMade = false;
        rolloutElapsed = 0f;
        return InitializeLanding(incomingSpeedKnots);
    }

    private bool InitializeLanding(float startingSpeedKnots)
    {
        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (weather == null)
            weather = FindAnyObjectByType<Weather>();

        if (gridManager == null || weather == null)
        {
            Fail("GridManager or Weather is missing.");
            return false;
        }

        if (!SelectLandingRunway())
        {
            Fail("No usable runway with AircraftRunway was found.");
            return false;
        }

        currentSpeed = KnotsToWorldSpeed(Mathf.Max(1f, startingSpeedKnots));
        rolloutElapsed = 0f;
        flareDecisionMade = false;
        state = LandingState.Aligning;

        debugStatus = "Flying toward the runway approach alignment point.";
        return true;
    }

    private void Update()
    {
        float remainingSimulationTime =
            GameTimeManager.SimulationDeltaTime;

        const float maximumSubstep = 0.25f;
        const int maximumSubstepsPerFrame = 512;
        int substeps = 0;

        while (remainingSimulationTime > 0.0001f &&
               substeps < maximumSubstepsPerFrame)
        {
            if (state != LandingState.Aligning &&
                state != LandingState.FinalApproach &&
                state != LandingState.Flare &&
                state != LandingState.Rollout &&
                state != LandingState.GoAround)
                break;

            movementStepDeltaTime =
                Mathf.Min(remainingSimulationTime, maximumSubstep);

            switch (state)
            {
                case LandingState.Aligning:
                    UpdateAlignment();
                    break;

                case LandingState.FinalApproach:
                    UpdateFinalApproach();
                    break;

                case LandingState.Flare:
                    UpdateFlare();
                    break;

                case LandingState.Rollout:
                    UpdateRollout();
                    break;

                case LandingState.GoAround:
                    UpdateGoAround();
                    break;
            }

            remainingSimulationTime -= movementStepDeltaTime;
            substeps++;
        }

        AircraftStatus status = GetComponent<AircraftStatus>();

        if (status != null)
        {
            var taxiController = GetComponent<AircraftSSLandingTaxiController>();

            bool landingOwnsSpeed =
                IsLandingTrafficActive &&
                (taxiController == null || !taxiController.IsTaxiing);

            if (landingOwnsSpeed)
            {
                status.SetCurrentSpeedKnots(
                    AircraftStatus.WorldSpeedToKnots(currentSpeed)
                );
            }

            if (IsLandingComplete)
                status.MarkLandingComplete(runwaySurfaceY);
        }

        if (trafficManager == null)
            trafficManager = FindAnyObjectByType<AircraftRunwayTrafficManager>();

        if (trafficManager != null)
        {
            if (selectedRunway != null)
                trafficManager.UpdateLandingTraffic(this, selectedRunway, IsLandingTrafficActive);
            else
                trafficManager.UnregisterLandingTraffic(this);
        }

        UpdateDebugInformation();
    }

    private bool SelectLandingRunway()
    {
        AircraftRunway[] runways =
            FindObjectsByType<AircraftRunway>();

        if (runways.Length == 0)
            return false;

        trafficManager =
            FindAnyObjectByType<AircraftRunwayTrafficManager>();

        Vector3 windFrom = weather.WindFromDirection;
        windFrom.y = 0f;

        if (windFrom.sqrMagnitude < 0.0001f)
            windFrom = Vector3.forward;

        windFrom.Normalize();

        int bestTraffic = int.MaxValue;
        float bestHeadwind = -1f;
        float bestDistance = float.MaxValue;
        bool bestCrosswindOkay = false;

        foreach (AircraftRunway candidate in runways)
        {
            if (candidate == null ||
                !candidate.TryGetGeometry(
                    gridManager,
                    out Vector3 center,
                    out Vector3 axis,
                    out float length,
                    out float surfaceY))
            {
                continue;
            }

            axis.y = 0f;
            if (axis.sqrMagnitude < 0.0001f)
                continue;

            axis.Normalize();

            Vector3 direction =
                Vector3.Dot(axis, windFrom) >= 0f ? axis : -axis;

            float headwind =
                weather.windSpeedKnots *
                Mathf.Max(0f, Vector3.Dot(direction, windFrom));

            float crosswind = CalculateSidewindComponentKnots(direction);
            bool crosswindOkay =
                crosswind <= maximumSidewindComponentKnots + 0.001f;

            int traffic = trafficManager != null
                ? trafficManager.GetLandingTrafficCount(candidate, this)
                : 0;

            Vector3 touchdown = center - direction * (length * 0.5f) + direction * touchdownOffset;

            float tangent = Mathf.Tan(glideAngleDegrees * Mathf.Deg2Rad);
            float effectiveDistance = Mathf.Max(
                approachDistance,
                flareHeight / Mathf.Max(tangent, 0.001f) + 5f);

            Vector3 alignment =
                touchdown - direction * effectiveDistance;
            alignment.y = surfaceY + tangent * effectiveDistance + GetColliderBottomOffset();

            float distance = Vector3.Distance(transform.position, alignment);

            bool choose = selectedRunway == null;

            if (!choose)
            {
                if (crosswindOkay != bestCrosswindOkay)
                    choose = crosswindOkay;
                else if (traffic != bestTraffic)
                    choose = traffic < bestTraffic;
                else if (headwind > bestHeadwind + 0.01f)
                    choose = true;
                else if (Mathf.Abs(headwind - bestHeadwind) <= 0.01f &&
                         distance < bestDistance)
                    choose = true;
            }

            if (!choose)
                continue;

            selectedRunway = candidate;
            runwayDirection = direction;
            touchdownPoint = touchdown;
            alignmentPoint = alignment;
            runwaySurfaceY = surfaceY;

            bestTraffic = traffic;
            bestHeadwind = headwind;
            bestDistance = distance;
            bestCrosswindOkay = crosswindOkay;

            debugHeadwindComponentKnots = headwind;
            debugSidewindComponentKnots = crosswind;
        }

        if (selectedRunway == null)
            return false;

        debugSelectedRunway = selectedRunway.gameObject.name;
        debugLandingHeading = HeadingName(runwayDirection);

        debugStatus =
            $"Selected runway {debugSelectedRunway}; " +
            $"landing traffic {bestTraffic}; " +
            $"headwind {debugHeadwindComponentKnots:F1} knots.";

        
        return true;
    }

    private void UpdateAlignment()
    {
        Vector3 movement = alignmentPoint - transform.position;

        if (movement.magnitude <= 0.05f)
        {
            transform.position = alignmentPoint;
            currentSpeed = KnotsToWorldSpeed(approachSpeedKnots);
            state = LandingState.FinalApproach;
            debugStatus = "Aligned with runway. Starting final approach.";
            return;
        }

        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            KnotsToWorldSpeed(approachSpeedKnots),
            speedChangeRate * movementStepDeltaTime);

        FaceMovementDirection(movement);
        transform.position = Vector3.MoveTowards(
            transform.position,
            alignmentPoint,
            currentSpeed * movementStepDeltaTime);
    }

    private void UpdateFinalApproach()
    {
        float remaining = GetDistanceToThreshold();
        float flareDistance = FlareDistance();

        if (remaining <= flareDistance)
        {
            DecideFlareOrGoAround();
            return;
        }

        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            KnotsToWorldSpeed(approachSpeedKnots),
            speedChangeRate * movementStepDeltaTime);

        float step = Mathf.Min(
            currentSpeed * movementStepDeltaTime,
            remaining - flareDistance);

        transform.position += runwayDirection * step;

        remaining = Mathf.Max(0f, GetDistanceToThreshold());

        SetFlightOrientation(glideAngleDegrees, 0f);
        SetColliderBottomHeight(
            runwaySurfaceY +
            Mathf.Tan(glideAngleDegrees * Mathf.Deg2Rad) * remaining);

        if (remaining <= flareDistance + 0.001f)
            DecideFlareOrGoAround();
    }

    private void DecideFlareOrGoAround()
    {
        if (flareDecisionMade)
            return;

        flareDecisionMade = true;
        debugSidewindComponentKnots =
            CalculateSidewindComponentKnots(runwayDirection);

        if (debugSidewindComponentKnots > maximumSidewindComponentKnots)
        {
            state = LandingState.GoAround;
            debugStatus = "Crosswind exceeds limit. Performing go-around.";

            LogWarning(
                $"SIGHTSEEING GO-AROUND | Crosswind " +
                $"{debugSidewindComponentKnots:F1} knots exceeds " +
                $"{maximumSidewindComponentKnots:F1} knots.",
                this);

            return;
        }

        state = LandingState.Flare;
        debugStatus = "Crosswind within limit. Flare initiated.";
    }

    private void UpdateFlare()
    {
        float remaining = Mathf.Max(0f, GetDistanceToThreshold());

        if (remaining <= 0.001f)
        {
            TouchDown();
            return;
        }

        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            KnotsToWorldSpeed(touchdownSpeedKnots),
            speedChangeRate * movementStepDeltaTime);

        transform.position += runwayDirection *
            Mathf.Min(currentSpeed * movementStepDeltaTime, remaining);

        remaining = Mathf.Max(0f, GetDistanceToThreshold());

        float progress = Mathf.Clamp01(1f - remaining / FlareDistance());
        float smooth = Mathf.SmoothStep(0f, 1f, progress);

        SetFlightOrientation(
            glideAngleDegrees * (1f - smooth),
            noseRaiseDegrees * smooth);
        SetColliderBottomHeight(
            runwaySurfaceY + flareHeight * (1f - smooth));

        if (remaining <= 0.001f)
            TouchDown();
    }

    private void TouchDown()
    {
        transform.position = touchdownPoint;
        currentSpeed = KnotsToWorldSpeed(touchdownSpeedKnots);
        rolloutElapsed = 0f;
        rolloutStartPosition = transform.position;
        rolloutStartSpeed = currentSpeed;
        rolloutIntegratedTime = 0f;
        float runwayRemainingAtTouchdown = -1f;
        float diagnosticRunwayLength = -1f;
        if (selectedRunway != null &&
            selectedRunway.TryGetGeometry(
                gridManager,
                out Vector3 diagnosticRunwayCenter,
                out Vector3 diagnosticRunwayAxis,
                out diagnosticRunwayLength,
                out float diagnosticRunwaySurfaceY))
        {
            Vector3 touchdownRunwayEnd =
                diagnosticRunwayCenter + runwayDirection * (diagnosticRunwayLength * 0.5f);
            runwayRemainingAtTouchdown = Vector3.Dot(
                touchdownRunwayEnd - rolloutStartPosition,
                runwayDirection);
        }
        Log(
            $"SIGHTSEEING ROLLOUT START | Aircraft: {name} | " +
            $"Runway: {debugSelectedRunway} | Speed: {AircraftStatus.WorldSpeedToKnots(currentSpeed):F1} knots | " +
            $"Runway remaining: {runwayRemainingAtTouchdown:F2} | Runway length: {diagnosticRunwayLength:F2}",
            this);

        SetFlightOrientation(0f, noseRaiseDegrees);
        SetColliderBottomHeight(runwaySurfaceY);
        AircraftStatus groundHeightStatus = GetComponent<AircraftStatus>();
        if (groundHeightStatus != null)
            groundHeightStatus.LockGroundHeight(runwaySurfaceY);
        rolloutStartPosition = transform.position;
        state = LandingState.Rollout;
        debugStatus = "Touchdown. Decelerating on runway.";

            }

    private void UpdateRollout()
    {
        float targetSpeed = KnotsToWorldSpeed(rolloutTargetSpeedKnots);

        // Integrate only until taxi speed is reached. A large simulation
        // delta must not move the aircraft for unused time after rollout.
        float rolloutDeltaTime = movementStepDeltaTime;
        float timeToTargetSpeed =
            Mathf.Max(0f, currentSpeed - targetSpeed) /
            rolloutDeceleration;
        float movementTime =
            Mathf.Min(rolloutDeltaTime, timeToTargetSpeed);

        float previousSpeed = currentSpeed;
        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            targetSpeed,
            rolloutDeceleration * movementTime);

        float averageSpeed = (previousSpeed + currentSpeed) * 0.5f;
        transform.position += runwayDirection * averageSpeed * movementTime;

        rolloutElapsed += movementTime;
        rolloutIntegratedTime += movementTime;

        float lowering = Mathf.Clamp01(
            rolloutElapsed / noseLoweringDuration);

        SetFlightOrientation(
            0f, noseRaiseDegrees * (1f - lowering));
        SetColliderBottomHeight(runwaySurfaceY);

        if (currentSpeed > targetSpeed + 0.001f)
            return;

        currentSpeed = targetSpeed;
        float runwayRemainingAtCompletion = -1f;
        float diagnosticRunwayLengthAtCompletion = -1f;
        if (selectedRunway != null &&
            selectedRunway.TryGetGeometry(
                gridManager,
                out Vector3 diagnosticRunwayCenterAtCompletion,
                out Vector3 diagnosticRunwayAxisAtCompletion,
                out diagnosticRunwayLengthAtCompletion,
                out float diagnosticRunwaySurfaceYAtCompletion))
        {
            Vector3 rolloutRunwayEnd =
                diagnosticRunwayCenterAtCompletion + runwayDirection * (diagnosticRunwayLengthAtCompletion * 0.5f);
            runwayRemainingAtCompletion = Vector3.Dot(
                rolloutRunwayEnd - transform.position,
                runwayDirection);
        }
        float rolloutDistance = Vector3.Dot(
            transform.position - rolloutStartPosition,
            runwayDirection);
        Log(
            $"SIGHTSEEING ROLLOUT COMPLETE | Aircraft: {name} | " +
            $"Runway: {debugSelectedRunway} | Start speed: {AircraftStatus.WorldSpeedToKnots(rolloutStartSpeed):F1} knots | " +
            $"Target speed: {rolloutTargetSpeedKnots:F1} knots | Distance: {rolloutDistance:F2} | " +
            $"Integrated time: {rolloutIntegratedTime:F2}s | Frame delta: {rolloutDeltaTime:F2}s | " +
            $"Runway remaining: {runwayRemainingAtCompletion:F2} | Runway length: {diagnosticRunwayLengthAtCompletion:F2}",
            this);


        // Publish the final rollout speed before handing control to taxi.
        AircraftStatus status = GetComponent<AircraftStatus>();
        if (status != null)
        {
            status.SetCurrentSpeedKnots(
                AircraftStatus.WorldSpeedToKnots(currentSpeed)
            );
        }

        state = LandingState.LandingComplete;
        debugStatus =
            "Landing complete. Waiting for taxi to sightseeing parking.";

        AircraftFlightIdentity identity =
            GetComponent<AircraftFlightIdentity>();

            }

    private void UpdateGoAround()
    {
        float targetY = runwaySurfaceY +
            Mathf.Max(goAroundAltitudeAboveRunway, flareHeight + 1f);

        float remainingAltitude = targetY - transform.position.y;

        if (remainingAltitude <= 0.001f)
        {
            state = LandingState.Failed;
            debugStatus = "Go-around altitude reached. Aircraft despawning.";
            Destroy(gameObject);
            return;
        }

        float climbAngle = Mathf.Clamp(goAroundNoseUpDegrees, 1f, 45f);
        float tangent = Mathf.Tan(climbAngle * Mathf.Deg2Rad);
        float horizontalStep = currentSpeed * movementStepDeltaTime;
        float verticalStep = horizontalStep * tangent;

        if (verticalStep >= remainingAltitude)
        {
            horizontalStep = remainingAltitude / tangent;
            Vector3 finalPosition =
                transform.position + runwayDirection * horizontalStep;
            finalPosition.y = targetY;
            transform.position = finalPosition;
            state = LandingState.Failed;
            Destroy(gameObject);
            return;
        }

        Vector3 position =
            transform.position + runwayDirection * horizontalStep;
        position.y += verticalStep;
        transform.position = position;

        SetFlightOrientation(0f, goAroundNoseUpDegrees);
    }

    private float CalculateSidewindComponentKnots(Vector3 direction)
    {
        Vector3 windFrom = weather.WindFromDirection;
        windFrom.y = 0f;
        direction.y = 0f;

        if (windFrom.sqrMagnitude < 0.0001f ||
            direction.sqrMagnitude < 0.0001f)
            return 0f;

        windFrom.Normalize();
        direction.Normalize();

        float alignment = Mathf.Clamp01(
            Mathf.Abs(Vector3.Dot(direction, windFrom)));

        float sidewindFraction = Mathf.Sqrt(
            Mathf.Max(0f, 1f - alignment * alignment));

        return weather.windSpeedKnots * sidewindFraction;
    }

    private float GetDistanceToThreshold()
    {
        Vector3 current = new Vector3(
            transform.position.x, 0f, transform.position.z);

        Vector3 threshold = new Vector3(
            touchdownPoint.x, 0f, touchdownPoint.z);

        return Vector3.Dot(threshold - current, runwayDirection);
    }

    private float FlareDistance()
    {
        return flareHeight /
            Mathf.Max(
                Mathf.Tan(glideAngleDegrees * Mathf.Deg2Rad),
                0.001f);
    }

    private float KnotsToWorldSpeed(float knots)
    {
        return knots * worldUnitsPerSecondPerKnot;
    }

    private void FaceMovementDirection(Vector3 movement)
    {
        if (movement.sqrMagnitude < 0.0001f)
            return;

        Quaternion target = Quaternion.LookRotation(
            movement.normalized, Vector3.up);

        target *= Quaternion.Euler(modelRotationOffset);

        transform.rotation = Quaternion.Slerp(
            transform.rotation,
            target,
            rotationSpeed * GameTimeManager.SimulationDeltaTime);
    }

    private void SetFlightOrientation(float noseDownDegrees, float noseUpDegrees)
    {
        Vector3 forward = new Vector3(
            runwayDirection.x,
            -Mathf.Tan(noseDownDegrees * Mathf.Deg2Rad),
            runwayDirection.z).normalized;

        Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);
        rotation *= Quaternion.Euler(-noseUpDegrees, 0f, 0f);
        rotation *= Quaternion.Euler(modelRotationOffset);

        transform.rotation = Quaternion.Slerp(
            transform.rotation,
            rotation,
            rotationSpeed * GameTimeManager.SimulationDeltaTime);
    }

    private string HeadingName(Vector3 direction)
    {
        float heading = Mathf.Repeat(
            Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg,
            360f);

        string cardinal =
            heading >= 315f || heading < 45f ? "North" :
            heading < 135f ? "East" :
            heading < 225f ? "South" : "West";

        return $"{cardinal} ({heading:F0}°)";
    }

    private void Fail(string reason)
    {
        state = LandingState.Failed;
        debugStatus = reason;

        LogError(
            $"SIGHTSEEING LANDING FAILED | {reason}",
            this);
    }

    private void UpdateDebugInformation()
    {
        debugLandingState = state.ToString();

        debugCurrentSpeedKnots = worldUnitsPerSecondPerKnot > 0f
            ? currentSpeed / worldUnitsPerSecondPerKnot
            : 0f;

        debugDistanceToThreshold = selectedRunway != null
            ? GetDistanceToThreshold()
            : 0f;

        debugGoAroundTargetAltitude = selectedRunway != null
            ? runwaySurfaceY +
              Mathf.Max(goAroundAltitudeAboveRunway, flareHeight + 1f)
            : 0f;
    }

    private void OnDestroy()
    {
        if (trafficManager != null)
            trafficManager.UnregisterLandingTraffic(this);
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}