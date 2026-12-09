using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(AirportVehicleTrafficFollowing))]
public class AirportGroundVehicleMovement : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    [Header("Grid References")]
    [SerializeField] private GridManager gridManager;
    [SerializeField] private GridOccupancy gridOccupancy;
    [SerializeField] private GridSurface gridSurface;
    [SerializeField] private RoadNetwork roadNetwork;
    [SerializeField] private TaxiwayNetwork taxiwayNetwork;

    [Header("Movement Costs")]
    [Min(1)]
    [SerializeField] private int grassMovementCost = 10;
    [Min(1)]
    [SerializeField] private int foundationMovementCost = 1;
    [Min(1)]
    [SerializeField] private int tarmacMovementCost = 1;
    [Min(1)]
    [SerializeField] private int taxiwayMovementCost = 5;
    [Min(1)]
    [SerializeField] private int runwayMovementCost = 5;
    [Min(1)]
    [SerializeField] private int pedestrianTarmacMovementCost = 1;
    [Min(1)]
    [SerializeField] private int roadMovementCost = 5;

    [Header("Clearance")]
    [Range(1, 5)]
    [SerializeField] private int foundationClearance = 1;
    [Range(1, 5)]
    [SerializeField] private int runwayClearance = 1;

    [Header("Pathfinding")]
    [Range(1, 50)]
    [SerializeField] private int maxPathNodesPerFrame = 50;

    [Header("Pathfinding Diagnostics")]
    [SerializeField] private int lastPathSearchFrames;
    [SerializeField] private int lastPathSearchExpandedCells;
    [SerializeField] private int lastPathSearchDequeuedNodes;

    [Header("Movement")]
    [Min(0.1f)]
    [SerializeField] private float movementSpeed = 3f;
    [Min(0.1f)]
    [SerializeField] private float rotationSpeed = 5f;
    [Min(0.01f)]
    [SerializeField] private float waypointArrivalDistance = 0.08f;
    [Min(0f)]
    [SerializeField] private float groundHeightOffset = 0.05f;

    [Header("Smooth Turns")]
    [Min(0.5f)]
    [SerializeField] private float turningRadiusInCells = 2f;
    [Range(4, 20)]
    [SerializeField] private int turnCurveResolution = 10;

    [Header("Final Parking Curve")]
    [Min(0.5f)]
    [SerializeField] private float parkingTurnDistanceInCells = 2f;
    [Min(0.5f)]
    [SerializeField] private float minimumParkingTurningRadiusInCells = 2f;
    [Min(0f)]
    [SerializeField] private float finalParkingAlignmentDistanceInCells = 2f;
    [Range(8, 30)]
    [SerializeField] private int parkingCurveResolution = 16;
    [SerializeField] private bool parkFacingWorldNegativeZ = true;

    private int parkingCurveStartIndex;
    private bool parkingCurveWasBuilt;
    private readonly List<Vector3> parkingPathPrefix =
        new List<Vector3>(256);
    private readonly DubinsCandidate[] dubinsCandidates =
        new DubinsCandidate[6];
    private readonly bool[] dubinsCandidateValid = new bool[6];
    private readonly bool[] dubinsCandidateTried = new bool[6];

    [Header("Runtime Status")]
    [SerializeField] private bool isMoving;
    [SerializeField] private string movementStatus = "Idle";
    [SerializeField] private int routeCellCount;
    [SerializeField] private int currentWaypointIndex;

    private readonly List<Vector3> movementPath =
        new List<Vector3>();
    private readonly List<Vector2Int> alternateParkingTargetCells =
        new List<Vector2Int>(2);
    private int nextAlternateParkingTargetIndex;
    private Vector2Int originalDestinationCell;

    private AirportVehicleTrafficFollowing trafficFollowing;
    private GuidedCargoTrailerFollower trailerFollower;

    private readonly List<Vector3> trailerSimulationPath =
        new List<Vector3>(256);
    private readonly List<TrailerPathPose> predictedVehiclePoses =
        new List<TrailerPathPose>(1024);
    private VehicleFootprintShape tugFootprintShape;
    private bool tugFootprintShapeValid;
    private float clearanceDetourHalfExtentX;
    private float clearanceDetourHalfExtentZ;

    // Reused A* workspace, following the pedestrian pathfinder's allocation-
    // conscious implementation. Searches run sequentially on Unity's main thread.
    private readonly List<VehicleOpenNode> pathOpenSet =
        new List<VehicleOpenNode>(256);
    private readonly Dictionary<Vector2Int, Vector2Int> pathCameFrom =
        new Dictionary<Vector2Int, Vector2Int>(256);
    private readonly Dictionary<Vector2Int, int> pathGScore =
        new Dictionary<Vector2Int, int>(256);
    private readonly HashSet<Vector2Int> pathClosedSet =
        new HashSet<Vector2Int>();

    // Reuse clearance results during one path-search frame. The cache is
    // cleared each frame so changes to the grid are picked up.
    private readonly Dictionary<Vector2Int, bool> clearanceCache =
        new Dictionary<Vector2Int, bool>(256);

    private static readonly Vector2Int[] PathNeighborOffsets =
    {
        Vector2Int.up,
        Vector2Int.right,
        Vector2Int.down,
        Vector2Int.left,
        new Vector2Int(1, 1),
        new Vector2Int(1, -1),
        new Vector2Int(-1, -1),
        new Vector2Int(-1, 1)
    };

    private Vector3 destination;
    private Vector3 lastRequestedDestination;
    private Vector3 pendingDestination;

    private Transform destinationFacingTransform;
    private Transform lastRequestedFacingTransform;
    private Transform pendingFacingTransform;

    private GameObject currentDestinationFootprintOwner;
    private GameObject currentSourceFootprintOwner;
    private GameObject lastRequestedDestinationFootprintOwner;
    private GameObject pendingDestinationFootprintOwner;

    private bool hasLastRequestedDestination;
    private int lastObservedDynamicObstacleRevision = -1;
    private bool isCalculatingPath;
    private bool isClearanceDetourSearch;
    private Vector2Int pathStart;
    private Vector2Int pathTarget;
    private int pathInsertionOrder;
    private int pathMinimumMovementCost;
    private int pathSearchFrames;
    private int pathSearchDequeuedNodes;
    private int rejectedOutOfBounds;
    private int rejectedFoundation;
    private int rejectedClearance;
    private int rejectedOccupied;
    private int rejectedObstacle;
    private float movementHeight;

    public bool IsMoving => isMoving || isCalculatingPath;
    public bool IsCalculatingPath => isCalculatingPath;
    public string MovementStatus => movementStatus;
    public int RouteCellCount => routeCellCount;
    public int CurrentWaypointIndex => currentWaypointIndex;
    public IReadOnlyList<Vector3> MovementPath => movementPath;

    public float MovementSpeed
    {
        get => movementSpeed;
        set => movementSpeed = Mathf.Max(0.1f, value);
    }

    public float RotationSpeed
    {
        get => rotationSpeed;
        set => rotationSpeed = Mathf.Max(0.1f, value);
    }

    private void Awake()
    {
        trafficFollowing = GetComponent<AirportVehicleTrafficFollowing>();
        trailerFollower = GetComponent<GuidedCargoTrailerFollower>();

        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (gridOccupancy == null)
            gridOccupancy = FindAnyObjectByType<GridOccupancy>();

        if (gridSurface == null)
            gridSurface = FindAnyObjectByType<GridSurface>();

        if (roadNetwork == null)
            roadNetwork = FindAnyObjectByType<RoadNetwork>();

        if (taxiwayNetwork == null)
            taxiwayNetwork = FindAnyObjectByType<TaxiwayNetwork>();

        if (gridManager == null)
        {
            Fail("GridManager was not found.");
            return;
        }

        if (gridOccupancy == null)
        {
            Fail("GridOccupancy was not found.");
            return;
        }

        if (gridSurface == null)
        {
            Fail("GridSurface was not found.");
            return;
        }

        if (taxiwayNetwork == null)
        {
            Fail("TaxiwayNetwork was not found.");
            return;
        }

        if (roadNetwork == null)
        {
            Fail("RoadNetwork was not found.");
            return;
        }

        grassMovementCost = Mathf.Max(1, grassMovementCost);
        foundationMovementCost = Mathf.Max(1, foundationMovementCost);
        tarmacMovementCost = Mathf.Max(1, tarmacMovementCost);
        taxiwayMovementCost = Mathf.Max(1, taxiwayMovementCost);
        runwayMovementCost = Mathf.Max(1, runwayMovementCost);
        pedestrianTarmacMovementCost = Mathf.Max(1, pedestrianTarmacMovementCost);
        roadMovementCost = Mathf.Max(1, roadMovementCost);
        foundationClearance = Mathf.Clamp(foundationClearance, 1, 5);
        runwayClearance = Mathf.Clamp(runwayClearance, 1, 5);

        movementHeight = transform.position.y + groundHeightOffset;
    }

    private void Update()
    {
        if (isCalculatingPath)
            ProcessPathSearchFrame();
        else if (isMoving)
            UpdateMovement();
    }

    /// <summary>
    /// Legacy compatibility method. Home-area exemptions are no longer
    /// special-cased; the source or destination footprint is resolved
    /// directly from the grid cell occupied by the vehicle or target.
    /// </summary>
    public void SetHomeArea(Transform spawnPoint)
    {
        // Kept so existing vehicle spawners remain source-compatible.
    }

    /// <summary>
    /// Recalculates the fixed movement height after a spawner adjusts the
    /// vehicle root to align its collider with the ground.
    /// </summary>
    public void RefreshMovementHeight()
    {
        movementHeight = transform.position.y + groundHeightOffset;
    }

    /// <summary>
    /// Starts route calculation with an optional final facing direction.\n    /// Returns true when the request is accepted; completion is asynchronous.
    /// </summary>
    public bool MoveTo(
        Vector3 worldDestination,
        Transform facingTransform = null)
    {
        return MoveToInternal(
            worldDestination,
            facingTransform,
            null);
    }

    /// <summary>
    /// Movement to a destination building. Its complete registered
    /// grid footprint is permitted along this route.
    /// </summary>
    public bool MoveTo(
        Vector3 worldDestination,
        GameObject destinationFootprintOwner)
    {
        return MoveToInternal(
            worldDestination,
            null,
            destinationFootprintOwner);
    }

    /// <summary>
    /// Movement with both a final facing direction and a permitted
    /// destination building footprint.
    /// </summary>
    public bool MoveTo(
        Vector3 worldDestination,
        Transform facingTransform,
        GameObject destinationFootprintOwner)
    {
        return MoveToInternal(
            worldDestination,
            facingTransform,
            destinationFootprintOwner);
    }

    private bool MoveToInternal(
        Vector3 worldDestination,
        Transform facingTransform,
        GameObject destinationFootprintOwner)
    {
        pendingDestination = worldDestination;
        pendingFacingTransform = facingTransform;
        pendingDestinationFootprintOwner = destinationFootprintOwner;

        currentDestinationFootprintOwner = null;
        currentSourceFootprintOwner = null;

        isMoving = false;
        isCalculatingPath = false;
        movementPath.Clear();
        trafficFollowing?.SetStationaryPosition(transform.position);
        currentWaypointIndex = 0;
        routeCellCount = 0;
        movementStatus = "Calculating route";
        if (!HasRequiredReferences())        {
            Fail("Cannot move: one or more grid references are missing.");
            return false;
        }
        Vector2Int startCell =
            gridManager.WorldToGrid(transform.position);

        Vector2Int targetCell =
            gridManager.WorldToGrid(worldDestination);

        originalDestinationCell = targetCell;
        BuildAlternateParkingTargets(worldDestination, targetCell);

        if (!gridManager.IsInsideGrid(startCell) ||
            !gridManager.IsInsideGrid(targetCell))
        {
            Fail(
                $"Start or target is outside the grid. " +
                $"Start: {startCell}, Target: {targetCell}");
            return false;
        }

        currentSourceFootprintOwner = ResolveFootprintOwner(startCell);
        currentDestinationFootprintOwner =
            pendingDestinationFootprintOwner != null
                ? pendingDestinationFootprintOwner
                : ResolveFootprintOwner(targetCell);

        BeginPathSearch(startCell, targetCell);
        if (movementStatus.StartsWith("Failed:"))
            TryStartNextParkingApproachSearch(movementStatus);

        return !movementStatus.StartsWith("Failed:");
    }

    private bool HasRequiredReferences()
    {
        return gridManager != null &&
               gridOccupancy != null &&
               gridSurface != null &&
               roadNetwork != null &&
               taxiwayNetwork != null;
    }

    private void BuildAlternateParkingTargets(
        Vector3 worldDestination,
        Vector2Int destinationCell)
    {
        alternateParkingTargetCells.Clear();
        nextAlternateParkingTargetIndex = 0;

        float cellSize = GetGridCellSize();
        if (cellSize <= 0.001f)
            return;

        Vector3 parkingDirection =
            pendingFacingTransform != null
                ? pendingFacingTransform.forward
                : (parkFacingWorldNegativeZ ? Vector3.back : Vector3.forward);
        parkingDirection.y = 0f;

        if (parkingDirection.sqrMagnitude < 0.0001f)
            return;

        parkingDirection.Normalize();

        float stagingDistance = cellSize * Mathf.Max(
            4f,
            finalParkingAlignmentDistanceInCells +
            parkingTurnDistanceInCells * 2f + 1f);

        // First try the far side of the destination, then extend the normal
        // approach line farther behind the parking position.
        AddAlternateParkingTarget(
            worldDestination + parkingDirection * stagingDistance,
            destinationCell);
        AddAlternateParkingTarget(
            worldDestination - parkingDirection * stagingDistance,
            destinationCell);
    }

    private void AddAlternateParkingTarget(
        Vector3 worldPosition,
        Vector2Int destinationCell)
    {
        Vector2Int cell = gridManager.WorldToGrid(worldPosition);

        if (cell == destinationCell ||
            alternateParkingTargetCells.Contains(cell) ||
            !gridManager.IsInsideGrid(cell) ||
            gridSurface.HasDynamicObstacleAt(cell) ||
            gridSurface.GetSurface(cell) == BuildSurface.Foundation ||
            IsWithinFoundationOrRunwayClearance(cell) ||
            gridOccupancy.IsOccupied(cell) ||
            gridSurface.IsObstacle(cell))
        {
            return;
        }

        alternateParkingTargetCells.Add(cell);
    }

    private bool TryStartNextParkingApproachSearch(string previousFailure)
    {
        while (nextAlternateParkingTargetIndex <
               alternateParkingTargetCells.Count)
        {
            Vector2Int alternateTarget =
                alternateParkingTargetCells[nextAlternateParkingTargetIndex++];

            if (!gridManager.IsInsideGrid(alternateTarget) ||
                gridSurface.HasDynamicObstacleAt(alternateTarget) ||
                gridSurface.GetSurface(alternateTarget) == BuildSurface.Foundation ||
                IsWithinFoundationOrRunwayClearance(alternateTarget) ||
                gridOccupancy.IsOccupied(alternateTarget) ||
                gridSurface.IsObstacle(alternateTarget))
            {
                continue;
            }

            Log(
                $"{name}: Primary parking approach failed ({previousFailure}). " +
                $"Trying alternate staging cell {alternateTarget} " +
                $"({nextAlternateParkingTargetIndex}/{alternateParkingTargetCells.Count}).",
                this);

            BeginPathSearch(pathStart, alternateTarget);
            if (!movementStatus.StartsWith("Failed:"))
                return true;
        }

        return false;
    }

    [ContextMenu("Recalculate Last Route")]
    public bool RecalculateLastRoute()
    {
        if (!hasLastRequestedDestination)
        {
            LogWarning(
                $"{name}: There is no previous destination to recalculate.",
                this);
            return false;
        }

        if (isMoving || isCalculatingPath)
        {
            LogWarning(
                $"{name}: Cannot recalculate while the vehicle is moving or calculating a route. " +
                "Stop the vehicle first.",
                this);
            return false;
        }

        bool routeStarted = MoveToInternal(
            lastRequestedDestination,
            lastRequestedFacingTransform,
            lastRequestedDestinationFootprintOwner);

        Log(
            $"{name}: Manual route recalculation " +
            (routeStarted ? "started." : "failed.") +
            $" Destination: {lastRequestedDestination}.",
            this);

        return routeStarted;
    }

    // ---------------------------------------------------------------------
    // Source and destination footprint ownership
    // ---------------------------------------------------------------------

    private GameObject ResolveFootprintOwner(Vector2Int cell)
    {
        if (gridOccupancy.TryGetOccupant(cell, out GameObject occupant) &&
            occupant != null)
        {
            return occupant;
        }

        GameObject obstacleOwner = gridSurface.GetObstacleOwner(cell);
        if (obstacleOwner != null)
            return obstacleOwner;

        return gridSurface.GetSurfaceOwner(cell);
    }

    private bool IsSourceOrDestinationFootprintCell(Vector2Int cell)
    {
        return IsCellOwnedBy(cell, currentSourceFootprintOwner) ||
               IsCellOwnedBy(cell, currentDestinationFootprintOwner);
    }

    private bool IsCellOwnedBy(Vector2Int cell, GameObject owner)
    {
        if (owner == null)
            return false;

        return gridOccupancy.IsOccupiedBy(cell, owner) ||
               gridSurface.IsObstacleOwnedBy(cell, owner) ||
               gridSurface.IsSurfaceOwner(cell, owner);
    }

    private bool IsPathEndpointOrFootprintCell(Vector2Int cell)
    {
        return cell == pathStart ||
               cell == pathTarget ||
               IsSourceOrDestinationFootprintCell(cell);
    }

    // ---------------------------------------------------------------------
    // A* pathfinding
    // ---------------------------------------------------------------------

    private void BeginPathSearch(Vector2Int start, Vector2Int target)
    {
        pathStart = start;
        pathTarget = target;
        isClearanceDetourSearch = false;
        pathSearchFrames = 0;
        pathSearchDequeuedNodes = 0;
        clearanceCache.Clear();
        lastPathSearchFrames = 0;
        lastPathSearchExpandedCells = 0;
        lastPathSearchDequeuedNodes = 0;

        // Dynamic obstacles (parked/taxiing aircraft) are never exempted,
        // even when they overlap a permitted building footprint.
        if (gridSurface.HasDynamicObstacleAt(target))
        {
            Fail("No route: target is occupied by a dynamic obstacle.");
            return;
        }

        if (start == target)
        {
            CompletePathSearch(new List<Vector2Int> { start });
            return;
        }

        bool targetObstacle = gridSurface.IsObstacle(target);
        bool targetIsPermittedFootprintCell =
            IsSourceOrDestinationFootprintCell(target);

        if (logToConsole)
        {
            bool targetOccupied = gridOccupancy.IsOccupied(target);
            bool targetOccupiedByDestination =
                currentDestinationFootprintOwner != null &&
                gridOccupancy.IsOccupiedBy(target, currentDestinationFootprintOwner);
            bool targetObstacleOwnedByDestination =
                currentDestinationFootprintOwner != null &&
                gridSurface.IsObstacleOwnedBy(target, currentDestinationFootprintOwner);
            bool targetSurfaceOwnedByDestination =
                currentDestinationFootprintOwner != null &&
                gridSurface.IsSurfaceOwner(target, currentDestinationFootprintOwner);

            Log(
                $"{name}: PATHFINDING TARGET DIAGNOSTICS\n" +
                $"Start: {start}, Target: {target}\n" +
                $"Destination footprint owner: {(currentDestinationFootprintOwner != null ? currentDestinationFootprintOwner.name : "None")}\n" +
                $"Destination footprint owner ID: {(currentDestinationFootprintOwner != null ? currentDestinationFootprintOwner.GetEntityId().ToString() : "None")}\n" +
                $"Target surface: {gridSurface.GetSurface(target)}\n" +
                $"Target occupied: {targetOccupied}\n" +
                $"Target occupied by destination: {targetOccupiedByDestination}\n" +
                $"Target obstacle: {targetObstacle}\n" +
                $"Target obstacle owned by destination: {targetObstacleOwnedByDestination}\n" +
                $"Target surface owned by destination: {targetSurfaceOwnedByDestination}\n" +
                $"Target is permitted source/destination footprint cell: {targetIsPermittedFootprintCell}",
                this);
        }

        if (targetObstacle && !targetIsPermittedFootprintCell)
        {
            Fail("No route: target is an obstacle outside the source and destination footprints.");
            return;
        }

        pathOpenSet.Clear();
        pathCameFrom.Clear();
        pathGScore.Clear();
        pathClosedSet.Clear();

        rejectedOutOfBounds = 0;
        rejectedFoundation = 0;
        rejectedClearance = 0;
        rejectedOccupied = 0;
        rejectedObstacle = 0;
        pathInsertionOrder = 0;

        pathMinimumMovementCost = GetMinimumMovementCost();
        pathGScore[start] = 0;
        EnqueuePathNode(new VehicleOpenNode(
            start,
            0,
            OctileDistance(start, target) * pathMinimumMovementCost,
            pathInsertionOrder++));

        isMoving = false;
        isCalculatingPath = true;
        movementStatus = "Calculating route";
    }

    private void ProcessPathSearchFrame()
    {
        int nodesProcessed = 0;
        // Clamp existing serialized component values too, so older prefabs
        // configured to 200 also receive the safer per-frame cap.
        int frameNodeLimit = Mathf.Clamp(maxPathNodesPerFrame, 1, 50);
        clearanceCache.Clear();
        pathSearchFrames++;

        while (pathOpenSet.Count > 0 && nodesProcessed < frameNodeLimit)
        {
            VehicleOpenNode currentNode = DequeuePathNode();
            nodesProcessed++;
            pathSearchDequeuedNodes++;

            Vector2Int current = currentNode.Position;

            // Improved routes add a new heap entry. Ignore older entries whose
            // cost is no longer the best known cost for this cell.
            if (!pathGScore.TryGetValue(current, out int currentBestG) ||
                currentNode.G != currentBestG ||
                !pathClosedSet.Add(current))
            {
                continue;
            }

            if (current == pathTarget)
            {
                CompletePathSearch(
                    ReconstructPath(pathCameFrom, pathStart, pathTarget));
                return;
            }

            for (int i = 0; i < PathNeighborOffsets.Length; i++)
            {
                Vector2Int neighbor = current + PathNeighborOffsets[i];

                if (!gridManager.IsInsideGrid(neighbor))
                {
                    rejectedOutOfBounds++;
                    continue;
                }

                // Dynamic obstacles always take priority over endpoint and
                // source/destination footprint exemptions.
                if (gridSurface.HasDynamicObstacleAt(neighbor))
                {
                    rejectedObstacle++;
                    continue;
                }

                if (pathClosedSet.Contains(neighbor))
                    continue;

                bool isEndpointOrFootprintCell =
                    IsPathEndpointOrFootprintCell(neighbor);

                int deltaX = Mathf.Abs(neighbor.x - current.x);
                int deltaY = Mathf.Abs(neighbor.y - current.y);
                bool isDiagonal = deltaX == 1 && deltaY == 1;

                if (isDiagonal)
                {
                    Vector2Int horizontalSideCell =
                        current + new Vector2Int(neighbor.x - current.x, 0);
                    Vector2Int verticalSideCell =
                        current + new Vector2Int(0, neighbor.y - current.y);

                    bool horizontalBlocked = isClearanceDetourSearch
                        ? !IsClearanceDetourCellClear(horizontalSideCell)
                        : IsBlockedForDiagonal(horizontalSideCell, pathStart, pathTarget);
                    bool verticalBlocked = isClearanceDetourSearch
                        ? !IsClearanceDetourCellClear(verticalSideCell)
                        : IsBlockedForDiagonal(verticalSideCell, pathStart, pathTarget);
                    if (horizontalBlocked || verticalBlocked)
                    {
                        rejectedObstacle++;
                        continue;
                    }
                }

                if (isClearanceDetourSearch)
                {
                    if (!IsClearanceDetourCellClear(neighbor))
                    {
                        rejectedClearance++;
                        continue;
                    }
                }
                else if (neighbor != pathStart &&
                    neighbor != pathTarget &&
                    !isEndpointOrFootprintCell)
                {
                    if (gridSurface.GetSurface(neighbor) == BuildSurface.Foundation)
                    {
                        rejectedFoundation++;
                        continue;
                    }

                    if (IsWithinFoundationOrRunwayClearance(neighbor))
                    {
                        rejectedClearance++;
                        continue;
                    }

                    if (gridOccupancy.IsOccupied(neighbor))
                    {
                        rejectedOccupied++;
                        continue;
                    }

                    if (gridSurface.IsObstacle(neighbor))
                    {
                        rejectedObstacle++;
                        continue;
                    }
                }

                int stepCost = GetMovementCost(neighbor);
                if (isDiagonal)
                    stepCost = Mathf.CeilToInt(stepCost * 1.41421356f);

                int tentativeScore = currentBestG + stepCost;
                if (pathGScore.TryGetValue(neighbor, out int existingScore) &&
                    tentativeScore >= existingScore)
                {
                    continue;
                }

                pathCameFrom[neighbor] = current;
                pathGScore[neighbor] = tentativeScore;

                EnqueuePathNode(new VehicleOpenNode(
                    neighbor,
                    tentativeScore,
                    OctileDistance(neighbor, pathTarget) * pathMinimumMovementCost,
                    pathInsertionOrder++));
            }
        }

        if (pathOpenSet.Count == 0)
        {
            string diagnostic =
                $"No route found from {pathStart} to {pathTarget}. " +
                $"Expanded cells: {pathClosedSet.Count}; " +
                $"rejected out of bounds: {rejectedOutOfBounds}; " +
                $"foundation: {rejectedFoundation}; " +
                $"clearance: {rejectedClearance}; " +
                $"occupied: {rejectedOccupied}; obstacles: {rejectedObstacle}.";

            if (isClearanceDetourSearch)
            {
                diagnostic +=
                    $" Clearance-aware detour exhausted its search with a " +
                    $"rectangular tug envelope {clearanceDetourHalfExtentX:F2} x {clearanceDetourHalfExtentZ:F2} half-extents; " +
                    $"expanded cells: {pathClosedSet.Count}.";
            }

            if (logToConsole)
                LogWarning($"{name}: PATHFINDING FAILED\n{diagnostic}", this);

            if (TryStartNextParkingApproachSearch(diagnostic))
                return;

            Fail(diagnostic);
        }
    }

    private void CompletePathSearch(List<Vector2Int> cells)
    {
        bool completedClearanceDetour = isClearanceDetourSearch;
        isClearanceDetourSearch = false;
        isCalculatingPath = false;
        lastPathSearchFrames = pathSearchFrames;
        lastPathSearchExpandedCells = pathClosedSet.Count;
        lastPathSearchDequeuedNodes = pathSearchDequeuedNodes;

        if (cells == null || cells.Count == 0)
        {
            Fail(
                $"No route found from {pathStart} to {pathTarget}. " +
                "Check foundation clearance, occupied cells and grid bounds.");
            return;
        }

        routeCellCount = cells.Count;
        List<Vector3> cellPositions = new List<Vector3>(cells.Count);

        foreach (Vector2Int cell in cells)
        {
            Vector3 point = gridManager.GridToWorldCenter(cell);
            point.y = movementHeight;
            cellPositions.Add(point);
        }

        destination = pendingDestination;
        destination.y = movementHeight;
        destinationFacingTransform = pendingFacingTransform;

        movementPath.Clear();
        BuildSmoothedMovementPath(cellPositions);

        if (pathTarget == originalDestinationCell &&
            (movementPath.Count == 0 ||
             HorizontalDistance(
                 movementPath[movementPath.Count - 1],
                 destination) > 0.02f))
        {
            movementPath.Add(destination);
        }

        // Keep one copy of the smoothed A* route so every parking-curve
        // candidate starts from identical geometry.
        List<Vector3> smoothedPath = new List<Vector3>(movementPath);

        // Repair only the section around a rejected smoothed segment. The
        // original A* cells provide a known-clear local transition, while
        // unrelated corners retain their smoothed geometry.
        bool routeWasRepaired = false;
        string repairFailure = null;
        bool routeIsValid;

        // A one-cell route can occur when a tug is already in or very near
        // its home cell. There is no useful local section to replace, so
        // validate that short direct route instead of treating it as a repair
        // failure and launching an unnecessary detour search.
        if (smoothedPath.Count < 2 || cellPositions.Count < 2)
        {
            movementPath.Clear();
            movementPath.AddRange(smoothedPath);
            routeIsValid = IsMovementPathClear(0, out repairFailure);
            if (routeIsValid)
            {
                Log(
                    $"{name}: Short route ({cellPositions.Count} A* cell(s), " +
                    $"{smoothedPath.Count} waypoint(s)) passed direct path validation.",
                    this);
            }
        }
        else
        {
            routeIsValid = TryRepairSmoothedPath(
                smoothedPath,
                cellPositions,
                out routeWasRepaired,
                out repairFailure);
        }

        if (routeIsValid)
        {
            if (routeWasRepaired)
            {
                Log(
                    $"{name}: Repaired blocked section of the smoothed route locally; preserving smoothing elsewhere.",
                    this);
            }
        }
        else if (!string.IsNullOrEmpty(repairFailure))
        {
            Log(
                $"{name}: Local smoothed-route repair could not find a valid transition. Reason: {repairFailure}",
                this);

            if (!completedClearanceDetour && BeginClearanceDetourSearch())
                return;

            string routeFailure = completedClearanceDetour
                ? "Clearance-aware detour still failed swept-footprint validation: " + repairFailure
                : "Could not construct a clearance-aware detour: " + repairFailure;

            if (TryStartNextParkingApproachSearch(routeFailure))
                return;

            Fail(routeFailure);
            return;
        }

        bool validParkingCurve = false;
        bool alreadyAtDestination =
            HorizontalDistance(transform.position, destination) <= waypointArrivalDistance;

        if (alreadyAtDestination)
        {
            movementPath.Clear();
            movementPath.Add(destination);
            validParkingCurve = true;
            Log(
                $"{name}: Already within arrival distance of the destination; skipping an unnecessary parking manoeuvre.",
                this);
        }
        float preferredSide = GetPreferredParkingCurveSide(smoothedPath);
        float[] parkingRadiusScales = { 1f, 1.5f, 2f, 3f, 4f };

        Vector3 diagnosticApproach = smoothedPath.Count >= 2
            ? smoothedPath[smoothedPath.Count - 1] - smoothedPath[smoothedPath.Count - 2]
            : Vector3.zero;
        diagnosticApproach.y = 0f;
        Vector3 diagnosticParking = destinationFacingTransform != null
            ? destinationFacingTransform.forward
            : (parkFacingWorldNegativeZ ? Vector3.back : Vector3.forward);
        diagnosticParking.y = 0f;
        float approachParkingAngle = diagnosticApproach.sqrMagnitude > 0.0001f &&
            diagnosticParking.sqrMagnitude > 0.0001f
                ? Vector3.Angle(diagnosticApproach, diagnosticParking)
                : -1f;
        Log(
            $"{name}: FINAL PARKING START. Destination: {destination}; " +
            $"path points: {smoothedPath.Count}; approach: {diagnosticApproach.normalized}; " +
            $"parking direction: {diagnosticParking.normalized}; " +
            $"angle between approach and parking direction: {approachParkingAngle:F1} degrees; " +
            $"cell size: {GetGridCellSize():F3}; turn distance: {parkingTurnDistanceInCells:F2} cells; " +
            $"minimum radius: {minimumParkingTurningRadiusInCells:F2} cells; " +
            $"straight alignment: {finalParkingAlignmentDistanceInCells:F2} cells; " +
            $"preferred side: {(preferredSide > 0f ? "A" : "B")}.",
            this);

        // Preserve the original centered parking curve as the first choice.
        // Only introduce lateral alternatives if that exact curve is blocked.
        for (int radiusIndex = 0;
             radiusIndex < parkingRadiusScales.Length && !validParkingCurve;
             radiusIndex++)
        {
            // The radius-constrained curve is tangent-defined; lateral side
            // alternatives no longer change its geometry.
            const int sideAttempts = 1;

            for (int sideIndex = 0; sideIndex < sideAttempts; sideIndex++)
            {
                const float side = 0f;

                movementPath.Clear();
                movementPath.AddRange(smoothedPath);
                BuildFinalParkingCurve(
                    smoothedPath,
                    parkingRadiusScales[radiusIndex],
                    side);

                bool pathIsClear = IsMovementPathClear(0, out string parkingFailure);
                string radiusFailure = null;
                bool radiusIsValid = pathIsClear &&
                    IsParkingCurveRadiusValid(out radiusFailure);

                Log(
                    $"{name}: FINAL PARKING CANDIDATE RESULT. " +
                    $"Scale: {parkingRadiusScales[radiusIndex]:F2}; side: {side:F0}; " +
                    $"built: {parkingCurveWasBuilt}; waypoints: {movementPath.Count}; " +
                    $"clear: {pathIsClear}; radius valid: {radiusIsValid}; " +
                    $"path failure: {(pathIsClear ? "None" : parkingFailure)}; " +
                    $"radius failure: {(radiusIsValid ? "None" : radiusFailure ?? "Not evaluated")}.",
                    this);

                if (pathIsClear && radiusIsValid)
                {
                    validParkingCurve = true;
                    Log(
                        $"{name}: Validated final parking curve. " +
                        $"Radius scale: {parkingRadiusScales[radiusIndex]:F2}, " +
                        $"side: {(Mathf.Approximately(side, 0f) ? "Original" : side > 0f ? "A" : "B")}.",
                        this);
                    break;
                }

                Log(
                    $"{name}: Rejected parking curve candidate. " +
                    $"Radius scale: {parkingRadiusScales[radiusIndex]:F2}, " +
                    $"side: {(Mathf.Approximately(side, 0f) ? "Original" : side > 0f ? "A" : "B")}. " +
                    $"Reason: {(pathIsClear ? radiusFailure : parkingFailure)}",
                    this);
            }
        }

        if (!validParkingCurve)
        {
            movementPath.Clear();
            const string parkingFailure =
                "No valid forward-only parking approach was found. " +
                "All Dubins candidates failed minimum-radius or swept-footprint validation.";

            if (TryStartNextParkingApproachSearch(parkingFailure))
                return;

            Fail(parkingFailure);
            return;
        }

        // Only a successfully validated route becomes the saved destination.
        lastRequestedDestination = pendingDestination;
        lastRequestedFacingTransform = pendingFacingTransform;
        lastRequestedDestinationFootprintOwner = pendingDestinationFootprintOwner;
        hasLastRequestedDestination = true;

        trafficFollowing?.SetPlannedRoute(movementPath, gridManager);

        currentWaypointIndex = 0;
        while (currentWaypointIndex < movementPath.Count &&
               HorizontalDistance(
                   transform.position,
                   movementPath[currentWaypointIndex]) <=
               waypointArrivalDistance)
        {
            currentWaypointIndex++;
        }

        isMoving = currentWaypointIndex < movementPath.Count;
        movementStatus = isMoving
            ? "Following smoothed grid route"
            : "Arrived";

        Log(
            $"{name}: Weighted route calculated. " +
            $"Grid cells: {routeCellCount}, " +
            $"waypoints: {movementPath.Count}, " +
            $"grass cost: {grassMovementCost}, " +
            $"foundation cost: {foundationMovementCost}, " +
            $"tarmac cost: {tarmacMovementCost}, " +
            $"taxiway cost: {taxiwayMovementCost}, " +
            $"runway cost: {runwayMovementCost}, " +
            $"pedestrian tarmac cost: {pedestrianTarmacMovementCost}, " +
            $"road cost: {roadMovementCost}, " +
            $"foundation clearance: {foundationClearance}, " +
            $"parking turn distance: {parkingTurnDistanceInCells} cells.",
            this);
    }

    private bool BeginClearanceDetourSearch()
    {
        float cellSize = GetGridCellSize();
        if (cellSize <= 0.001f)
            return false;

        if (!TryBuildVehicleFootprintShape(transform, out VehicleFootprintShape tugShape))
            return false;

        Quaternion footprintRotation =
            transform.rotation * tugShape.LocalRotation;
        Vector3 axisX = footprintRotation * Vector3.right;
        Vector3 axisZ = footprintRotation * Vector3.forward;
        Vector3 centerOffset = transform.rotation * tugShape.LocalCenter;

        // Coarse A* clearance uses only the tug's current rectangular
        // footprint. Candidate routes are subsequently checked against the
        // tug's complete predicted motion and orientation.
        clearanceDetourHalfExtentX =
            Mathf.Abs(centerOffset.x) +
            Mathf.Abs(axisX.x) * tugShape.HalfWidth +
            Mathf.Abs(axisZ.x) * tugShape.HalfLength;
        clearanceDetourHalfExtentZ =
            Mathf.Abs(centerOffset.z) +
            Mathf.Abs(axisX.z) * tugShape.HalfWidth +
            Mathf.Abs(axisZ.z) * tugShape.HalfLength;

        isClearanceDetourSearch = true;
        pathOpenSet.Clear();
        pathCameFrom.Clear();
        pathGScore.Clear();
        pathClosedSet.Clear();
        clearanceCache.Clear();
        pathInsertionOrder = 0;
        pathSearchFrames = 0;
        pathSearchDequeuedNodes = 0;
        rejectedOutOfBounds = 0;
        rejectedFoundation = 0;
        rejectedClearance = 0;
        rejectedOccupied = 0;
        rejectedObstacle = 0;
        pathMinimumMovementCost = GetMinimumMovementCost();
        pathGScore[pathStart] = 0;
        EnqueuePathNode(new VehicleOpenNode(
            pathStart,
            0,
            OctileDistance(pathStart, pathTarget) * pathMinimumMovementCost,
            pathInsertionOrder++));

        isMoving = false;
        isCalculatingPath = true;
        movementStatus = "Calculating tug clearance detour";
        Log(
            $"{name}: Original tug route failed swept-footprint validation. Searching an alternate route with a rectangular tug clearance envelope ({clearanceDetourHalfExtentX:F2} x {clearanceDetourHalfExtentZ:F2} half-extents).",
            this);
        return true;
    }

    private bool IsClearanceDetourCellClear(Vector2Int centerCell)
    {
        if (!gridManager.IsInsideGrid(centerCell))
            return false;

        Vector3 center = gridManager.GridToWorldCenter(centerCell);
        float cellSize = GetGridCellSize();
        float halfCell = cellSize * 0.5f;
        float extentX = clearanceDetourHalfExtentX + halfCell;
        float extentZ = clearanceDetourHalfExtentZ + halfCell;
        int cellRadiusX = Mathf.CeilToInt(extentX / cellSize);
        int cellRadiusZ = Mathf.CeilToInt(extentZ / cellSize);

        for (int x = -cellRadiusX; x <= cellRadiusX; x++)
        {
            for (int z = -cellRadiusZ; z <= cellRadiusZ; z++)
            {
                Vector2Int checkedCell = centerCell + new Vector2Int(x, z);
                if (!gridManager.IsInsideGrid(checkedCell))
                    return false;

                Vector3 checkedCenter = gridManager.GridToWorldCenter(checkedCell);
                if (Mathf.Abs(checkedCenter.x - center.x) > extentX ||
                    Mathf.Abs(checkedCenter.z - center.z) > extentZ)
                    continue;

                if (!IsRouteCellClear(checkedCell))
                    return false;
            }
        }

        return true;
    }

    private struct VehicleOpenNode
    {
        public Vector2Int Position;
        public int G;
        public float H;
        public float F => G + H;
        public int Order;

        public VehicleOpenNode(
            Vector2Int position,
            int g,
            float h,
            int order)
        {
            Position = position;
            G = g;
            H = h;
            Order = order;
        }
    }

    private void EnqueuePathNode(VehicleOpenNode node)
    {
        pathOpenSet.Add(node);
        int index = pathOpenSet.Count - 1;

        while (index > 0)
        {
            int parent = (index - 1) / 2;
            if (!PathNodeComesBefore(node, pathOpenSet[parent]))
                break;

            pathOpenSet[index] = pathOpenSet[parent];
            index = parent;
        }

        pathOpenSet[index] = node;
    }

    private VehicleOpenNode DequeuePathNode()
    {
        VehicleOpenNode result = pathOpenSet[0];
        int lastIndex = pathOpenSet.Count - 1;
        VehicleOpenNode last = pathOpenSet[lastIndex];
        pathOpenSet.RemoveAt(lastIndex);

        if (pathOpenSet.Count == 0)
            return result;

        int index = 0;
        while (true)
        {
            int left = index * 2 + 1;
            if (left >= pathOpenSet.Count)
                break;

            int right = left + 1;
            int bestChild =
                right < pathOpenSet.Count &&
                PathNodeComesBefore(pathOpenSet[right], pathOpenSet[left])
                    ? right
                    : left;

            if (!PathNodeComesBefore(pathOpenSet[bestChild], last))
                break;

            pathOpenSet[index] = pathOpenSet[bestChild];
            index = bestChild;
        }

        pathOpenSet[index] = last;
        return result;
    }

    private static bool PathNodeComesBefore(
        VehicleOpenNode a,
        VehicleOpenNode b)
    {
        if (a.F != b.F)
            return a.F < b.F;

        // Match the old list-based A* tie behaviour: retain insertion order
        // for equal estimated total costs.
        return a.Order < b.Order;
    }

    private bool IsWithinFoundationOrRunwayClearance(Vector2Int cell)
    {
        if (clearanceCache.TryGetValue(cell, out bool cachedResult))
            return cachedResult;

        // Most cells are rejected by this shared precomputed map lookup.
        // Only cells near foundations/runways need the ownership-exception scan.
        if (gridSurface == null ||
            !gridSurface.IsWithinGroundVehicleClearance(
                cell,
                foundationClearance,
                runwayClearance))
        {
            clearanceCache[cell] = false;
            return false;
        }

        int searchRadius = Mathf.Max(
            foundationClearance,
            runwayClearance);

        if (searchRadius <= 0)
        {
            clearanceCache[cell] = false;
            return false;
        }

        for (int x = -searchRadius; x <= searchRadius; x++)
        {
            for (int y = -searchRadius; y <= searchRadius; y++)
            {
                if (x == 0 && y == 0)
                    continue;

                bool checkFoundation =
                    foundationClearance > 0 &&
                    Mathf.Abs(x) <= foundationClearance &&
                    Mathf.Abs(y) <= foundationClearance;

                bool checkRunway =
                    runwayClearance > 0 &&
                    Mathf.Abs(x) <= runwayClearance &&
                    Mathf.Abs(y) <= runwayClearance;

                if (!checkFoundation && !checkRunway)
                    continue;

                Vector2Int checkedCell = new Vector2Int(
                    cell.x + x,
                    cell.y + y);

                if (!gridManager.IsInsideGrid(checkedCell))
                    continue;

                if (IsSourceOrDestinationFootprintCell(checkedCell))
                {
                    continue;
                }

                BuildSurface surface =
                    gridSurface.GetSurface(checkedCell);

                if ((checkFoundation &&
                     surface == BuildSurface.Foundation) ||
                    (checkRunway &&
                     surface == BuildSurface.Runway))
                {
                    clearanceCache[cell] = true;
                    return true;
                }
            }
        }

        clearanceCache[cell] = false;
        return false;
    }

    private int GetMovementCost(Vector2Int cell)
    {
        // Prefer the live network data where available, then use the
        // surface recorded on the grid for all other surface types.
        if (taxiwayNetwork.IsTaxiway(cell))
            return taxiwayMovementCost;

        if (roadNetwork.IsRoad(cell))
            return roadMovementCost;

        switch (gridSurface.GetSurface(cell))
        {
            case BuildSurface.Grass:
                return grassMovementCost;

            case BuildSurface.Foundation:                return foundationMovementCost;

            case BuildSurface.Tarmac:
                return tarmacMovementCost;

            case BuildSurface.Taxiway:
                return taxiwayMovementCost;

            case BuildSurface.Runway:
                return runwayMovementCost;

            case BuildSurface.PedestrianTarmac:
                return pedestrianTarmacMovementCost;

            case BuildSurface.Road:
                return roadMovementCost;

            case BuildSurface.Any:
            default:
                return grassMovementCost;
        }
    }

    private List<Vector2Int> ReconstructPath(
        Dictionary<Vector2Int, Vector2Int> cameFrom,
        Vector2Int start,        Vector2Int target)
    {
        List<Vector2Int> path = new List<Vector2Int>();
        Vector2Int current = target;
        path.Add(current);

        while (current != start)
        {
            if (!cameFrom.TryGetValue(current, out Vector2Int previous))
                return new List<Vector2Int>();

            current = previous;            path.Add(current);
        }

        path.Reverse();
        return path;
    }

    private float OctileDistance(Vector2Int a, Vector2Int b)
    {
        int dx = Mathf.Abs(a.x - b.x);
        int dy = Mathf.Abs(a.y - b.y);
        int diagonalSteps = Mathf.Min(dx, dy);
        int straightSteps = Mathf.Max(dx, dy) - diagonalSteps;

        return diagonalSteps * 1.41421356f + straightSteps;
    }

    private int GetMinimumMovementCost()
    {
        // Foundation cells are rejected as intermediate route cells, so their
        // movement cost cannot contribute to a valid path. Including a lower
        // foundation cost weakens the A* heuristic and can cause many extra
        // cells to be expanded without improving route correctness.
        return Mathf.Min(
            grassMovementCost,
            tarmacMovementCost,
            taxiwayMovementCost,
            runwayMovementCost,
            pedestrianTarmacMovementCost,
            roadMovementCost);
    }

    private bool IsBlockedForDiagonal(
        Vector2Int cell,
        Vector2Int start,
        Vector2Int target)
    {
        if (!gridManager.IsInsideGrid(cell))
            return true;

        // A diagonal step may not cut through an aircraft even when that
        // cell belongs to the source or destination building footprint.
        if (gridSurface.HasDynamicObstacleAt(cell))
            return true;

        if (cell == start ||
            cell == target ||
            IsSourceOrDestinationFootprintCell(cell))
        {
            return false;
        }

        return gridSurface.GetSurface(cell) == BuildSurface.Foundation ||
               IsWithinFoundationOrRunwayClearance(cell) ||
               gridOccupancy.IsOccupied(cell) ||
               gridSurface.IsObstacle(cell);
    }

    private static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;

        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    // ---------------------------------------------------------------------
    // Path construction and final parking curve
    // ---------------------------------------------------------------------

    private float GetPreferredParkingCurveSide(List<Vector3> sourcePath)
    {
        if (sourcePath == null || sourcePath.Count < 2)
            return 1f;

        Vector3 approachDirection =
            sourcePath[sourcePath.Count - 1] - sourcePath[sourcePath.Count - 2];
        approachDirection.y = 0f;

        Vector3 parkingDirection =
            destinationFacingTransform != null
                ? destinationFacingTransform.forward
                : (parkFacingWorldNegativeZ
                    ? Vector3.back
                    : Vector3.forward);
        parkingDirection.y = 0f;

        if (approachDirection.sqrMagnitude < 0.0001f ||
            parkingDirection.sqrMagnitude < 0.0001f)
        {
            return 1f;
        }

        float turnSign = Vector3.Cross(
            approachDirection.normalized,
            parkingDirection.normalized).y;

        return Mathf.Abs(turnSign) < 0.001f
            ? 1f
            : Mathf.Sign(turnSign);
    }

    private struct DubinsCandidate
    {
        public char First;
        public char Second;
        public char Third;
        public float FirstLength;
        public float SecondLength;
        public float ThirdLength;
        public float TotalLength;
    }

    private void BuildFinalParkingCurve(
        List<Vector3> originalPath,
        float radiusScale,
        float lateralSide)
    {
        parkingCurveWasBuilt = false;

        if (originalPath == null || originalPath.Count < 2)
        {
            Log($"{name}: FINAL PARKING BUILD FAILED: source route is too short.", this);
            return;
        }

        float cellSize = GetGridCellSize();
        if (cellSize <= 0.001f)
        {
            Log($"{name}: FINAL PARKING BUILD FAILED: invalid grid cell size.", this);
            return;
        }

        Vector3 parkingDirection =
            destinationFacingTransform != null
                ? destinationFacingTransform.forward
                : (parkFacingWorldNegativeZ ? Vector3.back : Vector3.forward);
        parkingDirection.y = 0f;

        if (parkingDirection.sqrMagnitude < 0.0001f)
        {
            Log($"{name}: FINAL PARKING BUILD FAILED: parking direction is zero.", this);
            return;
        }

        parkingDirection.Normalize();

        float radius = cellSize * minimumParkingTurningRadiusInCells;
        float alignmentDistance =
            cellSize * finalParkingAlignmentDistanceInCells;
        Vector3 alignmentPoint =
            destination - parkingDirection * alignmentDistance;
        alignmentPoint.y = movementHeight;

        float totalDistance = GetPathLength(originalPath);
        float requestedLookback =
            cellSize * parkingTurnDistanceInCells * radiusScale;
        float maximumLookback = Mathf.Min(
            totalDistance * 0.8f,
            HorizontalDistance(originalPath[0], alignmentPoint) * 0.8f);
        float lookback = Mathf.Min(requestedLookback, maximumLookback);
        float entryDistance = Mathf.Max(0f, totalDistance - lookback);

        Vector3 entryPoint = GetPointAlongMovementPath(entryDistance);
        Vector3 pointAhead = GetPointAlongMovementPath(
            Mathf.Min(totalDistance, entryDistance + Mathf.Max(0.1f, cellSize * 0.1f)));
        Vector3 approachDirection = pointAhead - entryPoint;
        approachDirection.y = 0f;

        if (approachDirection.sqrMagnitude < 0.0001f)
        {
            approachDirection = alignmentPoint - entryPoint;
            approachDirection.y = 0f;
        }

        if (approachDirection.sqrMagnitude < 0.0001f)
        {
            Log($"{name}: FINAL PARKING BUILD FAILED: entry heading is undefined.", this);
            return;
        }

        approachDirection.Normalize();

        // Preserve the original A* route up to the exact entry pose. All
        // candidate parking paths begin from this same preferred corridor.
        parkingPathPrefix.Clear();
        parkingPathPrefix.Add(originalPath[0]);

        float distanceAlongPath = 0f;
        for (int i = 1; i < originalPath.Count; i++)
        {
            Vector3 previous = originalPath[i - 1];
            Vector3 current = originalPath[i];
            float segmentLength = HorizontalDistance(previous, current);

            if (segmentLength <= 0.0001f)
                continue;

            if (distanceAlongPath + segmentLength < entryDistance)
            {
                AddPathPointIfDifferent(parkingPathPrefix, current);
                distanceAlongPath += segmentLength;
                continue;
            }

            float distanceIntoSegment = Mathf.Clamp(
                entryDistance - distanceAlongPath,
                0f,
                segmentLength);
            Vector3 exactEntryPoint = Vector3.Lerp(
                previous,
                current,
                distanceIntoSegment / segmentLength);
            exactEntryPoint.y = movementHeight;
            AddPathPointIfDifferent(parkingPathPrefix, exactEntryPoint);
            break;
        }

        if (parkingPathPrefix.Count == 0)
            parkingPathPrefix.Add(entryPoint);
        else if (HorizontalDistance(
                     parkingPathPrefix[parkingPathPrefix.Count - 1],
                     entryPoint) > 0.02f)
            parkingPathPrefix.Add(entryPoint);

        float startHeading = Mathf.Atan2(
            approachDirection.z,
            approachDirection.x);
        float goalHeading = Mathf.Atan2(
            parkingDirection.z,
            parkingDirection.x);

        Vector2 normalizedDelta = new Vector2(
            (alignmentPoint.x - entryPoint.x) / radius,
            (alignmentPoint.z - entryPoint.z) / radius);
        float normalizedDistance = normalizedDelta.magnitude;
        float lineHeading = Mathf.Atan2(
            normalizedDelta.y,
            normalizedDelta.x);
        float alpha = Mod2Pi(startHeading - lineHeading);
        float beta = Mod2Pi(goalHeading - lineHeading);

        for (int i = 0; i < dubinsCandidateValid.Length; i++)
        {
            dubinsCandidateValid[i] = TryCalculateDubinsCandidate(
                i,
                alpha,
                beta,
                normalizedDistance,
                out dubinsCandidates[i]);
            dubinsCandidateTried[i] = false;
        }

        int validCandidateCount = 0;
        for (int i = 0; i < dubinsCandidateValid.Length; i++)
        {
            if (dubinsCandidateValid[i])
                validCandidateCount++;
        }

        Log(
            $"{name}: DUBINS PARKING SEARCH. Entry: {entryPoint}; " +
            $"approach: {approachDirection}; target: {alignmentPoint}; " +
            $"parking direction: {parkingDirection}; radius: {radius:F2}; " +
            $"lookback: {lookback:F2}; candidate types: {validCandidateCount}.",
            this);

        const int maximumCandidateAttempts = 6;
        for (int attempt = 0; attempt < maximumCandidateAttempts; attempt++)
        {
            int bestCandidateIndex = -1;
            float bestLength = float.PositiveInfinity;

            for (int i = 0; i < dubinsCandidates.Length; i++)
            {
                if (!dubinsCandidateValid[i] ||
                    dubinsCandidateTried[i] ||
                    dubinsCandidates[i].TotalLength >= bestLength)
                {
                    continue;
                }

                bestLength = dubinsCandidates[i].TotalLength;
                bestCandidateIndex = i;
            }

            if (bestCandidateIndex < 0)
                break;

            dubinsCandidateTried[bestCandidateIndex] = true;
            DubinsCandidate candidate = dubinsCandidates[bestCandidateIndex];

            movementPath.Clear();
            movementPath.AddRange(parkingPathPrefix);
            parkingCurveStartIndex = movementPath.Count - 1;

            Vector3 currentPosition = entryPoint;
            float currentHeading = startHeading;
            float maximumSampleSpacing = cellSize * 0.25f;

            AppendDubinsSegment(
                candidate.First,
                candidate.FirstLength,
                radius,
                maximumSampleSpacing,
                ref currentPosition,
                ref currentHeading);
            AppendDubinsSegment(
                candidate.Second,
                candidate.SecondLength,
                radius,
                maximumSampleSpacing,
                ref currentPosition,
                ref currentHeading);
            AppendDubinsSegment(
                candidate.Third,
                candidate.ThirdLength,
                radius,
                maximumSampleSpacing,
                ref currentPosition,
                ref currentHeading);

            if (HorizontalDistance(
                    movementPath[movementPath.Count - 1],
                    alignmentPoint) > 0.01f)
            {
                AddWaypointIfDifferent(alignmentPoint);
            }
            else
            {
                movementPath[movementPath.Count - 1] = alignmentPoint;
            }

            if (HorizontalDistance(alignmentPoint, destination) > 0.01f)
                AddWaypointIfDifferent(destination);

            parkingCurveWasBuilt = true;

            bool radiusValid = IsParkingCurveRadiusValid(out string radiusFailure);
            string pathFailure = "Not evaluated because the radius check failed.";
            bool pathClear = radiusValid &&
                IsMovementPathClear(0, out pathFailure);

            Log(
                $"{name}: DUBINS CANDIDATE {attempt + 1}. Type: " +
                $"{candidate.First}{candidate.Second}{candidate.Third}; " +
                $"length: {candidate.TotalLength * radius:F2}; " +
                $"radius valid: {radiusValid}; path clear: {pathClear}; " +
                $"radius failure: {(radiusValid ? "None" : radiusFailure)}; " +
                $"path failure: {(pathClear ? "None" : pathFailure)}.",
                this);

            if (radiusValid && pathClear)
            {
                Log(
                    $"{name}: DUBINS PARKING PATH ACCEPTED. " +
                    $"Type: {candidate.First}{candidate.Second}{candidate.Third}; " +
                    $"minimum radius: {radius:F2}; alignment distance: {alignmentDistance:F2}.",
                    this);
                return;
            }
        }

        parkingCurveWasBuilt = false;
        movementPath.Clear();

        Log(
            $"{name}: FINAL PARKING BUILD FAILED: no forward-only Dubins candidate " +
            "satisfied the turning-radius and swept-footprint checks.",
            this);
    }

    private static float Mod2Pi(float angle)
    {
        return Mathf.Repeat(angle, Mathf.PI * 2f);
    }

    private static bool TryCalculateDubinsCandidate(
        int candidateIndex,
        float alpha,
        float beta,
        float distance,
        out DubinsCandidate candidate)
    {
        candidate = default;

        float sinAlpha = Mathf.Sin(alpha);
        float sinBeta = Mathf.Sin(beta);
        float cosAlpha = Mathf.Cos(alpha);
        float cosBeta = Mathf.Cos(beta);
        float cosAlphaBeta = Mathf.Cos(alpha - beta);
        float t;
        float p;
        float q;
        float temporary;
        float pSquared;

        switch (candidateIndex)
        {
            case 0: // LSL
                pSquared = 2f + distance * distance -
                    2f * cosAlphaBeta +
                    2f * distance * (sinAlpha - sinBeta);
                if (pSquared < 0f) return false;
                temporary = Mathf.Atan2(
                    cosBeta - cosAlpha,
                    distance + sinAlpha - sinBeta);
                t = Mod2Pi(-alpha + temporary);
                p = Mathf.Sqrt(pSquared);
                q = Mod2Pi(beta - temporary);
                candidate = new DubinsCandidate
                {
                    First = 'L', Second = 'S', Third = 'L',
                    FirstLength = t, SecondLength = p, ThirdLength = q
                };
                break;

            case 1: // RSR
                pSquared = 2f + distance * distance -
                    2f * cosAlphaBeta +
                    2f * distance * (-sinAlpha + sinBeta);
                if (pSquared < 0f) return false;
                temporary = Mathf.Atan2(
                    cosAlpha - cosBeta,
                    distance - sinAlpha + sinBeta);
                t = Mod2Pi(alpha - temporary);
                p = Mathf.Sqrt(pSquared);
                q = Mod2Pi(-beta + temporary);
                candidate = new DubinsCandidate
                {
                    First = 'R', Second = 'S', Third = 'R',
                    FirstLength = t, SecondLength = p, ThirdLength = q
                };
                break;

            case 2: // LSR
                pSquared = -2f + distance * distance +
                    2f * cosAlphaBeta +
                    2f * distance * (sinAlpha + sinBeta);
                if (pSquared < 0f) return false;
                p = Mathf.Sqrt(pSquared);
                temporary =
                    Mathf.Atan2(-cosAlpha - cosBeta,
                        distance + sinAlpha + sinBeta) -
                    Mathf.Atan2(-2f, p);
                t = Mod2Pi(-alpha + temporary);
                q = Mod2Pi(-Mod2Pi(beta) + temporary);
                candidate = new DubinsCandidate
                {
                    First = 'L', Second = 'S', Third = 'R',
                    FirstLength = t, SecondLength = p, ThirdLength = q
                };
                break;

            case 3: // RSL
                pSquared = distance * distance - 2f +
                    2f * cosAlphaBeta -
                    2f * distance * (sinAlpha + sinBeta);
                if (pSquared < 0f) return false;
                p = Mathf.Sqrt(pSquared);
                temporary =
                    Mathf.Atan2(cosAlpha + cosBeta,
                        distance - sinAlpha - sinBeta) -
                    Mathf.Atan2(2f, p);
                t = Mod2Pi(alpha - temporary);
                q = Mod2Pi(beta - temporary);
                candidate = new DubinsCandidate
                {
                    First = 'R', Second = 'S', Third = 'L',
                    FirstLength = t, SecondLength = p, ThirdLength = q
                };
                break;

            case 4: // RLR
                temporary = (6f - distance * distance +
                    2f * cosAlphaBeta +
                    2f * distance * (sinAlpha - sinBeta)) / 8f;
                if (Mathf.Abs(temporary) > 1f) return false;
                p = Mod2Pi(2f * Mathf.PI - Mathf.Acos(temporary));
                t = Mod2Pi(
                    alpha -
                    Mathf.Atan2(
                        cosAlpha - cosBeta,
                        distance - sinAlpha + sinBeta) +
                    p * 0.5f);
                q = Mod2Pi(alpha - beta - t + p);
                candidate = new DubinsCandidate
                {
                    First = 'R', Second = 'L', Third = 'R',
                    FirstLength = t, SecondLength = p, ThirdLength = q
                };
                break;

            case 5: // LRL
                temporary = (6f - distance * distance +
                    2f * cosAlphaBeta +
                    2f * distance * (-sinAlpha + sinBeta)) / 8f;
                if (Mathf.Abs(temporary) > 1f) return false;
                p = Mod2Pi(2f * Mathf.PI - Mathf.Acos(temporary));
                t = Mod2Pi(
                    -alpha -
                    Mathf.Atan2(
                        cosAlpha - cosBeta,
                        distance + sinAlpha - sinBeta) +
                    p * 0.5f);
                q = Mod2Pi(Mod2Pi(beta) - alpha - t + Mod2Pi(p));
                candidate = new DubinsCandidate
                {
                    First = 'L', Second = 'R', Third = 'L',
                    FirstLength = t, SecondLength = p, ThirdLength = q
                };
                break;

            default:
                return false;
        }

        candidate.TotalLength =
            candidate.FirstLength +
            candidate.SecondLength +
            candidate.ThirdLength;
        return true;
    }

    private void AppendDubinsSegment(
        char segmentType,
        float normalizedLength,
        float radius,
        float maximumSampleSpacing,
        ref Vector3 position,
        ref float heading)
    {
        if (normalizedLength <= 0.0001f)
            return;

        float segmentDistance = radius * normalizedLength;
        int sampleCount = Mathf.Max(
            1,
            Mathf.CeilToInt(segmentDistance / maximumSampleSpacing));

        Vector3 segmentStart = position;
        float startHeading = heading;

        for (int i = 1; i <= sampleCount; i++)
        {
            float fraction = i / (float)sampleCount;
            Vector3 sample;

            if (segmentType == 'S')
            {
                float distance = radius * normalizedLength * fraction;
                sample = segmentStart + new Vector3(
                    Mathf.Cos(startHeading) * distance,
                    0f,
                    Mathf.Sin(startHeading) * distance);
            }
            else if (segmentType == 'L')
            {
                float sampleHeading =
                    startHeading + normalizedLength * fraction;
                sample = segmentStart + new Vector3(
                    radius * (Mathf.Sin(sampleHeading) - Mathf.Sin(startHeading)),
                    0f,
                    radius * (-Mathf.Cos(sampleHeading) + Mathf.Cos(startHeading)));
            }
            else
            {
                float sampleHeading =
                    startHeading - normalizedLength * fraction;
                sample = segmentStart + new Vector3(
                    radius * (Mathf.Sin(startHeading) - Mathf.Sin(sampleHeading)),
                    0f,
                    radius * (Mathf.Cos(sampleHeading) - Mathf.Cos(startHeading)));
            }

            sample.y = movementHeight;
            AddWaypointIfDifferent(sample);
            position = sample;
        }

        if (segmentType == 'L')
            heading = startHeading + normalizedLength;
        else if (segmentType == 'R')
            heading = startHeading - normalizedLength;
    }

    private bool IsParkingCurveRadiusValid(out string failureReason)
    {
        failureReason = null;
        if (!parkingCurveWasBuilt)
        {
            failureReason = "The final parking curve could not be constructed.";
            return false;
        }

        float cellSize = GetGridCellSize();
        float minimumRadius = cellSize * minimumParkingTurningRadiusInCells;
        if (cellSize <= 0.001f || minimumRadius <= 0f)
            return true;

        float smallestMeasuredRadius = float.PositiveInfinity;
        int measuredCurveTriples = 0;
        for (int i = Mathf.Max(1, parkingCurveStartIndex + 1);
             i < movementPath.Count - 1;
             i++)
        {
            Vector3 a = movementPath[i - 1];
            Vector3 b = movementPath[i];
            Vector3 c = movementPath[i + 1];
            Vector2 ab = new Vector2(b.x - a.x, b.z - a.z);
            Vector2 bc = new Vector2(c.x - b.x, c.z - b.z);
            Vector2 ac = new Vector2(c.x - a.x, c.z - a.z);
            float twiceArea = Mathf.Abs(ab.x * ac.y - ab.y * ac.x);

            // Collinear samples represent a straight segment (infinite radius).
            if (twiceArea <= 0.00001f)
                continue;

            float radius =
                (ab.magnitude * bc.magnitude * ac.magnitude) / (2f * twiceArea);
            measuredCurveTriples++;
            smallestMeasuredRadius = Mathf.Min(smallestMeasuredRadius, radius);
            if (radius + 0.001f < minimumRadius)
            {
                failureReason =
                    "Sampled curve radius " + radius.ToString("F2") +
                    " is below minimum " + minimumRadius.ToString("F2") +
                    " (" + minimumParkingTurningRadiusInCells.ToString("F2") +
                    " cells); triple index " + i + ".";
                Log(
                    $"{name}: FINAL PARKING RADIUS CHECK FAILED. Measured radius: {radius:F2}; " +
                    $"required: {minimumRadius:F2}; triple index: {i}; points: {a} / {b} / {c}.",
                    this);
                return false;
            }
        }

        Log(
            $"{name}: FINAL PARKING RADIUS CHECK PASSED. Minimum required: {minimumRadius:F2}; " +
            $"smallest sampled radius: {(float.IsPositiveInfinity(smallestMeasuredRadius) ? "Straight/no curved triples" : smallestMeasuredRadius.ToString("F2"))}; " +
            $"measured triples: {measuredCurveTriples}.",
            this);
        return true;
    }

    private float GetGridCellSize()
    {
        if (gridManager == null)
            return 0f;

        Vector3 cellA =
            gridManager.GridToWorldCenter(Vector2Int.zero);

        Vector3 cellB =
            gridManager.GridToWorldCenter(Vector2Int.right);

        return HorizontalDistance(cellA, cellB);
    }

    private float GetPathLength(List<Vector3> path)
    {
        float length = 0f;

        for (int i = 1; i < path.Count; i++)
            length += HorizontalDistance(path[i - 1], path[i]);

        return length;
    }

    private Vector3 GetPointAlongMovementPath(float targetDistance)
    {
        if (movementPath.Count == 0)
            return destination;

        if (targetDistance <= 0f)
            return movementPath[0];

        float distanceAlongPath = 0f;

        for (int i = 1; i < movementPath.Count; i++)
        {
            Vector3 previous = movementPath[i - 1];
            Vector3 current = movementPath[i];

            float segmentLength = HorizontalDistance(previous, current);

            if (segmentLength <= 0.0001f)
                continue;

            if (distanceAlongPath + segmentLength >= targetDistance)
            {
                float t =                    (targetDistance - distanceAlongPath) / segmentLength;

                return Vector3.Lerp(previous, current, t);
            }

            distanceAlongPath += segmentLength;
        }

        return movementPath[movementPath.Count - 1];
    }

    private void BuildSmoothedMovementPath(List<Vector3> points)
    {
        if (points.Count == 0)
            return;

        if (points.Count <= 2)
        {
            movementPath.AddRange(points);
            return;
        }

        int count = points.Count;
        float[] cumulativeDistance = new float[count];
        float cellSize = 0f;
        for (int i = 1; i < count; i++)
        {
            float segmentLength =
                HorizontalDistance(points[i - 1], points[i]);

            cumulativeDistance[i] =
                cumulativeDistance[i - 1] + segmentLength;

            if (cellSize <= 0.001f && segmentLength > 0.001f)
                cellSize = segmentLength;
        }

        if (cellSize <= 0.001f)
        {
            movementPath.AddRange(points);
            return;
        }

        List<int> corners = new List<int>();

        for (int i = 1; i < count - 1; i++)
        {
            Vector3 incoming = points[i] - points[i - 1];
            Vector3 outgoing = points[i + 1] - points[i];

            incoming.y = 0f;
            outgoing.y = 0f;

            if (incoming.sqrMagnitude < 0.0001f ||
                outgoing.sqrMagnitude < 0.0001f)
            {
                continue;
            }

            incoming.Normalize();
            outgoing.Normalize();

            // Smooth every meaningful change in travel direction, including
            // diagonal-to-straight and diagonal-to-diagonal transitions.
            // A dot product near 1 indicates an almost-straight segment.
            if (Vector3.Dot(incoming, outgoing) < 0.995f)
                corners.Add(i);
        }

        if (corners.Count == 0)
        {
            movementPath.AddRange(points);
            return;
        }

        float requestedRadius = turningRadiusInCells * cellSize;
        List<float> entryDistances = new List<float>();
        List<float> exitDistances = new List<float>();

        for (int i = 0; i < corners.Count; i++)
        {
            int cornerIndex = corners[i];
            float radius = requestedRadius;

            if (i > 0)
            {
                float previousDistance =
                    cumulativeDistance[cornerIndex] -
                    cumulativeDistance[corners[i - 1]];

                radius = Mathf.Min(radius, previousDistance * 0.45f);
            }

            if (i < corners.Count - 1)
            {
                float nextDistance =
                    cumulativeDistance[corners[i + 1]] -
                    cumulativeDistance[cornerIndex];

                radius = Mathf.Min(radius, nextDistance * 0.45f);
            }

            radius = Mathf.Min(
                radius,
                cumulativeDistance[cornerIndex] * 0.45f);

            radius = Mathf.Min(
                radius,
                (cumulativeDistance[count - 1] -
                 cumulativeDistance[cornerIndex]) * 0.45f);

            radius = Mathf.Max(0.01f, radius);

            entryDistances.Add(cumulativeDistance[cornerIndex] - radius);
            exitDistances.Add(cumulativeDistance[cornerIndex] + radius);
        }

        movementPath.Add(points[0]);
        float lastDistance = 0f;

        for (int i = 0; i < corners.Count; i++)
        {
            float entryDistance = entryDistances[i];
            float exitDistance = exitDistances[i];

            for (int p = 1; p < count - 1; p++)
            {
                float pointDistance = cumulativeDistance[p];

                if (pointDistance > lastDistance + 0.001f &&
                    pointDistance < entryDistance - 0.001f)
                {
                    movementPath.Add(points[p]);
                }
            }

            Vector3 entryPoint = GetPointAlongPath(
                points, cumulativeDistance, entryDistance);

            Vector3 cornerPoint = points[corners[i]];

            Vector3 exitPoint = GetPointAlongPath(
                points, cumulativeDistance, exitDistance);

            AddWaypointIfDifferent(entryPoint);

            for (int segment = 1; segment <= turnCurveResolution; segment++)
            {
                float t = segment / (float)turnCurveResolution;
                float oneMinusT = 1f - t;

                Vector3 curvePoint =
                    oneMinusT * oneMinusT * entryPoint +
                    2f * oneMinusT * t * cornerPoint +
                    t * t * exitPoint;

                curvePoint.y = movementHeight;
                AddWaypointIfDifferent(curvePoint);
            }

            lastDistance = exitDistance;
        }

        for (int i = 1; i < count; i++)
        {
            if (cumulativeDistance[i] > lastDistance + 0.001f)
                AddWaypointIfDifferent(points[i]);
        }
    }

    private Vector3 GetPointAlongPath(
        List<Vector3> points,
        float[] cumulativeDistance,
        float targetDistance)
    {
        if (targetDistance <= 0f)
            return points[0];

        int lastIndex = points.Count - 1;

        if (targetDistance >= cumulativeDistance[lastIndex])
            return points[lastIndex];

        for (int i = 1; i < points.Count; i++)
        {
            if (cumulativeDistance[i] < targetDistance)
                continue;

            float segmentStart = cumulativeDistance[i - 1];
            float segmentEnd = cumulativeDistance[i];
            float segmentLength = segmentEnd - segmentStart;

            if (segmentLength <= 0.0001f)
                return points[i];

            float t = (targetDistance - segmentStart) / segmentLength;
            return Vector3.Lerp(points[i - 1], points[i], t);
        }

        return points[lastIndex];
    }

    private void AddWaypointIfDifferent(Vector3 point)
    {
        point.y = movementHeight;

        if (movementPath.Count > 0 &&
            HorizontalDistance(
                movementPath[movementPath.Count - 1],
                point) < 0.01f)
        {
            return;
        }

        movementPath.Add(point);
    }

    /// <summary>
    /// Validates the actual polyline the vehicle will drive, rather than only
    /// checking its A* waypoints. Sampling is deliberately finer than a grid
    /// cell, and diagonal cell transitions retain A*'s corner-cutting rule.
    /// </summary>
    private bool IsMovementPathClear(int firstWaypointIndex)
    {
        return IsMovementPathClear(firstWaypointIndex, out _);
    }

    private bool IsMovementPathClear(
        int firstWaypointIndex,
        out string failureReason)
    {
        return IsMovementPathClear(firstWaypointIndex, out failureReason, out _);
    }

    private bool IsMovementPathClear(
        int firstWaypointIndex,
        out string failureReason,
        out int failedWaypointIndex)
    {
        failureReason = null;
        failedWaypointIndex = -1;

        if (movementPath.Count == 0 ||
            firstWaypointIndex < 0 ||
            firstWaypointIndex >= movementPath.Count)
        {
            failureReason =
                $"Invalid path range. Waypoints: {movementPath.Count}, start index: {firstWaypointIndex}.";
            return false;
        }

        Vector3 previous = transform.position;
        previous.y = movementHeight;

        for (int i = firstWaypointIndex; i < movementPath.Count; i++)
        {
            Vector3 next = movementPath[i];
            next.y = movementHeight;

            if (!IsMovementSegmentClear(previous, next, out failureReason))
            {
                failedWaypointIndex = i;
                failureReason =
                    $"Segment {i} ({previous} -> {next}) rejected: {failureReason}";
                return false;
            }

            previous = next;
        }

        if (!IsPredictedVehicleFootprintPathClear(
                firstWaypointIndex,
                out failureReason))
        {
            return false;
        }

        return true;
    }

    private struct VehicleFootprintShape
    {
        public Vector3 LocalCenter;
        public Quaternion LocalRotation;
        public float HalfWidth;
        public float HalfLength;
    }

    private bool IsPredictedVehicleFootprintPathClear(
        int firstWaypointIndex,
        out string failureReason)
    {
        failureReason = null;
        if (trailerFollower == null)
            return true;
        if (!RefreshVehicleFootprintCache(out failureReason))
            return false;

        trailerSimulationPath.Clear();
        for (int i = firstWaypointIndex; i < movementPath.Count; i++)
            trailerSimulationPath.Add(movementPath[i]);

        float cellSize = GetGridCellSize();
        float simulationStep = Mathf.Min(
            0.1f,
            cellSize * 0.25f / Mathf.Max(0.1f, movementSpeed));

        if (!trailerFollower.TrySimulateRoute(
                trailerSimulationPath,
                movementSpeed,
                rotationSpeed,
                waypointArrivalDistance,
                simulationStep,
                predictedVehiclePoses,
                false,
                out failureReason))
            return false;

        for (int i = 0; i < predictedVehiclePoses.Count; i++)
        {
            TrailerPathPose pose = predictedVehiclePoses[i];
            if (pose.TrailerIndex >= 0)
            {
                failureReason =
                    "A trailer pose was returned during tug-only route validation.";
                return false;
            }

            if (!tugFootprintShapeValid)
            {
                failureReason = "The cargo tug has no usable BoxCollider footprint.";
                return false;
            }

            if (!IsOrientedFootprintClear(
                    pose.Position,
                    pose.Rotation,
                    tugFootprintShape,
                    out failureReason))
            {
                failureReason =
                    $"Tug footprint blocked at simulation time {pose.SimulationTime:F2}s: {failureReason}";
                return false;
            }
        }

        return true;
    }

    private bool RefreshVehicleFootprintCache(out string failureReason)
    {
        failureReason = null;
        if (!TryBuildVehicleFootprintShape(transform, out tugFootprintShape))
        {
            tugFootprintShapeValid = false;
            failureReason = "The cargo tug has no BoxCollider footprint.";
            return false;
        }

        tugFootprintShapeValid = true;
        return true;
    }

    private static bool TryBuildVehicleFootprintShape(
        Transform vehicleRoot,
        out VehicleFootprintShape shape)
    {
        shape = default;
        if (vehicleRoot == null)
            return false;

        BoxCollider boxCollider =
            vehicleRoot.GetComponentInChildren<BoxCollider>(true);

        if (boxCollider == null)
            return false;

        Vector3 worldCenter =
            boxCollider.transform.TransformPoint(boxCollider.center);
        Vector3 localCenter =
            Quaternion.Inverse(vehicleRoot.rotation) *
            (worldCenter - vehicleRoot.position);
        Quaternion localRotation =
            Quaternion.Inverse(vehicleRoot.rotation) *
            boxCollider.transform.rotation;
        Vector3 colliderScale = boxCollider.transform.lossyScale;

        shape.LocalCenter = localCenter;
        shape.LocalRotation = localRotation;
        shape.HalfWidth = Mathf.Abs(
            boxCollider.size.x * colliderScale.x) * 0.5f;
        shape.HalfLength = Mathf.Abs(
            boxCollider.size.z * colliderScale.z) * 0.5f;

        return shape.HalfWidth > 0.001f &&
               shape.HalfLength > 0.001f;
    }

    private bool IsOrientedFootprintClear(
        Vector3 rootPosition,
        Quaternion rootRotation,
        VehicleFootprintShape shape,
        out string failureReason)
    {
        failureReason = null;

        Vector3 center = rootPosition + rootRotation * shape.LocalCenter;
        Quaternion footprintRotation = rootRotation * shape.LocalRotation;
        Vector3 axisX = footprintRotation * Vector3.right;
        Vector3 axisZ = footprintRotation * Vector3.forward;
        axisX.y = 0f;
        axisZ.y = 0f;

        if (axisX.sqrMagnitude < 0.0001f ||
            axisZ.sqrMagnitude < 0.0001f)
        {
            failureReason = "Footprint orientation is degenerate.";
            return false;
        }

        axisX.Normalize();
        axisZ.Normalize();

        float extentX =
            Mathf.Abs(axisX.x) * shape.HalfWidth +
            Mathf.Abs(axisZ.x) * shape.HalfLength;
        float extentZ =
            Mathf.Abs(axisX.z) * shape.HalfWidth +
            Mathf.Abs(axisZ.z) * shape.HalfLength;

        float cellSize = GetGridCellSize();
        Vector3 gridOrigin = gridManager.transform.position;
        float gridMaxX = gridOrigin.x + gridManager.Width * cellSize;
        float gridMaxZ = gridOrigin.z + gridManager.Height * cellSize;

        if (center.x - extentX < gridOrigin.x - 0.001f ||
            center.x + extentX > gridMaxX + 0.001f ||
            center.z - extentZ < gridOrigin.z - 0.001f ||
            center.z + extentZ > gridMaxZ + 0.001f)
        {
            failureReason = "Vehicle footprint extends outside the grid bounds.";
            return false;
        }

        int minX = Mathf.Clamp(
            Mathf.FloorToInt(
                (center.x - extentX - gridOrigin.x) / cellSize) - 1,
            0,
            gridManager.Width - 1);
        int maxX = Mathf.Clamp(
            Mathf.FloorToInt(
                (center.x + extentX - gridOrigin.x) / cellSize) + 1,
            0,
            gridManager.Width - 1);
        int minZ = Mathf.Clamp(
            Mathf.FloorToInt(
                (center.z - extentZ - gridOrigin.z) / cellSize) - 1,
            0,
            gridManager.Height - 1);
        int maxZ = Mathf.Clamp(
            Mathf.FloorToInt(
                (center.z + extentZ - gridOrigin.z) / cellSize) + 1,
            0,
            gridManager.Height - 1);

        float halfCell = cellSize * 0.5f;
        for (int x = minX; x <= maxX; x++)
        {
            for (int z = minZ; z <= maxZ; z++)
            {
                Vector2Int cell = new Vector2Int(x, z);
                Vector3 cellCenter = gridManager.GridToWorldCenter(cell);
                float deltaX = cellCenter.x - center.x;
                float deltaZ = cellCenter.z - center.z;

                bool overlaps =
                    Mathf.Abs(deltaX) <=
                        halfCell +
                        shape.HalfWidth * Mathf.Abs(axisX.x) +
                        shape.HalfLength * Mathf.Abs(axisZ.x) &&
                    Mathf.Abs(deltaZ) <=
                        halfCell +
                        shape.HalfWidth * Mathf.Abs(axisX.z) +
                        shape.HalfLength * Mathf.Abs(axisZ.z) &&
                    Mathf.Abs(deltaX * axisX.x + deltaZ * axisX.z) <=
                        shape.HalfWidth +
                        halfCell * (Mathf.Abs(axisX.x) + Mathf.Abs(axisX.z)) &&
                    Mathf.Abs(deltaX * axisZ.x + deltaZ * axisZ.z) <=
                        shape.HalfLength +
                        halfCell * (Mathf.Abs(axisZ.x) + Mathf.Abs(axisZ.z));

                if (!overlaps)
                    continue;

                if (!IsRouteCellClear(cell, out string cellFailure))
                {
                    failureReason =
                        $"Footprint overlaps blocked grid cell {cell}: {cellFailure}";
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Replaces only the portion of a smoothed route surrounding its first
    /// invalid segment with a short section of the already validated A* path.
    /// The replacement window grows on subsequent attempts if a connector
    /// between the raw and smoothed geometry is still blocked.
    /// </summary>
    private bool TryRepairSmoothedPath(
        List<Vector3> smoothedPath,
        List<Vector3> rawCellPath,
        out bool routeWasRepaired,
        out string failureReason)
    {
        routeWasRepaired = false;
        failureReason = null;

        if (smoothedPath == null ||
            rawCellPath == null ||
            smoothedPath.Count < 2 ||
            rawCellPath.Count < 2)
        {
            failureReason = "The smoothed or A* route is too short to repair.";
            return false;
        }

        List<Vector3> workingPath = new List<Vector3>(smoothedPath);
        const int maxRepairAttempts = 8;

        for (int attempt = 0; attempt < maxRepairAttempts; attempt++)
        {
            movementPath.Clear();
            movementPath.AddRange(workingPath);

            if (IsMovementPathClear(0, out failureReason, out int failedWaypointIndex))
            {
                routeWasRepaired = attempt > 0;
                if (routeWasRepaired)
                {
                    smoothedPath.Clear();
                    smoothedPath.AddRange(workingPath);
                }
                return true;
            }

            if (failedWaypointIndex < 0 || failedWaypointIndex >= workingPath.Count)
                return false;

            Vector3 segmentStart = failedWaypointIndex > 0
                ? workingPath[failedWaypointIndex - 1]
                : transform.position;
            Vector3 segmentEnd = workingPath[failedWaypointIndex];
            Vector3 failurePoint = (segmentStart + segmentEnd) * 0.5f;
            failurePoint.y = movementHeight;

            int nearestRawIndex = FindNearestPathPointIndex(rawCellPath, failurePoint);
            int repairRadius = 2 + attempt;
            int rawStartIndex = Mathf.Max(0, nearestRawIndex - repairRadius);
            int rawEndIndex = Mathf.Min(rawCellPath.Count - 1, nearestRawIndex + repairRadius);

            int smoothedStartIndex =
                FindNearestPathPointIndex(workingPath, rawCellPath[rawStartIndex]);
            int smoothedEndIndex =
                FindNearestPathPointIndex(workingPath, rawCellPath[rawEndIndex]);

            if (smoothedEndIndex <= smoothedStartIndex)
            {
                failureReason =
                    $"Local repair window was not ordered (raw {rawStartIndex}-{rawEndIndex}, " +
                    $"smoothed {smoothedStartIndex}-{smoothedEndIndex}); expanding the repair window.";
                continue;
            }

            List<Vector3> repairedPath = new List<Vector3>(
                workingPath.Count + rawEndIndex - rawStartIndex + 1);

            for (int i = 0; i <= smoothedStartIndex; i++)
                AddPathPointIfDifferent(repairedPath, workingPath[i]);

            for (int i = rawStartIndex; i <= rawEndIndex; i++)
                AddPathPointIfDifferent(repairedPath, rawCellPath[i]);

            for (int i = smoothedEndIndex + 1; i < workingPath.Count; i++)
                AddPathPointIfDifferent(repairedPath, workingPath[i]);

            if (repairedPath.Count >= workingPath.Count &&
                IsPathGeometryUnchanged(workingPath, repairedPath))
            {
                failureReason =
                    "Local repair did not change the route geometry; expanding the repair window.";
                continue;
            }

            workingPath = repairedPath;

            Log(
                $"{name}: Attempting local route repair {attempt + 1}/{maxRepairAttempts}. " +
                $"A* cells {rawStartIndex}-{rawEndIndex}; smoothed waypoints " +
                $"{smoothedStartIndex}-{smoothedEndIndex}.",
                this);
        }

        movementPath.Clear();
        movementPath.AddRange(workingPath);

        if (IsMovementPathClear(0, out failureReason))
        {
            routeWasRepaired = true;
            smoothedPath.Clear();
            smoothedPath.AddRange(workingPath);
            return true;
        }

        return false;
    }

    private int FindNearestPathPointIndex(
        List<Vector3> path,
        Vector3 point)
    {
        int nearestIndex = 0;
        float nearestDistance = float.MaxValue;

        for (int i = 0; i < path.Count; i++)
        {
            float distance = (path[i] - point).sqrMagnitude;
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearestIndex = i;
            }
        }

        return nearestIndex;
    }

    private void AddPathPointIfDifferent(List<Vector3> path, Vector3 point)
    {
        point.y = movementHeight;

        if (path.Count > 0 &&
            HorizontalDistance(path[path.Count - 1], point) < 0.01f)
        {
            return;
        }

        path.Add(point);
    }

    private bool IsPathGeometryUnchanged(
        List<Vector3> original,
        List<Vector3> candidate)
    {
        if (original.Count != candidate.Count)
            return false;

        for (int i = 0; i < original.Count; i++)
        {
            if (HorizontalDistance(original[i], candidate[i]) > 0.001f)
                return false;
        }

        return true;
    }

    private bool IsMovementSegmentClear(
        Vector3 from,
        Vector3 to,
        out string failureReason)
    {
        failureReason = null;

        float cellSize = GetGridCellSize();
        if (cellSize <= 0.001f)
        {
            failureReason = $"Invalid grid cell size: {cellSize}.";
            return false;
        }

        float distance = HorizontalDistance(from, to);
        int sampleCount = Mathf.Max(
            1,
            Mathf.CeilToInt(distance / (cellSize * 0.25f)));

        Vector2Int previousCell = gridManager.WorldToGrid(from);
        if (!IsRouteCellClear(previousCell, out failureReason))
        {
            failureReason = $"Start sample cell {previousCell}: {failureReason}";
            return false;
        }

        for (int i = 1; i <= sampleCount; i++)
        {
            Vector3 sample = Vector3.Lerp(from, to, i / (float)sampleCount);
            Vector2Int cell = gridManager.WorldToGrid(sample);

            if (!IsRouteCellClear(cell, out failureReason))
            {
                failureReason = $"Sample {i}/{sampleCount}, cell {cell}: {failureReason}";
                return false;
            }

            if (cell != previousCell)
            {
                int deltaX = cell.x - previousCell.x;
                int deltaY = cell.y - previousCell.y;

                // With quarter-cell sampling these should be adjacent. Keep
                // the guard so unusual grid transforms fail safely.
                if (Mathf.Abs(deltaX) > 1 || Mathf.Abs(deltaY) > 1)
                {
                    failureReason =
                        $"Non-adjacent sampled cells {previousCell} -> {cell}.";
                    return false;
                }

                if (deltaX != 0 && deltaY != 0)
                {
                    Vector2Int horizontalSide =
                        previousCell + new Vector2Int(deltaX, 0);
                    Vector2Int verticalSide =
                        previousCell + new Vector2Int(0, deltaY);

                    if (IsBlockedForDiagonal(horizontalSide, pathStart, pathTarget) ||
                        IsBlockedForDiagonal(verticalSide, pathStart, pathTarget))
                    {
                        failureReason =
                            $"Diagonal corner cut blocked between {previousCell} and {cell}; " +
                            $"side cells {horizontalSide} / {verticalSide}.";
                        return false;
                    }
                }
            }

            previousCell = cell;
        }

        return true;
    }

    private bool IsRouteCellClear(Vector2Int cell)
    {
        return IsRouteCellClear(cell, out _);
    }

    private bool IsRouteCellClear(Vector2Int cell, out string failureReason)
    {
        failureReason = null;

        if (!gridManager.IsInsideGrid(cell))
        {
            failureReason = "Outside grid bounds.";
            return false;
        }

        if (gridSurface.HasDynamicObstacleAt(cell))
        {
            failureReason = "Dynamic obstacle.";
            return false;
        }

        if (cell == pathStart ||
            cell == pathTarget ||
            IsSourceOrDestinationFootprintCell(cell))
        {
            return true;
        }

        if (gridSurface.GetSurface(cell) == BuildSurface.Foundation)
        {
            failureReason = "Foundation surface.";
            return false;
        }

        if (IsWithinFoundationOrRunwayClearance(cell))
        {
            failureReason = "Foundation/runway clearance.";
            return false;
        }

        if (gridOccupancy.IsOccupied(cell))
        {
            failureReason = "Occupied grid cell.";
            return false;
        }

        if (gridSurface.IsObstacle(cell))
        {
            failureReason = "Static obstacle.";
            return false;
        }

        return true;
    }

    // ---------------------------------------------------------------------
    // Movement and rotation
    // ---------------------------------------------------------------------

    public void StopMovement()
    {
        isMoving = false;
        isCalculatingPath = false;
        pathOpenSet.Clear();
        pathCameFrom.Clear();
        pathGScore.Clear();
        pathClosedSet.Clear();
        movementPath.Clear();
        trafficFollowing?.SetStationaryPosition(transform.position);
        currentWaypointIndex = 0;
        movementStatus = "Stopped";
    }

    private void UpdateMovement()
    {
        if (RefreshRouteIfDynamicObstacleChanged())
            return;

        if (currentWaypointIndex >= movementPath.Count)
        {
            FinishMovement();
            return;
        }

        float remainingTime = GameTimeManager.SimulationDeltaTime;
        float frameMovementSpeed = trafficFollowing != null
            ? trafficFollowing.GetFollowingSpeed(
                movementSpeed,
                transform.position,
                transform.forward)
            : movementSpeed;
        const int maxWaypointsPerUpdate = 64;

        for (int step = 0;
             step < maxWaypointsPerUpdate &&
             remainingTime > 0.0001f &&
             currentWaypointIndex < movementPath.Count;
             step++)
        {
            Vector3 waypoint = movementPath[currentWaypointIndex];
            Vector3 direction = waypoint - transform.position;
            direction.y = 0f;
            float distance = direction.magnitude;

            if (distance <= waypointArrivalDistance)
            {
                transform.position = new Vector3(
                    waypoint.x,
                    movementHeight,
                    waypoint.z);
                currentWaypointIndex++;
                continue;
            }

            if (frameMovementSpeed <= 0.001f)
                return;

            float timeToWaypoint = distance / frameMovementSpeed;
            float segmentTime = Mathf.Min(remainingTime, timeToWaypoint);
            float travelDistance = frameMovementSpeed * segmentTime;

            Quaternion targetRotation = Quaternion.LookRotation(
                direction.normalized,
                Vector3.up);

            transform.rotation = Quaternion.Slerp(
                transform.rotation,
                targetRotation,
                Mathf.Clamp01(rotationSpeed * segmentTime));

            if (segmentTime >= timeToWaypoint)
            {
                transform.position = new Vector3(
                    waypoint.x,
                    movementHeight,
                    waypoint.z);
                currentWaypointIndex++;
            }
            else
            {
                Vector3 nextPosition =
                    transform.position + direction.normalized * travelDistance;
                nextPosition.y = movementHeight;
                transform.position = nextPosition;
            }

            remainingTime -= segmentTime;
        }
        if (currentWaypointIndex >= movementPath.Count)
            FinishMovement();
    }

    private bool RefreshRouteIfDynamicObstacleChanged()
    {
        if (gridSurface == null)
            return false;

        int currentRevision = gridSurface.DynamicObstacleRevision;
        if (currentRevision == lastObservedDynamicObstacleRevision)
            return false;

        lastObservedDynamicObstacleRevision = currentRevision;

        if (IsMovementPathClear(currentWaypointIndex))
            return false;

        Log(
            $"{name}: Remaining route intersects a newly registered dynamic obstacle. Recalculating route.",
            this);

        MoveToInternal(
            lastRequestedDestination,
            lastRequestedFacingTransform,
            lastRequestedDestinationFootprintOwner);

        return true;
    }

    private void FaceDirection(Vector3 direction)
    {
        direction.y = 0f;

        if (direction.sqrMagnitude < 0.0001f)
            return;

        Quaternion targetRotation = Quaternion.LookRotation(
            direction.normalized,
            Vector3.up);

        transform.rotation = Quaternion.RotateTowards(
            transform.rotation,
            targetRotation,
            rotationSpeed * 100f * GameTimeManager.SimulationDeltaTime);
    }

    private void FinishMovement()
    {
        transform.position = destination;
        Vector3 finalDirection =
            destinationFacingTransform != null
                ? destinationFacingTransform.forward
                : (parkFacingWorldNegativeZ
                    ? Vector3.back
                    : Vector3.forward);

        finalDirection.y = 0f;
        if (finalDirection.sqrMagnitude < 0.0001f)
            finalDirection = Vector3.back;

        transform.rotation = Quaternion.LookRotation(
            finalDirection.normalized,
            Vector3.up);

        isMoving = false;
        currentWaypointIndex = movementPath.Count;
        movementStatus = "Arrived";
        trafficFollowing?.SetStationaryPosition(transform.position);

        Log(
            $"{name}: Reached destination and completed the parking approach.",
            this);
    }

    public void ReportFailure(string reason)
    {
        Fail(reason);
    }

    private void Fail(string reason)
    {
        isMoving = false;
        isCalculatingPath = false;
        trafficFollowing?.SetStationaryPosition(transform.position);
        movementStatus = "Failed: " + reason;

        LogWarning(
            $"{nameof(AirportGroundVehicleMovement)} on {name}: " +
            reason,
            this);
    }

    private void OnDrawGizmosSelected()
    {
        if (movementPath == null || movementPath.Count == 0)
            return;

        Gizmos.color = Color.cyan;

        for (int i = 0; i < movementPath.Count; i++)
        {
            Gizmos.DrawSphere(movementPath[i], 0.08f);

            if (i > 0)
                Gizmos.DrawLine(movementPath[i - 1], movementPath[i]);
        }
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}