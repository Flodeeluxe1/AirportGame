using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public enum RoomPurpose
{
    None,
    FlightSchool,
    CEOOffice,
    CFOOffice,
    PilotsLounge
}

public enum RoomEnvironmentEffectMode
{
    Additive,
    SetTo100
}

public class RoomPurposeController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    public event System.Action AssignmentsChanged;

    [Header("References")]
    [SerializeField] private Camera mainCamera;
    [SerializeField] private GridManager gridManager;
    [SerializeField] private GridSurface gridSurface;
    [SerializeField] private EdgeOccupancy edgeOccupancy;
    [SerializeField] private RoomDetectionController roomDetection;
    [SerializeField] private BuildController buildController;
    [SerializeField] private RoomInfoPanelUIController infoPanel;
    [SerializeField] private DoorInfoPanelUIController doorInfoPanel;
    [SerializeField] private BoardingDeskInfoPanelUIController boardingDeskPanel;

    [Header("Flight School Rules")]
    [SerializeField, Min(1)] private int minimumFoundationCells = 20;

    [Header("Pilots Lounge Environment")]
    [SerializeField] private RoomEnvironmentEffectMode pilotsLoungeEnvironmentMode =
        RoomEnvironmentEffectMode.Additive;
    [SerializeField, Range(0f, 100f)] private float pilotsLoungeEnvironmentBonus = 25f;

    [Header("Input")]
    [SerializeField, Min(0.1f)] private float doubleClickSeconds = 0.35f;

    private readonly Dictionary<Vector2Int, RoomPurpose> assignments =
        new Dictionary<Vector2Int, RoomPurpose>();

    private readonly Dictionary<Vector2Int, RoomPurpose> roomPurposeByCell =
        new Dictionary<Vector2Int, RoomPurpose>();

    private bool roomEnvironmentCacheDirty = true;

    // Room-level access results are shared by every decision made by the
    // same pedestrian profile, avoiding repeated boundary/door checks.
    private readonly Dictionary<Vector2Int, RoomDetectionController.DetectedRoom> roomByCell =
        new Dictionary<Vector2Int, RoomDetectionController.DetectedRoom>();
    private readonly Dictionary<EntityId, Dictionary<Vector2Int, bool>> roomAccessCache =
        new Dictionary<EntityId, Dictionary<Vector2Int, bool>>();
    private bool roomAccessLookupDirty = true;

    private Vector2Int previousClickCell;
    private float previousClickTime = -10f;

    public int MinimumFoundationCells => minimumFoundationCells;

    private void Awake()
    {
        ResolveReferences();
    }

    private void OnEnable()
    {
        ResolveReferences();

        if (roomDetection != null)
            roomDetection.RoomsChanged += HandleRoomLayoutChanged;

        DoorAccessController.AccessRulesChanged += HandleDoorAccessRulesChanged;
    }

    private void OnDisable()
    {
        if (roomDetection != null)
            roomDetection.RoomsChanged -= HandleRoomLayoutChanged;

        DoorAccessController.AccessRulesChanged -= HandleDoorAccessRulesChanged;
    }

    private void HandleRoomLayoutChanged()
    {
        roomEnvironmentCacheDirty = true;
        roomAccessLookupDirty = true;
        roomAccessCache.Clear();
        EnvironmentScoreCalculator.NotifyRoomEnvironmentChanged();
    }

    private void HandleDoorAccessRulesChanged()
    {
        roomAccessCache.Clear();
    }

    /// <summary>
    /// Returns whether a pedestrian may enter the enclosed room containing
    /// this position. A room with multiple doors is accessible when at least
    /// one door permits passage. Rooms without doors remain accessible.
    /// </summary>
    public bool IsPositionAccessibleToPedestrian(
        Vector3 worldPosition,
        PedestrianAccessProfile pedestrian)
    {
        ResolveReferences();
        if (gridManager == null)
            return true;

        return IsCellAccessibleToPedestrian(
            gridManager.WorldToGrid(worldPosition), pedestrian);
    }

    public bool IsCellAccessibleToPedestrian(
        Vector2Int cell,
        PedestrianAccessProfile pedestrian)
    {
        ResolveReferences();
        if (roomDetection == null)
            return true;

        roomDetection.RefreshRooms();
        RebuildRoomAccessLookupIfNeeded();

        if (!roomByCell.TryGetValue(cell, out var room) || room == null)
            return true;

        Vector2Int anchor = GetAnchor(room);
        EntityId profileId = pedestrian != null ? pedestrian.GetEntityId() : default;

        if (!roomAccessCache.TryGetValue(profileId, out var profileCache))
        {
            profileCache = new Dictionary<Vector2Int, bool>();
            roomAccessCache.Add(profileId, profileCache);
        }

        // A pedestrian already inside this room does not need to re-enter
        // through its door merely to use another position in the same room.
        if (pedestrian != null)
        {
            Vector2Int currentCell =
                gridManager.WorldToGrid(pedestrian.transform.position);
            if (roomByCell.TryGetValue(currentCell, out var currentRoom) &&
                currentRoom != null && GetAnchor(currentRoom) == anchor)
            {
                // Do not cache this positional exception: after leaving the
                // room, the normal one-way entry check must run again.
                return true;
            }
        }

        if (profileCache.TryGetValue(anchor, out bool cachedAccess))
            return cachedAccess;

        bool canAccess = CanAccessRoomThroughAnyDoor(room, pedestrian);
        profileCache[anchor] = canAccess;
        return canAccess;
    }

    private void RebuildRoomAccessLookupIfNeeded()
    {
        if (!roomAccessLookupDirty)
            return;

        roomByCell.Clear();
        if (roomDetection != null)
        {
            foreach (RoomDetectionController.DetectedRoom room in roomDetection.Rooms)
            {
                if (room == null || room.cells == null)
                    continue;

                foreach (Vector2Int cell in room.cells)
                    roomByCell[cell] = room;
            }
        }

        roomAccessLookupDirty = false;
        roomAccessCache.Clear();
    }

    private bool CanAccessRoomThroughAnyDoor(
        RoomDetectionController.DetectedRoom room,
        PedestrianAccessProfile pedestrian)
    {
        bool foundDoor = false;

        foreach (Vector2Int cell in room.cells)
        {
            if (CanPassThroughDoorAtEdge(
                    new GridEdge(cell, EdgeDirection.Horizontal), cell, pedestrian,
                    ref foundDoor) ||
                CanPassThroughDoorAtEdge(
                    new GridEdge(cell + Vector2Int.up, EdgeDirection.Horizontal), cell, pedestrian,
                    ref foundDoor) ||
                CanPassThroughDoorAtEdge(
                    new GridEdge(cell, EdgeDirection.Vertical), cell, pedestrian,
                    ref foundDoor) ||
                CanPassThroughDoorAtEdge(
                    new GridEdge(cell + Vector2Int.right, EdgeDirection.Vertical), cell, pedestrian,
                    ref foundDoor))
            {
                return true;
            }
        }

        // No door means this room has no additional door-based restriction.
        return !foundDoor;
    }

    private bool CanPassThroughDoorAtEdge(
        GridEdge edge,
        Vector2Int roomCell,
        PedestrianAccessProfile pedestrian,
        ref bool foundDoor)
    {
        if (edgeOccupancy == null ||
            !edgeOccupancy.TryGetOccupant(edge, out GameObject boundaryObject) ||
            boundaryObject == null)
        {
            return false;
        }

        PlacedBuilding placed = boundaryObject.GetComponent<PlacedBuilding>();
        if (placed == null || placed.Definition == null ||
            placed.Definition.category != BuildCategory.Door)
        {
            return false;
        }

        foundDoor = true;
        DoorAccessController access =
            boundaryObject.GetComponent<DoorAccessController>();

        // Evaluate this as an entry crossing from outside into the room.
        // The pathfinder independently checks the exact direction for every
        // movement edge, including exits and routes that start inside.
        if (access == null)
            return true;

        Vector2Int firstSide = edge.cell;
        Vector2Int secondSide = edge.direction == EdgeDirection.Horizontal
            ? edge.cell + Vector2Int.down
            : edge.cell + Vector2Int.left;
        Vector2Int outsideCell = firstSide == roomCell ? secondSide : firstSide;
        return access.CanPass(pedestrian, outsideCell, roomCell);
    }

    public float ApplyRoomEnvironmentEffect(Vector3 worldPosition, float score)
    {
        ResolveReferences();

        if (gridManager == null || roomDetection == null)
            return score;

        roomDetection.RefreshRooms();

        if (roomEnvironmentCacheDirty)
            RebuildRoomEnvironmentCache();

        Vector2Int cell = gridManager.WorldToGrid(worldPosition);

        if (!roomPurposeByCell.TryGetValue(cell, out RoomPurpose purpose) ||
            purpose != RoomPurpose.PilotsLounge)
        {
            return score;
        }

        if (pilotsLoungeEnvironmentMode == RoomEnvironmentEffectMode.SetTo100)
            return 100f;

        return Mathf.Clamp(score + pilotsLoungeEnvironmentBonus, 0f, 100f);
    }

    public bool IsPositionInPilotsLounge(Vector3 worldPosition)
    {
        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
        ResolveReferences();

        if (gridManager == null || roomDetection == null)
            return false;

        roomDetection.RefreshRooms();

        if (roomEnvironmentCacheDirty)
            RebuildRoomEnvironmentCache();

        Vector2Int cell = gridManager.WorldToGrid(worldPosition);

        return roomPurposeByCell.TryGetValue(cell, out RoomPurpose purpose) &&
               purpose == RoomPurpose.PilotsLounge;
    
        }
        finally
        {
            PerformanceMonitoringManager.RecordTrackedMethod("IsPositionInPilotsLounge", performanceTimingStart);
        }
}

    private void RebuildRoomEnvironmentCache()
    {
        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
        roomPurposeByCell.Clear();

        if (roomDetection != null)
        {
            foreach (RoomDetectionController.DetectedRoom room in roomDetection.Rooms)
            {
                if (room == null || room.cells == null ||
                    GetAssignedPurpose(room) != RoomPurpose.PilotsLounge)
                {
                    continue;
                }

                foreach (Vector2Int cell in room.cells)
                    roomPurposeByCell[cell] = RoomPurpose.PilotsLounge;
            }
        }

        roomEnvironmentCacheDirty = false;
    
        }
        finally
        {
            PerformanceMonitoringManager.RecordTrackedMethod("RebuildRoomEnvironmentCache", performanceTimingStart);
        }
}

    private void Update()
    {
        if (BoardingDeskInfoPanelUIController.IsGateSelectionMode)
            return;

        if (Mouse.current == null ||
            !Mouse.current.leftButton.wasPressedThisFrame)
        {
            return;
        }

        Vector2 mousePosition = Mouse.current.position.ReadValue();

        // Do not interpret clicks on the information panel as world clicks.
        if ((infoPanel != null &&
             infoPanel.IsPointerOverPanel(mousePosition)) ||
            (doorInfoPanel != null &&
             doorInfoPanel.IsPointerOverPanel(mousePosition)) ||
            (boardingDeskPanel != null &&
             boardingDeskPanel.IsPointerOverPanel(mousePosition)))
        {
            return;
        }

        if (buildController != null && buildController.IsBuilding)
            return;

        // Door double-clicks are handled by DoorInfoPanelUIController and
        // must not also open the room panel for the floor cell beneath them.
        if (IsDoorAtScreenPosition(mousePosition) ||
            (boardingDeskPanel != null &&
             boardingDeskPanel.IsBoardingDeskAtScreenPosition(mousePosition)))
            return;

        if (!TryGetMouseCell(out Vector2Int cell))
            return;

        float now = Time.unscaledTime;

        bool isDoubleClick =
            cell == previousClickCell &&
            now - previousClickTime <= doubleClickSeconds;

        previousClickCell = cell;
        previousClickTime = now;

        if (!isDoubleClick)
            return;

        if (roomDetection == null)
            return;

        roomDetection.RefreshRooms();

        if (!roomDetection.TryGetRoomAt(cell, out var room))
        {
            Log(
                "Room information: double-click a floor cell inside an enclosed room.");
            return;
        }

        if (infoPanel == null)
        {
            LogWarning(
                "RoomInfoPanelController is not assigned or found.");
            return;
        }

        if (doorInfoPanel != null)
            doorInfoPanel.ClosePanel();
        if (boardingDeskPanel != null)
            boardingDeskPanel.ClosePanel();

        infoPanel.OpenForRoom(room);
    }

    private bool IsDoorAtScreenPosition(Vector2 screenPosition)
    {
        if (mainCamera == null)
            return false;

        RaycastHit[] hits = BuildingPointerQuery.RaycastAllSorted(
            mainCamera.ScreenPointToRay(screenPosition),
            1000f,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.UseGlobal);

        for (int i = 0; i < hits.Length; i++)
        {
            PlacedBuilding building =
                hits[i].collider.GetComponentInParent<PlacedBuilding>();

            if (building == null || building.Definition == null)
                continue;

            return building.Definition.category == BuildCategory.Door;
        }

        return false;
    }

    private void ResolveReferences()
    {
        if (mainCamera == null)
            mainCamera = Camera.main;

        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (gridSurface == null && gridManager != null)
            gridSurface = gridManager.GetComponent<GridSurface>();

        if (edgeOccupancy == null)
            edgeOccupancy = FindAnyObjectByType<EdgeOccupancy>();

        if (roomDetection == null)
            roomDetection = FindAnyObjectByType<RoomDetectionController>();

        if (buildController == null)
            buildController = FindAnyObjectByType<BuildController>();

        if (infoPanel == null)
            infoPanel = FindAnyObjectByType<RoomInfoPanelUIController>();
        if (doorInfoPanel == null)
            doorInfoPanel = FindAnyObjectByType<DoorInfoPanelUIController>();
        if (boardingDeskPanel == null)
            boardingDeskPanel = FindAnyObjectByType<BoardingDeskInfoPanelUIController>();
    }

    private bool TryGetMouseCell(out Vector2Int cell)
    {
        cell = Vector2Int.zero;

        if (mainCamera == null ||
            gridManager == null ||
            Mouse.current == null)
        {
            return false;
        }

        Ray ray = mainCamera.ScreenPointToRay(
            Mouse.current.position.ReadValue());

        Plane gridPlane = new Plane(
            Vector3.up,
            gridManager.transform.position);

        if (!gridPlane.Raycast(ray, out float distance))
            return false;

        cell = gridManager.WorldToGrid(ray.GetPoint(distance));
        return gridManager.IsInsideGrid(cell);
    }

    private Vector2Int GetAnchor(
        RoomDetectionController.DetectedRoom room)
    {
        Vector2Int anchor = room.cells[0];

        foreach (Vector2Int cell in room.cells)
        {
            if (cell.x < anchor.x ||
                (cell.x == anchor.x && cell.y < anchor.y))
            {
                anchor = cell;
            }
        }

        return anchor;
    }

    public RoomPurpose GetAssignedPurpose(
        RoomDetectionController.DetectedRoom room)
    {
        if (room == null ||
            room.cells == null ||
            room.cells.Count == 0)
        {
            return RoomPurpose.None;
        }

        Vector2Int anchor = GetAnchor(room);

        return assignments.TryGetValue(anchor, out RoomPurpose purpose)
            ? purpose
            : RoomPurpose.None;
    }

    /// <summary>
    /// Returns true when at least one currently detected room is assigned
    /// to the requested office purpose and passes the existing office rules.
    /// </summary>
    public bool HasValidAssignedOffice(RoomPurpose purpose)
    {
        if (purpose != RoomPurpose.CEOOffice &&
            purpose != RoomPurpose.CFOOffice)
        {
            return false;
        }

        ResolveReferences();

        if (roomDetection == null)
            return false;

        roomDetection.RefreshRooms();

        foreach (RoomDetectionController.DetectedRoom room in roomDetection.Rooms)
        {
            if (room == null || GetAssignedPurpose(room) != purpose)
                continue;

            if (ValidateOffice(room, out _))
                return true;
        }

        return false;
    }

    public void AssignPurpose(
        RoomDetectionController.DetectedRoom room,
        RoomPurpose purpose)
    {
        if (room == null ||
            room.cells == null ||
            room.cells.Count == 0)
        {
            LogWarning("Cannot assign a purpose to an empty room.");
            return;
        }

        Vector2Int anchor = GetAnchor(room);

        if (purpose == RoomPurpose.None)
        {
            bool removed = assignments.Remove(anchor);
            if (removed)
            {
                roomEnvironmentCacheDirty = true;
                EnvironmentScoreCalculator.NotifyRoomEnvironmentChanged();
                AssignmentsChanged?.Invoke();
            }

            Log($"Room at {anchor} has no assigned purpose.");
            return;
        }

        // Assignment is allowed even if requirements are not yet met.
        // Validation controls operational status, not the ability to assign.
        bool assignmentChanged =
            !assignments.TryGetValue(anchor, out RoomPurpose previousPurpose) ||
            previousPurpose != purpose;

        assignments[anchor] = purpose;

        if (assignmentChanged)
        {
            roomEnvironmentCacheDirty = true;
            EnvironmentScoreCalculator.NotifyRoomEnvironmentChanged();
            AssignmentsChanged?.Invoke();
        }

        if (purpose == RoomPurpose.FlightSchool)
        {
            bool valid = ValidateFlightSchool(room, out string reason);

            Log(
                valid
                    ? $"Flight School assigned at {anchor}: VALID."
                    : $"Flight School assigned at {anchor}: INVALID — {reason}");
        }
        else if (purpose == RoomPurpose.CEOOffice ||
                 purpose == RoomPurpose.CFOOffice)
        {
            bool valid = ValidateOffice(room, out string reason);

            Log(
                valid
                    ? $"{purpose} assigned at {anchor}: VALID."
                    : $"{purpose} assigned at {anchor}: INVALID — {reason}");
        }
        else
        {
            Log($"Room at {anchor} assigned to {purpose}.");
        }
    }

    /// <summary>
    /// Creates serializable copies of the current room-purpose assignments.
    /// The room's minimum cell is used as its stable anchor.
    /// </summary>
    public List<RoomPurposeAssignmentSaveData> GetAssignmentsForSave()
    {
        List<RoomPurposeAssignmentSaveData> savedAssignments =
            new List<RoomPurposeAssignmentSaveData>();

        foreach (KeyValuePair<Vector2Int, RoomPurpose> assignment in assignments)
        {
            if (assignment.Value == RoomPurpose.None)
                continue;

            savedAssignments.Add(new RoomPurposeAssignmentSaveData
            {
                anchorX = assignment.Key.x,
                anchorZ = assignment.Key.y,
                purpose = (int)assignment.Value
            });
        }

        return savedAssignments;
    }

    /// <summary>
    /// Clears all room-purpose assignments.
    /// </summary>
    public void ClearAssignments()
    {
        bool hadAssignments = assignments.Count > 0;
        assignments.Clear();

        if (hadAssignments)
        {
            roomEnvironmentCacheDirty = true;
            EnvironmentScoreCalculator.NotifyRoomEnvironmentChanged();
            AssignmentsChanged?.Invoke();
        }

        previousClickCell = Vector2Int.zero;
        previousClickTime = -10f;

        Log("RoomPurposeController: Room-purpose assignments cleared.");
    }

    /// <summary>
    /// Restores assignments after the airport foundations and boundaries
    /// have been recreated and room detection has been refreshed.
    /// Each saved anchor must belong to a currently detected enclosed room.
    /// </summary>
    public void RestoreAssignments(
        List<RoomPurposeAssignmentSaveData> savedAssignments)
    {
        bool hadAssignments = assignments.Count > 0;
        assignments.Clear();
        ResolveReferences();

        if (roomDetection == null)
        {
            if (hadAssignments)
                roomEnvironmentCacheDirty = true;
                EnvironmentScoreCalculator.NotifyRoomEnvironmentChanged();
                AssignmentsChanged?.Invoke();

            LogWarning(
                "RoomPurposeController: Cannot restore room assignments " +
                "because RoomDetectionController was not found.");
            return;
        }

        roomDetection.RefreshRooms();

        if (savedAssignments == null || savedAssignments.Count == 0)
        {
            if (hadAssignments)
                roomEnvironmentCacheDirty = true;
                EnvironmentScoreCalculator.NotifyRoomEnvironmentChanged();
                AssignmentsChanged?.Invoke();

            Log(
                "RoomPurposeController: No saved room-purpose assignments to restore.");
            return;
        }

        int restoredCount = 0;

        foreach (RoomPurposeAssignmentSaveData saved in savedAssignments)
        {
            if (saved == null)
                continue;

            RoomPurpose purpose = (RoomPurpose)saved.purpose;

            if (purpose == RoomPurpose.None ||
                !System.Enum.IsDefined(typeof(RoomPurpose), purpose))
            {
                LogWarning(
                    $"RoomPurposeController: Skipped invalid saved room purpose " +
                    $"'{saved.purpose}' at ({saved.anchorX}, {saved.anchorZ}).");
                continue;
            }

            Vector2Int anchor = new Vector2Int(
                saved.anchorX,
                saved.anchorZ);

            RoomDetectionController.DetectedRoom matchedRoom = null;

            foreach (RoomDetectionController.DetectedRoom room in roomDetection.Rooms)
            {
                if (room == null ||
                    room.cells == null ||
                    room.cells.Count == 0)
                {
                    continue;
                }

                if (room.cells.Contains(anchor))
                {
                    matchedRoom = room;
                    break;
                }
            }

            if (matchedRoom == null)
            {
                LogWarning(
                    $"RoomPurposeController: Could not restore assignment " +
                    $"'{purpose}' at anchor {anchor}. No detected enclosed room " +
                    "contains that cell. The assignment was skipped.");
                continue;
            }

            Vector2Int currentAnchor = GetAnchor(matchedRoom);
            assignments[currentAnchor] = purpose;
            restoredCount++;

            if (purpose == RoomPurpose.FlightSchool)
            {
                bool valid = ValidateFlightSchool(
                    matchedRoom,
                    out string reason);

                Log(
                    valid
                        ? $"RoomPurposeController: Restored Flight School at " +
                          $"{currentAnchor}: VALID."
                        : $"RoomPurposeController: Restored Flight School at " +
                          $"{currentAnchor}: INVALID — {reason}");
            }
            else
            {
                Log(
                    $"RoomPurposeController: Restored '{purpose}' at {currentAnchor}.");
            }
        }

        if (hadAssignments || restoredCount > 0)
        {
            roomEnvironmentCacheDirty = true;
            EnvironmentScoreCalculator.NotifyRoomEnvironmentChanged();
            AssignmentsChanged?.Invoke();
        }

        Log(
            $"RoomPurposeController: Restored {restoredCount} of " +
            $"{savedAssignments.Count} saved room-purpose assignment(s).");
    }

    /// <summary>
    /// Returns all currently detected rooms assigned as Flight Schools.
    /// Validation is intentionally left to the caller so invalid assigned
    /// rooms remain visible and can become operational again after repairs.
    /// </summary>
    public List<RoomDetectionController.DetectedRoom> GetAssignedFlightSchoolRooms()
    {
        ResolveReferences();

        List<RoomDetectionController.DetectedRoom> result =
            new List<RoomDetectionController.DetectedRoom>();

        if (roomDetection == null)
            return result;

        roomDetection.RefreshRooms();

        foreach (RoomDetectionController.DetectedRoom room in roomDetection.Rooms)
        {
            if (room != null && IsFlightSchoolAssigned(room))
                result.Add(room);
        }

        return result;
    }

    public bool ValidateFlightSchool(
        RoomDetectionController.DetectedRoom room,
        out string reason)
    {
        if (!ValidateRoomStructure(room, out reason))
            return false;

        int seats = 0;

        HashSet<Vector2Int> roomCells =
            new HashSet<Vector2Int>(room.cells);

        PlacedBuilding[] placedBuildings =
            FindObjectsByType<PlacedBuilding>(
                FindObjectsInactive.Exclude);

        foreach (PlacedBuilding placed in placedBuildings)
        {
            if (placed == null || placed.Definition == null)
                continue;

            RoomFurnitureRole role =
                placed.Definition.roomFurnitureRole;

            if (role == RoomFurnitureRole.None)
                continue;

            if (!BuildingTouchesRoom(placed, roomCells))
                continue;

            if ((role & RoomFurnitureRole.Chair) != 0)
                seats++;
        }

        int wallBoards = CountWallBoardsOnBoundary(room);
        return ValidateFurnitureCounts(seats, wallBoards, out reason);
    }

    public bool ValidatePilotsLounge(
        RoomDetectionController.DetectedRoom room,
        out string reason)
    {
        if (room == null || room.cells == null || room.cells.Count == 0)
        {
            reason = "Room was not detected.";
            return false;
        }

        if (!HasDoor(room))
        {
            reason = "Needs at least one door on its boundary.";
            return false;
        }

        reason = "";
        return true;
    }

    public bool ValidateOffice(
        RoomDetectionController.DetectedRoom room,
        out string reason)
    {
        if (room == null || room.cells == null || room.cells.Count == 0)
        {
            reason = "Room was not detected.";
            return false;
        }

        if (!HasDoor(room))
        {
            reason = "Needs at least one door on its boundary.";
            return false;
        }

        int desks = 0;
        int chairs = 0;
        int computers = 0;
        int printers = 0;

        HashSet<Vector2Int> roomCells =
            new HashSet<Vector2Int>(room.cells);

        PlacedBuilding[] placedBuildings =
            FindObjectsByType<PlacedBuilding>(
                FindObjectsInactive.Exclude);

        foreach (PlacedBuilding placed in placedBuildings)
        {
            if (placed == null || placed.Definition == null)
                continue;

            RoomFurnitureRole role =
                placed.Definition.roomFurnitureRole;

            if (!BuildingTouchesRoom(placed, roomCells))
                continue;

            if ((role & RoomFurnitureRole.Desk) != 0)
                desks++;

            if ((role & RoomFurnitureRole.Chair) != 0)
                chairs++;

            if ((role & RoomFurnitureRole.Computer) != 0)
                computers++;

            if ((role & RoomFurnitureRole.Printer) != 0)
                printers++;
        }

        if (desks < 1)
        {
            reason = "Needs at least one desk or office table.";
            return false;
        }

        if (chairs < 1)
        {
            reason = "Needs at least one chair.";
            return false;
        }

        if (computers < 1)
        {
            reason = "Needs at least one computer.";
            return false;
        }

        if (printers < 1)
        {
            reason = "Needs at least one printer.";
            return false;
        }

        reason = "";
        return true;
    }

    public bool ValidateFlightSchool(
        RoomDetectionController.DetectedRoom room,
        int studentSeats,
        int wallBoards,
        out string reason)
    {
        if (!ValidateRoomStructure(room, out reason))
            return false;

        return ValidateFurnitureCounts(
            studentSeats,
            wallBoards,
            out reason);
    }

    private bool ValidateRoomStructure(
        RoomDetectionController.DetectedRoom room,
        out string reason)
    {
        reason = "";

        if (room == null || room.cells == null)
        {
            reason = "Room was not detected.";
            return false;
        }

        if (room.CellCount < minimumFoundationCells)
        {
            reason =
                $"Needs at least {minimumFoundationCells} foundation cells; found {room.CellCount}.";
            return false;
        }

        if (!HasDoor(room))
        {
            reason = "Needs at least one door on its boundary.";
            return false;
        }

        return true;
    }

    private bool ValidateFurnitureCounts(
        int seats,
        int wallBoards,
        out string reason)
    {
        reason = "";

        if (seats < 1)
        {
            reason = "Needs at least one chair.";
            return false;
        }

        if (wallBoards < 1)
        {
            reason = "Needs at least one wall board.";
            return false;
        }

        return true;
    }

    private bool BuildingTouchesRoom(
        PlacedBuilding building,
        HashSet<Vector2Int> roomCells)
    {
        if (building.IsSurfacePlaced)
        {
            building = building.SupportingSurface;

            if (building == null)
                return false;
        }

        if (building.IsEdgeBuilding)
            return false;

        for (int x = 0; x < Mathf.Max(1, building.Width); x++)
        {
            for (int z = 0; z < Mathf.Max(1, building.Depth); z++)
            {
                Vector2Int cell =
                    building.Origin + new Vector2Int(x, z);

                if (roomCells.Contains(cell))
                    return true;
            }
        }

        return false;
    }

    public int CountWallBoardsOnBoundary(
        RoomDetectionController.DetectedRoom room)
    {
        if (room == null || room.cells == null || room.cells.Count == 0)
            return 0;

        HashSet<GridEdge> roomBoundaryEdges = new HashSet<GridEdge>();
        Vector2Int[] directions =
        {
            Vector2Int.up,
            Vector2Int.down,
            Vector2Int.left,
            Vector2Int.right
        };

        foreach (Vector2Int cell in room.cells)
        {
            foreach (Vector2Int direction in directions)
            {
                if (room.cells.Contains(cell + direction))
                    continue;

                roomBoundaryEdges.Add(GetSharedEdge(cell, direction));
            }
        }

        HashSet<PlacedBuilding> countedBoards =
            new HashSet<PlacedBuilding>();

        PlacedBuilding[] placedBuildings =
            FindObjectsByType<PlacedBuilding>(
                FindObjectsInactive.Exclude);

        foreach (PlacedBuilding placed in placedBuildings)
        {
            if (placed == null || placed.Definition == null ||
                !placed.Definition.isWallMounted ||
                (placed.Definition.roomFurnitureRole &
                 RoomFurnitureRole.WallBoard) == 0)
            {
                continue;
            }

            int edgeLength = Mathf.Max(1, placed.EdgeLength);

            for (int i = 0; i < edgeLength; i++)
            {
                Vector2Int edgeCell = placed.Origin;

                if (placed.EdgeDirection == EdgeDirection.Horizontal)
                    edgeCell += Vector2Int.right * i;
                else
                    edgeCell += Vector2Int.up * i;

                GridEdge mountedEdge =
                    new GridEdge(edgeCell, placed.EdgeDirection);

                if (roomBoundaryEdges.Contains(mountedEdge))
                {
                    countedBoards.Add(placed);
                    break;
                }
            }
        }

        return countedBoards.Count;
    }

    public bool HasDoor(
        RoomDetectionController.DetectedRoom room)
    {
        if (edgeOccupancy == null)
            return false;

        Vector2Int[] directions =
        {
            Vector2Int.up,
            Vector2Int.down,
            Vector2Int.left,
            Vector2Int.right
        };

        foreach (Vector2Int cell in room.cells)
        {
            foreach (Vector2Int direction in directions)
            {
                Vector2Int neighbor = cell + direction;

                // Internal edges do not count as room entrances.
                if (room.cells.Contains(neighbor))
                    continue;

                GridEdge edge = GetSharedEdge(cell, direction);

                if (!edgeOccupancy.TryGetOccupant(
                        edge, out GameObject boundary))
                {
                    continue;
                }

                if (boundary == null)
                    continue;

                PlacedBuilding placed =
                    boundary.GetComponent<PlacedBuilding>();

                if (placed == null || placed.Definition == null)
                    continue;

                if (placed.Definition.category == BuildCategory.Door)
                    return true;
            }
        }

        return false;
    }

    private GridEdge GetSharedEdge(
        Vector2Int cell,
        Vector2Int direction)
    {
        if (direction == Vector2Int.down)
            return new GridEdge(cell, EdgeDirection.Horizontal);

        if (direction == Vector2Int.up)
        {
            return new GridEdge(
                cell + Vector2Int.up,
                EdgeDirection.Horizontal);
        }

        if (direction == Vector2Int.left)
            return new GridEdge(cell, EdgeDirection.Vertical);

        return new GridEdge(
            cell + Vector2Int.right,
            EdgeDirection.Vertical);
    }

    public bool IsFlightSchoolAssigned(
        RoomDetectionController.DetectedRoom room)
    {
        return GetAssignedPurpose(room) == RoomPurpose.FlightSchool;
    }

    public bool IsFlightSchoolValid(
        RoomDetectionController.DetectedRoom room)
    {
        return IsFlightSchoolAssigned(room) &&
               ValidateFlightSchool(room, out _);
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}