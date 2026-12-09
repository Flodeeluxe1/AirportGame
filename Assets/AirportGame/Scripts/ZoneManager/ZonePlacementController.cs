using System.Collections.Generic;
using UnityEngine;

public sealed class ZonePlacementController : MonoBehaviour
{
    [Header("Visuals")]
    [SerializeField] private float lineWidth = 0.045f;
    [SerializeField] private float heightOffset = 0.08f;
    [SerializeField] private Color securityZoneColor =
        new Color(0.1f, 0.75f, 1f, 0.95f);
    [SerializeField] private Color validPreviewColor =
        new Color(0.2f, 1f, 0.35f, 1f);
    [SerializeField] private Color invalidPreviewColor =
        new Color(1f, 0.2f, 0.2f, 1f);

    private ZoneManager zoneManager;
    private GridManager gridManager;
    private Material lineMaterial;
    private LineRenderer previewLine;

    private readonly Dictionary<string, LineRenderer> zoneVisuals =
        new Dictionary<string, LineRenderer>();

    private ZoneType placementType;
    private Vector2Int startCell;
    private Vector2Int currentCell;
    private bool isActive;
    private bool isDragging;
    private bool hasCurrentCell;
    private bool currentFootprintValid;

    public bool IsActive => isActive;

    public void Initialize(ZoneManager manager, GridManager grid)
    {
        if (zoneManager != null)
            zoneManager.ZonesChanged -= RefreshZoneVisuals;

        zoneManager = manager;
        gridManager = grid;

        if (zoneManager != null)
            zoneManager.ZonesChanged += RefreshZoneVisuals;

        EnsureLineMaterial();
        RefreshZoneVisuals();
    }

    private void OnDestroy()
    {
        if (zoneManager != null)
            zoneManager.ZonesChanged -= RefreshZoneVisuals;

        foreach (LineRenderer visual in zoneVisuals.Values)
        {
            if (visual != null)
                Destroy(visual.gameObject);
        }

        zoneVisuals.Clear();

        if (previewLine != null)
            Destroy(previewLine.gameObject);

        if (lineMaterial != null)
            Destroy(lineMaterial);
    }

    public bool BeginPlacement(ZoneType type)
    {
        if (zoneManager == null || gridManager == null ||
            type == ZoneType.None)
        {
            return false;
        }

        EnsureLineMaterial();
        EnsurePreviewLine();

        if (previewLine == null)
            return false;

        placementType = type;
        isActive = true;
        isDragging = false;
        hasCurrentCell = false;
        currentFootprintValid = false;
        previewLine.enabled = false;
        return true;
    }

    public void UpdatePlacement(Vector3 hitPoint)
    {
        if (!isActive || gridManager == null)
            return;

        currentCell = gridManager.WorldToGrid(hitPoint);
        hasCurrentCell = true;

        if (!isDragging)
        {
            currentFootprintValid =
                gridManager.IsInsideGrid(currentCell);
            UpdatePreviewLine(
                currentCell,
                currentCell,
                currentFootprintValid);
            return;
        }

        UpdatePreviewLine(startCell, currentCell, IsCurrentAreaValid());
    }

    public void BeginArea()
    {
        if (!isActive || !hasCurrentCell ||
            !gridManager.IsInsideGrid(currentCell))
            return;

        startCell = currentCell;
        isDragging = true;
        currentFootprintValid = true;
        UpdatePreviewLine(startCell, currentCell, true);
    }

    public bool EndArea()
    {
        if (!isActive || !isDragging)
            return false;

        isDragging = false;

        GetArea(startCell, currentCell,
            out Vector2Int origin, out int width, out int depth);

        bool created = IsCurrentAreaValid() &&
            zoneManager.TryCreateZone(
                placementType,
                origin,
                width,
                depth,
                out _);

        currentFootprintValid = gridManager.IsInsideGrid(currentCell);
        UpdatePreviewLine(currentCell, currentCell, currentFootprintValid);
        return created;
    }

    public void ClearPointerPosition()
    {
        hasCurrentCell = false;

        if (!isDragging)
        {
            if (previewLine != null)
                previewLine.enabled = false;
            return;
        }

        currentCell = new Vector2Int(-1, -1);
        UpdatePreviewLine(startCell, currentCell, false);
    }

    public void Cancel()
    {
        isActive = false;
        isDragging = false;
        hasCurrentCell = false;
        placementType = ZoneType.None;

        if (previewLine != null)
            previewLine.enabled = false;
    }

    private bool IsCurrentAreaValid()
    {
        if (zoneManager == null || gridManager == null)
            return false;

        GetArea(startCell, currentCell,
            out Vector2Int origin, out int width, out int depth);

        return zoneManager.IsFootprintValid(origin, width, depth);
    }

