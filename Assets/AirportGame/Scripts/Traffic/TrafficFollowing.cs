using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Route-aware traffic spacing. Vehicles only follow another vehicle when
/// both routes share the same directed road segment ahead of the follower.
/// No physics queries or collider sensing are used.
/// </summary>
[DisallowMultipleComponent]
public sealed class TrafficFollowing : MonoBehaviour
{
    [Header("Route Following")]
    [Min(0.1f)]
    [Tooltip("Additional bumper-to-bumper safety gap after accounting for both vehicles' BoxColliders.")]
    [SerializeField] private float desiredFollowingDistance = 2.5f;
    [Min(0.1f)]
    [SerializeField] private float routeMatchTolerance = 1.25f;

    [Header("Speed Control")]
    [Min(0f)] [SerializeField] private float acceleration = 4f;
    [Min(0f)] [SerializeField] private float braking = 8f;

    private static readonly HashSet<TrafficFollowing> ActiveVehicles =
        new HashSet<TrafficFollowing>();

    internal static HashSet<TrafficFollowing> ActiveVehiclesForGate =>
        ActiveVehicles;

    private IReadOnlyList<Vector2Int> currentRoute;
    private RoadNetwork roadNetwork;
    private GridManager gridManager;
    private Vector3 previousPosition;
    private VehicleAccessProfile accessProfile;
    private BoxCollider vehicleCollider;

    // Share the dynamic-obstacle registry with pedestrians so they route
    // around moving and parked road vehicles using their collider footprint.
    private GridSurface obstacleGridSurface;
    private Vector2Int registeredObstacleOrigin;
    private int registeredObstacleWidth;
    private int registeredObstacleDepth;
    private bool hasRegisteredVehicleObstacle;

    private Vector3 registeredBoxCenter;
    private Vector3 registeredBoxAxisX;
    private Vector3 registeredBoxAxisZ;
    private float registeredBoxHalfWidth;
    private float registeredBoxHalfDepth;
    private bool hasRegisteredOrientedBox;

    private struct DirectedSegment : System.IEquatable<DirectedSegment>
    {
        public Vector2Int From;
        public Vector2Int To;

        public DirectedSegment(Vector2Int from, Vector2Int to)
        {
            From = from;
            To = to;
        }

        public bool Equals(DirectedSegment other)
        {
            return From == other.From && To == other.To;
        }

        public override bool Equals(object obj)
        {
            return obj is DirectedSegment && Equals((DirectedSegment)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return (From.GetHashCode() * 397) ^ To.GetHashCode();
            }
        }
    }

    private struct RouteSegment
    {
        public Vector3 Start;
        public Vector3 Direction;
        public float Length;
        public float CumulativeStart;
        public DirectedSegment Key;
    }

    // Route geometry is rebuilt only when the route, network, grid or road
    // topology changes. Following checks then reuse world-space segments.
    private Vector2Int[] cachedRouteCells = new Vector2Int[0];
    private List<RouteSegment> cachedSegments = new List<RouteSegment>();
    private HashSet<DirectedSegment> cachedDirectedSegments =
        new HashSet<DirectedSegment>();
    private RoadNetwork cachedRoadNetwork;
    private GridManager cachedGridManager;
    private int cachedTopologyVersion = -1;

    public float CurrentSpeed { get; private set; }
    internal VehicleAccessProfile AccessProfile => accessProfile;
    internal bool IsStationaryForGate =>
        CurrentSpeed <= 0.05f ||
        (transform.position - previousPosition).sqrMagnitude <= 0.0004f;

    private void Awake()
    {
        accessProfile = GetComponent<VehicleAccessProfile>();
        vehicleCollider = GetComponent<BoxCollider>();
        if (vehicleCollider == null)
            vehicleCollider = GetComponentInChildren<BoxCollider>();

        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();
        obstacleGridSurface = FindAnyObjectByType<GridSurface>();
    }

    public string LastRayHitCollider => "None";
    public string LastRayDirection => "Route";
    public float LastRayDistance { get; private set; }
    public string RaycastSummary => "Route-based following; no raycasts.";

    private void OnEnable()
    {
        ActiveVehicles.Add(this);
        previousPosition = transform.position;
    }

    private void OnDisable()
    {
        ActiveVehicles.Remove(this);
        currentRoute = null;
        ReleaseVehicleObstacle();
    }

    private void OnDestroy()
    {
        ReleaseVehicleObstacle();
    }

    private void LateUpdate()
    {
        SynchronizeVehicleObstacle();
        previousPosition = transform.position;
    }

