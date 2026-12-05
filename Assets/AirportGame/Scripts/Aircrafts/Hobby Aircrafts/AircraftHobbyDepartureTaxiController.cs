using System.Collections.Generic;
using UnityEngine;

public class AircraftHobbyDepartureTaxiController : MonoBehaviour
{
    private float TaxiSpeedKnots =>
        GetComponent<AircraftStats>()?.maxTaxiSpeed ?? 0f;

    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;

    public enum DepartureState
    {
        WaitingForDepartureRequest,
        WaitingForRunway,
        TaxiingToHoldingPoint,
        AtHoldingPoint,
        TaxiingToRunwayEntry,
        MovingOntoRunway,
        AligningOnRunway,
        LinedUpReadyForTakeoff
    }

    [Header("References")]
    [SerializeField] private GridManager gridManager;
    [SerializeField] private Weather weather;
    [SerializeField] private AircraftRunwayTrafficManager trafficManager;
    [SerializeField] private TaxiwayNetwork taxiwayNetwork;
    [SerializeField] private TaxiwayPathfinder taxiwayPathfinder;
    [SerializeField] private BoxCollider aircraftCollider;
    private BoxCollider rootBoxCollider;

    [Header("Runway Selection")]
    [Tooltip("Maximum permitted crosswind component, in knots.")]
    [Min(0f)]
    [SerializeField] private float maximumSidewindComponentKnots = 15f;

    [Tooltip("Seconds between retries when no reachable runway is found.")]
    [Min(0.5f)]
    [SerializeField] private float runwaySelectionRetryInterval = 3f;

    [Tooltip("Search radius for nearby taxiway starting cells.")]
    [Min(1)]
    [SerializeField] private int startSearchRadiusCells = 12;

    [Tooltip("Maximum taxiway starting cells considered by A*.")]
    [Range(1, 20)]
    [SerializeField] private int maximumStartCandidates = 10;

    [Header("Holding Position")]
    [Tooltip("Extra space beyond the aircraft's collider, in grid cells.")]
    [Min(0f)]
    [SerializeField] private float runwaySafetyMarginInCells = 1f;

    [Header("Taxi Movement")]

    [Min(1f)]
    [SerializeField] private float rotationSpeedDegreesPerSecond = 45f;

    [Min(0.01f)]
    [SerializeField] private float waypointArrivalDistance = 0.15f;

    [Tooltip("Use this if the aircraft model's nose isn't its local +Z axis.")]
    [SerializeField] private Vector3 modelRotationOffset;

    [Header("Smooth Taxi Turns")]
    [Min(0.1f)]
    [SerializeField] private float turningRadiusInCells = 2f;

    [Range(4, 16)]
    [SerializeField] private int turnCurveResolution = 16;

    [Header("Runway Line-Up")]
    [Tooltip("The aircraft is positioned fully on the runway before it reports lined up.")]
    [Min(0f)]
    [SerializeField] private float lineUpSafetyMarginInCells = 0.25f;

    [Header("Logging")]
    [SerializeField] private bool logLinedUpReadyForTakeoff = false;

    [Header("Runtime Status")]
    [SerializeField]
    private DepartureState currentState =
        DepartureState.WaitingForDepartureRequest;

    [SerializeField] private AircraftRunway selectedRunway;
    [SerializeField] private Vector3 takeoffDirection;
    [SerializeField] private Vector3 departureThreshold;
    [SerializeField] private Vector2Int holdingCell;
    [SerializeField] private bool hasHoldingCell;

    [SerializeField] private float debugAircraftForwardExtent;
    [SerializeField] private float debugRequiredHoldingDistance;
    [SerializeField] private float debugActualHoldingDistance;
    [SerializeField] private int debugRunwayTrafficCount;
    [SerializeField] private float debugHeadwindComponentKnots;
    [SerializeField] private float debugSidewindComponentKnots;
    [SerializeField] private float debugTaxiRouteLength;
    [SerializeField] private string debugSelectedRunway = "None";
    [SerializeField] private string debugTakeoffHeading = "None";
    [SerializeField]
    private string debugStatus =
        "Waiting for hobby aircraft departure request";

    private readonly List<Vector2Int> taxiRoute = new();
    private readonly List<Vector2Int> runwayJoinRoute = new();
    private readonly List<Vector3> movementWaypoints = new();

    private int currentWaypointIndex;
    private int holdingRouteIndex;
    private float retryTimer;
    private bool hasLoggedWaitingMessage;
    private string lastRunwayWaitReason = string.Empty;

    private Vector2Int runwayJoinCell;
    private Vector3 runwayCenter;
    private float runwayLength;
    private float runwaySurfaceY;
    private Vector3 runwayLineUpTarget;
    private Quaternion runwayLineUpRotation;

    private float worldUnitsPerSecondPerKnot =>
        AircraftStatus.WorldUnitsPerSecondPerKnot;

    public DepartureState CurrentState => currentState;
    public AircraftRunway SelectedRunway => selectedRunway;
    public Vector3 TakeoffDirection => takeoffDirection;
    public Vector3 DepartureThreshold => departureThreshold;
    public Vector2Int HoldingCell => holdingCell;
    public bool HasHoldingCell => hasHoldingCell;
    public bool AtHoldingPoint =>
        currentState == DepartureState.AtHoldingPoint;
    public bool IsLinedUp =>
        currentState == DepartureState.LinedUpReadyForTakeoff;

    private void Awake()
    {
        ResolveReferences();
    }


