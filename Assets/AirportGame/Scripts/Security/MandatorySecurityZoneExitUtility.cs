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
    private static readonly Dictionary<Vector2Int, int> CandidateDistances =
        new Dictionary<Vector2Int, int>();
    private static readonly Queue<Vector2Int> DistanceQueue =
        new Queue<Vector2Int>();
    private static readonly List<Vector2Int> SecurityCells =
        new List<Vector2Int>();
    private static readonly List<Vector2Int> OrderedCandidates =
        new List<Vector2Int>();
    private static Vector2Int searchOriginCell;

    public static IEnumerator ExitSecurityZone(
        AirportSecurityManager securityManager,
        PedestrianMovementController movement,
        PedestrianPathfinder pathfinder,
        InteractionController interactions)
    {
        if (securityManager == null)
            securityManager = Object.FindAnyObjectByType<AirportSecurityManager>();
        while (securityManager == null)
        {
            yield return null;
            securityManager = Object.FindAnyObjectByType<AirportSecurityManager>();
        }
        if (securityManager.GetAirportSecurity() < 1 || movement == null)
            yield break;

        while (pathfinder == null)
        {
            yield return null;
            pathfinder = Object.FindAnyObjectByType<PedestrianPathfinder>();
        }

        PedestrianAccessProfile profile = movement.PathAccessProfile;
        while (profile == null || !profile.IsSecurityScreened)
        {
            yield return null;
            profile = movement.PathAccessProfile;
        }

        GridManager grid = Object.FindAnyObjectByType<GridManager>();
        while (grid == null)
        {
            yield return null;
            grid = Object.FindAnyObjectByType<GridManager>();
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

        if (interactions != null && interactions.isActiveAndEnabled)
            interactions.SetExternallyControlled(true);

        // External-control acquisition clears this flag, so restore it only
        // after taking control and immediately before requesting the route.
        movement.SetScreeningExitTransit(true);

        while (true)
        {
            if (!TryFindExitDestination(
                    grid, pathfinder, movement, profile, out Vector3 destination))
            {
                yield return WaitForSimulationSeconds(1.0);
                continue;
            }

            if (!movement.MoveToQueued(
                    destination, PedestrianPathfinder.PathRequestPriority.Mandatory))
            {
                yield return WaitForSimulationSeconds(1.0);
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

            yield return WaitForSimulationSeconds(1.0);
        }
    }

    private static IEnumerator WaitForSimulationSeconds(double durationSeconds)
    {
        double dueTime = GameTimeManager.SimulationTime +
                         System.Math.Max(0.0, durationSeconds);
        while (GameTimeManager.SimulationTime < dueTime)
            yield return null;
    }

    private static int CompareCandidateDistance(Vector2Int a, Vector2Int b)
    {
        int distanceA =
            Mathf.Abs(a.x - searchOriginCell.x) +
            Mathf.Abs(a.y - searchOriginCell.y);
        int distanceB =
            Mathf.Abs(b.x - searchOriginCell.x) +
            Mathf.Abs(b.y - searchOriginCell.y);
        return distanceA.CompareTo(distanceB);
    }

    private static void AddDistanceCell(
        Vector2Int cell,
        int distance,
        GridManager grid)
    {
        if (!grid.IsInsideGrid(cell) || CandidateDistances.ContainsKey(cell))
            return;

        CandidateDistances.Add(cell, distance);
        DistanceQueue.Enqueue(cell);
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
        CandidateDistances.Clear();
        DistanceQueue.Clear();
        OrderedCandidates.Clear();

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
            Vector2Int cell = SecurityCells[i];
            if (CandidateDistances.ContainsKey(cell))
                continue;
            CandidateDistances.Add(cell, 0);
            DistanceQueue.Enqueue(cell);
        }

        while (DistanceQueue.Count > 0)
        {
            Vector2Int cell = DistanceQueue.Dequeue();
            int distance = CandidateDistances[cell];
            if (distance >= 6)
                continue;

            AddDistanceCell(cell + Vector2Int.right, distance + 1, grid);
            AddDistanceCell(cell + Vector2Int.left, distance + 1, grid);
            AddDistanceCell(cell + Vector2Int.up, distance + 1, grid);
            AddDistanceCell(cell + Vector2Int.down, distance + 1, grid);
        }

        searchOriginCell = grid.WorldToGrid(movement.transform.position);
        foreach (KeyValuePair<Vector2Int, int> entry in CandidateDistances)
        {
            if (entry.Value >= 3 && entry.Value <= 6 &&
                pathfinder.IsWalkable(entry.Key))
                OrderedCandidates.Add(entry.Key);
        }

        OrderedCandidates.Sort(CompareCandidateDistance);
        for (int i = 0; i < OrderedCandidates.Count; i++)
        {
            Vector2Int candidate = OrderedCandidates[i];
            Vector3 candidateWorld = grid.GridToWorldCenter(candidate);
            candidateWorld.y = movement.transform.position.y;
            if (!pathfinder.TryGetSecurityAreaAtWorldPosition(
                    candidateWorld, out SecurityArea candidateArea) ||
                candidateArea != SecurityArea.Secure ||
                !movement.CanAccessSecurityAreaAtWorldPosition(candidateWorld))
                continue;

            List<Vector2Int> path = pathfinder.FindPath(
                searchOriginCell, candidate, profile, true);
            if (path == null || path.Count == 0)
                continue;

            destination = candidateWorld;
            return true;
        }

        return false;
        destination.y = movement.transform.position.y;
        return true;
    }
}
