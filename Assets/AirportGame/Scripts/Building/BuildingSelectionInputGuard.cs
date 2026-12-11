using System;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Applies the early-frame input suppression rules that prevent selection
/// gestures from overlapping other placement and painting interactions.
/// </summary>
public sealed class BuildingSelectionInputGuard
{
    private readonly BuildController buildController;
    private readonly FloorFinishPainter floorFinishPainter;
    private readonly WallFinishPainter wallFinishPainter;
    private readonly DoorInfoPanelUIController doorInfoPanel;
    private readonly Action resetDragInputState;
    private readonly Action clearSelection;
    private readonly Action hideSelectionVisuals;

    private bool floorFinishInputSuppressed;
    private bool buildInputSuppressed;

    public BuildingSelectionInputGuard(
        BuildController buildController,
        FloorFinishPainter floorFinishPainter,
        WallFinishPainter wallFinishPainter,
        DoorInfoPanelUIController doorInfoPanel,
        Action resetDragInputState,
        Action clearSelection,
        Action hideSelectionVisuals)
    {
        this.buildController = buildController;
        this.floorFinishPainter = floorFinishPainter;
        this.wallFinishPainter = wallFinishPainter;
        this.doorInfoPanel = doorInfoPanel;
        this.resetDragInputState = resetDragInputState;
        this.clearSelection = clearSelection;
        this.hideSelectionVisuals = hideSelectionVisuals;
    }

    public bool ShouldSkipSelectionUpdate()
    {
        if (BoardingDeskInfoPanelUIController.IsGateSelectionMode)
        {
            resetDragInputState?.Invoke();
            hideSelectionVisuals?.Invoke();
            return true;
        }

        // Floor and wall painting share the mouse drag used by selection.
        bool finishPaintingActive =
            (floorFinishPainter != null && floorFinishPainter.IsActive) ||
            (wallFinishPainter != null && wallFinishPainter.IsActive);

        if (finishPaintingActive)
        {
            if (!floorFinishInputSuppressed)
            {
                clearSelection?.Invoke();
                hideSelectionVisuals?.Invoke();
                resetDragInputState?.Invoke();
                floorFinishInputSuppressed = true;
            }

            return true;
        }

        floorFinishInputSuppressed = false;

        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;
        if (keyboard == null || mouse == null)
            return true;

        if (doorInfoPanel != null &&
            doorInfoPanel.IsPointerOverPanel(mouse.position.ReadValue()))
        {
            if (mouse.leftButton.wasPressedThisFrame ||
                mouse.leftButton.wasReleasedThisFrame)
            {
                resetDragInputState?.Invoke();
                hideSelectionVisuals?.Invoke();
            }

            return true;
        }

        // A gesture begun during build mode must not become a selection drag
        // when placement is cancelled.
        if (buildController != null && buildController.IsBuilding)
        {
            if (!buildInputSuppressed)
            {
                resetDragInputState?.Invoke();
                buildInputSuppressed = true;
            }

            return true;
        }

        if (buildInputSuppressed)
        {
            // Wait for release before re-enabling selection.
            if (mouse.leftButton.isPressed)
                return true;

            buildInputSuppressed = false;
            resetDragInputState?.Invoke();
            return true;
        }

        return false;
    }
}
