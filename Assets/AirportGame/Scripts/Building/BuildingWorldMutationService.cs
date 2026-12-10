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
}
