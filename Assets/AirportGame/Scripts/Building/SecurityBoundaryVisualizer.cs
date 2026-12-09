using System.Collections.Generic;\nusing UnityEngine;

/// <summary>
/// Editor-only visualization of the virtual security boundary generated
/// by a placed body scanner. The boundary uses the same prefab-center grid snapping and wall/fence
/// endpoint detection as SecurityAreaClassifier.
/// </summary>
[DisallowMultipleComponent]
public class SecurityBoundaryVisualizer : MonoBehaviour
{
    [SerializeField] private bool showBoundaryGizmo = true;
    [SerializeField, Min(0f)] private float lineHeight = 0.05f;

    private GridManager gridManager;
    private EdgeOccupancy edgeOccupancy;

    private void OnDrawGizmos()
    {
        if (!showBoundaryGizmo)
            return;

        PlacedBuilding placedBuilding = GetComponent<PlacedBuilding>();
        PassengerJourneyServicePoint servicePoint =
            GetComponent<PassengerJourneyServicePoint>();
        if (placedBuilding == null || servicePoint == null ||
            servicePoint.Role != PassengerJourneyStationRole.BodySecurity)
        {
            return;
        }

        ResolveReferences();
        if (gridManager == null || edgeOccupancy == null)
            return;

        // Scanners inside a Security Zone contribute to the zone's shared
        // perimeter boundary, so do not draw the legacy individual scanner line.
        ZoneManager zoneManager = FindAnyObjectByType<ZoneManager>();
        if (zoneManager != null)
        {
            Vector2Int scannerCell =
                gridManager.WorldToGrid(transform.position);
            IReadOnlyList<ZoneData> zones = zoneManager.Zones;
            for (int i = 0; i < zones.Count; i++)
            {
                ZoneData zone = zones[i];
                if (zone != null &&
                    zone.Type == ZoneType.Security &&
                    zone.ContainsCell(scannerCell))
                {
                    return;
                }
            }
        }

        Vector3 localX = transform.right;
        bool alongGridX = Mathf.Abs(localX.x) >= Mathf.Abs(localX.z);
        int axisSign = alongGridX
            ? (localX.x >= 0f ? 1 : -1)
            : (localX.z >= 0f ? 1 : -1);

        Vector2Int positiveStep = alongGridX
            ? new Vector2Int(axisSign, 0)
            : new Vector2Int(0, axisSign);
        Vector2Int negativeStep = -positiveStep;

        // Keep this calculation in sync with SecurityAreaClassifier:
        // the prefab root position defines the boundary center, not the
        // lower-corner footprint origin stored by PlacedBuilding.
        Vector3 scannerLocalPosition =
            transform.position - gridManager.transform.position;
        float cellSize = gridManager.CellSize;
        Vector2Int scannerCenterCell =
            gridManager.WorldToGrid(transform.position);

        Vector2Int boundaryStartCell = alongGridX
            ? new Vector2Int(
                scannerCenterCell.x,
                Mathf.RoundToInt(scannerLocalPosition.z / cellSize))
            : new Vector2Int(
                Mathf.RoundToInt(scannerLocalPosition.x / cellSize),
                scannerCenterCell.y);

        Vector3 scannerCenter = gridManager.GridToWorld(boundaryStartCell);
        if (alongGridX)
            scannerCenter.x += cellSize * 0.5f;
        else
            scannerCenter.z += cellSize * 0.5f;
        scannerCenter.y = transform.position.y + lineHeight;

        bool foundPositive = TryFindWall(
            boundaryStartCell,
            positiveStep,
            out Vector3 positivePoint);

        bool foundNegative = TryFindWall(
            boundaryStartCell,
            negativeStep,
            out Vector3 negativePoint);

        if (foundPositive && foundNegative)
        {
            Gizmos.color = new Color(0.2f, 0.95f, 0.45f, 1f);
            Gizmos.DrawLine(negativePoint, positivePoint);
        }
        else
        {
            Gizmos.color = new Color(1f, 0.65f, 0.1f, 1f);

            if (foundNegative)
                Gizmos.DrawLine(negativePoint, scannerCenter);

            if (foundPositive)
                Gizmos.DrawLine(scannerCenter, positivePoint);

            Vector3 axis = alongGridX
                ? Vector3.right * axisSign
                : Vector3.forward * axisSign;

            if (!foundNegative)
                Gizmos.DrawLine(scannerCenter, scannerCenter - axis * gridManager.CellSize * 2f);

            if (!foundPositive)
                Gizmos.DrawLine(scannerCenter, scannerCenter + axis * gridManager.CellSize * 2f);
        }

        Gizmos.color = Color.white;
        Gizmos.DrawWireSphere(scannerCenter, gridManager.CellSize * 0.12f);
    }

    private void ResolveReferences()
    {
        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (edgeOccupancy == null)
            edgeOccupancy = FindAnyObjectByType<EdgeOccupancy>();
    }

    private bool TryFindWall(
        Vector2Int scannerCell,
        Vector2Int step,
        out Vector3 wallPoint)
    {
        wallPoint = default;
        Vector2Int currentCell = scannerCell;
        int maximumSteps = gridManager.Width + gridManager.Height;

        for (int i = 0; i < maximumSteps; i++)
        {
            GridEdge sharedEdge = GetSharedEdge(currentCell, step);

            if (IsWallOrFence(sharedEdge))
            {
                wallPoint = GetEdgeCenter(sharedEdge);
                wallPoint.y = transform.position.y + lineHeight;
                return true;
            }

            Vector2Int nextCell = currentCell + step;
            if (!gridManager.IsInsideGrid(nextCell))
                return false;

            currentCell = nextCell;
        }

        return false;
    }

    private static GridEdge GetSharedEdge(
        Vector2Int cell,
        Vector2Int step)
    {
        if (step.x > 0)
        {
            return new GridEdge(
                cell + Vector2Int.right,
                EdgeDirection.Vertical);
        }

        if (step.x < 0)
        {
            return new GridEdge(
                cell,
                EdgeDirection.Vertical);
        }

        if (step.y > 0)
        {
            return new GridEdge(
                cell + Vector2Int.up,
                EdgeDirection.Horizontal);
        }

        return new GridEdge(
            cell,
            EdgeDirection.Horizontal);
    }

    private bool IsWallOrFence(GridEdge edge)
    {
        if (!edgeOccupancy.TryGetOccupant(
                edge,
                out GameObject occupant) ||
            occupant == null)
        {
            return false;
        }

        PlacedBuilding boundary = occupant.GetComponent<PlacedBuilding>();
        if (boundary == null || boundary.Definition == null)
            return false;

        BuildCategory category = boundary.Definition.category;
        return category == BuildCategory.Wall ||
               category == BuildCategory.Fence;
    }

    private Vector3 GetEdgeCenter(GridEdge edge)
    {
        Vector3 point = gridManager.GridToWorld(edge.cell);

        if (edge.direction == EdgeDirection.Vertical)
            point.z += gridManager.CellSize * 0.5f;
        else
            point.x += gridManager.CellSize * 0.5f;

        return point;
    }
}
