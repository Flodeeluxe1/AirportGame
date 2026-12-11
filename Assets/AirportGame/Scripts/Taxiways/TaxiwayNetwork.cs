
using System.Collections.Generic;
using UnityEngine;

public struct TaxiwayPathCellData
{
    public int Width;
    public bool IsRunway;
    public bool IsCenterline;
    public bool North;
    public bool East;
    public bool South;
    public bool West;
}

public class TaxiwayNetwork : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    private class TaxiwayCell
    {
        public Vector2Int Position;
        public BuildableDefinition Definition;

        public bool ConnectNorth;
        public bool ConnectEast;
        public bool ConnectSouth;
        public bool ConnectWest;

        public TaxiwayCell(
            Vector2Int position,
            BuildableDefinition definition)
        {
            Position = position;
            Definition = definition;
        }
    }

    private class RunwayCell
    {
        public BuildableDefinition Definition;
        public RunwayNetworkRegistration Owner;

        public RunwayCell(
            BuildableDefinition definition,
            RunwayNetworkRegistration owner)
        {
            Definition = definition;
            Owner = owner;
        }
    }

    private readonly Dictionary<Vector2Int, TaxiwayCell> taxiwayCells =
        new Dictionary<Vector2Int, TaxiwayCell>();

    private readonly HashSet<Vector2Int> centerlineCells =
        new HashSet<Vector2Int>();

    private readonly Dictionary<Vector2Int, RunwayCell> runwayCells =
    new Dictionary<Vector2Int, RunwayCell>();

    private readonly HashSet<Vector2Int> runwayCenterlineCells =
        new HashSet<Vector2Int>();

    private int topologyVersion;
    private int cachedPathfindingTopologyVersion = -1;
    private readonly Dictionary<Vector2Int, TaxiwayPathCellData> pathfindingCellCache =
        new Dictionary<Vector2Int, TaxiwayPathCellData>();
    private readonly Dictionary<AccessPointCacheKey, IReadOnlyList<Vector2Int>> accessPointCache =
        new Dictionary<AccessPointCacheKey, IReadOnlyList<Vector2Int>>();
    private int cachedConnectivityTopologyVersion = -1;
    private readonly Dictionary<int, Dictionary<Vector2Int, int>> connectivityComponentCaches =
        new Dictionary<int, Dictionary<Vector2Int, int>>();

    private struct AccessPointCacheKey
    {
        public Vector2Int Center;
        public int Radius;
        public int MinimumWidth;
        public AccessPointCacheKey(Vector2Int center, int radius, int minimumWidth)
        { Center = center; Radius = radius; MinimumWidth = minimumWidth; }
        public override bool Equals(object obj)
        {
            if (!(obj is AccessPointCacheKey other)) return false;
            return Center == other.Center && Radius == other.Radius && MinimumWidth == other.MinimumWidth;
        }
        public override int GetHashCode()
        {
            unchecked { int hash = Center.GetHashCode(); hash = (hash * 397) ^ Radius; return (hash * 397) ^ MinimumWidth; }
        }
    }

    public int TopologyVersion => topologyVersion;

    public IReadOnlyCollection<Vector2Int> TaxiwayCenterlineCells =>
        centerlineCells;

    private static readonly Vector2Int North =
        new Vector2Int(0, 1);

    private static readonly Vector2Int East =
        new Vector2Int(1, 0);

    private static readonly Vector2Int South =
        new Vector2Int(0, -1);

    private static readonly Vector2Int West =
        new Vector2Int(-1, 0);

    public bool TryGetPathfindingCellData(
        Vector2Int position,
        out TaxiwayPathCellData data)
    {
        EnsurePathfindingCellCache();
        return pathfindingCellCache.TryGetValue(position, out data);
    }

    /// <summary>
    /// Quickly determines whether two cells belong to the same connected
    /// taxiway/runway region for the requested aircraft width.
    /// Component maps are shared and rebuilt only when the network topology changes.
    /// </summary>
    public bool ArePathfindingCellsConnected(
        Vector2Int start,
        Vector2Int target,
        int minimumTaxiwayWidth = 1)
    {
        minimumTaxiwayWidth = Mathf.Max(1, minimumTaxiwayWidth);
        EnsurePathfindingCellCache();

        if (cachedConnectivityTopologyVersion != topologyVersion)
        {
            connectivityComponentCaches.Clear();
            cachedConnectivityTopologyVersion = topologyVersion;
        }

        if (!connectivityComponentCaches.TryGetValue(
                minimumTaxiwayWidth,
                out Dictionary<Vector2Int, int> components))
        {
            components = BuildConnectivityComponents(minimumTaxiwayWidth);
            connectivityComponentCaches[minimumTaxiwayWidth] = components;
        }

        return components.TryGetValue(start, out int startComponent) &&
               components.TryGetValue(target, out int targetComponent) &&
               startComponent == targetComponent;
    }

    private Dictionary<Vector2Int, int> BuildConnectivityComponents(
        int minimumTaxiwayWidth)
    {
        Dictionary<Vector2Int, int> components =
            new Dictionary<Vector2Int, int>(pathfindingCellCache.Count);
        Queue<Vector2Int> queue = new Queue<Vector2Int>();
        int nextComponentId = 0;

        foreach (KeyValuePair<Vector2Int, TaxiwayPathCellData> entry in pathfindingCellCache)
        {
            Vector2Int start = entry.Key;
            if (components.ContainsKey(start) ||
                !IsUsablePathfindingCell(entry.Value, minimumTaxiwayWidth))
                continue;

            int componentId = nextComponentId++;
            components[start] = componentId;
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                Vector2Int current = queue.Dequeue();
                TaxiwayPathCellData currentData = pathfindingCellCache[current];

                if (currentData.North)
                    AddConnectedCell(current + North, componentId, minimumTaxiwayWidth, components, queue);
                if (currentData.East)
                    AddConnectedCell(current + East, componentId, minimumTaxiwayWidth, components, queue);
                if (currentData.South)
                    AddConnectedCell(current + South, componentId, minimumTaxiwayWidth, components, queue);
                if (currentData.West)
                    AddConnectedCell(current + West, componentId, minimumTaxiwayWidth, components, queue);
            }
        }

        return components;
    }

    private void AddConnectedCell(
        Vector2Int position,
        int componentId,
        int minimumTaxiwayWidth,
        Dictionary<Vector2Int, int> components,
        Queue<Vector2Int> queue)
    {
        if (components.ContainsKey(position) ||
            !pathfindingCellCache.TryGetValue(position, out TaxiwayPathCellData data) ||
            !IsUsablePathfindingCell(data, minimumTaxiwayWidth))
            return;

        components[position] = componentId;
        queue.Enqueue(position);
    }

    private bool IsUsablePathfindingCell(
        TaxiwayPathCellData data,
        int minimumTaxiwayWidth)
    {
        return data.IsRunway || data.Width >= minimumTaxiwayWidth;
    }

    private void EnsurePathfindingCellCache()
    {
        if (cachedPathfindingTopologyVersion == topologyVersion)
            return;

        pathfindingCellCache.Clear();
        accessPointCache.Clear();

        foreach (KeyValuePair<Vector2Int, TaxiwayCell> entry in taxiwayCells)
        {
            Vector2Int position = entry.Key;
            TaxiwayCell cell = entry.Value;

            pathfindingCellCache[position] = new TaxiwayPathCellData
            {
                Width = cell.Definition != null
                    ? Mathf.Max(1, cell.Definition.width)
                    : 1,
                IsRunway = false,
                IsCenterline = centerlineCells.Contains(position),
                North = IsGroundMovementCell(position + North),
                East = IsGroundMovementCell(position + East),
                South = IsGroundMovementCell(position + South),
                West = IsGroundMovementCell(position + West)
            };
        }

        foreach (KeyValuePair<Vector2Int, RunwayCell> entry in runwayCells)
        {
            Vector2Int position = entry.Key;

            pathfindingCellCache[position] = new TaxiwayPathCellData
            {
                Width = int.MaxValue,
                IsRunway = true,
                IsCenterline = runwayCenterlineCells.Contains(position),
                North = IsGroundMovementCell(position + North),
                East = IsGroundMovementCell(position + East),
                South = IsGroundMovementCell(position + South),
                West = IsGroundMovementCell(position + West)
            };
        }

        cachedPathfindingTopologyVersion = topologyVersion;
    }

    /// <summary>Returns cached nearby taxiway centerline access cells for a destination footprint.</summary>
    public IReadOnlyList<Vector2Int> GetNearbyCenterlineTaxiwayCells(
        Vector2Int center, int radius, int minimumTaxiwayWidth)
    {
        radius = Mathf.Max(0, radius);
        minimumTaxiwayWidth = Mathf.Max(1, minimumTaxiwayWidth);
        EnsurePathfindingCellCache();
        AccessPointCacheKey key = new AccessPointCacheKey(center, radius, minimumTaxiwayWidth);
        if (accessPointCache.TryGetValue(key, out IReadOnlyList<Vector2Int> cached))
            return cached;

        List<Vector2Int> candidates = new List<Vector2Int>();
        for (int dx = -radius; dx <= radius; dx++)
        {
            for (int dz = -radius; dz <= radius; dz++)
            {
                Vector2Int cell = new Vector2Int(center.x + dx, center.y + dz);
                if (!pathfindingCellCache.TryGetValue(cell, out TaxiwayPathCellData data) ||
                    data.IsRunway || !data.IsCenterline || data.Width < minimumTaxiwayWidth)
                    continue;
                candidates.Add(cell);
            }
        }
        accessPointCache[key] = candidates;
        return candidates;
    }

    public bool IsTaxiway(Vector2Int position)
    {
        return taxiwayCells.ContainsKey(position);
    }

    public bool IsRunway(Vector2Int position)
    {
        return runwayCells.ContainsKey(position);
    }

    public bool TryGetRunwayRegistrationAtCell(
        Vector2Int position,
        out RunwayNetworkRegistration registration)
    {
        if (runwayCells.TryGetValue(position, out RunwayCell cell))
        {
            registration = cell.Owner;
            return registration != null;
        }

        registration = null;
        return false;
    }

    public bool IsGroundMovementCell(Vector2Int position)
    {
        return IsTaxiway(position) || IsRunway(position);
    }

    public bool IsRunwayCellRegisteredBy(
        Vector2Int position,
        RunwayNetworkRegistration owner)
    {
        return owner != null &&
               runwayCells.TryGetValue(
                   position,
                   out RunwayCell cell) &&
               cell.Owner == owner;
    }

    public bool AddRunwayCell(
        Vector2Int position,
        BuildableDefinition definition,
        RunwayNetworkRegistration owner)
    {
        if (definition == null || owner == null)
        {
            LogWarning(
                "TaxiwayNetwork: Cannot register a runway cell " +
                "without a definition and registration owner.");
            return false;
        }

        if (runwayCells.TryGetValue(
                position,
                out RunwayCell existingCell))
        {
            // Only the registration that owns the cell may reuse it.
            return existingCell.Owner == owner &&
                   existingCell.Definition == definition;
        }

        runwayCells.Add(
            position,
            new RunwayCell(definition, owner));

        topologyVersion++;
        return true;
    }

    public bool RemoveRunwayCell(
        Vector2Int position,
        RunwayNetworkRegistration owner)
    {
        if (owner == null ||
            !runwayCells.TryGetValue(
                position,
                out RunwayCell existingCell) ||
            existingCell.Owner != owner)
        {
            return false;
        }

        runwayCells.Remove(position);
        runwayCenterlineCells.Remove(position);
        topologyVersion++;

        return true;
    }

    public void AddRunwayCenterlineCell(
        Vector2Int position,
        RunwayNetworkRegistration owner)
    {
        if (IsRunwayCellRegisteredBy(position, owner) &&
            runwayCenterlineCells.Add(position))
            topologyVersion++;
    }

    public bool IsCenterlineCell(Vector2Int position)
    {
        return centerlineCells.Contains(position) ||
               runwayCenterlineCells.Contains(position);
    }

    public bool IsTaxiwayCenterlineCell(Vector2Int position)
    {
        return centerlineCells.Contains(position);
    }

    public void AddTaxiwayCenterlineCell(
        Vector2Int position)
    {
        if (taxiwayCells.ContainsKey(position))
        {
            if (centerlineCells.Add(position))
                topologyVersion++;
        }
    }

    public int GetTaxiwayWidth(Vector2Int position)
    {
        if (!taxiwayCells.TryGetValue(
                position,
                out TaxiwayCell cell))
        {
            return 0;
        }

        return cell.Definition != null
            ? Mathf.Max(1, cell.Definition.width)
            : 1;
    }

    public BuildableDefinition GetDefinition(
        Vector2Int position)
    {
        if (!taxiwayCells.TryGetValue(
                position,
                out TaxiwayCell cell))
        {
            return null;
        }

        return cell.Definition;
    }

    public void AddTaxiwayCell(
        Vector2Int position,
        BuildableDefinition definition)
    {
        if (definition == null)
        {
            LogWarning(
                "TaxiwayNetwork: Cannot add a cell " +
                "without a BuildableDefinition."
            );

            return;
        }

        if (taxiwayCells.TryGetValue(
                position,
                out TaxiwayCell existingCell))
        {
            if (existingCell.Definition != definition)
            {
                LogWarning(
                    $"TaxiwayNetwork: Cell {position} " +
                    "already belongs to another taxiway definition."
                );

                return;
            }

            UpdateConnectionsAround(position);
            return;
        }

        taxiwayCells.Add(
            position,
            new TaxiwayCell(
                position,
                definition
            )
        );

        topologyVersion++;
        UpdateConnectionsAround(position);
    }

    public void RemoveTaxiwayCell(
        Vector2Int position)
    {
        if (!taxiwayCells.Remove(position))
            return;

        topologyVersion++;
        centerlineCells.Remove(position);

        UpdateConnectionsAround(position);
    }

    public List<Vector2Int> GetConnectedTaxiwayCells(
        Vector2Int position)
    {
        List<Vector2Int> connectedCells =
            new List<Vector2Int>();

        if (!taxiwayCells.TryGetValue(
                position,
                out TaxiwayCell cell))
        {
            return connectedCells;
        }

        if (cell.ConnectNorth)
            connectedCells.Add(position + North);

        if (cell.ConnectEast)
            connectedCells.Add(position + East);

        if (cell.ConnectSouth)
            connectedCells.Add(position + South);

        if (cell.ConnectWest)
            connectedCells.Add(position + West);

        return connectedCells;
    }

    public List<Vector2Int> GetConnectedGroundMovementCells(
    Vector2Int position)
    {
        List<Vector2Int> connectedCells =
            new List<Vector2Int>();

        if (!IsGroundMovementCell(position))
            return connectedCells;

        Vector2Int north = position + North;
        Vector2Int east = position + East;
        Vector2Int south = position + South;
        Vector2Int west = position + West;

        if (IsGroundMovementCell(north))
            connectedCells.Add(north);

        if (IsGroundMovementCell(east))
            connectedCells.Add(east);

        if (IsGroundMovementCell(south))
            connectedCells.Add(south);

        if (IsGroundMovementCell(west))
            connectedCells.Add(west);

        return connectedCells;
    }

    private void UpdateConnectionsAround(
        Vector2Int position)
    {
        UpdateConnectionsForCell(position);
        UpdateConnectionsForCell(position + North);
        UpdateConnectionsForCell(position + East);
        UpdateConnectionsForCell(position + South);
        UpdateConnectionsForCell(position + West);
    }

    private void UpdateConnectionsForCell(
        Vector2Int position)
    {
        if (!taxiwayCells.TryGetValue(
                position,
                out TaxiwayCell cell))
        {
            return;
        }

        cell.ConnectNorth =
            taxiwayCells.ContainsKey(position + North);

        cell.ConnectEast =
            taxiwayCells.ContainsKey(position + East);

        cell.ConnectSouth =
            taxiwayCells.ContainsKey(position + South);

        cell.ConnectWest =
            taxiwayCells.ContainsKey(position + West);
    }

    public void Clear()
    {
        topologyVersion++;
        taxiwayCells.Clear();
        centerlineCells.Clear();

        runwayCells.Clear();
        runwayCenterlineCells.Clear();
    }

    [ContextMenu("Debug All Taxiway Cells")]
    private void DebugAllTaxiwayCells()
    {
        Log(
            "========== TAXIWAY NETWORK DEBUG =========="
        );

        Log(
            $"Total Taxiway Footprint Cells: {taxiwayCells.Count}"
        );

        Log(
            $"Total Centerline Cells: {centerlineCells.Count}"
        );

        foreach (
            KeyValuePair<Vector2Int, TaxiwayCell> entry
            in taxiwayCells)
        {
            TaxiwayCell cell = entry.Value;

            Log(
                BuildDebugText(cell)
            );
        }

        Log(
            "========== END TAXIWAY NETWORK DEBUG =========="
        );
    }

    private string BuildDebugText(
        TaxiwayCell cell)
    {
        string connections = "";

        if (cell.ConnectNorth)
            connections += "N ";

        if (cell.ConnectEast)
            connections += "E ";

        if (cell.ConnectSouth)
            connections += "S ";

        if (cell.ConnectWest)
            connections += "W ";

        if (connections == "")
            connections = "NONE";

        string definitionName =
            cell.Definition != null
                ? cell.Definition.displayName
                : "Unknown";

        string centerline =
            centerlineCells.Contains(cell.Position)
                ? "YES"
                : "NO";

        return
            $"TAXIWAY CELL {cell.Position}\n" +
            $"Definition: {definitionName}\n" +
            $"Width: {GetTaxiwayWidth(cell.Position)} cells\n" +
            $"Centerline: {centerline}\n" +
            $"Connections: {connections}";
    }

    public System.Collections.Generic.List<TaxiwayCellSaveData> GetSaveData()
    {
        var result = new System.Collections.Generic.List<TaxiwayCellSaveData>();

        foreach (var entry in taxiwayCells)
        {
            Vector2Int position = entry.Key;
            TaxiwayCell cell = entry.Value;

            if (cell.Definition == null)
            {
                LogWarning(
                    $"TaxiwayNetwork: Skipping cell {position}; " +
                    "its BuildableDefinition is missing."
                );

                continue;
            }

            if (string.IsNullOrWhiteSpace(cell.Definition.id))
            {
                LogWarning(
                    $"TaxiwayNetwork: Skipping cell {position}; " +
                    "its definition has no stable ID."
                );

                continue;
            }

            result.Add(new TaxiwayCellSaveData
            {
                x = position.x,
                z = position.y,
                definitionId = cell.Definition.id,
                isCenterline = centerlineCells.Contains(position)
            });
        }

        return result;
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}