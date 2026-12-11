using System;
using UnityEngine;
using UnityEngine.InputSystem;

public class BuildSpecialPlacementInputController
{
    private readonly Camera mainCamera;
    private readonly Func<Vector2> getMousePosition;
    private readonly Func<bool> isPointerOverBuildUI;
    private readonly SurfacePlacementHandler surfaceHandler;
    private readonly WallMountedPlacementHandler wallMountedHandler;
    private readonly DoorPlacementHandler doorHandler;

    public BuildSpecialPlacementInputController(
        Camera mainCamera,
        Func<Vector2> getMousePosition,
        Func<bool> isPointerOverBuildUI,
        SurfacePlacementHandler surfaceHandler,
        WallMountedPlacementHandler wallMountedHandler,
        DoorPlacementHandler doorHandler)
    {
        this.mainCamera = mainCamera;
        this.getMousePosition = getMousePosition;
        this.isPointerOverBuildUI = isPointerOverBuildUI;
        this.surfaceHandler = surfaceHandler;
        this.wallMountedHandler = wallMountedHandler;
        this.doorHandler = doorHandler;
    }

    public void UpdateSurfacePlacement()
    {
        if (mainCamera == null || surfaceHandler == null ||
            getMousePosition == null)
            return;

        Ray mouseRay = mainCamera.ScreenPointToRay(getMousePosition());
        surfaceHandler.UpdatePlacementFromRay(mouseRay);
    }

    public void UpdateWallMountedPlacement()
    {
        if (mainCamera == null || wallMountedHandler == null ||
            getMousePosition == null)
            return;

        Ray mouseRay = mainCamera.ScreenPointToRay(getMousePosition());
        wallMountedHandler.UpdatePlacement(mouseRay);
    }

    public void UpdateDoorPlacement()
    {
        if (mainCamera == null || doorHandler == null ||
            getMousePosition == null)
            return;

        Ray mouseRay = mainCamera.ScreenPointToRay(getMousePosition());
        doorHandler.UpdatePlacement(mouseRay);
    }

    public void HandleDoorInput(Mouse mouse)
    {
        if (mouse == null || doorHandler == null)
            return;

        if (mouse.leftButton.wasPressedThisFrame &&
            !IsPointerOverBuildUI())
        {
            doorHandler.TryPlace();
        }
    }

    public void HandleWallMountedInput(Mouse mouse)
    {
        if (mouse == null || wallMountedHandler == null)
            return;

        if (mouse.leftButton.wasPressedThisFrame &&
            !IsPointerOverBuildUI())
        {
            wallMountedHandler.TryPlace();
        }
    }

    private bool IsPointerOverBuildUI()
    {
        return isPointerOverBuildUI != null && isPointerOverBuildUI();
    }
}
