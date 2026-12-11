using System;
using UnityEngine;

/// <summary>
/// Coordinates the wall/fence-specific part of a selection gesture while
/// leaving authoritative selection state in BuildingSelectionController.
/// </summary>
public sealed class BuildingSelectionWallFenceGestureController
{
    private readonly Func<Vector2, PlacedBuilding> getBuildingAtScreenPosition;
    private readonly Func<PlacedBuilding, BuildCategory?> getWallFenceCategory;
    private readonly BuildingSelectionWallFencePaintController paintController;
    private readonly Action refreshHighlights;
    private readonly Action hideSelectionVisuals;

    private PlacedBuilding startingBuilding;
    private Vector2 lastScreenPosition;

    public bool IsActive { get; private set; }

    public BuildingSelectionWallFenceGestureController(
        Func<Vector2, PlacedBuilding> getBuildingAtScreenPosition,
        Func<PlacedBuilding, BuildCategory?> getWallFenceCategory,
        BuildingSelectionWallFencePaintController paintController,
        Action refreshHighlights,
        Action hideSelectionVisuals)
    {
        this.getBuildingAtScreenPosition = getBuildingAtScreenPosition;
        this.getWallFenceCategory = getWallFenceCategory;
        this.paintController = paintController;
        this.refreshHighlights = refreshHighlights;
        this.hideSelectionVisuals = hideSelectionVisuals;
    }

    public bool Begin(Vector2 screenPosition)
    {
        Reset();

        startingBuilding = getBuildingAtScreenPosition?.Invoke(screenPosition);
        BuildCategory? category = startingBuilding != null
            ? getWallFenceCategory?.Invoke(startingBuilding)
            : null;

        if (!category.HasValue)
        {
            startingBuilding = null;
            return false;
        }

        IsActive = true;
        lastScreenPosition = screenPosition;
        paintController?.Begin(screenPosition, category.Value);
        return true;
    }

    public void AddStartingBuilding()
    {
        if (IsActive && paintController != null &&
            paintController.AddStartingBuilding(startingBuilding))
        {
            refreshHighlights?.Invoke();
        }
    }

    public void UpdatePath(Vector2 currentScreenPosition)
    {
        if (!IsActive || paintController == null)
            return;

        if (paintController.UpdatePath(lastScreenPosition, currentScreenPosition))
            refreshHighlights?.Invoke();

        lastScreenPosition = currentScreenPosition;
        hideSelectionVisuals?.Invoke();
    }

    public void Finish(Vector2 currentScreenPosition)
    {
        if (!IsActive)
            return;

        UpdatePath(currentScreenPosition);
        Reset();
    }

    public void Reset()
    {
        IsActive = false;
        startingBuilding = null;
    }
}
