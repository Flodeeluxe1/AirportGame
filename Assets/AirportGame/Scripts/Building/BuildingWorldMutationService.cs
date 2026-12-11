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

    public static void ReleaseCellBuilding(
        GameObject building,
        GridOccupancy gridOccupancy)
    {
        if (building == null || gridOccupancy == null)
            return;

        gridOccupancy.ReleaseBuilding(building);
    }

    public static void ReleaseEdgeBuilding(
        GameObject building,
        EdgeOccupancy edgeOccupancy)
    {
        if (building == null || edgeOccupancy == null)
            return;

        edgeOccupancy.ReleaseBuilding(building);
    }

    public static void ReleaseEdgeOccupancy(
        EdgeOccupancy edgeOccupancy,
        GridEdge edge)
    {
        if (edgeOccupancy == null)
            return;

        edgeOccupancy.Release(edge);
    }

    public static void RegisterCellOccupancy(
        GameObject building,
        GridOccupancy gridOccupancy,
        Vector2Int origin,
        int width,
        int depth)
    {
        if (building == null || gridOccupancy == null)
            return;

        gridOccupancy.Occupy(origin, width, depth, building);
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

    public static void RegisterEdgeBuilding(
        GameObject building,
        PlacedBuilding placedBuilding,
        EdgeOccupancy edgeOccupancy,
        BuildableDefinition definition,
        GridEdge edge)
    {
        if (building == null || placedBuilding == null || edgeOccupancy == null)
            return;

        int rotation = edge.direction == EdgeDirection.Horizontal ? 0 : 90;
        placedBuilding.Initialize(
            definition,
            edge.cell,
            1,
            1,
            rotation
        );

        edgeOccupancy.Occupy(edge, building);
    }

    public static void RegisterEdgeOccupancy(
        GameObject building,
        EdgeOccupancy edgeOccupancy,
        GridEdge edge)
    {
        if (building == null || edgeOccupancy == null)
            return;

        edgeOccupancy.Occupy(edge, building);
    }

    public static void RegisterAreaSurface(
        GridSurface gridSurface,
        GameObject owner,
        Vector2Int origin,
        int width,
        int depth,
        BuildSurface surface)
    {
        if (gridSurface == null)
            return;

        gridSurface.SetSurfaceArea(
            origin,
            width,
            depth,
            surface,
            owner);
    }

    public static void RegisterFoundationBoundaryWall(
        GameObject wall,
        PlacedBuilding placedWall,
        EdgeOccupancy edgeOccupancy,
        BuildableDefinition definition,
        GridEdge edge,
        FoundationBoundaryOwnership boundaryOwnership)
    {
        if (wall == null || placedWall == null || edgeOccupancy == null)
            return;

        placedWall.InitializeEdge(
            definition,
            edge.cell,
            1,
            edge.direction);

        edgeOccupancy.Occupy(edge, wall);

        if (boundaryOwnership != null)
            boundaryOwnership.RegisterBoundaryObject(wall);
    }

}
