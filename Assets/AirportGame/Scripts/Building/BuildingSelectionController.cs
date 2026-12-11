
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public class BuildingSelectionController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    [Header("References")]
    [SerializeField] private Camera mainCamera;
    [SerializeField] private GridManager gridManager;
    [SerializeField] private GridOccupancy gridOccupancy;
    [SerializeField] private EdgeOccupancy edgeOccupancy;
    [SerializeField] private GridSurface gridSurface;
    [SerializeField] private BuildController buildController;
    [SerializeField] private CellBuildingMoveController moveController;
    [SerializeField] private FloorFinishPainter floorFinishPainter;
    [SerializeField] private WallFinishPainter wallFinishPainter;
    [SerializeField] private DoorInfoPanelUIController doorInfoPanel;

    [Header("Foundation Selection")]
    [SerializeField] private FoundationTilemapController foundationTilemapController;

    [Header("Road Selection")]
    [SerializeField] private RoadNetwork roadNetwork;
    [SerializeField] private RoadTilemapController roadTilemapController;
    [SerializeField] private RoadModuleRuleManager roadModuleRuleManager;

    [Header("Taxiway Selection")]
    [SerializeField] private TaxiwayNetwork taxiwayNetwork;
    [SerializeField] private TaxiwayPrefabRuleManager taxiwayPrefabRuleManager;

    [Header("Pipeline Selection")]
    [SerializeField] private PipelinePrefabRuleManager pipelinePrefabRuleManager;

    [Header("Selection Highlight")]
    [SerializeField]
    private Color highlightColor = new Color(0.1f, 0.85f, 1f, 0.45f);

    [Header("Wall Highlight")]
    [SerializeField]
    private Color wallHighlightColor = new Color(0.1f, 0.85f, 1f, 1f);

    [Range(0f, 1f)]
    [SerializeField] private float wallHighlightStrength = 0.75f;

    [Header("Selection Box")]
    [SerializeField]
    private Color selectionBoxColor = new Color(0.1f, 0.85f, 1f, 0.15f);

    [SerializeField]
    private Color selectionBorderColor = new Color(0.1f, 0.85f, 1f, 0.9f);

    private readonly List<GameObject> selectedObjects =
        new List<GameObject>();

    private readonly HashSet<Vector2Int> selectedRoadCells =
        new HashSet<Vector2Int>();

    private readonly HashSet<Vector2Int> selectedTaxiwayCells =
        new HashSet<Vector2Int>();

    private readonly HashSet<Vector2Int> selectedPipelineCells =
        new HashSet<Vector2Int>();

    private BuildingSelectionVisualController visualController;

    private bool isDragging;
    private bool hasValidDragStart;
    private bool mouseDownOnCellBuilding;
    private bool deleteSelectionMode;
    private bool floorFinishInputSuppressed;
    private bool buildInputSuppressed;
    private bool isWallFencePaintSelection;
    private BuildCategory wallFencePaintCategory;
    private PlacedBuilding wallFenceDragStartBuilding;
    private Vector2 wallFencePaintDirection;
    private bool wallFenceIsRetracingPath;
    private readonly List<Vector2> wallFencePaintPath = new List<Vector2>();
    private readonly List<GameObject> wallFencePaintSelectedObjects = new List<GameObject>();
    private const float WALL_FENCE_PATH_SAMPLE_SPACING = 8f;
    private const float WALL_FENCE_RETRACE_TOLERANCE = 16f;

    private Vector2 dragStartScreenPosition;
    private Vector2 dragCurrentScreenPosition;

    private Vector2Int dragStartGridPosition;
    private Vector2Int dragCurrentGridPosition;

    private const float DRAG_THRESHOLD = 8f;

    private void Awake()
    {
        if (gridSurface == null && gridManager != null)
            gridSurface = gridManager.GetComponent<GridSurface>();

        if (moveController == null)
            moveController = FindAnyObjectByType<CellBuildingMoveController>();

        if (floorFinishPainter == null)
            floorFinishPainter = FindAnyObjectByType<FloorFinishPainter>();

        if (wallFinishPainter == null)
            wallFinishPainter = FindAnyObjectByType<WallFinishPainter>();

        if (foundationTilemapController == null)
        {
            foundationTilemapController =
                FindAnyObjectByType<FoundationTilemapController>();
        }

        if (roadNetwork == null)
            roadNetwork = FindAnyObjectByType<RoadNetwork>();

        if (roadModuleRuleManager == null)
        {
            roadModuleRuleManager =
                FindAnyObjectByType<RoadModuleRuleManager>();
        }

        if (roadTilemapController == null)
            roadTilemapController = FindAnyObjectByType<RoadTilemapController>();

        if (taxiwayNetwork == null)
            taxiwayNetwork = FindAnyObjectByType<TaxiwayNetwork>();

        if (taxiwayPrefabRuleManager == null)
        {
            taxiwayPrefabRuleManager =
                FindAnyObjectByType<TaxiwayPrefabRuleManager>();
        }

        if (pipelinePrefabRuleManager == null)
            pipelinePrefabRuleManager = FindAnyObjectByType<PipelinePrefabRuleManager>();
        if (doorInfoPanel == null)
            doorInfoPanel = FindAnyObjectByType<DoorInfoPanelUIController>();

        visualController = new BuildingSelectionVisualController(
            gridManager,
            gridSurface,
            highlightColor,
            wallHighlightColor,
            wallHighlightStrength,
            selectionBoxColor,
            selectionBorderColor,
            message => LogError(message));
        visualController.Initialize();
    }

    public void BeginDeleteSelectionMode()
    {
        if (buildController != null && buildController.IsBuilding)
            buildController.CancelBuilding();

        deleteSelectionMode = true;
        isDragging = false;
        hasValidDragStart = false;
        mouseDownOnCellBuilding = false;

        ClearSelection();

        Log(
            "Delete mode active. Drag to select buildings, foundations, " +
            "roads and taxiways, then press Delete or Backspace."
        );
    }

    private void Update()
    {
        if (BoardingDeskInfoPanelUIController.IsGateSelectionMode)
        {
            isDragging = false;
            hasValidDragStart = false;
            mouseDownOnCellBuilding = false;
            HideSelectionVisuals();
            return;
        }

        // Floor and wall painting use the same mouse drag as building selection.
        // Suppress selection input and remove any existing wall tint while painting.
        bool finishPaintingActive =
            (floorFinishPainter != null && floorFinishPainter.IsActive) ||
            (wallFinishPainter != null && wallFinishPainter.IsActive);

        if (finishPaintingActive)
        {
            if (!floorFinishInputSuppressed)
            {
                ClearSelection();
                HideSelectionVisuals();
                isDragging = false;
                hasValidDragStart = false;
                mouseDownOnCellBuilding = false;
                floorFinishInputSuppressed = true;
            }

            return;
        }

        floorFinishInputSuppressed = false;
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;

        if (keyboard == null || mouse == null)
            return;

        if (doorInfoPanel != null &&
            doorInfoPanel.IsPointerOverPanel(mouse.position.ReadValue()))
        {
            if (mouse.leftButton.wasPressedThisFrame ||
                mouse.leftButton.wasReleasedThisFrame)
            {
                isDragging = false;
                hasValidDragStart = false;
                mouseDownOnCellBuilding = false;
                HideSelectionVisuals();
            }

            return;
        }

        // Do not let a mouse drag that began during build mode become a
        // selection drag on the frame wall/build placement is cancelled.
        if (buildController != null && buildController.IsBuilding)
        {
            if (!buildInputSuppressed)
            {
                isDragging = false;
                hasValidDragStart = false;
                mouseDownOnCellBuilding = false;
                buildInputSuppressed = true;
            }

            return;
        }

        if (buildInputSuppressed)
        {
            // Wait for the left button to be released before re-enabling
            // selection. This prevents the cancelled wall gesture from
            // carrying over into building selection.
            if (mouse.leftButton.isPressed)
                return;

            buildInputSuppressed = false;
            isDragging = false;
            hasValidDragStart = false;
            mouseDownOnCellBuilding = false;
            return;
        }

        if (mouse.leftButton.wasPressedThisFrame)
        {
            dragStartScreenPosition = mouse.position.ReadValue();
            dragCurrentScreenPosition = dragStartScreenPosition;
            wallFencePaintDirection = Vector2.zero;
            wallFenceIsRetracingPath = false;
            wallFencePaintPath.Clear();
            wallFencePaintPath.Add(dragStartScreenPosition);
            wallFencePaintSelectedObjects.Clear();

            wallFenceDragStartBuilding =
                GetFirstSelectableBuildingAtScreenPosition(
                    dragStartScreenPosition
                );

            isWallFencePaintSelection =
                wallFenceDragStartBuilding != null &&
                TryGetWallFenceCategory(
                    wallFenceDragStartBuilding,
                    out wallFencePaintCategory
                );

            mouseDownOnCellBuilding =
                !isWallFencePaintSelection &&
                moveController != null &&
                moveController.HasCellBuildingUnderMouse(
                    dragStartScreenPosition
                );

            bool hasGridStart = TryGetGridPositionFromMouse(
                dragStartScreenPosition,
                out dragStartGridPosition
            );

            hasValidDragStart = hasGridStart || isWallFencePaintSelection;
            dragCurrentGridPosition = dragStartGridPosition;
            isDragging = false;

            HideSelectionVisuals();

            if (mouseDownOnCellBuilding)
                return;
        }

        if (mouse.leftButton.isPressed &&
            hasValidDragStart &&
            !mouseDownOnCellBuilding)
        {
            Vector2 previousScreenPosition = dragCurrentScreenPosition;
            dragCurrentScreenPosition = mouse.position.ReadValue();

            if (!isWallFencePaintSelection &&
                !TryGetGridPositionFromMouse(
                    dragCurrentScreenPosition,
                    out dragCurrentGridPosition))
            {
                return;
            }

            if (!isDragging)
            {
                float distance = Vector2.Distance(
                    dragStartScreenPosition,
                    dragCurrentScreenPosition
                );

                if (distance >= DRAG_THRESHOLD)
                {
                    isDragging = true;
                    ClearSelection();

                    if (isWallFencePaintSelection &&
                        AddWallFencePaintSelection(wallFenceDragStartBuilding))
                    {
                        RefreshHighlights();
                    }
                }
            }

            if (isDragging)
            {
                if (isWallFencePaintSelection)
                {
                    if (UpdateWallFencePaintPath(
                            previousScreenPosition,
                            dragCurrentScreenPosition))
                    {
                        RefreshHighlights();
                    }

                    HideSelectionVisuals();
                }
                else
                {
                    UpdateDragSelection();
                    UpdateSelectionVisuals();
                }
            }
        }

        if (mouse.leftButton.wasReleasedThisFrame)
        {
            if (mouseDownOnCellBuilding)
            {
                if (moveController != null && moveController.IsMoving)
                {
                    mouseDownOnCellBuilding = false;
                    return;
                }

                HandleSingleSelection();
                mouseDownOnCellBuilding = false;
                return;
            }

            if (!hasValidDragStart)
            {
                isDragging = false;
                HideSelectionVisuals();
                return;
            }

            if (!isDragging)
            {
                HandleSingleSelection();
            }
            else if (isWallFencePaintSelection)
            {
                if (UpdateWallFencePaintPath(
                        dragCurrentScreenPosition,
                        mouse.position.ReadValue()))
                {
                    RefreshHighlights();
                }

                HideSelectionVisuals();
            }
            else if (TryGetGridPositionFromMouse(
                         mouse.position.ReadValue(),
                         out dragCurrentGridPosition))
            {
                UpdateDragSelection();
                UpdateSelectionVisuals();
            }

            isDragging = false;
            isWallFencePaintSelection = false;
            wallFenceDragStartBuilding = null;
        }

        if (keyboard.deleteKey.wasPressedThisFrame ||
            keyboard.backspaceKey.wasPressedThisFrame)
        {
            DeleteSelectedBuildings();
        }
    }

    private void HandleSingleSelection()
    {
        if (mainCamera == null)
        {
            ClearSelection();
            return;
        }

        Vector2 screenPosition =
            Mouse.current.position.ReadValue();

        if (BuildingPointerHitResolver.TryGetFirstHit(
                mainCamera,
                screenPosition,
                Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.UseGlobal,
                out _,
                out PlacedBuilding building) &&
            building != null)
        {
            if (IsSelectable(building))
                SelectSingleBuilding(building.gameObject);
            else
                ClearSelection();

            return;
        }

        if (TryGetGridPositionFromMouse(
                screenPosition,
                out Vector2Int gridPosition))
        {
            if (roadNetwork != null && roadNetwork.IsRoad(gridPosition))
            {
                SelectSingleRoad(gridPosition);
                return;
            }

            if (taxiwayNetwork != null &&
                taxiwayNetwork.IsTaxiway(gridPosition))
            {
                SelectSingleTaxiway(gridPosition);
                return;
            }

            if (pipelinePrefabRuleManager != null &&
                pipelinePrefabRuleManager.IsPipe(gridPosition))
            {
                SelectSinglePipeline(gridPosition);
                return;
            }
        }

        ClearSelection();
    }

    private void UpdateDragSelection()
    {
        GetSelectionGridArea(
            out Vector2Int origin,
            out int width,
            out int depth
        );

        List<GameObject> newSelection = new List<GameObject>();
        HashSet<Vector2Int> newRoadSelection = new HashSet<Vector2Int>();
        HashSet<Vector2Int> newTaxiwaySelection = new HashSet<Vector2Int>();

        PlacedBuilding[] buildings =
            FindObjectsByType<PlacedBuilding>();

        foreach (PlacedBuilding building in buildings)
        {
            if (!IsSelectable(building))
                continue;

            if (IsBuildingInsideGridSelection(
                    building, origin, width, depth))
            {
                newSelection.Add(building.gameObject);
            }
        }

        if (roadNetwork != null)
        {
            for (int x = origin.x; x < origin.x + width; x++)
            {
                for (int z = origin.y; z < origin.y + depth; z++)
                {
                    Vector2Int cell = new Vector2Int(x, z);

                    if (roadNetwork.IsRoad(cell))
                        newRoadSelection.Add(cell);
                }
            }
        }

        if (taxiwayNetwork != null)
        {
            for (int x = origin.x; x < origin.x + width; x++)
            {
                for (int z = origin.y; z < origin.y + depth; z++)
                {
                    Vector2Int cell = new Vector2Int(x, z);

                    if (taxiwayNetwork.IsTaxiway(cell))
                    {
                        AddTaxiwayModuleCells(
                            cell,
                            newTaxiwaySelection);
                    }
                }
            }
        }

        selectedPipelineCells.Clear();

        if (pipelinePrefabRuleManager != null)
        {
            for (int x = origin.x; x < origin.x + width; x++)
            {
                for (int z = origin.y; z < origin.y + depth; z++)
                {
                    Vector2Int cell = new Vector2Int(x, z);

                    if (pipelinePrefabRuleManager.IsPipe(cell))
                        selectedPipelineCells.Add(cell);
                }
            }
        }

        SetSelection(newSelection, newRoadSelection, newTaxiwaySelection);
        RefreshHighlights();
    }


    private PlacedBuilding GetFirstSelectableBuildingAtScreenPosition(
        Vector2 screenPosition)
    {
        if (!BuildingPointerHitResolver.TryGetFirstHit(
                mainCamera,
                screenPosition,
                Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.UseGlobal,
                out _,
                out PlacedBuilding building))
        {
            return null;
        }

        return IsSelectable(building) ? building : null;
    }

    private bool TryGetWallFenceCategory(
        PlacedBuilding building,
        out BuildCategory category)
    {
        category = default;

        if (building == null || building.Definition == null)
            return false;

        category = building.Definition.category;
        return category == BuildCategory.Wall ||
               category == BuildCategory.Fence;
    }

    private bool UpdateWallFencePaintPath(
        Vector2 previousScreenPosition,
        Vector2 currentScreenPosition)
    {
        Vector2 movement = currentScreenPosition - previousScreenPosition;
        float movementLength = movement.magnitude;

        if (movementLength < 1f)
            return false;

        Vector2 movementDirection = movement / movementLength;

        // Once the cursor has retraced all the way to the initial point,
        // the next movement starts a fresh forward section of the brush path.
        if (wallFenceIsRetracingPath && wallFencePaintPath.Count <= 1)
            wallFenceIsRetracingPath = false;

        if (!wallFenceIsRetracingPath && wallFencePaintPath.Count >= 2)
        {
            Vector2 lastPathDirection =
                wallFencePaintPath[wallFencePaintPath.Count - 1] -
                wallFencePaintPath[wallFencePaintPath.Count - 2];

            if (lastPathDirection.sqrMagnitude > 1f &&
                Vector2.Dot(lastPathDirection.normalized, movementDirection) < -0.5f)
            {
                wallFenceIsRetracingPath = true;
            }
        }

        bool pathChanged = false;

        if (wallFenceIsRetracingPath)
        {
            pathChanged = TryTrimWallFencePaintPath(currentScreenPosition);

            if (wallFencePaintPath.Count <= 1)
                wallFenceIsRetracingPath = false;
        }
        else if (wallFencePaintPath.Count == 0)
        {
            wallFencePaintPath.Add(currentScreenPosition);
            pathChanged = true;
        }
        else
        {
            Vector2 lastPoint = wallFencePaintPath[wallFencePaintPath.Count - 1];
            float distanceFromLastPoint = Vector2.Distance(lastPoint, currentScreenPosition);
            bool cornerTurn = false;

            if (wallFencePaintPath.Count >= 2)
            {
                Vector2 lastPathDirection =
                    (lastPoint - wallFencePaintPath[wallFencePaintPath.Count - 2]).normalized;

                cornerTurn =
                    lastPathDirection.sqrMagnitude > 0.01f &&
                    Vector2.Dot(lastPathDirection, movementDirection) < 0.85f;
            }

            // Keep the stored polyline compact. Long straight drags are still
            // sampled by RebuildWallFencePaintSelection at fixed screen spacing.
            if (distanceFromLastPoint >= WALL_FENCE_PATH_SAMPLE_SPACING || cornerTurn)
            {
                wallFencePaintPath.Add(currentScreenPosition);
                pathChanged = true;
            }
        }

        wallFencePaintDirection = movementDirection;

        return pathChanged && RebuildWallFencePaintSelection();
    }

    private bool TryTrimWallFencePaintPath(Vector2 currentScreenPosition)
    {
        if (wallFencePaintPath.Count < 2)
            return false;

        float closestDistance = float.MaxValue;
        int closestSegmentIndex = -1;
        Vector2 closestPoint = Vector2.zero;

        for (int i = 0; i < wallFencePaintPath.Count - 1; i++)
        {
            Vector2 segmentStart = wallFencePaintPath[i];
            Vector2 segmentEnd = wallFencePaintPath[i + 1];
            Vector2 segment = segmentEnd - segmentStart;

            float segmentLengthSquared = segment.sqrMagnitude;
            if (segmentLengthSquared < 0.01f)
                continue;

            float t = Mathf.Clamp01(
                Vector2.Dot(currentScreenPosition - segmentStart, segment) /
                segmentLengthSquared
            );

            Vector2 projectedPoint = segmentStart + segment * t;
            float distance = Vector2.Distance(currentScreenPosition, projectedPoint);

            if (distance >= closestDistance)
                continue;

            closestDistance = distance;
            closestSegmentIndex = i;
            closestPoint = projectedPoint;
        }

        if (closestSegmentIndex < 0 ||
            closestDistance > WALL_FENCE_RETRACE_TOLERANCE)
        {
            return false;
        }

        int originalCount = wallFencePaintPath.Count;
        Vector2 originalLastPoint = wallFencePaintPath[originalCount - 1];
        Vector2 segmentOrigin = wallFencePaintPath[closestSegmentIndex];

        if (Vector2.Distance(segmentOrigin, closestPoint) < 1f)
        {
            wallFencePaintPath.RemoveRange(
                closestSegmentIndex + 1,
                wallFencePaintPath.Count - closestSegmentIndex - 1
            );
        }
        else
        {
            wallFencePaintPath[closestSegmentIndex + 1] = closestPoint;

            int removeIndex = closestSegmentIndex + 2;
            if (removeIndex < wallFencePaintPath.Count)
            {
                wallFencePaintPath.RemoveRange(
                    removeIndex,
                    wallFencePaintPath.Count - removeIndex
                );
            }
        }

        Vector2 newLastPoint = wallFencePaintPath[wallFencePaintPath.Count - 1];
        return wallFencePaintPath.Count != originalCount ||
               Vector2.Distance(originalLastPoint, newLastPoint) > 0.5f;
    }

    private bool RebuildWallFencePaintSelection()
    {
        bool selectionChanged = false;

        for (int i = 0; i < wallFencePaintSelectedObjects.Count; i++)
        {
            GameObject previous = wallFencePaintSelectedObjects[i];

            if (previous != null)
                selectionChanged |= selectedObjects.Remove(previous);
        }

        wallFencePaintSelectedObjects.Clear();

        for (int segmentIndex = 0;
             segmentIndex < wallFencePaintPath.Count;
             segmentIndex++)
        {
            Vector2 segmentStart = wallFencePaintPath[segmentIndex];
            Vector2 segmentEnd = segmentIndex + 1 < wallFencePaintPath.Count
                ? wallFencePaintPath[segmentIndex + 1]
                : segmentStart;

            float distance = Vector2.Distance(segmentStart, segmentEnd);
            int sampleCount = Mathf.Max(
                1,
                Mathf.CeilToInt(distance / WALL_FENCE_PATH_SAMPLE_SPACING)
            );

            for (int sampleIndex = 0; sampleIndex <= sampleCount; sampleIndex++)
            {
                Vector2 samplePosition = Vector2.Lerp(
                    segmentStart,
                    segmentEnd,
                    sampleIndex / (float)sampleCount
                );

                PlacedBuilding building =
                    GetFirstSelectableBuildingAtScreenPosition(samplePosition);

                if (building == null ||
                    building.Definition == null ||
                    building.Definition.category != wallFencePaintCategory)
                {
                    continue;
                }

                GameObject selectedObject = building.gameObject;

                if (wallFencePaintSelectedObjects.Contains(selectedObject))
                    continue;

                wallFencePaintSelectedObjects.Add(selectedObject);
                selectionChanged |= AddWallFencePaintSelection(building);
            }
        }

        return selectionChanged;
    }

    private bool AddWallFencePaintSelection(PlacedBuilding building)
    {
        if (building == null || selectedObjects.Contains(building.gameObject))
            return false;

        selectedObjects.Add(building.gameObject);
        return true;
    }

    private bool RemoveWallFencePaintSelection(PlacedBuilding building)
    {
        return building != null &&
               selectedObjects.Remove(building.gameObject);
    }

    private bool IsSelectable(PlacedBuilding building)
    {
        if (building == null || building.Definition == null)
            return false;

        if (building.Definition.placementType == PlacementType.Area)
            return deleteSelectionMode;

        return true;
    }

    private bool IsBuildingInsideGridSelection(
        PlacedBuilding building,
        Vector2Int selectionOrigin,
        int selectionWidth,
        int selectionDepth)
    {
        if (building == null || building.IsSurfacePlaced)
            return false;

        int minX = selectionOrigin.x;
        int maxX = selectionOrigin.x + selectionWidth - 1;
        int minZ = selectionOrigin.y;
        int maxZ = selectionOrigin.y + selectionDepth - 1;

        if (building.IsEdgeBuilding)
        {
            return DoesEdgeBuildingOverlapSelection(
                building, minX, maxX, minZ, maxZ
            );
        }

        int buildingMinX = building.Origin.x;
        int buildingMaxX = building.Origin.x + building.Width - 1;
        int buildingMinZ = building.Origin.y;
        int buildingMaxZ = building.Origin.y + building.Depth - 1;

        return buildingMaxX >= minX &&
               buildingMinX <= maxX &&
               buildingMaxZ >= minZ &&
               buildingMinZ <= maxZ;
    }

    private bool DoesEdgeBuildingOverlapSelection(
        PlacedBuilding building,
        int minX,
        int maxX,
        int minZ,
        int maxZ)
    {
        int edgeLength = Mathf.Max(1, building.EdgeLength);

        for (int i = 0; i < edgeLength; i++)
        {
            Vector2Int edgeCell = building.Origin;

            if (building.EdgeDirection == EdgeDirection.Horizontal)
            {
                edgeCell.x += i;

                if (IsCellInsideSelection(
                        edgeCell.x, edgeCell.y,
                        minX, maxX, minZ, maxZ))
                    return true;

                Vector2Int oppositeSide = edgeCell + Vector2Int.down;

                if (IsCellInsideSelection(
                        oppositeSide.x, oppositeSide.y,
                        minX, maxX, minZ, maxZ))
                    return true;
            }
            else
            {
                edgeCell.y += i;

                if (IsCellInsideSelection(
                        edgeCell.x, edgeCell.y,
                        minX, maxX, minZ, maxZ))
                    return true;

                Vector2Int oppositeSide = edgeCell + Vector2Int.left;

                if (IsCellInsideSelection(
                        oppositeSide.x, oppositeSide.y,
                        minX, maxX, minZ, maxZ))
                    return true;
            }
        }

        return false;
    }

    private bool IsCellInsideSelection(
        int x, int z,
        int minX, int maxX,
        int minZ, int maxZ)
    {
        return x >= minX && x <= maxX &&
               z >= minZ && z <= maxZ;
    }

    private void SelectSingleBuilding(GameObject building)
    {
        ClearSelection();
        selectedObjects.Add(building);
        RefreshHighlights();

        PlacedBuilding placedBuilding =
            building.GetComponent<PlacedBuilding>();

        if (placedBuilding != null && placedBuilding.Definition != null)
        {
            Log($"Selected: {placedBuilding.Definition.displayName}");
        }
    }

    private void SelectSingleRoad(Vector2Int cell)
    {
        ClearSelection();

        if (roadNetwork == null)
            return;

        Vector2Int anchor = roadNetwork.GetRoadAnchor(cell);

        for (int x = 0; x < RoadNetwork.RoadModuleSize; x++)
        {
            for (int z = 0; z < RoadNetwork.RoadModuleSize; z++)
            {
                selectedRoadCells.Add(
                    anchor + new Vector2Int(x, z));
            }
        }

        RefreshHighlights();
        Log($"Selected road module: {anchor}");
    }


    private void SelectSingleTaxiway(Vector2Int cell)
    {
        ClearSelection();

        AddTaxiwayModuleCells(cell, selectedTaxiwayCells);

        RefreshHighlights();

        Log(
            $"Selected taxiway module containing cell {cell}. " +
            $"Selected cells: {selectedTaxiwayCells.Count}");
    }


    private void AddTaxiwayModuleCells(
        Vector2Int cell,
        HashSet<Vector2Int> destination)
    {
        if (taxiwayPrefabRuleManager != null &&
            taxiwayPrefabRuleManager.TryGetVisualModuleAtCell(
                cell,
                out Vector2Int origin,
                out int width,
                out int depth))
        {
            for (int x = 0; x < width; x++)
            {
                for (int z = 0; z < depth; z++)
                {
                    destination.Add(
                        origin + new Vector2Int(x, z));
                }
            }

            return;
        }

        // Fallback if the cell has network data but no visual module.
        destination.Add(cell);
    }



    private void SelectSinglePipeline(Vector2Int cell)
    {
        ClearSelection();
        selectedPipelineCells.Add(cell);
        RefreshHighlights();
        Log($"Selected pipeline cell: {cell}");
    }


    private void SetSelection(
        List<GameObject> newSelection,
        HashSet<Vector2Int> newRoadSelection,
        HashSet<Vector2Int> newTaxiwaySelection)
    {
        selectedObjects.Clear();

        foreach (GameObject building in newSelection)
        {
            if (building != null && !selectedObjects.Contains(building))
                selectedObjects.Add(building);
        }

        selectedRoadCells.Clear();

        foreach (Vector2Int cell in newRoadSelection)
            selectedRoadCells.Add(cell);

        selectedTaxiwayCells.Clear();

        foreach (Vector2Int cell in newTaxiwaySelection)
            selectedTaxiwayCells.Add(cell);

        RefreshHighlights();
    }


    private void RefreshHighlights()
    {
        if (visualController == null)
            return;

        Vector2Int selectionOrigin = Vector2Int.zero;
        int selectionWidth = 0;
        int selectionDepth = 0;

        if (isDragging || deleteSelectionMode)
        {
            GetSelectionGridArea(
                out selectionOrigin,
                out selectionWidth,
                out selectionDepth);
        }

        visualController.RefreshHighlights(
            selectedObjects,
            selectedRoadCells,
            selectedTaxiwayCells,
            selectedPipelineCells,
            isDragging,
            deleteSelectionMode,
            selectionOrigin,
            selectionWidth,
            selectionDepth);
    }










    public void RefreshSelectionHighlights()
    {
        RefreshHighlights();
    }

    private void ClearSelection()
    {
        selectedObjects.Clear();
        selectedRoadCells.Clear();
        selectedTaxiwayCells.Clear();
        selectedPipelineCells.Clear();
        ClearHighlights();
    }

    private void ClearHighlights()
    {
        visualController?.ClearHighlights();
    }

    private void DeleteSelectedBuildings()
    {
        List<GameObject> buildingsToDelete =
            new List<GameObject>();

        foreach (GameObject building in selectedObjects)
        {
            if (building != null)
                buildingsToDelete.Add(building);
        }

        List<Vector2Int> roadsToDelete =
            new List<Vector2Int>(selectedRoadCells);

        List<Vector2Int> taxiwaysToDelete =
            new List<Vector2Int>(selectedTaxiwayCells);

        List<Vector2Int> pipelinesToDelete =
            new List<Vector2Int>(selectedPipelineCells);

        if (buildingsToDelete.Count == 0 &&
            roadsToDelete.Count == 0 &&
            taxiwaysToDelete.Count == 0 &&
            pipelinesToDelete.Count == 0)
        {
            ClearSelection();
            HideSelectionVisuals();
            isDragging = false;
            hasValidDragStart = false;
            deleteSelectionMode = false;
            return;
        }

        Log(
            $"Deleting {buildingsToDelete.Count} building(s), " +
            $"{roadsToDelete.Count} road cell(s), " +
            $"{taxiwaysToDelete.Count} taxiway cell(s), and " +
            $"{pipelinesToDelete.Count} pipeline cell(s)."
        );

        foreach (GameObject building in buildingsToDelete)
            DeleteBuilding(building);


        foreach (Vector2Int cell in roadsToDelete)
            DeleteRoadCell(cell);

        // Remove all selected visual modules as one batch before changing
        // the network. This prevents a rebuild from merging neighboring
        // modules partway through the deletion.
        if (taxiwaysToDelete.Count > 0)
        {
            bool visualsRemoved =
                taxiwayPrefabRuleManager != null &&
                taxiwayPrefabRuleManager.RemoveVisualModulesAtCells(
                    taxiwaysToDelete);

            if (visualsRemoved)
            {
                foreach (Vector2Int cell in taxiwaysToDelete)
                    DeleteTaxiwayCell(cell);
            }
            else
            {
                LogWarning(
                    "Taxiway deletion was cancelled because the visual " +
                    "modules could not be removed safely.");
            }
        }

        if (pipelinePrefabRuleManager != null)
        {
            foreach (Vector2Int cell in pipelinesToDelete)
                pipelinePrefabRuleManager.RemovePipe(cell);
        }


        ClearSelection();
        HideSelectionVisuals();
        isDragging = false;
        hasValidDragStart = false;
        deleteSelectionMode = false;
    }


    private void DeleteRoadCell(Vector2Int cell)
    {
        Vector2Int roadAnchor = roadNetwork != null
            ? roadNetwork.GetRoadAnchor(cell)
            : cell;

        if (roadNetwork != null)
            roadNetwork.RemoveRoad(roadAnchor);

        if (gridSurface != null)
        {
            gridSurface.UnregisterRoadArea(
                roadAnchor,
                RoadNetwork.RoadModuleSize,
                RoadNetwork.RoadModuleSize);
        }

        // Clean up any legacy tile at this position, if one remains.
        if (roadTilemapController != null)
            roadTilemapController.RemoveRoadTile(cell);

        // The removed cell disappears, and neighboring modules
        // change shape to reflect their new connections.
        if (roadModuleRuleManager != null)
            roadModuleRuleManager.RefreshCellAndNeighbors(cell);

        Log($"Deleted road cell: {cell}");
    }




    private void DeleteTaxiwayCell(Vector2Int cell)
    {
        if (taxiwayNetwork != null)
            taxiwayNetwork.RemoveTaxiwayCell(cell);

        if (gridSurface != null)
            gridSurface.UnregisterTaxiwayCell(cell);

        Log($"Deleted taxiway cell: {cell}");
    }







    private void DeleteBuilding(GameObject building)
    {
        if (building == null)
            return;

        PlacedBuilding placedBuilding =
            building.GetComponent<PlacedBuilding>();

        string displayName =
            placedBuilding != null && placedBuilding.Definition != null
                ? placedBuilding.Definition.displayName
                : building.name;

        bool isArea =
            placedBuilding != null &&
            placedBuilding.Definition != null &&
            placedBuilding.Definition.placementType == PlacementType.Area;

        bool isPedestrianTarmac = isArea &&
            placedBuilding.Definition.category == BuildCategory.PedestrianTarmac;
        bool isTarmac = isArea &&
            (placedBuilding.Definition.category == BuildCategory.Tarmac || isPedestrianTarmac);

        if (isArea && deleteSelectionMode && gridSurface != null)
        {
            GetSelectionGridArea(
                out Vector2Int selectionOrigin,
                out int selectionWidth,
                out int selectionDepth
            );

            int removedCells = 0;

            TarmacTilemapController tarmacTilemapController = null;
            TarmacPedestrianTilemapController pedestrianTarmacTilemapController = null;
            if (isTarmac)
                tarmacTilemapController = FindAnyObjectByType<TarmacTilemapController>();
            if (isPedestrianTarmac)
                pedestrianTarmacTilemapController = FindAnyObjectByType<TarmacPedestrianTilemapController>();

            for (int x = 0; x < selectionWidth; x++)
            {
                for (int z = 0; z < selectionDepth; z++)
                {
                    Vector2Int cell =
                        selectionOrigin + new Vector2Int(x, z);

                    if (!gridSurface.IsSurfaceOwner(cell, building))
                        continue;

                    if (!gridSurface.RemoveSurfaceCell(cell, building))
                        continue;

                    if (!isTarmac)
                    {
                        FloorFinishRenderer finishRenderer =
                            FindAnyObjectByType<FloorFinishRenderer>();

                        if (finishRenderer != null)
                            finishRenderer.ClearFinish(cell);
                    }

                    if (isPedestrianTarmac)
                    {
                        if (pedestrianTarmacTilemapController != null)
                            pedestrianTarmacTilemapController.RemovePedestrianTarmacTile(cell);
                    }
                    else if (isTarmac)
                    {
                        if (tarmacTilemapController != null)
                            tarmacTilemapController.RemoveTarmacTile(cell);
                    }
                    else
                    {
                        if (foundationTilemapController != null)
                        {
                            foundationTilemapController.RemoveFoundationTile(cell);
                        }
                    }

                    removedCells++;
                }
            }

            if (removedCells == 0)
                return;

            Log(
                $"Removed {removedCells} {(isTarmac ? "tarmac" : "foundation")} " +
                $"tile(s) from {displayName}."
            );

            if (gridSurface.HasSurfaceCellsOwnedBy(building))
                return;

            BuildingWorldMutationService.ReleaseBuildingOwnership(
                building,
                gridOccupancy,
                edgeOccupancy,
                gridSurface);

            Log($"Deleted remaining area object: {displayName}");
            Destroy(building);
            return;
        }

        AircraftGate aircraftGate = building.GetComponent<AircraftGate>();

        if (aircraftGate != null)
        {
            string gateStableId = aircraftGate.StableId;

            if (!string.IsNullOrWhiteSpace(gateStableId))
            {
                FlightManagementUIController flightManagement =
                    FindAnyObjectByType<FlightManagementUIController>();

                if (flightManagement != null)
                {
                    flightManagement.CancelScheduledFlightsForGate(
                        gateStableId
                    );
                }
                else
                {
                    LogWarning(
                        $"Deleting {displayName}, but no " +
                        "FlightManagementUIController was found."
                    );
                }
            }
        }

        BuildingWorldMutationService.ReleaseBuildingOwnership(
            building,
            gridOccupancy,
            edgeOccupancy,
            gridSurface);

        Log($"Deleted building: {displayName}");
        Destroy(building);
    }





    private bool TryGetGridPositionFromMouse(
        Vector2 screenPosition,
        out Vector2Int gridPosition)
    {
        gridPosition = Vector2Int.zero;

        if (mainCamera == null || gridManager == null)
            return false;

        Ray ray = mainCamera.ScreenPointToRay(screenPosition);

        Plane gridPlane = new Plane(
            Vector3.up,
            gridManager.transform.position
        );

        if (!gridPlane.Raycast(ray, out float distance))
            return false;

        Vector3 worldPoint = ray.GetPoint(distance);
        gridPosition = gridManager.WorldToGrid(worldPoint);

        return gridManager.IsInsideGrid(gridPosition);
    }

    private void GetSelectionGridArea(
        out Vector2Int origin,
        out int width,
        out int depth)
    {
        int minX = Mathf.Min(
            dragStartGridPosition.x,
            dragCurrentGridPosition.x
        );

        int maxX = Mathf.Max(
            dragStartGridPosition.x,
            dragCurrentGridPosition.x
        );

        int minZ = Mathf.Min(
            dragStartGridPosition.y,
            dragCurrentGridPosition.y
        );

        int maxZ = Mathf.Max(
            dragStartGridPosition.y,
            dragCurrentGridPosition.y
        );

        origin = new Vector2Int(minX, minZ);
        width = maxX - minX + 1;
        depth = maxZ - minZ + 1;
    }

    

    private void UpdateSelectionVisuals()
    {
        if (visualController == null)
            return;

        GetSelectionGridArea(
            out Vector2Int origin,
            out int width,
            out int depth);

        visualController.UpdateSelectionVisuals(origin, width, depth);
    }

    private void HideSelectionVisuals()
    {
        visualController?.HideSelectionVisuals();
    }







    private void OnDestroy()
    {
        ClearSelection();
        visualController?.Dispose();
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}
