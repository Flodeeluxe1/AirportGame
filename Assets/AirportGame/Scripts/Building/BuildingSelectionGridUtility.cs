using UnityEngine;

/// <summary>
/// Grid-space calculations shared by building selection operations.
/// </summary>
public static class BuildingSelectionGridUtility
{
    public static bool TryGetGridPositionFromMouse(
        Camera mainCamera,
        GridManager gridManager,
        Vector2 screenPosition,
        out Vector2Int gridPosition)
    {
        gridPosition = Vector2Int.zero;

        if (mainCamera == null || gridManager == null)
            return false;

        Ray ray = mainCamera.ScreenPointToRay(screenPosition);
        Plane gridPlane = new Plane(Vector3.up, gridManager.transform.position);

        if (!gridPlane.Raycast(ray, out float distance))
            return false;

        Vector3 worldPoint = ray.GetPoint(distance);
        gridPosition = gridManager.WorldToGrid(worldPoint);
        return gridManager.IsInsideGrid(gridPosition);
    }

    public static void GetSelectionGridArea(
        Vector2Int dragStartGridPosition,
        Vector2Int dragCurrentGridPosition,
        out Vector2Int origin,
        out int width,
        out int depth)
    {
        int minX = Mathf.Min(dragStartGridPosition.x, dragCurrentGridPosition.x);
        int maxX = Mathf.Max(dragStartGridPosition.x, dragCurrentGridPosition.x);
        int minZ = Mathf.Min(dragStartGridPosition.y, dragCurrentGridPosition.y);
        int maxZ = Mathf.Max(dragStartGridPosition.y, dragCurrentGridPosition.y);

        origin = new Vector2Int(minX, minZ);
        width = maxX - minX + 1;
        depth = maxZ - minZ + 1;
    }

    public static bool IsBuildingInsideGridSelection(
        PlacedBuilding building,
        Vector2Int selectionOrigin,
        int selectionWidth,
        int selectionDepth)
    {
        if (building == null || building.IsSurfacePlaced)
            return false;

        int minX = selectionOrigin.x;
        int maxX = selectionOrigin.x + selectionWidth - 1;
        int minZ = selectionOrigin.y;
        int maxZ = selectionOrigin.y + selectionDepth - 1;

        if (building.IsEdgeBuilding)
            return DoesEdgeBuildingOverlapSelection(building, minX, maxX, minZ, maxZ);

        int buildingMinX = building.Origin.x;
        int buildingMaxX = building.Origin.x + building.Width - 1;
        int buildingMinZ = building.Origin.y;
        int buildingMaxZ = building.Origin.y + building.Depth - 1;

        return buildingMaxX >= minX &&
               buildingMinX <= maxX &&
               buildingMaxZ >= minZ &&
               buildingMinZ <= maxZ;
    }

    private static bool DoesEdgeBuildingOverlapSelection(
        PlacedBuilding building,
        int minX,
        int maxX,
        int minZ,
        int maxZ)
    {
        int edgeLength = Mathf.Max(1, building.EdgeLength);

        for (int i = 0; i < edgeLength; i++)
        {
            Vector2Int edgeCell = building.Origin;

            if (building.EdgeDirection == EdgeDirection.Horizontal)
            {
                edgeCell.x += i;

                if (IsCellInsideSelection(edgeCell.x, edgeCell.y, minX, maxX, minZ, maxZ))
                    return true;

                Vector2Int oppositeSide = edgeCell + Vector2Int.down;
                if (IsCellInsideSelection(oppositeSide.x, oppositeSide.y, minX, maxX, minZ, maxZ))
                    return true;
            }
            else
            {
                edgeCell.y += i;

                if (IsCellInsideSelection(edgeCell.x, edgeCell.y, minX, maxX, minZ, maxZ))
                    return true;

                Vector2Int oppositeSide = edgeCell + Vector2Int.left;
                if (IsCellInsideSelection(oppositeSide.x, oppositeSide.y, minX, maxX, minZ, maxZ))
                    return true;
            }
        }

        return false;
    }

    private static bool IsCellInsideSelection(
        int x,
        int z,
        int minX,
        int maxX,
        int minZ,
        int maxZ)
    {
        return x >= minX && x <= maxX &&
               z >= minZ && z <= maxZ;
    }
}
