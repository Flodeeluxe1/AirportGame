using System;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed class BuildZoneInputController
{
    private readonly ZonePlacementController zonePlacementController;
    private readonly Camera mainCamera;
    private readonly LayerMask groundLayer;
    private readonly Func<bool> isPointerOverBuildUI;
    private readonly Action cancelBuilding;

    public BuildZoneInputController(
        ZonePlacementController zonePlacementController,
        Camera mainCamera,
        LayerMask groundLayer,
        Func<bool> isPointerOverBuildUI,
        Action cancelBuilding)
    {
        this.zonePlacementController = zonePlacementController;
        this.mainCamera = mainCamera;
        this.groundLayer = groundLayer;
        this.isPointerOverBuildUI = isPointerOverBuildUI;
        this.cancelBuilding = cancelBuilding;
    }

    public bool HandleInput(Mouse mouse, Keyboard keyboard)
    {
        if (zonePlacementController == null ||
            !zonePlacementController.IsActive ||
            mouse == null ||
            keyboard == null)
        {
            return false;
        }

        if (mouse.rightButton.wasPressedThisFrame ||
            keyboard.escapeKey.wasPressedThisFrame)
        {
            cancelBuilding?.Invoke();
            return true;
        }

        UpdatePlacementPosition(mouse.position.ReadValue());

        if (mouse.leftButton.wasPressedThisFrame &&
            !isPointerOverBuildUI())
        {
            if (zonePlacementController.IsRemovalMode)
                zonePlacementController.TryRemoveZoneAtCurrentCell();
            else
                zonePlacementController.BeginArea();
        }

        // Always complete a drag, even if the pointer moved over the UI.
        if (!zonePlacementController.IsRemovalMode &&
            mouse.leftButton.wasReleasedThisFrame)
        {
            zonePlacementController.EndArea();
        }

        return true;
    }

    private void UpdatePlacementPosition(Vector2 screenPosition)
    {
        if (zonePlacementController == null || mainCamera == null)
            return;

        if (!BuildGroundRaycaster.TryGetHit(
                mainCamera,
                screenPosition,
                groundLayer,
                out _,
                out RaycastHit hit))
        {
            zonePlacementController.ClearPointerPosition();
            return;
        }

        zonePlacementController.UpdatePlacement(hit.point);
    }
}