    private void Update()
    {
        AircraftStatus status = GetComponent<AircraftStatus>();

        if (status != null)
        {
            bool isTaxiing =
                currentState == DepartureState.TaxiingToHoldingPoint ||
                currentState == DepartureState.TaxiingToRunwayEntry ||
                currentState == DepartureState.MovingOntoRunway;

            status.SetTaxiing(isTaxiing);
        }

        switch (currentState)
        {
            case DepartureState.AtHoldingPoint:
                UpdateHoldingPoint();
                return;

            case DepartureState.TaxiingToHoldingPoint:
            case DepartureState.TaxiingToRunwayEntry:
            case DepartureState.MovingOntoRunway:
                UpdateTaxiMovement();
                return;

            case DepartureState.AligningOnRunway:
                UpdateRunwayAlignment();
                return;

            case DepartureState.LinedUpReadyForTakeoff:
                return;
        }

        ResolveReferences();

        AircraftHobbyVisitController visitController =
            GetComponent<AircraftHobbyVisitController>();

        // Hobby aircraft remain parked until their visit is complete.
        if (visitController == null ||
            !visitController.DepartureRequested)
        {
            currentState = DepartureState.WaitingForDepartureRequest;
            debugStatus =
                "Hobby aircraft parked; waiting for visit to finish.";
            return;
        }

        currentState = DepartureState.WaitingForRunway;

        retryTimer -= GameTimeManager.SimulationDeltaTime;

        if (retryTimer > 0f)
            return;

        retryTimer = runwaySelectionRetryInterval;
        TrySelectDepartureRunway();
    }


    private void ResolveReferences()
    {
        if (rootBoxCollider == null)
            rootBoxCollider = GetComponent<BoxCollider>();

        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (weather == null)
            weather = FindAnyObjectByType<Weather>();

        if (trafficManager == null)
            trafficManager =
                FindAnyObjectByType<AircraftRunwayTrafficManager>();

        if (taxiwayNetwork == null)
            taxiwayNetwork = FindAnyObjectByType<TaxiwayNetwork>();

        if (taxiwayPathfinder == null)
            taxiwayPathfinder = FindAnyObjectByType<TaxiwayPathfinder>();

        if (aircraftCollider == null)
            aircraftCollider = GetComponentInChildren<BoxCollider>(true);
    }

    public void ResetRouteFromCurrentPosition()
    {
        ResolveReferences();

        if (trafficManager != null)
            trafficManager.ReleaseDepartureReservation(this);

        selectedRunway = null;
        taxiRoute.Clear();
        runwayJoinRoute.Clear();
        movementWaypoints.Clear();

        // Remove the fuel-station route immediately. ATC must not keep
        // treating this aircraft as travelling along its previous route
        // while the departure route is being recalculated.
        AircraftTaxiTrafficFollowing trafficFollowing =
            GetComponent<AircraftTaxiTrafficFollowing>();

        if (trafficFollowing != null)
            trafficFollowing.ClearPlannedTaxiRoute();

        currentWaypointIndex = 0;
        holdingRouteIndex = 0;
        holdingCell = default;
        runwayJoinCell = default;
        hasHoldingCell = false;

        currentState = DepartureState.WaitingForRunway;
        retryTimer = 0f;
        hasLoggedWaitingMessage = false;
        lastRunwayWaitReason = string.Empty;
        debugSelectedRunway = "None";
        debugTakeoffHeading = "None";
        debugStatus = "Recalculating departure route from current position.";
    }

