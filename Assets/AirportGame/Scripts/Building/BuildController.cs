
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

public class BuildController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    [Header("References")]
    [SerializeField] private Camera mainCamera;
    [SerializeField] private GridManager gridManager;
    [SerializeField] private GridOccupancy gridOccupancy;
    [SerializeField] private EdgeOccupancy edgeOccupancy;
    [SerializeField] private FoundationTilemapController foundationTilemapController;
    [SerializeField] private TarmacTilemapController tarmacTilemapController;
    [SerializeField] private TarmacPedestrianTilemapController pedestrianTarmacTilemapController;
    [SerializeField] private UIDocument uiDocument;

    [Header("Placement")]
    [SerializeField] private LayerMask groundLayer;

    [Header("Testing")]
    [SerializeField] private BuildableDefinition testBuildable;

    [SerializeField] private BuildableDefinition automaticFoundationWall;

    private BuildableDefinition currentDefinition;

    private GameObject previewObject;
    private PlacementPreview placementPreview;

    private bool isBuilding;

    private bool isCellDragPlacing;
    private Vector2 lastCellDragScreenPosition;
    private Vector2Int lastCellDragGridPosition;
    private bool hasLastCellDragGridPosition;

    public bool IsBuilding =>
        isBuilding ||
        (zonePlacementController != null && zonePlacementController.IsActive);

    private IPlacementHandler currentHandler;

    private CellPlacementHandler cellHandler;
    private EdgePlacementHandler edgeHandler;
    private SingleEdgePlacementHandler singleEdgeHandler;
    private AreaPlacementHandler areaHandler;
    private DoorPlacementHandler doorHandler;
    private WallMountedPlacementHandler wallMountedHandler;
    private SurfacePlacementHandler surfaceHandler;
    private RoadPlacementHandler roadHandler;
    private TaxiwayPlacementHandler taxiwayHandler;
    private PipelinePlacementHandler pipelineHandler;

    [Header("Zones")]
    [SerializeField] private ZonePlacementController zonePlacementController;

    private VisualElement buildWindow;
    private VisualElement bottomBar;

    private void Awake()
    {
        if (uiDocument == null)
        {
            uiDocument =
                FindAnyObjectByType<UIDocument>();
        }

        if (uiDocument != null)
        {
            buildWindow =
                uiDocument.rootVisualElement.Q<VisualElement>(
                    "build-window"
                );

            bottomBar =
                uiDocument.rootVisualElement.Q<VisualElement>(
                    "bottom-bar"
                );
        }

        cellHandler = new CellPlacementHandler();
        edgeHandler = new EdgePlacementHandler();
        singleEdgeHandler = new SingleEdgePlacementHandler();
        areaHandler = new AreaPlacementHandler();
        doorHandler = new DoorPlacementHandler();
        wallMountedHandler = new WallMountedPlacementHandler();
        surfaceHandler = new SurfacePlacementHandler();
        roadHandler = new RoadPlacementHandler();
        taxiwayHandler = new TaxiwayPlacementHandler();
        pipelineHandler = new PipelinePlacementHandler();

        cellHandler.Initialize(
            this, gridManager, gridOccupancy, edgeOccupancy
        );

        edgeHandler.Initialize(
            this, gridManager, gridOccupancy, edgeOccupancy
        );

        singleEdgeHandler.Initialize(
            this, gridManager, gridOccupancy, edgeOccupancy
        );

        areaHandler.Initialize(
            this, gridManager, gridOccupancy, edgeOccupancy
        );

        areaHandler.SetFoundationTilemapController(
            foundationTilemapController
        );

        if (pedestrianTarmacTilemapController == null)
            pedestrianTarmacTilemapController = FindAnyObjectByType<TarmacPedestrianTilemapController>();
        areaHandler.SetTarmacTilemapController(tarmacTilemapController);
        areaHandler.SetPedestrianTarmacTilemapController(pedestrianTarmacTilemapController);

        areaHandler.SetAutomaticWallDefinition(
            automaticFoundationWall
        );

        doorHandler.Initialize(
            this, gridManager, gridOccupancy, edgeOccupancy
        );

        wallMountedHandler.Initialize(
            this, gridManager, gridOccupancy, edgeOccupancy
        );

        surfaceHandler.Initialize(
            this, gridManager, gridOccupancy, edgeOccupancy
        );

        roadHandler.Initialize(
            this, gridManager, gridOccupancy, edgeOccupancy
        );

        taxiwayHandler.Initialize(
            this, gridManager, gridOccupancy, edgeOccupancy
        );

        pipelineHandler.Initialize(
            this, gridManager, gridOccupancy, edgeOccupancy
        );

        if (zonePlacementController == null)
            zonePlacementController = FindAnyObjectByType<ZonePlacementController>();

        if (zonePlacementController != null)
        {
            ZoneManager zoneManager = FindAnyObjectByType<ZoneManager>();
            zonePlacementController.Initialize(zoneManager, gridManager);
        }
    }

    private void Update()
    {
        if (BoardingDeskInfoPanelUIController.IsGateSelectionMode)
            return;

        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;

        if (keyboard == null || mouse == null)
            return;

        if (zonePlacementController != null && zonePlacementController.IsActive)
        {
            if (mouse.rightButton.wasPressedThisFrame ||
                keyboard.escapeKey.wasPressedThisFrame)
            {
                CancelBuilding();
                return;
            }

            UpdateZonePlacementPosition();

            if (mouse.leftButton.wasPressedThisFrame &&
                !IsPointerOverBuildUI())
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

            return;
        }

        if (keyboard.digit1Key.wasPressedThisFrame)
        {
            StartBuilding(testBuildable);
        }

        if (!isBuilding)
            return;

        if (currentDefinition != null &&
            currentDefinition.canBePlacedOnSurface)
        {
            UpdateSurfacePlacement();
        }
        else if (currentDefinition != null &&
            currentDefinition.isWallMounted)
        {
            UpdateWallMountedPlacement();
        }
        else if (currentDefinition != null &&
                 currentDefinition.requiresExistingWall)
        {
            UpdateDoorPlacement();
        }
        else
        {
            UpdatePlacementPosition();
        }

        if (keyboard.rKey.wasPressedThisFrame &&
            currentDefinition.category != BuildCategory.Roads)
        {
            currentHandler?.Rotate();
        }

        if (currentDefinition.canBePlacedOnSurface)
        {
            if (mouse.leftButton.wasPressedThisFrame &&
                !IsPointerOverBuildUI())
            {
                currentHandler?.TryPlace();
            }
        }
        else if (currentDefinition.category == BuildCategory.Taxiways)
        {
            HandleTaxiwayInput(mouse);
        }
        else if (currentDefinition.category == BuildCategory.Pipelines)
        {
            HandlePipelineInput(mouse);
        }
        else if (currentDefinition.placementType == PlacementType.Area)
        {
            HandleAreaInput(mouse);
        }
        else if (currentDefinition.placementType == PlacementType.Edge)
        {
            if (currentDefinition.isWallMounted)
            {
                HandleWallMountedInput(mouse);
            }
            else if (currentDefinition.requiresExistingWall)
            {
                HandleDoorInput(mouse);
            }
            else if (currentDefinition.isSingleEdgePlacement)
            {
                if (mouse.leftButton.wasPressedThisFrame &&
                    !IsPointerOverBuildUI())
                {
                    singleEdgeHandler.TryPlace();
                }
            }
            else
            {
                HandleEdgeInput(mouse);
            }
        }
        else if (currentDefinition.category == BuildCategory.Roads)
        {
            HandleRoadInput(mouse);
        }
        else if (currentDefinition.placementType == PlacementType.Cell)
        {
            HandleCellDragInput(mouse);
        }
        else
        {
            if (mouse.leftButton.wasPressedThisFrame &&
                !IsPointerOverBuildUI())
            {
                currentHandler?.TryPlace();
            }
        }

        if (mouse.rightButton.wasPressedThisFrame ||
            keyboard.escapeKey.wasPressedThisFrame)
        {
            CancelBuilding();
        }
    }

    private void UpdateSurfacePlacement()
    {
        if (mainCamera == null || surfaceHandler == null)
            return;

        Ray mouseRay =
            mainCamera.ScreenPointToRay(GetMousePosition());

        surfaceHandler.UpdatePlacementFromRay(mouseRay);
    }

    private void UpdateWallMountedPlacement()
    {
        if (mainCamera == null ||
            wallMountedHandler == null)
        {
            return;
        }

        Ray mouseRay =
            mainCamera.ScreenPointToRay(GetMousePosition());

        wallMountedHandler.UpdatePlacement(mouseRay);
    }

    private void UpdateDoorPlacement()
    {
        if (mainCamera == null ||
            doorHandler == null)
        {
            return;
        }

        Ray mouseRay =
            mainCamera.ScreenPointToRay(GetMousePosition());

        doorHandler.UpdatePlacement(mouseRay);
    }

    public bool StartZonePlacement(ZoneType type)
    {
        if (zonePlacementController == null)
            zonePlacementController = FindAnyObjectByType<ZonePlacementController>();

        if (zonePlacementController == null)
        {
            LogWarning("BuildController: ZonePlacementController is missing.");
            return false;
        }

        CancelBuilding();

        ZoneManager zoneManager = FindAnyObjectByType<ZoneManager>();
        zonePlacementController.Initialize(zoneManager, gridManager);
        return zonePlacementController.BeginPlacement(type);
    }

    public bool StartZoneRemoval()
    {
        if (zonePlacementController == null)
            zonePlacementController = FindAnyObjectByType<ZonePlacementController>();

        if (zonePlacementController == null)
        {
            LogWarning("BuildController: ZonePlacementController is missing.");
            return false;
        }

        CancelBuilding();

        ZoneManager zoneManager = FindAnyObjectByType<ZoneManager>();
        zonePlacementController.Initialize(zoneManager, gridManager);
        return zonePlacementController.BeginRemoval();
    }

    private void UpdateZonePlacementPosition()
    {
        if (zonePlacementController == null || mainCamera == null)
            return;

        Ray ray = mainCamera.ScreenPointToRay(GetMousePosition());
        if (!Physics.Raycast(ray, out RaycastHit hit, 1000f, groundLayer))
        {
            zonePlacementController.ClearPointerPosition();
            return;
        }

        zonePlacementController.UpdatePlacement(hit.point);
    }

    public void StartBuilding(
        BuildableDefinition definition)
    {
        if (definition == null)
        {
            LogWarning(
                "BuildController: No BuildableDefinition was provided."
            );

            return;
        }

        if (definition.prefab == null)
        {
            LogError(
                $"BuildController: Buildable '{definition.displayName}' " +
                "does not have a prefab assigned."
            );

            return;
        }

        CancelBuilding();

        currentDefinition = definition;
        isBuilding = true;

        previewObject = Instantiate(
            currentDefinition.prefab
        );

        placementPreview =
            previewObject.AddComponent<PlacementPreview>();

        placementPreview.Initialize();

        currentHandler = GetHandler(currentDefinition);

        currentHandler.BeginPlacement(
            currentDefinition,
            previewObject,
            placementPreview
        );
    }

    private IPlacementHandler GetHandler(
        BuildableDefinition definition)
    {
        if (definition == null)
            return null;

        if (definition.canBePlacedOnSurface)
            return surfaceHandler;

        if (definition.category == BuildCategory.Taxiways)
            return taxiwayHandler;

        if (definition.category == BuildCategory.Pipelines)
            return pipelineHandler;

        if (definition.placementType == PlacementType.Area)
            return areaHandler;

        if (definition.placementType == PlacementType.Edge)
        {
            if (definition.isWallMounted)
                return wallMountedHandler;

            if (definition.requiresExistingWall)
                return doorHandler;

            if (definition.isSingleEdgePlacement)
                return singleEdgeHandler;

            return edgeHandler;
        }

        if (definition.category == BuildCategory.Roads)
            return roadHandler;

        return cellHandler;
    }

    private void UpdatePlacementPosition()
    {
        UpdatePlacementPosition(GetMousePosition());
    }

    private bool UpdatePlacementPosition(Vector2 screenPosition)
    {
        if (currentHandler == null ||
            previewObject == null ||
            mainCamera == null)
        {
            return false;
        }

        Ray ray = mainCamera.ScreenPointToRay(screenPosition);

        if (!Physics.Raycast(
                ray,
                out RaycastHit hit,
                1000f,
                groundLayer))
        {
            return false;
        }

        if (currentHandler is SingleEdgePlacementHandler singleEdgeHandler)
            singleEdgeHandler.UpdatePlacement(ray, hit.point);
        else
            currentHandler.UpdatePlacement(hit.point);

        return true;
    }

    private void HandleCellDragInput(Mouse mouse)
    {
        Vector2 currentScreenPosition = mouse.position.ReadValue();

        if (mouse.leftButton.wasPressedThisFrame)
        {
            if (IsPointerOverBuildUI())
                return;

            isCellDragPlacing = true;
            hasLastCellDragGridPosition = false;
            lastCellDragScreenPosition = currentScreenPosition;
            ProcessCellDragSample(currentScreenPosition);
        }
        else if (isCellDragPlacing && mouse.leftButton.isPressed)
        {
            if (!IsPointerOverBuildUI())
            {
                ProcessCellDragSegment(
                    lastCellDragScreenPosition,
                    currentScreenPosition);
            }

            lastCellDragScreenPosition = currentScreenPosition;
        }

        if (mouse.leftButton.wasReleasedThisFrame)
        {
            if (isCellDragPlacing && !IsPointerOverBuildUI())
            {
                ProcessCellDragSegment(
                    lastCellDragScreenPosition,
                    currentScreenPosition);
            }

            isCellDragPlacing = false;
            hasLastCellDragGridPosition = false;
        }
    }

    private void ProcessCellDragSegment(Vector2 from, Vector2 to)
    {
        const float sampleSpacing = 8f;
        float distance = Vector2.Distance(from, to);
        int sampleCount = Mathf.Max(1, Mathf.CeilToInt(distance / sampleSpacing));

        for (int i = 1; i <= sampleCount; i++)
        {
            float t = i / (float)sampleCount;
            ProcessCellDragSample(Vector2.Lerp(from, to, t));
        }
    }

    private void ProcessCellDragSample(Vector2 screenPosition)
    {
        if (!(currentHandler is CellPlacementHandler) ||
            !UpdatePlacementPosition(screenPosition))
        {
            return;
        }

        Vector2Int gridPosition = gridManager.WorldToGrid(
            previewObject.transform.position);

        if (hasLastCellDragGridPosition &&
            gridPosition == lastCellDragGridPosition)
        {
            return;
        }

        lastCellDragGridPosition = gridPosition;
        hasLastCellDragGridPosition = true;
        currentHandler.TryPlace();
    }

    private Vector2 GetMousePosition()
    {
        if (Mouse.current == null)
            return Vector2.zero;

        return Mouse.current.position.ReadValue();
    }

    private void HandleAreaInput(Mouse mouse)
    {
        if (IsPointerOverBuildUI())
            return;

        if (mouse.leftButton.wasPressedThisFrame)
            areaHandler.BeginArea();

        if (mouse.leftButton.wasReleasedThisFrame)
            areaHandler.EndArea();
    }

    private void HandleEdgeInput(Mouse mouse)
    {
        if (mouse.leftButton.wasPressedThisFrame)
        {
            if (IsPointerOverBuildUI())
                return;

            edgeHandler.BeginWall();
        }

        if (mouse.leftButton.wasReleasedThisFrame)
            edgeHandler.EndWall();
    }

    private void HandleDoorInput(Mouse mouse)
    {
        if (mouse.leftButton.wasPressedThisFrame &&
            !IsPointerOverBuildUI())
        {
            doorHandler.TryPlace();
        }
    }

    private void HandleWallMountedInput(Mouse mouse)
    {
        if (mouse.leftButton.wasPressedThisFrame &&
            !IsPointerOverBuildUI())
        {
            wallMountedHandler.TryPlace();
        }
    }

    private void HandleRoadInput(Mouse mouse)
    {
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

    private void HandleTaxiwayInput(Mouse mouse)
    {
        if (mouse.leftButton.wasPressedThisFrame &&
            !IsPointerOverBuildUI())
        {
            taxiwayHandler.BeginTaxiway();
        }

        // Always handle release, even if the cursor is
        // now over the build UI.
        if (mouse.leftButton.wasReleasedThisFrame)
        {
            taxiwayHandler.EndTaxiway();
        }
    }

    private void HandlePipelineInput(Mouse mouse)
    {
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
        bool hasBuildWindow =
            buildWindow != null && buildWindow.panel != null;
        bool hasBottomBar =
            bottomBar != null && bottomBar.panel != null;

        if (!hasBuildWindow && !hasBottomBar)
            return false;

        Vector2 mousePosition = GetMousePosition();

        return (hasBuildWindow &&
                buildWindow.worldBound.Contains(mousePosition)) ||
               (hasBottomBar &&
                bottomBar.worldBound.Contains(mousePosition));
    }

    public void CancelBuilding()
    {
        if (zonePlacementController != null)
            zonePlacementController.Cancel();

        if (currentHandler != null)
        {
            currentHandler.Cancel();
            currentHandler.Reset();
        }

        if (previewObject != null)
            Destroy(previewObject);

        previewObject = null;
        placementPreview = null;

        currentDefinition = null;
        currentHandler = null;

        isBuilding = false;
        isCellDragPlacing = false;
        hasLastCellDragGridPosition = false;
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}