using System;
using UnityEngine.InputSystem;

public class BuildAreaEdgeInputController
{
    private readonly AreaPlacementHandler areaHandler;
    private readonly EdgePlacementHandler edgeHandler;
    private readonly Func<bool> isPointerOverBuildUI;

    public BuildAreaEdgeInputController(
        AreaPlacementHandler areaHandler,
        EdgePlacementHandler edgeHandler,
        Func<bool> isPointerOverBuildUI)
    {
        this.areaHandler = areaHandler;
        this.edgeHandler = edgeHandler;
        this.isPointerOverBuildUI = isPointerOverBuildUI;
    }

    public void HandleAreaInput(Mouse mouse)
    {
        if (mouse == null || areaHandler == null)
            return;

        // Preserve area drawing behavior: UI blocks the whole input frame,
        // including release while the pointer is over the build UI.
        if (IsPointerOverBuildUI())
            return;

        if (mouse.leftButton.wasPressedThisFrame)
            areaHandler.BeginArea();

        if (mouse.leftButton.wasReleasedThisFrame)
            areaHandler.EndArea();
    }

    public void HandleEdgeInput(Mouse mouse)
    {
        if (mouse == null || edgeHandler == null)
            return;

        if (mouse.leftButton.wasPressedThisFrame)
        {
            if (IsPointerOverBuildUI())
                return;

            edgeHandler.BeginWall();
        }

        // Always finish an active wall drag, including release over build UI.
        if (mouse.leftButton.wasReleasedThisFrame)
            edgeHandler.EndWall();
    }

    private bool IsPointerOverBuildUI()
    {
        return isPointerOverBuildUI != null && isPointerOverBuildUI();
    }
}
