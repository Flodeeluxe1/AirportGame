using System;
using System.Collections.Generic;
using UnityEngine;

public sealed class ZoneManager : MonoBehaviour
{
    public static ZoneManager Instance { get; private set; }

    public event Action ZonesChanged;

    [Header("References")]
    [SerializeField] private GridManager gridManager;

    [Header("Zones")]
    [SerializeField] private List<ZoneData> zones = new List<ZoneData>();

    public GridManager Grid => gridManager;
    public IReadOnlyList<ZoneData> Zones => zones;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogError(
                "ZoneManager: More than one ZoneManager exists in the scene.",
                this);
            return;
        }

        Instance = this;
        ResolveGridManager();
        RemoveInvalidOrDuplicateZones();
    }

    private void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
    }

    public bool TryCreateZone(
        ZoneType type,
        Vector2Int origin,
        int width,
        int depth,
        out ZoneData createdZone)
    {
        createdZone = null;

        if (type == ZoneType.None ||
            !IsFootprintValid(origin, width, depth))
        {
            return false;
        }

        HashSet<Vector2Int> mergedCells = new HashSet<Vector2Int>();
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < depth; y++)
                mergedCells.Add(origin + new Vector2Int(x, y));
        }

        string retainedId = null;
        List<Vector2Int> existingCells = new List<Vector2Int>();
        bool mergedExistingZone;

        // Expand through every same-type zone connected by an edge or overlap.
        // Repeating the scan catches zones reached through an earlier merge.
        do
        {
            mergedExistingZone = false;

            for (int i = zones.Count - 1; i >= 0; i--)
            {
                ZoneData existing = zones[i];
                if (existing == null || existing.Type != type)
                    continue;

                existing.CopyOccupiedCellsTo(existingCells);
                if (!TouchesOrOverlaps(mergedCells, existingCells))
                    continue;

                if (retainedId == null)
                    retainedId = existing.Id;

                for (int cellIndex = 0;
                     cellIndex < existingCells.Count;
                     cellIndex++)
                {
                    mergedCells.Add(existingCells[cellIndex]);
                }

                zones.RemoveAt(i);
                mergedExistingZone = true;
            }
        }
        while (mergedExistingZone);

        createdZone = new ZoneData(retainedId, type, mergedCells);
        zones.Add(createdZone);
        ZonesChanged?.Invoke();
        return true;
    }

    private static bool TouchesOrOverlaps(
        HashSet<Vector2Int> existingFootprint,
        List<Vector2Int> candidateCells)
    {
        for (int i = 0; i < candidateCells.Count; i++)
        {
            Vector2Int cell = candidateCells[i];

            if (existingFootprint.Contains(cell) ||
                existingFootprint.Contains(cell + Vector2Int.left) ||
                existingFootprint.Contains(cell + Vector2Int.right) ||
                existingFootprint.Contains(cell + Vector2Int.up) ||
                existingFootprint.Contains(cell + Vector2Int.down))
            {
                return true;
            }
        }

        return false;
    }

    public bool TryUpdateZone(
        string id,
        Vector2Int origin,
        int width,
        int depth)
    {
        if (string.IsNullOrWhiteSpace(id) ||
            !IsFootprintValid(origin, width, depth))
        {
            return false;
        }

        for (int i = 0; i < zones.Count; i++)
        {
            ZoneData existing = zones[i];
            if (existing == null ||
                !string.Equals(existing.Id, id, StringComparison.Ordinal))
            {
                continue;
            }

            zones[i] = new ZoneData(
                existing.Id,
                existing.Type,
                origin,
                width,
                depth);

            ZonesChanged?.Invoke();
            return true;
        }

        return false;
    }

    public bool RemoveZone(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;

        for (int i = zones.Count - 1; i >= 0; i--)
        {
            if (zones[i] != null &&
                string.Equals(zones[i].Id, id, StringComparison.Ordinal))
            {
                zones.RemoveAt(i);
                ZonesChanged?.Invoke();
                return true;
            }
        }

        return false;
    }

    public bool TryGetZone(string id, out ZoneData zone)
    {
        zone = null;

        if (string.IsNullOrWhiteSpace(id))
            return false;

        for (int i = 0; i < zones.Count; i++)
        {
            ZoneData candidate = zones[i];
            if (candidate == null ||
                !string.Equals(candidate.Id, id, StringComparison.Ordinal))
            {
                continue;
            }

            zone = candidate;
            return true;
        }

        return false;
    }

    public void GetZonesContainingCell(
        Vector2Int cell,
        List<ZoneData> results,
        ZoneType? requiredType = null)
    {
        if (results == null)
            return;

        results.Clear();

        for (int i = 0; i < zones.Count; i++)
        {
            ZoneData zone = zones[i];
            if (zone == null ||
                (requiredType.HasValue && zone.Type != requiredType.Value) ||
                !zone.ContainsCell(cell))
            {
                continue;
            }

            results.Add(zone);
        }
    }

    public void ClearAllZones()
    {
        if (zones.Count == 0)
            return;

        zones.Clear();
        ZonesChanged?.Invoke();
    }

    public bool TryRestoreZone(
        string id,
        ZoneType type,
        IReadOnlyCollection<Vector2Int> cells)
    {
        if (string.IsNullOrWhiteSpace(id) ||
            type == ZoneType.None ||
            cells == null ||
            cells.Count == 0 ||
            ContainsZoneId(id))
        {
            return false;
        }

        HashSet<Vector2Int> uniqueCells = new HashSet<Vector2Int>();
        foreach (Vector2Int cell in cells)
        {
            if (!IsFootprintValid(cell, 1, 1) ||
                !uniqueCells.Add(cell))
            {
                return false;
            }
        }

        zones.Add(new ZoneData(id, type, uniqueCells));
        return true;
    }

    public void NotifyZonesRestored()
    {
        ZonesChanged?.Invoke();
    }

    public bool IsFootprintValid(
        Vector2Int origin,
        int width,
        int depth)
    {
        ResolveGridManager();

        if (gridManager == null ||
            width <= 0 ||
            depth <= 0 ||
            origin.x < 0 ||
            origin.y < 0)
        {
            return false;
        }

        return origin.x + width <= gridManager.Width &&
               origin.y + depth <= gridManager.Height;
    }

    private int FindZoneIndex(string id)
    {
        for (int i = 0; i < zones.Count; i++)
        {
            if (zones[i] != null &&
                string.Equals(zones[i].Id, id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private bool ContainsZoneId(string id)
    {
        for (int i = 0; i < zones.Count; i++)
        {
            if (zones[i] != null &&
                string.Equals(zones[i].Id, id, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private void RemoveInvalidOrDuplicateZones()
    {
        if (zones == null)
            zones = new List<ZoneData>();

        ResolveGridManager();
        if (gridManager == null)
        {
            Debug.LogWarning(
                "ZoneManager: GridManager was not found. Existing zone data " +
                "will be retained until the grid reference is available.",
                this);
            return;
        }

        HashSet<string> seenIds = new HashSet<string>();

        for (int i = zones.Count - 1; i >= 0; i--)
        {
            ZoneData zone = zones[i];
            if (zone == null ||
                !zone.HasValidFootprint ||
                !IsFootprintValid(zone.Origin, zone.Width, zone.Depth) ||
                !seenIds.Add(zone.Id))
            {
                zones.RemoveAt(i);
            }
        }
    }

    private void ResolveGridManager()
    {
        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();
    }
}