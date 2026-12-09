using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Route-aware spacing for airport ground vehicles. Vehicles only follow
/// another vehicle when it is on the same directed grid edge ahead.
/// Route geometry is cached when a path is assigned; no physics queries
/// or per-frame allocations are used.
/// </summary>
[DisallowMultipleComponent]
public sealed class AirportVehicleTrafficFollowing : MonoBehaviour
{
    [Header("Route Following")]
    [Min(0.1f)]
    [SerializeField] private float desiredFollowingDistance = 2.5f;
    [Min(0.1f)]
    [SerializeField] private float routeMatchTolerance = 2.5f;

    [Header("Speed Control")]
    [Min(0f)]
    [SerializeField] private float acceleration = 4f;
    [Min(0f)]
    [SerializeField] private float braking = 8f;

    private static readonly HashSet<AirportVehicleTrafficFollowing> ActiveVehicles =
        new HashSet<AirportVehicleTrafficFollowing>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetActiveVehicles()
    {
        ActiveVehicles.Clear();
    }

    private readonly List<Vector2Int> routeCells = new List<Vector2Int>();
    private readonly List<float> cumulativeDistances = new List<float>();
    private readonly List<float> segmentLengths = new List<float>();
    private readonly List<Vector3> routeWorldPoints = new List<Vector3>();
    private readonly List<Vector3> segmentDirections = new List<Vector3>();
    private readonly Dictionary<DirectedEdgeKey, int> directedEdgeIndices =
        new Dictionary<DirectedEdgeKey, int>();
    private BoxCollider vehicleCollider;
    private float currentSpeed;
    private bool hasRoute;
    private bool hasProgress;
    private DirectedEdgeKey currentEdgeKey;
    private float currentSegmentProgress;
    private Vector3 currentRouteDirection;
    private int currentSegmentIndex;

    public float CurrentSpeed => currentSpeed;
    public bool HasPlannedRoute => hasRoute;

    private void Awake()
    {
        vehicleCollider = GetComponent<BoxCollider>();
        if (vehicleCollider == null)
            vehicleCollider = GetComponentInChildren<BoxCollider>();
    }

    private void OnEnable()
    {
        ActiveVehicles.Add(this);
    }

    private void OnDisable()
    {
        ActiveVehicles.Remove(this);
        ResetRoute();
    }

    /// <summary>
    /// Supplies the raw A* grid route. Called once when pathfinding completes,
    /// not during movement. The route is copied and its directed edges cached.
    /// </summary>
    public void SetPlannedRoute(
        IReadOnlyList<Vector2Int> plannedRoute,
        GridManager grid)
    {
        ResetRoute();
        if (plannedRoute == null || plannedRoute.Count < 2 || grid == null)
            return;

        routeCells.AddRange(plannedRoute);
        cumulativeDistances.Add(0f);

        for (int i = 0; i < routeCells.Count; i++)
        {
            Vector3 point = grid.GridToWorldCenter(routeCells[i]);
            point.y = 0f;
            routeWorldPoints.Add(point);
        }

        float totalDistance = 0f;
        for (int i = 0; i < routeCells.Count - 1; i++)
        {
            Vector3 from = routeWorldPoints[i];
            Vector3 to = routeWorldPoints[i + 1];
            Vector3 segment = to - from;
            float length = segment.magnitude;
            segmentLengths.Add(length);
            segmentDirections.Add(length > 0.001f ? segment / length : Vector3.zero);
            totalDistance += length;
            cumulativeDistances.Add(totalDistance);

            DirectedEdgeKey key = new DirectedEdgeKey(
                routeCells[i], routeCells[i + 1]);
            if (!directedEdgeIndices.ContainsKey(key))
                directedEdgeIndices.Add(key, i);
        }

        hasRoute = segmentLengths.Count > 0;
    }

