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

        Vector2Int mergedOrigin = origin;
        int mergedWidth = width;
        int mergedDepth = depth;
        string retainedId = null;
        bool mergedExistingZone;

        // Repeat because expanding the new footprint may make it touch
        // another zone that could not be merged before the expansion.
        do
        {
            mergedExistingZone = false;

            for (int i = 0; i < zones.Count; i++)
            {
                ZoneData existing = zones[i];
                if (existing == null ||
                    existing.Type != type ||
                    (retainedId != null &&
                     string.Equals(
                         existing.Id,
                         retainedId,
                         StringComparison.Ordinal)))
                {
                    continue;
                }

                if (!TryGetRectangularUnion(
                    mergedOrigin,
                    mergedWidth,
                    mergedDepth,
                    existing.Origin,
                    existing.Width,
                    existing.Depth,
                    out Vector2Int unionOrigin,
                    out int unionWidth,
                    out int unionDepth))
                {
                    continue;
                }

                mergedOrigin = unionOrigin;
                mergedWidth = unionWidth;
                mergedDepth = unionDepth;

                if (retainedId == null)
                {
                    retainedId = existing.Id;
                    zones[i] = new ZoneData(
                        retainedId,
                        type,
                        mergedOrigin,
                        mergedWidth,
                        mergedDepth);
                }
                else
                {
                    zones.RemoveAt(i);
                    i--;

                    int retainedIndex = FindZoneIndex(retainedId);
                    if (retainedIndex < 0)
                        return false;

                    zones[retainedIndex] = new ZoneData(
                        retainedId,
                        type,
                        mergedOrigin,
                        mergedWidth,
                        mergedDepth);
                }

                mergedExistingZone = true;
            }
        }
        while (mergedExistingZone);

        if (retainedId != null)
        {
            int retainedIndex = FindZoneIndex(retainedId);
            if (retainedIndex >= 0)
            {
                createdZone = zones[retainedIndex];
                ZonesChanged?.Invoke();
                return true;
            }
        }

        string id;
        do
        {
            id = Guid.NewGuid().ToString("N");
        }
        while (ContainsZoneId(id));

        createdZone = new ZoneData(
            id,
            type,
            mergedOrigin,
            mergedWidth,
            mergedDepth);
        zones.Add(createdZone);
        ZonesChanged?.Invoke();
        return true;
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

    private static bool TryGetRectangularUnion(
        Vector2Int firstOrigin,
        int firstWidth,
        int firstDepth,
        Vector2Int secondOrigin,
        int secondWidth,
        int secondDepth,
        out Vector2Int unionOrigin,
        out int unionWidth,
        out int unionDepth)
    {
        int minX = Mathf.Min(firstOrigin.x, secondOrigin.x);
        int minY = Mathf.Min(firstOrigin.y, secondOrigin.y);
        int maxX = Mathf.Max(
            firstOrigin.x + firstWidth,
            secondOrigin.x + secondWidth);
        int maxY = Mathf.Max(
            firstOrigin.y + firstDepth,
            secondOrigin.y + secondDepth);

        unionOrigin = new Vector2Int(minX, minY);
        unionWidth = maxX - minX;
        unionDepth = maxY - minY;

        long firstArea = (long)firstWidth * firstDepth;
        long secondArea = (long)secondWidth * secondDepth;

        int overlapWidth = Mathf.Max(
            0,
            Mathf.Min(firstOrigin.x + firstWidth,
                secondOrigin.x + secondWidth) -
            Mathf.Max(firstOrigin.x, secondOrigin.x));
        int overlapDepth = Mathf.Max(
            0,
            Mathf.Min(firstOrigin.y + firstDepth,
                secondOrigin.y + secondDepth) -
            Mathf.Max(firstOrigin.y, secondOrigin.y));

        long overlapArea = (long)overlapWidth * overlapDepth;
        long unionArea = firstArea + secondArea - overlapArea;
        long boundingArea = (long)unionWidth * unionDepth;

        // Only merge when the combined cells form a true rectangle.
        // This avoids silently filling gaps in L-shaped or corner-touching areas.
        return unionArea == boundingArea;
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