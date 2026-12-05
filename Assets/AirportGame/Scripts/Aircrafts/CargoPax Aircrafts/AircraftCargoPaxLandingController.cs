using UnityEngine;

public class AircraftCargoPaxLandingController : MonoBehaviour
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
    [SerializeField] private float approachDistance = 120f;

    [Range(1f, 6f)]
    [SerializeField] private float glideAngleDegrees = 3f;
    [SerializeField] private float touchdownOffset = 9f;

    [Header("Speeds")]
    [Min(1f)]
    [SerializeField] private float approachSpeedKnots = 90f;

    [Min(1f)]
    [SerializeField] private float touchdownSpeedKnots = 80f;

    [Min(1f)]
    [SerializeField] private float rolloutTargetSpeedKnots = 15f;

    [Min(0.1f)]
    [SerializeField] private float speedChangeRate = 2.5f;

    [Min(0.1f)]
    [SerializeField] private float rolloutDeceleration = 1f;

    [Header("Flare")]
    [Min(0.1f)]
    [SerializeField] private float flareHeight = 1.5f;

    [Range(0f, 10f)]
    [SerializeField] private float noseRaiseDegrees = 7f;

    [Min(0.1f)]
    [SerializeField] private float noseLoweringDuration = 1.5f;

    [Header("Crosswind and Go-Around")]
    [Tooltip("Maximum permitted crosswind component for landing, in knots.")]
    [Min(0f)]
    [SerializeField] private float maximumSidewindComponentKnots = 15f;

    [Tooltip("Nose-up attitude during a go-around.")]
    [Range(1f, 45f)]
    [SerializeField] private float goAroundNoseUpDegrees = 15f;

    [Tooltip("Go-around target height above the runway surface, in Unity world units.")]
    [Min(1f)]
    [SerializeField] private float goAroundAltitudeAboveRunway = 30f;

    [Header("Steering")]
    [Min(0.1f)]
    [SerializeField] private float rotationSpeed = 2f;

    [Tooltip("Use this if the aircraft model's nose is not its local +Z axis.")]
    [SerializeField] private Vector3 modelRotationOffset;

    [Header("Debug")]
    public string debugLandingState = "Initializing";
    public string debugSelectedRunway = "None";
    public string debugLandingHeading = "None";

    public float debugHeadwindComponentKnots;
    public float debugSidewindComponentKnots;
    public float debugCurrentSpeedKnots;
    public float debugDistanceToThreshold;
    public float debugGoAroundTargetAltitude;

    public string debugStatus = "Waiting for initialization";

    public bool IsLandingComplete =>
        state == LandingState.LandingComplete;

    public bool IsGoingAround =>
        state == LandingState.GoAround;

    public AircraftRunway SelectedRunway =>
        selectedRunway;

    public Vector3 LandingDirection =>
        runwayDirection;

    public bool IsLandingTrafficActive
    {
        get
        {
            return selectedRunway != null &&
                   (
                       state == LandingState.Aligning ||
                       state == LandingState.FinalApproach ||
                       state == LandingState.Flare ||
                       state == LandingState.Rollout ||
                       state == LandingState.GoAround
                   );
        }
    }

    private LandingState state = LandingState.Initializing;

    private AircraftRunway selectedRunway;
    private AircraftRunwayTrafficManager trafficManager;
    private AircraftStatus aircraftStatus;

    private Vector3 runwayDirection;
    private Vector3 runwayCenter;
    private Vector3 touchdownPoint;
    private Vector3 alignmentPoint;

    private float runwayLength;
    private float runwaySurfaceY;
    private float currentSpeed;
    private Vector3 rolloutStartPosition;
    private float rolloutStartSpeed;
    private float rolloutIntegratedTime;
    private float rolloutElapsed;

    private bool flareDecisionMade;

    private void Start()
    {
        aircraftStatus = GetComponent<AircraftStatus>();

        if (gridManager == null)
        {
            gridManager =
                FindAnyObjectByType<GridManager>();
        }

        if (weather == null)
        {
            weather =
                FindAnyObjectByType<Weather>();
        }

        if (gridManager == null || weather == null)
        {
            Fail("GridManager or Weather is missing.");
            return;
        }

        if (!SelectLandingRunway())
        {
            Fail("No placed runway with AircraftRunway was found.");
            return;
        }

        currentSpeed =
            AircraftStatus.KnotsToWorldSpeed(approachSpeedKnots);

        PublishCurrentSpeed();

        rolloutElapsed = 0f;
        flareDecisionMade = false;

        SetOperationalState(LandingState.Aligning);
        debugStatus =
            "Flying toward the runway approach alignment point.";

        UpdateDebugInformation();
    }


    private void SetOperationalState(LandingState newState)
    {
        if (state == newState)
            return;

        state = newState;

        AircraftFlightIdentity identity =
            GetComponent<AircraftFlightIdentity>();

        if (identity != null)
            identity.NotifyAircraftChanged();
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
            var taxiController = GetComponent<AircraftCargoPaxLandingTaxiController>();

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

    private void PublishCurrentSpeed()
    {
        if (aircraftStatus == null)
            return;

        aircraftStatus.SetCurrentSpeedKnots(
            AircraftStatus.WorldSpeedToKnots(currentSpeed)
        );
    }

    private bool SelectLandingRunway()
    {
        AircraftRunway[] runways =
            FindObjectsByType<AircraftRunway>();

        if (runways.Length == 0)
            return false;

        AircraftRunwayTrafficManager trafficManager =
            FindAnyObjectByType<AircraftRunwayTrafficManager>();

        if (trafficManager == null)
        {
            LogWarning(
                "AircraftCargoPaxLandingController: " +
                "AircraftRunwayTrafficManager was not found. " +
                "Runway traffic balancing is disabled.",
                this
            );
        }

        Vector3 windFrom = weather.WindFromDirection;
        windFrom.y = 0f;

        if (windFrom.sqrMagnitude < 0.0001f)
            windFrom = Vector3.forward;

        windFrom.Normalize();

        int bestTrafficCount = int.MaxValue;
        float bestHeadwindKnots = -1f;
        float bestDistance = float.MaxValue;
        bool bestCrosswindWithinLimit = false;

        foreach (AircraftRunway candidate in runways)
        {
            if (candidate == null)
                continue;

            if (!candidate.TryGetGeometry(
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

            float alignment =
                Vector3.Dot(axis, windFrom);

            Vector3 candidateDirection =
                alignment >= 0f ? axis : -axis;

            float headwindKnots =
                weather.windSpeedKnots *
                Mathf.Max(
                    0f,
                    Vector3.Dot(candidateDirection, windFrom)
                );

            float sidewindKnots =
                CalculateSidewindComponentKnots(
                    candidateDirection
                );

            bool crosswindWithinLimit =
                sidewindKnots <=
                maximumSidewindComponentKnots + 0.001f;

            int trafficCount =
                trafficManager != null
                    ? trafficManager.GetLandingTrafficCount(
                        candidate,
                        this
                    )
                    : 0;

            Vector3 candidateTouchdown =
                center -
                candidateDirection * (length * 0.5f)
                + candidateDirection * touchdownOffset;

            float tangent =
                Mathf.Tan(
                    glideAngleDegrees * Mathf.Deg2Rad
                );

            float minimumApproachDistance =
                flareHeight /
                Mathf.Max(tangent, 0.001f) + 5f;

            float effectiveApproachDistance =
                Mathf.Max(
                    approachDistance,
                    minimumApproachDistance
                );

            Vector3 candidateAlignment =
                candidateTouchdown -
                candidateDirection * effectiveApproachDistance;

            // Convert the desired collider-bottom height to the root pivot height.
            candidateAlignment.y =
                surfaceY +
                tangent * effectiveApproachDistance -
                GetColliderBottomOffset();

            float distance =
                Vector3.Distance(
                    transform.position,
                    candidateAlignment
                );

            bool chooseCandidate =
                selectedRunway == null;

            if (!chooseCandidate)
            {
                if (crosswindWithinLimit != bestCrosswindWithinLimit)
                {
                    chooseCandidate = crosswindWithinLimit;
                }
                else if (trafficCount != bestTrafficCount)
                {
                    chooseCandidate =
                        trafficCount < bestTrafficCount;
                }
                else if (headwindKnots > bestHeadwindKnots + 0.01f)
                {
                    chooseCandidate = true;
                }
                else if (
                    Mathf.Abs(headwindKnots - bestHeadwindKnots) <= 0.01f &&
                    distance < bestDistance)
                {
                    chooseCandidate = true;
                }
            }

            if (!chooseCandidate)
                continue;

            bestCrosswindWithinLimit = crosswindWithinLimit;
            bestTrafficCount = trafficCount;
            bestHeadwindKnots = headwindKnots;
            bestDistance = distance;

            selectedRunway = candidate;
            runwayCenter = center;
            runwayDirection = candidateDirection;
            runwayLength = length;
            runwaySurfaceY = surfaceY;
            touchdownPoint = candidateTouchdown;
            alignmentPoint = candidateAlignment;

            debugHeadwindComponentKnots = headwindKnots;
            debugSidewindComponentKnots = sidewindKnots;
        }

        if (selectedRunway == null)
            return false;

        debugSelectedRunway =
            selectedRunway.gameObject.name;

        debugLandingHeading =
            HeadingName(runwayDirection);

        debugStatus =
            $"Selected runway: {debugSelectedRunway}. " +
            $"Landing traffic: {bestTrafficCount}. " +
            $"Headwind: {debugHeadwindComponentKnots:F1} knots. " +
            $"Sidewind: {debugSidewindComponentKnots:F1} knots.";

        Log(
            $"CARGOPAX RUNWAY SELECTED | " +
            $"Runway: {debugSelectedRunway} | " +
            $"Heading: {debugLandingHeading} | " +
            $"Landing Traffic: {bestTrafficCount} | " +
            $"Headwind: {debugHeadwindComponentKnots:F1} knots | " +
            $"Sidewind: {debugSidewindComponentKnots:F1} knots",
            this
        );

        return true;
    }

    private void UpdateAlignment()
    {
        Vector3 movement =
            alignmentPoint - transform.position;

        if (movement.magnitude <= 0.05f)
        {
            transform.position = alignmentPoint;

            currentSpeed =
                AircraftStatus.KnotsToWorldSpeed(approachSpeedKnots);

            SetOperationalState(LandingState.FinalApproach);
            debugStatus =
                "Aligned. Starting the 3-degree final approach.";

            return;
        }

        FaceMovementDirection(movement);

        transform.position = Vector3.MoveTowards(
            transform.position,
            alignmentPoint,
            currentSpeed * movementStepDeltaTime
        );
    }

    private void UpdateFinalApproach()
    {
        float remainingDistance = GetDistanceToThreshold();
        float flareDistance = FlareDistance();

        if (remainingDistance <= flareDistance)
        {
            DecideFlareOrGoAround();
            return;
        }

        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            AircraftStatus.KnotsToWorldSpeed(approachSpeedKnots),
            speedChangeRate * movementStepDeltaTime
        );

        float availableDistance =
            remainingDistance - flareDistance;

        float step = Mathf.Min(
            currentSpeed * movementStepDeltaTime,
            availableDistance
        );

        transform.position += runwayDirection * step;

        float newRemainingDistance =
            Mathf.Max(0f, GetDistanceToThreshold());

        SetFlightOrientation(glideAngleDegrees, 0f);
        SetColliderBottomHeight(
            runwaySurfaceY +
            Mathf.Tan(glideAngleDegrees * Mathf.Deg2Rad) *
            newRemainingDistance);

        if (newRemainingDistance <= flareDistance + 0.001f)
            DecideFlareOrGoAround();
    }

    private void DecideFlareOrGoAround()
    {
        if (flareDecisionMade)
            return;

        flareDecisionMade = true;

        debugSidewindComponentKnots =
            CalculateSidewindComponentKnots();

        Log(
            $"CARGOPAX FLARE DECISION | " +
            $"Runway: {debugSelectedRunway} | " +
            $"Sidewind: {debugSidewindComponentKnots:F1} knots | " +
            $"Maximum: {maximumSidewindComponentKnots:F1} knots",
            this
        );

        if (debugSidewindComponentKnots >
            maximumSidewindComponentKnots)
        {
            SetOperationalState(LandingState.GoAround);
            debugGoAroundTargetAltitude =
                runwaySurfaceY +
                Mathf.Max(
                    goAroundAltitudeAboveRunway,
                    flareHeight + 1f
                );

            debugStatus =
                $"GO-AROUND: Crosswind " +
                $"{debugSidewindComponentKnots:F1} knots exceeds limit " +
                $"{maximumSidewindComponentKnots:F1} knots.";

            LogWarning(
                $"CARGOPAX GO-AROUND | " +
                $"Sidewind: {debugSidewindComponentKnots:F1} knots | " +
                $"Limit: {maximumSidewindComponentKnots:F1} knots | " +
                $"Climb attitude: {goAroundNoseUpDegrees:F0} degrees | " +
                $"Target altitude above runway: " +
                $"{debugGoAroundTargetAltitude - runwaySurfaceY:F1}",
                this
            );

            SetFlightOrientation(0f, goAroundNoseUpDegrees);
            return;
        }

        SetOperationalState(LandingState.Flare);
        debugStatus = "Crosswind within limit. Flare initiated.";
    }

    private float CalculateSidewindComponentKnots()
    {
        return CalculateSidewindComponentKnots(runwayDirection);
    }

    private float CalculateSidewindComponentKnots(
        Vector3 landingDirection)
    {
        Vector3 windFrom = weather.WindFromDirection;
        windFrom.y = 0f;
        landingDirection.y = 0f;

        if (windFrom.sqrMagnitude < 0.0001f ||
            landingDirection.sqrMagnitude < 0.0001f)
        {
            return 0f;
        }

        windFrom.Normalize();
        landingDirection.Normalize();

        float longitudinalAlignment =
            Mathf.Clamp01(
                Mathf.Abs(
                    Vector3.Dot(landingDirection, windFrom)
                )
            );

        float sidewindFraction =
            Mathf.Sqrt(
                Mathf.Max(
                    0f,
                    1f -
                    longitudinalAlignment * longitudinalAlignment
                )
            );

        return weather.windSpeedKnots * sidewindFraction;
    }

    private void UpdateFlare()
    {
        float remainingDistance =
            Mathf.Max(0f, GetDistanceToThreshold());

        if (remainingDistance <= 0.001f)
        {
            TouchDown();
            return;
        }

        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            AircraftStatus.KnotsToWorldSpeed(touchdownSpeedKnots),
            speedChangeRate * movementStepDeltaTime
        );

        float step = Mathf.Min(
            currentSpeed * movementStepDeltaTime,
            remainingDistance
        );

        transform.position += runwayDirection * step;

        remainingDistance =
            Mathf.Max(0f, GetDistanceToThreshold());

        float progress =
            Mathf.Clamp01(
                1f - remainingDistance / FlareDistance()
            );

        float smoothProgress =
            Mathf.SmoothStep(0f, 1f, progress);

        SetFlightOrientation(
            glideAngleDegrees * (1f - smoothProgress),
            noseRaiseDegrees * smoothProgress
        );
        SetColliderBottomHeight(
            runwaySurfaceY + flareHeight * (1f - smoothProgress));

        if (remainingDistance <= 0.001f)
            TouchDown();
    }

    private void TouchDown()
    {
        transform.position = touchdownPoint;

        currentSpeed =
            AircraftStatus.KnotsToWorldSpeed(touchdownSpeedKnots);

        PublishCurrentSpeed();

        rolloutElapsed = 0f;
        rolloutStartPosition = transform.position;
        rolloutStartSpeed = currentSpeed;
        rolloutIntegratedTime = 0f;
        Vector3 touchdownRunwayEnd =
            runwayCenter + runwayDirection * (runwayLength * 0.5f);
        float runwayRemainingAtTouchdown = Vector3.Dot(
            touchdownRunwayEnd - rolloutStartPosition,
            runwayDirection);
        Log(
            $"CARGOPAX ROLLOUT START | Aircraft: {name} | " +
            $"Runway: {debugSelectedRunway} | Speed: {AircraftStatus.WorldSpeedToKnots(currentSpeed):F1} knots | " +
            $"Runway remaining: {runwayRemainingAtTouchdown:F2} | Runway length: {runwayLength:F2}",
            this);

        SetFlightOrientation(0f, noseRaiseDegrees);
        SetColliderBottomHeight(runwaySurfaceY);
        AircraftStatus groundHeightStatus = GetComponent<AircraftStatus>();
        if (groundHeightStatus != null)
            groundHeightStatus.LockGroundHeight(runwaySurfaceY);
        rolloutStartPosition = transform.position;

        SetOperationalState(LandingState.Rollout);
        debugStatus =
            "Touchdown. Rolling out and decelerating.";

        Log(
            $"CARGOPAX TOUCHDOWN | " +
            $"Runway: {debugSelectedRunway} | " +
            $"Speed: {touchdownSpeedKnots:F1} knots",
            this
        );
    }

    private void UpdateRollout()
    {
        float targetSpeed =
            AircraftStatus.KnotsToWorldSpeed(rolloutTargetSpeedKnots);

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
            rolloutDeceleration * movementTime
        );

        float averageSpeed = (previousSpeed + currentSpeed) * 0.5f;
        transform.position += runwayDirection * averageSpeed * movementTime;

        rolloutElapsed += movementTime;
        rolloutIntegratedTime += movementTime;

        float noseLoweringProgress =
            Mathf.Clamp01(
                rolloutElapsed / noseLoweringDuration
            );

        float remainingNoseRaise =
            noseRaiseDegrees * (1f - noseLoweringProgress);

        SetFlightOrientation(0f, remainingNoseRaise);
        SetColliderBottomHeight(runwaySurfaceY);

        if (currentSpeed > targetSpeed + 0.001f)
            return;

        currentSpeed = targetSpeed;
        Vector3 rolloutRunwayEnd =
            runwayCenter + runwayDirection * (runwayLength * 0.5f);
        float runwayRemainingAtCompletion = Vector3.Dot(
            rolloutRunwayEnd - transform.position,
            runwayDirection);
        float rolloutDistance = Vector3.Dot(
            transform.position - rolloutStartPosition,
            runwayDirection);
        Log(
            $"CARGOPAX ROLLOUT COMPLETE | Aircraft: {name} | " +
            $"Runway: {debugSelectedRunway} | Start speed: {AircraftStatus.WorldSpeedToKnots(rolloutStartSpeed):F1} knots | " +
            $"Target speed: {rolloutTargetSpeedKnots:F1} knots | Distance: {rolloutDistance:F2} | " +
            $"Integrated time: {rolloutIntegratedTime:F2}s | Frame delta: {rolloutDeltaTime:F2}s | " +
            $"Runway remaining: {runwayRemainingAtCompletion:F2}",
            this);


        // Publish the exact rollout speed before handing over to taxi.
        PublishCurrentSpeed();

        SetOperationalState(LandingState.LandingComplete);
        AircraftFlightIdentity flightIdentity =
            GetComponent<AircraftFlightIdentity>();

        if (flightIdentity != null &&
            GateAssignmentController.Instance != null)
        {
            if (GateAssignmentController.Instance.TryAssignGate(
                    flightIdentity,
                    out AircraftGate assignedGate,
                    out string assignmentMessage))
            {
                debugStatus = assignmentMessage;
            }
            else
            {
                debugStatus = assignmentMessage;
            }
        }
        else
        {
            debugStatus =
                "Landing complete. Gate assignment controller or " +
                "flight identity is missing.";
        }

        Log(
            $"CARGOPAX LANDING COMPLETE | " +
            $"Flight: {(flightIdentity != null ? flightIdentity.FlightNumber : "Unknown")} | " +
            $"Runway: {debugSelectedRunway} | " +
            $"Speed: {rolloutTargetSpeedKnots:F1} knots",
            this
        );
    }

    private void UpdateGoAround()
    {
        float targetAltitude =
            Mathf.Max(
                goAroundAltitudeAboveRunway,
                flareHeight + 1f
            );

        float targetY = runwaySurfaceY + targetAltitude;
        float remainingAltitude = targetY - transform.position.y;

        if (remainingAltitude <= 0.001f)
        {
            FinishGoAround();
            return;
        }

        float climbAngle =
            Mathf.Clamp(goAroundNoseUpDegrees, 1f, 45f);

        float climbTangent =
            Mathf.Tan(climbAngle * Mathf.Deg2Rad);

        float horizontalStep =
            currentSpeed * movementStepDeltaTime;

        float verticalStep =
            horizontalStep * climbTangent;

        if (verticalStep >= remainingAltitude)
        {
            horizontalStep =
                remainingAltitude / climbTangent;

            Vector3 finalPosition =
                transform.position + runwayDirection * horizontalStep;

            finalPosition.y = targetY;
            transform.position = finalPosition;

            SetFlightOrientation(0f, goAroundNoseUpDegrees);

            FinishGoAround();
            return;
        }

        Vector3 position =
            transform.position + runwayDirection * horizontalStep;

        position.y += verticalStep;
        transform.position = position;

        SetFlightOrientation(0f, goAroundNoseUpDegrees);
    }

    private void FinishGoAround()
    {
        debugStatus =
            "Go-around altitude reached. Aircraft despawning.";

        Log(
            $"CARGOPAX GO-AROUND COMPLETE | " +
            $"Target altitude above runway: " +
            $"{Mathf.Max(goAroundAltitudeAboveRunway, flareHeight + 1f):F1}",
            this
        );

        SetOperationalState(LandingState.Failed);
        debugLandingState = "GoAroundComplete";

        Destroy(gameObject);
    }

    private float GetDistanceToThreshold()
    {
        Vector3 currentFlat = new Vector3(
            transform.position.x,
            0f,
            transform.position.z
        );

        Vector3 thresholdFlat = new Vector3(
            touchdownPoint.x,
            0f,
            touchdownPoint.z
        );

        return Vector3.Dot(
            thresholdFlat - currentFlat,
            runwayDirection
        );
    }

    private float FlareDistance()
    {
        return flareHeight /
            Mathf.Max(
                Mathf.Tan(glideAngleDegrees * Mathf.Deg2Rad),
                0.001f
            );
    }

    private void FaceMovementDirection(Vector3 movement)
    {
        if (movement.sqrMagnitude < 0.0001f)
            return;

        Quaternion targetRotation =
            Quaternion.LookRotation(
                movement.normalized,
                Vector3.up
            );

        targetRotation *=
            Quaternion.Euler(modelRotationOffset);

        transform.rotation = Quaternion.Slerp(
            transform.rotation,
            targetRotation,
            rotationSpeed * GameTimeManager.SimulationDeltaTime
        );
    }

    private void SetFlightOrientation(
        float noseDownPathDegrees,
        float noseUpDegrees)
    {
        Vector3 forward = new Vector3(
            runwayDirection.x,
            -Mathf.Tan(noseDownPathDegrees * Mathf.Deg2Rad),
            runwayDirection.z
        ).normalized;

        Quaternion rotation =
            Quaternion.LookRotation(forward, Vector3.up);

        rotation *= Quaternion.Euler(
            -noseUpDegrees,
            0f,
            0f
        );

        rotation *= Quaternion.Euler(modelRotationOffset);

        transform.rotation = Quaternion.Slerp(
            transform.rotation,
            rotation,
            rotationSpeed * GameTimeManager.SimulationDeltaTime
        );
    }

    private string HeadingName(Vector3 direction)
    {
        float heading =
            Mathf.Repeat(
                Mathf.Atan2(direction.x, direction.z) *
                Mathf.Rad2Deg,
                360f
            );

        string cardinal;

        if (heading >= 315f || heading < 45f)
        {
            cardinal = "North";
        }
        else if (heading < 135f)
        {
            cardinal = "East";
        }
        else if (heading < 225f)
        {
            cardinal = "South";
        }
        else
        {
            cardinal = "West";
        }

        return $"{cardinal} ({heading:F0}°)";
    }

    private void Fail(string reason)
    {
        SetOperationalState(LandingState.Failed);
        debugStatus = reason;

        LogError(
            $"CARGOPAX LANDING FAILED | {reason}",
            this
        );

        UpdateDebugInformation();
    }

    private void UpdateDebugInformation()
    {
        debugLandingState = state.ToString();

        debugCurrentSpeedKnots =
            AircraftStatus.WorldSpeedToKnots(currentSpeed);

        debugDistanceToThreshold =
            selectedRunway != null
                ? GetDistanceToThreshold()
                : 0f;

        debugGoAroundTargetAltitude =
            selectedRunway != null
                ? runwaySurfaceY +
                  Mathf.Max(
                      goAroundAltitudeAboveRunway,
                      flareHeight + 1f
                  )
                : 0f;
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}