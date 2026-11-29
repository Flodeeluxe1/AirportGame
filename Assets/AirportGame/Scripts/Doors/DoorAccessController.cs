using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Access and direction rules for a placed door. New and legacy doors default
/// to Public access and unrestricted two-way passage.
/// </summary>
[DisallowMultipleComponent]
public class DoorAccessController : MonoBehaviour
{
    public static event System.Action AccessRulesChanged;
    private static bool doorSettingsWindowOpen;

    [SerializeField] private List<AccessGroup> allowedGroups =
        new List<AccessGroup>();
    [SerializeField] private bool noAccess;
    [SerializeField] private bool oneWay;
    [SerializeField] private bool invertDirection;

    private static AccessGroup cachedPublicGroup;
    private static bool publicGroupLoaded;

    private GameObject forwardArrow;
    private GameObject reverseArrow;
    private Mesh arrowMesh;
    private Material arrowMaterial;
    private LineRenderer blockedCrossA;
    private LineRenderer blockedCrossB;
    private Vector3 lastIndicatorPosition;
    private Quaternion lastIndicatorRotation;
    private bool lastIndicatorNoAccess;
    private bool lastIndicatorOneWay;
    private bool lastIndicatorInvert;
    private int lastIndicatorLength = -1;
    private int cachedDoorLength = 1;
    private float cachedCellSize = 1f;
    private GridManager cachedGridManager;
    private BoxCollider rootCollider;
    private BuildController cachedBuildController;
    private float lastIndicatorFloorY = float.NaN;

    private static Material indicatorMaterial;

    public IReadOnlyList<AccessGroup> AllowedGroups => allowedGroups;

    public static void SetDoorSettingsWindowOpen(bool isOpen)
    {
        doorSettingsWindowOpen = isOpen;
    }
    public bool NoAccess => noAccess;
    public bool OneWay => oneWay;
    public bool InvertDirection => invertDirection;

    private void Awake()
    {
        rootCollider = GetComponent<BoxCollider>();
        EnsureDefaultAccessGroup();
    }

    private void Start()
    {
        PlacedBuilding placed = GetComponent<PlacedBuilding>();
        cachedDoorLength = placed != null ? Mathf.Max(1, placed.EdgeLength) : 1;
        cachedGridManager = FindAnyObjectByType<GridManager>();
        cachedBuildController = FindAnyObjectByType<BuildController>();
        if (cachedGridManager != null)
            cachedCellSize = Mathf.Max(0.01f, cachedGridManager.CellSize);
        CreateDirectionIndicator();
        RefreshDirectionIndicator();
        UpdateIndicatorVisibility();
        AccessRulesChanged?.Invoke();
    }

    private void LateUpdate()
    {
        UpdateIndicatorVisibility();
        float currentFloorY = GetIndicatorFloorY();
        if (transform.position != lastIndicatorPosition ||
            !Mathf.Approximately(currentFloorY, lastIndicatorFloorY) ||
            transform.rotation != lastIndicatorRotation ||
            noAccess != lastIndicatorNoAccess ||
            oneWay != lastIndicatorOneWay ||
            invertDirection != lastIndicatorInvert ||
            GetDoorLength() != lastIndicatorLength)
        {
            RefreshDirectionIndicator();
        }
    }

    private void OnDestroy()
    {
        if (forwardArrow != null) Destroy(forwardArrow);
        if (reverseArrow != null) Destroy(reverseArrow);
        if (blockedCrossA != null) Destroy(blockedCrossA.gameObject);
        if (blockedCrossB != null) Destroy(blockedCrossB.gameObject);
        if (arrowMesh != null) Destroy(arrowMesh);
        if (arrowMaterial != null) Destroy(arrowMaterial);
    }

    private void OnValidate()
    {
        if (allowedGroups == null)
            allowedGroups = new List<AccessGroup>();

        if (Application.isPlaying)
        {
            EnsureDefaultAccessGroup();
            AccessRulesChanged?.Invoke();
            RefreshDirectionIndicator();
        }
    }

    public void SetAllowedGroups(IReadOnlyList<AccessGroup> groups)
    {
        allowedGroups = new List<AccessGroup>();
        if (groups != null)
        {
            for (int i = 0; i < groups.Count; i++)
            {
                AccessGroup group = groups[i];
                if (group != null && !allowedGroups.Contains(group))
                    allowedGroups.Add(group);
            }
        }

        if (allowedGroups.Count == 0)
            AddDefaultPublicGroup();

        NotifyRulesChanged();
    }

