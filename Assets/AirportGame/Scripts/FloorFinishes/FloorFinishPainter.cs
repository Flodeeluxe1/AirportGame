using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

public class FloorFinishPainter : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    [Header("References")]
    [SerializeField] private Camera mainCamera;
    [SerializeField] private GridManager gridManager;
    [SerializeField] private GridSurface gridSurface;
    [SerializeField] private FloorFinishRenderer floorFinishRenderer;
    [SerializeField] private BuildController buildController;
    [SerializeField] private UIDocument uiDocument;

    private VisualElement buildWindow;
    private FloorFinishDefinition selectedFinish;
    private bool isActive;
    private bool isDragging;
    private Vector2Int dragStartCell = new Vector2Int(int.MinValue, int.MinValue);
    private Vector2Int previewEndCell = new Vector2Int(int.MinValue, int.MinValue);

    public bool IsActive => isActive;

    private void Awake()
    {
        if (mainCamera == null)
            mainCamera = Camera.main;

        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (gridSurface == null && gridManager != null)
            gridSurface = gridManager.GetComponent<GridSurface>();

        if (floorFinishRenderer == null)
            floorFinishRenderer = FindAnyObjectByType<FloorFinishRenderer>();

        if (buildController == null)
            buildController = FindAnyObjectByType<BuildController>();

        if (uiDocument == null)
            uiDocument = FindAnyObjectByType<UIDocument>();

        if (uiDocument != null)
            buildWindow = uiDocument.rootVisualElement.Q<VisualElement>("build-window");
    }

    private void Update()
    {
        if (BoardingDeskInfoPanelUIController.IsGateSelectionMode)
            return;

        if (!isActive)
            return;

        if (buildWindow != null &&
            buildWindow.resolvedStyle.display == DisplayStyle.None)
        {
            CancelPainting();
            return;
        }

        Mouse mouse = Mouse.current;
        Keyboard keyboard = Keyboard.current;

        if (mouse == null || keyboard == null)
            return;

        if (keyboard.escapeKey.wasPressedThisFrame ||
            mouse.rightButton.wasPressedThisFrame)
        {
            CancelPainting();
            return;
        }

        if (!isDragging)
            UpdatePreviewUnderPointer(false);

        if (mouse.leftButton.wasPressedThisFrame)
        {
            if (IsPointerOverBuildUI())
                return;

            isDragging = true;
            dragStartCell = new Vector2Int(int.MinValue, int.MinValue);
            previewEndCell = new Vector2Int(int.MinValue, int.MinValue);
            floorFinishRenderer?.BeginStroke();
            UpdatePreviewUnderPointer(true);
        }

        if (isDragging && mouse.leftButton.isPressed)
            UpdatePreviewUnderPointer(true);

        if (mouse.leftButton.wasReleasedThisFrame && isDragging)
        {
            UpdatePreviewUnderPointer(true);

            if (dragStartCell.x != int.MinValue &&
                previewEndCell.x != int.MinValue)
            {
                PaintRectangle(dragStartCell, previewEndCell);
            }

            isDragging = false;
            floorFinishRenderer?.HidePreviewArea();
            floorFinishRenderer?.EndStroke();
            dragStartCell = new Vector2Int(int.MinValue, int.MinValue);
            previewEndCell = new Vector2Int(int.MinValue, int.MinValue);
        }
    }

    public void BeginPainting(FloorFinishDefinition finish)
    {
        if (finish == null || finish.material == null)
        {
            LogWarning("FloorFinishPainter: Selected finish or its material is missing.", this);
            return;
        }

        if (buildController != null && buildController.IsBuilding)
            buildController.CancelBuilding();

        floorFinishRenderer?.HidePreviewArea();
        selectedFinish = finish;
        isActive = true;
        isDragging = false;
        dragStartCell = new Vector2Int(int.MinValue, int.MinValue);
        previewEndCell = new Vector2Int(int.MinValue, int.MinValue);
    }

    public void BeginErasing()
    {
        if (buildController != null && buildController.IsBuilding)
            buildController.CancelBuilding();

        floorFinishRenderer?.HidePreviewArea();
        selectedFinish = null;
        isActive = true;
        isDragging = false;
        dragStartCell = new Vector2Int(int.MinValue, int.MinValue);
        previewEndCell = new Vector2Int(int.MinValue, int.MinValue);
    }

    public void CancelPainting()
    {
        if (isDragging)
            floorFinishRenderer?.EndStroke();

        isActive = false;
        isDragging = false;
        floorFinishRenderer?.HidePreviewArea();
        selectedFinish = null;
        dragStartCell = new Vector2Int(int.MinValue, int.MinValue);
        previewEndCell = new Vector2Int(int.MinValue, int.MinValue);
    }

    private void UpdatePreviewUnderPointer(bool updateDragArea)
    {
        if (mainCamera == null || gridManager == null ||
            gridSurface == null || floorFinishRenderer == null)
        {
            floorFinishRenderer?.HidePreviewArea();
            return;
        }

        if (IsPointerOverBuildUI())
        {
            floorFinishRenderer.HidePreviewArea();
            return;
        }

        Ray ray = mainCamera.ScreenPointToRay(
            Mouse.current.position.ReadValue());

        Plane gridPlane = new Plane(
            Vector3.up,
            new Vector3(0f, gridManager.transform.position.y, 0f));

        if (!gridPlane.Raycast(ray, out float distance))
        {
            floorFinishRenderer.HidePreviewArea();
            return;
        }

        // Do not project the floor preview onto cells when the cursor is
        // actually pointing at a wall above the floor.
        RaycastHit[] obstructionHits = BuildingPointerQuery.RaycastAllSorted(
            ray,
            distance,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.UseGlobal);
        foreach (RaycastHit obstructionHit in obstructionHits)
        {
            PlacedBuilding building =
                obstructionHit.collider.GetComponentInParent<PlacedBuilding>();

            if (building != null &&
                building.Definition != null &&
                building.Definition.category == BuildCategory.Wall)
            {
                floorFinishRenderer.HidePreviewArea();
                return;
            }
        }

        Vector3 hitPoint = ray.GetPoint(distance);
        Vector2Int cell = gridManager.WorldToGrid(hitPoint);

        if (!gridManager.IsInsideGrid(cell) ||
            gridSurface.GetSurface(cell) != BuildSurface.Foundation)
        {
            floorFinishRenderer.HidePreviewArea();
            return;
        }

        if (!updateDragArea)
        {
            if (selectedFinish != null)
                floorFinishRenderer.ShowPreviewArea(cell, cell, selectedFinish);
            else
                floorFinishRenderer.ShowErasePreviewArea(cell, cell);

            return;
        }

        if (dragStartCell.x == int.MinValue)
            dragStartCell = cell;

        previewEndCell = cell;

        if (selectedFinish != null)
        {
            floorFinishRenderer.ShowPreviewArea(
                dragStartCell, previewEndCell, selectedFinish);
        }
        else
        {
            floorFinishRenderer.ShowErasePreviewArea(
                dragStartCell, previewEndCell);
        }
    }

    private void PaintRectangle(Vector2Int from, Vector2Int to)
    {
        int minX = Mathf.Min(from.x, to.x);
        int maxX = Mathf.Max(from.x, to.x);
        int minZ = Mathf.Min(from.y, to.y);
        int maxZ = Mathf.Max(from.y, to.y);

        for (int x = minX; x <= maxX; x++)
        {
            for (int z = minZ; z <= maxZ; z++)
                PaintCell(new Vector2Int(x, z));
        }
    }

    private void PaintCell(Vector2Int cell)
    {
        if (!gridManager.IsInsideGrid(cell) ||
            gridSurface.GetSurface(cell) != BuildSurface.Foundation)
        {
            return;
        }

        if (selectedFinish == null)
            floorFinishRenderer.ClearFinish(cell);
        else
            floorFinishRenderer.SetFinish(cell, selectedFinish);
    }

    private bool IsPointerOverBuildUI()
    {
        return buildWindow != null &&
               buildWindow.panel != null &&
               buildWindow.worldBound.Contains(
                   Mouse.current.position.ReadValue());
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}