    public bool TrySelectDepartureRunway()
    {
        ResolveReferences();

        if (selectedRunway != null)
            return true;

        if (gridManager == null ||
            weather == null ||
            trafficManager == null ||
            taxiwayNetwork == null ||
            taxiwayPathfinder == null)
        {
            LogWaitingMessage(
                "Missing GridManager, Weather, traffic manager, " +
                "TaxiwayNetwork or TaxiwayPathfinder."
            );

            return false;
        }

        if (aircraftCollider == null)
        {
            LogWaitingMessage(
                "Aircraft-sized BoxCollider is missing. Assign it in the Inspector."
            );

            return false;
        }

        if (gridManager.CellSize <= 0f)
        {
            LogWaitingMessage("GridManager has an invalid CellSize.");
            return false;
        }

        List<Vector2Int> startCandidates = GetStartCandidates();

        if (startCandidates.Count == 0)
        {
            LogWaitingMessage("No taxiway cells found near the aircraft.");
            return false;
        }

        AircraftRunway[] runways =
            FindObjectsByType<AircraftRunway>();

        if (runways.Length == 0)
        {
            LogWaitingMessage("No placed runways were found.");
            return false;
        }

        Vector3 windFrom = weather.WindFromDirection;
        windFrom.y = 0f;

        if (windFrom.sqrMagnitude < 0.0001f)
            windFrom = Vector3.forward;

        windFrom.Normalize();

        AircraftRunway bestRunway = null;
        Vector3 bestDirection = Vector3.zero;
        Vector3 bestThreshold = Vector3.zero;
        Vector3 bestCenter = Vector3.zero;
        float bestLength = 0f;
        float bestSurfaceY = 0f;

        List<Vector2Int> bestSafeRoute = null;
        List<Vector2Int> bestJoinRoute = null;
        Vector2Int bestHoldingCell = default;
        Vector2Int bestJoinCell = default;

        bool bestCrosswindWithinLimit = false;
        int bestTrafficCount = int.MaxValue;
        float bestHeadwindKnots = -1f;
        float bestRouteLength = float.MaxValue;
        float bestAircraftExtent = 0f;
        float bestRequiredDistance = 0f;
        float bestActualDistance = 0f;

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

            // Select the runway direction that faces into the wind.
            Vector3 candidateDirection =
                Vector3.Dot(axis, windFrom) >= 0f
                    ? axis
                    : -axis;

            float headwindKnots =
                weather.windSpeedKnots *
                Mathf.Max(
                    0f,
                    Vector3.Dot(candidateDirection, windFrom)
                );

            float sidewindKnots =
                CalculateSidewindComponentKnots(candidateDirection);

            bool crosswindWithinLimit =
                sidewindKnots <= maximumSidewindComponentKnots + 0.001f;

            int trafficCount =
                trafficManager.GetRunwayTrafficCount(
                    candidate,
                    null,
                    this
                );

            // Runway preference is lexicographic: crosswind suitability,
            // traffic count, headwind, then route length. Skip pathfinding
            // when this runway already loses on an earlier criterion.
            if (bestRunway != null)
            {
                if (!crosswindWithinLimit && bestCrosswindWithinLimit)
                    continue;

                if (crosswindWithinLimit == bestCrosswindWithinLimit)
                {
                    if (trafficCount > bestTrafficCount)
                        continue;

                    if (trafficCount == bestTrafficCount &&
                        headwindKnots < bestHeadwindKnots - 0.01f)
                    {
                        continue;
                    }
                }
            }

            if (!TryFindRouteToRunwayThreshold(
                    candidate,
                    candidateDirection,
                    startCandidates,
                    out List<Vector2Int> approachRoute))
            {
                continue;
            }

            if (!TryCreateSafeHoldingRoute(
                    approachRoute,
                    out List<Vector2Int> safeRoute,
                    out Vector2Int candidateHoldingCell,
                    out float aircraftExtent,
                    out float requiredDistance,
                    out float actualDistance))
            {
                continue;
            }

            float routeLength = CalculateRouteLength(safeRoute);

            Vector3 firstPoint =
                gridManager.GridToWorldCenter(safeRoute[0]);

            firstPoint.y = transform.position.y;

            routeLength += Vector3.Distance(
                transform.position,
                firstPoint
            );

            bool chooseCandidate = bestRunway == null;

            if (!chooseCandidate)
            {
                if (crosswindWithinLimit != bestCrosswindWithinLimit)
                {
                    chooseCandidate = crosswindWithinLimit;
                }
                else if (trafficCount != bestTrafficCount)
                {
                    chooseCandidate = trafficCount < bestTrafficCount;
                }
                else if (headwindKnots > bestHeadwindKnots + 0.01f)
                {
                    chooseCandidate = true;
                }
                else if (
                    Mathf.Abs(headwindKnots - bestHeadwindKnots) <= 0.01f &&
                    routeLength < bestRouteLength - 0.01f)
                {
                    chooseCandidate = true;
                }
            }

            if (!chooseCandidate)
                continue;

            bestRunway = candidate;
            bestDirection = candidateDirection;
            bestCenter = center;
            bestLength = length;
            bestSurfaceY = surfaceY;

            bestThreshold =
                center - candidateDirection * (length * 0.5f);

            bestThreshold.y = surfaceY;

            bestSafeRoute = safeRoute;
            bestJoinRoute = approachRoute;
            bestHoldingCell = candidateHoldingCell;
            bestJoinCell = approachRoute[approachRoute.Count - 1];

            bestCrosswindWithinLimit = crosswindWithinLimit;
            bestTrafficCount = trafficCount;
            bestHeadwindKnots = headwindKnots;
            bestRouteLength = routeLength;

            bestAircraftExtent = aircraftExtent;
            bestRequiredDistance = requiredDistance;
            bestActualDistance = actualDistance;
        }

        if (bestRunway == null ||
            bestSafeRoute == null ||
            bestJoinRoute == null)
        {
            LogWaitingMessage(
                "No reachable runway has a taxiway centerline with " +
                "enough room for this aircraft to hold safely."
            );

            return false;
        }

        if (!trafficManager.RegisterDepartureReservation(
                bestRunway,
                this))
        {
            LogWaitingMessage("Could not reserve the selected runway.");
            return false;
        }

        selectedRunway = bestRunway;
        takeoffDirection = bestDirection.normalized;
        departureThreshold = bestThreshold;
        runwayCenter = bestCenter;
        runwayLength = bestLength;
        runwaySurfaceY = bestSurfaceY;

        debugSelectedRunway = bestRunway.gameObject.name;
        debugTakeoffHeading = HeadingName(takeoffDirection);
        debugRunwayTrafficCount = bestTrafficCount;
        debugHeadwindComponentKnots = bestHeadwindKnots;
        debugSidewindComponentKnots =
            CalculateSidewindComponentKnots(takeoffDirection);
        debugTaxiRouteLength = bestRouteLength;
        debugAircraftForwardExtent = bestAircraftExtent;
        debugRequiredHoldingDistance = bestRequiredDistance;
        debugActualHoldingDistance = bestActualDistance;

        taxiRoute.Clear();
        taxiRoute.AddRange(bestSafeRoute);

        // Publish the newly selected departure route before the aircraft
        // begins moving, rather than waiting for its first movement update.
        AircraftTaxiTrafficFollowing trafficFollowing =
            GetComponent<AircraftTaxiTrafficFollowing>();

        if (trafficFollowing != null)
            trafficFollowing.SetPlannedTaxiRoute(taxiRoute);

        runwayJoinRoute.Clear();
        runwayJoinRoute.AddRange(bestJoinRoute);

        holdingCell = bestHoldingCell;
        runwayJoinCell = bestJoinCell;
        hasHoldingCell = true;
        holdingRouteIndex = bestSafeRoute.Count - 1;

        BuildSmoothedMovementWaypoints(taxiRoute);
        currentWaypointIndex = 0;

        currentState = DepartureState.TaxiingToHoldingPoint;

        debugStatus =
            $"Taxiing to safe holding point for {debugSelectedRunway}.";

        retryTimer = runwaySelectionRetryInterval;
        hasLoggedWaitingMessage = false;
        lastRunwayWaitReason = string.Empty;

        Log(
            $"AIRCRAFT DEPARTURE ROUTE SELECTED | " +
            $"Aircraft: {name} | Runway: {debugSelectedRunway} | " +
            $"Takeoff heading: {debugTakeoffHeading} | " +
            $"Traffic: {debugRunwayTrafficCount} | " +
            $"Headwind: {debugHeadwindComponentKnots:F1} knots | " +
            $"Sidewind: {debugSidewindComponentKnots:F1} knots | " +
            $"Holding cell: {holdingCell} | " +
            $"Runway join cell: {runwayJoinCell} | " +
            $"Route cells: {taxiRoute.Count} | " +
            $"Required holding distance: {debugRequiredHoldingDistance:F2} | " +
            $"Actual holding distance: {debugActualHoldingDistance:F2}",
            this
        );