    public void SetNoAccess(bool value)
    {
        if (noAccess == value)
            return;

        noAccess = value;
        NotifyRulesChanged();
    }

    public void SetOneWay(bool value)
    {
        if (oneWay == value)
            return;

        oneWay = value;
        NotifyRulesChanged();
    }

    public void SetDirectionInverted(bool value)
    {
        if (invertDirection == value)
            return;

        invertDirection = value;
        NotifyRulesChanged();
    }

    /// <summary>
    /// Restores all door settings. Empty group lists from older save files
    /// are migrated to Public access.
    /// </summary>
    public void RestoreSettings(
        IReadOnlyList<AccessGroup> groups,
        bool restoredNoAccess,
        bool restoredOneWay,
        bool restoredInvertDirection)
    {
        allowedGroups = new List<AccessGroup>();
        if (groups != null)
        {
            for (int i = 0; i < groups.Count; i++)
            {
                AccessGroup group = groups[i];
                if (group != null && !allowedGroups.Contains(group))
                    allowedGroups.Add(group);
            }
        }

        if (allowedGroups.Count == 0)
            AddDefaultPublicGroup();

        noAccess = restoredNoAccess;
        oneWay = restoredOneWay;
        invertDirection = restoredInvertDirection;
        NotifyRulesChanged();
    }

    /// <summary>
    /// Kept for compatibility with callers from older save data.
    /// </summary>
    public void RestoreAllowedGroups(IReadOnlyList<AccessGroup> groups)
    {
        RestoreSettings(groups, false, false, false);
    }

