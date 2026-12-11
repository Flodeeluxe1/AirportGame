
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

    private BuildingSelectionState selectionState;

    private BuildingSelectionVisualController visualController;
    private BuildingSelectionNetworkDeletionController networkDeletionController;
    private BuildingSelectionBuildingDeletionController buildingDeletionController;

    private bool deleteSelectionMode;
    private BuildingSelectionDragInputController dragInputController;
    private BuildingSelectionWallFenceGestureController wallFenceGestureController;
    private BuildingSelectionWallFencePaintController wallFencePaintController;
    private BuildingSelectionQueryController queryController;
    private BuildingSelectionInputGuard inputGuard;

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

        selectionState = new BuildingSelectionState(
            roadNetwork,
            taxiwayPrefabRuleManager,
            ClearHighlights,
            RefreshHighlights,
            message => Log(message));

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
                if (building == null || selectionState.ContainsBuilding(building.gameObject))
                    return false;

                selectionState.AddBuilding(building.gameObject);
                return true;
            },
            building => selectionState.RemoveBuilding(building));

        queryController = new BuildingSelectionQueryController(
            mainCamera,
            gridManager,
            roadNetwork,
            taxiwayNetwork,
            taxiwayPrefabRuleManager,
            pipelinePrefabRuleManager,
            IsSelectable,
            ClearSelection,
            selectionState.SelectSingleBuilding,
            selectionState.SelectSingleRoad,
            selectionState.SelectSingleTaxiway,
            selectionState.SelectSinglePipeline,
            selectionState.SetSelection,
            RefreshHighlights);

        inputGuard = new BuildingSelectionInputGuard(
            buildController,
            floorFinishPainter,
            wallFinishPainter,
            doorInfoPanel,
            ResetDragInputState,
            ClearSelection,
            HideSelectionVisuals);

        wallFenceGestureController = new BuildingSelectionWallFenceGestureController(
            GetFirstSelectableBuildingAtScreenPosition,
            building => TryGetWallFenceCategory(building, out BuildCategory category)
                ? category
                : (BuildCategory?)null,
            wallFencePaintController,
            RefreshHighlights,
            HideSelectionVisuals);

        dragInputController = new BuildingSelectionDragInputController(
            moveController,
            wallFenceGestureController,
            TryGetGridPositionFromMouse,
            screenPosition => queryController?.HandleSingleSelection(screenPosition),
            (start, current) => queryController?.UpdateDragSelection(
                start, current, selectionState.SelectedPipelineCells),
            UpdateSelectionVisuals,
            HideSelectionVisuals,
            ClearSelection,
            DeleteSelectedBuildings);
    }

    public void BeginDeleteSelectionMode()
    {
        if (buildController != null && buildController.IsBuilding)
            buildController.CancelBuilding();

        deleteSelectionMode = true;
        ResetDragInputState();

        ClearSelection();

        Log(
            "Delete mode active. Drag to select buildings, foundations, " +
            "roads and taxiways, then press Delete or Backspace."
        );
    }

    private void ResetDragInputState()
    {
        dragInputController?.ResetDragInputState();
    }

    private void Update()
    {
        if (inputGuard != null && inputGuard.ShouldSkipSelectionUpdate())
            return;

        dragInputController?.Update();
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







    private void RefreshHighlights()
    {
        if (visualController == null)
            return;

        Vector2Int selectionOrigin = Vector2Int.zero;
        int selectionWidth = 0;
        int selectionDepth = 0;

        bool isDragging = dragInputController != null &&
            dragInputController.IsDragging;
        if (isDragging || deleteSelectionMode)
        {
            GetSelectionGridArea(
                out selectionOrigin,
                out selectionWidth,
                out selectionDepth);
        }

        visualController.RefreshHighlights(
            selectionState.SelectedObjects,
            selectionState.SelectedRoadCells,
            selectionState.SelectedTaxiwayCells,
            selectionState.SelectedPipelineCells,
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
        selectionState?.Clear();
    }

    private void ClearHighlights()
    {
        visualController?.ClearHighlights();
    }

    private void DeleteSelectedBuildings()
    {
        List<GameObject> buildingsToDelete =
            new List<GameObject>();

        foreach (GameObject building in selectionState.SelectedObjects)
        {
            if (building != null)
                buildingsToDelete.Add(building);
        }

        List<Vector2Int> roadsToDelete =
            new List<Vector2Int>(selectionState.SelectedRoadCells);

        List<Vector2Int> taxiwaysToDelete =
            new List<Vector2Int>(selectionState.SelectedTaxiwayCells);

        List<Vector2Int> pipelinesToDelete =
            new List<Vector2Int>(selectionState.SelectedPipelineCells);

        if (buildingsToDelete.Count == 0 &&
            roadsToDelete.Count == 0 &&
            taxiwaysToDelete.Count == 0 &&
            pipelinesToDelete.Count == 0)
        {
            ClearSelection();
            HideSelectionVisuals();
            dragInputController?.ResetAfterDeletion();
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
        dragInputController?.ResetAfterDeletion();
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
            dragInputController != null
                ? dragInputController.DragStartGridPosition
                : Vector2Int.zero,
            dragInputController != null
                ? dragInputController.DragCurrentGridPosition
                : Vector2Int.zero,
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
