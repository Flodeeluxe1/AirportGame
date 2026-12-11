using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Tracks the screen-space drag path used to select visible walls or fences.
/// Selection ownership remains with BuildingSelectionController.
/// </summary>
public sealed class BuildingSelectionWallFencePaintController
{
    private const float PATH_SAMPLE_SPACING = 8f;
    private const float RETRACE_TOLERANCE = 16f;

    private readonly Func<Vector2, PlacedBuilding> findSelectableBuilding;
    private readonly Func<PlacedBuilding, bool> addToSelection;
    private readonly Func<GameObject, bool> removeFromSelection;
    private readonly List<Vector2> path = new List<Vector2>();
    private readonly List<GameObject> pathSelectedObjects = new List<GameObject>();

    private BuildCategory category;
    private bool isRetracingPath;

    public BuildingSelectionWallFencePaintController(
        Func<Vector2, PlacedBuilding> findSelectableBuilding,
        Func<PlacedBuilding, bool> addToSelection,
        Func<GameObject, bool> removeFromSelection)
    {
        this.findSelectableBuilding = findSelectableBuilding;
        this.addToSelection = addToSelection;
        this.removeFromSelection = removeFromSelection;
    }

    public void Begin(Vector2 startPosition, BuildCategory paintCategory)
    {
        category = paintCategory;
        isRetracingPath = false;
        path.Clear();
        path.Add(startPosition);
        pathSelectedObjects.Clear();
    }

    public bool AddStartingBuilding(PlacedBuilding building)
    {
        return building != null && addToSelection != null && addToSelection(building);
    }

    public bool UpdatePath(Vector2 previousScreenPosition, Vector2 currentScreenPosition)
    {
        Vector2 movement = currentScreenPosition - previousScreenPosition;
        float movementLength = movement.magnitude;
        if (movementLength < 1f)
            return false;

        Vector2 movementDirection = movement / movementLength;

        if (isRetracingPath && path.Count <= 1)
            isRetracingPath = false;

        if (!isRetracingPath && path.Count >= 2)
        {
            Vector2 lastPathDirection = path[path.Count - 1] - path[path.Count - 2];
            if (lastPathDirection.sqrMagnitude > 1f &&
                Vector2.Dot(lastPathDirection.normalized, movementDirection) < -0.5f)
                isRetracingPath = true;
        }

        bool pathChanged = false;
        if (isRetracingPath)
        {
            pathChanged = TryTrimPath(currentScreenPosition);
            if (path.Count <= 1)
                isRetracingPath = false;
        }
        else if (path.Count == 0)
        {
            path.Add(currentScreenPosition);
            pathChanged = true;
        }
        else
        {
            Vector2 lastPoint = path[path.Count - 1];
            float distanceFromLastPoint = Vector2.Distance(lastPoint, currentScreenPosition);
            bool cornerTurn = false;

            if (path.Count >= 2)
            {
                Vector2 lastPathDirection = (lastPoint - path[path.Count - 2]).normalized;
                cornerTurn = lastPathDirection.sqrMagnitude > 0.01f &&
                    Vector2.Dot(lastPathDirection, movementDirection) < 0.85f;
            }

            if (distanceFromLastPoint >= PATH_SAMPLE_SPACING || cornerTurn)
            {
                path.Add(currentScreenPosition);
                pathChanged = true;
            }
        }

        return pathChanged && RebuildSelection();
    }

    private bool TryTrimPath(Vector2 currentScreenPosition)
    {
        if (path.Count < 2)
            return false;

        float closestDistance = float.MaxValue;
        int closestSegmentIndex = -1;
        Vector2 closestPoint = Vector2.zero;

        for (int i = 0; i < path.Count - 1; i++)
        {
            Vector2 segmentStart = path[i];
            Vector2 segment = path[i + 1] - segmentStart;
            float segmentLengthSquared = segment.sqrMagnitude;
            if (segmentLengthSquared < 0.01f)
                continue;

            float t = Mathf.Clamp01(
                Vector2.Dot(currentScreenPosition - segmentStart, segment) /
                segmentLengthSquared);
            Vector2 projectedPoint = segmentStart + segment * t;
            float distance = Vector2.Distance(currentScreenPosition, projectedPoint);
            if (distance >= closestDistance)
                continue;

            closestDistance = distance;
            closestSegmentIndex = i;
            closestPoint = projectedPoint;
        }

        if (closestSegmentIndex < 0 || closestDistance > RETRACE_TOLERANCE)
            return false;

        int originalCount = path.Count;
        Vector2 originalLastPoint = path[originalCount - 1];
        Vector2 segmentOrigin = path[closestSegmentIndex];

        if (Vector2.Distance(segmentOrigin, closestPoint) < 1f)
        {
            path.RemoveRange(closestSegmentIndex + 1,
                path.Count - closestSegmentIndex - 1);
        }
        else
        {
            path[closestSegmentIndex + 1] = closestPoint;
            int removeIndex = closestSegmentIndex + 2;
            if (removeIndex < path.Count)
                path.RemoveRange(removeIndex, path.Count - removeIndex);
        }

        Vector2 newLastPoint = path[path.Count - 1];
        return path.Count != originalCount ||
            Vector2.Distance(originalLastPoint, newLastPoint) > 0.5f;
    }

    private bool RebuildSelection()
    {
        bool selectionChanged = false;
        for (int i = 0; i < pathSelectedObjects.Count; i++)
        {
            GameObject previous = pathSelectedObjects[i];
            if (previous != null && removeFromSelection != null)
                selectionChanged |= removeFromSelection(previous);
        }
        pathSelectedObjects.Clear();

        for (int segmentIndex = 0; segmentIndex < path.Count; segmentIndex++)
        {
            Vector2 segmentStart = path[segmentIndex];
            Vector2 segmentEnd = segmentIndex + 1 < path.Count
                ? path[segmentIndex + 1]
                : segmentStart;
            float distance = Vector2.Distance(segmentStart, segmentEnd);
            int sampleCount = Mathf.Max(1, Mathf.CeilToInt(distance / PATH_SAMPLE_SPACING));

            for (int sampleIndex = 0; sampleIndex <= sampleCount; sampleIndex++)
            {
                Vector2 samplePosition = Vector2.Lerp(
                    segmentStart, segmentEnd, sampleIndex / (float)sampleCount);
                PlacedBuilding building = findSelectableBuilding?.Invoke(samplePosition);

                if (building == null || building.Definition == null ||
                    building.Definition.category != category)
                    continue;

                GameObject selectedObject = building.gameObject;
                if (pathSelectedObjects.Contains(selectedObject))
                    continue;

                pathSelectedObjects.Add(selectedObject);
                if (addToSelection != null)
                    selectionChanged |= addToSelection(building);
            }
        }
        return selectionChanged;
    }
}