    public bool CanPass(PedestrianAccessProfile pedestrian)
    {
        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return !noAccess && HasGroupAccess(pedestrian);
        }
        finally
        {
            PerformanceMonitoringManager.RecordTrackedMethod(
                "DoorAccessController.CanPass", performanceTimingStart);
        }
    }

    /// <summary>
    /// Checks both membership and the actual crossing direction.
    /// The positive door forward axis is the default permitted direction.
    /// </summary>
    public bool CanPass(
        PedestrianAccessProfile pedestrian,
        Vector2Int fromCell,
        Vector2Int toCell)
    {
        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return !noAccess &&
                   HasGroupAccess(pedestrian) &&
                   (!oneWay || IsDirectionAllowed(fromCell, toCell));
        }
        finally
        {
            PerformanceMonitoringManager.RecordTrackedMethod(
                "DoorAccessController.CanPass", performanceTimingStart);
        }
    }

    /// <summary>
    /// Returns a concise reason when a pedestrian cannot cross this door.
    /// Intended for diagnostics; normal pathfinding uses the allocation-free
    /// boolean CanPass overload.
    /// </summary>
    public string GetPassageRejectionReason(
        PedestrianAccessProfile pedestrian,
        Vector2Int fromCell,
        Vector2Int toCell)
    {
        if (noAccess)
            return "No access is enabled.";

        if (!HasGroupAccess(pedestrian))
            return "Access group denied.";

        if (oneWay && !IsDirectionAllowed(fromCell, toCell))
            return "Wrong direction for this one-way door.";

        return null;
    }

    /// <summary>
    /// Checks only physical passage rules for security-area flood fills.
    /// Access-group membership is intentionally ignored.
    /// </summary>
    public bool CanPassDirection(Vector2Int fromCell, Vector2Int toCell)
    {
        return !noAccess && (!oneWay || IsDirectionAllowed(fromCell, toCell));
    }

    private bool IsDirectionAllowed(Vector2Int fromCell, Vector2Int toCell)
    {
        Vector2 difference = new Vector2(
            toCell.x - fromCell.x,
            toCell.y - fromCell.y);

        if (difference.sqrMagnitude < 0.001f)
            return false;

        Vector3 crossingVector = cachedGridManager != null
            ? cachedGridManager.GridToWorldCenter(toCell) -
              cachedGridManager.GridToWorldCenter(fromCell)
            : new Vector3(difference.x, 0f, difference.y);
        crossingVector.y = 0f;
        if (crossingVector.sqrMagnitude < 0.001f)
            return false;

        Vector3 crossingDirection = crossingVector.normalized;
        Vector3 permittedDirection = transform.forward;
        permittedDirection.y = 0f;
        if (permittedDirection.sqrMagnitude < 0.001f)
            return false;

        permittedDirection.Normalize();
        if (invertDirection)
            permittedDirection = -permittedDirection;

        return Vector3.Dot(crossingDirection, permittedDirection) > 0.5f;
    }

    private bool HasGroupAccess(PedestrianAccessProfile pedestrian)
    {
        if (allowedGroups == null || allowedGroups.Count == 0)
        {
            // Safety fallback for doors authored before the Public default.
            AccessGroup publicGroup = GetPublicGroup();
            if (publicGroup != null)
                return pedestrian == null || pedestrian.HasAccessGroup(publicGroup);

            return true;
        }

        if (pedestrian == null)
        {
            for (int i = 0; i < allowedGroups.Count; i++)
            {
                AccessGroup group = allowedGroups[i];
                if (group != null && group.IsPublic)
                    return true;
            }

            return false;
        }

        return pedestrian.HasAnyAccessGroup(allowedGroups);
    }

    private void EnsureDefaultAccessGroup()
    {
        if (allowedGroups == null)
            allowedGroups = new List<AccessGroup>();

        for (int i = allowedGroups.Count - 1; i >= 0; i--)
        {
            if (allowedGroups[i] == null)
                allowedGroups.RemoveAt(i);
        }

        if (allowedGroups.Count == 0)
            AddDefaultPublicGroup();
    }

    private void AddDefaultPublicGroup()
    {
        AccessGroup publicGroup = GetPublicGroup();
        if (publicGroup != null && !allowedGroups.Contains(publicGroup))
            allowedGroups.Add(publicGroup);
    }

    private static AccessGroup GetPublicGroup()
    {
        if (!publicGroupLoaded)
        {
            cachedPublicGroup = Resources.Load<AccessGroup>(
                "AccessGroups/Public");
            publicGroupLoaded = true;
        }

        return cachedPublicGroup;
    }

    private void NotifyRulesChanged()
    {
        AccessRulesChanged?.Invoke();
        RefreshDirectionIndicator();
    }

    private int GetDoorLength()
    {
        return cachedDoorLength;
    }

    private void CreateDirectionIndicator()
    {
        if (forwardArrow != null)
            return;

        CreateArrowAssets();
        forwardArrow = CreateArrowObject("DoorDirectionForward");
        reverseArrow = CreateArrowObject("DoorDirectionReverse");
        blockedCrossA = CreateLine("DoorBlockedCrossA");
        blockedCrossB = CreateLine("DoorBlockedCrossB");
    }

    private void CreateArrowAssets()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
            shader = Shader.Find("Unlit/Color");
        if (shader == null)
            return;

        arrowMaterial = new Material(shader)
        {
            name = "Runtime_DoorDirectionArrow_Material",
            enableInstancing = true
        };

        if (arrowMaterial.HasProperty("_BaseColor"))
            arrowMaterial.SetColor("_BaseColor", Color.white);
        else if (arrowMaterial.HasProperty("_Color"))
            arrowMaterial.SetColor("_Color", Color.white);
        if (arrowMaterial.HasProperty("_Cull"))
            arrowMaterial.SetFloat("_Cull", 0f);

        Vector3[] vertices =
        {
            Vector3.zero,
            new Vector3(-0.11f, 0f, -0.58f),
            new Vector3( 0.11f, 0f, -0.58f),
            new Vector3( 0.11f, 0f,  0.02f),
            new Vector3( 0.32f, 0f,  0.02f),
            new Vector3( 0f,    0f,  0.62f),
            new Vector3(-0.32f, 0f,  0.02f),
            new Vector3(-0.11f, 0f,  0.02f)
        };
        int[] triangles =
        {
            0, 2, 1, 0, 3, 2, 0, 4, 3, 0, 5, 4,
            0, 6, 5, 0, 7, 6, 0, 1, 7
        };

        arrowMesh = new Mesh { name = "DoorDirectionArrow" };
        arrowMesh.vertices = vertices;
        arrowMesh.triangles = triangles;
        arrowMesh.RecalculateNormals();
        arrowMesh.RecalculateBounds();
    }

    private GameObject CreateArrowObject(string objectName)
    {
        if (arrowMesh == null || arrowMaterial == null)
            return null;

        GameObject arrow = new GameObject(objectName);
        MeshFilter filter = arrow.AddComponent<MeshFilter>();
        filter.sharedMesh = arrowMesh;
        MeshRenderer renderer = arrow.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = arrowMaterial;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        return arrow;
    }

    private LineRenderer CreateLine(string objectName)
    {
        GameObject lineObject = new GameObject(objectName);
        lineObject.transform.SetParent(transform, false);

        LineRenderer line = lineObject.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.positionCount = 2;
        line.startWidth = 0.055f * cachedCellSize;
        line.endWidth = 0.055f * cachedCellSize;
        line.numCapVertices = 2;
        line.numCornerVertices = 2;
        line.sharedMaterial = GetIndicatorMaterial();
        Color indicatorColor = objectName.Contains("Blocked")
            ? new Color(1f, 0.25f, 0.2f, 1f)
            : new Color(0.2f, 0.95f, 0.45f, 1f);
        line.startColor = indicatorColor;
        line.endColor = indicatorColor;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        return line;
    }

    private static Material GetIndicatorMaterial()
    {
        if (indicatorMaterial != null)
            return indicatorMaterial;

        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
            shader = Shader.Find("Unlit/Color");

        if (shader != null)
            indicatorMaterial = new Material(shader);

        return indicatorMaterial;
    }

    private void RefreshDirectionIndicator()
    {
        if (forwardArrow == null)
            return;

        Vector3 forward = transform.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.001f)
            forward = Vector3.forward;
        forward.Normalize();

        if (invertDirection)
            forward = -forward;

        // Anchor the indicator to the actual bottom of the root collider.
        // Prefabs use different root origins, so transform.position alone can
        // place the arrow above the floor on some doors.
        float floorY = GetIndicatorFloorY();

        Vector3 center = transform.position;
        center.y = floorY + cachedCellSize * 0.035f;

        // Green indicates an accessible door; red indicates a locked door.
        Color arrowColor = noAccess
            ? new Color(1f, 0.18f, 0.14f, 1f)
            : new Color(0.2f, 0.95f, 0.35f, 1f);
        if (arrowMaterial != null)
        {
            if (arrowMaterial.HasProperty("_BaseColor"))
                arrowMaterial.SetColor("_BaseColor", arrowColor);
            else if (arrowMaterial.HasProperty("_Color"))
                arrowMaterial.SetColor("_Color", arrowColor);
        }

        // Use the same arrow shape for locked doors, but render it red instead
        // of replacing it with a cross.
        if (blockedCrossA != null) blockedCrossA.enabled = false;
        if (blockedCrossB != null) blockedCrossB.enabled = false;

        if (oneWay)
        {
            UpdateArrowObject(forwardArrow, center, forward);
            if (reverseArrow != null) reverseArrow.SetActive(false);
        }
        else
        {
            // Place each arrow on its own half so the opposing meshes form
            // one clear double-headed indicator instead of overlapping.
            float arrowOffset = cachedCellSize * 0.58f;
            UpdateArrowObject(
                forwardArrow, center + forward * arrowOffset, forward);
            UpdateArrowObject(
                reverseArrow, center - forward * arrowOffset, -forward);
        }

        lastIndicatorFloorY = floorY;
        lastIndicatorPosition = transform.position;
        lastIndicatorRotation = transform.rotation;
        lastIndicatorNoAccess = noAccess;
        lastIndicatorOneWay = oneWay;
        lastIndicatorInvert = invertDirection;
        lastIndicatorLength = GetDoorLength();
    }

    private static void SetLine(LineRenderer line, Vector3 start, Vector3 end)
    {
        if (line == null)
            return;

        line.positionCount = 2;
        line.SetPosition(0, start);
        line.SetPosition(1, end);
    }

    private void UpdateIndicatorVisibility()
    {
        bool shouldBeVisible = doorSettingsWindowOpen ||
            (cachedBuildController != null && cachedBuildController.IsBuilding);

        if (forwardArrow != null && forwardArrow.activeSelf != shouldBeVisible)
            forwardArrow.SetActive(shouldBeVisible);
        if (reverseArrow != null && reverseArrow.activeSelf != shouldBeVisible)
            reverseArrow.SetActive(shouldBeVisible && !oneWay);
    }

    private float GetIndicatorFloorY()
    {
        return rootCollider != null
            ? rootCollider.bounds.min.y
            : transform.position.y;
    }

    private void UpdateArrowObject(GameObject arrow, Vector3 position, Vector3 direction)
    {
        if (arrow == null)
            return;

        arrow.SetActive(true);
        arrow.transform.SetPositionAndRotation(
            position,
            Quaternion.LookRotation(direction, Vector3.up));
        arrow.transform.localScale = Vector3.one * cachedCellSize;
    }
}
