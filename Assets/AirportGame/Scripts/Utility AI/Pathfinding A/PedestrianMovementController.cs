using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Moves a pedestrian along routes produced by the shared PedestrianPathfinder.
/// Also applies lightweight local separation from other active pedestrians.
/// </summary>
[DisallowMultipleComponent]
public class PedestrianMovementController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;

    private static readonly List<PedestrianMovementController> NearbyPedestrians =
        new List<PedestrianMovementController>(16);

    [Header("Pathfinding")]
    [SerializeField] private PedestrianPathfinder pathfinder;
    [Tooltip("How long a pedestrian may remain blocked before its current route is recalculated.")]
    [Min(0.1f)]
    [SerializeField] private float blockedPathRecalculationInterval = 2f;
    private PedestrianAccessProfile accessProfile;
    private int pathRequestVersion;
    private bool hasQueuedPathRequest;
    private PedestrianPathfinder.PathRequestPriority pendingWorldRetryPriority =
        PedestrianPathfinder.PathRequestPriority.Normal;

    internal PedestrianAccessProfile PathAccessProfile => AccessProfile;

    private PedestrianAccessProfile AccessProfile
    {
        get
        {
            if (accessProfile == null)
                accessProfile = GetComponent<PedestrianAccessProfile>();

            if (accessProfile == null)
                accessProfile = gameObject.AddComponent<PedestrianAccessProfile>();

            return accessProfile;
        }
    }

    [Header("Movement")]
    [Min(0.1f)]
    [SerializeField] private float movementSpeed = 1.5f;
    [SerializeField] private Vector2 individualSpeedMultiplierRange = new Vector2(0.9f, 1.1f);
    [Min(0.1f)]
    [SerializeField] private float acceleration = 5f;
    [Min(0.1f)]
    [SerializeField] private float deceleration = 3f;
    [Min(0.1f)]
    [SerializeField] private float slowdownDistance = 0.8f;
    [Min(1f)]
    [SerializeField] private float rotationSpeed = 540f;
    [Min(0.01f)]
    [SerializeField] private float waypointArrivalDistance = 0.08f;

    [Header("Pedestrian Avoidance")]
    [SerializeField] private bool avoidOtherPedestrians = true;
    [Min(0f)]
    [SerializeField] private float avoidanceRadius = 0.65f;
    [Range(0f, 1f)]
    [SerializeField] private float avoidanceStrength = 0.25f;
    [Min(0.1f)]
    [SerializeField] private float avoidanceResponse = 3.5f;

    [Header("Runtime")]
    [SerializeField] private bool isMoving;
    [SerializeField] private string movementStatus = "Idle";
    [SerializeField] private int currentWaypointIndex;
    [SerializeField] private int waypointCount;

    private readonly List<Vector3> movementPath = new List<Vector3>();
    private static readonly List<Vector3> EmptyCalculatedPath = new List<Vector3>(0);

    private struct TravelEstimateCacheEntry
    {
        public float CachedAt;
        public Vector3 StartPosition;
        public Vector3 TargetPosition;
        public float TravelTime;
    }

    // These caches are per pedestrian because route reachability depends on
    // this pedestrian's position and access profile. All AI systems using
    // this controller share the same recent estimates.
    private readonly Dictionary<InteractionProvider, TravelEstimateCacheEntry>
        providerTravelEstimateCache =
            new Dictionary<InteractionProvider, TravelEstimateCacheEntry>();

    private readonly Dictionary<Vector3Int, TravelEstimateCacheEntry>
        destinationTravelEstimateCache =
            new Dictionary<Vector3Int, TravelEstimateCacheEntry>();

    private const float TravelEstimateCacheLifetime = 1.5f;
    private const float TravelEstimateStartMovementThreshold = 0.75f;
    private const float TravelEstimateTargetMovementThreshold = 0.25f;
    private Vector3 destination;
    private float movementHeight;
    private float lastWalkableHeight;
    private float individualSpeedMultiplier = 1f;
    private float currentSpeed;
    private float pendingMovementTime;
    private float blockedMovementTime;
    private string lastMovementRejectionReason;
    private InteractionProvider pendingInteractionRetryProvider;
    private Vector3 pendingWorldRetryDestination;
    private bool hasPendingWorldRetry;
    private float pendingInteractionRetryTime;
    private Vector3 currentAvoidanceOffset;
    private Collider[] alignmentColliders;
    private Renderer[] alignmentRenderers;
    private InteractionProvider lastApproachProvider;
    private Vector3 lastApproachPosition;
    private PlacedBuilding allowedStartFootprint;
    private PlacedBuilding allowedTargetFootprint;

    public bool IsMoving => isMoving;
    public bool IsPathPending => hasQueuedPathRequest;
    public bool HasPath => movementPath.Count > 0;
    public bool HasArrived => movementStatus == "Arrived";
    public string MovementStatus => movementStatus;
    public float CurrentSpeed => currentSpeed;
    public Vector3 Destination => destination;
    public int CurrentWaypointIndex => currentWaypointIndex;
    public int WaypointCount => waypointCount;
    public IReadOnlyList<Vector3> MovementPath => movementPath;

    public event Action Arrived;
    public event Action PathFailed;

    private void OnEnable()
    {
        UtilityAISpatialRegistry<PedestrianMovementController>.Register(this);
        individualSpeedMultiplier = UnityEngine.Random.Range(
            individualSpeedMultiplierRange.x,
            individualSpeedMultiplierRange.y);
        currentSpeed = 0f;
    }

    private void OnDisable()
    {
        if (pathfinder != null)
            pathfinder.CancelQueuedRequest(this);
        pathRequestVersion++;
        hasQueuedPathRequest = false;
        UtilityAISpatialRegistry<PedestrianMovementController>.Unregister(this);
    }

    private void Awake()
    {
        ResolvePathfinder();
        accessProfile = AccessProfile;
        movementHeight = transform.position.y;
        lastWalkableHeight = movementHeight;
        alignmentColliders = GetComponentsInChildren<Collider>(true);
        alignmentRenderers = GetComponentsInChildren<Renderer>(true);
    }

    private void Update()
    {
        UtilityAISpatialRegistry<PedestrianMovementController>.UpdatePosition(this);

        if (isMoving)
            UpdateMovement();
        else
            UpdatePendingInteractionRetry();
    }

    private void UpdatePendingInteractionRetry()
    {
        if (pendingInteractionRetryProvider == null && !hasPendingWorldRetry)
            return;

        if (pendingInteractionRetryProvider != null &&
            !pendingInteractionRetryProvider.isActiveAndEnabled)
        {
            pendingInteractionRetryProvider = null;
            pendingInteractionRetryTime = 0f;
            return;
        }

        pendingInteractionRetryTime += GameTimeManager.SimulationDeltaTime;
        if (pendingInteractionRetryTime < blockedPathRecalculationInterval)
            return;

        // Consume one retry interval, but retain any accumulated simulation-time
        // backlog. At high speed, only one retry is issued per rendered frame.
        pendingInteractionRetryTime -= blockedPathRecalculationInterval;
        if (pathfinder != null)
            pathfinder.RecordDiagnosticRetry();

        if (hasPendingWorldRetry)
        {
            Vector3 retryDestination = pendingWorldRetryDestination;
            hasPendingWorldRetry = false;
            bool retryStarted = MoveToWithRetryQueued(
                retryDestination,
                pendingWorldRetryPriority);
            Log(
                $"[PedestrianMovementController] Queue/destination path retry for '{name}'. " +
                $"destination={retryDestination}; result={(retryStarted && isMoving ? "path found" : movementStatus)}.",
                this);
            return;
        }

        InteractionProvider provider = pendingInteractionRetryProvider;
        pendingInteractionRetryProvider = null;
        bool interactionRetryStarted = MoveToQueued(
            provider,
            PedestrianPathfinder.PathRequestPriority.Mandatory,
            false);
        Log(
            $"[PedestrianMovementController] Initial path retry for '{name}'. " +
            $"provider={provider.name}; result={(interactionRetryStarted && isMoving ? "path found" : movementStatus)}.",
            this);
    }

    /// <summary>
    /// Places the pedestrian at an interaction's animation anchor while
    /// keeping the bottom of its collider bounds on that anchor.
    /// </summary>
    public void AlignToAnimationPoint(InteractionProvider provider)
    {
        if (provider == null)
            return;

        AlignToPoint(provider.AnimationPosition, provider.AnimationRotation);
    }

    /// <summary>
    /// Returns the pedestrian to the provider's reachable approach point after
    /// an interaction has finished, freeing the object's occupied footprint.
    /// </summary>
    public void AlignToInteractionPoint(InteractionProvider provider)
    {
        if (provider == null)
            return;

        Vector3 approachPosition =
            lastApproachProvider == provider
                ? lastApproachPosition
                : provider.InteractionPosition;

        // Interaction approach positions are already pedestrian-root positions.
        // If no matching approach was recorded (for example, a caller used a
        // nearby-position route), the provider's raw point may be below the floor.
        // Always restore the last known walking height rather than trusting the
        // interaction anchor's Y coordinate.
        approachPosition.y = lastWalkableHeight;
        transform.SetPositionAndRotation(
            approachPosition,
            provider.InteractionRotation);

        movementHeight = transform.position.y;
        UtilityAISpatialRegistry<PedestrianMovementController>.UpdatePosition(this);
    }

    private void AlignToPoint(Vector3 anchorPosition, Quaternion anchorRotation)
    {
        float halfHeight = GetBodyHalfHeight();
        Vector3 rootPosition =
            anchorPosition + anchorRotation * Vector3.up * halfHeight;

        transform.SetPositionAndRotation(rootPosition, anchorRotation);
        movementHeight = transform.position.y;
        UtilityAISpatialRegistry<PedestrianMovementController>.UpdatePosition(this);
    }

    /// <summary>
    /// Aligns the bottom of the pedestrian's visible/physical body with a
    /// supplied ground point while preserving its horizontal position.
    /// </summary>
    public void AlignFeetToGround(Vector3 groundPosition)
    {
        if (alignmentColliders == null || alignmentRenderers == null)
            return;

        bool hasBounds = false;
        Bounds bodyBounds = default;

        if (alignmentColliders != null)
        {
            for (int i = 0; i < alignmentColliders.Length; i++)
            {
                Collider bodyCollider = alignmentColliders[i];
                if (bodyCollider == null || !bodyCollider.enabled || bodyCollider.isTrigger)
                    continue;

                if (!hasBounds)
                {
                    bodyBounds = bodyCollider.bounds;
                    hasBounds = true;
                }
                else
                {
                    bodyBounds.Encapsulate(bodyCollider.bounds);
                }
            }
        }

        if (!hasBounds && alignmentRenderers != null)
        {
            for (int i = 0; i < alignmentRenderers.Length; i++)
            {
                Renderer bodyRenderer = alignmentRenderers[i];
                if (bodyRenderer == null || !bodyRenderer.enabled)
                    continue;

                if (!hasBounds)
                {
                    bodyBounds = bodyRenderer.bounds;
                    hasBounds = true;
                }
                else
                {
                    bodyBounds.Encapsulate(bodyRenderer.bounds);
                }
            }
        }

        if (hasBounds)
        {
            Vector3 position = transform.position;
            position.y += groundPosition.y - bodyBounds.min.y;
            transform.position = position;
        }
        else
        {
            Vector3 position = transform.position;
            position.y = groundPosition.y;
            transform.position = position;
        }

        movementHeight = transform.position.y;
        lastWalkableHeight = movementHeight;
        UtilityAISpatialRegistry<PedestrianMovementController>.UpdatePosition(this);
    }

    private float GetBodyHalfHeight()
    {
        bool hasBounds = false;
        Bounds combinedBounds = default;

        if (alignmentColliders != null)
        {
            for (int i = 0; i < alignmentColliders.Length; i++)
            {
                Collider bodyCollider = alignmentColliders[i];
                if (bodyCollider == null || !bodyCollider.enabled || bodyCollider.isTrigger)
                    continue;

                if (!hasBounds)
                {
                    combinedBounds = bodyCollider.bounds;
                    hasBounds = true;
                }
                else
                {
                    combinedBounds.Encapsulate(bodyCollider.bounds);
                }
            }
        }

        if (!hasBounds && alignmentRenderers != null)
        {
            for (int i = 0; i < alignmentRenderers.Length; i++)
            {
                Renderer bodyRenderer = alignmentRenderers[i];
                if (bodyRenderer == null || !bodyRenderer.enabled)
                    continue;

                if (!hasBounds)
                {
                    combinedBounds = bodyRenderer.bounds;
                    hasBounds = true;
                }
                else
                {
                    combinedBounds.Encapsulate(bodyRenderer.bounds);
                }
            }
        }

        return hasBounds ? combinedBounds.extents.y : 0f;
    }

    /// <summary>
    /// Estimates travel time using the same pathfinder and individual walking
    /// speed used by actual movement. Returns PositiveInfinity when no route exists.
    /// </summary>
    public float EstimateTravelTime(Vector3 worldDestination)
    {
        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
            return float.PositiveInfinity;

        Vector3 start = transform.position;
        Vector3 target = worldDestination;
        target.y = start.y;

        Vector3Int cacheKey = new Vector3Int(
            Mathf.RoundToInt(target.x * 2f),
            0,
            Mathf.RoundToInt(target.z * 2f));

        if (TryGetCachedTravelEstimate(
                destinationTravelEstimateCache,
                cacheKey,
                target,
                out float cachedTravelTime))
        {
            return cachedTravelTime;
        }

        List<Vector3> estimatedPath =
            pathfinder.FindWorldPath(start, target, AccessProfile);

        float travelTime = EstimateTravelTime(start, target, estimatedPath);
        StoreTravelEstimate(
            destinationTravelEstimateCache,
            cacheKey,
            start,
            target,
            travelTime);

        return travelTime;
    
        }
        finally
        {
            PerformanceMonitoringManager.RecordTrackedMethod("PedestrianMovementController.EstimateTravelTime(Vector3)", performanceTimingStart);
        }
    }

    /// <summary>
    /// Estimates travel time to an interaction using the same preferred-point
    /// and fallback-approach selection used by MoveTo(provider).
    /// </summary>
    public float EstimateTravelTime(InteractionProvider provider)
    {
        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
        if (provider == null)
            return float.PositiveInfinity;

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
            return float.PositiveInfinity;

        Vector3 providerTarget = provider.InteractionPosition;
        if (TryGetCachedTravelEstimate(
                providerTravelEstimateCache,
                provider,
                providerTarget,
                out float cachedTravelTime))
        {
            return cachedTravelTime;
        }

        Vector3 selectedDestination;
        List<Vector3> estimatedPath;

        bool foundPath = pathfinder.TryFindBestApproachPath(
            transform.position,
            provider.InteractionPosition,
            provider.transform.position,
            provider.GetComponentInParent<PlacedBuilding>(),
            out selectedDestination,
            out estimatedPath,
            false,
            AccessProfile);

        if (!foundPath)
        {
            StoreTravelEstimate(
                providerTravelEstimateCache,
                provider,
                transform.position,
                providerTarget,
                float.PositiveInfinity);

            return float.PositiveInfinity;
        }

        selectedDestination.y = transform.position.y;
        float travelTime = EstimateTravelTime(
            transform.position,
            selectedDestination,
            estimatedPath);

        StoreTravelEstimate(
            providerTravelEstimateCache,
            provider,
            transform.position,
            providerTarget,
            travelTime);

        return travelTime;
    
        }
        finally
        {
            PerformanceMonitoringManager.RecordTrackedMethod("PedestrianMovementController.EstimateTravelTime(InteractionProvider)", performanceTimingStart);
        }
    }

    private bool TryGetCachedTravelEstimate<TKey>(
        Dictionary<TKey, TravelEstimateCacheEntry> cache,
        TKey key,
        Vector3 targetPosition,
        out float travelTime)
    {
        travelTime = float.PositiveInfinity;

        if (!cache.TryGetValue(key, out TravelEstimateCacheEntry entry))
            return false;

        bool expired =
            Time.unscaledTime - entry.CachedAt > TravelEstimateCacheLifetime;
        bool pedestrianMoved =
            HorizontalDistance(transform.position, entry.StartPosition) >=
            TravelEstimateStartMovementThreshold;
        bool targetMoved =
            HorizontalDistance(targetPosition, entry.TargetPosition) >=
            TravelEstimateTargetMovementThreshold;

        if (expired || pedestrianMoved || targetMoved)
        {
            cache.Remove(key);
            return false;
        }

        travelTime = entry.TravelTime;
        return true;
    }

    private void StoreTravelEstimate<TKey>(
        Dictionary<TKey, TravelEstimateCacheEntry> cache,
        TKey key,
        Vector3 startPosition,
        Vector3 targetPosition,
        float travelTime)
    {
        // Keep the cache bounded if a pedestrian evaluates many unique
        // temporary destinations, such as conversation meeting points.
        if (cache.Count >= 128)
            cache.Clear();

        cache[key] = new TravelEstimateCacheEntry
        {
            CachedAt = Time.unscaledTime,
            StartPosition = startPosition,
            TargetPosition = targetPosition,
            TravelTime = travelTime
        };
    }

    /// <summary>
    /// Fast straight-line travel estimate for utility scoring and queue ordering.
    /// Unlike EstimateTravelTime, this does not invoke A* and is safe to use
    /// while many pedestrians are making decisions in the same frame.
    /// </summary>
    public float EstimateDirectTravelTime(Vector3 worldDestination)
    {
        return EstimateTravelTimeForDistance(
            HorizontalDistance(transform.position, worldDestination));
    }

    private float EstimateTravelTime(
        Vector3 start,
        Vector3 target,
        List<Vector3> estimatedPath)
    {
        if (estimatedPath == null || estimatedPath.Count == 0)
            return float.PositiveInfinity;

        float distance = 0f;
        Vector3 previous = start;

        foreach (Vector3 waypoint in estimatedPath)
        {
            distance += HorizontalDistance(previous, waypoint);
            previous = waypoint;
        }

        distance += HorizontalDistance(previous, target);
        return EstimateTravelTimeForDistance(distance);
    }

    private float EstimateTravelTimeForDistance(float distance)
    {
        float effectiveSpeed =
            Mathf.Max(0.1f, movementSpeed * individualSpeedMultiplier);

        float accelerationTime = effectiveSpeed / Mathf.Max(0.1f, acceleration);
        float accelerationDistance = 0.5f * effectiveSpeed * accelerationTime;

        if (distance <= accelerationDistance)
        {
            return Mathf.Sqrt(
                2f * distance / Mathf.Max(0.1f, acceleration));
        }

        return accelerationTime +
               (distance - accelerationDistance) / effectiveSpeed;
    }

    /// <summary>
    /// Requests a route to a world-space destination.
    /// Returns false if the shared pathfinder cannot find a route.
    /// </summary>
    public bool MoveTo(Vector3 worldDestination)
    {
        return MoveToWorldPosition(worldDestination, true, true);
    }

    /// <summary>
    /// Routes to a destination while allowing the start and destination cells
    /// to be occupied by their associated building (for example a gate or stop).
    /// Occupied cells elsewhere remain blocked.
    /// </summary>
    public bool MoveToAllowingOccupiedEndpoints(
        Vector3 worldDestination,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null)
    {
        return MoveToWorldPosition(
            worldDestination, true, true,
            allowedStartFootprint, allowedTargetFootprint);
    }

    /// <summary>
    /// Queues a route request for the shared pathfinder. The method returns
    /// when the request is accepted; movement begins after the route is calculated.
    /// </summary>
    public bool MoveToQueued(
        Vector3 worldDestination,
        PedestrianPathfinder.PathRequestPriority priority,
        bool allowOccupiedEndpoints = false,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null)
    {
        StopInternal("Waiting for queued route");
        lastApproachProvider = null;

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
        {
            movementStatus = "Pathfinder missing";
            PathFailed?.Invoke();
            return false;
        }

        if (allowOccupiedEndpoints)
        {
            if (allowedStartFootprint == null)
                allowedStartFootprint =
                    pathfinder.GetFootprintAtWorldPosition(transform.position);
            if (allowedTargetFootprint == null)
                allowedTargetFootprint =
                    pathfinder.GetFootprintAtWorldPosition(worldDestination);
        }

        allowedTargetFootprint =
            pathfinder.GetAllowedTargetFootprint(
                worldDestination, allowedTargetFootprint);

        this.allowedStartFootprint = allowedStartFootprint;
        this.allowedTargetFootprint = allowedTargetFootprint;

        Vector3 target = worldDestination;
        target.y = transform.position.y;
        destination = target;

        if (!pathfinder.QueueWorldPath(
                this, pathRequestVersion, target, allowOccupiedEndpoints,
                allowedStartFootprint, allowedTargetFootprint, priority))
        {
            movementStatus = "Path request queue full";
            PathFailed?.Invoke();
            return false;
        }

        hasQueuedPathRequest = true;
        movementStatus = "Waiting for route";
        return true;
    }

    public bool MoveToWithRetryQueued(
        Vector3 worldDestination,
        PedestrianPathfinder.PathRequestPriority priority,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null)
    {
        // Queue positions are part of the screening approach journey. Preserve
        // that temporary access while replacing the passenger's current route.
        bool retainScreeningApproach =
            AccessProfile.CanEnterSecurityAreaForScreening;
        StopInternal("Waiting for queued route");
        if (retainScreeningApproach)
            SetSecurityScreeningApproach(true);
        lastApproachProvider = null;

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
        {
            movementStatus = "Pathfinder missing";
            return false;
        }

        if (allowedStartFootprint == null)
            allowedStartFootprint =
                pathfinder.GetFootprintAtWorldPosition(transform.position);
        if (allowedTargetFootprint == null)
            allowedTargetFootprint =
                pathfinder.GetFootprintAtWorldPosition(worldDestination);

        allowedTargetFootprint =
            pathfinder.GetAllowedTargetFootprint(
                worldDestination, allowedTargetFootprint);

        this.allowedStartFootprint = allowedStartFootprint;
        this.allowedTargetFootprint = allowedTargetFootprint;

        Vector3 target = worldDestination;
        target.y = transform.position.y;
        destination = target;

        if (!pathfinder.QueueWorldPath(
                this, pathRequestVersion, target, true,
                allowedStartFootprint, allowedTargetFootprint,
                priority, true))
        {
            movementStatus = "Path request queue full";
            return false;
        }

        hasQueuedPathRequest = true;
        movementStatus = "Waiting for queued route";
        return true;
    }

    public bool MoveToAllowingOccupiedEndpointsQueued(
        Vector3 worldDestination,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null,
        PedestrianPathfinder.PathRequestPriority priority =
            PedestrianPathfinder.PathRequestPriority.Mandatory)
    {
        return MoveToQueued(
            worldDestination, priority, true,
            allowedStartFootprint, allowedTargetFootprint);
    }

    /// <summary>
    /// Starts a straight-line movement segment between nearby, deliberately
    /// connected interaction points. Each movement step still uses the normal
    /// walkability, door/security and pedestrian-avoidance checks. If blocked
    /// for long enough, the normal movement retry recalculates an A* route.
    /// </summary>
    public bool MoveDirectTo(
        Vector3 worldDestination,
        PlacedBuilding allowedTargetBuilding = null)
    {
        bool retainScreeningApproach =
            AccessProfile.CanEnterSecurityAreaForScreening;
        StopInternal("Starting direct movement");
        if (retainScreeningApproach)
            SetSecurityScreeningApproach(true);

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
        {
            movementStatus = "Pathfinder missing";
            return false;
        }

        allowedStartFootprint =
            pathfinder.GetFootprintAtWorldPosition(transform.position);
        allowedTargetFootprint =
            pathfinder.GetAllowedTargetFootprint(
                worldDestination,
                allowedTargetBuilding != null
                    ? allowedTargetBuilding
                    : pathfinder.GetFootprintAtWorldPosition(worldDestination));

        Vector3 target = worldDestination;
        target.y = transform.position.y;
        lastApproachProvider = null;
        return StartMovement(target, EmptyCalculatedPath);
    }

    /// <summary>
    /// Starts a direct, locally validated movement segment to a provider's
    /// configured interaction point. A* remains the automatic fallback if
    /// local movement checks find the straight segment obstructed.
    /// </summary>
    public bool MoveDirectToInteraction(InteractionProvider provider)
    {
        StopInternal("Starting direct interaction movement");
        lastApproachProvider = null;

        if (provider == null)
        {
            movementStatus = "Interaction provider missing";
            return false;
        }

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
        {
            movementStatus = "Pathfinder missing";
            return false;
        }

        PassengerJourneyServicePoint servicePoint =
            provider.GetComponent<PassengerJourneyServicePoint>();
        bool isScreeningProvider = servicePoint != null &&
            (servicePoint.Role == PassengerJourneyStationRole.LuggageSecurity ||
             servicePoint.Role == PassengerJourneyStationRole.BodySecurity);
        SetSecurityScreeningApproach(isScreeningProvider);

        Vector3 target = provider.InteractionPosition;
        target.y = transform.position.y;
        PlacedBuilding targetBuilding =
            provider.GetComponentInParent<PlacedBuilding>();

        allowedStartFootprint =
            pathfinder.GetFootprintAtWorldPosition(transform.position);
        allowedTargetFootprint =
            pathfinder.GetAllowedTargetFootprint(target, targetBuilding);
        lastApproachProvider = provider;
        lastApproachPosition = target;

        return StartMovement(target, EmptyCalculatedPath);
    }

    /// <summary>
    /// Queues an interaction approach. A failed non-notifying request is
    /// retained for the existing timed retry mechanism.
    /// </summary>
    public bool MoveToQueued(
        InteractionProvider provider,
        PedestrianPathfinder.PathRequestPriority priority,
        bool notifyOnFailure = true)
    {
        StopInternal("Waiting for queued interaction route");
        lastApproachProvider = null;

        if (provider == null)
        {
            movementStatus = "Interaction provider missing";
            if (notifyOnFailure)
                PathFailed?.Invoke();
            return false;
        }

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
        {
            movementStatus = "Pathfinder missing";
            if (notifyOnFailure)
                PathFailed?.Invoke();
            return false;
        }

        PassengerJourneyServicePoint servicePoint =
            provider.GetComponent<PassengerJourneyServicePoint>();
        bool isScreeningProvider = servicePoint != null &&
            (servicePoint.Role == PassengerJourneyStationRole.LuggageSecurity ||
             servicePoint.Role == PassengerJourneyStationRole.BodySecurity);
        SetSecurityScreeningApproach(isScreeningProvider);

        if (!pathfinder.QueueInteractionPath(
                this, pathRequestVersion, provider, priority, notifyOnFailure))
        {
            SetSecurityScreeningApproach(false);
            movementStatus = "Path request queue full";
            if (notifyOnFailure)
                PathFailed?.Invoke();
            return false;
        }

        hasQueuedPathRequest = true;
        movementStatus = "Waiting for interaction route";
        return true;
    }

    public bool MoveToNearbyQueued(
        Vector3 preferredWorld,
        Vector3 approachAnchorWorld,
        PlacedBuilding targetBuilding,
        PedestrianPathfinder.PathRequestPriority priority)
    {
        StopInternal("Waiting for queued approach route");
        lastApproachProvider = null;

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
        {
            movementStatus = "Pathfinder missing";
            PathFailed?.Invoke();
            return false;
        }

        PlacedBuilding approachFootprint = targetBuilding != null
            ? targetBuilding
            : pathfinder.GetFootprintAtWorldPosition(approachAnchorWorld);

        if (!pathfinder.QueueNearbyApproachPath(
                this, pathRequestVersion, preferredWorld,
                approachAnchorWorld, approachFootprint, priority))
        {
            movementStatus = "Path request queue full";
            PathFailed?.Invoke();
            return false;
        }

        allowedTargetFootprint = approachFootprint;
        destination = preferredWorld;
        hasQueuedPathRequest = true;
        movementStatus = "Waiting for nearby approach route";
        return true;
    }

    internal bool IsQueuedPathRequestCurrent(int requestToken)
    {
        return requestToken == pathRequestVersion;
    }

    internal void CompleteQueuedPathRequest(
        int requestToken,
        PedestrianPathfinder.QueuedPathType requestType,
        Vector3 requestedTarget,
        Vector3 selectedDestination,
        InteractionProvider provider,
        PlacedBuilding startFootprint,
        PlacedBuilding targetFootprint,
        List<Vector3> calculatedPath,
        bool foundPath,
        bool notifyOnFailure,
        bool retryOnFailure,
        PedestrianPathfinder.PathRequestPriority priority)
    {
        if (requestToken != pathRequestVersion)
            return;

        hasQueuedPathRequest = false;
        if (!foundPath || calculatedPath == null || calculatedPath.Count == 0)
        {
            // Keep screening-approach permission while a queue-position route
            // is pending retry; other failed routes still clear it.
            if (requestType != PedestrianPathfinder.QueuedPathType.World ||
                !retryOnFailure)
            {
                SetSecurityScreeningApproach(false);
            }

            movementStatus = "No path found";
            if (retryOnFailure)
            {
                if (requestType == PedestrianPathfinder.QueuedPathType.Interaction &&
                    provider != null)
                {
                    pendingInteractionRetryProvider = provider;
                }
                else
                {
                    pendingWorldRetryDestination = requestedTarget;
                    pendingWorldRetryPriority = priority;
                    hasPendingWorldRetry = true;
                    pendingInteractionRetryProvider = null;
                }

                pendingInteractionRetryTime = 0f;
                return;
            }

            if (notifyOnFailure)
                PathFailed?.Invoke();
            return;
        }

        selectedDestination.y = transform.position.y;
        if (requestType == PedestrianPathfinder.QueuedPathType.Interaction)
        {
            allowedStartFootprint =
                pathfinder.GetFootprintAtWorldPosition(transform.position);
            allowedTargetFootprint =
                pathfinder.GetAllowedTargetFootprint(
                    selectedDestination,
                    provider != null
                        ? provider.GetComponentInParent<PlacedBuilding>()
                        : targetFootprint);
            lastApproachProvider = provider;
            lastApproachPosition = selectedDestination;
        }
        else
        {
            allowedStartFootprint = startFootprint != null
                ? startFootprint
                : pathfinder.GetFootprintAtWorldPosition(transform.position);
            allowedTargetFootprint = targetFootprint;
        }

        StartMovement(selectedDestination, calculatedPath);
    }

    /// <summary>
    /// Attempts a route without raising PathFailed when the initial route
    /// cannot be calculated. The caller owns handling the false result.
    /// Runtime movement failures continue to use the normal event.
    /// </summary>
    public bool TryMoveTo(Vector3 worldDestination)
    {
        return MoveToWorldPosition(worldDestination, false, true);
    }

    /// <summary>
    /// Starts a route, or keeps the destination pending and retries if no
    /// initial route is available. Intended for queue positions that may
    /// become reachable as nearby pedestrians move.
    /// </summary>
    public bool MoveToWithRetry(Vector3 worldDestination)
    {
        return MoveToWorldPosition(
            worldDestination, false, true,
            retryOnImmediateFailure: true);
    }

    private bool MoveToWorldPosition(
        Vector3 worldDestination,
        bool notifyOnImmediateFailure,
        bool allowOccupiedEndpoints,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null,
        bool retryOnImmediateFailure = false)
    {
        StopInternal("Calculating route");
        lastApproachProvider = null;
        this.allowedStartFootprint = allowedStartFootprint;
        this.allowedTargetFootprint = allowedTargetFootprint;

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
        {
            movementStatus = "Pathfinder missing";
            if (notifyOnImmediateFailure)
                PathFailed?.Invoke();
            return false;
        }

        // Resolve both endpoint buildings once per route. The pathfinder
        // allows their complete grid footprints, while all other occupied
        // cells and all crossed wall/door edges remain normally validated.
        if (allowOccupiedEndpoints)
        {
            if (allowedStartFootprint == null)
                allowedStartFootprint =
                    pathfinder.GetFootprintAtWorldPosition(transform.position);
            if (allowedTargetFootprint == null)
                allowedTargetFootprint =
                    pathfinder.GetFootprintAtWorldPosition(worldDestination);
        }

        // Keep runtime steering permissions consistent with the actual route
        // destination. A nearby building is not traversable just because it
        // was supplied as the destination's associated footprint.
        allowedTargetFootprint =
            pathfinder.GetAllowedTargetFootprint(
                worldDestination, allowedTargetFootprint);

        this.allowedStartFootprint = allowedStartFootprint;
        this.allowedTargetFootprint = allowedTargetFootprint;

        Vector3 target = worldDestination;
        target.y = transform.position.y;

        List<Vector3> calculatedPath =
            pathfinder.FindWorldPath(
                transform.position, target, AccessProfile, allowOccupiedEndpoints,
                allowedStartFootprint, allowedTargetFootprint);

        if (calculatedPath == null || calculatedPath.Count == 0)
        {
            movementStatus = "No path found";
            if (retryOnImmediateFailure)
            {
                pendingWorldRetryDestination = target;
                hasPendingWorldRetry = true;
                pendingInteractionRetryProvider = null;
                pendingInteractionRetryTime = 0f;
                return true;
            }

            if (notifyOnImmediateFailure)
                PathFailed?.Invoke();
            return false;
        }

        return StartMovement(target, calculatedPath);
    }

    /// <summary>
    /// Attempts to reach a world-space target, searching nearby walkable
    /// approach cells when the preferred destination is blocked or unreachable.
    /// </summary>
    public bool TryMoveToNearby(
        Vector3 preferredWorld,
        Vector3 approachAnchorWorld,
        PlacedBuilding targetBuilding = null)
    {
        StopInternal("Calculating nearby approach route");
        lastApproachProvider = null;
        allowedStartFootprint = null;
        allowedTargetFootprint = targetBuilding;

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
        {
            movementStatus = "Pathfinder missing";
            return false;
        }

        // TryMoveToNearby represents a physical approach destination, not an
        // InteractionPoint. Permit the associated building footprint as transit
        // space even when the selected approach cell is just outside it.
        PlacedBuilding approachFootprint = targetBuilding != null
            ? targetBuilding
            : pathfinder.GetFootprintAtWorldPosition(approachAnchorWorld);

        Vector3 selectedDestination;
        List<Vector3> calculatedPath;

        bool foundPath = pathfinder.TryFindBestApproachPath(
            transform.position,
            preferredWorld,
            approachAnchorWorld,
            approachFootprint,
            out selectedDestination,
            out calculatedPath,
            true,
            AccessProfile,
            false,
            true);

        if (!foundPath)
        {
            movementStatus = "No nearby approach path found";
            return false;
        }

        selectedDestination.y = transform.position.y;
        allowedStartFootprint =
            pathfinder.GetFootprintAtWorldPosition(transform.position);
        allowedTargetFootprint = approachFootprint;

        Log(
            $"PedestrianMovementController {name}: Selected nearby approach " +
            $"point {selectedDestination} for preferred target {preferredWorld}.",
            this);

        return StartMovement(selectedDestination, calculatedPath);
    }

    /// <summary>
    /// Walks to an interaction provider. The configured InteractionPoint is
    /// preferred; the pathfinder only searches surrounding footprint cells
    /// when that point cannot be reached.
    /// </summary>
    public bool MoveTo(InteractionProvider provider)
    {
        return MoveToInteraction(provider, true);
    }

    /// <summary>
    /// Attempts to reach an interaction without raising PathFailed for an
    /// immediate route-calculation failure. The caller handles the false result.
    /// </summary>
    public bool TryMoveTo(InteractionProvider provider)
    {
        return MoveToInteraction(provider, false);
    }

    private bool MoveToInteraction(
        InteractionProvider provider,
        bool notifyOnImmediateFailure)
    {
        StopInternal("Calculating interaction route");
        lastApproachProvider = null;

        if (provider == null)
        {
            movementStatus = "Interaction provider missing";
            if (notifyOnImmediateFailure)
                PathFailed?.Invoke();
            return false;
        }

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
        {
            movementStatus = "Pathfinder missing";
            if (notifyOnImmediateFailure)
                PathFailed?.Invoke();
            return false;
        }

        PlacedBuilding targetBuilding =
            provider.GetComponentInParent<PlacedBuilding>();
        PassengerJourneyServicePoint servicePoint =
            provider.GetComponent<PassengerJourneyServicePoint>();
        bool isBodySecurityProvider = servicePoint != null &&
            servicePoint.Role == PassengerJourneyStationRole.BodySecurity;
        SetSecurityScreeningApproach(isBodySecurityProvider);

        Vector3 selectedDestination;
        List<Vector3> calculatedPath;

        Vector3 preferredInteractionPosition = provider.InteractionPosition;
        bool logBoardingDeskRoute =
            provider.name.IndexOf("Boarding", StringComparison.OrdinalIgnoreCase) >= 0;

        if (logBoardingDeskRoute)
        {
            Debug.Log(
                $"[PedestrianMovementController] Boarding Desk route request. " +
                $"pedestrian={name} start={transform.position}; provider={provider.name} " +
                $"providerTransform={provider.transform.position}; " +
                $"hasExplicitInteractionPoint={provider.HasExplicitInteractionPoint}; " +
                $"interactionPoint={preferredInteractionPosition}; " +
                $"building={(targetBuilding != null ? targetBuilding.name : "none")} " +
                $"origin={(targetBuilding != null ? targetBuilding.Origin.ToString() : "n/a")} " +
                $"size={(targetBuilding != null ? $"{targetBuilding.Width}x{targetBuilding.Depth}" : "n/a")}.");
        }

        bool foundPath = pathfinder.TryFindBestApproachPath(
            transform.position,
            preferredInteractionPosition,
            provider.transform.position,
            targetBuilding,
            out selectedDestination,
            out calculatedPath,
            true,
            AccessProfile,
            logBoardingDeskRoute);

        if (!foundPath)
        {
            SetSecurityScreeningApproach(false);
            movementStatus = "No interaction approach path found";

            // TryMoveTo is used by mandatory interactions that retain their
            // reservation while movement is pending. Keep the provider and
            // retry the approach calculation after the configured interval.
            if (!notifyOnImmediateFailure)
            {
                pendingInteractionRetryProvider = provider;
                pendingInteractionRetryTime = 0f;
                return true;
            }

            PathFailed?.Invoke();
            return false;
        }

        selectedDestination.y = transform.position.y;
        allowedStartFootprint =
            pathfinder.GetFootprintAtWorldPosition(transform.position);
        allowedTargetFootprint =
            pathfinder.GetAllowedTargetFootprint(selectedDestination, targetBuilding);
        lastApproachProvider = provider;
        lastApproachPosition = selectedDestination;

        if (logBoardingDeskRoute)
        {
            Debug.Log(
                $"[PedestrianMovementController] Boarding Desk route selected. " +
                $"pedestrian={name} destination={selectedDestination}; " +
                $"pathPoints={calculatedPath.Count}; " +
                $"first={(calculatedPath.Count > 0 ? calculatedPath[0].ToString() : "none")}; " +
                $"last={(calculatedPath.Count > 0 ? calculatedPath[calculatedPath.Count - 1].ToString() : "none")}.");
        }

        return StartMovement(selectedDestination, calculatedPath);
    }

    public bool IsAtInteractionApproach(InteractionProvider provider)
    {
        return provider != null &&
               lastApproachProvider == provider &&
               !isMoving &&
               movementStatus == "Arrived" &&
               HorizontalDistance(transform.position, lastApproachPosition) <= 0.12f;
    }

    private bool StartMovement(
        Vector3 worldDestination,
        List<Vector3> calculatedPath)
    {
        destination = worldDestination;
        pendingMovementTime = 0f;
        movementHeight = transform.position.y;
        lastWalkableHeight = movementHeight;
        destination.y = movementHeight;

        for (int i = 0; i < calculatedPath.Count; i++)
        {
            Vector3 waypoint = calculatedPath[i];
            waypoint.y = movementHeight;

            if (movementPath.Count == 0 ||
                HorizontalDistance(
                    movementPath[movementPath.Count - 1],
                    waypoint) > 0.001f)
            {
                movementPath.Add(waypoint);
            }
        }

        // Grid waypoints guide the route, but the final destination is a
        // world-space target (for example an exact queue slot). Never treat
        // proximity to the last grid-cell centre as arrival at that target.
        if (movementPath.Count == 0 ||
            HorizontalDistance(
                movementPath[movementPath.Count - 1],
                destination) > 0.001f)
        {
            movementPath.Add(destination);
        }

        currentWaypointIndex = 0;
        waypointCount = movementPath.Count;

        SkipReachedWaypoints();

        isMoving = currentWaypointIndex < movementPath.Count;

        if (!isMoving)
        {
            CompleteMovement();
            return true;
        }

        movementStatus = "Moving";
        return true;
    }

    /// <summary>
    /// Stops movement and discards the current route.
    /// </summary>
    public void Stop()
    {
        StopInternal("Stopped");
    }

    /// <summary>
    /// Recalculates the route to the current destination from the current position.
    /// </summary>
    public bool RecalculatePath()
    {
        if (!isMoving ||
            movementStatus == "Idle" ||
            movementStatus == "Stopped" ||
            movementStatus == "Arrived")
        {
            return false;
        }

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder == null)
            return false;

        Vector3 currentPosition = transform.position;
        Vector3 currentDestination = destination;
        currentDestination.y = currentPosition.y;

        PlacedBuilding currentStartFootprint =
            pathfinder.GetFootprintAtWorldPosition(currentPosition);

        List<Vector3> recalculatedPath = pathfinder.FindWorldPath(
            currentPosition,
            currentDestination,
            AccessProfile,
            true,
            currentStartFootprint,
            allowedTargetFootprint);

        if (recalculatedPath == null || recalculatedPath.Count == 0)
        {
            movementStatus = "Blocked - no replacement path found";
            return false;
        }

        // StartMovement appends waypoints, so discard the obsolete route
        // before installing the newly calculated one. Preserve the temporary
        // screening approach permission across this internal route replacement.
        bool retainScreeningApproach =
            AccessProfile.CanEnterSecurityAreaForScreening;
        StopInternal("Installing recalculated route");
        if (retainScreeningApproach)
            SetSecurityScreeningApproach(true);

        allowedStartFootprint = currentStartFootprint;
        StartMovement(currentDestination, recalculatedPath);
        return true;
    }

    public void SetSecurityScreeningApproach(bool allowed)
    {
        AccessProfile.SetSecurityScreeningApproach(allowed);
        InvalidateTravelEstimateCaches();
    }

    public void SetScreeningExitTransit(bool allowed)
    {
        AccessProfile.SetScreeningExitTransit(allowed);
        InvalidateTravelEstimateCaches();
    }

    /// <summary>
    /// Keeps the temporary screening-exit permission only while the pedestrian
    /// is physically inside the Security Zone after leaving the scanner.
    /// </summary>
    public void CompleteScreeningExitAtCurrentPosition()
    {
        if (!AccessProfile.CanCompleteScreeningExit)
            return;

        if (pathfinder == null)
            ResolvePathfinder();

        if (pathfinder != null &&
            pathfinder.TryGetSecurityAreaAtWorldPosition(
                transform.position, out SecurityArea currentArea) &&
            currentArea == SecurityArea.Security)
        {
            return;
        }

        SetScreeningExitTransit(false);
    }

    public void InvalidateTravelEstimateCaches()
    {
        providerTravelEstimateCache.Clear();
        destinationTravelEstimateCache.Clear();
    }

    public bool CanAccessSecurityAreaAtWorldPosition(
        Vector3 worldPosition,
        bool allowScreeningApproach = false)
    {
        if (pathfinder == null)
            ResolvePathfinder();

        return pathfinder == null ||
               pathfinder.IsSecurityAreaAccessibleAtWorldPosition(
                   worldPosition, AccessProfile, allowScreeningApproach);
    }

    private void ResolvePathfinder()
    {
        if (pathfinder == null)
            pathfinder = FindAnyObjectByType<PedestrianPathfinder>();
    }

    private void UpdateMovement()
    {
        // Keep movement steps small enough for reliable walkable-grid and
        // local-avoidance checks, even when simulation time advances quickly.
        const float maximumSimulationStep = 0.2f;
        // The larger step budget preserves high-speed catch-up capacity while
        // retaining the finer movement and path-validation granularity.
        const int maximumMovementStepsPerFrame = 512;

        SimulationMovementUtility.AccumulateTime(
            ref pendingMovementTime,
            GameTimeManager.SimulationDeltaTime);

        int movementSteps = 0;
        while (isMoving &&
               movementSteps < maximumMovementStepsPerFrame &&
               SimulationMovementUtility.TryConsumeStep(
                   ref pendingMovementTime,
                   maximumSimulationStep,
                   out float step))
        {
            if (!UpdateMovementStep(step))
            {
                // Do not bank time while blocked; otherwise the pedestrian
                // could make a large catch-up move when the route clears.
                pendingMovementTime = 0f;
                blockedMovementTime += GameTimeManager.SimulationDeltaTime;

                if (blockedMovementTime >= blockedPathRecalculationInterval)
                {
                    // Preserve elapsed simulation time beyond this retry interval.
                    // Only one retry is issued per rendered frame to bound pathfinding work.
                    blockedMovementTime -= blockedPathRecalculationInterval;
                    bool recalculated = RecalculatePath();
                    Log(
                        $"[PedestrianMovementController] Path retry for '{name}'. " +
                        $"destination={destination}; result={(recalculated ? "new path found" : movementStatus)}; " +
                        $"lastRejectedStep={lastMovementRejectionReason ?? "not recorded"}.",
                        this);
                }

                return;
            }

            blockedMovementTime = 0f;
            movementSteps++;

            SkipReachedWaypoints();

            if (currentWaypointIndex >= movementPath.Count)
            {
                CompleteMovement();
                return;
            }
        }
    }

    private bool UpdateMovementStep(float deltaTime)
    {
        if (currentWaypointIndex >= movementPath.Count)
            return true;

        Vector3 target = movementPath[currentWaypointIndex];
        target.y = movementHeight;

        Vector3 toTarget = target - transform.position;
        toTarget.y = 0f;

        float remainingDistance = toTarget.magnitude;
        Vector3 desiredDirection = remainingDistance > 0.0001f
            ? toTarget / remainingDistance
            : Vector3.zero;

        // Give each pedestrian a slightly different walking pace and ease
        // into movement instead of starting at full speed immediately.
        float targetSpeed = movementSpeed * individualSpeedMultiplier;
        bool approachingFinalDestination =
            currentWaypointIndex == movementPath.Count - 1;

        if (approachingFinalDestination &&
            slowdownDistance > 0f &&
            toTarget.magnitude < slowdownDistance)
        {
            float approachFactor = Mathf.Clamp01(toTarget.magnitude / slowdownDistance);
            targetSpeed *= Mathf.Lerp(0.65f, 1f, approachFactor);
        }

        float speedChange = targetSpeed > currentSpeed ? acceleration : deceleration;
        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            targetSpeed,
            speedChange * deltaTime);

        if (currentSpeed <= 0.001f)
            return true;

        float maximumStepDistance = currentSpeed * deltaTime;
        bool reachesWaypoint = remainingDistance <= maximumStepDistance;

        float avoidanceLerp = 1f - Mathf.Exp(-avoidanceResponse * deltaTime);
        Vector3 movementDirection;
        Vector3 nextPosition;

        if (reachesWaypoint)
        {
            // Finish exactly on the waypoint rather than stepping past it.
            // This is especially important at high simulation speeds, where
            // a single movement step can otherwise exceed the arrival radius.
            movementDirection = desiredDirection;
            nextPosition = target;
            currentAvoidanceOffset = Vector3.zero;
        }
        else
        {
            Vector3 targetAvoidanceOffset = GetAvoidanceOffset(desiredDirection);
            currentAvoidanceOffset = Vector3.Lerp(
                currentAvoidanceOffset,
                targetAvoidanceOffset,
                avoidanceLerp);

            // Keep the steering offset perpendicular to the route direction.
            currentAvoidanceOffset -=
                Vector3.Dot(currentAvoidanceOffset, desiredDirection) * desiredDirection;

            movementDirection =
                (desiredDirection + currentAvoidanceOffset).normalized;
            nextPosition =
                transform.position + movementDirection * maximumStepDistance;
        }

        // Local avoidance may only steer through cells and edges that the
        // pedestrian pathfinder considers traversable. If the sidestep is
        // blocked, fall back to the planned route direction.
        if (pathfinder != null &&
            !pathfinder.CanMoveBetweenWorldPositions(
                transform.position,
                nextPosition,
                destination,
                AccessProfile,
                allowedStartFootprint,
                allowedTargetFootprint))
        {
            currentAvoidanceOffset = Vector3.Lerp(
                currentAvoidanceOffset,
                Vector3.zero,
                avoidanceLerp);

            movementDirection = desiredDirection;
            nextPosition = reachesWaypoint
                ? target
                : transform.position + movementDirection * maximumStepDistance;

            if (!pathfinder.CanMoveBetweenWorldPositions(
                    transform.position,
                    nextPosition,
                    destination,
                    AccessProfile,
                    allowedStartFootprint,
                    allowedTargetFootprint))
            {
                if (logToConsole)
                {
                    lastMovementRejectionReason =
                        $"from={transform.position}, attempted={nextPosition}, " +
                        pathfinder.GetMovementRejectionReason(
                            transform.position,
                            nextPosition,
                            destination,
                            AccessProfile,
                            allowedStartFootprint,
                            allowedTargetFootprint);
                }

                return false;
            }
        }

        lastMovementRejectionReason = null;
        Vector3 previousPosition = transform.position;
        transform.position = nextPosition;
        HandleSecurityAreaTransition(previousPosition, nextPosition);

        if (movementDirection.sqrMagnitude > 0.0001f)
        {
            Quaternion targetRotation =
                Quaternion.LookRotation(movementDirection, Vector3.up);

            transform.rotation = Quaternion.RotateTowards(
                transform.rotation,
                targetRotation,
                rotationSpeed * deltaTime);
        }

        return true;
    }

    private void HandleSecurityAreaTransition(
        Vector3 previousPosition,
        Vector3 nextPosition)
    {
        if (pathfinder == null || AccessProfile == null ||
            !pathfinder.TryGetSecurityAreaAtWorldPosition(
                previousPosition, out SecurityArea previousArea) ||
            !pathfinder.TryGetSecurityAreaAtWorldPosition(
                nextPosition, out SecurityArea nextArea))
        {
            return;
        }

        bool leavingScreeningZone =
            previousArea == SecurityArea.Security &&
            nextArea != SecurityArea.Security &&
            AccessProfile.CanCompleteScreeningExit;

        bool leavingRestrictedArea =
            (previousArea == SecurityArea.Secure ||
             previousArea == SecurityArea.Critical) &&
            nextArea == SecurityArea.Unsecure;

        if (!leavingScreeningZone && !leavingRestrictedArea)
            return;

        if (leavingRestrictedArea)
            AccessProfile.ResetSecurityClearance();
        else if (leavingScreeningZone)
            AccessProfile.SetScreeningExitTransit(false);

        InvalidateTravelEstimateCaches();
    }

    /// <summary>
    /// Adds a small sideways steering force when another pedestrian is nearby.
    /// The forward component is preserved so pedestrians continue progressing
    /// along their planned route instead of being pushed backwards.
    /// </summary>
    private Vector3 GetAvoidanceOffset(Vector3 desiredDirection)
    {
        if (!avoidOtherPedestrians ||
            avoidanceRadius <= 0f ||
            avoidanceStrength <= 0f)
        {
            return Vector3.zero;
        }

        Vector3 separation = Vector3.zero;
        Vector3 ownPosition = transform.position;
        ownPosition.y = 0f;

        UtilityAISpatialRegistry<PedestrianMovementController>.GetNearby(
            ownPosition, avoidanceRadius, NearbyPedestrians);

        for (int i = 0; i < NearbyPedestrians.Count; i++)
        {
            PedestrianMovementController other = NearbyPedestrians[i];
            if (other == null || other == this || !other.isActiveAndEnabled)
                continue;

            Vector3 offset = ownPosition - other.transform.position;
            offset.y = 0f;

            float distance = offset.magnitude;
            if (distance >= avoidanceRadius)
                continue;

            Vector3 awayDirection;

            if (distance > 0.001f)
            {
                awayDirection = offset / distance;
            }
            else
            {
                // If two pedestrians spawn at exactly the same position,
                // make them choose opposite sideways directions.
                float side = GetEntityId() < other.GetEntityId() ? 1f : -1f;
                awayDirection = Vector3.Cross(
                    Vector3.up,
                    desiredDirection) * side;
            }

            float influence = 1f - Mathf.Clamp01(distance / avoidanceRadius);
            separation += awayDirection * influence;
        }

        if (separation.sqrMagnitude <= 0.0001f)
            return Vector3.zero;

        // Prefer sidestepping rather than moving backwards off the route.
        Vector3 lateralSeparation =
            separation - Vector3.Dot(separation, desiredDirection) * desiredDirection;

        if (lateralSeparation.sqrMagnitude <= 0.0001f)
            return Vector3.zero;

        float combinedInfluence = Mathf.Clamp01(separation.magnitude);
        return lateralSeparation.normalized * avoidanceStrength * combinedInfluence;
    }

    private void SkipReachedWaypoints()
    {
        while (currentWaypointIndex < movementPath.Count &&
               HorizontalDistance(
                   transform.position,
                   movementPath[currentWaypointIndex]) <=
               waypointArrivalDistance)
        {
            currentWaypointIndex++;
        }
    }

    private void CompleteMovement()
    {
        isMoving = false;
        pendingMovementTime = 0f;
        blockedMovementTime = 0f;
        currentSpeed = 0f;
        currentAvoidanceOffset = Vector3.zero;
        currentWaypointIndex = movementPath.Count;
        movementStatus = "Arrived";
        SetSecurityScreeningApproach(false);
        Arrived?.Invoke();
    }

    private void StopInternal(string status)
    {
        SetSecurityScreeningApproach(false);
        pathRequestVersion++;
        hasQueuedPathRequest = false;
        if (pathfinder != null)
            pathfinder.CancelQueuedRequest(this);

        isMoving = false;
        pendingMovementTime = 0f;
        blockedMovementTime = 0f;
        pendingInteractionRetryProvider = null;
        hasPendingWorldRetry = false;
        pendingWorldRetryDestination = Vector3.zero;
        pendingWorldRetryPriority = PedestrianPathfinder.PathRequestPriority.Normal;
        pendingInteractionRetryTime = 0f;
        currentSpeed = 0f;
        currentAvoidanceOffset = Vector3.zero;
        movementPath.Clear();
        currentWaypointIndex = 0;
        waypointCount = 0;
        movementStatus = status;
    }

    private static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }

    private void OnValidate()
    {
        blockedPathRecalculationInterval =
            Mathf.Max(0.1f, blockedPathRecalculationInterval);
        movementSpeed = Mathf.Max(0.1f, movementSpeed);
        individualSpeedMultiplierRange.x = Mathf.Max(0.5f, individualSpeedMultiplierRange.x);
        individualSpeedMultiplierRange.y = Mathf.Max(
            individualSpeedMultiplierRange.x,
            individualSpeedMultiplierRange.y);
        acceleration = Mathf.Max(0.1f, acceleration);
        deceleration = Mathf.Max(0.1f, deceleration);
        slowdownDistance = Mathf.Max(0.1f, slowdownDistance);
        rotationSpeed = Mathf.Max(1f, rotationSpeed);
        waypointArrivalDistance =
            Mathf.Max(0.01f, waypointArrivalDistance);
        avoidanceRadius = Mathf.Max(0f, avoidanceRadius);
        avoidanceStrength = Mathf.Clamp01(avoidanceStrength);
        avoidanceResponse = Mathf.Max(0.1f, avoidanceResponse);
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