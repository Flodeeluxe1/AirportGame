using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

/// <summary>
/// Double-click information panel for placed boarding desks.
/// Uses the shared AirportUI document and the existing right-side panel style.
/// </summary>
public class BoardingDeskInfoPanelUIController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole;

    [Header("References")]
    [SerializeField] private UIDocument uiDocument;
    [SerializeField] private Camera mainCamera;
    [SerializeField] private BuildController buildController;
    [SerializeField] private DoorInfoPanelUIController doorInfoPanel;
    [SerializeField] private RoomInfoPanelUIController roomInfoPanel;
    [SerializeField] private CargoTugLotShopUIController cargoTugPanel;
    [SerializeField] private AircraftGateRegistry gateRegistry;

    [Header("Double Click")]
    [SerializeField, Min(0.1f)] private float doubleClickSeconds = 0.35f;

    [Header("Panel")]
    [SerializeField] private float panelWidth = 320f;
    [SerializeField] private float panelPadding = 18f;

    [Header("UI Colors")]
    [SerializeField] private Color panelBackgroundColor = new Color(0.10f, 0.12f, 0.15f, 0.98f);
    [SerializeField] private Color primaryTextColor = new Color(0.95f, 0.96f, 0.98f, 1f);
    [SerializeField] private Color secondaryTextColor = new Color(0.72f, 0.76f, 0.82f, 1f);
    [SerializeField] private Color controlBackgroundColor = new Color(0.16f, 0.18f, 0.22f, 1f);
    [SerializeField] private Color closeButtonColor = new Color(0.25f, 0.28f, 0.33f, 1f);
    [SerializeField] private Color assignButtonColor = new Color(0.18f, 0.48f, 0.28f, 1f);

    private VisualElement root;
    private VisualElement panel;
    private Label deskNameLabel;
    private VisualElement assignedGatesContainer;
    private Button assignGateButton;
    private Label selectionStatusLabel;
    private Button cancelSelectionButton;

    private PlacedBuilding selectedDesk;
    private PlacedBuilding previousClickedDesk;
    private float previousClickTime = -10f;
    private bool isOpen;
    private bool isSelectingGate;
    private readonly RaycastHit[] selectionHits = new RaycastHit[24];
    private MaterialPropertyBlock highlightBlock;
    private List<Renderer> highlightedRenderers = new List<Renderer>();
    private List<MaterialPropertyBlock> originalRendererBlocks =
        new List<MaterialPropertyBlock>();
    private AircraftGate hoveredGate;

    public static bool IsGateSelectionMode { get; private set; }

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
    private static readonly Color GateHoverColor = new Color(0.15f, 0.9f, 1f, 1f);

    private const string BoardingDeskDefinitionId = "airport.boarding.desk";

    private void Awake()
    {
        highlightBlock = new MaterialPropertyBlock();
        ResolveReferences();
        if (uiDocument == null)
        {
            LogError("BoardingDeskInfoPanelUIController: UIDocument is missing.", this);
            return;
        }

        root = uiDocument.rootVisualElement;
        BuildPanel();
        ClosePanel();
    }

    private void Update()
    {
        if (isOpen && selectedDesk == null)
            ClosePanel();

        if (isSelectingGate)
        {
            UpdateGateSelection();
            return;
        }

        if (Mouse.current == null || !Mouse.current.leftButton.wasPressedThisFrame)
            return;

        Vector2 mousePosition = Mouse.current.position.ReadValue();
        if (IsPointerOverPanel(mousePosition) ||
            (doorInfoPanel != null && doorInfoPanel.IsPointerOverPanel(mousePosition)) ||
            (roomInfoPanel != null && roomInfoPanel.IsPointerOverPanel(mousePosition)) ||
            (cargoTugPanel != null && cargoTugPanel.IsPointerOverPanel(mousePosition)))
            return;

        if (buildController != null && buildController.IsBuilding)
            return;

        PlacedBuilding clickedDesk = GetBoardingDeskAtMouse(mousePosition);
        if (clickedDesk == null)
        {
            previousClickedDesk = null;
            previousClickTime = -10f;
            return;
        }

        float now = Time.unscaledTime;
        bool isDoubleClick = clickedDesk == previousClickedDesk &&
                             now - previousClickTime <= doubleClickSeconds;
        previousClickedDesk = clickedDesk;
        previousClickTime = now;

        if (isDoubleClick)
            OpenForBoardingDesk(clickedDesk);
    }

    private void UpdateGateSelection()
    {
        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
        {
            CancelGateSelection();
            return;
        }

        if (Mouse.current == null)
            return;

        Vector2 mousePosition = Mouse.current.position.ReadValue();
        bool pointerOverAnyPanel =
            IsPointerOverPanel(mousePosition) ||
            (doorInfoPanel != null && doorInfoPanel.IsPointerOverPanel(mousePosition)) ||
            (roomInfoPanel != null && roomInfoPanel.IsPointerOverPanel(mousePosition)) ||
            (cargoTugPanel != null && cargoTugPanel.IsPointerOverPanel(mousePosition));

        AircraftGate gateUnderMouse = pointerOverAnyPanel
            ? null
            : GetAircraftGateAtMouse(mousePosition);
        UpdateHoveredGate(gateUnderMouse);

        if (!Mouse.current.leftButton.wasPressedThisFrame ||
            IsPointerOverPanel(mousePosition) ||
            (doorInfoPanel != null && doorInfoPanel.IsPointerOverPanel(mousePosition)) ||
            (roomInfoPanel != null && roomInfoPanel.IsPointerOverPanel(mousePosition)) ||
            (cargoTugPanel != null && cargoTugPanel.IsPointerOverPanel(mousePosition)))
            return;

        if (gateUnderMouse == null)
        {
            if (logToConsole)
                Debug.LogWarning("Gate selection: click a placed aircraft gate.", this);
            return;
        }

        if (selectedDesk == null)
        {
            CancelGateSelection();
            return;
        }

        bool added = selectedDesk.AddAssignedAircraftGate(gateUnderMouse.StableId);
        if (logToConsole)
            Debug.Log(added
                ? $"Assigned {gateUnderMouse.DisplayName} to {selectedDesk.name}."
                : $"{gateUnderMouse.DisplayName} is already assigned to this boarding desk.", this);

        CancelGateSelection();
        RefreshPanel();
    }

    private AircraftGate GetAircraftGateAtMouse(Vector2 screenPosition)
    {
        if (mainCamera == null)
            return null;

        Ray ray = mainCamera.ScreenPointToRay(screenPosition);
        int hitCount = Physics.RaycastNonAlloc(
            ray,
            selectionHits,
            1000f,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.UseGlobal);
        int nearestBuildingHit = -1;
        float nearestDistance = float.MaxValue;

        for (int i = 0; i < hitCount; i++)
        {
            if (selectionHits[i].collider.GetComponentInParent<PlacedBuilding>() == null ||
                selectionHits[i].distance >= nearestDistance)
            {
                continue;
            }

            nearestBuildingHit = i;
            nearestDistance = selectionHits[i].distance;
        }

        if (nearestBuildingHit < 0)
            return null;

        PlacedBuilding placedBuilding =
            selectionHits[nearestBuildingHit].collider.GetComponentInParent<PlacedBuilding>();
        AircraftGate gate = placedBuilding != null
            ? placedBuilding.GetComponent<AircraftGate>()
            : null;

        return gate != null && gate.TryGetGridOrigin(out _) ? gate : null;
    }

    private void BeginGateSelection()
    {
        if (!isOpen || selectedDesk == null)
            return;

        if (buildController != null && buildController.IsBuilding)
        {
            selectionStatusLabel.text = "Exit building mode before selecting an aircraft gate.";
            selectionStatusLabel.style.display = DisplayStyle.Flex;
            return;
        }

        isSelectingGate = true;
        IsGateSelectionMode = true;
        previousClickedDesk = null;
        previousClickTime = -10f;
        selectionStatusLabel.text = "Click an aircraft gate in the airport.";
        selectionStatusLabel.style.display = DisplayStyle.Flex;
        cancelSelectionButton.style.display = DisplayStyle.Flex;
        assignGateButton.SetEnabled(false);
    }

    private void CancelGateSelection()
    {
        isSelectingGate = false;
        IsGateSelectionMode = false;
        UpdateHoveredGate(null);

        if (selectionStatusLabel != null)
            selectionStatusLabel.style.display = DisplayStyle.None;
        if (cancelSelectionButton != null)
            cancelSelectionButton.style.display = DisplayStyle.None;
        if (assignGateButton != null)
            assignGateButton.SetEnabled(isOpen && selectedDesk != null);
    }

    private void UpdateHoveredGate(AircraftGate gate)
    {
        if (hoveredGate == gate)
            return;

        RestoreHoveredGateHighlight();

        // Unity can recreate managed fields during script/domain reloads.
        // Ensure the reusable destination block exists before passing it to
        // Renderer.GetPropertyBlock.
        if (highlightBlock == null)
            highlightBlock = new MaterialPropertyBlock();
        hoveredGate = gate;

        if (hoveredGate == null)
            return;

        Renderer[] renderers = hoveredGate.GetComponentsInChildren<Renderer>();
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null)
                continue;

            MaterialPropertyBlock original = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(original);
            originalRendererBlocks.Add(original);
            highlightedRenderers.Add(renderer);

            renderer.GetPropertyBlock(highlightBlock);
            highlightBlock.SetColor(BaseColorId, GateHoverColor);
            highlightBlock.SetColor(ColorId, GateHoverColor);
            highlightBlock.SetColor(EmissionColorId, GateHoverColor * 0.35f);
            renderer.SetPropertyBlock(highlightBlock);
            highlightBlock.Clear();
        }
    }

    private void RestoreHoveredGateHighlight()
    {
        // Unity may recreate managed state during a domain reload. Rebuild the
        // non-serialized highlight caches defensively before accessing them.
        if (highlightedRenderers == null)
            highlightedRenderers = new List<Renderer>();

        if (originalRendererBlocks == null)
            originalRendererBlocks = new List<MaterialPropertyBlock>();

        int restoreCount = Mathf.Min(
            highlightedRenderers.Count,
            originalRendererBlocks.Count);

        for (int i = 0; i < restoreCount; i++)
        {
            Renderer renderer = highlightedRenderers[i];
            MaterialPropertyBlock original = originalRendererBlocks[i];

            if (renderer != null && original != null)
                renderer.SetPropertyBlock(original);
        }

        highlightedRenderers.Clear();
        originalRendererBlocks.Clear();
        hoveredGate = null;
    }

    private void ResolveReferences()
    {
        if (uiDocument == null) uiDocument = GetComponent<UIDocument>();
        if (mainCamera == null) mainCamera = Camera.main;
        if (buildController == null) buildController = FindAnyObjectByType<BuildController>();
        if (doorInfoPanel == null) doorInfoPanel = FindAnyObjectByType<DoorInfoPanelUIController>();
        if (roomInfoPanel == null) roomInfoPanel = FindAnyObjectByType<RoomInfoPanelUIController>();
        if (cargoTugPanel == null) cargoTugPanel = FindAnyObjectByType<CargoTugLotShopUIController>();
        if (gateRegistry == null) gateRegistry = FindAnyObjectByType<AircraftGateRegistry>();
    }

    private PlacedBuilding GetBoardingDeskAtMouse(Vector2 screenPosition)
    {
        if (mainCamera == null)
            return null;

        Ray ray = mainCamera.ScreenPointToRay(screenPosition);
        RaycastHit[] hits = BuildingPointerQuery.RaycastAllSorted(
            ray,
            1000f,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.UseGlobal);

        for (int i = 0; i < hits.Length; i++)
        {
            PlacedBuilding building = hits[i].collider.GetComponentInParent<PlacedBuilding>();
            if (building == null)
                continue;

            return IsBoardingDesk(building) ? building : null;
        }

        return null;
    }

    public bool IsBoardingDeskAtScreenPosition(Vector2 screenPosition)
    {
        return GetBoardingDeskAtMouse(screenPosition) != null;
    }

    private bool IsBoardingDesk(PlacedBuilding building)
    {
        return building != null &&
               building.Definition != null &&
               building.Definition.id == BoardingDeskDefinitionId;
    }

    private void BuildPanel()
    {
        panel = new VisualElement { name = "BoardingDeskInfoPanel" };
        panel.style.position = Position.Absolute;
        panel.style.top = 0;
        panel.style.right = 0;
        panel.style.bottom = 0;
        panel.style.width = panelWidth;
        panel.style.paddingLeft = panelPadding;
        panel.style.paddingRight = panelPadding;
        panel.style.paddingTop = panelPadding;
        panel.style.paddingBottom = panelPadding;
        panel.style.backgroundColor = panelBackgroundColor;
        panel.style.borderLeftWidth = 1;
        panel.style.borderLeftColor = new Color(1f, 1f, 1f, 0.12f);
        panel.style.display = DisplayStyle.None;
        panel.style.overflow = Overflow.Hidden;

        ScrollView scroll = new ScrollView(ScrollViewMode.Vertical);
        scroll.style.flexGrow = 1;
        scroll.style.minWidth = 0;
        scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
        scroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
        scroll.contentContainer.style.minWidth = 0;
        panel.Add(scroll);

        VisualElement header = new VisualElement();
        header.style.flexDirection = FlexDirection.Row;
        header.style.alignItems = Align.Center;
        header.style.justifyContent = Justify.SpaceBetween;
        header.style.marginBottom = 18;
        scroll.Add(header);

        Label title = CreateLabel("Boarding Desk", 20, true);
        title.style.flexGrow = 1;
        header.Add(title);

        Button close = new Button(ClosePanel) { text = "X" };
        close.style.width = 32;
        close.style.height = 32;
        close.style.color = primaryTextColor;
        close.style.backgroundColor = closeButtonColor;
        header.Add(close);

        deskNameLabel = CreateLabel("", 13, false);
        deskNameLabel.style.color = secondaryTextColor;
        deskNameLabel.style.marginBottom = 18;
        scroll.Add(deskNameLabel);

        assignGateButton = new Button { text = "Assign aircraft gate" };
        assignGateButton.style.width = Length.Percent(100);
        assignGateButton.style.height = 36;
        assignGateButton.style.color = primaryTextColor;
        assignGateButton.style.backgroundColor = assignButtonColor;
        assignGateButton.clicked += BeginGateSelection;
        scroll.Add(assignGateButton);

        AddSectionTitle(scroll, "Assigned aircraft gates");

        VisualElement assignmentCard = new VisualElement();
        assignmentCard.style.paddingLeft = 12;
        assignmentCard.style.paddingRight = 12;
        assignmentCard.style.paddingTop = 12;
        assignmentCard.style.paddingBottom = 12;
        assignmentCard.style.marginTop = 8;
        assignmentCard.style.backgroundColor = controlBackgroundColor;
        assignmentCard.style.borderTopLeftRadius = 5;
        assignmentCard.style.borderTopRightRadius = 5;
        assignmentCard.style.borderBottomLeftRadius = 5;
        assignmentCard.style.borderBottomRightRadius = 5;
        assignmentCard.style.minWidth = 0;
        scroll.Add(assignmentCard);

        assignedGatesContainer = new VisualElement();
        assignedGatesContainer.style.minWidth = 0;
        assignmentCard.Add(assignedGatesContainer);

        selectionStatusLabel = CreateLabel("Click an aircraft gate in the airport.", 12, false);
        selectionStatusLabel.style.color = new Color(0.45f, 0.82f, 1f, 1f);
        selectionStatusLabel.style.whiteSpace = WhiteSpace.Normal;
        selectionStatusLabel.style.marginTop = 8;
        selectionStatusLabel.style.display = DisplayStyle.None;
        scroll.Add(selectionStatusLabel);

        cancelSelectionButton = new Button(CancelGateSelection) { text = "Cancel" };
        cancelSelectionButton.style.width = Length.Percent(100);
        cancelSelectionButton.style.height = 32;
        cancelSelectionButton.style.marginTop = 6;
        cancelSelectionButton.style.display = DisplayStyle.None;
        scroll.Add(cancelSelectionButton);

        root.Add(panel);
    }

    private Label CreateLabel(string text, int fontSize, bool bold)
    {
        Label label = new Label(text);
        label.style.color = primaryTextColor;
        label.style.fontSize = fontSize;
        label.style.unityFontStyleAndWeight = bold ? FontStyle.Bold : FontStyle.Normal;
        return label;
    }

    private void AddSectionTitle(VisualElement parent, string text)
    {
        Label label = CreateLabel(text, 15, true);
        label.style.marginBottom = 8;
        parent.Add(label);
    }

    public void OpenForBoardingDesk(PlacedBuilding desk)
    {
        if (!IsBoardingDesk(desk))
            return;

        ResolveReferences();
        CancelGateSelection();
        selectedDesk = desk;

        if (doorInfoPanel != null) doorInfoPanel.ClosePanel();
        if (roomInfoPanel != null) roomInfoPanel.ClosePanel();
        if (cargoTugPanel != null) cargoTugPanel.ClosePanel();

        isOpen = true;
        if (panel != null)
            panel.style.display = DisplayStyle.Flex;

        RefreshPanel();
    }

    public void ClosePanel()
    {
        CancelGateSelection();
        isOpen = false;
        selectedDesk = null;
        if (panel != null)
            panel.style.display = DisplayStyle.None;
    }

    public bool IsPointerOverPanel(Vector2 screenPosition)
    {
        return isOpen && screenPosition.x >= Screen.width - panelWidth;
    }

    private void RefreshPanel()
    {
        if (!isOpen || selectedDesk == null)
            return;

        deskNameLabel.text = selectedDesk.Definition != null
            ? selectedDesk.Definition.displayName
            : selectedDesk.gameObject.name;

        assignedGatesContainer.Clear();
        IReadOnlyList<string> assignedGateIds = selectedDesk.AssignedAircraftGateIds;
        if (assignedGateIds == null || assignedGateIds.Count == 0)
        {
            Label empty = CreateLabel("No aircraft gates assigned yet.", 13, false);
            empty.style.color = secondaryTextColor;
            assignedGatesContainer.Add(empty);
        }
        else
        {
            for (int i = 0; i < assignedGateIds.Count; i++)
            {
                string gateId = assignedGateIds[i];
                string gateName = gateId;
                if (gateRegistry != null &&
                    gateRegistry.TryGetGate(gateId, out AircraftGate assignedGate) &&
                    assignedGate != null)
                {
                    gateName = assignedGate.DisplayName;
                }
                else
                {
                    gateName = "Unavailable gate (" + gateId + ")";
                }

                VisualElement gateEntry = new VisualElement();
                gateEntry.style.minWidth = 0;
                gateEntry.style.marginBottom = 10;

                Label name = CreateLabel(gateName, 13, false);
                name.style.whiteSpace = WhiteSpace.Normal;
                name.style.marginBottom = 4;
                gateEntry.Add(name);

                VisualElement controlsRow = new VisualElement();
                controlsRow.style.flexDirection = FlexDirection.Row;
                controlsRow.style.alignItems = Align.Center;
                controlsRow.style.justifyContent = Justify.SpaceBetween;
                controlsRow.style.minWidth = 0;
                gateEntry.Add(controlsRow);

                PlacedBuilding deskForToggle = selectedDesk;
                string gateIdForToggle = gateId;
                Toggle busTransportToggle = new Toggle("Use passenger bus");
                busTransportToggle.value =
                    deskForToggle.UsesPassengerBusForAircraftGate(gateIdForToggle);
                busTransportToggle.tooltip =
                    "Transport passengers between the terminal and this aircraft gate by bus.";
                busTransportToggle.style.flexGrow = 1;
                busTransportToggle.style.minWidth = 0;
                busTransportToggle.RegisterValueChangedCallback(evt =>
                {
                    if (deskForToggle != null)
                    {
                        deskForToggle.SetPassengerBusTransportForAircraftGate(
                            gateIdForToggle, evt.newValue);
                    }
                });
                controlsRow.Add(busTransportToggle);

                string idToRemove = gateId;
                Button remove = new Button(() =>
                {
                    selectedDesk.RemoveAssignedAircraftGate(idToRemove);
                    RefreshPanel();
                }) { text = "Remove" };
                remove.style.width = 64;
                remove.style.minWidth = 64;
                remove.style.height = 28;
                remove.style.marginLeft = 8;
                remove.style.color = primaryTextColor;
                remove.style.backgroundColor = closeButtonColor;
                controlsRow.Add(remove);
                assignedGatesContainer.Add(gateEntry);
            }
        }

        assignGateButton.SetEnabled(!isSelectingGate);
    }

    private void OnDisable()
    {
        ClosePanel();
        RestoreHoveredGateHighlight();
    }

    private void LogError(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogError(message, context);
        else Debug.LogError(message);
    }
}
