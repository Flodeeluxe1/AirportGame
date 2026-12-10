using System;
using UnityEngine;

/// <summary>
/// Shared ordered raycast queries for placement interactions that need to
/// inspect multiple hits and select the first hit matching their own rules.
/// </summary>
public static class BuildingPointerQuery
{
    /// <summary>
    /// Returns all raycast hits ordered from nearest to farthest.
    /// Callers remain responsible for deciding which hit is a valid candidate
    /// and whether unrelated colliders should block their interaction.
    /// </summary>
    public static RaycastHit[] RaycastAllSorted(
        Ray ray,
        float maxDistance,
        int layerMask,
        QueryTriggerInteraction triggerInteraction)
    {
        RaycastHit[] hits = Physics.RaycastAll(
            ray,
            maxDistance,
            layerMask,
            triggerInteraction);

        Array.Sort(
            hits,
            (a, b) => a.distance.CompareTo(b.distance));

        return hits;
    }
}