    /// <summary>
    /// Supplies the actual smoothed driving polyline. Sampling it into short
    /// route segments keeps traffic progress aligned with the path the vehicle
    /// follows, rather than the unsmoothed A* cell-centre route.
    /// </summary>
    public void SetPlannedRoute(
        IReadOnlyList<Vector3> plannedPath,
        GridManager grid)
    {
        ResetRoute();
        if (plannedPath == null || plannedPath.Count < 2 || grid == null)
            return;

        Vector3 cellA = grid.GridToWorldCenter(Vector2Int.zero);
        Vector3 cellB = grid.GridToWorldCenter(Vector2Int.right);
        cellA.y = 0f;
        cellB.y = 0f;
        float cellSize = Vector3.Distance(cellA, cellB);
        if (cellSize <= 0.001f)
            return;

        Vector3 firstPoint = plannedPath[0];
        firstPoint.y = 0f;
        routeWorldPoints.Add(firstPoint);
        routeCells.Add(grid.WorldToGrid(plannedPath[0]));

        float sampleSpacing = cellSize * 0.25f;
        for (int i = 1; i < plannedPath.Count; i++)
        {
            Vector3 from = plannedPath[i - 1];
            Vector3 to = plannedPath[i];
            from.y = 0f;
            to.y = 0f;

            float distance = Vector3.Distance(from, to);
            int sampleCount = Mathf.Max(
                1,
                Mathf.CeilToInt(distance / sampleSpacing));

            for (int sampleIndex = 1; sampleIndex <= sampleCount; sampleIndex++)
            {
                Vector3 point = Vector3.Lerp(
                    from,
                    to,
                    sampleIndex / (float)sampleCount);

                routeWorldPoints.Add(point);
                routeCells.Add(grid.WorldToGrid(point));
            }
        }

        cumulativeDistances.Add(0f);
        float totalDistance = 0f;

        for (int i = 0; i < routeWorldPoints.Count - 1; i++)
        {
            Vector3 segment = routeWorldPoints[i + 1] - routeWorldPoints[i];
            float length = segment.magnitude;
            segmentLengths.Add(length);
            segmentDirections.Add(
                length > 0.001f ? segment / length : Vector3.zero);

            totalDistance += length;
            cumulativeDistances.Add(totalDistance);

            DirectedEdgeKey key = new DirectedEdgeKey(
                routeCells[i],
                routeCells[i + 1]);

            if (!directedEdgeIndices.ContainsKey(key))
                directedEdgeIndices.Add(key, i);
        }

        hasRoute = segmentLengths.Count > 0;
    }

    /// <summary>
    /// Returns the speed the movement controller should use this frame.
    /// The caller remains responsible for moving and rotating the vehicle.
    /// </summary>
    public float GetFollowingSpeed(
        float desiredSpeed,
        Vector3 position,
        Vector3 forward,
        bool skipFollowing = false)
    {
        float targetSpeed = Mathf.Max(0f, desiredSpeed);
        hasProgress = hasRoute && TryUpdateProgress(position, forward);

        if (!skipFollowing && hasProgress)
        {
            float bestGap = float.PositiveInfinity;

            foreach (AirportVehicleTrafficFollowing other in ActiveVehicles)
            {
                if (other == null || other == this ||
                    !other.isActiveAndEnabled ||
                    !other.hasProgress)
                    continue;

                if (!directedEdgeIndices.TryGetValue(
                        other.currentEdgeKey,
                        out int matchingSegment))
                    continue;

                Vector3 followerDirection = GetSegmentDirection(matchingSegment);
                if (Vector3.Dot(followerDirection, other.currentRouteDirection) < 0.7f)
                    continue;

                float leaderProgress =
                    cumulativeDistances[matchingSegment] +
                    other.currentSegmentProgress;

                float centreGap = leaderProgress - GetCurrentRouteProgress();
                if (centreGap <= 0f)
                    continue;

                float gap = centreGap;
                if (TryGetProjectedColliderExtents(
                        followerDirection,
                        out _,
                        out float followerFront) &&
                    other.TryGetProjectedColliderExtents(
                        other.currentRouteDirection,
                        out float leaderRear,
                        out _))
                {
                    gap -= followerFront + leaderRear;
                }

                if (gap < bestGap)
                    bestGap = gap;
            }

            if (!float.IsPositiveInfinity(bestGap))
            {
                float availableBrakingDistance = Mathf.Max(
                    0f,
                    bestGap - desiredFollowingDistance);

                float safeSpeed = Mathf.Sqrt(
                    2f * Mathf.Max(0.1f, braking) *
                    availableBrakingDistance);

                targetSpeed = Mathf.Min(targetSpeed, safeSpeed);
            }
        }

        float rate = targetSpeed < currentSpeed ? braking : acceleration;
        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            targetSpeed,
            rate * GameTimeManager.SimulationDeltaTime);

