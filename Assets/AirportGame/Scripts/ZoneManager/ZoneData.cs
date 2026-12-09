using System;
using UnityEngine;

[Serializable]
public sealed class ZoneData
{
    [SerializeField] private string id;
    [SerializeField] private ZoneType type;
    [SerializeField] private Vector2Int origin;
    [SerializeField] private int width;
    [SerializeField] private int depth;

    public string Id => id;
    public ZoneType Type => type;
    public Vector2Int Origin => origin;
    public int Width => width;
    public int Depth => depth;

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
    }

    public bool ContainsCell(Vector2Int cell)
    {
        return cell.x >= origin.x &&
               cell.x < origin.x + width &&
               cell.y >= origin.y &&
               cell.y < origin.y + depth;
    }

    public bool HasValidFootprint
    {
        get
        {
            return !string.IsNullOrWhiteSpace(id) &&
                   type != ZoneType.None &&
                   width > 0 &&
                   depth > 0;
        }
    }
}
