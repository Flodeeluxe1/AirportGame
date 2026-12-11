using System;

using UnityEngine;

/// <summary>
/// Coordinates removal of road, taxiway, and pipeline network cells
/// selected by BuildingSelectionController.
/// </summary>
public sealed class BuildingSelectionNetworkDeletionController
{
    private readonly RoadNetwork roadNetwork;
    private readonly GridSurface gridSurface;
    private readonly RoadTilemapController roadTilemapController;
    private readonly RoadModuleRuleManager roadModuleRuleManager;
    private readonly TaxiwayNetwork taxiwayNetwork;
    private readonly PipelinePrefabRuleManager pipelinePrefabRuleManager;
    private readonly Action<string> log;

    public BuildingSelectionNetworkDeletionController(
        RoadNetwork roadNetwork,
        GridSurface gridSurface,
        RoadTilemapController roadTilemapController,
        RoadModuleRuleManager roadModuleRuleManager,
        TaxiwayNetwork taxiwayNetwork,
        PipelinePrefabRuleManager pipelinePrefabRuleManager,
        Action<string> log)
    {
        this.roadNetwork = roadNetwork;
        this.gridSurface = gridSurface;
        this.roadTilemapController = roadTilemapController;
        this.roadModuleRuleManager = roadModuleRuleManager;
        this.taxiwayNetwork = taxiwayNetwork;
        this.pipelinePrefabRuleManager = pipelinePrefabRuleManager;
        this.log = log;
    }

    public void DeleteRoadCell(Vector2Int cell)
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

        log?.Invoke($"Deleted road cell: {cell}");
    }

    public void DeleteTaxiwayCell(Vector2Int cell)
    {
        if (taxiwayNetwork != null)
            taxiwayNetwork.RemoveTaxiwayCell(cell);

        if (gridSurface != null)
            gridSurface.UnregisterTaxiwayCell(cell);

        log?.Invoke($"Deleted taxiway cell: {cell}");
    }

    public void DeletePipelineCell(Vector2Int cell)
    {
        if (pipelinePrefabRuleManager != null)
            pipelinePrefabRuleManager.RemovePipe(cell);
    }
}
