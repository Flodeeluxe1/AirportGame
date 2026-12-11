using System;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Owns the mouse-drag and keyboard input lifecycle for building selection.
/// Selection data and selection queries remain in BuildingSelectionController.
/// </summary>
public sealed class BuildingSelectionDragInputController
{
    public delegate bool TryGridPositionDelegate(
        Vector2 screenPosition,
        out Vector2Int gridPosition);

    private const float DRAG_THRESHOLD = 8f;

    private readonly CellBuildingMoveController moveController;
    private readonly BuildingSelectionWallFenceGestureController wallFenceGestureController;
    private readonly TryGridPositionDelegate tryGetGridPosition;
    private readonly Action<Vector2> handleSingleSelection;
    private readonly Action<Vector2Int, Vector2Int> updateDragSelection;
    private readonly Action updateSelectionVisuals;
    private readonly Action hideSelectionVisuals;
    private readonly Action clearSelection;
    private readonly Action deleteSelectedBuildings;

    public bool IsDragging { get; private set; }
    public bool HasValidDragStart { get; private set; }
    public bool MouseDownOnCellBuilding { get; private set; }

    public Vector2 DragStartScreenPosition { get; private set; }
    public Vector2 DragCurrentScreenPosition { get; private set; }
    public Vector2Int DragStartGridPosition { get; private set; }
    private Vector2Int dragCurrentGridPosition;
    public Vector2Int DragCurrentGridPosition => dragCurrentGridPosition;

    public BuildingSelectionDragInputController(
        CellBuildingMoveController moveController,
        BuildingSelectionWallFenceGestureController wallFenceGestureController,
        TryGridPositionDelegate tryGetGridPosition,
        Action<Vector2> handleSingleSelection,
        Action<Vector2Int, Vector2Int> updateDragSelection,
        Action updateSelectionVisuals,
        Action hideSelectionVisuals,
        Action clearSelection,
        Action deleteSelectedBuildings)
    {
        this.moveController = moveController;
        this.wallFenceGestureController = wallFenceGestureController;
        this.tryGetGridPosition = tryGetGridPosition;
        this.handleSingleSelection = handleSingleSelection;
        this.updateDragSelection = updateDragSelection;
        this.updateSelectionVisuals = updateSelectionVisuals;
        this.hideSelectionVisuals = hideSelectionVisuals;
        this.clearSelection = clearSelection;
        this.deleteSelectedBuildings = deleteSelectedBuildings;
    }

    public void Update()
    {
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;
        if (keyboard == null || mouse == null)
            return;

        if (mouse.leftButton.wasPressedThisFrame)
        {
            DragStartScreenPosition = mouse.position.ReadValue();
            DragCurrentScreenPosition = DragStartScreenPosition;

            bool isWallFencePaintSelection =
                wallFenceGestureController != null &&
                wallFenceGestureController.Begin(DragStartScreenPosition);

            MouseDownOnCellBuilding =
                !isWallFencePaintSelection &&
                moveController != null &&
                moveController.HasCellBuildingUnderMouse(DragStartScreenPosition);

            Vector2Int gridStart = DragStartGridPosition;
            bool hasGridStart = tryGetGridPosition != null &&
                tryGetGridPosition(DragStartScreenPosition, out gridStart);
            DragStartGridPosition = gridStart;

            HasValidDragStart = hasGridStart || isWallFencePaintSelection;
            dragCurrentGridPosition = DragStartGridPosition;
            IsDragging = false;

            hideSelectionVisuals?.Invoke();

            if (MouseDownOnCellBuilding)
                return;
        }

        if (mouse.leftButton.isPressed &&
            HasValidDragStart &&
            !MouseDownOnCellBuilding)
        {
            DragCurrentScreenPosition = mouse.position.ReadValue();

            if (wallFenceGestureController == null ||
                !wallFenceGestureController.IsActive)
            {
                if (tryGetGridPosition == null ||
                    !tryGetGridPosition(
                        DragCurrentScreenPosition,
                        out dragCurrentGridPosition))
                {
                    return;
                }
            }

            if (!IsDragging)
            {
                float distance = Vector2.Distance(
                    DragStartScreenPosition,
                    DragCurrentScreenPosition);

                if (distance >= DRAG_THRESHOLD)
                {
                    IsDragging = true;
                    clearSelection?.Invoke();

                    if (wallFenceGestureController != null &&
                        wallFenceGestureController.IsActive)
                    {
                        wallFenceGestureController.AddStartingBuilding();
                    }
                }
            }

            if (IsDragging)
            {
                if (wallFenceGestureController != null &&
                    wallFenceGestureController.IsActive)
                {
                    wallFenceGestureController.UpdatePath(DragCurrentScreenPosition);
                }
                else
                {
                    updateDragSelection?.Invoke(
                        DragStartGridPosition,
                        DragCurrentGridPosition);
                    updateSelectionVisuals?.Invoke();
                }
            }
        }

        if (mouse.leftButton.wasReleasedThisFrame)
        {
            if (MouseDownOnCellBuilding)
            {
                if (moveController != null && moveController.IsMoving)
                {
                    MouseDownOnCellBuilding = false;
                    return;
                }

                handleSingleSelection?.Invoke(mouse.position.ReadValue());
                MouseDownOnCellBuilding = false;
                return;
            }

            if (!HasValidDragStart)
            {
                IsDragging = false;
                hideSelectionVisuals?.Invoke();
                return;
            }

            if (!IsDragging)
            {
                handleSingleSelection?.Invoke(mouse.position.ReadValue());
            }
            else if (wallFenceGestureController != null &&
                     wallFenceGestureController.IsActive)
            {
                wallFenceGestureController.Finish(mouse.position.ReadValue());
            }
            else if (tryGetGridPosition != null &&
                     tryGetGridPosition(
                         mouse.position.ReadValue(),
                         out dragCurrentGridPosition))
            {
                updateDragSelection?.Invoke(
                    DragStartGridPosition,
                    DragCurrentGridPosition);
                updateSelectionVisuals?.Invoke();
            }

            IsDragging = false;
            wallFenceGestureController?.Reset();
        }

        if (keyboard.deleteKey.wasPressedThisFrame ||
            keyboard.backspaceKey.wasPressedThisFrame)
        {
            deleteSelectedBuildings?.Invoke();
        }
    }

    public void ResetDragInputState()
    {
        IsDragging = false;
        HasValidDragStart = false;
        MouseDownOnCellBuilding = false;
    }

    public void ResetAfterDeletion()
    {
        IsDragging = false;
        HasValidDragStart = false;
    }
}
