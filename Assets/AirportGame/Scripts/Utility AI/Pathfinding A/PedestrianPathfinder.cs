using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Grid-based A* pathfinding for pedestrians.
/// Walkable surfaces: Grass, Foundation, Tarmac and Pedestrian Tarmac.
/// Runways, taxiways, registered building obstacles and occupied wall edges block movement.
/// Door edges remain traversable.
/// </summary>
public class PedestrianPathfinder : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;

    [Header("Grid References")]
    [SerializeField] private GridManager gridManager;
    [SerializeField] private GridSurface gridSurface;
    [SerializeField] private GridOccupancy gridOccupancy;
    [SerializeField] private EdgeOccupancy edgeOccupancy;
    [SerializeField] private RoadNetwork roadNetwork;
    [SerializeField] private SecurityAreaClassifier securityAreaClassifier;

    [Header("Path Settings")]
    [SerializeField, Min(0f)] private float pathHeightOffset = 0.05f;
    [SerializeField, Range(0, 5)] private int randomStepPenalty = 3;

    [Header("Path Smoothing")]
    [SerializeField, Range(1, 6)] private int smoothingLookAheadCells = 3;

    [Header("Local Fine Navigation")]
    [Tooltip("Pedestrian clearance around registered oriented dynamic obstacles.")]
    [Min(0f)]
    [SerializeField] private float localObstacleClearance = 0.25f;
    [Tooltip("Fine navigation cell size as a fraction of the normal grid cell.")]
    [Range(0.25f, 0.5f)]
    [SerializeField] private float localNavigationCellScale = 0.5f;

    private static int pathSearchCounter;
    private int randomState;

    // Reused A* workspace. Path searches run on Unity's main thread and are
    // sequential, so one workspace avoids per-search collection allocations.
    private readonly List<OpenNode> openSet = new List<OpenNode>(256);
    private readonly Dictionary<Vector2Int, Vector2Int> cameFrom =
        new Dictionary<Vector2Int, Vector2Int>(256);
    private readonly Dictionary<Vector2Int, int> gScore =
        new Dictionary<Vector2Int, int>(256);
    private readonly HashSet<Vector2Int> closedSet =
        new HashSet<Vector2Int>();
    private readonly Dictionary<Vector2Int, int> randomCellPenalties =
        new Dictionary<Vector2Int, int>(256);
    private readonly int[] neighborOrder = new int[8];

    [Header("Path Request Queue")]
    [Tooltip("Maximum queued route requests started per frame. Mandatory journeys are processed before optional AI routes.")]
    [Min(1)]
    [SerializeField] private int maxQueuedPathRequestsPerFrame = 2;

    public enum PathRequestPriority
    {
        Optional = 0,
        Normal = 1,
        Mandatory = 2
    }

    internal enum QueuedPathType
    {
        World,
        Interaction,
        NearbyApproach
    }

    private struct QueuedPathRequest
    {
        public PedestrianMovementController Requester;
        public int RequestToken;
        public int Priority;
        public uint Order;
        public QueuedPathType Type;
        public Vector3 Target;
        public Vector3 ProviderPosition;
        public InteractionProvider Provider;
        public PlacedBuilding StartFootprint;
        public PlacedBuilding TargetFootprint;
        public bool AllowOccupiedEndpoints;
        public bool AllowExternalTargetFootprint;
        public bool NotifyOnFailure;
        public bool RetryOnFailure;
        public bool LogDiagnostics;
    }

    private const int QueuedPathCapacity = 512;
    private readonly QueuedPathRequest[] queuedPathRequests =
        new QueuedPathRequest[QueuedPathCapacity];
    private int queuedPathRequestCount;
    private uint nextQueuedPathOrder;

    private static readonly Vector2Int[] NeighborOffsets =
    {
        new Vector2Int(1, 0),
        new Vector2Int(-1, 0),
        new Vector2Int(0, 1),
        new Vector2Int(0, -1),
        new Vector2Int(1, 1),
        new Vector2Int(1, -1),
        new Vector2Int(-1, 1),
        new Vector2Int(-1, -1)
    };

    private const int StraightMoveCost = 10;
    private const int DiagonalMoveCost = 14;
    private const int RoadTraversalPenalty = 32;
    private const int GrassTraversalPenalty = 16;
    private const int FoundationTraversalPenalty = 2;
    private const int TarmacTraversalPenalty = 8;
    private const int PedestrianTarmacTraversalPenalty = 0;

    private void Awake()
    {
        ResolveReferences();
    }

    private void Update()
    {
        ProcessQueuedPathRequests();
    }

    public bool QueueWorldPath(
        PedestrianMovementController requester,
        int requestToken,
        Vector3 target,
        bool allowOccupiedEndpoints,
        PlacedBuilding startFootprint,
        PlacedBuilding targetFootprint,
        PathRequestPriority priority,
        bool retryOnFailure = false)
    {
        return EnqueuePathRequest(new QueuedPathRequest
        {
            Requester = requester,
            RequestToken = requestToken,
            Priority = (int)priority,
            Type = QueuedPathType.World,
            NotifyOnFailure = true,
            RetryOnFailure = retryOnFailure,
            Target = target,
            StartFootprint = startFootprint,
            TargetFootprint = targetFootprint,
            AllowOccupiedEndpoints = allowOccupiedEndpoints
        });
    }

    public bool QueueInteractionPath(
        PedestrianMovementController requester,
        int requestToken,
        InteractionProvider provider,
        PathRequestPriority priority,
        bool notifyOnFailure)
    {
        if (provider == null)
            return false;

        return EnqueuePathRequest(new QueuedPathRequest
        {
            Requester = requester,
            RequestToken = requestToken,
            Priority = (int)priority,
            Type = QueuedPathType.Interaction,
            Provider = provider,
            ProviderPosition = provider.InteractionPosition,
            TargetFootprint = provider.GetComponentInParent<PlacedBuilding>(),
            NotifyOnFailure = notifyOnFailure,
            LogDiagnostics = provider.name.IndexOf(
                "Boarding", StringComparison.OrdinalIgnoreCase) >= 0,
            RetryOnFailure = !notifyOnFailure
        });
    }

    public bool QueueNearbyApproachPath(
        PedestrianMovementController requester,
        int requestToken,
        Vector3 preferredWorld,
        Vector3 approachAnchorWorld,
        PlacedBuilding targetBuilding,
        PathRequestPriority priority)
    {
        return EnqueuePathRequest(new QueuedPathRequest
        {
            Requester = requester,
            RequestToken = requestToken,
            Priority = (int)priority,
            Type = QueuedPathType.NearbyApproach,
            Target = preferredWorld,
            ProviderPosition = approachAnchorWorld,
            TargetFootprint = targetBuilding,
            AllowExternalTargetFootprint = true,
            NotifyOnFailure = true
        });
    }

    public void CancelQueuedRequest(PedestrianMovementController requester)
    {
        if (requester == null || queuedPathRequestCount == 0)
            return;

        int writeIndex = 0;
        for (int i = 0; i < queuedPathRequestCount; i++)
        {
            QueuedPathRequest request = queuedPathRequests[i];
            if (request.Requester == requester)
                continue;

            queuedPathRequests[writeIndex++] = request;
        }

        for (int i = writeIndex; i < queuedPathRequestCount; i++)
            queuedPathRequests[i] = default;

        queuedPathRequestCount = writeIndex;
    }

    private bool EnqueuePathRequest(QueuedPathRequest request)
    {
        if (request.Requester == null ||
            queuedPathRequestCount >= queuedPathRequests.Length)
            return false;

        request.Order = nextQueuedPathOrder++;
        int insertIndex = queuedPathRequestCount;
        while (insertIndex > 0)
        {
            QueuedPathRequest previous = queuedPathRequests[insertIndex - 1];
            if (previous.Priority > request.Priority ||
                (previous.Priority == request.Priority &&
                 previous.Order < request.Order))
                break;

            queuedPathRequests[insertIndex] = previous;
            insertIndex--;
        }

        queuedPathRequests[insertIndex] = request;
        queuedPathRequestCount++;
        return true;
    }

    private void ProcessQueuedPathRequests()
    {
        int processed = 0;
        int maximum = Mathf.Max(1, maxQueuedPathRequestsPerFrame);

        while (queuedPathRequestCount > 0 && processed < maximum)
        {
            QueuedPathRequest request = queuedPathRequests[0];
            for (int i = 1; i < queuedPathRequestCount; i++)
                queuedPathRequests[i - 1] = queuedPathRequests[i];

            queuedPathRequests[--queuedPathRequestCount] = default;

            PedestrianMovementController requester = request.Requester;
            if (requester == null ||
                !requester.isActiveAndEnabled ||
                !requester.IsQueuedPathRequestCurrent(request.RequestToken))
                continue;

            processed++;

            Vector3 start = requester.transform.position;
            Vector3 selectedDestination = request.Target;
            List<Vector3> worldPath = null;
            bool foundPath = false;

            switch (request.Type)
            {
                case QueuedPathType.World:
                    selectedDestination.y = start.y;
                    worldPath = FindWorldPath(
                        start, selectedDestination, requester.PathAccessProfile,
                        request.AllowOccupiedEndpoints,
                        request.StartFootprint, request.TargetFootprint);
                    foundPath = worldPath != null && worldPath.Count > 0;
                    break;

                case QueuedPathType.Interaction:
                    if (request.Provider != null &&
                        request.Provider.isActiveAndEnabled)
                    {
                        foundPath = TryFindBestApproachPath(
                            start,
                            request.ProviderPosition,
                            request.Provider.transform.position,
                            request.TargetFootprint,
                            out selectedDestination,
                            out worldPath,
                            false,
                            requester.PathAccessProfile,
                            request.LogDiagnostics);
                    }
                    break;

                case QueuedPathType.NearbyApproach:
                    foundPath = TryFindBestApproachPath(
                        start,
                        request.Target,
                        request.ProviderPosition,
                        request.TargetFootprint,
                        out selectedDestination,
                        out worldPath,
                        false,
                        requester.PathAccessProfile,
                        false,
                        request.AllowExternalTargetFootprint);
                    break;
            }

            requester.CompleteQueuedPathRequest(
                request.RequestToken,
                request.Type,
                request.Target,
                selectedDestination,
                request.Provider,
                request.StartFootprint,
                request.TargetFootprint,
                worldPath,
                foundPath,
                request.NotifyOnFailure,
                request.RetryOnFailure,
                (PathRequestPriority)request.Priority);
        }
    }

    private void OnValidate()
    {
        maxQueuedPathRequestsPerFrame =
            Mathf.Max(1, maxQueuedPathRequestsPerFrame);
        localObstacleClearance = Mathf.Max(0f, localObstacleClearance);
        localNavigationCellScale =
            localNavigationCellScale <= 0.375f ? 0.25f : 0.5f;
    }

    private void ResolveReferences()
    {
        if (gridManager == null)
            gridManager = GetComponent<GridManager>();

        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (gridManager != null)
        {
            if (gridSurface == null)
                gridSurface = gridManager.GetComponent<GridSurface>();

            if (gridOccupancy == null)
                gridOccupancy = gridManager.GetComponent<GridOccupancy>();

            if (edgeOccupancy == null)
                edgeOccupancy = gridManager.GetComponent<EdgeOccupancy>();

            if (roadNetwork == null)
                roadNetwork = gridManager.GetComponent<RoadNetwork>();

            if (securityAreaClassifier == null)
                securityAreaClassifier = gridManager.GetComponent<SecurityAreaClassifier>();
        }

        if (gridSurface == null)
            gridSurface = FindAnyObjectByType<GridSurface>();

        if (gridOccupancy == null)
            gridOccupancy = FindAnyObjectByType<GridOccupancy>();

        if (edgeOccupancy == null)
            edgeOccupancy = FindAnyObjectByType<EdgeOccupancy>();

        if (roadNetwork == null)
            roadNetwork = FindAnyObjectByType<RoadNetwork>();

        if (securityAreaClassifier == null)
            securityAreaClassifier = FindAnyObjectByType<SecurityAreaClassifier>();
    }

    /// <summary>
    /// Finds a path between two grid cells. The returned path includes both endpoints.
    /// Returns an empty list when no valid path exists.
    /// </summary>
    public List<Vector2Int> FindPath(
        Vector2Int start,
        Vector2Int target,
        PedestrianAccessProfile accessProfile = null,
        bool allowOccupiedEndpoints = false,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null,
        bool allowExternalTargetFootprint = false)
    {
        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
        // A target footprint is only an allowed traversal area when the
        // destination cell is actually inside that building. Callers may pass
        // an associated building even when their approach point is outside it.
        if (!allowExternalTargetFootprint &&
            allowedTargetFootprint != null &&
            !IsInsideFootprint(target, allowedTargetFootprint))
        {
            allowedTargetFootprint = null;
        }

        if (!HasValidReferences() ||
            !IsSecurityAreaAccessible(start, accessProfile, start, true) ||
            !IsSecurityAreaAccessible(target, accessProfile, start, true, target) ||
            !(IsWalkableForRoute(start, start, target, allowOccupiedEndpoints, allowedStartFootprint, allowedTargetFootprint)) ||
            !(IsWalkableForRoute(target, start, target, allowOccupiedEndpoints, allowedStartFootprint, allowedTargetFootprint)))
        {
            return new List<Vector2Int>();
        }

        if (start == target)
            return new List<Vector2Int> { start };

        openSet.Clear();
        cameFrom.Clear();
        gScore.Clear();
        closedSet.Clear();
        randomCellPenalties.Clear();

        // Use a private lightweight random generator so route variation does
        // not allocate a System.Random instance or consume Unity's global RNG.
        randomState = unchecked(Environment.TickCount ^ (++pathSearchCounter * 397));
        if (randomState == 0)
            randomState = 1;

        // Reset and shuffle neighbour evaluation order for this search.
        for (int i = 0; i < neighborOrder.Length; i++)
            neighborOrder[i] = i;

        for (int i = neighborOrder.Length - 1; i > 0; i--)
        {
            int swapIndex = NextRandom(i + 1);
            int temp = neighborOrder[i];
            neighborOrder[i] = neighborOrder[swapIndex];
            neighborOrder[swapIndex] = temp;
        }

        int order = 0;
        gScore[start] = 0;
        Enqueue(openSet, new OpenNode(
            start,
            0,
            GetHeuristic(start, target),
            order++));

        while (openSet.Count > 0)
        {
            OpenNode currentNode = Dequeue(openSet);
            Vector2Int current = currentNode.Position;

            if (closedSet.Contains(current))
                continue;

            if (!gScore.TryGetValue(current, out int currentBestG) ||
                currentNode.G != currentBestG)
            {
                continue;
            }

            if (current == target)
                return ReconstructPath(cameFrom, start, target);

            closedSet.Add(current);

            for (int i = 0; i < neighborOrder.Length; i++)
            {
                Vector2Int next = current + NeighborOffsets[neighborOrder[i]];

                if (closedSet.Contains(next) ||
                    !CanMoveBetween(current, next, accessProfile, allowOccupiedEndpoints && next == target, start, target, allowedStartFootprint, allowedTargetFootprint))
                {
                    continue;
                }

                Vector2Int difference = next - current;
                int moveCost = difference.x != 0 && difference.y != 0
                    ? DiagonalMoveCost
                    : StraightMoveCost;
                int randomPenalty = 0;
                if (randomStepPenalty > 0)
                {
                    if (!randomCellPenalties.TryGetValue(next, out randomPenalty))
                    {
                        randomPenalty = NextRandom(randomStepPenalty + 1);
                        randomCellPenalties[next] = randomPenalty;
                    }
                }

                // Roads remain walkable, but pedestrians strongly prefer
                // pedestrian tarmac, foundations, grass and ordinary tarmac when alternatives exist.
                int roadPenalty = IsRoadCell(next) ? RoadTraversalPenalty : 0;
                int surfacePenalty = GetSurfaceTraversalPenalty(next);
                int tentativeG = currentBestG + moveCost + randomPenalty + roadPenalty + surfacePenalty;

                if (gScore.TryGetValue(next, out int previousG) &&
                    tentativeG >= previousG)
                {
                    continue;
                }

                cameFrom[next] = current;
                gScore[next] = tentativeG;

                Enqueue(openSet, new OpenNode(
                    next,
                    tentativeG,
                    GetHeuristic(next, target),
                    order++));
            }
        }

        return new List<Vector2Int>();
    
        }
        finally
        {
            PerformanceMonitoringManager.RecordTrackedMethod("PedestrianPathfinder.FindPath", performanceTimingStart);
        }
    }

    /// <summary>
    /// Finds the nearest walkable pedestrian grid cell around a desired
    /// spawn point and returns its world-space centre.
    /// </summary>
    public bool TryFindNearestWalkablePosition(
        Vector3 desiredWorldPosition,
        int maximumSearchRadius,
        out Vector3 walkableWorldPosition)
    {
        walkableWorldPosition = desiredWorldPosition;

        if (!HasValidReferences())
            return false;

        Vector2Int originCell = gridManager.WorldToGrid(desiredWorldPosition);
        Vector2Int bestCell = default;
        float bestDistance = float.MaxValue;
        bool found = false;

        maximumSearchRadius = Mathf.Max(0, maximumSearchRadius);

        for (int radius = 0; radius <= maximumSearchRadius; radius++)
        {
            int minX = originCell.x - radius;
            int maxX = originCell.x + radius;
            int minY = originCell.y - radius;
            int maxY = originCell.y + radius;

            for (int x = minX; x <= maxX; x++)
            {
                for (int y = minY; y <= maxY; y++)
                {
                    if (radius > 0 &&
                        x != minX && x != maxX &&
                        y != minY && y != maxY)
                    {
                        continue;
                    }

                    Vector2Int candidate = new Vector2Int(x, y);
                    if (!IsWalkable(candidate))
                        continue;

                    Vector3 candidateWorld =
                        gridManager.GridToWorldCenter(candidate);

                    float distance = HorizontalDistanceSquared(
                        desiredWorldPosition,
                        candidateWorld);

                    if (distance >= bestDistance)
                        continue;

                    bestDistance = distance;
                    bestCell = candidate;
                    found = true;
                }
            }

            // Once a candidate exists, a farther ring cannot contain a
            // closer grid cell than the ring just searched.
            if (found)
                break;
        }

        if (!found)
            return false;

        walkableWorldPosition =
            gridManager.GridToWorldCenter(bestCell);
        walkableWorldPosition.y += pathHeightOffset;
        return true;
    }

    /// <summary>
    /// Selects a varied pedestrian waiting position on the side of a bus stop
    /// sign opposite the nearest road cell. Road cells are never valid results.
    /// The lateral offset spreads passengers along the pavement parallel to the road.
    /// </summary>
    public bool TryFindBusStopWaitingPosition(
        Vector3 stopSignPosition,
        float lateralOffset,
        float distanceFromSign,
        int maximumSearchRadius,
        out Vector3 waitingWorldPosition)
    {
        return TryFindBusStopWaitingPosition(
            stopSignPosition,
            lateralOffset,
            distanceFromSign,
            maximumSearchRadius,
            Vector3.forward,
            out waitingWorldPosition);
    }

    /// <summary>
    /// Finds a pedestrian waiting cell beside a bus stop. If no road cell is
    /// available to determine the pavement side, the supplied building-facing
    /// direction provides a deterministic fallback.
    /// </summary>
    public bool TryFindBusStopWaitingPosition(
        Vector3 stopSignPosition,
        float lateralOffset,
        float distanceFromSign,
        int maximumSearchRadius,
        Vector3 fallbackAwayDirection,
        out Vector3 waitingWorldPosition)
    {
        waitingWorldPosition = stopSignPosition;
        if (!HasValidReferences())
            return false;

        Vector2Int signCell = gridManager.WorldToGrid(stopSignPosition);
        Vector2Int nearestRoadCell = default;
        float nearestRoadDistance = float.MaxValue;
        bool foundRoad = false;
        const int roadSearchRadius = 6;

        for (int x = -roadSearchRadius; x <= roadSearchRadius; x++)
        {
            for (int y = -roadSearchRadius; y <= roadSearchRadius; y++)
            {
                Vector2Int candidate = signCell + new Vector2Int(x, y);
                if (!gridManager.IsInsideGrid(candidate) ||
                    roadNetwork == null || !roadNetwork.IsRoad(candidate))
                    continue;

                Vector3 roadWorld = gridManager.GridToWorldCenter(candidate);
                float distance = HorizontalDistanceSquared(stopSignPosition, roadWorld);
                if (distance >= nearestRoadDistance)
                    continue;

                nearestRoadDistance = distance;
                nearestRoadCell = candidate;
                foundRoad = true;
            }
        }

        Vector3 awayFromRoad;
        if (foundRoad)
        {
            Vector3 roadPosition =
                gridManager.GridToWorldCenter(nearestRoadCell);
            awayFromRoad = stopSignPosition - roadPosition;
            awayFromRoad.y = 0f;
        }
        else
        {
            // Airport terminal stops are not always adjacent to a road cell.
            // In that case, use the stop building's forward direction to find
            // the pedestrian side rather than failing the passenger route.
            awayFromRoad = fallbackAwayDirection;
            awayFromRoad.y = 0f;
        }

        if (awayFromRoad.sqrMagnitude < 0.0001f)
            awayFromRoad = Vector3.forward;
        awayFromRoad.Normalize();

        Vector3 alongRoad = Vector3.Cross(Vector3.up, awayFromRoad).normalized;
        Vector3 desiredPosition = stopSignPosition +
                                  alongRoad * lateralOffset +
                                  awayFromRoad * Mathf.Max(0.25f, distanceFromSign);
        Vector2Int originCell = gridManager.WorldToGrid(desiredPosition);
        Vector2Int bestCell = default;
        float bestDistance = float.MaxValue;
        bool found = false;

        maximumSearchRadius = Mathf.Max(0, maximumSearchRadius);
        for (int radius = 0; radius <= maximumSearchRadius; radius++)
        {
            int minX = originCell.x - radius;
            int maxX = originCell.x + radius;
            int minY = originCell.y - radius;
            int maxY = originCell.y + radius;

            for (int x = minX; x <= maxX; x++)
            {
                for (int y = minY; y <= maxY; y++)
                {
                    if (radius > 0 && x != minX && x != maxX &&
                        y != minY && y != maxY)
                        continue;

                    Vector2Int candidate = new Vector2Int(x, y);
                    if (!IsWalkable(candidate) ||
                        IsRoadCell(candidate) ||
                        gridSurface.GetSurface(candidate) == BuildSurface.Road)
                        continue;

                    Vector3 candidateWorld = gridManager.GridToWorldCenter(candidate);
                    Vector3 fromSign = candidateWorld - stopSignPosition;
                    fromSign.y = 0f;
                    if (foundRoad && Vector3.Dot(fromSign, awayFromRoad) <= 0.1f)
                        continue;

                    float distance = HorizontalDistanceSquared(desiredPosition, candidateWorld);
                    if (distance >= bestDistance)
                        continue;

                    bestDistance = distance;
                    bestCell = candidate;
                    found = true;
                }
            }

            if (found)
                break;
        }

        if (!found)
            return false;

        waitingWorldPosition = gridManager.GridToWorldCenter(bestCell);
        waitingWorldPosition.y += pathHeightOffset;
        return true;
    }

    private static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    private static float HorizontalDistanceSquared(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return dx * dx + dz * dz;
    }

    /// <summary>
    /// Resolves the placed building occupying a world position's grid cell.
    /// Used to allow movement to leave or enter the complete endpoint footprint.
    /// </summary>
    public PlacedBuilding GetFootprintAtWorldPosition(Vector3 worldPosition)
    {
        if (!HasValidReferences())
            return null;

        Vector2Int cell = gridManager.WorldToGrid(worldPosition);
        if (!gridOccupancy.TryGetOccupant(cell, out GameObject occupant) ||
            occupant == null)
            return null;

        PlacedBuilding building = occupant.GetComponent<PlacedBuilding>();
        if (building == null)
            building = occupant.GetComponentInParent<PlacedBuilding>();

        return building;
    }

    /// <summary>
    /// Returns the supplied building only when the destination cell is inside
    /// its footprint. External approach points must keep that building blocked.
    /// </summary>
    public PlacedBuilding GetAllowedTargetFootprint(
        Vector3 targetWorldPosition,
        PlacedBuilding candidate)
    {
        if (candidate == null || !HasValidReferences())
            return null;

        return IsInsideFootprint(
            gridManager.WorldToGrid(targetWorldPosition), candidate)
                ? candidate
                : null;
    }

    /// <summary>
    /// Finds a path using world positions. The returned list contains world-space cell centres.
    /// </summary>
    public List<Vector3> FindWorldPath(
        Vector3 startWorld,
        Vector3 targetWorld,
        PedestrianAccessProfile accessProfile = null,
        bool allowOccupiedEndpoints = false,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null,
        bool allowExternalTargetFootprint = false)
    {
        List<Vector3> worldPath = new List<Vector3>();

        if (!HasValidReferences())
            return worldPath;

        // Endpoint occupancy is handled at building-footprint granularity.
        // Resolve omitted footprints from the actual occupants of the start
        // and destination cells so every pedestrian movement request can use
        // the same safe endpoint rule without caller-specific building logic.
        if (allowOccupiedEndpoints)
        {
            if (allowedStartFootprint == null)
                allowedStartFootprint = GetFootprintAtWorldPosition(startWorld);
            if (allowedTargetFootprint == null)
                allowedTargetFootprint = GetFootprintAtWorldPosition(targetWorld);
        }

        if (!allowExternalTargetFootprint)
        {
            allowedTargetFootprint =
                GetAllowedTargetFootprint(targetWorld, allowedTargetFootprint);
        }

        List<Vector2Int> gridPath = FindPath(
            gridManager.WorldToGrid(startWorld),
            gridManager.WorldToGrid(targetWorld),
            accessProfile,
            allowOccupiedEndpoints,
            allowedStartFootprint,
            allowedTargetFootprint);

        bool hasLocalFootprint =
            FootprintHasOrientedDynamicObstacle(allowedStartFootprint) ||
            FootprintHasOrientedDynamicObstacle(allowedTargetFootprint);

        // Keep the unsmoothed coarse nodes while a local patch is being
        // refined. Smoothing first could erase the footprint cells and let a
        // straight segment cross the vehicle before the fine search runs.
        List<Vector2Int> routeCells = hasLocalFootprint
            ? gridPath
            : SmoothPath(gridPath, accessProfile, allowOccupiedEndpoints,
                allowedStartFootprint, allowedTargetFootprint);
        worldPath = ConvertGridPathToWorld(routeCells);

        // Only endpoint building footprints get the higher-resolution local
        // search. The rest of the airport continues using the original A*.
        // Refine the later route segment first so replacing its waypoint
        // range cannot shift the earlier start-footprint indices.
        if (worldPath.Count > 0 && allowedTargetFootprint != null &&
            allowedTargetFootprint != allowedStartFootprint &&
            PathCrossesFootprint(routeCells, allowedTargetFootprint) &&
            FootprintHasOrientedDynamicObstacle(allowedTargetFootprint))
        {
            if (!RefinePathThroughFootprint(
                    worldPath, routeCells, startWorld, targetWorld,
                    allowedTargetFootprint, accessProfile,
                    allowedStartFootprint, allowedTargetFootprint))
                return new List<Vector3>();
        }

        if (worldPath.Count > 0 && allowedStartFootprint != null &&
            PathCrossesFootprint(routeCells, allowedStartFootprint) &&
            FootprintHasOrientedDynamicObstacle(allowedStartFootprint))
        {
            if (!RefinePathThroughFootprint(
                    worldPath, routeCells, startWorld, targetWorld,
                    allowedStartFootprint, accessProfile,
                    allowedStartFootprint, allowedTargetFootprint))
                return new List<Vector3>();
        }

        return worldPath;
    }

    private bool FootprintHasOrientedDynamicObstacle(
        PlacedBuilding footprint)
    {
        if (footprint == null)
            return false;

        for (int x = -1; x <= Mathf.Max(1, footprint.Width); x++)
        for (int z = -1; z <= Mathf.Max(1, footprint.Depth); z++)
        {
            Vector2Int cell = footprint.Origin + new Vector2Int(x, z);
            if (gridManager.IsInsideGrid(cell) &&
                gridSurface.HasDynamicObstacleAt(cell) &&
                !gridSurface.HasUnrepresentedDynamicObstacleAt(cell))
                return true;
        }
        return false;
    }

    private bool PathCrossesFootprint(
        List<Vector2Int> path,
        PlacedBuilding footprint)
    {
        if (path == null || footprint == null)
            return false;
        for (int i = 0; i < path.Count; i++)
        {
            if (IsInsideFineNavigationArea(path[i], footprint))
                return true;
        }
        return false;
    }

    private bool RefinePathThroughFootprint(
        List<Vector3> worldPath,
        List<Vector2Int> coarsePath,
        Vector3 startWorld,
        Vector3 targetWorld,
        PlacedBuilding footprint,
        PedestrianAccessProfile accessProfile,
        PlacedBuilding allowedStartFootprint,
        PlacedBuilding allowedTargetFootprint)
    {
        if (footprint == null || footprint.IsEdgeBuilding ||
            footprint.IsSurfacePlaced || worldPath.Count == 0 ||
            coarsePath == null || coarsePath.Count == 0)
            return false;

        int first = -1;
        int last = -1;
        for (int i = 0; i < coarsePath.Count; i++)
        {
            if (!IsInsideFineNavigationArea(coarsePath[i], footprint))
                continue;
            if (first < 0) first = i;
            last = i;
        }
        if (first < 0)
            return false;

        int patchStartIndex = Mathf.Max(0, first - 1);
        int patchEndIndex = Mathf.Min(coarsePath.Count - 1, last + 1);
        Vector3 patchStart = first == 0
            ? startWorld
            : gridManager.GridToWorldCenter(coarsePath[patchStartIndex]);
        Vector3 patchEnd = last == coarsePath.Count - 1
            ? targetWorld
            : gridManager.GridToWorldCenter(coarsePath[patchEndIndex]);

        List<Vector3> finePath = FindFineFootprintPath(
            patchStart, patchEnd, footprint, accessProfile,
            allowedStartFootprint, allowedTargetFootprint,
            gridManager.WorldToGrid(startWorld),
            gridManager.WorldToGrid(targetWorld));

        if (finePath == null || finePath.Count == 0)
            return false;

        worldPath.RemoveRange(
            patchStartIndex,
            patchEndIndex - patchStartIndex + 1);
        worldPath.InsertRange(patchStartIndex, finePath);
        return true;
    }

    private List<Vector3> FindFineFootprintPath(
        Vector3 startWorld,
        Vector3 targetWorld,
        PlacedBuilding footprint,
        PedestrianAccessProfile accessProfile,
        PlacedBuilding allowedStartFootprint,
        PlacedBuilding allowedTargetFootprint,
        Vector2Int routeStart,
        Vector2Int routeTarget)
    {
        float spacing = gridManager.CellSize *
            Mathf.Clamp(localNavigationCellScale, 0.25f, 0.5f);
        if (spacing <= 0.001f)
            return null;

        Vector2Int min = new Vector2Int(
            (footprint.Origin.x - 1) * Mathf.RoundToInt(1f / localNavigationCellScale),
            (footprint.Origin.y - 1) * Mathf.RoundToInt(1f / localNavigationCellScale));
        int subdivisions = Mathf.RoundToInt(1f / localNavigationCellScale);
        Vector2Int maxExclusive = new Vector2Int(
            (footprint.Origin.x + Mathf.Max(1, footprint.Width) + 1) * subdivisions,
            (footprint.Origin.y + Mathf.Max(1, footprint.Depth) + 1) * subdivisions);

        Vector2Int start = WorldToFineCell(startWorld, spacing);
        Vector2Int target = WorldToFineCell(targetWorld, spacing);
        start = FindNearestFineWalkableCell(start, min, maxExclusive, spacing,
            footprint, accessProfile, routeStart, routeTarget,
            allowedStartFootprint, allowedTargetFootprint);
        target = FindNearestFineWalkableCell(target, min, maxExclusive, spacing,
            footprint, accessProfile, routeStart, routeTarget,
            allowedStartFootprint, allowedTargetFootprint);
        if (start.x == int.MinValue || target.x == int.MinValue)
            return null;

        List<Vector2Int> open = new List<Vector2Int>(64) { start };
        Dictionary<Vector2Int, Vector2Int> cameFrom =
            new Dictionary<Vector2Int, Vector2Int>(64);
        Dictionary<Vector2Int, int> costs =
            new Dictionary<Vector2Int, int>(64) { [start] = 0 };
        HashSet<Vector2Int> closed = new HashSet<Vector2Int>();
        Vector2Int[] directions =
        {
            Vector2Int.right, Vector2Int.left,
            Vector2Int.up, Vector2Int.down
        };

        while (open.Count > 0)
        {
            int bestIndex = 0;
            int bestScore = int.MaxValue;
            for (int i = 0; i < open.Count; i++)
            {
                Vector2Int candidate = open[i];
                int score = costs[candidate] +
                    Mathf.Abs(candidate.x - target.x) +
                    Mathf.Abs(candidate.y - target.y);
                if (score < bestScore)
                {
                    bestScore = score;
                    bestIndex = i;
                }
            }

            Vector2Int current = open[bestIndex];
            open.RemoveAt(bestIndex);
            if (!closed.Add(current))
                continue;
            if (current == target)
                return ReconstructFineWorldPath(
                    cameFrom, start, target, spacing);

            for (int i = 0; i < directions.Length; i++)
            {
                Vector2Int next = current + directions[i];
                if (closed.Contains(next) ||
                    next.x < min.x || next.y < min.y ||
                    next.x >= maxExclusive.x || next.y >= maxExclusive.y ||
                    !IsFineFootprintCellWalkable(
                        next, spacing, footprint, accessProfile,
                        routeStart, routeTarget,
                        allowedStartFootprint, allowedTargetFootprint))
                    continue;

                Vector2Int fromCoarse = FineCellToCoarseCell(current);
                Vector2Int toCoarse = FineCellToCoarseCell(next);
                if (fromCoarse != toCoarse &&
                    !CanMoveCardinal(fromCoarse, toCoarse,
                        accessProfile, routeStart, routeTarget))
                    continue;

                int tentative = costs[current] + 10;
                if (costs.TryGetValue(next, out int previous) &&
                    tentative >= previous)
                    continue;

                costs[next] = tentative;
                cameFrom[next] = current;
                if (!open.Contains(next))
                    open.Add(next);
            }
        }

        return null;
    }

    private Vector2Int FindNearestFineWalkableCell(
        Vector2Int desired,
        Vector2Int min,
        Vector2Int maxExclusive,
        float spacing,
        PlacedBuilding footprint,
        PedestrianAccessProfile accessProfile,
        Vector2Int routeStart,
        Vector2Int routeTarget,
        PlacedBuilding allowedStartFootprint,
        PlacedBuilding allowedTargetFootprint)
    {
        Vector2Int best = new Vector2Int(int.MinValue, int.MinValue);
        int bestDistance = int.MaxValue;
        int radiusLimit = Mathf.CeilToInt(2f / spacing);
        for (int radius = 0; radius <= radiusLimit; radius++)
        {
            for (int x = -radius; x <= radius; x++)
            for (int z = -radius; z <= radius; z++)
            {
                if (radius > 0 && Mathf.Abs(x) != radius &&
                    Mathf.Abs(z) != radius)
                    continue;

                Vector2Int candidate = desired + new Vector2Int(x, z);
                if (candidate.x < min.x || candidate.y < min.y ||
                    candidate.x >= maxExclusive.x ||
                    candidate.y >= maxExclusive.y ||
                    !IsFineFootprintCellWalkable(
                        candidate, spacing, footprint, accessProfile,
                        routeStart, routeTarget,
                        allowedStartFootprint, allowedTargetFootprint))
                    continue;

                int distance = x * x + z * z;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = candidate;
                }
            }
            if (best.x != int.MinValue)
                break;
        }
        return best;
    }

    private bool IsFineFootprintCellWalkable(
        Vector2Int fineCell,
        float spacing,
        PlacedBuilding footprint,
        PedestrianAccessProfile accessProfile,
        Vector2Int routeStart,
        Vector2Int routeTarget,
        PlacedBuilding allowedStartFootprint,
        PlacedBuilding allowedTargetFootprint)
    {
        Vector3 world = FineCellToWorld(fineCell, spacing);
        Vector2Int coarse = FineCellToCoarseCell(fineCell);
        if (!gridManager.IsInsideGrid(coarse) ||
            !IsSecurityAreaAccessible(coarse, accessProfile,
                routeStart, true, routeTarget) ||
            !IsWalkableForRoute(coarse, routeStart, routeTarget,
                coarse == routeTarget,
                allowedStartFootprint, allowedTargetFootprint))
            return false;

        if (gridSurface.HasUnrepresentedDynamicObstacleAt(coarse))
            return false;

        return !gridSurface.IsWorldPositionBlockedByDynamicObstacle(
            world, localObstacleClearance);
    }

    private Vector2Int WorldToFineCell(Vector3 world, float spacing)
    {
        Vector3 local = world - gridManager.transform.position;
        return new Vector2Int(
            Mathf.FloorToInt(local.x / spacing),
            Mathf.FloorToInt(local.z / spacing));
    }

    private Vector2Int FineCellToCoarseCell(Vector2Int fineCell)
    {
        int subdivisions = Mathf.RoundToInt(
            1f / Mathf.Clamp(localNavigationCellScale, 0.25f, 1f));
        return new Vector2Int(
            Mathf.FloorToInt((float)fineCell.x / subdivisions),
            Mathf.FloorToInt((float)fineCell.y / subdivisions));
    }

    private Vector3 FineCellToWorld(Vector2Int fineCell, float spacing)
    {
        return gridManager.transform.position +
            new Vector3(
                (fineCell.x + 0.5f) * spacing,
                pathHeightOffset,
                (fineCell.y + 0.5f) * spacing);
    }

    private List<Vector3> ReconstructFineWorldPath(
        Dictionary<Vector2Int, Vector2Int> cameFrom,
        Vector2Int start,
        Vector2Int target,
        float spacing)
    {
        List<Vector2Int> cells = new List<Vector2Int> { target };
        Vector2Int current = target;
        while (current != start)
        {
            if (!cameFrom.TryGetValue(current, out Vector2Int previous))
                return null;
            current = previous;
            cells.Add(current);
        }
        cells.Reverse();

        List<Vector3> result = new List<Vector3>(cells.Count);
        for (int i = 0; i < cells.Count; i++)
            result.Add(FineCellToWorld(cells[i], spacing));
        return result;
    }

    /// <summary>
    /// Tries the provider's preferred InteractionPoint first. If that cell is
    /// blocked or unreachable, searches the cells immediately surrounding the
    /// provider's occupied footprint and returns the shortest reachable route.
    /// </summary>
    public bool TryFindBestApproachPath(
        Vector3 startWorld,
        Vector3 preferredWorld,
        Vector3 providerWorld,
        PlacedBuilding targetBuilding,
        out Vector3 selectedDestination,
        out List<Vector3> worldPath,
        bool logFailure = true,
        PedestrianAccessProfile accessProfile = null,
        bool logDiagnostics = false,
        bool allowExternalTargetFootprint = false)
    {
        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
        selectedDestination = preferredWorld;
        PlacedBuilding startFootprint =
            GetFootprintAtWorldPosition(startWorld);

        // Only permit traversal through the target building when the preferred
        // interaction point is actually inside its footprint. An external
        // InteractionPoint must be approached from outside; allowing the whole
        // desk footprint here can make A* choose a route straight through it.
        Vector2Int preferredCell = gridManager.WorldToGrid(preferredWorld);
        PlacedBuilding allowedTargetFootprint =
            allowExternalTargetFootprint ||
            IsInsideFootprint(preferredCell, targetBuilding)
                ? targetBuilding
                : null;

        worldPath = FindWorldPath(
            startWorld, preferredWorld, accessProfile, true,
            startFootprint, allowedTargetFootprint,
            allowExternalTargetFootprint);

        // Preserve existing behaviour whenever the preferred point is reachable.
        if (worldPath.Count > 0)
        {
            if (logDiagnostics)
            {
                Debug.Log(
                    $"[PedestrianPathfinder] Preferred interaction point is reachable. " +
                    $"Preferred={preferredWorld} cell={gridManager.WorldToGrid(preferredWorld)}; " +
                    $"provider={providerWorld} cell={gridManager.WorldToGrid(providerWorld)}; " +
                    $"building={(targetBuilding != null ? targetBuilding.name : "none")} " +
                    $"origin={(targetBuilding != null ? targetBuilding.Origin.ToString() : "n/a")} " +
                    $"size={(targetBuilding != null ? $"{targetBuilding.Width}x{targetBuilding.Depth}" : "n/a")}; " +
                    $"pathPoints={worldPath.Count}, first={worldPath[0]}, last={worldPath[worldPath.Count - 1]}.");
            }
            return true;
        }

        if (logDiagnostics)
        {
            Debug.LogWarning(
                $"[PedestrianPathfinder] Preferred interaction point is NOT reachable; " +
                $"trying footprint boundary. Preferred={preferredWorld} " +
                $"cell={gridManager.WorldToGrid(preferredWorld)}; " +
                $"provider={providerWorld} cell={gridManager.WorldToGrid(providerWorld)}; " +
                $"building={(targetBuilding != null ? targetBuilding.name : "none")} " +
                $"origin={(targetBuilding != null ? targetBuilding.Origin.ToString() : "n/a")} " +
                $"size={(targetBuilding != null ? $"{targetBuilding.Width}x{targetBuilding.Depth}" : "n/a")}.");
        }

        if (!HasValidReferences())
            return false;

        List<Vector2Int> approachCells =
            GetApproachCells(targetBuilding, preferredWorld, providerWorld, accessProfile);

        Vector2Int startCell = gridManager.WorldToGrid(startWorld);
        List<Vector2Int> bestPath = null;
        Vector2Int bestTarget = default;
        int bestCost = int.MaxValue;

        int reachableCandidateCount = 0;
        for (int i = 0; i < approachCells.Count; i++)
        {
            Vector2Int candidate = approachCells[i];
            List<Vector2Int> candidatePath = FindPath(
                startCell, candidate, accessProfile, true,
                startFootprint, allowedTargetFootprint,
                allowExternalTargetFootprint);

            if (candidatePath.Count == 0)
                continue;

            reachableCandidateCount++;
            int candidateCost = CalculatePathCost(candidatePath);
            if (candidateCost >= bestCost)
                continue;

            bestCost = candidateCost;
            bestTarget = candidate;
            bestPath = candidatePath;
        }

        if (bestPath == null)
        {
            string buildingInfo = targetBuilding == null
                ? "none"
                : $"origin={targetBuilding.Origin}, size={targetBuilding.Width}x{targetBuilding.Depth}, " +
                  $"edge={targetBuilding.IsEdgeBuilding}, surfacePlaced={targetBuilding.IsSurfacePlaced}";

            if (logFailure)
            {
                LogWarning(
                    $"PedestrianPathfinder: No interaction approach route. " +
                    $"Start={startWorld} cell={startCell} startWalkable={IsWalkable(startCell)}; " +
                    $"Preferred={preferredWorld} cell={gridManager.WorldToGrid(preferredWorld)}; " +
                    $"Provider={providerWorld} cell={gridManager.WorldToGrid(providerWorld)}; " +
                    $"PlacedBuilding={buildingInfo}; candidates={approachCells.Count}, " +
                    $"reachable={reachableCandidateCount}. " +
                    $"Candidate cells: {string.Join(", ", approachCells)}.");
            }
            return false;
        }

        worldPath = ConvertGridPathToWorld(SmoothPath(bestPath, accessProfile));
        selectedDestination = gridManager.GridToWorldCenter(bestTarget);
        selectedDestination.y += pathHeightOffset;
        if (logDiagnostics)
        {
            Debug.Log(
                $"[PedestrianPathfinder] Selected fallback approach. " +
                $"destination={selectedDestination} cell={bestTarget}; " +
                $"candidateCount={approachCells.Count}, reachable={reachableCandidateCount}, " +
                $"pathPoints={worldPath.Count}, pathEnd={(worldPath.Count > 0 ? worldPath[worldPath.Count - 1].ToString() : "none")}.");
        }
        return worldPath.Count > 0;
    
        }
        finally
        {
            PerformanceMonitoringManager.RecordTrackedMethod("PedestrianPathfinder.TryFindBestApproachPath", performanceTimingStart);
        }
    }

    private List<Vector2Int> GetApproachCells(
        PlacedBuilding targetBuilding,
        Vector3 preferredWorld,
        Vector3 providerWorld,
        PedestrianAccessProfile accessProfile)
    {
        List<Vector2Int> result = new List<Vector2Int>(16);

        if (targetBuilding != null && targetBuilding.IsSurfacePlaced)
            targetBuilding = targetBuilding.SupportingSurface;

        // A provider without a building footprint (for example an aircraft)
        // can only be approached from a cardinally adjacent cell. Validate
        // the edge between the provider cell and candidate so walls are not
        // mistaken for valid approach positions.
        if (targetBuilding == null)
        {
            Vector2Int anchor = gridManager.WorldToGrid(providerWorld);
            AddAdjacentApproachCell(result, anchor + Vector2Int.right, anchor, accessProfile);
            AddAdjacentApproachCell(result, anchor + Vector2Int.left, anchor, accessProfile);
            AddAdjacentApproachCell(result, anchor + Vector2Int.up, anchor, accessProfile);
            AddAdjacentApproachCell(result, anchor + Vector2Int.down, anchor, accessProfile);

            // The preferred interaction point is the intended boarding side
            // of the vehicle. Include its own cell when walkable, not only the
            // cells around it.
            Vector2Int preferred = gridManager.WorldToGrid(preferredWorld);
            AddWalkableApproachCell(result, preferred);

            // Vehicle pivots and parking positions can sit on blocked cells,
            // while the actual boarding side may be offset from that pivot.
            // Collect nearby walkable cells around both reference points
            // without requiring an edge crossing from the vehicle's cell:
            // that cell may be occupied by the vehicle or bordered by a curb.
            // The subsequent A* search still validates the pedestrian's
            // complete route, including every wall and door edge.
            AddNearbyApproachCells(result, preferred, 2);
            AddNearbyApproachCells(result, anchor, 2);

            return result;
        }

        if (targetBuilding.IsEdgeBuilding)
        {
            int minX = targetBuilding.Origin.x;
            int minY = targetBuilding.Origin.y;
            int maxX = minX;
            int maxY = minY;

            if (targetBuilding.EdgeDirection == EdgeDirection.Horizontal)
                maxX += Mathf.Max(1, targetBuilding.EdgeLength) - 1;
            else
                maxY += Mathf.Max(1, targetBuilding.EdgeLength) - 1;

            AddFootprintBoundaryApproachCells(result, minX, minY, maxX, maxY, accessProfile);
            return result;
        }

        int footprintMinX = targetBuilding.Origin.x;
        int footprintMinY = targetBuilding.Origin.y;
        int footprintMaxX =
            footprintMinX + Mathf.Max(1, targetBuilding.Width) - 1;
        int footprintMaxY =
            footprintMinY + Mathf.Max(1, targetBuilding.Depth) - 1;

        AddFootprintBoundaryApproachCells(
            result,
            footprintMinX,
            footprintMinY,
            footprintMaxX,
            footprintMaxY,
            accessProfile);

        return result;
    }

    private void AddFootprintBoundaryApproachCells(
        List<Vector2Int> cells,
        int minX,
        int minY,
        int maxX,
        int maxY,
        PedestrianAccessProfile accessProfile)
    {
        // Approach cells must touch the footprint directly. This avoids
        // treating cells several tiles away, or on the far side of a wall,
        // as valid interaction positions.
        for (int x = minX; x <= maxX; x++)
        {
            AddAdjacentApproachCell(cells, new Vector2Int(x, minY - 1), new Vector2Int(x, minY), accessProfile);
            AddAdjacentApproachCell(cells, new Vector2Int(x, maxY + 1), new Vector2Int(x, maxY), accessProfile);
        }

        for (int y = minY; y <= maxY; y++)
        {
            AddAdjacentApproachCell(cells, new Vector2Int(minX - 1, y), new Vector2Int(minX, y), accessProfile);
            AddAdjacentApproachCell(cells, new Vector2Int(maxX + 1, y), new Vector2Int(maxX, y), accessProfile);
        }
    }

    private void AddAdjacentApproachCell(
        List<Vector2Int> cells,
        Vector2Int candidate,
        Vector2Int footprintCell,
        PedestrianAccessProfile accessProfile)
    {
        if (cells.Contains(candidate) ||
            !IsWalkable(candidate) ||
            !CanMoveCardinal(footprintCell, candidate, accessProfile))
        {
            return;
        }

        cells.Add(candidate);
    }

    private void AddWalkableApproachCell(
        List<Vector2Int> cells,
        Vector2Int candidate)
    {
        if (!cells.Contains(candidate) && IsWalkable(candidate))
            cells.Add(candidate);
    }

    private void AddNearbyApproachCells(
        List<Vector2Int> cells,
        Vector2Int anchor,
        int maximumRadius)
    {
        // Scan a bounded square instead of flood-filling from the vehicle
        // pivot. The pivot can be on a road/occupied cell or separated from
        // the pedestrian area by a curb, so it is not a reliable flood origin.
        // Only candidate cells need to be walkable; FindPath validates the
        // pedestrian's route to each candidate with normal edge checks.
        for (int x = -maximumRadius; x <= maximumRadius; x++)
        {
            for (int y = -maximumRadius; y <= maximumRadius; y++)
            {
                if (x == 0 && y == 0)
                    continue;

                AddWalkableApproachCell(
                    cells,
                    anchor + new Vector2Int(x, y));
            }
        }
    }

    private int CalculatePathCost(List<Vector2Int> path)
    {
        int cost = 0;

        for (int i = 1; i < path.Count; i++)
        {
            Vector2Int difference = path[i] - path[i - 1];
            cost += difference.x != 0 && difference.y != 0
                ? DiagonalMoveCost
                : StraightMoveCost;

            if (IsRoadCell(path[i]))
                cost += RoadTraversalPenalty;
            cost += GetSurfaceTraversalPenalty(path[i]);
        }

        return cost;
    }

    private bool IsRoadCell(Vector2Int cell)
    {
        return roadNetwork != null && roadNetwork.IsRoad(cell);
    }

    private int GetSurfaceTraversalPenalty(Vector2Int cell)
    {
        switch (gridSurface.GetSurface(cell))
        {
            case BuildSurface.PedestrianTarmac: return PedestrianTarmacTraversalPenalty;
            case BuildSurface.Tarmac: return TarmacTraversalPenalty;
            case BuildSurface.Foundation: return FoundationTraversalPenalty;
            case BuildSurface.Grass:
            default: return GrassTraversalPenalty;
        }
    }

    private List<Vector3> ConvertGridPathToWorld(List<Vector2Int> gridPath)
    {
        List<Vector3> worldPath = new List<Vector3>(gridPath.Count);

        foreach (Vector2Int cell in gridPath)
        {
            Vector3 position = gridManager.GridToWorldCenter(cell);
            position.y += pathHeightOffset;
            worldPath.Add(position);
        }

        return worldPath;
    }

    /// <summary>
    /// Removes unnecessary intermediate grid waypoints when a short,
    /// collision-safe straight segment can connect the remaining cells.
    /// A limited look-ahead preserves the overall shape of randomized routes.
    /// </summary>
    private List<Vector2Int> SmoothPath(
        List<Vector2Int> path,
        PedestrianAccessProfile accessProfile,
        bool allowOccupiedEndpoints = false,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null)
    {
        if (path == null || path.Count <= 2 || smoothingLookAheadCells <= 1)
            return path;

        List<Vector2Int> smoothedPath = new List<Vector2Int>();
        int anchorIndex = 0;
        smoothedPath.Add(path[0]);

        while (anchorIndex < path.Count - 1)
        {
            int furthestCandidate = Mathf.Min(
                path.Count - 1,
                anchorIndex + smoothingLookAheadCells);

            int chosenIndex = anchorIndex + 1;

            for (int candidateIndex = furthestCandidate;
                 candidateIndex > anchorIndex + 1;
                 candidateIndex--)
            {
                if (HasClearLineOfSight(
                    path[anchorIndex],
                    path[candidateIndex],
                    accessProfile,
                    allowOccupiedEndpoints && candidateIndex == path.Count - 1,
                    path[0], path[path.Count - 1],
                    allowedStartFootprint, allowedTargetFootprint))
                {
                    chosenIndex = candidateIndex;
                    break;
                }
            }

            smoothedPath.Add(path[chosenIndex]);
            anchorIndex = chosenIndex;
        }

        return smoothedPath;
    }

    /// <summary>
    /// Uses a grid traversal between cell centres and validates every
    /// crossed step with the same walkability, wall and corner rules as A*.
    /// </summary>
    private bool HasClearLineOfSight(
        Vector2Int from, Vector2Int to,
        PedestrianAccessProfile accessProfile = null,
        bool allowOccupiedDestination = false,
        Vector2Int routeStart = default,
        Vector2Int routeTarget = default,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null)
    {
        int deltaX = Mathf.Abs(to.x - from.x);
        int deltaY = Mathf.Abs(to.y - from.y);
        int stepX = from.x < to.x ? 1 : -1;
        int stepY = from.y < to.y ? 1 : -1;
        int error = deltaX - deltaY;

        Vector2Int current = from;

        while (current != to)
        {
            int doubledError = error * 2;
            Vector2Int next = current;

            if (doubledError > -deltaY)
            {
                error -= deltaY;
                next.x += stepX;
            }

            if (doubledError < deltaX)
            {
                error += deltaX;
                next.y += stepY;
            }

            if (!CanMoveBetween(
                current, next, accessProfile,
                allowOccupiedDestination && next == routeTarget,
                routeStart, routeTarget,
                allowedStartFootprint, allowedTargetFootprint))
                return false;

            current = next;
        }

        return true;
    }

    /// <summary>
    /// Checks whether a short world-space movement segment stays on walkable
    /// cells and crosses only permitted grid edges. Used to keep local
    /// pedestrian avoidance from steering through walls or blocked cells.
    /// </summary>
    public bool CanMoveBetweenWorldPositions(
        Vector3 fromWorld,
        Vector3 toWorld,
        Vector3 routeDestinationWorld,
        PedestrianAccessProfile accessProfile = null,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null)
    {
        if (!HasValidReferences())
            return false;

        Vector2Int from = gridManager.WorldToGrid(fromWorld);
        Vector2Int to = gridManager.WorldToGrid(toWorld);
        Vector2Int routeTarget = gridManager.WorldToGrid(routeDestinationWorld);
        bool movingIntoFinalCell = to == routeTarget;

        float segmentDistance = HorizontalDistance(fromWorld, toWorld);
        int samples = Mathf.Max(1, Mathf.CeilToInt(segmentDistance /
            Mathf.Max(0.1f, gridManager.CellSize * 0.2f)));
        for (int i = 0; i <= samples; i++)
        {
            Vector3 sample = Vector3.Lerp(fromWorld, toWorld,
                (float)i / samples);
            Vector2Int sampleCell = gridManager.WorldToGrid(sample);
            bool insideEndpointFootprint =
                IsInsideFootprint(sampleCell, allowedStartFootprint) ||
                IsInsideFootprint(sampleCell, allowedTargetFootprint);
            bool isFinalTargetSample =
                i == samples &&
                HorizontalDistance(sample, routeDestinationWorld) <= 0.05f;
            bool isInitialStartSample = i == 0;
            float sampleClearance =
                insideEndpointFootprint &&
                (isInitialStartSample || isFinalTargetSample)
                    ? 0f
                    : localObstacleClearance;

            if (gridSurface.IsWorldPositionBlockedByDynamicObstacle(
                    sample, sampleClearance) ||
                (gridSurface.HasUnrepresentedDynamicObstacleAt(sampleCell) &&
                 !insideEndpointFootprint))
                return false;
        }

        if (from == to)
        {
            return IsSecurityAreaAccessible(to, accessProfile, from, true, routeTarget) &&
                   IsWalkableForRoute(
                       to, from, routeTarget, movingIntoFinalCell,
                       allowedStartFootprint, allowedTargetFootprint);
        }

        return HasClearLineOfSight(
            from, to, accessProfile, true,
            from, routeTarget,
            allowedStartFootprint, allowedTargetFootprint);
    }

    /// <summary>
    /// Returns the first concrete reason a live movement segment is rejected.
    /// Call only from debug logging paths; this intentionally builds a string.
    /// </summary>
    public string GetMovementRejectionReason(
        Vector3 fromWorld,
        Vector3 toWorld,
        Vector3 routeDestinationWorld,
        PedestrianAccessProfile accessProfile = null,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null)
    {
        if (!HasValidReferences())
            return "Pathfinder references are incomplete.";

        Vector2Int from = gridManager.WorldToGrid(fromWorld);
        Vector2Int to = gridManager.WorldToGrid(toWorld);
        Vector2Int routeTarget = gridManager.WorldToGrid(routeDestinationWorld);

        if (from == to)
            return GetCellMovementRejectionReason(
                to, from, routeTarget, to == routeTarget,
                accessProfile, allowedStartFootprint, allowedTargetFootprint);

        int deltaX = Mathf.Abs(to.x - from.x);
        int deltaY = Mathf.Abs(to.y - from.y);
        int stepX = from.x < to.x ? 1 : -1;
        int stepY = from.y < to.y ? 1 : -1;
        int error = deltaX - deltaY;
        Vector2Int current = from;

        while (current != to)
        {
            int doubledError = error * 2;
            Vector2Int next = current;

            if (doubledError > -deltaY)
            {
                error -= deltaY;
                next.x += stepX;
            }

            if (doubledError < deltaX)
            {
                error += deltaX;
                next.y += stepY;
            }

            string reason = GetCanMoveBetweenRejectionReason(
                current, next, accessProfile, from, routeTarget,
                next == routeTarget, allowedStartFootprint, allowedTargetFootprint);

            if (reason != null)
                return $"segment {current} -> {next}: {reason}";

            current = next;
        }

        return "Movement validation returned false, but diagnostic checks found no blocking cell or edge.";
    }

    private string GetCanMoveBetweenRejectionReason(
        Vector2Int from,
        Vector2Int to,
        PedestrianAccessProfile accessProfile,
        Vector2Int routeStart,
        Vector2Int routeTarget,
        bool allowOccupiedDestination,
        PlacedBuilding allowedStartFootprint,
        PlacedBuilding allowedTargetFootprint)
    {
        string reason = GetCellMovementRejectionReason(
            to, routeStart, routeTarget, allowOccupiedDestination,
            accessProfile, allowedStartFootprint, allowedTargetFootprint);

        if (reason != null)
            return reason;

        Vector2Int difference = to - from;
        if (difference.x != 0 && difference.y != 0)
        {
            Vector2Int horizontal = from + new Vector2Int(difference.x, 0);
            Vector2Int vertical = from + new Vector2Int(0, difference.y);

            reason = GetCellMovementRejectionReason(
                horizontal, routeStart, routeTarget, false,
                accessProfile, allowedStartFootprint, allowedTargetFootprint);
            if (reason != null)
                return $"diagonal side cell {horizontal}: {reason}";

            reason = GetCellMovementRejectionReason(
                vertical, routeStart, routeTarget, false,
                accessProfile, allowedStartFootprint, allowedTargetFootprint);
            if (reason != null)
                return $"diagonal side cell {vertical}: {reason}";

            Vector2Int[] edgeFrom = { from, from, horizontal, vertical };
            Vector2Int[] edgeTo = { horizontal, vertical, to, to };
            for (int i = 0; i < edgeFrom.Length; i++)
            {
                reason = GetCardinalEdgeMovementRejectionReason(
                    edgeFrom[i], edgeTo[i], accessProfile, routeStart, routeTarget);
                if (reason != null)
                    return reason;
            }

            return null;
        }

        return GetCardinalEdgeMovementRejectionReason(
            from, to, accessProfile, routeStart, routeTarget);
    }

    private string GetCellMovementRejectionReason(
        Vector2Int cell,
        Vector2Int routeStart,
        Vector2Int routeTarget,
        bool allowOccupiedDestination,
        PedestrianAccessProfile accessProfile,
        PlacedBuilding allowedStartFootprint,
        PlacedBuilding allowedTargetFootprint)
    {
        if (!IsSecurityAreaAccessible(cell, accessProfile, routeStart, true, routeTarget))
        {
            if (securityAreaClassifier != null &&
                securityAreaClassifier.TryGetArea(cell, out SecurityArea area))
                return $"security access denied in {area} area (cell {cell}).";
            return $"security access denied at cell {cell}.";
        }

        if (!IsWalkableForRoute(
                cell, routeStart, routeTarget, allowOccupiedDestination,
                allowedStartFootprint, allowedTargetFootprint))
        {
            if (!gridManager.IsInsideGrid(cell))
                return $"cell {cell} is outside the grid.";

            BuildSurface surface = gridSurface.GetSurface(cell);
            if (surface != BuildSurface.Grass &&
                surface != BuildSurface.Foundation &&
                surface != BuildSurface.Tarmac &&
                surface != BuildSurface.PedestrianTarmac &&
                surface != BuildSurface.Road)
                return $"cell {cell} has non-walkable surface {surface}.";

            if (gridSurface.IsObstacle(cell))
                return $"cell {cell} is marked as an obstacle.";

            if (gridSurface.HasDynamicObstacleAt(cell))
                return $"cell {cell} is occupied by a dynamic vehicle obstacle.";

            if (gridOccupancy.TryGetOccupant(cell, out GameObject occupant) &&
                occupant != null)
            {
                PlacedBuilding building = occupant.GetComponent<PlacedBuilding>();
                if (building != null && building.Definition != null &&
                    building.Definition.blocksPathfinding)
                    return $"cell {cell} is occupied by blocking building '{occupant.name}'.";
                return $"cell {cell} is occupied by '{occupant.name}' and is not an allowed endpoint.";
            }

            return $"cell {cell} failed walkability validation.";
        }

        return null;
    }

    private string GetCardinalEdgeMovementRejectionReason(
        Vector2Int from,
        Vector2Int to,
        PedestrianAccessProfile accessProfile,
        Vector2Int routeStart,
        Vector2Int routeTarget)
    {
        if (!IsSecurityAreaAccessible(to, accessProfile, routeStart, true, routeTarget))
            return $"security access denied crossing into cell {to}.";

        Vector2Int difference = to - from;
        GridEdge crossedEdge;
        if (difference == Vector2Int.right)
            crossedEdge = new GridEdge(new Vector2Int(from.x + 1, from.y), EdgeDirection.Vertical);
        else if (difference == Vector2Int.left)
            crossedEdge = new GridEdge(new Vector2Int(from.x, from.y), EdgeDirection.Vertical);
        else if (difference == Vector2Int.up)
            crossedEdge = new GridEdge(new Vector2Int(from.x, from.y + 1), EdgeDirection.Horizontal);
        else if (difference == Vector2Int.down)
            crossedEdge = new GridEdge(new Vector2Int(from.x, from.y), EdgeDirection.Horizontal);
        else
            return $"invalid cardinal edge from {from} to {to}.";

        if (!edgeOccupancy.TryGetOccupant(crossedEdge, out GameObject edgeOccupant))
            return null;
        if (edgeOccupant == null)
            return $"edge {from} -> {to} has a null registered occupant.";

        PlacedBuilding edgeBuilding = edgeOccupant.GetComponent<PlacedBuilding>();
        if (edgeBuilding == null || edgeBuilding.Definition == null ||
            edgeBuilding.Definition.category != BuildCategory.Door)
            return $"edge {from} -> {to} is blocked by '{edgeOccupant.name}'.";

        DoorAccessController doorAccess = edgeOccupant.GetComponent<DoorAccessController>();
        if (doorAccess == null)
            return null;

        string doorRejection =
            doorAccess.GetPassageRejectionReason(accessProfile, from, to);

        return doorRejection != null
            ? $"door '{edgeOccupant.name}' denied passage: {doorRejection} " +
              $"(edge {from} -> {to})."
            : null;
    }

    public bool TryFindPath(
        Vector2Int start,
        Vector2Int target,
        out List<Vector2Int> path,
        PedestrianAccessProfile accessProfile = null)
    {
        path = FindPath(start, target, accessProfile);
        return path.Count > 0;
    }

    public bool IsWalkable(Vector2Int cell)
    {
        if (!HasValidReferences() ||
            !gridManager.IsInsideGrid(cell))
        {
            return false;
        }

        BuildSurface surface = gridSurface.GetSurface(cell);

        if (surface != BuildSurface.Grass &&
            surface != BuildSurface.Foundation &&
            surface != BuildSurface.Tarmac &&
            surface != BuildSurface.PedestrianTarmac &&
            surface != BuildSurface.Road)
        {
            return false;
        }

        if (gridSurface.IsObstacle(cell) ||
            gridSurface.HasDynamicObstacleAt(cell))
            return false;

        // Check the occupancy registry directly as well as the obstacle map.
        // This also covers buildings restored from a save before their obstacle
        // registration component has had an update to synchronize.
        if (gridOccupancy != null &&
            gridOccupancy.TryGetOccupant(cell, out GameObject occupant) &&
            occupant != null)
        {
            PlacedBuilding building = occupant.GetComponent<PlacedBuilding>();

            if (building != null &&
                building.Definition != null &&
                building.Definition.blocksPathfinding)
            {
                return false;
            }
        }

        return true;
    }

    public bool TryGetSecurityAreaAtWorldPosition(
        Vector3 worldPosition,
        out SecurityArea area)
    {
        area = SecurityArea.Unclassified;
        if (!HasValidReferences() || securityAreaClassifier == null)
            return false;

        return securityAreaClassifier.TryGetArea(
            gridManager.WorldToGrid(worldPosition), out area);
    }

    public bool IsSecurityAreaAccessibleAtWorldPosition(
        Vector3 worldPosition,
        PedestrianAccessProfile accessProfile,
        bool allowScreeningApproach = false)
    {
        if (!HasValidReferences() || securityAreaClassifier == null)
            return true;

        Vector2Int cell = gridManager.WorldToGrid(worldPosition);
        return IsSecurityAreaAccessible(
            cell, accessProfile, cell, false, cell, allowScreeningApproach);
    }

    private bool IsSecurityAreaAccessible(
        Vector2Int cell,
        PedestrianAccessProfile accessProfile,
        Vector2Int routeStart = default,
        bool allowScreeningExitStartCell = false,
        Vector2Int routeTarget = default,
        bool allowScreeningApproach = false)
    {
        if (securityAreaClassifier == null ||
            !securityAreaClassifier.TryGetArea(cell, out SecurityArea area))
        {
            // Do not block pedestrian movement while classification is not ready.
            return true;
        }

        switch (area)
        {
            case SecurityArea.Unsecure:
                return accessProfile == null ||
                       !accessProfile.IsSecurityScreened ||
                       accessProfile.CanAccessUnsecureArea;

            case SecurityArea.Unclassified:
                return true;

            case SecurityArea.Security:
                return accessProfile != null &&
                       ((!accessProfile.IsSecurityScreened &&
                         (accessProfile.CanEnterSecurityAreaForScreening ||
                          allowScreeningApproach)) ||
                        (accessProfile.IsSecurityScreened &&
                         accessProfile.CanCompleteScreeningExit));

            case SecurityArea.Secure:
                return accessProfile != null &&
                       accessProfile.IsSecurityScreened;

            case SecurityArea.Critical:
                return accessProfile != null &&
                       accessProfile.IsSecurityScreened &&
                       accessProfile.CanAccessCriticalArea;

            default:
                return false;
        }
    }

    private bool IsWalkableForRoute(
        Vector2Int cell,
        Vector2Int routeStart,
        Vector2Int routeTarget,
        bool allowOccupiedDestination,
        PlacedBuilding allowedStartFootprint,
        PlacedBuilding allowedTargetFootprint)
    {
        // Building footprints permit traversal through their static building
        // occupancy. Around an endpoint footprint, represented dynamic
        // obstacles are deferred to the local fine-grid geometry checks;
        // legacy dynamic obstacles remain fully blocked.
        bool isInsideAllowedFootprint =
            IsInsideFootprint(cell, allowedStartFootprint) ||
            IsInsideFootprint(cell, allowedTargetFootprint);
        bool isInsideLocalNavigationArea =
            IsInsideFineNavigationArea(cell, allowedStartFootprint) ||
            IsInsideFineNavigationArea(cell, allowedTargetFootprint);

        bool isAllowedEndpoint = allowOccupiedDestination &&
            (cell == routeTarget || cell == routeStart);

        bool canUseFineDynamicGeometry =
            isInsideLocalNavigationArea &&
            !gridSurface.HasUnrepresentedDynamicObstacleAt(cell);

        if (!isAllowedEndpoint &&
            HasValidReferences() &&
            gridSurface.HasDynamicObstacleAt(cell) &&
            !canUseFineDynamicGeometry)
        {
            return false;
        }

        if (isInsideAllowedFootprint)
        {
            if (!HasValidReferences() || !gridManager.IsInsideGrid(cell))
                return false;

            BuildSurface surface = gridSurface.GetSurface(cell);
            return surface == BuildSurface.Grass ||
                   surface == BuildSurface.Foundation ||
                   surface == BuildSurface.Tarmac ||
                   surface == BuildSurface.PedestrianTarmac ||
                   surface == BuildSurface.Road;
        }

        if (allowOccupiedDestination && cell == routeTarget)
            return IsWalkableEndpoint(cell);

        if (allowOccupiedDestination && cell == routeStart)
            return IsWalkableEndpoint(cell);

        if (canUseFineDynamicGeometry &&
            gridSurface.HasDynamicObstacleAt(cell))
            return IsWalkableIgnoringDynamicObstacle(cell);

        return IsWalkable(cell);
    }

    private bool IsWalkableIgnoringDynamicObstacle(Vector2Int cell)
    {
        if (!HasValidReferences() || !gridManager.IsInsideGrid(cell))
            return false;

        BuildSurface surface = gridSurface.GetSurface(cell);
        if (surface != BuildSurface.Grass &&
            surface != BuildSurface.Foundation &&
            surface != BuildSurface.Tarmac &&
            surface != BuildSurface.PedestrianTarmac &&
            surface != BuildSurface.Road)
            return false;

        if (gridSurface.GetObstacleOwner(cell) != null)
            return false;

        if (gridOccupancy != null &&
            gridOccupancy.TryGetOccupant(cell, out GameObject occupant) &&
            occupant != null)
        {
            PlacedBuilding building = occupant.GetComponent<PlacedBuilding>();
            if (building != null && building.Definition != null &&
                building.Definition.blocksPathfinding)
                return false;
        }

        return true;
    }

    private static bool IsInsideFineNavigationArea(
        Vector2Int cell,
        PlacedBuilding building)
    {
        if (building == null || building.IsEdgeBuilding ||
            building.IsSurfacePlaced)
            return false;

        Vector2Int origin = building.Origin;
        return cell.x >= origin.x - 1 &&
               cell.y >= origin.y - 1 &&
               cell.x < origin.x + Mathf.Max(1, building.Width) + 1 &&
               cell.y < origin.y + Mathf.Max(1, building.Depth) + 1;
    }

    private static bool IsInsideFootprint(Vector2Int cell, PlacedBuilding building)
    {
        if (building == null || building.IsEdgeBuilding || building.IsSurfacePlaced)
            return false;

        Vector2Int origin = building.Origin;
        return cell.x >= origin.x &&
               cell.y >= origin.y &&
               cell.x < origin.x + Mathf.Max(1, building.Width) &&
               cell.y < origin.y + Mathf.Max(1, building.Depth);
    }

    // The first and last cells represent the pedestrian's departure and
    // destination points. They may be inside an occupied gate/stop footprint,
    // so ignore cell occupancy and obstacle flags for these two cells only.
    // The surface and grid bounds must still be valid, and all crossed edges
    // remain subject to the normal door/wall access checks.
    private bool IsWalkableEndpoint(Vector2Int cell)
    {
        if (!HasValidReferences() || !gridManager.IsInsideGrid(cell))
            return false;

        BuildSurface surface = gridSurface.GetSurface(cell);
        return surface == BuildSurface.Grass ||
               surface == BuildSurface.Foundation ||
               surface == BuildSurface.Tarmac ||
               surface == BuildSurface.PedestrianTarmac ||
               surface == BuildSurface.Road;
    }

    private bool CanMoveBetween(
        Vector2Int from,
        Vector2Int to,
        PedestrianAccessProfile accessProfile,
        bool allowOccupiedDestination = false,
        Vector2Int routeStart = default,
        Vector2Int routeTarget = default,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null)
    {
        if (!IsSecurityAreaAccessible(to, accessProfile, routeStart, true, routeTarget) ||
            !IsWalkableForRoute(
                to, routeStart, routeTarget, allowOccupiedDestination,
                allowedStartFootprint, allowedTargetFootprint))
            return false;

        Vector2Int difference = to - from;

        // Diagonal movement is allowed only when both adjacent cells are
        // walkable and all four edges around the shared corner are clear.
        // This prevents cutting through wall corners or squeezing between
        // blocked cells.
        if (difference.x != 0 && difference.y != 0)
        {
            Vector2Int horizontalCell =
                from + new Vector2Int(difference.x, 0);
            Vector2Int verticalCell =
                from + new Vector2Int(0, difference.y);

            if (!IsSecurityAreaAccessible(horizontalCell, accessProfile, routeStart, true, routeTarget) ||
                !IsSecurityAreaAccessible(verticalCell, accessProfile, routeStart, true, routeTarget) ||
                !IsWalkableForRoute(horizontalCell, routeStart, routeTarget, false, allowedStartFootprint, allowedTargetFootprint) ||
                !IsWalkableForRoute(verticalCell, routeStart, routeTarget, false, allowedStartFootprint, allowedTargetFootprint))
            {
                return false;
            }

            return CanMoveCardinal(from, horizontalCell, accessProfile, routeStart, routeTarget, true) &&
                   CanMoveCardinal(from, verticalCell, accessProfile, routeStart, routeTarget, true) &&
                   CanMoveCardinal(horizontalCell, to, accessProfile, routeStart, routeTarget, true) &&
                   CanMoveCardinal(verticalCell, to, accessProfile, routeStart, routeTarget, true);
        }

        return CanMoveCardinal(from, to, accessProfile, routeStart, routeTarget, true);
    }

    private bool CanMoveCardinal(
        Vector2Int from,
        Vector2Int to,
        PedestrianAccessProfile accessProfile,
        Vector2Int routeStart = default,
        Vector2Int routeTarget = default,
        bool allowScreeningExitStartCell = false)
    {
        if (!IsSecurityAreaAccessible(
                to, accessProfile, routeStart, allowScreeningExitStartCell, routeTarget))
            return false;

        Vector2Int difference = to - from;
        GridEdge crossedEdge;

        if (difference == Vector2Int.right)
        {
            crossedEdge = new GridEdge(
                new Vector2Int(from.x + 1, from.y),
                EdgeDirection.Vertical);
        }
        else if (difference == Vector2Int.left)
        {
            crossedEdge = new GridEdge(
                new Vector2Int(from.x, from.y),
                EdgeDirection.Vertical);
        }
        else if (difference == Vector2Int.up)
        {
            crossedEdge = new GridEdge(
                new Vector2Int(from.x, from.y + 1),
                EdgeDirection.Horizontal);
        }
        else if (difference == Vector2Int.down)
        {
            crossedEdge = new GridEdge(
                new Vector2Int(from.x, from.y),
                EdgeDirection.Horizontal);
        }
        else
        {
            return false;
        }

        if (!edgeOccupancy.TryGetOccupant(
                crossedEdge,
                out GameObject edgeOccupant))
        {
            return true;
        }

        if (edgeOccupant == null)
            return false;

        PlacedBuilding edgeBuilding =
            edgeOccupant.GetComponent<PlacedBuilding>();

        // Door objects occupy the same grid edges as walls. Their optional
        // access controller decides whether this pedestrian may cross.
        if (edgeBuilding == null ||
            edgeBuilding.Definition == null ||
            edgeBuilding.Definition.category != BuildCategory.Door)
        {
            return false;
        }

        DoorAccessController doorAccess =
            edgeOccupant.GetComponent<DoorAccessController>();

        // Existing doors without a controller remain unrestricted.
        return doorAccess == null || doorAccess.CanPass(accessProfile, from, to);
    }

    private bool HasValidReferences()
    {
        if (gridManager != null &&
            gridSurface != null &&
            gridOccupancy != null &&
            edgeOccupancy != null)
        {
            return true;
        }

        ResolveReferences();

        return gridManager != null &&
               gridSurface != null &&
               gridOccupancy != null &&
               edgeOccupancy != null;
    }

    private int NextRandom(int exclusiveMaximum)
    {
        uint value = (uint)randomState;
        value ^= value << 13;
        value ^= value >> 17;
        value ^= value << 5;
        randomState = unchecked((int)value);
        return (int)(value % (uint)exclusiveMaximum);
    }

    private static int GetHeuristic(Vector2Int from, Vector2Int to)
    {
        int deltaX = Mathf.Abs(from.x - to.x);
        int deltaY = Mathf.Abs(from.y - to.y);
        int diagonalSteps = Mathf.Min(deltaX, deltaY);
        int straightSteps = Mathf.Max(deltaX, deltaY) - diagonalSteps;

        return diagonalSteps * DiagonalMoveCost +
               straightSteps * StraightMoveCost;
    }

    private static List<Vector2Int> ReconstructPath(
        Dictionary<Vector2Int, Vector2Int> cameFrom,
        Vector2Int start,
        Vector2Int target)
    {
        List<Vector2Int> path = new List<Vector2Int>();
        Vector2Int current = target;
        path.Add(current);

        while (current != start)
        {
            if (!cameFrom.TryGetValue(current, out Vector2Int previous))
                return new List<Vector2Int>();

            current = previous;
            path.Add(current);
        }

        path.Reverse();
        return path;
    }

    private struct OpenNode
    {
        public Vector2Int Position;
        public int G;
        public int H;
        public int Order;
        public int F => G + H;

        public OpenNode(Vector2Int position, int g, int h, int order)
        {
            Position = position;
            G = g;
            H = h;
            Order = order;
        }
    }

    private static void Enqueue(List<OpenNode> heap, OpenNode node)
    {
        heap.Add(node);
        int index = heap.Count - 1;

        while (index > 0)
        {
            int parent = (index - 1) / 2;

            if (!ComesBefore(node, heap[parent]))
                break;

            heap[index] = heap[parent];
            index = parent;
        }

        heap[index] = node;
    }

    private static OpenNode Dequeue(List<OpenNode> heap)
    {
        OpenNode result = heap[0];
        int lastIndex = heap.Count - 1;
        OpenNode last = heap[lastIndex];
        heap.RemoveAt(lastIndex);

        if (heap.Count == 0)
            return result;

        int index = 0;

        while (true)
        {
            int left = index * 2 + 1;

            if (left >= heap.Count)
                break;

            int right = left + 1;
            int bestChild =
                right < heap.Count && ComesBefore(heap[right], heap[left])
                    ? right
                    : left;

            if (!ComesBefore(heap[bestChild], last))
                break;

            heap[index] = heap[bestChild];
            index = bestChild;
        }

        heap[index] = last;
        return result;
    }

    private static bool ComesBefore(OpenNode a, OpenNode b)
    {
        if (a.F != b.F)
            return a.F < b.F;

        if (a.H != b.H)
            return a.H < b.H;

        return a.Order < b.Order;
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
