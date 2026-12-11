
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
    private BuildingSelectionNetworkDeletionController networkDeletionController;
    private BuildingSelectionBuildingDeletionController buildingDeletionController;

    private bool isDragging;
    private bool hasValidDragStart;
    private bool mouseDownOnCellBuilding;
    private bool deleteSelectionMode;
    private bool floorFinishInputSuppressed;
    private bool buildInputSuppressed;
    private bool isWallFencePaintSelection;
    private BuildCategory wallFencePaintCategory;
    private PlacedBuilding wallFenceDragStartBuilding;
    private BuildingSelectionWallFencePaintController wallFencePaintController;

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

        networkDeletionController = new BuildingSelectionNetworkDeletionController(
            roadNetwork,
            gridSurface,
            roadTilemapController,
            roadModuleRuleManager,
            taxiwayNetwork,
            pipelinePrefabRuleManager,
            message => Log(message));

        buildingDeletionController = new BuildingSelectionBuildingDeletionController(
            gridOccupancy,
            edgeOccupancy,
            gridSurface,
            foundationTilemapController,
            message => Log(message),
            message => LogWarning(message),
            building => Destroy(building));

        wallFencePaintController = new BuildingSelectionWallFencePaintController(
            GetFirstSelectableBuildingAtScreenPosition,
            building =>
            {
                if (building == null || selectedObjects.Contains(building.gameObject))
                    return false;

                selectedObjects.Add(building.gameObject);
                return true;
            },
            building => selectedObjects.Remove(building));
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

            if (isWallFencePaintSelection)
            {
                wallFencePaintController.Begin(
                    dragStartScreenPosition,
                    wallFencePaintCategory);
            }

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
                        wallFencePaintController.AddStartingBuilding(wallFenceDragStartBuilding))
                    {
                        RefreshHighlights();
                    }
                }
            }

            if (isDragging)
            {
                if (isWallFencePaintSelection)
                {
                    if (wallFencePaintController.UpdatePath(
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
                if (wallFencePaintController.UpdatePath(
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

            if (BuildingSelectionGridUtility.IsBuildingInsideGridSelection(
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

    private bool IsSelectable(PlacedBuilding building)
    {
        if (building == null || building.Definition == null)
            return false;

        if (building.Definition.placementType == PlacementType.Area)
            return deleteSelectionMode;

        return true;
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
                DeletePipelineCell(cell);
        }


        ClearSelection();
        HideSelectionVisuals();
        isDragging = false;
        hasValidDragStart = false;
    }

    private void DeleteRoadCell(Vector2Int cell)
    {
        networkDeletionController?.DeleteRoadCell(cell);
    }

    private void DeleteTaxiwayCell(Vector2Int cell)
    {
        networkDeletionController?.DeleteTaxiwayCell(cell);
    }

    private void DeletePipelineCell(Vector2Int cell)
    {
        networkDeletionController?.DeletePipelineCell(cell);
    }

    private void DeleteBuilding(GameObject building)
    {
        GetSelectionGridArea(
            out Vector2Int selectionOrigin,
            out int selectionWidth,
            out int selectionDepth);

        buildingDeletionController?.DeleteBuilding(
            building,
            deleteSelectionMode,
            selectionOrigin,
            selectionWidth,
            selectionDepth);
    }


    private bool TryGetGridPositionFromMouse(
        Vector2 screenPosition,
        out Vector2Int gridPosition)
    {
        return BuildingSelectionGridUtility.TryGetGridPositionFromMouse(
            mainCamera,
            gridManager,
            screenPosition,
            out gridPosition);
    }

    private void GetSelectionGridArea(
        out Vector2Int origin,
        out int width,
        out int depth)
    {
        BuildingSelectionGridUtility.GetSelectionGridArea(
            dragStartGridPosition,
            dragCurrentGridPosition,
            out origin,
            out width,
            out depth);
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
