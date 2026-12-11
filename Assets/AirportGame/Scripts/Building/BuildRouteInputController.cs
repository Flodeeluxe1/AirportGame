using System;
using UnityEngine.InputSystem;

public class BuildRouteInputController
{
    private readonly RoadPlacementHandler roadHandler;
    private readonly TaxiwayPlacementHandler taxiwayHandler;
    private readonly PipelinePlacementHandler pipelineHandler;
    private readonly Func<bool> isPointerOverBuildUI;

    public BuildRouteInputController(
        RoadPlacementHandler roadHandler,
        TaxiwayPlacementHandler taxiwayHandler,
        PipelinePlacementHandler pipelineHandler,
        Func<bool> isPointerOverBuildUI)
    {
        this.roadHandler = roadHandler;
        this.taxiwayHandler = taxiwayHandler;
        this.pipelineHandler = pipelineHandler;
        this.isPointerOverBuildUI = isPointerOverBuildUI;
    }

    public void HandleRoadInput(Mouse mouse)
    {
        if (mouse == null || roadHandler == null)
            return;

        if (mouse.leftButton.wasPressedThisFrame &&
            !IsPointerOverBuildUI())
        {
            roadHandler.BeginRoad();
        }

        if (mouse.leftButton.wasReleasedThisFrame)
        {
            roadHandler.EndRoad();
        }
    }

    public void HandleTaxiwayInput(Mouse mouse)
    {
        if (mouse == null || taxiwayHandler == null)
            return;

        if (mouse.leftButton.wasPressedThisFrame &&
            !IsPointerOverBuildUI())
        {
            taxiwayHandler.BeginTaxiway();
        }

        // Always handle release, even if the cursor is now over the build UI.
        if (mouse.leftButton.wasReleasedThisFrame)
        {
            taxiwayHandler.EndTaxiway();
        }
    }

    public void HandlePipelineInput(Mouse mouse)
    {
        if (mouse == null || pipelineHandler == null)
            return;

        if (mouse.leftButton.wasPressedThisFrame &&
            !IsPointerOverBuildUI())
        {
            pipelineHandler.BeginPipeline();
        }

        // Complete the route even if the cursor is over the build UI on release.
        if (mouse.leftButton.wasReleasedThisFrame)
        {
            pipelineHandler.EndPipeline();
        }
    }

    private bool IsPointerOverBuildUI()
    {
        return isPointerOverBuildUI != null && isPointerOverBuildUI();
    }
}
