using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Owns the authoritative selected building and network-cell collections.
/// Selection rendering and deletion remain coordinated by the main controller.
/// </summary>
public sealed class BuildingSelectionState
{
    private readonly RoadNetwork roadNetwork;
    private readonly TaxiwayPrefabRuleManager taxiwayPrefabRuleManager;
    private readonly Action clearHighlights;
    private readonly Action refreshHighlights;
    private readonly Action<object> log;

    public readonly List<GameObject> SelectedObjects = new List<GameObject>();
    public readonly HashSet<Vector2Int> SelectedRoadCells = new HashSet<Vector2Int>();
    public readonly HashSet<Vector2Int> SelectedTaxiwayCells = new HashSet<Vector2Int>();
    public readonly HashSet<Vector2Int> SelectedPipelineCells = new HashSet<Vector2Int>();

    public BuildingSelectionState(
        RoadNetwork roadNetwork,
        TaxiwayPrefabRuleManager taxiwayPrefabRuleManager,
        Action clearHighlights,
        Action refreshHighlights,
        Action<object> log)
    {
        this.roadNetwork = roadNetwork;
        this.taxiwayPrefabRuleManager = taxiwayPrefabRuleManager;
        this.clearHighlights = clearHighlights;
        this.refreshHighlights = refreshHighlights;
        this.log = log;
    }

    public void AddBuilding(GameObject building)
    {
        if (building != null && !SelectedObjects.Contains(building))
            SelectedObjects.Add(building);
    }

    public bool ContainsBuilding(GameObject building)
    {
        return building != null && SelectedObjects.Contains(building);
    }

    public bool RemoveBuilding(GameObject building)
    {
        return SelectedObjects.Remove(building);
    }

    public void Clear()
    {
        SelectedObjects.Clear();
        SelectedRoadCells.Clear();
        SelectedTaxiwayCells.Clear();
        SelectedPipelineCells.Clear();
        clearHighlights?.Invoke();
    }

    public void SelectSingleBuilding(GameObject building)
    {
        Clear();
        if (building != null)
            SelectedObjects.Add(building);
        refreshHighlights?.Invoke();

        PlacedBuilding placedBuilding =
            building != null ? building.GetComponent<PlacedBuilding>() : null;
        if (placedBuilding != null && placedBuilding.Definition != null)
            log?.Invoke($"Selected: {placedBuilding.Definition.displayName}");
    }

    public void SelectSingleRoad(Vector2Int cell)
    {
        Clear();
        if (roadNetwork == null)
            return;

        Vector2Int anchor = roadNetwork.GetRoadAnchor(cell);
        for (int x = 0; x < RoadNetwork.RoadModuleSize; x++)
        {
            for (int z = 0; z < RoadNetwork.RoadModuleSize; z++)
                SelectedRoadCells.Add(anchor + new Vector2Int(x, z));
        }

        refreshHighlights?.Invoke();
        log?.Invoke($"Selected road module: {anchor}");
    }

    public void SelectSingleTaxiway(Vector2Int cell)
    {
        Clear();
        AddTaxiwayModuleCells(cell, SelectedTaxiwayCells);
        refreshHighlights?.Invoke();
        log?.Invoke(
            $"Selected taxiway module containing cell {cell}. " +
            $"Selected cells: {SelectedTaxiwayCells.Count}");
    }

    public void SelectSinglePipeline(Vector2Int cell)
    {
        Clear();
        SelectedPipelineCells.Add(cell);
        refreshHighlights?.Invoke();
        log?.Invoke($"Selected pipeline cell: {cell}");
    }

    public void SetSelection(
        List<GameObject> newSelection,
        HashSet<Vector2Int> newRoadSelection,
        HashSet<Vector2Int> newTaxiwaySelection)
    {
        SelectedObjects.Clear();
        foreach (GameObject building in newSelection)
        {
            if (building != null && !SelectedObjects.Contains(building))
                SelectedObjects.Add(building);
        }

        SelectedRoadCells.Clear();
        foreach (Vector2Int cell in newRoadSelection)
            SelectedRoadCells.Add(cell);

        SelectedTaxiwayCells.Clear();
        foreach (Vector2Int cell in newTaxiwaySelection)
            SelectedTaxiwayCells.Add(cell);

        refreshHighlights?.Invoke();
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
                    destination.Add(origin + new Vector2Int(x, z));
            }

            return;
        }

        // Preserve the fallback when network data exists without a visual module.
        destination.Add(cell);
    }
}
