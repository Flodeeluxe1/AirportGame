using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using UnityEngine;

public enum SecurityArea
{
    Unclassified,
    Unsecure,
    Secure,
    Critical
}

/// <summary>
/// Classifies grid cells using pedestrian reachability from the road traffic
/// entrance and virtual body-scanner boundaries. Rebuilds only when placed
/// buildings or edge occupancy change; it does not poll every frame.
/// Attach this component to the GridManager GameObject.
/// </summary>
[DisallowMultipleComponent]
public sealed class SecurityAreaClassifier : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private GridManager gridManager;
    [SerializeField] private EdgeOccupancy edgeOccupancy;
    [SerializeField] private GridSurface gridSurface;
    [SerializeField] private Transform roadTrafficSpawner;

    [Header("Scanner Boundary Warnings")]
    [SerializeField, Tooltip("Logs door edge direction decisions and flood-fill reachability summaries when enabled.")]
    private bool logFloodFillDiagnostics;
    [Min(1), SerializeField, Tooltip("Maximum allowed distance from a body scanner to either wall endpoint, measured in grid cells.")]
    private int maxScannerToWallDistance = 8;

    private SecurityArea[] areas;
    // Reusable visitation buffers; cleared once per rebuild before each flood.
    private bool[] enclosedRoomReachable;
    private bool[] criticalReachable;
    private int[] floodQueue;
    private int[] publicFloodTrace;
    private int[] runwayFloodTrace;
    private int[] publicFloodParents;
    private int[] runwayFloodParents;
    private int[] activeFloodTrace;
    private int[] activeFloodParents;
    private int publicFloodTraceCount;
    private int runwayFloodTraceCount;
    private int activeFloodTraceCount;
    private int floodTraceVersion;

    // Edge barriers are stored as flat arrays for fast flood-fill lookups.
    // Horizontal edges: z * gridWidth + x (z ranges 0..gridHeight).
    // Vertical edges: z * (gridWidth + 1) + x (x ranges 0..gridWidth).
    private bool[] horizontalBlockingEdges;
    private bool[] verticalBlockingEdges;
    // Directional door restrictions. Positive means +X for vertical edges
    // and +Z for horizontal edges; negative means the reverse crossing.
    private bool[] horizontalPositiveBlockedEdges;
    private bool[] horizontalNegativeBlockedEdges;
    private bool[] verticalPositiveBlockedEdges;
    private bool[] verticalNegativeBlockedEdges;
    // The perimeter fallback is unsafe when a one-way door lets the runway
    // flood reach the public perimeter in only one direction.
    private bool hasOneWayDoorEdges;
    [SerializeField, Tooltip("Number of body scanners missing a wall endpoint.")]
    private int incompleteScannerBoundaryCount;
    [SerializeField, Tooltip("True when a secure flood reaches the outer grid boundary.")]
    private bool hasSecurityBoundaryLeak;

    public int IncompleteScannerBoundaryCount => incompleteScannerBoundaryCount;
    public bool HasSecurityBoundaryLeak => hasSecurityBoundaryLeak;
    public bool IsReady { get; private set; }
    public int FloodTraceVersion => floodTraceVersion;
    public int PublicFloodTraceCount => publicFloodTraceCount;
    public int RunwayFloodTraceCount => runwayFloodTraceCount;

    public bool IsFloodEdgeBlocked(Vector2Int from, Vector2Int to)
    {
        Vector2Int delta = to - from;
        if (delta == Vector2Int.right)
        {
            int index = from.y * (gridWidth + 1) + from.x + 1;
            return verticalBlockingEdges[index] || verticalPositiveBlockedEdges[index];
        }
        if (delta == Vector2Int.left)
        {
            int index = from.y * (gridWidth + 1) + from.x;
            return verticalBlockingEdges[index] || verticalNegativeBlockedEdges[index];
        }
        if (delta == Vector2Int.up)
        {
            int index = (from.y + 1) * gridWidth + from.x;
            return horizontalBlockingEdges[index] || horizontalPositiveBlockedEdges[index];
        }
        if (delta == Vector2Int.down)
        {
            int index = from.y * gridWidth + from.x;
            return horizontalBlockingEdges[index] || horizontalNegativeBlockedEdges[index];
        }
        return true;
    }

    public bool TryGetFloodTraceCell(bool runwayFlood, int step, out Vector2Int cell, out Vector2Int parent, out bool hasParent)
    {
        cell = default;
        parent = default;
        hasParent = false;
        int count = runwayFlood ? runwayFloodTraceCount : publicFloodTraceCount;
        int[] trace = runwayFlood ? runwayFloodTrace : publicFloodTrace;
        int[] parents = runwayFlood ? runwayFloodParents : publicFloodParents;
        if (step < 0 || step >= count || trace == null || parents == null)
            return false;

        int index = trace[step];
        cell = new Vector2Int(index % gridWidth, index / gridWidth);
        int parentIndex = parents[index];
        if (parentIndex >= 0)
        {
            parent = new Vector2Int(parentIndex % gridWidth, parentIndex / gridWidth);
            hasParent = true;
        }
        return true;
    }

    private int gridWidth;
    private int gridHeight;
    private int floodVisitedCells;
    private int lastPublicSeedCount;
    private int lastRunwaySeedCount;
    private bool rebuildRequested;
    private bool edgeDataDirty = true;
    private int cachedGridWidth;
    private int cachedGridHeight;

    private struct ScannerTransformSnapshot
    {
        public PlacedBuilding Building;
        public Transform Transform;
        public Vector3 Position;
        public Vector3 Right;
        public Vector2Int Origin;
    }

    private readonly List<ScannerTransformSnapshot> scannerSnapshots =
        new List<ScannerTransformSnapshot>();

    // Runway seed cells are stable between runway surface edits. Cache their
    // flattened indices so ordinary classification rebuilds avoid a full-grid scan.
    private readonly List<int> runwaySeedIndices = new List<int>();
    private bool runwaySeedCacheDirty = true;
    private bool warnedMissingPublicSeed;

    private void OnEnable()
    {
        edgeDataDirty = true;
        runwaySeedCacheDirty = true;
        ResolveReferences();
        Subscribe();
        RequestRebuild();
    }

    private void Start()
    {
        // Other scene objects may finish their Awake/OnEnable after this one.
        ResolveReferences();
        Subscribe();
        RequestRebuild();
    }

    private void OnDisable()
    {
        rebuildRequested = false;
        Unsubscribe();
    }

    private void LateUpdate()
    {
        if (HasScannerTransformChanged())
        {
            edgeDataDirty = true;
            RequestRebuild();
        }

        if (!rebuildRequested)
            return;

        // Clear before rebuilding so any change raised during the rebuild
        // schedules one follow-up on the next frame.
        rebuildRequested = false;
        Rebuild();
    }

    private void RequestRebuild()
    {
        if (isActiveAndEnabled)
            rebuildRequested = true;
    }

    private void ResolveReferences()
    {
        if (gridManager == null)
            gridManager = GetComponent<GridManager>();

        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (edgeOccupancy == null)
            edgeOccupancy = GetComponent<EdgeOccupancy>();

        if (edgeOccupancy == null)
            edgeOccupancy = FindAnyObjectByType<EdgeOccupancy>();

        if (gridSurface == null)
            gridSurface = GetComponent<GridSurface>();

        if (gridSurface == null)
            gridSurface = FindAnyObjectByType<GridSurface>();

        if (roadTrafficSpawner == null)
        {
            GameObject spawnerObject = GameObject.Find("RoadTrafficSpawner");
            if (spawnerObject != null)
                roadTrafficSpawner = spawnerObject.transform;
        }
    }

    private void Subscribe()
    {
        PlacedBuilding.BuildingChanged -= OnBuildingChanged;
        PlacedBuilding.BuildingChanged += OnBuildingChanged;
        DoorAccessController.AccessRulesChanged -= OnDoorAccessRulesChanged;
        DoorAccessController.AccessRulesChanged += OnDoorAccessRulesChanged;

        if (edgeOccupancy != null)
        {
            edgeOccupancy.OccupancyChanged -= OnOccupancyChanged;
            edgeOccupancy.OccupancyChanged += OnOccupancyChanged;
        }

        if (gridSurface != null)
        {
            gridSurface.FoundationSurfaceChanged -= OnFoundationSurfaceChanged;
            gridSurface.FoundationSurfaceChanged += OnFoundationSurfaceChanged;
            gridSurface.RunwaySurfaceChanged -= OnRunwaySurfaceChanged;
            gridSurface.RunwaySurfaceChanged += OnRunwaySurfaceChanged;
        }

        ZoneManager zoneManager = FindAnyObjectByType<ZoneManager>();
        if (zoneManager != null)
        {
            zoneManager.ZonesChanged -= OnZonesChanged;
            zoneManager.ZonesChanged += OnZonesChanged;
        }
    }

    private void Unsubscribe()
    {
        PlacedBuilding.BuildingChanged -= OnBuildingChanged;
        DoorAccessController.AccessRulesChanged -= OnDoorAccessRulesChanged;

        if (edgeOccupancy != null)
            edgeOccupancy.OccupancyChanged -= OnOccupancyChanged;

        if (gridSurface != null)
        {
            gridSurface.FoundationSurfaceChanged -= OnFoundationSurfaceChanged;
            gridSurface.RunwaySurfaceChanged -= OnRunwaySurfaceChanged;
        }

        ZoneManager zoneManager = FindAnyObjectByType<ZoneManager>();
        if (zoneManager != null)
            zoneManager.ZonesChanged -= OnZonesChanged;
    }

    private void OnZonesChanged()
    {
        edgeDataDirty = true;
        RequestRebuild();
    }

    private void OnBuildingChanged(PlacedBuilding building)
    {
        edgeDataDirty = true;
        RequestRebuild();
    }

    private void OnOccupancyChanged()
    {
        edgeDataDirty = true;
        RequestRebuild();
    }

    private void OnDoorAccessRulesChanged()
    {
        edgeDataDirty = true;
        RequestRebuild();
    }

    private void OnFoundationSurfaceChanged()
    {
        RequestRebuild();
    }

    private void OnRunwaySurfaceChanged()
    {
        runwaySeedCacheDirty = true;
        RequestRebuild();
    }

    public SecurityArea GetArea(Vector2Int cell)
    {
        if (!TryGetArea(cell, out SecurityArea area))
            return SecurityArea.Unclassified;

        return area;
    }

    public bool TryGetArea(Vector2Int cell, out SecurityArea area)
    {
        area = SecurityArea.Unclassified;

        if (!IsReady ||
            cell.x < 0 || cell.x >= gridWidth ||
            cell.y < 0 || cell.y >= gridHeight)
        {
            return false;
        }

        area = areas[ToIndex(cell)];
        return true;
    }

    [ContextMenu("Rebuild Security Areas")]
    public void Rebuild()
    {
        long rebuildStartTicks = Stopwatch.GetTimestamp();
        ResolveReferences();

        IsReady = false;
        incompleteScannerBoundaryCount = 0;
        hasSecurityBoundaryLeak = false;

        if (gridManager == null || edgeOccupancy == null ||
            gridSurface == null ||
            gridManager.Width <= 0 || gridManager.Height <= 0)
        {
            PerformanceMonitoringManager.RecordSecurityRebuild(
                TicksToMilliseconds(Stopwatch.GetTimestamp() - rebuildStartTicks),
                0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0);
            return;
        }

        gridWidth = gridManager.Width;
        gridHeight = gridManager.Height;
        int cellCount = gridWidth * gridHeight;

        EnsureBuffers(cellCount);
        if (cachedGridWidth != gridWidth || cachedGridHeight != gridHeight)
        {
            edgeDataDirty = true;
            runwaySeedCacheDirty = true;
            cachedGridWidth = gridWidth;
            cachedGridHeight = gridHeight;
        }

        double edgeCollectionMs = 0.0;
        double scannerBoundaryMs = 0.0;
        if (edgeDataDirty)
        {
            BuildEdgeData(out edgeCollectionMs, out scannerBoundaryMs);
            edgeDataDirty = false;
        }

        // First identify the runway-connected side. Public reachability is
        // seeded independently from the RoadTrafficSpawner, so a one-way door
        // cannot consume or suppress the public seed region.
        System.Array.Clear(criticalReachable, 0, criticalReachable.Length);
        floodVisitedCells = 0;
        long runwayFloodStartTicks = Stopwatch.GetTimestamp();
        activeFloodTrace = runwayFloodTrace;
        activeFloodParents = runwayFloodParents;
        activeFloodTraceCount = 0;
        FloodFromRunwaySurfaces(
            criticalReachable,
            out double runwaySeedScanMs,
            out double runwayTraversalMs);
        runwayFloodTraceCount = activeFloodTraceCount;
        double runwayFloodMs = TicksToMilliseconds(
            Stopwatch.GetTimestamp() - runwayFloodStartTicks);
        int runwayCellsVisited = floodVisitedCells;
        lastRunwaySeedCount = runwaySeedIndices.Count;

        // Public reachability starts at the actual road traffic entrance.
        // It is independent of runway reachability; the public flood therefore
        // follows only the directions an unscreened pedestrian can travel.
        floodVisitedCells = 0;
        long publicFloodStartTicks = Stopwatch.GetTimestamp();
        System.Array.Clear(enclosedRoomReachable, 0, enclosedRoomReachable.Length);
        activeFloodTrace = publicFloodTrace;
        activeFloodParents = publicFloodParents;
        activeFloodTraceCount = 0;
        FloodFromRoadTrafficSpawner(enclosedRoomReachable);
        publicFloodTraceCount = activeFloodTraceCount;
        activeFloodTrace = null;
        activeFloodParents = null;
        floodTraceVersion++;
        double publicFloodMs = TicksToMilliseconds(
            Stopwatch.GetTimestamp() - publicFloodStartTicks);
        int publicCellsVisited = floodVisitedCells;

        long classificationStartTicks = Stopwatch.GetTimestamp();
        for (int z = 0; z < gridHeight; z++)
        {
            for (int x = 0; x < gridWidth; x++)
            {
                int index = ToIndex(x, z);

                // Public-side connectivity wins. The scanner divider is
                // included in blockingEdges, separating this from the
                // runway-side foundation area.
                if (enclosedRoomReachable[index])
                    areas[index] = SecurityArea.Unsecure;
                else if (gridSurface.GetSurface(new Vector2Int(x, z)) ==
                         BuildSurface.Foundation)
                    areas[index] = SecurityArea.Secure;
                else if (criticalReachable[index])
                    areas[index] = SecurityArea.Critical;
                else
                    areas[index] = SecurityArea.Unclassified;
            }
        }

        // If a secure flood reaches the outer grid row/column, there is an
        // open route to the map boundary (often a missing scanner endpoint
        // or an incomplete wall connection).
        for (int x = 0; x < gridWidth && !hasSecurityBoundaryLeak; x++)
        {
            hasSecurityBoundaryLeak =
                IsSecure(x, 0) || IsSecure(x, gridHeight - 1);
        }

        for (int z = 0; z < gridHeight && !hasSecurityBoundaryLeak; z++)
        {
            hasSecurityBoundaryLeak =
                IsSecure(0, z) || IsSecure(gridWidth - 1, z);
        }

        IsReady = true;

        if (logFloodFillDiagnostics)
        {
            LogDoorFloodDiagnostics();
            LogFloodFillSummary(runwayCellsVisited, publicCellsVisited);
        }

        double classificationMs = TicksToMilliseconds(
            Stopwatch.GetTimestamp() - classificationStartTicks);
        double totalMs = TicksToMilliseconds(
            Stopwatch.GetTimestamp() - rebuildStartTicks);
        PerformanceMonitoringManager.RecordSecurityRebuild(
            totalMs,
            edgeCollectionMs,
            scannerBoundaryMs,
            publicFloodMs,
            runwayFloodMs,
            runwaySeedScanMs,
            runwayTraversalMs,
            classificationMs,
            publicCellsVisited + runwayCellsVisited);
    }

    private static double TicksToMilliseconds(long ticks)
    {
        return ticks * 1000.0 / Stopwatch.Frequency;
    }

    private void EnsureBuffers(int cellCount)
    {
        if (areas == null || areas.Length != cellCount)
            areas = new SecurityArea[cellCount];

        int horizontalEdgeCount = gridWidth * (gridHeight + 1);
        int verticalEdgeCount = (gridWidth + 1) * gridHeight;
        if (horizontalBlockingEdges == null || horizontalBlockingEdges.Length != horizontalEdgeCount)
            horizontalBlockingEdges = new bool[horizontalEdgeCount];
        if (verticalBlockingEdges == null || verticalBlockingEdges.Length != verticalEdgeCount)
            verticalBlockingEdges = new bool[verticalEdgeCount];

        if (horizontalPositiveBlockedEdges == null || horizontalPositiveBlockedEdges.Length != horizontalEdgeCount)
            horizontalPositiveBlockedEdges = new bool[horizontalEdgeCount];
        if (horizontalNegativeBlockedEdges == null || horizontalNegativeBlockedEdges.Length != horizontalEdgeCount)
            horizontalNegativeBlockedEdges = new bool[horizontalEdgeCount];
        if (verticalPositiveBlockedEdges == null || verticalPositiveBlockedEdges.Length != verticalEdgeCount)
            verticalPositiveBlockedEdges = new bool[verticalEdgeCount];
        if (verticalNegativeBlockedEdges == null || verticalNegativeBlockedEdges.Length != verticalEdgeCount)
            verticalNegativeBlockedEdges = new bool[verticalEdgeCount];

        if (enclosedRoomReachable == null || enclosedRoomReachable.Length != cellCount)
            enclosedRoomReachable = new bool[cellCount];

        if (criticalReachable == null || criticalReachable.Length != cellCount)
            criticalReachable = new bool[cellCount];

        if (floodQueue == null || floodQueue.Length != cellCount)
            floodQueue = new int[cellCount];
        if (publicFloodTrace == null || publicFloodTrace.Length != cellCount)
            publicFloodTrace = new int[cellCount];
        if (runwayFloodTrace == null || runwayFloodTrace.Length != cellCount)
            runwayFloodTrace = new int[cellCount];
        if (publicFloodParents == null || publicFloodParents.Length != cellCount)
            publicFloodParents = new int[cellCount];
        if (runwayFloodParents == null || runwayFloodParents.Length != cellCount)
            runwayFloodParents = new int[cellCount];

    }

    private void BuildEdgeData(out double edgeCollectionMs, out double scannerBoundaryMs)
    {
        long edgeCollectionStartTicks = Stopwatch.GetTimestamp();
        long scannerBoundaryTicks = 0;

        System.Array.Clear(horizontalBlockingEdges, 0, horizontalBlockingEdges.Length);
        System.Array.Clear(verticalBlockingEdges, 0, verticalBlockingEdges.Length);
        System.Array.Clear(horizontalPositiveBlockedEdges, 0, horizontalPositiveBlockedEdges.Length);
        System.Array.Clear(horizontalNegativeBlockedEdges, 0, horizontalNegativeBlockedEdges.Length);
        System.Array.Clear(verticalPositiveBlockedEdges, 0, verticalPositiveBlockedEdges.Length);
        System.Array.Clear(verticalNegativeBlockedEdges, 0, verticalNegativeBlockedEdges.Length);
        scannerSnapshots.Clear();
        hasOneWayDoorEdges = false;

        IReadOnlyList<PlacedBuilding> buildings = PlacedBuilding.ActiveBuildings;
        for (int i = 0; i < buildings.Count; i++)
        {
            PlacedBuilding building = buildings[i];
            if (building == null || building.Definition == null)
                continue;

            BuildCategory category = building.Definition.category;
            if (building.IsEdgeBuilding)
            {
                if (category == BuildCategory.Fence ||
                    category == BuildCategory.Wall)
                {
                    AddBuildingEdges(building);
                }
                else
                {
                    DoorAccessController doorAccess =
                        building.GetComponent<DoorAccessController>();
                    if (doorAccess != null)
                        AddDoorEdges(building, doorAccess);
                }
            }

            if (PassengerJourneyServicePoint.HasRole(
                    building, PassengerJourneyStationRole.BodySecurity))
            {
                Transform scannerTransform = building.transform;
                scannerSnapshots.Add(new ScannerTransformSnapshot
                {
                    Building = building,
                    Transform = scannerTransform,
                    Position = scannerTransform.position,
                    Right = scannerTransform.right,
                    Origin = building.Origin
                });
            }
        }

        long zoneBoundaryStartTicks = Stopwatch.GetTimestamp();
        AddSecurityZoneBoundaries();
        scannerBoundaryTicks += Stopwatch.GetTimestamp() - zoneBoundaryStartTicks;

        // Scanners that have not been placed inside a Security Zone retain
        // the legacy wall-to-wall boundary behaviour for compatibility.
        for (int i = 0; i < scannerSnapshots.Count; i++)
        {
            PlacedBuilding scanner = scannerSnapshots[i].Building;
            if (scanner == null || IsScannerInsideSecurityZone(scanner))
                continue;

            long scannerStartTicks = Stopwatch.GetTimestamp();
            AddScannerBoundary(scanner);
            scannerBoundaryTicks += Stopwatch.GetTimestamp() - scannerStartTicks;
        }

        edgeCollectionMs = TicksToMilliseconds(
            Stopwatch.GetTimestamp() - edgeCollectionStartTicks - scannerBoundaryTicks);
        scannerBoundaryMs = TicksToMilliseconds(scannerBoundaryTicks);
    }

    private void AddSecurityZoneBoundaries()
    {
        ZoneManager zoneManager = FindAnyObjectByType<ZoneManager>();
        if (zoneManager == null || zoneManager.Zones.Count == 0)
            return;

        if (!TryGetSecurityDirection(out Vector2Int secureDirection))
        {
            int securityZoneCount = 0;
            IReadOnlyList<ZoneData> configuredZones = zoneManager.Zones;
            for (int i = 0; i < configuredZones.Count; i++)
            {
                ZoneData zone = configuredZones[i];
                if (zone != null && zone.Type == ZoneType.Security)
                    securityZoneCount++;
            }

            if (securityZoneCount > 0)
            {
                incompleteScannerBoundaryCount += securityZoneCount;
                Debug.LogWarning(
                    "SecurityAreaClassifier: Could not determine the secure-facing " +
                    "direction for Security Zones. Check RoadTrafficSpawner and " +
                    "runway surface placement. No zone boundaries were guessed.",
                    this);
            }
            return;
        }

        List<Vector2Int> zoneCells = new List<Vector2Int>();
        HashSet<Vector2Int> occupied = new HashSet<Vector2Int>();

        IReadOnlyList<ZoneData> zones = zoneManager.Zones;
        for (int zoneIndex = 0; zoneIndex < zones.Count; zoneIndex++)
        {
            ZoneData zone = zones[zoneIndex];
            if (zone == null || zone.Type != ZoneType.Security)
                continue;

            zone.CopyOccupiedCellsTo(zoneCells);
            occupied.Clear();
            for (int cellIndex = 0; cellIndex < zoneCells.Count; cellIndex++)
                occupied.Add(zoneCells[cellIndex]);

            int boundaryEdgeCount = 0;
            for (int cellIndex = 0; cellIndex < zoneCells.Count; cellIndex++)
            {
                Vector2Int cell = zoneCells[cellIndex];
                Vector2Int nextCell = cell + secureDirection;
                if (occupied.Contains(nextCell))
                    continue;

                GridEdge boundaryEdge = GetSharedEdge(cell, secureDirection);
                if (!IsValidBoundaryEdge(boundaryEdge))
                    continue;

                AddBlockingEdge(boundaryEdge);
                boundaryEdgeCount++;
            }

            if (boundaryEdgeCount == 0)
            {
                incompleteScannerBoundaryCount++;
                Debug.LogWarning(
                    $"Security Zone '{zone.Id}' has no valid secure-facing perimeter. " +
                    "Its virtual boundary was not created.",
                    this);
            }
        }
    }

    private bool IsScannerInsideSecurityZone(PlacedBuilding scanner)
    {
        ZoneManager zoneManager = FindAnyObjectByType<ZoneManager>();
        return zoneManager != null &&
               IsScannerInsideAnySecurityZone(scanner, zoneManager);
    }

    private bool IsScannerInsideAnySecurityZone(
        PlacedBuilding scanner,
        ZoneManager zoneManager)
    {
        if (scanner == null || zoneManager == null)
            return false;

        Vector2Int cell = gridManager.WorldToGrid(scanner.transform.position);
        IReadOnlyList<ZoneData> zones = zoneManager.Zones;

        for (int i = 0; i < zones.Count; i++)
        {
            ZoneData zone = zones[i];
            if (zone != null &&
                zone.Type == ZoneType.Security &&
                zone.ContainsCell(cell))
            {
                return true;
            }
        }

        return false;
    }

    private bool TryGetSecurityDirection(out Vector2Int direction)
    {
        direction = Vector2Int.zero;

        if (roadTrafficSpawner == null)
            return false;

        Vector2Int publicCell =
            gridManager.WorldToGrid(roadTrafficSpawner.position);
        if (!gridManager.IsInsideGrid(publicCell))
            return false;

        float runwayX = 0f;
        float runwayZ = 0f;
        int runwayCount = 0;

        for (int z = 0; z < gridHeight; z++)
        {
            for (int x = 0; x < gridWidth; x++)
            {
                if (gridSurface.GetSurface(new Vector2Int(x, z)) !=
                    BuildSurface.Runway)
                {
                    continue;
                }

                runwayX += x + 0.5f;
                runwayZ += z + 0.5f;
                runwayCount++;
            }
        }

        if (runwayCount == 0)
            return false;

        float deltaX = runwayX / runwayCount - (publicCell.x + 0.5f);
        float deltaZ = runwayZ / runwayCount - (publicCell.y + 0.5f);
        float absX = Mathf.Abs(deltaX);
        float absZ = Mathf.Abs(deltaZ);

        // A nearly diagonal public-to-runway direction does not identify one
        // secure-facing grid edge reliably. Fail closed instead of guessing.
        if (Mathf.Abs(absX - absZ) < 0.25f)
            return false;

        if (absX > absZ)
            direction = new Vector2Int(deltaX >= 0f ? 1 : -1, 0);
        else
            direction = new Vector2Int(0, deltaZ >= 0f ? 1 : -1);

        return direction != Vector2Int.zero;
    }

    private bool IsValidBoundaryEdge(GridEdge edge)
    {
        if (edge.direction == EdgeDirection.Horizontal)
        {
            return edge.cell.x >= 0 &&
                   edge.cell.x < gridWidth &&
                   edge.cell.y >= 0 &&
                   edge.cell.y <= gridHeight;
        }

        return edge.cell.x >= 0 &&
               edge.cell.x <= gridWidth &&
               edge.cell.y >= 0 &&
               edge.cell.y < gridHeight;
    }

    private bool HasScannerTransformChanged()
    {
        int snapshotIndex = 0;
        IReadOnlyList<PlacedBuilding> buildings = PlacedBuilding.ActiveBuildings;

        for (int i = 0; i < buildings.Count; i++)
        {
            PlacedBuilding building = buildings[i];
            if (building == null || building.Definition == null ||
                !PassengerJourneyServicePoint.HasRole(
                    building, PassengerJourneyStationRole.BodySecurity))
            {
                continue;
            }

            if (snapshotIndex >= scannerSnapshots.Count)
                return true;

            ScannerTransformSnapshot snapshot = scannerSnapshots[snapshotIndex++];
            Transform scannerTransform = building.transform;

            if (snapshot.Building != building ||
                snapshot.Transform != scannerTransform ||
                snapshot.Origin != building.Origin ||
                snapshot.Position != scannerTransform.position ||
                snapshot.Right != scannerTransform.right)
            {
                return true;
            }
        }

        return snapshotIndex != scannerSnapshots.Count;
    }

    private void AddBuildingEdges(PlacedBuilding building)
    {
        int length = Mathf.Max(1, building.EdgeLength);

        for (int i = 0; i < length; i++)
        {
            Vector2Int cell = building.Origin;
            if (building.EdgeDirection == EdgeDirection.Horizontal)
                cell.x += i;
            else
                cell.y += i;

            AddBlockingEdge(new GridEdge(cell, building.EdgeDirection));
        }
    }

    private void AddDoorEdges(
        PlacedBuilding building,
        DoorAccessController doorAccess)
    {
        int length = Mathf.Max(1, building.EdgeLength);

        for (int i = 0; i < length; i++)
        {
            Vector2Int cell = building.Origin;
            if (building.EdgeDirection == EdgeDirection.Horizontal)
                cell.x += i;
            else
                cell.y += i;

            GridEdge edge = new GridEdge(cell, building.EdgeDirection);

            if (doorAccess.NoAccess)
            {
                AddBlockingEdge(edge);
                continue;
            }

            if (!doorAccess.OneWay)
                continue;

            hasOneWayDoorEdges = true;

            // Horizontal edges separate south/north cells; vertical edges
            // separate west/east cells. Cache each crossing direction once.
            Vector2Int positiveFrom;
            Vector2Int positiveTo;
            if (building.EdgeDirection == EdgeDirection.Horizontal)
            {
                positiveFrom = new Vector2Int(cell.x, cell.y - 1);
                positiveTo = cell;
            }
            else
            {
                positiveFrom = new Vector2Int(cell.x - 1, cell.y);
                positiveTo = cell;
            }

            bool positiveAllowed =
                doorAccess.CanPassDirection(positiveFrom, positiveTo);
            bool negativeAllowed =
                doorAccess.CanPassDirection(positiveTo, positiveFrom);

            if (logFloodFillDiagnostics)
            {
                Debug.Log(
                    $"[SecurityFlood] Door '{building.name}' segment {i + 1}/{length}, " +
                    $"edge={building.EdgeDirection} cell={cell}, " +
                    $"forward={doorAccess.transform.forward}, inverted={doorAccess.InvertDirection}, " +
                    $"{positiveFrom}->{positiveTo} allowed={positiveAllowed}, " +
                    $"{positiveTo}->{positiveFrom} allowed={negativeAllowed}.",
                    building);
            }

            if (building.EdgeDirection == EdgeDirection.Horizontal)
            {
                int edgeIndex = cell.y * gridWidth + cell.x;
                if (edgeIndex < 0 || edgeIndex >= horizontalPositiveBlockedEdges.Length)
                    continue;

                horizontalPositiveBlockedEdges[edgeIndex] = !positiveAllowed;
                horizontalNegativeBlockedEdges[edgeIndex] = !negativeAllowed;
            }
            else
            {
                int edgeIndex = cell.y * (gridWidth + 1) + cell.x;
                if (edgeIndex < 0 || edgeIndex >= verticalPositiveBlockedEdges.Length)
                    continue;

                verticalPositiveBlockedEdges[edgeIndex] = !positiveAllowed;
                verticalNegativeBlockedEdges[edgeIndex] = !negativeAllowed;
            }
        }
    }

    private void AddScannerBoundary(PlacedBuilding scanner)
    {
        Vector3 right = scanner.transform.right;
        bool alongGridX = Mathf.Abs(right.x) >= Mathf.Abs(right.z);

        // The virtual boundary is positioned through the prefab root's
        // world-space center, snapped to the nearest grid edge. Do not use
        // PlacedBuilding.Origin here: that is the footprint's lower corner.
        Vector3 scannerLocalPosition =
            scanner.transform.position - gridManager.transform.position;
        float cellSize = gridManager.CellSize;
        Vector2Int scannerCenterCell =
            gridManager.WorldToGrid(scanner.transform.position);

        Vector2Int boundaryStartCell = alongGridX
            ? new Vector2Int(
                scannerCenterCell.x,
                Mathf.RoundToInt(scannerLocalPosition.z / cellSize))
            : new Vector2Int(
                Mathf.RoundToInt(scannerLocalPosition.x / cellSize),
                scannerCenterCell.y);

        Vector2Int positiveStep;

        if (alongGridX)
            positiveStep = new Vector2Int(right.x >= 0f ? 1 : -1, 0);
        else
            positiveStep = new Vector2Int(0, right.z >= 0f ? 1 : -1);

        Vector2Int negativeStep = -positiveStep;

        bool foundPositiveWall = TryFindWall(
            boundaryStartCell, positiveStep,
            out GridEdge positiveWall, out int positiveDistance);
        bool foundNegativeWall = TryFindWall(
            boundaryStartCell, negativeStep,
            out GridEdge negativeWall, out int negativeDistance);

        if (!foundPositiveWall || !foundNegativeWall)
        {
            incompleteScannerBoundaryCount++;
            return;
        }

        if (positiveDistance > maxScannerToWallDistance ||
            negativeDistance > maxScannerToWallDistance)
        {
            Debug.LogWarning(
                $"Body scanner '{scanner.name}' is too far from its wall endpoint(s). " +
                $"Distances: {positiveDistance} and {negativeDistance} grid cells; " +
                $"configured maximum: {maxScannerToWallDistance}.",
                scanner);
        }

        if (alongGridX)
        {
            int minX = Mathf.Min(positiveWall.cell.x, negativeWall.cell.x);
            int maxX = Mathf.Max(positiveWall.cell.x, negativeWall.cell.x);

            for (int x = minX; x < maxX; x++)
            {
                AddBlockingEdge(new GridEdge(
                    new Vector2Int(x, boundaryStartCell.y),
                    EdgeDirection.Horizontal));
            }

        }
        else
        {
            int minZ = Mathf.Min(positiveWall.cell.y, negativeWall.cell.y);
            int maxZ = Mathf.Max(positiveWall.cell.y, negativeWall.cell.y);

            for (int z = minZ; z < maxZ; z++)
            {
                AddBlockingEdge(new GridEdge(
                    new Vector2Int(boundaryStartCell.x, z),
                    EdgeDirection.Vertical));
            }

        }
    }

    private bool TryFindWall(
        Vector2Int startCell,
        Vector2Int step,
        out GridEdge wallEdge,
        out int distanceInCells)
    {
        Vector2Int currentCell = startCell;
        int maximumSteps = gridWidth + gridHeight;

        for (int i = 0; i < maximumSteps; i++)
        {
            GridEdge candidate = GetSharedEdge(currentCell, step);

            if (IsWallOrFence(candidate))
            {
                wallEdge = candidate;
                distanceInCells = i + 1;
                return true;
            }

            Vector2Int nextCell = currentCell + step;
            if (!gridManager.IsInsideGrid(nextCell))
                break;

            currentCell = nextCell;
        }

        wallEdge = default;
        distanceInCells = 0;
        return false;
    }

    private static GridEdge GetSharedEdge(Vector2Int cell, Vector2Int step)
    {
        if (step.x > 0)
            return new GridEdge(cell + Vector2Int.right, EdgeDirection.Vertical);

        if (step.x < 0)
            return new GridEdge(cell, EdgeDirection.Vertical);

        if (step.y > 0)
            return new GridEdge(cell + Vector2Int.up, EdgeDirection.Horizontal);

        return new GridEdge(cell, EdgeDirection.Horizontal);
    }

    private bool IsWallOrFence(GridEdge edge)
    {
        if (!edgeOccupancy.TryGetOccupant(edge, out GameObject occupant) ||
            occupant == null)
        {
            return false;
        }

        PlacedBuilding building = occupant.GetComponent<PlacedBuilding>();
        if (building == null || building.Definition == null)
            return false;

        return building.Definition.category == BuildCategory.Wall ||
               building.Definition.category == BuildCategory.Fence;
    }

    private void AddBlockingEdge(GridEdge edge)
    {
        int x = edge.cell.x;
        int z = edge.cell.y;

        if (edge.direction == EdgeDirection.Horizontal)
        {
            if (x >= 0 && x < gridWidth && z >= 0 && z <= gridHeight)
                horizontalBlockingEdges[z * gridWidth + x] = true;
        }
        else
        {
            if (x >= 0 && x <= gridWidth && z >= 0 && z < gridHeight)
                verticalBlockingEdges[z * (gridWidth + 1) + x] = true;
        }
    }

    private bool IsHorizontalBlocked(int x, int edgeZ)
    {
        return horizontalBlockingEdges[edgeZ * gridWidth + x];
    }

    private bool IsVerticalBlocked(int edgeX, int z)
    {
        return verticalBlockingEdges[z * (gridWidth + 1) + edgeX];
    }

    private void FloodFromRoadTrafficSpawner(bool[] reached)
    {
        int tail = 0;

        if (roadTrafficSpawner == null)
        {
            lastPublicSeedCount = 0;
            if (!warnedMissingPublicSeed)
            {
                Debug.LogWarning(
                    "[SecurityFlood] RoadTrafficSpawner was not found. Public flood-fill has no seed.");
                warnedMissingPublicSeed = true;
            }
            return;
        }

        Vector2Int seedCell = gridManager.WorldToGrid(roadTrafficSpawner.position);
        if (!gridManager.IsInsideGrid(seedCell))
        {
            lastPublicSeedCount = 0;
            if (!warnedMissingPublicSeed)
            {
                Debug.LogWarning(
                    $"[SecurityFlood] RoadTrafficSpawner position {roadTrafficSpawner.position} " +
                    $"maps to cell {seedCell}, which is outside the grid.");
                warnedMissingPublicSeed = true;
            }
            return;
        }

        warnedMissingPublicSeed = false;
        EnqueueIfNew(ToIndex(seedCell), -1, reached, ref tail);
        lastPublicSeedCount = tail;

        if (logFloodFillDiagnostics)
        {
            Debug.Log(
                $"[SecurityFlood] Public seed from RoadTrafficSpawner: " +
                $"position={roadTrafficSpawner.position}, cell={seedCell}, seeds={tail}.");
        }

        FloodQueueFromExisting(tail, reached);
    }

    // Queue every runway cell as a seed before traversing. This is equivalent
    // to flooding each unvisited runway component separately, but processes
    // all runway-connected regions in one breadth-first traversal.
    private void FloodFromRunwaySurfaces(
        bool[] reached,
        out double seedScanMs,
        out double traversalMs)
    {
        int tail = 0;
        long seedScanStartTicks = Stopwatch.GetTimestamp();

        if (runwaySeedCacheDirty)
        {
            runwaySeedIndices.Clear();
            for (int z = 0; z < gridHeight; z++)
            {
                for (int x = 0; x < gridWidth; x++)
                {
                    if (gridSurface.GetSurface(new Vector2Int(x, z)) == BuildSurface.Runway)
                        runwaySeedIndices.Add(ToIndex(x, z));
                }
            }

            runwaySeedCacheDirty = false;
        }

        for (int i = 0; i < runwaySeedIndices.Count; i++)
            EnqueueIfNew(runwaySeedIndices[i], -1, reached, ref tail);

        seedScanMs = TicksToMilliseconds(
            Stopwatch.GetTimestamp() - seedScanStartTicks);

        long traversalStartTicks = Stopwatch.GetTimestamp();
        FloodQueueFromExisting(tail, reached);
        traversalMs = TicksToMilliseconds(
            Stopwatch.GetTimestamp() - traversalStartTicks);
    }

    private void EnqueueIfNew(int index, int parentIndex, bool[] reached, ref int tail)
    {
        if (reached[index])
            return;

        reached[index] = true;
        if (activeFloodParents != null)
            activeFloodParents[index] = parentIndex;
        floodQueue[tail++] = index;
    }

    private void FloodQueueFromExisting(
        int tail,
        bool[] reached)
    {
        int head = 0;
        int width = gridWidth;
        int height = gridHeight;
        int verticalStride = width + 1;

        while (head < tail)
        {
            int index = floodQueue[head++];
            floodVisitedCells++;
            if (activeFloodTrace != null && activeFloodTraceCount < activeFloodTrace.Length)
                activeFloodTrace[activeFloodTraceCount++] = index;

            int x = index % width;
            int z = index / width;

            // Inline the four neighbor checks. This avoids four helper calls,
            // repeated coordinate validation and repeated index calculations
            // for every visited cell.
            if (x + 1 < width &&
                !verticalBlockingEdges[z * verticalStride + x + 1] &&
                !verticalPositiveBlockedEdges[z * verticalStride + x + 1])
            {
                int neighbor = index + 1;
                if (!reached[neighbor])
                {
                    reached[neighbor] = true;
                    if (activeFloodParents != null)
                        activeFloodParents[neighbor] = index;
                    floodQueue[tail++] = neighbor;
                }
            }

            if (x > 0 &&
                !verticalBlockingEdges[z * verticalStride + x] &&
                !verticalNegativeBlockedEdges[z * verticalStride + x])
            {
                int neighbor = index - 1;
                if (!reached[neighbor])
                {
                    reached[neighbor] = true;
                    if (activeFloodParents != null)
                        activeFloodParents[neighbor] = index;
                    floodQueue[tail++] = neighbor;
                }
            }

            if (z + 1 < height &&
                !horizontalBlockingEdges[(z + 1) * width + x] &&
                !horizontalPositiveBlockedEdges[(z + 1) * width + x])
            {
                int neighbor = index + width;
                if (!reached[neighbor])
                {
                    reached[neighbor] = true;
                    if (activeFloodParents != null)
                        activeFloodParents[neighbor] = index;
                    floodQueue[tail++] = neighbor;
                }
            }

            if (z > 0 &&
                !horizontalBlockingEdges[z * width + x] &&
                !horizontalNegativeBlockedEdges[z * width + x])
            {
                int neighbor = index - width;
                if (!reached[neighbor])
                {
                    reached[neighbor] = true;
                    if (activeFloodParents != null)
                        activeFloodParents[neighbor] = index;
                    floodQueue[tail++] = neighbor;
                }
            }
        }
    }

    private void LogFloodFillSummary(
        int runwayCellsVisited,
        int publicCellsVisited)
    {
        int runwayReachedCount = 0;
        int publicReachedCount = 0;
        int foundationCount = 0;
        int publicFoundationCount = 0;
        int runwayFoundationCount = 0;

        for (int z = 0; z < gridHeight; z++)
        {
            for (int x = 0; x < gridWidth; x++)
            {
                int index = ToIndex(x, z);
                if (criticalReachable[index])
                    runwayReachedCount++;
                if (enclosedRoomReachable[index])
                    publicReachedCount++;

                if (gridSurface.GetSurface(new Vector2Int(x, z)) ==
                    BuildSurface.Foundation)
                {
                    foundationCount++;
                    if (enclosedRoomReachable[index])
                        publicFoundationCount++;
                    if (criticalReachable[index])
                        runwayFoundationCount++;
                }
            }
        }

        Debug.Log(
            $"[SecurityFlood] Grid={gridWidth}x{gridHeight}, oneWayDoorEdges={hasOneWayDoorEdges}, " +
            $"runwaySeeds={lastRunwaySeedCount}, runwayReached={runwayReachedCount} " +
            $"(visited={runwayCellsVisited}), publicSeeds={lastPublicSeedCount}, " +
            $"publicReached={publicReachedCount} (visited={publicCellsVisited}), " +
            $"foundation={foundationCount}, publicFoundation={publicFoundationCount}, " +
            $"runwayFoundation={runwayFoundationCount}.");
    }

    private void LogDoorFloodDiagnostics()
    {
        IReadOnlyList<PlacedBuilding> buildings = PlacedBuilding.ActiveBuildings;
        for (int i = 0; i < buildings.Count; i++)
        {
            PlacedBuilding building = buildings[i];
            if (building == null || !building.IsEdgeBuilding)
                continue;

            DoorAccessController door = building.GetComponent<DoorAccessController>();
            if (door == null || (!door.OneWay && !door.NoAccess))
                continue;

            int length = Mathf.Max(1, building.EdgeLength);
            for (int segment = 0; segment < length; segment++)
            {
                Vector2Int edgeCell = building.Origin;
                if (building.EdgeDirection == EdgeDirection.Horizontal)
                    edgeCell.x += segment;
                else
                    edgeCell.y += segment;

                Vector2Int positiveFrom;
                Vector2Int positiveTo;
                int edgeIndex;
                bool positiveBlocked;
                bool negativeBlocked;
                if (building.EdgeDirection == EdgeDirection.Horizontal)
                {
                    positiveFrom = new Vector2Int(edgeCell.x, edgeCell.y - 1);
                    positiveTo = edgeCell;
                    edgeIndex = edgeCell.y * gridWidth + edgeCell.x;
                    if (edgeIndex < 0 || edgeIndex >= horizontalPositiveBlockedEdges.Length)
                        continue;
                    positiveBlocked = horizontalPositiveBlockedEdges[edgeIndex];
                    negativeBlocked = horizontalNegativeBlockedEdges[edgeIndex];
                }
                else
                {
                    positiveFrom = new Vector2Int(edgeCell.x - 1, edgeCell.y);
                    positiveTo = edgeCell;
                    edgeIndex = edgeCell.y * (gridWidth + 1) + edgeCell.x;
                    if (edgeIndex < 0 || edgeIndex >= verticalPositiveBlockedEdges.Length)
                        continue;
                    positiveBlocked = verticalPositiveBlockedEdges[edgeIndex];
                    negativeBlocked = verticalNegativeBlockedEdges[edgeIndex];
                }

                bool fromInGrid = gridManager.IsInsideGrid(positiveFrom);
                bool toInGrid = gridManager.IsInsideGrid(positiveTo);
                string fromState = fromInGrid
                    ? $"runway={criticalReachable[ToIndex(positiveFrom)]}, public={enclosedRoomReachable[ToIndex(positiveFrom)]}, surface={gridSurface.GetSurface(positiveFrom)}"
                    : "outside-grid";
                string toState = toInGrid
                    ? $"runway={criticalReachable[ToIndex(positiveTo)]}, public={enclosedRoomReachable[ToIndex(positiveTo)]}, surface={gridSurface.GetSurface(positiveTo)}"
                    : "outside-grid";

                Debug.Log(
                    $"[SecurityFlood] Door-side result '{building.name}' segment {segment + 1}/{length}, " +
                    $"edge={building.EdgeDirection} cell={edgeCell}, noAccess={door.NoAccess}, oneWay={door.OneWay}, " +
                    $"{positiveFrom}->{positiveTo}: blocked={positiveBlocked}, [{fromState}] -> [{toState}]; " +
                    $"{positiveTo}->{positiveFrom}: blocked={negativeBlocked}, [{toState}] -> [{fromState}].",
                    building);
            }
        }
    }

    private bool IsSecure(int x, int z)
    {
        return areas[ToIndex(x, z)] == SecurityArea.Secure;
    }

    private int ToIndex(Vector2Int cell)
    {
        return ToIndex(cell.x, cell.y);
    }

    private int ToIndex(int x, int z)
    {
        return z * gridWidth + x;
    }
}
