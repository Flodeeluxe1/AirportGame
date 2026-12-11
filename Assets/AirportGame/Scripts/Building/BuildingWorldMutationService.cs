using UnityEngine;

/// <summary>
/// Coordinates release of a placed building's ownership across the
/// domain-specific world state systems. Those systems remain the owners
/// of their own data; this service keeps the cross-system cleanup consistent.
/// </summary>
public static class BuildingWorldMutationService
{
    public static void ReleaseBuildingOwnership(
        GameObject building,
        GridOccupancy gridOccupancy,
        EdgeOccupancy edgeOccupancy,
        GridSurface gridSurface)
    {
        if (building == null)
            return;

        if (gridOccupancy != null)
            gridOccupancy.ReleaseBuilding(building);

        if (edgeOccupancy != null)
            edgeOccupancy.ReleaseBuilding(building);

        if (gridSurface != null)
        {
            gridSurface.ReleaseSurfaceOwner(building);
            gridSurface.ReleaseObstacleOwner(building);
        }
    }

    public static void RegisterCellBuilding(
        GameObject building,
        PlacedBuilding placedBuilding,
        GridOccupancy gridOccupancy,
        BuildableDefinition definition,
        Vector2Int origin,
        int width,
        int depth,
        int rotation)
    {
        if (building == null || placedBuilding == null || gridOccupancy == null)
            return;

        gridOccupancy.Occupy(origin, width, depth, building);
        placedBuilding.Initialize(definition, origin, width, depth, rotation);
    }
}
