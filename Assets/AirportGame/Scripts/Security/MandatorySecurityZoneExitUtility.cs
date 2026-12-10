using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Shared mandatory post-screening route. The scanner animation exit remains
/// an animation anchor; this routine selects a separate walkable destination
/// 3-6 grid cells beyond the Security Zone perimeter.
/// </summary>
public static class MandatorySecurityZoneExitUtility
{
    private static readonly HashSet<Vector2Int> CandidateCells =
        new HashSet<Vector2Int>();
    private static readonly List<Vector2Int> SecurityCells =
        new List<Vector2Int>();

    public static IEnumerator ExitSecurityZone(
        AirportSecurityManager securityManager,
        PedestrianMovementController movement,
        PedestrianPathfinder pathfinder,
        InteractionController interactions)
    {
        if (securityManager == null || securityManager.GetAirportSecurity() < 1 ||
            movement == null || pathfinder == null)
            yield break;

        PedestrianAccessProfile profile = movement.PathAccessProfile;
        if (profile == null || !profile.IsSecurityScreened)
            yield break;

        if (!pathfinder.TryGetSecurityAreaAtWorldPosition(
                movement.transform.position, out SecurityArea currentArea) ||
            currentArea != SecurityArea.Security)
            yield break;

        if (interactions != null && interactions.isActiveAndEnabled)
            interactions.SetExternallyControlled(true);

        // External-control acquisition clears this flag, so restore it only
        // after taking control and immediately before requesting the route.
        movement.SetScreeningExitTransit(true);

        GridManager grid = FindAnyObjectByType<GridManager>();
        while (grid == null)
        {
            yield return null;
            grid = FindAnyObjectByType<GridManager>();
        }

        bool hasCurrentArea = pathfinder.TryGetSecurityAreaAtWorldPosition(
            movement.transform.position, out SecurityArea currentArea);
        while (!hasCurrentArea)
        {
            yield return null;
            hasCurrentArea = pathfinder.TryGetSecurityAreaAtWorldPosition(
                movement.transform.position, out currentArea);
        }
        if (currentArea != SecurityArea.Security)
            yield break;

        while (true)
        {
            if (!TryFindExitDestination(
                    grid, pathfinder, movement, profile, out Vector3 destination))
            {
                yield return new WaitForSeconds(1f);
                continue;
            }

            if (!movement.MoveToQueued(
                    destination, PedestrianPathfinder.PathRequestPriority.Mandatory))
            {
                yield return new WaitForSeconds(1f);
                continue;
            }

            while (movement.IsMoving || movement.IsPathPending)
                yield return null;

            if (movement.HasArrived &&
                pathfinder.TryGetSecurityAreaAtWorldPosition(
                    movement.transform.position, out SecurityArea arrivedArea) &&
                arrivedArea == SecurityArea.Secure)
            {
                movement.CompleteScreeningExitAtCurrentPosition();
                yield break;
            }

            yield return new WaitForSeconds(1f);
        }
    }

    private static bool TryFindExitDestination(
        GridManager grid,
        PedestrianPathfinder pathfinder,
        PedestrianMovementController movement,
        PedestrianAccessProfile profile,
        out Vector3 destination)
    {
        destination = default;
        SecurityCells.Clear();
        CandidateCells.Clear();

        for (int x = 0; x < grid.Width; x++)
        {
            for (int z = 0; z < grid.Height; z++)
            {
                Vector2Int cell = new Vector2Int(x, z);
                Vector3 world = grid.GridToWorldCenter(cell);
                if (pathfinder.TryGetSecurityAreaAtWorldPosition(
                        world, out SecurityArea area) &&
                    area == SecurityArea.Security)
                    SecurityCells.Add(cell);
            }
        }

        if (SecurityCells.Count == 0)
            return false;

        for (int i = 0; i < SecurityCells.Count; i++)
        {
            Vector2Int zoneCell = SecurityCells[i];
            for (int dx = -6; dx <= 6; dx++)
            {
                int remaining = 6 - Mathf.Abs(dx);
                for (int dz = -remaining; dz <= remaining; dz++)
                {
                    int distance = Mathf.Abs(dx) + Mathf.Abs(dz);
                    if (distance < 3 || distance > 6)
                        continue;

                    CandidateCells.Add(zoneCell + new Vector2Int(dx, dz));
                }
            }
        }

        Vector2Int start = grid.WorldToGrid(movement.transform.position);
        int bestPathLength = int.MaxValue;
        Vector2Int bestCell = default;
        bool found = false;

        foreach (Vector2Int candidate in CandidateCells)
        {
            if (!pathfinder.IsWalkable(candidate))
                continue;

            int nearestZoneDistance = int.MaxValue;
            for (int i = 0; i < SecurityCells.Count; i++)
            {
                Vector2Int zoneCell = SecurityCells[i];
                int distance =
                    Mathf.Abs(candidate.x - zoneCell.x) +
                    Mathf.Abs(candidate.y - zoneCell.y);
                if (distance < nearestZoneDistance)
                    nearestZoneDistance = distance;
                if (nearestZoneDistance < 3)
                    break;
            }
            if (nearestZoneDistance < 3 || nearestZoneDistance > 6)
                continue;

            Vector3 candidateWorld = grid.GridToWorldCenter(candidate);
            candidateWorld.y = movement.transform.position.y;
            if (!pathfinder.TryGetSecurityAreaAtWorldPosition(
                    candidateWorld, out SecurityArea candidateArea) ||
                candidateArea != SecurityArea.Secure ||
                !movement.CanAccessSecurityAreaAtWorldPosition(candidateWorld))
                continue;

            List<Vector2Int> path = pathfinder.FindPath(
                start, candidate, profile, true);
            if (path == null || path.Count == 0 || path.Count >= bestPathLength)
                continue;

            bestPathLength = path.Count;
            bestCell = candidate;
            found = true;
        }

        if (!found)
            return false;

        destination = grid.GridToWorldCenter(bestCell);
        destination.y = movement.transform.position.y;
        return true;
    }
}