    private void GetArea(
        Vector2Int first,
        Vector2Int second,
        out Vector2Int origin,
        out int width,
        out int depth)
    {
        int minX = Mathf.Min(first.x, second.x);
        int maxX = Mathf.Max(first.x, second.x);
        int minZ = Mathf.Min(first.y, second.y);
        int maxZ = Mathf.Max(first.y, second.y);

        origin = new Vector2Int(minX, minZ);
        width = maxX - minX + 1;
        depth = maxZ - minZ + 1;
    }

    private void EnsureLineMaterial()
    {
        if (lineMaterial != null)
            return;

        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
            shader = Shader.Find("Unlit/Color");

        if (shader == null)
        {
            Debug.LogWarning(
                "ZonePlacementController: No supported unlit shader was found.",
                this);
            return;
        }

        lineMaterial = new Material(shader)
        {
            name = "Airport Zone Line Material"
        };
    }

    private void EnsurePreviewLine()
    {
        if (previewLine != null || lineMaterial == null)
            return;

        GameObject previewObject = new GameObject("ZonePlacementPreview");
        previewObject.transform.SetParent(transform, false);

        previewLine = previewObject.AddComponent<LineRenderer>();
        ConfigureLine(previewLine);
        previewLine.enabled = false;
    }

    private LineRenderer CreateZoneVisual(string id)
    {
        GameObject visualObject = new GameObject("ZoneVisual_" + id);
        visualObject.transform.SetParent(transform, false);

        LineRenderer line = visualObject.AddComponent<LineRenderer>();
        ConfigureLine(line);
        line.startColor = securityZoneColor;
        line.endColor = securityZoneColor;
        return line;
    }

    private void ConfigureLine(LineRenderer line)
    {
        line.useWorldSpace = true;
        line.loop = false;
        line.positionCount = 5;
        line.startWidth = lineWidth;
        line.endWidth = lineWidth;
        line.numCapVertices = 2;
        line.numCornerVertices = 2;
        line.sharedMaterial = lineMaterial;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
    }

    private void UpdatePreviewLine(
        Vector2Int first,
        Vector2Int second,
        bool valid)
    {
        if (previewLine == null)
            return;

        UpdateRectangleLine(previewLine, first, second);
        Color color = valid ? validPreviewColor : invalidPreviewColor;
        previewLine.startColor = color;
        previewLine.endColor = color;
        previewLine.enabled = true;
    }

    private void UpdateRectangleLine(
        LineRenderer line,
        Vector2Int first,
        Vector2Int second)
    {
        GetArea(first, second,
            out Vector2Int origin, out int width, out int depth);

        Vector3 bottomLeft = gridManager.GridToWorld(origin);
        Vector3 bottomRight = gridManager.GridToWorld(
            origin + new Vector2Int(width, 0));
        Vector3 topRight = gridManager.GridToWorld(
            origin + new Vector2Int(width, depth));
        Vector3 topLeft = gridManager.GridToWorld(
            origin + new Vector2Int(0, depth));

        float y = gridManager.transform.position.y + heightOffset;
        bottomLeft.y = y;
        bottomRight.y = y;
        topRight.y = y;
        topLeft.y = y;

        line.SetPosition(0, bottomLeft);
        line.SetPosition(1, bottomRight);
        line.SetPosition(2, topRight);
        line.SetPosition(3, topLeft);
        line.SetPosition(4, bottomLeft);
    }

    private void RefreshZoneVisuals()
    {
        if (zoneManager == null || gridManager == null)
            return;

        EnsureLineMaterial();
        if (lineMaterial == null)
            return;

        HashSet<string> activeIds = new HashSet<string>();
        IReadOnlyList<ZoneData> zones = zoneManager.Zones;

        for (int i = 0; i < zones.Count; i++)
        {
            ZoneData zone = zones[i];
            if (zone == null)
                continue;

            activeIds.Add(zone.Id);

            if (!zoneVisuals.TryGetValue(zone.Id, out LineRenderer line) ||
                line == null)
            {
                line = CreateZoneVisual(zone.Id);
                zoneVisuals[zone.Id] = line;
            }

            UpdateRectangleLine(
                line,
                zone.Origin,
                zone.Origin + new Vector2Int(
                    zone.Width - 1,
                    zone.Depth - 1));
        }

        List<string> removedIds = null;
        foreach (KeyValuePair<string, LineRenderer> pair in zoneVisuals)
        {
            if (activeIds.Contains(pair.Key))
                continue;

            if (removedIds == null)
                removedIds = new List<string>();

            removedIds.Add(pair.Key);

            if (pair.Value != null)
                Destroy(pair.Value.gameObject);
        }

        if (removedIds == null)
            return;

        for (int i = 0; i < removedIds.Count; i++)
            zoneVisuals.Remove(removedIds[i]);
    }
}
