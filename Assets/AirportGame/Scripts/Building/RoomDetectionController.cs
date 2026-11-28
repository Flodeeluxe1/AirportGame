
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class RoomDetectionController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    public event Action RoomsChanged;

    [Serializable]
    public class DetectedRoom
    {
        public List<Vector2Int> cells = new List<Vector2Int>();

        public int CellCount => cells.Count;

        public Vector2 Center
        {
            get
            {
                if (cells.Count == 0)
                    return Vector2.zero;

                Vector2 total = Vector2.zero;

                foreach (Vector2Int cell in cells)
                {
                    total += new Vector2(
                        cell.x + 0.5f,
                        cell.y + 0.5f
                    );
                }

                return total / cells.Count;
            }
        }
    }

    [Header("Grid References")]
    [SerializeField] private GridManager gridManager;
    [SerializeField] private GridSurface gridSurface;
    [SerializeField] private EdgeOccupancy edgeOccupancy;

    [Header("Detection")]
    [SerializeField]
    private bool logRoomChanges = true;

    private readonly List<DetectedRoom> detectedRooms =
        new List<DetectedRoom>();

    private bool isDirty = true;
    private bool hasCompletedInitialRefresh;
    private Coroutine pendingRefresh;

    // Canonical room labels avoid allocating and sorting coordinate strings
    // every time the room layout is refreshed.
    private int[] previousRoomLabels;
    private int[] currentRoomLabels;
    private int previousRoomGridWidth = -1;
    private int previousRoomGridHeight = -1;

    // Reused enclosure lookup avoids rebuilding a HashSet for every component.
    private readonly HashSet<Vector2Int> enclosureRoomCells =
        new HashSet<Vector2Int>();

    // Reused working set populated from GridSurface's maintained foundation index.
    private readonly HashSet<Vector2Int> remainingFloor =
        new HashSet<Vector2Int>();

    // Reused flood-fill storage. Queue entries are flat grid cell indices.
    private int[] floodQueue;
    private int floodQueueCapacity;
    private readonly List<Vector2Int> componentBuffer =
        new List<Vector2Int>();

    private static readonly Vector2Int[] CardinalDirections =
    {
        Vector2Int.up,
        Vector2Int.down,
        Vector2Int.left,
        Vector2Int.right
    };

    public IReadOnlyList<DetectedRoom> Rooms => detectedRooms;

    public int RoomCount => detectedRooms.Count;

    private void Awake()
    {
        ResolveReferences();
    }

    private void OnEnable()
    {
        ResolveReferences();

        if (gridSurface != null)
            gridSurface.FoundationSurfaceChanged += HandleGridChanged;

        if (edgeOccupancy != null)
            edgeOccupancy.OccupancyChanged += HandleGridChanged;

        MarkRoomsDirty();
    }

    private void Start()
    {
        RefreshRooms();
    }

    private void OnDisable()
    {
        if (gridSurface != null)
            gridSurface.FoundationSurfaceChanged -= HandleGridChanged;

        if (edgeOccupancy != null)
            edgeOccupancy.OccupancyChanged -= HandleGridChanged;

        if (pendingRefresh != null)
        {
            StopCoroutine(pendingRefresh);
            pendingRefresh = null;
        }
    }

    private void HandleGridChanged()
    {
        MarkRoomsDirty();
    }

    private void MarkRoomsDirty()
    {
        isDirty = true;

        if (isActiveAndEnabled && pendingRefresh == null)
            pendingRefresh = StartCoroutine(RefreshAfterGridChanges());
    }

    private IEnumerator RefreshAfterGridChanges()
    {
        // Many cells can change during one placement or demolition action.
        // Wait one frame so the complete edit is applied before scanning.
        yield return null;

        pendingRefresh = null;
        RefreshRooms();
    }

    private void ResolveReferences()
    {
        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (gridSurface == null && gridManager != null)
        {
            gridSurface =
                gridManager.GetComponent<GridSurface>();
        }

        if (edgeOccupancy == null)
        {
            edgeOccupancy =
                FindAnyObjectByType<EdgeOccupancy>();
        }
    }

    [ContextMenu("Refresh Rooms")]
    private void ForceRefreshRooms()
    {
        isDirty = true;
        RefreshRooms();
    }

    public void RefreshRooms()
    {
        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        long floorScanMsStart = 0;
        long componentFloodMs = 0;
        long enclosureMs = 0;
        long finalizationMs = 0;
        int scannedCells = 0;
        int componentCount = 0;
        bool shouldRecordPerformance = false;
        try
        {
        if (!isDirty && hasCompletedInitialRefresh)
            return;

        shouldRecordPerformance = true;

        if (pendingRefresh != null)
        {
            StopCoroutine(pendingRefresh);
            pendingRefresh = null;
        }

        ResolveReferences();

        detectedRooms.Clear();

        if (gridManager == null ||
            gridSurface == null ||
            edgeOccupancy == null)
        {
            LogWarning(
                "RoomDetectionController: Missing grid references."
            );

            return;
        }

        long stageStart = System.Diagnostics.Stopwatch.GetTimestamp();
        EnsureFloodQueueCapacity();
        remainingFloor.Clear();

        foreach (Vector2Int cell in gridSurface.FoundationCells)
        {
            scannedCells++;
            remainingFloor.Add(cell);
        }
        floorScanMsStart = System.Diagnostics.Stopwatch.GetTimestamp() - stageStart;

        while (remainingFloor.Count > 0)
        {
            stageStart = System.Diagnostics.Stopwatch.GetTimestamp();
            Vector2Int start = default;

            foreach (Vector2Int cell in remainingFloor)
            {
                start = cell;
                break;
            }

            CollectRoomComponent(start);
            componentFloodMs += System.Diagnostics.Stopwatch.GetTimestamp() - stageStart;
            componentCount++;

            if (componentBuffer.Count == 0)
                break;

            stageStart = System.Diagnostics.Stopwatch.GetTimestamp();
            bool enclosed = IsEnclosed(componentBuffer);
            enclosureMs += System.Diagnostics.Stopwatch.GetTimestamp() - stageStart;

            if (enclosed)
            {
                DetectedRoom room = new DetectedRoom();
                room.cells.AddRange(componentBuffer);
                detectedRooms.Add(room);
            }
        }

        stageStart = System.Diagnostics.Stopwatch.GetTimestamp();
        detectedRooms.Sort(
            (a, b) => b.CellCount.CompareTo(a.CellCount)
        );

        bool roomLayoutChanged = HasRoomLayoutChanged();

        if (logRoomChanges && roomLayoutChanged)
        {
            Log(
                $"RoomDetectionController: Found " +
                $"{detectedRooms.Count} enclosed room(s). " +
                $"Floor cells: {CountDetectedCells()}."
            );
        }

        StoreCurrentRoomLayout();
        isDirty = false;
        hasCompletedInitialRefresh = true;

        // Boundary edits can change room validity (for example, wall to
        // door) without changing the room's cell signature.
        RoomsChanged?.Invoke();
        finalizationMs = System.Diagnostics.Stopwatch.GetTimestamp() - stageStart;

        }
        finally
        {
            if (shouldRecordPerformance)
            {
                PerformanceMonitoringManager.RecordRoomDetection(
                    (System.Diagnostics.Stopwatch.GetTimestamp() - performanceTimingStart) *
                        1000.0 / System.Diagnostics.Stopwatch.Frequency,
                    floorScanMsStart * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                    componentFloodMs * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                    enclosureMs * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                    finalizationMs * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                    scannedCells,
                    componentCount,
                    detectedRooms.Count);
            }

            PerformanceMonitoringManager.RecordTrackedMethod("RoomDetectionController.RefreshRooms", performanceTimingStart);
        }
    }

    private void EnsureFloodQueueCapacity()
    {
        int requiredCapacity = gridManager.Width * gridManager.Height;
        if (floodQueue != null && floodQueueCapacity >= requiredCapacity)
            return;

        floodQueueCapacity = requiredCapacity;
        floodQueue = new int[floodQueueCapacity];
    }

    private void CollectRoomComponent(Vector2Int start)
    {
        componentBuffer.Clear();

        if (!remainingFloor.Remove(start))
            return;

        int width = gridManager.Width;
        int head = 0;
        int tail = 0;
        floodQueue[tail++] = start.x + start.y * width;

        while (head < tail)
        {
            int currentIndex = floodQueue[head++];
            int currentX = currentIndex % width;
            int currentY = currentIndex / width;
            Vector2Int current = new Vector2Int(currentX, currentY);
            componentBuffer.Add(current);

            Vector2Int neighbor;
            GridEdge sharedEdge;

            // Up
            neighbor = new Vector2Int(currentX, currentY + 1);
            if (remainingFloor.Contains(neighbor))
            {
                sharedEdge = new GridEdge(
                    current + Vector2Int.up, EdgeDirection.Horizontal);
                if (!IsValidBoundary(sharedEdge) && remainingFloor.Remove(neighbor))
                    floodQueue[tail++] = currentIndex + width;
            }

            // Down
            neighbor = new Vector2Int(currentX, currentY - 1);
            if (remainingFloor.Contains(neighbor))
            {
                sharedEdge = new GridEdge(current, EdgeDirection.Horizontal);
                if (!IsValidBoundary(sharedEdge) && remainingFloor.Remove(neighbor))
                    floodQueue[tail++] = currentIndex - width;
            }

            // Left
            neighbor = new Vector2Int(currentX - 1, currentY);
            if (remainingFloor.Contains(neighbor))
            {
                sharedEdge = new GridEdge(current, EdgeDirection.Vertical);
                if (!IsValidBoundary(sharedEdge) && remainingFloor.Remove(neighbor))
                    floodQueue[tail++] = currentIndex - 1;
            }

            // Right
            neighbor = new Vector2Int(currentX + 1, currentY);
            if (remainingFloor.Contains(neighbor))
            {
                sharedEdge = new GridEdge(
                    current + Vector2Int.right, EdgeDirection.Vertical);
                if (!IsValidBoundary(sharedEdge) && remainingFloor.Remove(neighbor))
                    floodQueue[tail++] = currentIndex + 1;
            }
        }
    }

    private bool IsEnclosed(List<Vector2Int> component)
    {
        enclosureRoomCells.Clear();
        foreach (Vector2Int cell in component)
            enclosureRoomCells.Add(cell);

        foreach (Vector2Int cell in component)
        {
            for (int i = 0; i < CardinalDirections.Length; i++)
            {
                Vector2Int direction = CardinalDirections[i];
                Vector2Int neighbor = cell + direction;
                // Edges between cells in this same connected component
                // are interior; their occupancy cannot affect enclosure.
                // Check membership first to avoid unnecessary edge lookups.
                if (enclosureRoomCells.Contains(neighbor))
                    continue;

                // Every edge exposed to another component or outside the
                // room must be occupied by a wall or door.
                if (!IsValidBoundary(GetSharedEdge(cell, direction)))
                    return false;
            }
        }

        return component.Count > 0;
    }

    private GridEdge GetSharedEdge(
        Vector2Int cell,
        Vector2Int direction)
    {
        if (direction == Vector2Int.down)
        {
            return new GridEdge(
                cell,
                EdgeDirection.Horizontal
            );
        }

        if (direction == Vector2Int.up)
        {
            return new GridEdge(
                cell + Vector2Int.up,
                EdgeDirection.Horizontal
            );
        }

        if (direction == Vector2Int.left)
        {
            return new GridEdge(
                cell,
                EdgeDirection.Vertical
            );
        }

        // Right edge
        return new GridEdge(
            cell + Vector2Int.right,
            EdgeDirection.Vertical
        );
    }

    private bool IsValidBoundary(GridEdge edge)
    {
        if (!edgeOccupancy.TryGetOccupant(
                edge,
                out GameObject boundaryObject))
        {
            return false;
        }

        if (boundaryObject == null)
            return false;

        PlacedBuilding placedBuilding =
            boundaryObject.GetComponent<PlacedBuilding>();

        if (placedBuilding == null ||
            placedBuilding.Definition == null)
        {
            return false;
        }

        BuildCategory category =
            placedBuilding.Definition.category;

        return category == BuildCategory.Wall ||
               category == BuildCategory.Door;
    }

    private int CountDetectedCells()
    {
        int total = 0;

        foreach (DetectedRoom room in detectedRooms)
            total += room.CellCount;

        return total;
    }

    private bool EnsureRoomLayoutBuffers()
    {
        int width = gridManager.Width;
        int height = gridManager.Height;
        int cellCount = width * height;

        if (previousRoomGridWidth == width &&
            previousRoomGridHeight == height &&
            previousRoomLabels != null &&
            previousRoomLabels.Length == cellCount)
        {
            return false;
        }

        previousRoomGridWidth = width;
        previousRoomGridHeight = height;
        previousRoomLabels = new int[cellCount];
        currentRoomLabels = new int[cellCount];
        return true;
    }

    private bool HasRoomLayoutChanged()
    {
        bool dimensionsChanged = EnsureRoomLayoutBuffers();
        Array.Clear(currentRoomLabels, 0, currentRoomLabels.Length);

        foreach (DetectedRoom room in detectedRooms)
        {
            if (room.cells.Count == 0)
                continue;

            int roomLabel = int.MaxValue;
            foreach (Vector2Int cell in room.cells)
            {
                int index = cell.x + cell.y * previousRoomGridWidth;
                if (index < roomLabel)
                    roomLabel = index;
            }

            // The smallest linear cell index uniquely identifies this room.
            roomLabel++;

            foreach (Vector2Int cell in room.cells)
            {
                int index = cell.x + cell.y * previousRoomGridWidth;
                currentRoomLabels[index] = roomLabel;
            }
        }

        if (!hasCompletedInitialRefresh || dimensionsChanged)
            return true;

        for (int i = 0; i < currentRoomLabels.Length; i++)
        {
            if (currentRoomLabels[i] != previousRoomLabels[i])
                return true;
        }

        return false;
    }

    private void StoreCurrentRoomLayout()
    {
        Array.Copy(currentRoomLabels, previousRoomLabels, currentRoomLabels.Length);
    }

    public bool TryGetRoomAt(
        Vector2Int cell,
        out DetectedRoom foundRoom)
    {
        foreach (DetectedRoom room in detectedRooms)
        {
            if (room.cells.Contains(cell))
            {
                foundRoom = room;
                return true;
            }
        }

        foundRoom = null;
        return false;
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}