        return currentSpeed;
    }

    /// <summary>
    /// Keeps a stopped vehicle visible to followers if it is still on its
    /// previous route. A vehicle parked away from that route is not a leader.
    /// </summary>
    public void SetStationaryPosition(Vector3 position)
    {
        hasProgress = hasRoute && TryUpdateProgress(position, Vector3.zero);
        currentSpeed = 0f;
    }

    public void ResetRoute()
    {
        routeCells.Clear();
        cumulativeDistances.Clear();
        segmentLengths.Clear();
        directedEdgeIndices.Clear();
        routeWorldPoints.Clear();
        segmentDirections.Clear();
        hasRoute = false;
        hasProgress = false;
        currentEdgeKey = default(DirectedEdgeKey);
        currentSegmentProgress = 0f;
        currentRouteDirection = Vector3.zero;
        currentSegmentIndex = -1;
        currentSpeed = 0f;
    }

    private bool TryUpdateProgress(Vector3 position, Vector3 forward)
    {
        float bestDistanceSqr = float.PositiveInfinity;
        int bestSegment = -1;
        float bestT = 0f;
        Vector3 bestDirection = Vector3.zero;

        // Most frames only need to inspect segments near the previous progress.
        // Fall back to the full cached route if a large movement step skipped ahead.
        int searchStart = currentSegmentIndex < 0
            ? 0
            : Mathf.Max(0, currentSegmentIndex - 1);
        int searchEnd = currentSegmentIndex < 0
            ? segmentLengths.Count
            : Mathf.Min(segmentLengths.Count, currentSegmentIndex + 33);

        FindClosestSegment(
            position, searchStart, searchEnd,
            ref bestDistanceSqr, ref bestSegment,
            ref bestT, ref bestDirection);

        if (bestSegment < 0 ||
            bestDistanceSqr > routeMatchTolerance * routeMatchTolerance)
        {
            FindClosestSegment(
                position, 0, segmentLengths.Count,
                ref bestDistanceSqr, ref bestSegment,
                ref bestT, ref bestDirection);
        }

        if (bestSegment < 0 ||
            bestDistanceSqr > routeMatchTolerance * routeMatchTolerance)
            return false;

        if (Vector3.Dot(bestDirection, forward) < -0.25f)
            return false;

        currentSegmentIndex = bestSegment;
        currentEdgeKey = new DirectedEdgeKey(
            routeCells[bestSegment],
            routeCells[bestSegment + 1]);
        currentSegmentProgress = bestT * segmentLengths[bestSegment];
        currentRouteDirection = bestDirection;
        return true;
    }

    private void FindClosestSegment(
        Vector3 position,
        int startIndex,
        int endIndex,
        ref float bestDistanceSqr,
        ref int bestSegment,
        ref float bestT,
        ref Vector3 bestDirection)
    {
        for (int i = startIndex; i < endIndex; i++)
        {
            float length = segmentLengths[i];
            if (length <= 0.001f)
                continue;

            Vector3 a = routeWorldPoints[i];
            Vector3 b = routeWorldPoints[i + 1];
            a.y = position.y;
            b.y = position.y;

            Vector3 segment = b - a;
            float lengthSqr = segment.sqrMagnitude;
            float t = Mathf.Clamp01(
                Vector3.Dot(position - a, segment) / lengthSqr);
            Vector3 closest = a + segment * t;
            float distanceSqr = (position - closest).sqrMagnitude;

            if (distanceSqr >= bestDistanceSqr)
                continue;

            bestDistanceSqr = distanceSqr;
            bestSegment = i;
            bestT = t;
            bestDirection = segment / length;
        }
    }

    private float GetCurrentRouteProgress()
    {
        if (currentSegmentIndex < 0 ||
            currentSegmentIndex >= cumulativeDistances.Count - 1)
            return 0f;

        return cumulativeDistances[currentSegmentIndex] +
               currentSegmentProgress;
    }

    private Vector3 GetSegmentDirection(int segmentIndex)
    {
        return segmentDirections[segmentIndex];
    }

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
        float centreOffset = Vector3.Dot(
            colliderCenter - transform.position,
            routeDirection);

        frontExtent = centreOffset + halfLength;
        rearExtent = halfLength - centreOffset;
        return true;
    }

    private struct DirectedEdgeKey : System.IEquatable<DirectedEdgeKey>
    {
        private readonly Vector2Int from;
        private readonly Vector2Int to;

        public DirectedEdgeKey(Vector2Int from, Vector2Int to)
        {
            this.from = from;
            this.to = to;
        }

        public bool Equals(DirectedEdgeKey other)
        {
            return from == other.from && to == other.to;
        }

        public override bool Equals(object obj)
        {
            return obj is DirectedEdgeKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return (from.GetHashCode() * 397) ^ to.GetHashCode();
            }
        }
    }
}
