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
    private VisualElement accessGroupsContainer;
    private readonly List<Toggle> groupToggles = new List<Toggle>();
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

    private void Update()
    {
        if (isOpen && selectedDoor == null)
            ClosePanel();

        if (Mouse.current == null || !Mouse.current.leftButton.wasPressedThisFrame)
            return;

        Vector2 mousePosition = Mouse.current.position.ReadValue();
        if (IsPointerOverPanel(mousePosition) ||
            (roomInfoPanel != null && roomInfoPanel.IsPointerOverPanel(mousePosition)) ||
            (cargoTugPanel != null && cargoTugPanel.IsPointerOverPanel(mousePosition)))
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
    }

    private void LoadAccessGroups()
    {
        accessGroups.Clear();
        AccessGroup[] loaded = Resources.LoadAll<AccessGroup>("AccessGroups");
        if (loaded != null) accessGroups.AddRange(loaded);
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
        RaycastHit[] hits = Physics.RaycastAll(ray, 1000f);
        Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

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

        ScrollView scroll = new ScrollView();
        scroll.style.flexGrow = 1;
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

        accessGroupsContainer = new VisualElement();
        accessGroupsContainer.style.paddingLeft = 10;
        accessGroupsContainer.style.paddingRight = 10;
        accessGroupsContainer.style.paddingTop = 8;
        accessGroupsContainer.style.paddingBottom = 8;
        accessGroupsContainer.style.marginBottom = 18;
        accessGroupsContainer.style.backgroundColor = controlBackgroundColor;
        scroll.Add(accessGroupsContainer);
        BuildAccessGroupToggles();

        AddSectionTitle(scroll, "Direction");
        VisualElement directionRow = new VisualElement();
        directionRow.style.flexDirection = FlexDirection.Row;
        directionRow.style.alignItems = Align.Center;
        directionRow.style.justifyContent = Justify.SpaceBetween;
        directionRow.style.marginBottom = 8;
        scroll.Add(directionRow);

        oneWayToggle = new Toggle("One-way door");
        oneWayToggle.style.color = primaryTextColor;
        oneWayToggle.style.flexGrow = 1;
        oneWayToggle.RegisterValueChangedCallback(evt =>
        {
            if (!refreshingControls && selectedDoor != null)
                selectedDoor.SetOneWay(evt.newValue);
            RefreshPanel();
        });
        directionRow.Add(oneWayToggle);

        invertToggle = new Toggle("Invert direction");
        invertToggle.style.color = primaryTextColor;
        invertToggle.RegisterValueChangedCallback(evt =>
        {
            if (!refreshingControls && selectedDoor != null)
                selectedDoor.SetDirectionInverted(evt.newValue);
            RefreshPanel();
        });
        directionRow.Add(invertToggle);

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

    private void BuildAccessGroupToggles()
    {
        accessGroupsContainer.Clear();
        groupToggles.Clear();
        for (int i = 0; i < accessGroups.Count; i++)
        {
            AccessGroup group = accessGroups[i];
            if (group == null) continue;

            Toggle toggle = new Toggle(group.DisplayName);
            toggle.style.color = primaryTextColor;
            toggle.RegisterValueChangedCallback(evt =>
            {
                if (refreshingControls || selectedDoor == null) return;

                List<AccessGroup> selected = new List<AccessGroup>();
                for (int index = 0; index < groupToggles.Count; index++)
                {
                    if (groupToggles[index].value &&
                        index < accessGroups.Count &&
                        accessGroups[index] != null)
                        selected.Add(accessGroups[index]);
                }

                selectedDoor.SetAllowedGroups(selected);
                RefreshPanel();
            });
            groupToggles.Add(toggle);
            accessGroupsContainer.Add(toggle);
        }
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

        isOpen = true;
        if (panel != null) panel.style.display = DisplayStyle.Flex;
        RefreshPanel();
    }

    public void ClosePanel()
    {
        isOpen = false;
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
        accessGroupsContainer.SetEnabled(!selectedDoor.NoAccess);

        IReadOnlyList<AccessGroup> allowed = selectedDoor.AllowedGroups;
        for (int i = 0; i < groupToggles.Count; i++)
        {
            AccessGroup group = i < accessGroups.Count ? accessGroups[i] : null;
            bool selected = false;
            if (group != null && allowed != null)
            {
                for (int j = 0; j < allowed.Count; j++)
                {
                    if (allowed[j] == group) { selected = true; break; }
                }
            }
            groupToggles[i].SetValueWithoutNotify(selected);
        }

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
