using System;
using UnityEngine.InputSystem;

public class BuildClickPlacementInputController
{
    private readonly Func<bool> isPointerOverBuildUI;

    public BuildClickPlacementInputController(Func<bool> isPointerOverBuildUI)
    {
        this.isPointerOverBuildUI = isPointerOverBuildUI;
    }

    public void HandleInput(Mouse mouse, IPlacementHandler handler)
    {
        if (mouse == null || handler == null)
            return;

        if (mouse.leftButton.wasPressedThisFrame &&
            !IsPointerOverBuildUI())
        {
            handler.TryPlace();
        }
    }

    private bool IsPointerOverBuildUI()
    {
        return isPointerOverBuildUI != null && isPointerOverBuildUI();
    }
}
