
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Serializes access to each intersection for both normal traffic
/// and cargo delivery trucks.
///
/// Add this component to the same RoadManager GameObject as RoadNetwork.
/// Lower entity IDs have priority. Equal IDs are resolved FIFO.
/// </summary>
public class IntersectionManager : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    private class EntryRequest
    {
        public Component Vehicle;
        public VehicleSpawnID SpawnID;
        public long RequestOrder;

        public EntryRequest(
            Component vehicle,
            VehicleSpawnID spawnID,
            long requestOrder)
        {
            Vehicle = vehicle;
            SpawnID = spawnID;
            RequestOrder = requestOrder;
        }
    }

    private class IntersectionState
    {
        public Component ReservedBy;

        public readonly List<EntryRequest> Waiting =
            new List<EntryRequest>();
    }

    private readonly Dictionary<Vector2Int, IntersectionState> intersections =
        new Dictionary<Vector2Int, IntersectionState>();

    // Only intersections whose queues or reservations changed need arbitration.
    private readonly HashSet<Vector2Int> dirtyIntersections =
        new HashSet<Vector2Int>();

    private long nextRequestOrder;

    public void RequestEntry(
        Vector2Int intersection,
        Component vehicle)
    {
        if (!IsValidVehicle(vehicle))
            return;

        IntersectionState state = GetState(intersection);

        if (state.ReservedBy == vehicle)
            return;

        foreach (EntryRequest request in state.Waiting)
        {
            if (request.Vehicle == vehicle)
                return;
        }

        state.Waiting.Add(
            new EntryRequest(
                vehicle,
                vehicle.GetComponent<VehicleSpawnID>(),
                nextRequestOrder++));
        dirtyIntersections.Add(intersection);
    }

    public bool HasReservation(
        Vector2Int intersection,
        Component vehicle)
    {
        return vehicle != null &&
               intersections.TryGetValue(
                   intersection,
                   out IntersectionState state) &&
               state.ReservedBy == vehicle;
    }

    public bool IsReserved(Vector2Int intersection)
    {
        return intersections.TryGetValue(
                   intersection,
                   out IntersectionState state) &&
               state.ReservedBy != null;
    }

    public void Release(
        Vector2Int intersection,
        Component vehicle)
    {
        if (vehicle == null)
            return;

        if (!intersections.TryGetValue(
                intersection,
                out IntersectionState state))
        {
            return;
        }

        bool changed = false;
        if (state.ReservedBy == vehicle)
        {
            state.ReservedBy = null;
            changed = true;
        }

        changed |= RemoveRequest(state, vehicle);
        if (changed)
            dirtyIntersections.Add(intersection);
    }

    public void CancelRequest(Component vehicle)
    {
        if (vehicle == null)
            return;

        foreach (KeyValuePair<Vector2Int, IntersectionState> pair in intersections)
        {
            IntersectionState state = pair.Value;
            bool changed = RemoveRequest(state, vehicle);

            // Clean up reservations if a vehicle is disabled or destroyed.
            if (state.ReservedBy == vehicle)
            {
                state.ReservedBy = null;
                changed = true;
            }

            if (changed)
                dirtyIntersections.Add(pair.Key);
        }
    }

    private void LateUpdate()
    {
        if (dirtyIntersections.Count == 0)
            return;

        foreach (Vector2Int intersection in dirtyIntersections)
        {
            if (!intersections.TryGetValue(
                    intersection,
                    out IntersectionState state) ||
                state.ReservedBy != null)
            {
                continue;
            }

            state.Waiting.RemoveAll(
                request => !IsValidVehicle(request.Vehicle));

            if (state.Waiting.Count == 0)
                continue;

            state.Waiting.Sort((a, b) =>
            {
                if (a.Vehicle == null)
                    return b.Vehicle == null ? 0 : 1;

                if (b.Vehicle == null)
                    return -1;

                int priorityComparison =
                    CompareVehiclePriority(a, b);

                if (priorityComparison != 0)
                    return priorityComparison;

                return a.RequestOrder.CompareTo(b.RequestOrder);
            });

            EntryRequest winner = state.Waiting[0];
            state.Waiting.RemoveAt(0);

            if (IsValidVehicle(winner.Vehicle))
                state.ReservedBy = winner.Vehicle;
        }

        dirtyIntersections.Clear();
    }


    private int CompareVehiclePriority(
        EntryRequest a,
        EntryRequest b)
    {
        if (a.SpawnID == null || b.SpawnID == null)
        {
            LogError(
                "IntersectionManager: A vehicle is missing VehicleSpawnID."
            );

            return 0;
        }

        return a.SpawnID.SpawnID.CompareTo(b.SpawnID.SpawnID);
    }


    private bool IsValidVehicle(Component vehicle)
    {
        if (vehicle == null || !vehicle.gameObject.activeInHierarchy)
            return false;

        return vehicle is TrafficTestVehicle ||
               vehicle is CargoDeliveryTruck ||
               vehicle is FuelTruckController ||
               vehicle is GarbageCollectorController ||
               vehicle is BusController;
    }

    private IntersectionState GetState(Vector2Int intersection)
    {
        if (!intersections.TryGetValue(
                intersection,
                out IntersectionState state))
        {
            state = new IntersectionState();
            intersections.Add(intersection, state);
        }

        return state;
    }

    private bool RemoveRequest(
        IntersectionState state,
        Component vehicle)
    {
        int previousCount = state.Waiting.Count;
        state.Waiting.RemoveAll(
            request => request.Vehicle == null ||
                       request.Vehicle == vehicle);
        return state.Waiting.Count != previousCount;
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}
