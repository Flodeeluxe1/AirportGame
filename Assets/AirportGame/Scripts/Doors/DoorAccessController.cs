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

    [SerializeField] private List<AccessGroup> allowedGroups =
        new List<AccessGroup>();
    [SerializeField] private bool noAccess;
    [SerializeField] private bool oneWay;
    [SerializeField] private bool invertDirection;

    private static AccessGroup cachedPublicGroup;
    private static bool publicGroupLoaded;

    private LineRenderer forwardArrow;
    private LineRenderer reverseArrow;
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

    private static Material indicatorMaterial;

    public IReadOnlyList<AccessGroup> AllowedGroups => allowedGroups;
    public bool NoAccess => noAccess;
    public bool OneWay => oneWay;
    public bool InvertDirection => invertDirection;

    private void Awake()
    {
        EnsureDefaultAccessGroup();
    }

    private void Start()
    {
        PlacedBuilding placed = GetComponent<PlacedBuilding>();
        cachedDoorLength = placed != null ? Mathf.Max(1, placed.EdgeLength) : 1;
        cachedGridManager = FindAnyObjectByType<GridManager>();
        if (cachedGridManager != null)
            cachedCellSize = Mathf.Max(0.01f, cachedGridManager.CellSize);
        CreateDirectionIndicator();
        RefreshDirectionIndicator();
        AccessRulesChanged?.Invoke();
    }

    private void LateUpdate()
    {
        if (transform.position != lastIndicatorPosition ||
            transform.rotation != lastIndicatorRotation ||
            noAccess != lastIndicatorNoAccess ||
            oneWay != lastIndicatorOneWay ||
            invertDirection != lastIndicatorInvert ||
            GetDoorLength() != lastIndicatorLength)
        {
            RefreshDirectionIndicator();
        }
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

        forwardArrow = CreateLine("DoorDirectionForward");
        reverseArrow = CreateLine("DoorDirectionReverse");
        blockedCrossA = CreateLine("DoorBlockedCrossA");
        blockedCrossB = CreateLine("DoorBlockedCrossB");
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

        Vector3 center = transform.position;
        center.y += 0.045f;

        float length = Mathf.Max(
            cachedCellSize * 0.55f,
            GetDoorLength() * cachedCellSize * 0.55f);
        Vector3 start = center - forward * (length * 0.5f);
        Vector3 end = center + forward * (length * 0.5f);
        Vector3 side = Vector3.Cross(Vector3.up, forward).normalized;
        float headLength = Mathf.Min(cachedCellSize * 0.22f, length * 0.3f);

        if (noAccess)
        {
            float crossSize = cachedCellSize * 0.22f;
            SetLine(blockedCrossA, center - side * crossSize - forward * crossSize,
                center + side * crossSize + forward * crossSize);
            SetLine(blockedCrossB, center - side * crossSize + forward * crossSize,
                center + side * crossSize - forward * crossSize);
            forwardArrow.enabled = false;
            reverseArrow.enabled = false;
            blockedCrossA.enabled = true;
            blockedCrossB.enabled = true;
        }
        else
        {
            blockedCrossA.enabled = false;
            blockedCrossB.enabled = false;
            forwardArrow.enabled = true;
            SetArrowHead(forwardArrow, start, end, forward, side, headLength);

            if (oneWay)
            {
                reverseArrow.enabled = false;
            }
            else
            {
                Vector3 reverseStart = end;
                Vector3 reverseEnd = start;
                reverseArrow.enabled = true;
                SetArrowHead(reverseArrow, reverseStart, reverseEnd, -forward, side, headLength);
            }
        }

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

    private static void SetArrowHead(
        LineRenderer line,
        Vector3 start,
        Vector3 tip,
        Vector3 direction,
        Vector3 side,
        float headLength)
    {
        // A single polyline draws the shaft and both arrowhead strokes.
        line.positionCount = 5;
        line.SetPosition(0, start);
        line.SetPosition(1, tip);
        line.SetPosition(2, tip - direction * headLength + side * headLength * 0.65f);
        line.SetPosition(3, tip);
        line.SetPosition(4, tip - direction * headLength - side * headLength * 0.65f);
    }
}
