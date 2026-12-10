using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

/// <summary>
/// Double-click information and access settings panel for placed doors.
/// Shares the right-side UI document and visual style used by room/cargo panels.
/// </summary>
public class DoorInfoPanelUIController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole;
    [Header("References")]
    [SerializeField] private UIDocument uiDocument;
    [SerializeField] private Camera mainCamera;
    [SerializeField] private BuildController buildController;
    [SerializeField] private RoomInfoPanelUIController roomInfoPanel;
    [SerializeField] private CargoTugLotShopUIController cargoTugPanel;
    [SerializeField] private BoardingDeskInfoPanelUIController boardingDeskPanel;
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

    private VisualElement root;
    private VisualElement panel;
    private Label doorNameLabel;
    private Label directionSummaryLabel;
    private Toggle noAccessToggle;
    private Toggle oneWayToggle;
    private Toggle invertToggle;
    private Button accessGroupDropdownButton;
    private VisualElement accessGroupOptions;
    private Label allowedGroupsSummaryLabel;
    private readonly List<Toggle> accessGroupToggles = new List<Toggle>();
    private readonly List<AccessGroup> accessGroups = new List<AccessGroup>();
    private DoorAccessController selectedDoor;
    private PlacedBuilding selectedBuilding;
    private DoorAccessController previousClickedDoor;
    private float previousClickTime = -10f;
    private bool isOpen;
    private bool refreshingControls;

    private void Awake()
    {
        ResolveReferences();
        if (uiDocument == null)
        {
            if (logToConsole)
                Debug.LogError("DoorInfoPanelUIController: UIDocument is missing.", this);
            return;
        }

        root = uiDocument.rootVisualElement;
        LoadAccessGroups();
        BuildPanel();
        ClosePanel();
    }

    private void OnDisable()
    {
        DoorAccessController.SetDoorSettingsWindowOpen(false);
    }

    private void Update()
    {
        if (BoardingDeskInfoPanelUIController.IsGateSelectionMode)
            return;

        if (isOpen && selectedDoor == null)
            ClosePanel();

        if (Mouse.current == null || !Mouse.current.leftButton.wasPressedThisFrame)
            return;

        Vector2 mousePosition = Mouse.current.position.ReadValue();
        if (IsPointerOverPanel(mousePosition) ||
            (roomInfoPanel != null && roomInfoPanel.IsPointerOverPanel(mousePosition)) ||
            (cargoTugPanel != null && cargoTugPanel.IsPointerOverPanel(mousePosition)) ||
            (boardingDeskPanel != null && boardingDeskPanel.IsPointerOverPanel(mousePosition)))
            return;

        if (buildController != null && buildController.IsBuilding)
            return;

        DoorAccessController clickedDoor = GetDoorAtMouse(mousePosition);
        if (clickedDoor == null)
        {
            previousClickedDoor = null;
            previousClickTime = -10f;
            return;
        }

        float now = Time.unscaledTime;
        bool isDoubleClick = clickedDoor == previousClickedDoor &&
                             now - previousClickTime <= doubleClickSeconds;
        previousClickedDoor = clickedDoor;
        previousClickTime = now;

        if (isDoubleClick)
            OpenForDoor(clickedDoor);
    }

    private void ResolveReferences()
    {
        if (uiDocument == null) uiDocument = GetComponent<UIDocument>();
        if (mainCamera == null) mainCamera = Camera.main;
        if (buildController == null) buildController = FindAnyObjectByType<BuildController>();
        if (roomInfoPanel == null) roomInfoPanel = FindAnyObjectByType<RoomInfoPanelUIController>();
        if (cargoTugPanel == null) cargoTugPanel = FindAnyObjectByType<CargoTugLotShopUIController>();
        if (boardingDeskPanel == null) boardingDeskPanel = FindAnyObjectByType<BoardingDeskInfoPanelUIController>();
    }

    private void LoadAccessGroups()
    {
        accessGroups.Clear();
        AccessGroup[] loaded = Resources.LoadAll<AccessGroup>("AccessGroups");
        if (loaded != null)
            accessGroups.AddRange(loaded);
        accessGroups.RemoveAll(group => group == null);
        accessGroups.Sort((a, b) =>
        {
            if (a == null) return b == null ? 0 : 1;
            if (b == null) return -1;
            if (a.IsPublic != b.IsPublic)
                return a.IsPublic ? -1 : 1;
            return string.Compare(
                a.DisplayName, b.DisplayName,
                StringComparison.OrdinalIgnoreCase);
        });
    }

    private DoorAccessController GetDoorAtMouse(Vector2 screenPosition)
    {
        if (mainCamera == null) return null;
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

            if (building.Definition == null ||
                building.Definition.category != BuildCategory.Door)
                return null;

            DoorAccessController access =
                building.GetComponent<DoorAccessController>();
            if (access == null)
                access = building.gameObject.AddComponent<DoorAccessController>();
            return access;
        }

        return null;
    }

    private void BuildPanel()
    {
        panel = new VisualElement { name = "DoorInfoPanel" };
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

        Label title = CreateLabel("Door Settings", 20, true);
        title.style.flexGrow = 1;
        header.Add(title);

        Button close = new Button(ClosePanel) { text = "X" };
        close.style.width = 32;
        close.style.height = 32;
        close.style.color = primaryTextColor;
        close.style.backgroundColor = closeButtonColor;
        header.Add(close);

        doorNameLabel = CreateLabel("", 13, false);
        doorNameLabel.style.color = secondaryTextColor;
        doorNameLabel.style.marginBottom = 18;
        scroll.Add(doorNameLabel);

        AddSectionTitle(scroll, "Room Access");
        noAccessToggle = new Toggle("No access — completely restricted");
        noAccessToggle.style.color = primaryTextColor;
        noAccessToggle.style.marginBottom = 10;
        noAccessToggle.RegisterValueChangedCallback(evt =>
        {
            if (!refreshingControls && selectedDoor != null)
                selectedDoor.SetNoAccess(evt.newValue);
            RefreshPanel();
        });
        scroll.Add(noAccessToggle);

        Label description = CreateLabel(
            "Any selected group may pass. Public is selected by default and allows everyone.", 12, false);
        description.style.color = secondaryTextColor;
        description.style.whiteSpace = WhiteSpace.Normal;
        description.style.marginBottom = 8;
        scroll.Add(description);

        accessGroupDropdownButton = new Button(ToggleAccessGroupOptions)
        {
            text = "Select allowed groups  ▾"
        };
        accessGroupDropdownButton.style.marginBottom = 4;
        accessGroupDropdownButton.style.width = Length.Percent(100);
        accessGroupDropdownButton.style.minWidth = 0;
        accessGroupDropdownButton.style.whiteSpace = WhiteSpace.Normal;
        scroll.Add(accessGroupDropdownButton);

        accessGroupOptions = new VisualElement();
        accessGroupOptions.style.display = DisplayStyle.None;
        accessGroupOptions.style.marginBottom = 8;
        accessGroupOptions.style.paddingLeft = 8;
        accessGroupOptions.style.paddingTop = 4;
        accessGroupOptions.style.paddingBottom = 4;
        accessGroupOptions.style.backgroundColor = controlBackgroundColor;
        accessGroupOptions.style.minWidth = 0;
        scroll.Add(accessGroupOptions);

        accessGroupToggles.Clear();
        for (int i = 0; i < accessGroups.Count; i++)
        {
            AccessGroup group = accessGroups[i];
            if (group == null)
                continue;

            Toggle groupToggle = new Toggle(group.DisplayName);
            groupToggle.style.color = primaryTextColor;
            groupToggle.style.minWidth = 0;
            groupToggle.RegisterValueChangedCallback(evt =>
            {
                if (refreshingControls || selectedDoor == null)
                    return;

                ApplySelectedAccessGroups();
            });
            accessGroupToggles.Add(groupToggle);
            accessGroupOptions.Add(groupToggle);
        }

        allowedGroupsSummaryLabel = CreateLabel("Allowed groups: Public", 12, true);
        allowedGroupsSummaryLabel.style.color = new Color(1f, 0.82f, 0.12f, 1f);
        allowedGroupsSummaryLabel.style.whiteSpace = WhiteSpace.Normal;
        allowedGroupsSummaryLabel.style.marginBottom = 18;
        allowedGroupsSummaryLabel.style.minWidth = 0;
        scroll.Add(allowedGroupsSummaryLabel);

        AddSectionTitle(scroll, "Direction");
        oneWayToggle = new Toggle("One-way door");
        oneWayToggle.style.color = primaryTextColor;
        oneWayToggle.style.marginBottom = 6;
        oneWayToggle.style.minWidth = 0;
        oneWayToggle.RegisterValueChangedCallback(evt =>
        {
            if (!refreshingControls && selectedDoor != null)
                selectedDoor.SetOneWay(evt.newValue);
            RefreshPanel();
        });
        scroll.Add(oneWayToggle);

        invertToggle = new Toggle("Invert direction");
        invertToggle.style.color = primaryTextColor;
        invertToggle.style.marginBottom = 10;
        invertToggle.style.minWidth = 0;
        invertToggle.RegisterValueChangedCallback(evt =>
        {
            if (!refreshingControls && selectedDoor != null)
                selectedDoor.SetDirectionInverted(evt.newValue);
            RefreshPanel();
        });
        scroll.Add(invertToggle);

        directionSummaryLabel = CreateLabel("", 12, false);
        directionSummaryLabel.style.color = secondaryTextColor;
        directionSummaryLabel.style.whiteSpace = WhiteSpace.Normal;
        directionSummaryLabel.style.marginBottom = 18;
        scroll.Add(directionSummaryLabel);

        Label indicatorNote = CreateLabel(
            "The floor indicator shows the permitted direction in build and game modes.",
            12, false);
        indicatorNote.style.color = secondaryTextColor;
        indicatorNote.style.whiteSpace = WhiteSpace.Normal;
        scroll.Add(indicatorNote);

        root.Add(panel);
    }

    private void ToggleAccessGroupOptions()
    {
        if (selectedDoor == null || selectedDoor.NoAccess || accessGroupOptions == null)
            return;

        accessGroupOptions.style.display =
            accessGroupOptions.style.display == DisplayStyle.None
                ? DisplayStyle.Flex
                : DisplayStyle.None;
    }

    private void ApplySelectedAccessGroups()
    {
        List<AccessGroup> selected = new List<AccessGroup>();
        for (int i = 0; i < accessGroups.Count; i++)
        {
            if (i < accessGroupToggles.Count &&
                accessGroupToggles[i].value &&
                accessGroups[i] != null)
                selected.Add(accessGroups[i]);
        }

        selectedDoor.SetAllowedGroups(selected);
        RefreshPanel();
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

    public void OpenForDoor(DoorAccessController door)
    {
        if (door == null) return;
        ResolveReferences();
        selectedDoor = door;
        selectedBuilding = door.GetComponent<PlacedBuilding>();

        if (roomInfoPanel != null) roomInfoPanel.ClosePanel();
        if (cargoTugPanel != null) cargoTugPanel.ClosePanel();
        if (boardingDeskPanel != null) boardingDeskPanel.ClosePanel();

        isOpen = true;
        DoorAccessController.SetDoorSettingsWindowOpen(true);
        if (panel != null) panel.style.display = DisplayStyle.Flex;
        RefreshPanel();
    }

    public void ClosePanel()
    {
        isOpen = false;
        DoorAccessController.SetDoorSettingsWindowOpen(false);
        selectedDoor = null;
        selectedBuilding = null;
        if (panel != null) panel.style.display = DisplayStyle.None;
    }

    public bool IsPointerOverPanel(Vector2 screenPosition)
    {
        return isOpen && screenPosition.x >= Screen.width - panelWidth;
    }

    private void RefreshPanel()
    {
        if (selectedDoor == null || panel == null) return;
        refreshingControls = true;

        doorNameLabel.text = selectedBuilding != null &&
                             selectedBuilding.Definition != null
            ? selectedBuilding.Definition.displayName
            : selectedDoor.gameObject.name;

        noAccessToggle.SetValueWithoutNotify(selectedDoor.NoAccess);
        oneWayToggle.SetValueWithoutNotify(selectedDoor.OneWay);
        invertToggle.SetValueWithoutNotify(selectedDoor.InvertDirection);
        invertToggle.SetEnabled(selectedDoor.OneWay);
        accessGroupDropdownButton.SetEnabled(!selectedDoor.NoAccess);
        accessGroupOptions.SetEnabled(!selectedDoor.NoAccess);
        if (selectedDoor.NoAccess)
            accessGroupOptions.style.display = DisplayStyle.None;

        IReadOnlyList<AccessGroup> allowed = selectedDoor.AllowedGroups;
        int selectedCount = 0;
        string selectedNames = "";
        for (int i = 0; i < accessGroups.Count; i++)
        {
            AccessGroup group = accessGroups[i];
            bool isSelected = false;
            if (allowed != null)
            {
                for (int j = 0; j < allowed.Count; j++)
                {
                    if (allowed[j] == group)
                    {
                        isSelected = true;
                        break;
                    }
                }
            }

            accessGroupToggles[i].SetValueWithoutNotify(isSelected);
            if (!isSelected)
                continue;

            if (selectedCount > 0)
                selectedNames += ", ";
            selectedNames += group.DisplayName;
            selectedCount++;
        }

        if (selectedCount == 0)
            allowedGroupsSummaryLabel.text = "Allowed groups:\n- None";
        else
            allowedGroupsSummaryLabel.text = "Allowed groups:\n- " +
                selectedNames.Replace(", ", "\n- ");

        if (selectedDoor.NoAccess)
            directionSummaryLabel.text =
                "Nobody can pass. Group and direction settings are retained.";
        else if (!selectedDoor.OneWay)
            directionSummaryLabel.text = "Allowed groups may pass in both directions.";
        else
            directionSummaryLabel.text = selectedDoor.InvertDirection
                ? "One-way: permitted direction is reversed."
                : "One-way: permitted direction follows the door arrow.";

        refreshingControls = false;
    }
}
