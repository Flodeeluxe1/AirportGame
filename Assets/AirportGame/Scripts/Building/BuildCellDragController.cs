using System;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed class BuildCellDragController
{
    private const float SampleSpacing = 8f;

    private readonly CellPlacementHandler cellHandler;
    private readonly Func<Vector2, bool> updatePlacementPosition;
    private readonly Func<bool> isPointerOverBuildUI;

    private bool isDragging;
    private Vector2 lastScreenPosition;
    private Vector2Int lastGridPosition;
    private bool hasLastGridPosition;

    public BuildCellDragController(
        CellPlacementHandler cellHandler,
        Func<Vector2, bool> updatePlacementPosition,
        Func<bool> isPointerOverBuildUI)
    {
        this.cellHandler = cellHandler;
        this.updatePlacementPosition = updatePlacementPosition;
        this.isPointerOverBuildUI = isPointerOverBuildUI;
    }

    public void HandleInput(Mouse mouse, IPlacementHandler currentHandler)
    {
        if (mouse == null)
            return;

        Vector2 currentScreenPosition = mouse.position.ReadValue();

        if (mouse.leftButton.wasPressedThisFrame)
        {
            if (isPointerOverBuildUI())
                return;

            isDragging = true;
            hasLastGridPosition = false;
            lastScreenPosition = currentScreenPosition;
            ProcessSample(currentScreenPosition, currentHandler);
        }
        else if (isDragging && mouse.leftButton.isPressed)
        {
            if (!isPointerOverBuildUI())
            {
                ProcessSegment(
                    lastScreenPosition,
                    currentScreenPosition,
                    currentHandler);
            }

            lastScreenPosition = currentScreenPosition;
        }

        if (mouse.leftButton.wasReleasedThisFrame)
        {
            if (isDragging && !isPointerOverBuildUI())
            {
                ProcessSegment(
                    lastScreenPosition,
                    currentScreenPosition,
                    currentHandler);
            }

            Reset();
        }
    }

    public void Reset()
    {
        isDragging = false;
        hasLastGridPosition = false;
    }

    private void ProcessSegment(
        Vector2 from,
        Vector2 to,
        IPlacementHandler currentHandler)
    {
        float distance = Vector2.Distance(from, to);
        int sampleCount = Mathf.Max(
            1,
            Mathf.CeilToInt(distance / SampleSpacing));

        for (int i = 1; i <= sampleCount; i++)
        {
            float t = i / (float)sampleCount;
            ProcessSample(
                Vector2.Lerp(from, to, t),
                currentHandler);
        }
    }

    private void ProcessSample(
        Vector2 screenPosition,
        IPlacementHandler currentHandler)
    {
        if (!(currentHandler is CellPlacementHandler) ||
            !updatePlacementPosition(screenPosition))
        {
            return;
        }

        Vector2Int gridPosition = cellHandler.CurrentGridPosition;

        if (hasLastGridPosition &&
            gridPosition == lastGridPosition)
        {
            return;
        }

        lastGridPosition = gridPosition;
        hasLastGridPosition = true;
        currentHandler.TryPlace();
    }
}
