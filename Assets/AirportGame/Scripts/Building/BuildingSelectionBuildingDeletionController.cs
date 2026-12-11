using System;

using UnityEngine;

/// <summary>
/// Performs building and area-surface cleanup for selection deletion.
/// </summary>
public sealed class BuildingSelectionBuildingDeletionController
{
    private readonly GridOccupancy gridOccupancy;
    private readonly EdgeOccupancy edgeOccupancy;
    private readonly GridSurface gridSurface;
    private readonly FoundationTilemapController foundationTilemapController;
    private readonly Action<string> log;
    private readonly Action<string> logWarning;
    private readonly Action<GameObject> destroy;

    public BuildingSelectionBuildingDeletionController(
        GridOccupancy gridOccupancy,
        EdgeOccupancy edgeOccupancy,
        GridSurface gridSurface,
        FoundationTilemapController foundationTilemapController,
        Action<string> log,
        Action<string> logWarning,
        Action<GameObject> destroy)
    {
        this.gridOccupancy = gridOccupancy;
        this.edgeOccupancy = edgeOccupancy;
        this.gridSurface = gridSurface;
        this.foundationTilemapController = foundationTilemapController;
        this.log = log;
        this.logWarning = logWarning;
        this.destroy = destroy;
    }

    public void DeleteBuilding(
        GameObject building,
        bool deleteSelectionMode,
        Vector2Int selectionOrigin,
        int selectionWidth,
        int selectionDepth)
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
            // Selection bounds are supplied by the owning controller.

            int removedCells = 0;

            TarmacTilemapController tarmacTilemapController = null;
            TarmacPedestrianTilemapController pedestrianTarmacTilemapController = null;
            if (isTarmac)
                tarmacTilemapController = UnityEngine.Object.FindAnyObjectByType<TarmacTilemapController>();
            if (isPedestrianTarmac)
                pedestrianTarmacTilemapController = UnityEngine.Object.FindAnyObjectByType<TarmacPedestrianTilemapController>();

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
                            UnityEngine.Object.FindAnyObjectByType<FloorFinishRenderer>();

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

            log?.Invoke(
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

            log?.Invoke($"Deleted remaining area object: {displayName}");
            destroy?.Invoke(building);
            return;
        }

        AircraftGate aircraftGate = building.GetComponent<AircraftGate>();

        if (aircraftGate != null)
        {
            string gateStableId = aircraftGate.StableId;

            if (!string.IsNullOrWhiteSpace(gateStableId))
            {
                FlightManagementUIController flightManagement =
                    UnityEngine.Object.FindAnyObjectByType<FlightManagementUIController>();

                if (flightManagement != null)
                {
                    flightManagement.CancelScheduledFlightsForGate(
                        gateStableId
                    );
                }
                else
                {
                    logWarning?.Invoke(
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

        log?.Invoke($"Deleted building: {displayName}");
        destroy?.Invoke(building);
    
    }
}
