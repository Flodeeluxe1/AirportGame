using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public sealed class ZoneData
{
    [SerializeField] private string id;
    [SerializeField] private ZoneType type;
    [SerializeField] private Vector2Int origin;
    [SerializeField] private int width;
    [SerializeField] private int depth;
    [SerializeField] private List<Vector2Int> occupiedCells =
        new List<Vector2Int>();

    public string Id => id;
    public ZoneType Type => type;
    public Vector2Int Origin => origin;
    public int Width => width;
    public int Depth => depth;
    public int CellCount => occupiedCells != null && occupiedCells.Count > 0
        ? occupiedCells.Count
        : Mathf.Max(0, width) * Mathf.Max(0, depth);

    public ZoneData(
        string id,
        ZoneType type,
        Vector2Int origin,
        int width,
        int depth)
    {
        this.id = string.IsNullOrWhiteSpace(id)
            ? Guid.NewGuid().ToString("N")
            : id;
        this.type = type;
        this.origin = origin;
        this.width = Mathf.Max(1, width);
        this.depth = Mathf.Max(1, depth);
        occupiedCells = new List<Vector2Int>();
    }

    public ZoneData(
        string id,
        ZoneType type,
        IReadOnlyCollection<Vector2Int> cells)
    {
        this.id = string.IsNullOrWhiteSpace(id)
            ? Guid.NewGuid().ToString("N")
            : id;
        this.type = type;
        occupiedCells = cells != null
            ? new List<Vector2Int>(cells)
            : new List<Vector2Int>();

        RecalculateBounds();
    }

    public bool ContainsCell(Vector2Int cell)
    {
        if (occupiedCells == null || occupiedCells.Count == 0)
        {
            return cell.x >= origin.x &&
                   cell.x < origin.x + width &&
                   cell.y >= origin.y &&
                   cell.y < origin.y + depth;
        }

        for (int i = 0; i < occupiedCells.Count; i++)
        {
            if (occupiedCells[i] == cell)
                return true;
        }

        return false;
    }

    public void CopyOccupiedCellsTo(List<Vector2Int> results)
    {
        if (results == null)
            return;

        results.Clear();

        if (occupiedCells != null && occupiedCells.Count > 0)
        {
            results.AddRange(occupiedCells);
            return;
        }

        // Compatibility with zones saved before explicit cell footprints
        // were introduced: their rectangle remains their occupied area.
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < depth; y++)
                results.Add(origin + new Vector2Int(x, y));
        }
    }

    public bool HasValidFootprint
    {
        get
        {
            return !string.IsNullOrWhiteSpace(id) &&
                   type != ZoneType.None &&
                   width > 0 &&
                   depth > 0 &&
                   CellCount > 0;
        }
    }

    private void RecalculateBounds()
    {
        if (occupiedCells == null || occupiedCells.Count == 0)
        {
            origin = Vector2Int.zero;
            width = 0;
            depth = 0;
            return;
        }

        int minX = occupiedCells[0].x;
        int minY = occupiedCells[0].y;
        int maxX = minX;
        int maxY = minY;

        for (int i = 1; i < occupiedCells.Count; i++)
        {
            Vector2Int cell = occupiedCells[i];
            minX = Mathf.Min(minX, cell.x);
            minY = Mathf.Min(minY, cell.y);
            maxX = Mathf.Max(maxX, cell.x);
            maxY = Mathf.Max(maxY, cell.y);
        }

        origin = new Vector2Int(minX, minY);
        width = maxX - minX + 1;
        depth = maxY - minY + 1;
    }
}
