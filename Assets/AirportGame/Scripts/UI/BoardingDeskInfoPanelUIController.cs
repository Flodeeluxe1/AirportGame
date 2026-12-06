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
    private Label assignedGatesLabel;
    private Button assignGateButton;

    private PlacedBuilding selectedDesk;
    private PlacedBuilding previousClickedDesk;
    private float previousClickTime = -10f;
    private bool isOpen;

    private const string BoardingDeskDefinitionId = "airport.boarding.desk";

    private void Awake()
    {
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

    private void ResolveReferences()
    {
        if (uiDocument == null) uiDocument = GetComponent<UIDocument>();
        if (mainCamera == null) mainCamera = Camera.main;
        if (buildController == null) buildController = FindAnyObjectByType<BuildController>();
        if (doorInfoPanel == null) doorInfoPanel = FindAnyObjectByType<DoorInfoPanelUIController>();
        if (roomInfoPanel == null) roomInfoPanel = FindAnyObjectByType<RoomInfoPanelUIController>();
        if (cargoTugPanel == null) cargoTugPanel = FindAnyObjectByType<CargoTugLotShopUIController>();
    }

    private PlacedBuilding GetBoardingDeskAtMouse(Vector2 screenPosition)
    {
        if (mainCamera == null)
            return null;

        Ray ray = mainCamera.ScreenPointToRay(screenPosition);
        RaycastHit[] hits = Physics.RaycastAll(ray, 1000f);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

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

        AddSectionTitle(scroll, "Assigned aircraft gates");

        VisualElement assignmentCard = new VisualElement();
        assignmentCard.style.paddingLeft = 12;
        assignmentCard.style.paddingRight = 12;
        assignmentCard.style.paddingTop = 12;
        assignmentCard.style.paddingBottom = 12;
        assignmentCard.style.marginBottom = 12;
        assignmentCard.style.backgroundColor = controlBackgroundColor;
        assignmentCard.style.borderTopLeftRadius = 5;
        assignmentCard.style.borderTopRightRadius = 5;
        assignmentCard.style.borderBottomLeftRadius = 5;
        assignmentCard.style.borderBottomRightRadius = 5;
        assignmentCard.style.minWidth = 0;
        scroll.Add(assignmentCard);

        assignedGatesLabel = CreateLabel("No aircraft gates assigned yet.", 13, false);
        assignedGatesLabel.style.color = secondaryTextColor;
        assignedGatesLabel.style.whiteSpace = WhiteSpace.Normal;
        assignmentCard.Add(assignedGatesLabel);

        assignGateButton = new Button { text = "Assign aircraft gate" };
        assignGateButton.style.width = Length.Percent(100);
        assignGateButton.style.height = 36;
        assignGateButton.style.color = primaryTextColor;
        assignGateButton.style.backgroundColor = assignButtonColor;
        assignGateButton.SetEnabled(false);
        scroll.Add(assignGateButton);

        Label nextStepNote = CreateLabel(
            "Gate selection will be enabled here in the next step.", 12, false);
        nextStepNote.style.color = secondaryTextColor;
        nextStepNote.style.whiteSpace = WhiteSpace.Normal;
        nextStepNote.style.marginTop = 8;
        scroll.Add(nextStepNote);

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

        assignedGatesLabel.text = "No aircraft gates assigned yet.";
    }

    private void OnDisable()
    {
        ClosePanel();
    }

    private void LogError(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogError(message, context);
        else Debug.LogError(message);
    }
}
