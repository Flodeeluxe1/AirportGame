using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Resolves single-click and rectangle selection queries. The main controller
/// remains the owner of the selected-object and selected-cell collections.
/// </summary>
public sealed class BuildingSelectionQueryController
{
    private readonly Camera mainCamera;
    private readonly GridManager gridManager;
    private readonly RoadNetwork roadNetwork;
    private readonly TaxiwayNetwork taxiwayNetwork;
    private readonly TaxiwayPrefabRuleManager taxiwayPrefabRuleManager;
    private readonly PipelinePrefabRuleManager pipelinePrefabRuleManager;
    private readonly Func<PlacedBuilding, bool> isSelectable;
    private readonly Action clearSelection;
    private readonly Action<GameObject> selectBuilding;
    private readonly Action<Vector2Int> selectRoad;
    private readonly Action<Vector2Int> selectTaxiway;
    private readonly Action<Vector2Int> selectPipeline;
    private readonly Action<List<GameObject>, HashSet<Vector2Int>, HashSet<Vector2Int>> setSelection;
    private readonly Action refreshHighlights;

    public BuildingSelectionQueryController(
        Camera mainCamera,
        GridManager gridManager,
        RoadNetwork roadNetwork,
        TaxiwayNetwork taxiwayNetwork,
        TaxiwayPrefabRuleManager taxiwayPrefabRuleManager,
        PipelinePrefabRuleManager pipelinePrefabRuleManager,
        Func<PlacedBuilding, bool> isSelectable,
        Action clearSelection,
        Action<GameObject> selectBuilding,
        Action<Vector2Int> selectRoad,
        Action<Vector2Int> selectTaxiway,
        Action<Vector2Int> selectPipeline,
        Action<List<GameObject>, HashSet<Vector2Int>, HashSet<Vector2Int>> setSelection,
        Action refreshHighlights)
    {
        this.mainCamera = mainCamera;
        this.gridManager = gridManager;
        this.roadNetwork = roadNetwork;
        this.taxiwayNetwork = taxiwayNetwork;
        this.taxiwayPrefabRuleManager = taxiwayPrefabRuleManager;
        this.pipelinePrefabRuleManager = pipelinePrefabRuleManager;
        this.isSelectable = isSelectable;
        this.clearSelection = clearSelection;
        this.selectBuilding = selectBuilding;
        this.selectRoad = selectRoad;
        this.selectTaxiway = selectTaxiway;
        this.selectPipeline = selectPipeline;
        this.setSelection = setSelection;
        this.refreshHighlights = refreshHighlights;
    }

    public void HandleSingleSelection(Vector2 screenPosition)
    {
        if (mainCamera == null)
        {
            clearSelection?.Invoke();
            return;
        }

        if (BuildingPointerHitResolver.TryGetFirstHit(
                mainCamera,
                screenPosition,
                Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.UseGlobal,
                out _,
                out PlacedBuilding building) &&
            building != null)
        {
            if (isSelectable != null && isSelectable(building))
                selectBuilding?.Invoke(building.gameObject);
            else
                clearSelection?.Invoke();

            return;
        }

        if (TryGetGridPosition(screenPosition, out Vector2Int gridPosition))
        {
            if (roadNetwork != null && roadNetwork.IsRoad(gridPosition))
            {
                selectRoad?.Invoke(gridPosition);
                return;
            }

            if (taxiwayNetwork != null && taxiwayNetwork.IsTaxiway(gridPosition))
            {
                selectTaxiway?.Invoke(gridPosition);
                return;
            }

            if (pipelinePrefabRuleManager != null &&
                pipelinePrefabRuleManager.IsPipe(gridPosition))
            {
                selectPipeline?.Invoke(gridPosition);
                return;
            }
        }

        clearSelection?.Invoke();
    }

    public void UpdateDragSelection(
        Vector2Int dragStartGridPosition,
        Vector2Int dragCurrentGridPosition,
        bool deleteSelectionMode,
        HashSet<Vector2Int> selectedPipelineCells)
    {
        BuildingSelectionGridUtility.GetSelectionGridArea(
            dragStartGridPosition,
            dragCurrentGridPosition,
            out Vector2Int origin,
            out int width,
            out int depth);

        List<GameObject> newSelection = new List<GameObject>();
        HashSet<Vector2Int> newRoadSelection = new HashSet<Vector2Int>();
        HashSet<Vector2Int> newTaxiwaySelection = new HashSet<Vector2Int>();

        PlacedBuilding[] buildings = FindObjectsByType<PlacedBuilding>();
        foreach (PlacedBuilding building in buildings)
        {
            if (isSelectable == null || !isSelectable(building))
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
                        AddTaxiwayModuleCells(cell, newTaxiwaySelection);
                }
            }
        }

        if (selectedPipelineCells != null)
        {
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
        }

        setSelection?.Invoke(newSelection, newRoadSelection, newTaxiwaySelection);
        refreshHighlights?.Invoke();
    }

    private bool TryGetGridPosition(Vector2 screenPosition, out Vector2Int gridPosition)
    {
        return BuildingSelectionGridUtility.TryGetGridPositionFromMouse(
            mainCamera, gridManager, screenPosition, out gridPosition);
    }

    private void AddTaxiwayModuleCells(
        Vector2Int cell,
        HashSet<Vector2Int> destination)
    {
        if (taxiwayPrefabRuleManager != null &&
            taxiwayPrefabRuleManager.TryGetVisualModuleAtCell(
                cell, out Vector2Int origin, out int width, out int depth))
        {
            for (int x = 0; x < width; x++)
            {
                for (int z = 0; z < depth; z++)
                    destination.Add(origin + new Vector2Int(x, z));
            }

            return;
        }

        // Preserve the fallback when network data exists without a visual module.
        destination.Add(cell);
    }
}
