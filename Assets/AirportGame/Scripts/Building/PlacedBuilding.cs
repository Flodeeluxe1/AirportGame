using System;
using System.Collections.Generic;
using UnityEngine;

public class PlacedBuilding : MonoBehaviour
{
    public static event Action<PlacedBuilding> BuildingChanged;

    private static readonly List<PlacedBuilding> activeBuildings =
        new List<PlacedBuilding>();

    public static IReadOnlyList<PlacedBuilding> ActiveBuildings =>
        activeBuildings;

    private bool isInitialized;
    [SerializeField] private List<string> assignedAircraftGateIds =
        new List<string>();

    public IReadOnlyList<string> AssignedAircraftGateIds =>
        assignedAircraftGateIds;

    [SerializeField] private List<string> passengerBusAircraftGateIds =
        new List<string>();

    public bool UsesPassengerBusForAircraftGate(string gateStableId)
    {
        return !string.IsNullOrWhiteSpace(gateStableId) &&
               passengerBusAircraftGateIds != null &&
               passengerBusAircraftGateIds.Contains(gateStableId);
    }

    public bool SetPassengerBusTransportForAircraftGate(
        string gateStableId,
        bool enabled)
    {
        if (string.IsNullOrWhiteSpace(gateStableId))
            return false;

        if (passengerBusAircraftGateIds == null)
            passengerBusAircraftGateIds = new List<string>();

        bool isEnabled = passengerBusAircraftGateIds.Contains(gateStableId);
        if (isEnabled == enabled)
            return false;

        if (enabled)
            passengerBusAircraftGateIds.Add(gateStableId);
        else
            passengerBusAircraftGateIds.Remove(gateStableId);

        return true;
    }

    public void RestorePassengerBusAircraftGates(
        IReadOnlyList<string> gateStableIds)
    {
        if (passengerBusAircraftGateIds == null)
            passengerBusAircraftGateIds = new List<string>();
        else
            passengerBusAircraftGateIds.Clear();

        if (gateStableIds == null)
            return;

        for (int i = 0; i < gateStableIds.Count; i++)
        {
            string gateId = gateStableIds[i];
            if (!string.IsNullOrWhiteSpace(gateId) &&
                !passengerBusAircraftGateIds.Contains(gateId))
            {
                passengerBusAircraftGateIds.Add(gateId);
            }
        }
    }

    public bool AddAssignedAircraftGate(string gateStableId)
    {
        if (string.IsNullOrWhiteSpace(gateStableId))
            return false;

        if (assignedAircraftGateIds == null)
            assignedAircraftGateIds = new List<string>();

        if (assignedAircraftGateIds.Contains(gateStableId))
            return false;

        assignedAircraftGateIds.Add(gateStableId);
        return true;
    }

    public bool RemoveAssignedAircraftGate(string gateStableId)
    {
        if (string.IsNullOrWhiteSpace(gateStableId) ||
            assignedAircraftGateIds == null ||
            !assignedAircraftGateIds.Remove(gateStableId))
        {
            return false;
        }

        // A transport preference belongs to its gate assignment and must
        // not survive removal if that gate is assigned again later.
        passengerBusAircraftGateIds?.Remove(gateStableId);
        return true;
    }

    public void RestoreAssignedAircraftGates(IReadOnlyList<string> gateStableIds)
    {
        if (assignedAircraftGateIds == null)
            assignedAircraftGateIds = new List<string>();
        else
            assignedAircraftGateIds.Clear();

        if (gateStableIds == null)
            return;

        for (int i = 0; i < gateStableIds.Count; i++)
        {
            string gateId = gateStableIds[i];
            if (!string.IsNullOrWhiteSpace(gateId) &&
                !assignedAircraftGateIds.Contains(gateId))
            {
                assignedAircraftGateIds.Add(gateId);
            }
        }
    }
    [SerializeField] private string instanceId;
    private PlacedBuilding supportingSurface;
    private bool isSurfacePlaced;

    public string InstanceId
    {
        get
        {
            EnsureInstanceId();
            return instanceId;
        }
    }

    public bool IsSurfacePlaced => isSurfacePlaced;
    public PlacedBuilding SupportingSurface => supportingSurface;

    public BuildableDefinition Definition { get; private set; }

    public Vector2Int Origin { get; private set; }

    public int Width { get; private set; }

    public int Depth { get; private set; }

    public int Rotation { get; private set; }

    public int EdgeLength { get; private set; }

    public EdgeDirection EdgeDirection { get; private set; }

    public bool IsEdgeBuilding
    {
        get
        {
            return Definition != null &&
                   Definition.placementType ==
                   PlacementType.Edge;
        }
    }

    public void Initialize(
        BuildableDefinition definition,
        Vector2Int origin,
        int width,
        int depth,
        int rotation)
    {
        Definition = definition;
        isSurfacePlaced = false;
        supportingSurface = null;
        EnsureInstanceId();
        Origin = origin;
        Width = width;
        Depth = depth;
        Rotation = rotation;

        EdgeLength = 0;

        EdgeDirection =
            rotation == 90 ||
            rotation == 270
                ? EdgeDirection.Vertical
                : EdgeDirection.Horizontal;

        isInitialized = true;
        RegisterActiveBuilding();
        BuildingChanged?.Invoke(this);
    }

    public void InitializeEdge(
        BuildableDefinition definition,
        Vector2Int origin,
        int edgeLength,
        EdgeDirection direction)
    {
        Definition = definition;
        isSurfacePlaced = false;
        supportingSurface = null;
        EnsureInstanceId();

        Origin = origin;

        Width = 1;
        Depth = 1;

        EdgeLength =
            Mathf.Max(
                1,
                edgeLength
            );

        EdgeDirection =
            direction;

        Rotation =
            direction ==
            EdgeDirection.Horizontal
                ? 0
                : 90;

        isInitialized = true;
        RegisterActiveBuilding();
        BuildingChanged?.Invoke(this);
    }

    public void InitializeSurface(
        BuildableDefinition definition,
        int rotation,
        string restoredInstanceId = null)
    {
        Definition = definition;
        Origin = Vector2Int.zero;
        Width = 1;
        Depth = 1;
        Rotation = rotation;
        EdgeLength = 0;
        EdgeDirection = EdgeDirection.Horizontal;
        isSurfacePlaced = true;
        supportingSurface = null;

        if (!string.IsNullOrWhiteSpace(restoredInstanceId))
            instanceId = restoredInstanceId;

        EnsureInstanceId();
        isInitialized = true;
        RegisterActiveBuilding();
        BuildingChanged?.Invoke(this);
    }

    public void SetSupportingSurface(PlacedBuilding surface)
    {
        supportingSurface = surface;

        if (surface != null)
            transform.SetParent(surface.transform, true);
    }

    public void SetInstanceId(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            instanceId = value;

        EnsureInstanceId();
    }

    private void EnsureInstanceId()
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            instanceId = Guid.NewGuid().ToString("N");
    }

    private void RegisterActiveBuilding()
    {
        if (!activeBuildings.Contains(this))
            activeBuildings.Add(this);
    }

    private void UnregisterActiveBuilding()
    {
        activeBuildings.Remove(this);
    }

    private void OnEnable()
    {
        if (isInitialized)
        {
            RegisterActiveBuilding();
            BuildingChanged?.Invoke(this);
        }
    }

    private void OnDisable()
    {
        if (isInitialized)
        {
            UnregisterActiveBuilding();
            BuildingChanged?.Invoke(this);
        }
    }

    private void OnDestroy()
    {
        UnregisterActiveBuilding();

        if (isInitialized)
            BuildingChanged?.Invoke(this);
    }
}