    private void SynchronizeVehicleObstacle()
    {
        if (!isActiveAndEnabled ||
            vehicleCollider == null ||
            !vehicleCollider.enabled)
        {
            ReleaseVehicleObstacle();
            return;
        }

        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();
        if (obstacleGridSurface == null)
            obstacleGridSurface = FindAnyObjectByType<GridSurface>();

        if (gridManager == null || obstacleGridSurface == null)
            return;

        Bounds bounds = vehicleCollider.bounds;
        Vector2Int minCell = gridManager.WorldToGrid(
            new Vector3(bounds.min.x, transform.position.y, bounds.min.z));
        Vector3 gridLocalMax = bounds.max - gridManager.transform.position;
        Vector2Int maxCell = new Vector2Int(
            Mathf.CeilToInt(gridLocalMax.x / gridManager.CellSize) - 1,
            Mathf.CeilToInt(gridLocalMax.z / gridManager.CellSize) - 1);

        int width = maxCell.x - minCell.x + 1;
        int depth = maxCell.y - minCell.y + 1;
        if (width <= 0 || depth <= 0)
            return;

        bool coarseFootprintChanged =
            !hasRegisteredVehicleObstacle ||
            registeredObstacleOrigin != minCell ||
            registeredObstacleWidth != width ||
            registeredObstacleDepth != depth;

        if (coarseFootprintChanged)
        {
            obstacleGridSurface.SetDynamicObstacleArea(
                minCell,
                width,
                depth,
                gameObject);

            // SetDynamicObstacleArea replaces the owner's coarse registration
            // and clears its oriented companion, so it must be re-published.
            hasRegisteredOrientedBox = false;
            registeredObstacleOrigin = minCell;
            registeredObstacleWidth = width;
            registeredObstacleDepth = depth;
            hasRegisteredVehicleObstacle = true;
        }

        // Publish the oriented collider geometry whenever the car has moved
        // or rotated enough to change its footprint. This is separate from
        // the coarse-cell cache because a car can move within one grid cell.
        Transform colliderTransform = vehicleCollider.transform;
        Vector3 colliderScale = colliderTransform.lossyScale;
        Vector3 colliderCenter =
            colliderTransform.TransformPoint(vehicleCollider.center);
        Vector3 colliderAxisX = colliderTransform.right.normalized;
        Vector3 colliderAxisZ = colliderTransform.forward.normalized;
        float colliderHalfWidth =
            Mathf.Abs(vehicleCollider.size.x * colliderScale.x) * 0.5f;
        float colliderHalfDepth =
            Mathf.Abs(vehicleCollider.size.z * colliderScale.z) * 0.5f;

        bool orientedFootprintChanged =
            !hasRegisteredOrientedBox ||
            (colliderCenter - registeredBoxCenter).sqrMagnitude > 0.0001f ||
            Vector3.Dot(colliderAxisX, registeredBoxAxisX) < 0.9999f ||
            Vector3.Dot(colliderAxisZ, registeredBoxAxisZ) < 0.9999f ||
            Mathf.Abs(colliderHalfWidth - registeredBoxHalfWidth) > 0.001f ||
            Mathf.Abs(colliderHalfDepth - registeredBoxHalfDepth) > 0.001f;

        if (orientedFootprintChanged)
        {
            obstacleGridSurface.SetDynamicObstacleBox(
                gameObject,
                colliderCenter,
                colliderAxisX,
                colliderAxisZ,
                colliderHalfWidth,
                colliderHalfDepth);

            registeredBoxCenter = colliderCenter;
            registeredBoxAxisX = colliderAxisX;
            registeredBoxAxisZ = colliderAxisZ;
            registeredBoxHalfWidth = colliderHalfWidth;
            registeredBoxHalfDepth = colliderHalfDepth;
            hasRegisteredOrientedBox = true;
        }
    }

    private void ReleaseVehicleObstacle()
    {
        if (obstacleGridSurface != null && hasRegisteredVehicleObstacle)
            obstacleGridSurface.ReleaseDynamicObstacleOwner(gameObject);

        hasRegisteredVehicleObstacle = false;
        hasRegisteredOrientedBox = false;
        registeredObstacleWidth = 0;
        registeredObstacleDepth = 0;
    }

