using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Coordinates deletion of the current building and network-cell selection.
/// Domain-specific deletion remains in the dedicated deletion controllers.
/// </summary>
public sealed class BuildingSelectionDeletionCoordinator
{
    private readonly BuildingSelectionState selectionState;
    private readonly BuildingSelectionNetworkDeletionController networkDeletionController;
    private readonly BuildingSelectionBuildingDeletionController buildingDeletionController;
    private readonly TaxiwayPrefabRuleManager taxiwayPrefabRuleManager;
    private readonly PipelinePrefabRuleManager pipelinePrefabRuleManager;
    private readonly Action clearSelection;
    private readonly Action hideSelectionVisuals;
    private readonly Action resetDragInput;
    private readonly Action exitDeleteSelectionMode;
    private readonly Action<string> log;
    private readonly Action<string> logWarning;

    public BuildingSelectionDeletionCoordinator(
        BuildingSelectionState selectionState,
        BuildingSelectionNetworkDeletionController networkDeletionController,
        BuildingSelectionBuildingDeletionController buildingDeletionController,
        TaxiwayPrefabRuleManager taxiwayPrefabRuleManager,
        PipelinePrefabRuleManager pipelinePrefabRuleManager,
        Action clearSelection,
        Action hideSelectionVisuals,
        Action resetDragInput,
        Action exitDeleteSelectionMode,
        Action<string> log,
        Action<string> logWarning)
    {
        this.selectionState = selectionState;
        this.networkDeletionController = networkDeletionController;
        this.buildingDeletionController = buildingDeletionController;
        this.taxiwayPrefabRuleManager = taxiwayPrefabRuleManager;
        this.pipelinePrefabRuleManager = pipelinePrefabRuleManager;
        this.clearSelection = clearSelection;
        this.hideSelectionVisuals = hideSelectionVisuals;
        this.resetDragInput = resetDragInput;
        this.exitDeleteSelectionMode = exitDeleteSelectionMode;
        this.log = log;
        this.logWarning = logWarning;
    }

    public void DeleteSelected(
        bool deleteSelectionMode,
        Vector2Int selectionOrigin,
        int selectionWidth,
        int selectionDepth)
    {
        List<GameObject> buildingsToDelete = new List<GameObject>();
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
            FinishDeletion(clearSelection: true);
            exitDeleteSelectionMode?.Invoke();
            return;
        }

        log?.Invoke(
            $"Deleting {buildingsToDelete.Count} building(s), " +
            $"{roadsToDelete.Count} road cell(s), " +
            $"{taxiwaysToDelete.Count} taxiway cell(s), and " +
            $"{pipelinesToDelete.Count} pipeline cell(s).");

        foreach (GameObject building in buildingsToDelete)
        {
            buildingDeletionController?.DeleteBuilding(
                building,
                deleteSelectionMode,
                selectionOrigin,
                selectionWidth,
                selectionDepth);
        }

        foreach (Vector2Int cell in roadsToDelete)
            networkDeletionController?.DeleteRoadCell(cell);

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
                    networkDeletionController?.DeleteTaxiwayCell(cell);
            }
            else
            {
                logWarning?.Invoke(
                    "Taxiway deletion was cancelled because the visual " +
                    "modules could not be removed safely.");
            }
        }

        if (pipelinePrefabRuleManager != null)
        {
            foreach (Vector2Int cell in pipelinesToDelete)
                networkDeletionController?.DeletePipelineCell(cell);
        }

        FinishDeletion(clearSelection: true);
    }

    private void FinishDeletion(bool clearSelection)
    {
        if (clearSelection)
            clearSelectionCallback();

        hideSelectionVisuals?.Invoke();
        resetDragInput?.Invoke();
    }

    private void clearSelectionCallback()
    {
        clearSelection?.Invoke();
    }
}
