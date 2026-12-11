using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Shared intersection reservation lifecycle for road vehicles.
/// The owning vehicle controller remains the reservation identity used by
/// IntersectionManager, preserving spawn-ID priority and existing ownership.
/// </summary>
public sealed class RoadIntersectionAgent
{
    private readonly Component owner;
    private readonly IntersectionManager intersectionManager;
    private readonly RoadNetwork roadNetwork;
    private readonly GridManager gridManager;
    private readonly int lookAheadModules;
    private readonly int clearModules;

    private bool waitingForIntersection;
    private bool hasIntersectionReservation;
    private Vector2Int requestedIntersection;
    private Vector2Int reservedIntersection;
    private int requestedIntersectionPathIndex = -1;
    private int reservedIntersectionPathIndex = -1;

    public bool IsWaitingForIntersection => waitingForIntersection;
    public bool HasReservation => hasIntersectionReservation;
    public Vector2Int RequestedIntersection => requestedIntersection;
    public Vector2Int ReservedIntersection => reservedIntersection;
    public int ReservedPathIndex => reservedIntersectionPathIndex;
    public int RequestedPathIndex => requestedIntersectionPathIndex;

    public RoadIntersectionAgent(
        Component owner,
        IntersectionManager intersectionManager,
        RoadNetwork roadNetwork,
        GridManager gridManager,
        int lookAheadModules,
        int clearModules)
    {
        this.owner = owner;
        this.intersectionManager = intersectionManager;
        this.roadNetwork = roadNetwork;
        this.gridManager = gridManager;
        this.lookAheadModules = Mathf.Max(0, lookAheadModules);
        this.clearModules = Mathf.Max(1, clearModules);
    }

    /// <summary>
    /// Returns true while the vehicle must hold before its next intersection.
    /// Use nearest-route-index mode for vehicles following smoothed paths whose
    /// transform can be between original route nodes.
    /// </summary>
    public bool ShouldHold(
        IReadOnlyList<Vector2Int> route,
        int currentPathIndex,
        int lastPathIndexToCheck = -1,
        bool useNearestRouteIndex = false,
        bool releaseAtPathEnd = false,
        bool skipCurrentIntersectionAfterRelease = false)
    {
        if (intersectionManager == null ||
            roadNetwork == null ||
            gridManager == null ||
            route == null ||
            route.Count == 0)
        {
            return false;
        }

        int routeIndex = useNearestRouteIndex
            ? GetNearestPathIndex(route)
            : Mathf.Clamp(currentPathIndex, 0, route.Count - 1);

        bool releasedReservationThisCall = false;

        if (hasIntersectionReservation)
        {
            int releaseIndex =
                reservedIntersectionPathIndex + clearModules;

            bool routeCleared = routeIndex >= releaseIndex;
            bool pathEnded =
                releaseAtPathEnd && routeIndex >= route.Count - 1;

            if (routeCleared || pathEnded)
            {
                intersectionManager.Release(reservedIntersection, owner);
                ClearReservation();
                releasedReservationThisCall = true;
            }
            else
            {
                return false;
            }
        }

        int scanStart = Mathf.Max(
            0,
            routeIndex +
            (releasedReservationThisCall && skipCurrentIntersectionAfterRelease
                ? 1
                : 0));

        int lastIndex = lastPathIndexToCheck < 0
            ? route.Count - 1
            : Mathf.Min(lastPathIndexToCheck, route.Count - 1);

        int nextIntersectionIndex = -1;
        Vector2Int nextIntersection = Vector2Int.zero;

        for (int i = scanStart; i <= lastIndex; i++)
        {
            Vector2Int anchor = roadNetwork.GetRoadAnchor(route[i]);
            if (!roadNetwork.IsIntersection(anchor))
                continue;

            nextIntersectionIndex = i;
            nextIntersection = anchor;
            break;
        }

        if (nextIntersectionIndex < 0)
        {
            CancelWaitingRequest();
            return false;
        }

        int holdingPathIndex = Mathf.Max(
            0,
            nextIntersectionIndex - lookAheadModules);

        if (routeIndex < holdingPathIndex)
            return false;

        if (waitingForIntersection &&
            requestedIntersection != nextIntersection)
        {
            CancelWaitingRequest();
        }

        if (!waitingForIntersection)
        {
            requestedIntersection = nextIntersection;
            requestedIntersectionPathIndex = nextIntersectionIndex;
            waitingForIntersection = true;

            intersectionManager.RequestEntry(
                requestedIntersection,
                owner);
        }

        if (!intersectionManager.HasReservation(
                requestedIntersection,
                owner))
        {
            return true;
        }

        reservedIntersection = requestedIntersection;
        reservedIntersectionPathIndex = requestedIntersectionPathIndex;
        hasIntersectionReservation = true;
        waitingForIntersection = false;
        requestedIntersectionPathIndex = -1;
        return false;
    }

    public bool OwnsCurrentReservation()
    {
        return hasIntersectionReservation &&
               intersectionManager != null &&
               intersectionManager.HasReservation(
                   reservedIntersection,
                   owner);
    }

    /// <summary>
    /// Cancels pending requests and releases any reservation owned by this
    /// vehicle. Call when the vehicle is disabled, despawned or rerouted.
    /// </summary>
    public void ReleaseAll()
    {
        if (intersectionManager != null && owner != null)
            intersectionManager.CancelRequest(owner);

        waitingForIntersection = false;
        hasIntersectionReservation = false;
        requestedIntersectionPathIndex = -1;
        reservedIntersectionPathIndex = -1;
    }

    private int GetNearestPathIndex(IReadOnlyList<Vector2Int> route)
    {
        int nearestIndex = 0;
        float nearestDistance = float.MaxValue;
        Vector3 currentPosition = owner.transform.position;
        currentPosition.y = 0f;

        for (int i = 0; i < route.Count; i++)
        {
            Vector3 roadPosition =
                roadNetwork.GetRoadCenterWorldPosition(route[i], gridManager);
            roadPosition.y = 0f;

            float distance =
                (roadPosition - currentPosition).sqrMagnitude;

            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearestIndex = i;
            }
        }

        return nearestIndex;
    }

    private void CancelWaitingRequest()
    {
        if (waitingForIntersection)
            intersectionManager.CancelRequest(owner);

        waitingForIntersection = false;
        requestedIntersectionPathIndex = -1;
    }

    private void ClearReservation()
    {
        hasIntersectionReservation = false;
        reservedIntersectionPathIndex = -1;
    }
}