    /// <summary>
    /// Checks the active RoadTraffic vehicle registry against a box expressed
    /// in the supplied transform's local space. The previous-to-current
    /// movement segment is checked as well, so fast vehicles cannot simply
    /// jump across a small detection zone between rendered frames.
    /// </summary>
    public static bool IsAnyVehicleInsideOrCrossingBox(
        Transform boxTransform,
        Vector3 localCenter,
        Vector3 localSize)
    {
        if (boxTransform == null)
            return false;

        Bounds localBounds = new Bounds(localCenter, localSize);

        foreach (TrafficFollowing vehicle in ActiveVehicles)
        {
            if (vehicle == null ||
                !vehicle.isActiveAndEnabled ||
                !vehicle.gameObject.activeInHierarchy)
            {
                continue;
            }

            Vector3 currentLocalPosition =
                boxTransform.InverseTransformPoint(vehicle.transform.position);

            if (localBounds.Contains(currentLocalPosition))
                return true;

            Vector3 previousLocalPosition =
                boxTransform.InverseTransformPoint(vehicle.previousPosition);

            if (localBounds.Contains(previousLocalPosition))
                return true;

            Vector3 movement =
                currentLocalPosition - previousLocalPosition;

            float movementDistance = movement.magnitude;

            if (movementDistance <= 0.0001f)
                continue;

            Ray movementRay = new Ray(
                previousLocalPosition,
                movement / movementDistance);

            if (localBounds.IntersectRay(
                    movementRay,
                    out float hitDistance) &&
                hitDistance <= movementDistance)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Detects authorised vehicles while also reporting any vehicle occupying
    /// or crossing the box. The latter lets an already-open gate remain open
    /// until the detection zone is clear, even if an unauthorised vehicle
    /// follows closely behind an authorised one.
    /// </summary>
    public static bool IsAnyAuthorizedVehicleInsideOrCrossingBox(
        Transform boxTransform,
        Vector3 localCenter,
        Vector3 localSize,
        IReadOnlyList<AccessGroup> allowedGroups,
        out bool anyVehicleDetected)
    {
        anyVehicleDetected = false;
        if (boxTransform == null)
            return false;

        Bounds localBounds = new Bounds(localCenter, localSize);

        foreach (TrafficFollowing vehicle in ActiveVehicles)
        {
            if (vehicle == null ||
                !vehicle.isActiveAndEnabled ||
                !vehicle.gameObject.activeInHierarchy)
            {
                continue;
            }

            Vector3 currentLocalPosition =
                boxTransform.InverseTransformPoint(vehicle.transform.position);

            bool detected = localBounds.Contains(currentLocalPosition);
            if (!detected)
            {
                Vector3 previousLocalPosition =
                    boxTransform.InverseTransformPoint(vehicle.previousPosition);

                detected = localBounds.Contains(previousLocalPosition);
                if (!detected)
                {
                    Vector3 movement = currentLocalPosition - previousLocalPosition;
                    float movementDistance = movement.magnitude;

                    if (movementDistance > 0.0001f)
                    {
                        Ray movementRay = new Ray(
                            previousLocalPosition,
                            movement / movementDistance);

                        detected = localBounds.IntersectRay(
                            movementRay,
                            out float hitDistance) &&
                            hitDistance <= movementDistance;
                    }
                }
            }

            if (!detected)
                continue;

            anyVehicleDetected = true;

            VehicleAccessProfile profile = vehicle.accessProfile;
            bool isAuthorized = profile != null
                ? profile.HasAnyAccessGroup(allowedGroups)
                : VehicleAccessProfile.IsPublicAllowed(allowedGroups);

            if (isAuthorized)
                return true;
        }

        return false;
    }

    public float BrakeToStop(float currentSpeed)
    {
        CurrentSpeed = Mathf.MoveTowards(
            currentSpeed,
            0f,
            braking * GameTimeManager.SimulationDeltaTime);
        return CurrentSpeed;
    }

    public float GetFollowingSpeed(
        float desiredSpeed,
        float currentSpeed,
        IReadOnlyList<Vector2Int> route,
        RoadNetwork network,
        GridManager grid,
        bool skipFollowing,
        out float followingDistance)
    {
        currentRoute = route;
        roadNetwork = network;
        gridManager = grid;
        EnsureRouteCache();

        followingDistance = float.PositiveInfinity;
        LastRayDistance = 0f;

        float targetSpeed = Mathf.Max(0f, desiredSpeed);

        if (!skipFollowing &&
            cachedSegments.Count > 0 &&
            TryGetRouteProgress(transform.position, transform.forward,
                out float ownProgress, out Vector3 ownDirection, out int ownSegmentIndex))
        {
            float followerFrontExtent = 0f;
            bool hasFollowerColliderExtent =
                vehicleCollider != null &&
                TryGetProjectedColliderExtents(
                    ownDirection,
                    out _,
                    out followerFrontExtent);

            foreach (TrafficFollowing other in ActiveVehicles)
            {
                if (other == null || other == this ||
                    !other.isActiveAndEnabled ||
                    !other.gameObject.activeInHierarchy ||
                    other.currentRoute == null ||
                    other.currentRoute.Count < 2)
                    continue;

                other.EnsureRouteCache();

                if (other.cachedSegments.Count == 0 ||
                    !TryGetLeaderProgressOnRoute(
                        other,
                        ownSegmentIndex,
                        out float leaderProgress,
                        out Vector3 leaderDirection))
                    continue;

                float centerGap = leaderProgress - ownProgress;
                if (centerGap <= 0f)
                    continue;

                float gap = centerGap;
                if (hasFollowerColliderExtent &&
                    other.vehicleCollider != null &&
                    other.TryGetProjectedColliderExtents(
                        leaderDirection,
                        out float leaderRearExtent,
                        out _))
                {
                    gap -= followerFrontExtent + leaderRearExtent;
                }

                if (gap >= followingDistance)
                    continue;

                followingDistance = gap;
            }

            if (!float.IsPositiveInfinity(followingDistance))
            {
                LastRayDistance = followingDistance;
                float safeDistance = Mathf.Max(0.1f, desiredFollowingDistance);
                float availableBrakingDistance = Mathf.Max(
                    0f, followingDistance - safeDistance);
                float safeSpeed = Mathf.Sqrt(
                    2f * Mathf.Max(0.1f, braking) * availableBrakingDistance);
                targetSpeed = Mathf.Min(targetSpeed, safeSpeed);
            }
        }

        float gateSpeedLimit =
            AutomaticFenceGate.GetVehicleApproachSpeedLimit(
                transform,
                braking);
        targetSpeed = Mathf.Min(targetSpeed, gateSpeedLimit);

        float rate = targetSpeed < currentSpeed ? braking : acceleration;
        CurrentSpeed = Mathf.MoveTowards(
            currentSpeed,
            targetSpeed,
            rate * GameTimeManager.SimulationDeltaTime);
        return CurrentSpeed;
    }

    private void EnsureRouteCache()
    {
        int routeCount = currentRoute != null ? currentRoute.Count : 0;
        bool rebuild =
            cachedRoadNetwork != roadNetwork ||
            cachedGridManager != gridManager ||
            cachedTopologyVersion !=
                (roadNetwork != null ? roadNetwork.TopologyVersion : -1) ||
            cachedRouteCells.Length != routeCount;

        if (!rebuild)
        {
            for (int i = 0; i < routeCount; i++)
            {
                if (cachedRouteCells[i] != currentRoute[i])
                {
                    rebuild = true;
                    break;
                }
            }
        }

        if (!rebuild)
            return;

        cachedRoadNetwork = roadNetwork;
        cachedGridManager = gridManager;
        cachedTopologyVersion =
            roadNetwork != null ? roadNetwork.TopologyVersion : -1;

        cachedRouteCells = new Vector2Int[routeCount];
        cachedSegments.Clear();
        cachedDirectedSegments.Clear();

        if (routeCount == 0 || roadNetwork == null || gridManager == null)
            return;

        Vector3[] positions = new Vector3[routeCount];
        for (int i = 0; i < routeCount; i++)
        {
            Vector2Int cell = currentRoute[i];
            cachedRouteCells[i] = cell;

            Vector3 position =
                roadNetwork.GetRoadCenterWorldPosition(cell, gridManager);
            position.y = 0f;
            positions[i] = position;
        }

        float cumulativeDistance = 0f;
        for (int i = 0; i < routeCount - 1; i++)
        {
            Vector3 segment = positions[i + 1] - positions[i];
            segment.y = 0f;
            float length = segment.magnitude;
            if (length <= 0.001f)
                continue;

            DirectedSegment key =
                new DirectedSegment(currentRoute[i], currentRoute[i + 1]);

            cachedSegments.Add(new RouteSegment
            {
                Start = positions[i],
                Direction = segment / length,
                Length = length,
                CumulativeStart = cumulativeDistance,
                Key = key
            });

            cachedDirectedSegments.Add(key);
            cumulativeDistance += length;
        }
    }

    private bool TryGetLeaderProgressOnRoute(
        TrafficFollowing leader,
        int firstSegmentIndex,
        out float leaderProgress,
        out Vector3 leaderDirection)
    {
        leaderProgress = 0f;
        leaderDirection = Vector3.zero;
        if (leader == null || leader.cachedSegments.Count == 0)
            return false;

        float bestDistanceSqr = float.PositiveInfinity;
        bool found = false;

        for (int i = Mathf.Max(0, firstSegmentIndex);
             i < cachedSegments.Count;
             i++)
        {
            RouteSegment segment = cachedSegments[i];
            if (!leader.cachedDirectedSegments.Contains(segment.Key))
                continue;

            Vector3 toLeader = leader.transform.position - segment.Start;
            toLeader.y = 0f;
            float t = Mathf.Clamp01(
                Vector3.Dot(toLeader, segment.Direction) / segment.Length);

            Vector3 closest =
                segment.Start + segment.Direction * (t * segment.Length);

            Vector3 offset = leader.transform.position - closest;
            offset.y = 0f;
            float distanceSqr = offset.sqrMagnitude;

            float headingAgreement = Vector3.Dot(
                leader.transform.forward.normalized,
                segment.Direction);

            if (headingAgreement >= 0.35f &&
                distanceSqr < bestDistanceSqr)
            {
                bestDistanceSqr = distanceSqr;
                leaderProgress =
                    segment.CumulativeStart + t * segment.Length;
                leaderDirection = segment.Direction;
                found = true;
            }
        }

        return found &&
               bestDistanceSqr <= routeMatchTolerance * routeMatchTolerance;
    }

    private bool TryGetRouteProgress(
        Vector3 position,
        Vector3 forward,
        out float progress,
        out Vector3 routeDirection,
        out int nearestSegmentIndex)
    {
        progress = 0f;
        routeDirection = Vector3.zero;
        nearestSegmentIndex = -1;
        float bestDistanceSqr = float.PositiveInfinity;
        bool found = false;

        for (int i = 0; i < cachedSegments.Count; i++)
        {
            RouteSegment segment = cachedSegments[i];
            Vector3 toPosition = position - segment.Start;
            toPosition.y = 0f;

            float t = Mathf.Clamp01(
                Vector3.Dot(toPosition, segment.Direction) / segment.Length);

            Vector3 closest =
                segment.Start + segment.Direction * (t * segment.Length);

            Vector3 offset = position - closest;
            offset.y = 0f;
            float distanceSqr = offset.sqrMagnitude;

            float headingAgreement = Vector3.Dot(
                forward.normalized,
                segment.Direction);

            if (headingAgreement >= -0.25f &&
                distanceSqr < bestDistanceSqr)
            {
                bestDistanceSqr = distanceSqr;
                progress =
                    segment.CumulativeStart + t * segment.Length;
                routeDirection = segment.Direction;
                nearestSegmentIndex = i;
                found = true;
            }
        }

        return found &&
               bestDistanceSqr <= routeMatchTolerance * routeMatchTolerance;
    }

    /// <summary>
    /// Calculates the collider's front and rear extents along a route direction.
    /// The collider centre offset is included so vehicle pivots need not be centred.
    /// </summary>
    private bool TryGetProjectedColliderExtents(
        Vector3 routeDirection,
        out float rearExtent,
        out float frontExtent)
    {
        rearExtent = 0f;
        frontExtent = 0f;

        if (vehicleCollider == null)
            return false;

        routeDirection.y = 0f;
        if (routeDirection.sqrMagnitude <= 0.0001f)
            return false;

        routeDirection.Normalize();

        Transform colliderTransform = vehicleCollider.transform;
        Vector3 scale = colliderTransform.lossyScale;
        Vector3 size = vehicleCollider.size;

        float halfLength =
            Mathf.Abs(Vector3.Dot(routeDirection, colliderTransform.right)) *
                size.x * Mathf.Abs(scale.x) * 0.5f +
            Mathf.Abs(Vector3.Dot(routeDirection, colliderTransform.up)) *
                size.y * Mathf.Abs(scale.y) * 0.5f +
            Mathf.Abs(Vector3.Dot(routeDirection, colliderTransform.forward)) *
                size.z * Mathf.Abs(scale.z) * 0.5f;

        Vector3 colliderCenter =
            colliderTransform.TransformPoint(vehicleCollider.center);
        float centerOffset = Vector3.Dot(
            colliderCenter - transform.position,
            routeDirection);

        frontExtent = centerOffset + halfLength;
        rearExtent = halfLength - centerOffset;
        return true;
    }

    

    
}