        return true;
    }

    private void UpdateHoldingPoint()
    {
        if (selectedRunway == null || trafficManager == null)
            return;

        retryTimer -= GameTimeManager.SimulationDeltaTime;

        if (retryTimer > 0f)
            return;

        retryTimer = runwaySelectionRetryInterval;

        if (!trafficManager.TryReserveRunwayForLineUp(
                selectedRunway,
                this,
                out string reason))
        {
            debugStatus =
                $"Holding for runway clearance: {reason}";

            if (reason != lastRunwayWaitReason)
            {
                Log($"{name}: {debugStatus}", this);
                lastRunwayWaitReason = reason;
            }

            return;
        }

        lastRunwayWaitReason = string.Empty;

        Log(
            $"{name}: Runway clear. Line-up reservation acquired " +
            $"for {selectedRunway.name}.",
            this
        );

        StartTaxiingToRunwayEntry();
    }

    private void StartTaxiingToRunwayEntry()
    {
        if (runwayJoinRoute.Count == 0 ||
            holdingRouteIndex < 0 ||
            holdingRouteIndex >= runwayJoinRoute.Count)
        {
            debugStatus =
                "Cannot continue to runway entry: join route is invalid.";

            LogWarning($"{name}: {debugStatus}", this);

            trafficManager.ReleaseRunwayLineUpReservation(this);
            currentState = DepartureState.AtHoldingPoint;
            return;
        }

        List<Vector2Int> remainingRoute = new();

        for (int i = holdingRouteIndex;
             i < runwayJoinRoute.Count;
             i++)
        {
            remainingRoute.Add(runwayJoinRoute[i]);
        }

        BuildSmoothedMovementWaypoints(remainingRoute);

        // The aircraft is already at the holding cell, so don't
        // travel backward to the first point of the remaining route.
        currentWaypointIndex =
            movementWaypoints.Count > 1 ? 1 : 0;

        currentState = DepartureState.TaxiingToRunwayEntry;

        debugStatus =
            $"Runway clear. Taxiing from holding point to runway entry " +
            $"for {debugSelectedRunway}.";
    }

    private void StartMovementOntoRunway()
    {
        if (selectedRunway == null ||
            runwayJoinRoute.Count == 0)
        {
            AbortLineUpAndReturnToHold(
                "Runway join data is missing."
            );

            return;
        }

        Vector3 runwayJoinWorld =
            gridManager.GridToWorldCenter(runwayJoinCell);

        runwayJoinWorld.y = transform.position.y;

        float aircraftExtent =
            GetAircraftForwardExtent(takeoffDirection);

        if (aircraftExtent < 0f)
        {
            AbortLineUpAndReturnToHold(
                "Could not calculate aircraft collider dimensions."
            );

            return;
        }

        float halfRunwayLength = runwayLength * 0.5f;

        float safetyMargin =
            lineUpSafetyMarginInCells * gridManager.CellSize;

        // Ensure the complete aircraft collider fits on the runway.
        float minimumAlongRunway =
            -halfRunwayLength + aircraftExtent + safetyMargin;

        float maximumAlongRunway =
            halfRunwayLength - aircraftExtent - safetyMargin;

        if (minimumAlongRunway > maximumAlongRunway)
        {
            AbortLineUpAndReturnToHold(
                "Runway is too short to accommodate this aircraft safely."
            );

            return;
        }

        float joinLongitudinalPosition =
            Vector3.Dot(
                runwayJoinWorld - runwayCenter,
                takeoffDirection
            );

        float lineUpLongitudinalPosition =
            Mathf.Clamp(
                Mathf.Max(
                    joinLongitudinalPosition,
                    minimumAlongRunway
                ),
                minimumAlongRunway,
                maximumAlongRunway
            );

        runwayLineUpTarget =
            runwayCenter +
            takeoffDirection * lineUpLongitudinalPosition;

        runwayLineUpTarget.y = transform.position.y;

        Vector3 entryDirection = takeoffDirection;

        if (runwayJoinRoute.Count >= 2)
        {
            Vector3 previous =
                gridManager.GridToWorldCenter(
                    runwayJoinRoute[runwayJoinRoute.Count - 2]
                );

            entryDirection = runwayJoinWorld - previous;
            entryDirection.y = 0f;

            if (entryDirection.sqrMagnitude > 0.0001f)
                entryDirection.Normalize();
            else
                entryDirection = takeoffDirection;
        }

        BuildRunwayEntryCurve(
            transform.position,
            runwayLineUpTarget,
            entryDirection,
            takeoffDirection
        );

        currentWaypointIndex = 0;
        currentState = DepartureState.MovingOntoRunway;

        debugStatus =
            $"Moving onto {debugSelectedRunway} and lining up " +
            $"{debugTakeoffHeading}.";
    }

    private void BuildRunwayEntryCurve(
        Vector3 start,
        Vector3 end,
        Vector3 entryDirection,
        Vector3 exitDirection)
    {
        movementWaypoints.Clear();

        start.y = transform.position.y;
        end.y = transform.position.y;

        float distance = Vector3.Distance(start, end);

        if (distance < 0.05f)
        {
            movementWaypoints.Add(end);
            return;
        }

        float radius = Mathf.Min(
            turningRadiusInCells * gridManager.CellSize,
            distance * 0.5f
        );

        if (radius < 0.05f)
        {
            movementWaypoints.Add(end);
            return;
        }

        const float bezierControlFactor = 0.55228475f;

        Vector3 control1 =
            start +
            entryDirection * radius * bezierControlFactor;

        Vector3 control2 =
            end -
            exitDirection * radius * bezierControlFactor;

        for (int sample = 1;
             sample <= turnCurveResolution;
             sample++)
        {
            float t = sample / (float)turnCurveResolution;
            float oneMinusT = 1f - t;

            Vector3 point =
                oneMinusT * oneMinusT * oneMinusT * start +
                3f * oneMinusT * oneMinusT * t * control1 +
                3f * oneMinusT * t * t * control2 +
                t * t * t * end;

            point.y = transform.position.y;
            movementWaypoints.Add(point);
        }
    }

    private float GetRootColliderBottomOffset()
    {
        if (rootBoxCollider == null)
            rootBoxCollider = GetComponent<BoxCollider>();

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

    private void BeginFinalRunwayAlignment()
    {
        transform.position = runwayLineUpTarget;

        runwayLineUpRotation =
            Quaternion.LookRotation(
                takeoffDirection,
                Vector3.up
            ) *
            Quaternion.Euler(modelRotationOffset);

        currentState = DepartureState.AligningOnRunway;

        debugStatus =
            $"On runway. Aligning with takeoff heading " +
            $"{debugTakeoffHeading}.";
    }

    private void UpdateRunwayAlignment()
    {
        transform.rotation = Quaternion.RotateTowards(
            transform.rotation,
            runwayLineUpRotation,
            rotationSpeedDegreesPerSecond * GameTimeManager.SimulationDeltaTime
        );

        SetRootColliderBottomHeight(runwaySurfaceY);

        if (Quaternion.Angle(
                transform.rotation,
                runwayLineUpRotation) > 0.5f)
        {
            return;
        }

        transform.rotation = runwayLineUpRotation;
        SetRootColliderBottomHeight(runwaySurfaceY);

        currentState = DepartureState.LinedUpReadyForTakeoff;

        debugStatus =
            $"Lined up on {debugSelectedRunway}. " +
            "Waiting for takeoff implementation.";

        if (logLinedUpReadyForTakeoff)
        {
            Log(
                $"AIRCRAFT LINED UP READY FOR TAKEOFF | " +
                $"Aircraft: {name} | Runway: {debugSelectedRunway} | " +
                $"Heading: {debugTakeoffHeading} | " +
                $"Position: {transform.position}",
                this
            );
        }

        // Keep both reservations until the takeoff controller takes over
        // and the aircraft clears the runway.
    }

    private void AbortLineUpAndReturnToHold(string reason)
    {
        if (trafficManager != null)
            trafficManager.ReleaseRunwayLineUpReservation(this);

        currentState = DepartureState.AtHoldingPoint;

        debugStatus =
            $"Line-up aborted; holding for a safe solution. {reason}";

        LogWarning($"{name}: {debugStatus}", this);

        retryTimer = runwaySelectionRetryInterval;
    }

    private List<Vector2Int> GetStartCandidates()
    {
        List<Vector2Int> candidates = new();

        Vector2Int aircraftCell =
            gridManager.WorldToGrid(transform.position);

        for (int x = -startSearchRadiusCells;
             x <= startSearchRadiusCells;
             x++)
        {
            for (int z = -startSearchRadiusCells;
                 z <= startSearchRadiusCells;
                 z++)
            {
                Vector2Int candidate =
                    aircraftCell + new Vector2Int(x, z);

                if (!gridManager.IsInsideGrid(candidate))
                    continue;

                if (!taxiwayNetwork.IsTaxiway(candidate))
                    continue;

                if (!candidates.Contains(candidate))
                    candidates.Add(candidate);
            }
        }

        // For hobby aircraft, the aircraft's current cell is the preferred
        // starting point; there is no gate-exit route to prioritize.
        Vector2Int preferredCell = aircraftCell;

        candidates.Sort((a, b) =>
        {
            bool aPreferred = a == preferredCell;
            bool bPreferred = b == preferredCell;

            if (aPreferred != bPreferred)
                return aPreferred ? -1 : 1;

            bool aCenterline = taxiwayNetwork.IsCenterlineCell(a);
            bool bCenterline = taxiwayNetwork.IsCenterlineCell(b);

            if (aCenterline != bCenterline)
                return aCenterline ? -1 : 1;

            return Vector2Int.Distance(a, aircraftCell).CompareTo(
                Vector2Int.Distance(b, aircraftCell)
            );
        });

        if (candidates.Count > maximumStartCandidates)
        {
            candidates.RemoveRange(
                maximumStartCandidates,
                candidates.Count - maximumStartCandidates
            );
        }

        return candidates;
    }

    private bool TryFindRouteToRunwayThreshold(
        AircraftRunway runway,
        Vector3 direction,
        List<Vector2Int> startCandidates,
        out List<Vector2Int> bestRoute)
    {
        bestRoute = null;

        PlacedBuilding placed =
            runway.GetComponent<PlacedBuilding>();

        if (placed == null)
            placed = runway.GetComponentInParent<PlacedBuilding>();

        if (placed == null)
            placed = runway.GetComponentInChildren<PlacedBuilding>(true);

        if (placed == null)
            return false;

        bool runwayAxisIsX =
            Mathf.Abs(direction.x) >= Mathf.Abs(direction.z);

        int longitudinalCellCount =
            runwayAxisIsX ? placed.Width : placed.Depth;

        // Group candidate taxiway centerlines by threshold offset. The
        // existing selection rules always prefer the lowest reachable
        // offset, so farther groups do not need pathfinding once one group
        // has a valid route.
        SortedDictionary<int, List<Vector2Int>> targetsByThresholdOffset = new();
        HashSet<Vector2Int> addedTargets = new();

        for (int offset = 0;
             offset < longitudinalCellCount;
             offset++)
        {
            Vector2Int sideCellA;
            Vector2Int sideCellB;

            if (runwayAxisIsX)
            {
                int x = direction.x > 0f
                    ? placed.Origin.x + offset
                    : placed.Origin.x + placed.Width - 1 - offset;

                sideCellA = new Vector2Int(x, placed.Origin.y - 1);
                sideCellB = new Vector2Int(x, placed.Origin.y + placed.Depth);
            }
            else
            {
                int z = direction.z > 0f
                    ? placed.Origin.y + offset
                    : placed.Origin.y + placed.Depth - 1 - offset;

                sideCellA = new Vector2Int(placed.Origin.x - 1, z);
                sideCellB = new Vector2Int(placed.Origin.x + placed.Width, z);
            }

            Vector2Int[] sideCells = { sideCellA, sideCellB };

            foreach (Vector2Int sideCell in sideCells)
            {
                if (!gridManager.IsInsideGrid(sideCell) ||
                    !taxiwayNetwork.IsTaxiway(sideCell))
                {
                    continue;
                }

                int searchRadius = Mathf.Max(
                    1,
                    taxiwayNetwork.GetTaxiwayWidth(sideCell)
                );

                Queue<Vector2Int> queue = new();
                HashSet<Vector2Int> visited = new();
                List<Vector2Int> nearestCenterlines = new();

                queue.Enqueue(sideCell);
                visited.Add(sideCell);

                int distance = 0;

                while (queue.Count > 0 && distance <= searchRadius)
                {
                    int cellsAtThisDistance = queue.Count;

                    for (int i = 0; i < cellsAtThisDistance; i++)
                    {
                        Vector2Int current = queue.Dequeue();

                        if (taxiwayNetwork.IsCenterlineCell(current))
                        {
                            nearestCenterlines.Add(current);
                            continue;
                        }

                        foreach (Vector2Int neighbour in
                                 taxiwayNetwork.GetConnectedTaxiwayCells(current))
                        {
                            if (visited.Add(neighbour))
                                queue.Enqueue(neighbour);
                        }
                    }

                    if (nearestCenterlines.Count > 0)
                        break;

                    distance++;
                }

                foreach (Vector2Int target in nearestCenterlines)
                {
                    int thresholdOffset = runwayAxisIsX
                        ? direction.x > 0f
                            ? target.x - placed.Origin.x
                            : placed.Origin.x + placed.Width - 1 - target.x
                        : direction.z > 0f
                            ? target.y - placed.Origin.y
                            : placed.Origin.y + placed.Depth - 1 - target.y;

                    if (thresholdOffset < 0 || !addedTargets.Add(target))
                        continue;

                    if (!targetsByThresholdOffset.TryGetValue(
                            thresholdOffset,
                            out List<Vector2Int> targets))
                    {
                        targets = new List<Vector2Int>();
                        targetsByThresholdOffset.Add(thresholdOffset, targets);
                    }

                    targets.Add(target);
                }
            }
        }

        // Preserve the original preference order: threshold offset first,
        // then the shortest geometric route among targets at that offset.
        foreach (KeyValuePair<int, List<Vector2Int>> targetGroup in
                 targetsByThresholdOffset)
        {
            float bestRouteLengthAtOffset = float.MaxValue;

            foreach (Vector2Int target in targetGroup.Value)
            {
                foreach (Vector2Int start in startCandidates)
                {
                    List<Vector2Int> path =
                        taxiwayPathfinder.FindPath(start, target);

                    if (path == null || path.Count == 0)
                        continue;

                    float routeLength = CalculateRouteLength(path);

                    Vector3 firstPoint =
                        gridManager.GridToWorldCenter(path[0]);

                    firstPoint.y = transform.position.y;

                    routeLength += Vector3.Distance(
                        transform.position,
                        firstPoint
                    );

                    if (routeLength >= bestRouteLengthAtOffset)
                        continue;

                    bestRouteLengthAtOffset = routeLength;
                    bestRoute = path;
                }
            }

            // This is the first threshold offset with a reachable route.
            // Searching any larger offset cannot improve the existing
            // threshold-first runway selection rule.
            if (bestRoute != null)
                return true;
        }

        return bestRoute != null;
    }

    private bool TryCreateSafeHoldingRoute(
        List<Vector2Int> approachRoute,
        out List<Vector2Int> safeRoute,
        out Vector2Int safeCell,
        out float aircraftExtent,
        out float requiredDistance,
        out float actualDistance)
    {
        safeRoute = null;
        safeCell = default;
        aircraftExtent = 0f;
        requiredDistance = 0f;
        actualDistance = 0f;

        if (approachRoute == null || approachRoute.Count < 2)
            return false;

        float accumulatedDistance = 0f;

        for (int i = approachRoute.Count - 2; i >= 0; i--)
        {
            Vector2Int currentCell = approachRoute[i];
            Vector2Int nextCell = approachRoute[i + 1];

            Vector3 currentWorld =
                gridManager.GridToWorldCenter(currentCell);

            Vector3 nextWorld =
                gridManager.GridToWorldCenter(nextCell);

            currentWorld.y = 0f;
            nextWorld.y = 0f;

            accumulatedDistance +=
                Vector3.Distance(currentWorld, nextWorld);

            if (!taxiwayNetwork.IsCenterlineCell(currentCell))
                continue;

            Vector3 towardRunway = nextWorld - currentWorld;
            towardRunway.y = 0f;

            if (towardRunway.sqrMagnitude < 0.0001f)
                continue;

            towardRunway.Normalize();

            float extent = GetAircraftForwardExtent(towardRunway);

            if (extent < 0f)
                return false;

            float required =
                extent +
                runwaySafetyMarginInCells * gridManager.CellSize;

            if (accumulatedDistance + 0.001f < required)
                continue;

            safeRoute = approachRoute.GetRange(0, i + 1);
            safeCell = currentCell;
            aircraftExtent = extent;
            requiredDistance = required;
            actualDistance = accumulatedDistance;

            return true;
        }

        return false;
    }

    private float GetAircraftForwardExtent(Vector3 direction)
    {
        if (aircraftCollider == null)
            return -1f;

        direction.y = 0f;

        if (direction.sqrMagnitude < 0.0001f)
            return -1f;

        direction.Normalize();

        Quaternion intendedRotation =
            Quaternion.LookRotation(direction, Vector3.up) *
            Quaternion.Euler(modelRotationOffset);

        Transform colliderTransform = aircraftCollider.transform;

        Vector3 localCenter =
            transform.InverseTransformPoint(
                colliderTransform.TransformPoint(
                    aircraftCollider.center
                )
            );

        Vector3 localHalfX =
            transform.InverseTransformVector(
                colliderTransform.TransformVector(
                    Vector3.right * (aircraftCollider.size.x * 0.5f)
                )
            );

        Vector3 localHalfY =
            transform.InverseTransformVector(
                colliderTransform.TransformVector(
                    Vector3.up * (aircraftCollider.size.y * 0.5f)
                )
            );

        Vector3 localHalfZ =
            transform.InverseTransformVector(
                colliderTransform.TransformVector(
                    Vector3.forward * (aircraftCollider.size.z * 0.5f)
                )
            );

        Vector3 scale = transform.lossyScale;

        Vector3 centerOffset =
            intendedRotation * Vector3.Scale(localCenter, scale);

        Vector3 halfX =
            intendedRotation * Vector3.Scale(localHalfX, scale);

        Vector3 halfY =
            intendedRotation * Vector3.Scale(localHalfY, scale);

        Vector3 halfZ =
            intendedRotation * Vector3.Scale(localHalfZ, scale);

        return Mathf.Max(
            0f,
            Vector3.Dot(centerOffset, direction) +
            Mathf.Abs(Vector3.Dot(halfX, direction)) +
            Mathf.Abs(Vector3.Dot(halfY, direction)) +
            Mathf.Abs(Vector3.Dot(halfZ, direction))
        );
    }

    private float CalculateRouteLength(List<Vector2Int> path)
    {
        if (path == null || path.Count < 2)
            return 0f;

        float length = 0f;

        for (int i = 1; i < path.Count; i++)
        {
            length +=
                Vector2Int.Distance(path[i - 1], path[i]) *
                gridManager.CellSize;
        }

        return length;
    }

    private void UpdateTaxiMovement()
    {
        float remainingTime = GameTimeManager.SimulationDeltaTime;
        const int maximumWaypointTransitions = 256;
        int transitions = 0;

        while (remainingTime > 0.0001f &&
               transitions < maximumWaypointTransitions)
        {
            if (movementWaypoints.Count == 0 ||
                currentWaypointIndex >= movementWaypoints.Count)
            {
                HandleMovementRouteCompleted();

                // Route completion can create the next movement segment
                // (taxiway to runway). Stop when it instead changes to a
                // waiting or alignment state.
                if (movementWaypoints.Count == 0 ||
                    currentWaypointIndex >= movementWaypoints.Count)
                    break;

                continue;
            }

            AircraftTaxiTrafficFollowing trafficFollowing =
                GetComponent<AircraftTaxiTrafficFollowing>();

            float speedKnots = TaxiSpeedKnots;

            if (trafficFollowing != null)
            {
                trafficFollowing.SetPlannedTaxiRoute(
                    currentState == DepartureState.TaxiingToRunwayEntry
                        ? runwayJoinRoute
                        : taxiRoute);
                speedKnots =
                    trafficFollowing.GetTrafficFollowingSpeed(TaxiSpeedKnots);
            }
            else
            {
                AircraftStatus status = GetComponent<AircraftStatus>();
                if (status != null)
                    status.SetCurrentSpeedKnots(speedKnots);
            }

            float speed = AircraftStatus.KnotsToWorldSpeed(speedKnots);
            if (speed <= 0.001f)
                break;

            Vector3 target = movementWaypoints[currentWaypointIndex];
            target.y = transform.position.y;
            Vector3 toTarget = target - transform.position;
            float distance = toTarget.magnitude;

            if (distance <= waypointArrivalDistance)
            {
                currentWaypointIndex++;
                transitions++;
                continue;
            }

            Vector3 direction = toTarget;
            direction.y = 0f;

            if (direction.sqrMagnitude > 0.0001f)
            {
                Quaternion targetRotation =
                    Quaternion.LookRotation(direction.normalized, Vector3.up) *
                    Quaternion.Euler(modelRotationOffset);

                float travelTime = Mathf.Min(remainingTime, distance / speed);
                transform.rotation = Quaternion.RotateTowards(
                    transform.rotation,
                    targetRotation,
                    rotationSpeedDegreesPerSecond * travelTime);
            }

            float availableDistance = speed * remainingTime;
            if (availableDistance >= distance)
            {
                Vector3 nextPosition = target;
                nextPosition.y = transform.position.y;
                transform.position = nextPosition;
                remainingTime -= distance / speed;
                currentWaypointIndex++;
                transitions++;
            }
            else
            {
                Vector3 nextPosition = Vector3.MoveTowards(
                    transform.position,
                    target,
                    availableDistance);
                nextPosition.y = transform.position.y;
                transform.position = nextPosition;
                remainingTime = 0f;
            }
        }
    }

    private void HandleMovementRouteCompleted()
    {
        switch (currentState)
        {
            case DepartureState.TaxiingToHoldingPoint:
                ArriveAtHoldingPoint();
                break;

            case DepartureState.TaxiingToRunwayEntry:
                StartMovementOntoRunway();
                break;

            case DepartureState.MovingOntoRunway:
                BeginFinalRunwayAlignment();
                break;
        }
    }

    private void BuildSmoothedMovementWaypoints(
        List<Vector2Int> cells)
    {
        movementWaypoints.Clear();

        if (cells == null || cells.Count == 0)
            return;

        List<Vector3> points = new();

        foreach (Vector2Int cell in cells)
        {
            Vector3 point = gridManager.GridToWorldCenter(cell);
            point.y = transform.position.y;
            points.Add(point);
        }

        if (points.Count < 3)
        {
            movementWaypoints.AddRange(points);
            return;
        }

        List<int> turns = new();

        for (int i = 1; i < points.Count - 1; i++)
        {
            Vector3 incoming =
                (points[i] - points[i - 1]).normalized;

            Vector3 outgoing =
                (points[i + 1] - points[i]).normalized;

            float dot = Vector3.Dot(incoming, outgoing);

            if (dot > 0.99f || dot < -0.99f)
                continue;

            turns.Add(i);
        }

        float[] radii = new float[points.Count];

        for (int t = 0; t < turns.Count; t++)
        {
            int index = turns[t];

            int previousTurn = t > 0 ? turns[t - 1] : 0;
            int nextTurn =
                t < turns.Count - 1 ? turns[t + 1] : points.Count - 1;

            float previousDistance =
                Vector3.Distance(points[previousTurn], points[index]);

            float nextDistance =
                Vector3.Distance(points[index], points[nextTurn]);

            float radius =
                turningRadiusInCells * gridManager.CellSize;

            radii[index] = Mathf.Min(
                radius,
                previousDistance * 0.5f,
                nextDistance * 0.5f
            );
        }

        const float bezierControlFactor = 0.55228475f;

        Vector3 current = points[0];
        AddMovementPoint(current);

        foreach (int index in turns)
        {
            float radius = radii[index];

            if (radius <= 0.01f)
                continue;

            Vector3 incoming =
                (points[index] - points[index - 1]).normalized;

            Vector3 outgoing =
                (points[index + 1] - points[index]).normalized;

            Vector3 entry =
                points[index] - incoming * radius;

            Vector3 exit =
                points[index] + outgoing * radius;

            AddStraightMovementPoints(current, entry);

            Vector3 control1 =
                entry + incoming * radius * bezierControlFactor;

            Vector3 control2 =
                exit - outgoing * radius * bezierControlFactor;

            for (int sample = 1;
                 sample <= turnCurveResolution;
                 sample++)
            {
                float t = sample / (float)turnCurveResolution;
                float oneMinusT = 1f - t;

                Vector3 point =
                    oneMinusT * oneMinusT * oneMinusT * entry +
                    3f * oneMinusT * oneMinusT * t * control1 +
                    3f * oneMinusT * t * t * control2 +
                    t * t * t * exit;

                AddMovementPoint(point);
            }

            current = exit;
        }

        AddStraightMovementPoints(current, points[points.Count - 1]);
    }

    private void AddStraightMovementPoints(Vector3 start, Vector3 end)
    {
        float distance = Vector3.Distance(start, end);

        float maximumStep =
            Mathf.Max(0.1f, gridManager.CellSize * 0.5f);

        int steps =
            Mathf.Max(1, Mathf.CeilToInt(distance / maximumStep));

        for (int i = 1; i <= steps; i++)
        {
            float t = i / (float)steps;
            AddMovementPoint(Vector3.Lerp(start, end, t));
        }
    }

    private void AddMovementPoint(Vector3 point)
    {
        if (movementWaypoints.Count > 0 &&
            Vector3.Distance(
                movementWaypoints[movementWaypoints.Count - 1],
                point
            ) < 0.01f)
        {
            return;
        }

        movementWaypoints.Add(point);
    }

    private void ArriveAtHoldingPoint()
    {
        currentState = DepartureState.AtHoldingPoint;
        retryTimer = 0f;

        debugStatus =
            $"At safe holding point for {debugSelectedRunway}. " +
            "Waiting for runway clearance.";

        Log(
            $"AIRCRAFT AT SAFE DEPARTURE HOLDING POINT | " +
            $"Aircraft: {name} | Runway: {debugSelectedRunway} | " +
            $"Holding cell: {holdingCell}",
            this
        );
    }

    private float CalculateSidewindComponentKnots(Vector3 direction)
    {
        Vector3 windFrom = weather.WindFromDirection;
        windFrom.y = 0f;
        direction.y = 0f;

        if (windFrom.sqrMagnitude < 0.0001f ||
            direction.sqrMagnitude < 0.0001f)
        {
            return 0f;
        }

        windFrom.Normalize();
        direction.Normalize();

        float alignment =
            Mathf.Clamp01(
                Mathf.Abs(Vector3.Dot(direction, windFrom))
            );

        return weather.windSpeedKnots *
               Mathf.Sqrt(Mathf.Max(0f, 1f - alignment * alignment));
    }

    private string HeadingName(Vector3 direction)
    {
        float heading = Mathf.Repeat(
            Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg,
            360f
        );

        string cardinal;

        if (heading >= 315f || heading < 45f)
            cardinal = "North";
        else if (heading < 135f)
            cardinal = "East";
        else if (heading < 225f)
            cardinal = "South";
        else
            cardinal = "West";

        return $"{cardinal} ({heading:F0}°)";
    }

    private void LogWaitingMessage(string message)
    {
        debugStatus = message;

        if (hasLoggedWaitingMessage)
            return;

        hasLoggedWaitingMessage = true;

        LogWarning(
            $"{name}: Hobby departure taxi waiting. {message}",
            this
        );
    }

    private void OnDestroy()
    {
        if (trafficManager == null)
            return;

        trafficManager.ReleaseRunwayLineUpReservation(this);
        trafficManager.ReleaseDepartureReservation(this);
    }

    [ContextMenu("Debug/Select Runway And Start Taxi")]
    private void DebugSelectDepartureRunway()
    {
        TrySelectDepartureRunway();
    }

    private void Log(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.Log(message, context); else Debug.Log(message);
    }

    private void LogWarning(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message);
    }

    private void LogError(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogError(message, context); else Debug.LogError(message);
    }

}