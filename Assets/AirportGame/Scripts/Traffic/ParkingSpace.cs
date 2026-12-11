
using System.Collections.Generic;
using UnityEngine;

public class ParkingSpace : MonoBehaviour
{
    private static readonly HashSet<ParkingSpace> activeSpaces =
        new HashSet<ParkingSpace>();

    public static IEnumerable<ParkingSpace> ActiveSpaces => activeSpaces;
    public static bool HasActiveSpaces => activeSpaces.Count > 0;

    public static event System.Action AvailabilityChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetActiveSpaces()
    {
        activeSpaces.Clear();
    }

    private void OnEnable()
    {
        if (activeSpaces.Add(this))
            AvailabilityChanged?.Invoke();
    }

    private void OnDisable()
    {
        if (activeSpaces.Remove(this))
            AvailabilityChanged?.Invoke();
    }
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;

    [Header("Debug")]
    [Tooltip("Live status of the parking space and its waiting queue.")]
    [TextArea(3, 10)]
    public string debugQueueStatus = "Not checked";

    public bool IsReserved
    {
        get
        {
            CleanWaitingVehicles();
            return waitingVehicles.Count > 0;
        }
    }

    public bool IsOccupied
    {
        get
        {
            return parkedVehicle != null;
        }
    }

    public GameObject ReservedBy
    {
        get
        {
            CleanWaitingVehicles();

            if (waitingVehicles.Count == 0)
                return null;

            return waitingVehicles[0];
        }
    }

    public GameObject ParkedVehicle
    {
        get
        {
            return parkedVehicle;
        }
    }

    private GameObject parkedVehicle;

    private readonly List<GameObject> waitingVehicles =
        new List<GameObject>();

    private double occupiedUntil;

    private void Start()
    {
        RefreshDebugQueueStatus("Monitoring parking space.");
    }

    private void Update()
    {
        // Keep destroyed vehicle references from leaving stale queue or
        // occupancy state. Debug text is refreshed only when state changes.
        CleanWaitingVehicles();
    }

    public bool Reserve(GameObject vehicle)
    {
        CleanWaitingVehicles();

        if (vehicle == null)
        {
            LogWarning(
                "ParkingSpace: Cannot reserve with a null vehicle.",
                this);

            RefreshDebugQueueStatus(
                "RESERVATION DENIED: Vehicle is null.");

            return false;
        }

        if (parkedVehicle == vehicle)
        {
            RefreshDebugQueueStatus(
                $"ALREADY PARKED: {vehicle.name}.");

            return true;
        }

        if (waitingVehicles.Contains(vehicle))
        {
            RefreshDebugQueueStatus(
                $"ALREADY QUEUED: {vehicle.name}.");

            return true;
        }

        waitingVehicles.Add(vehicle);
        AvailabilityChanged?.Invoke();

        RefreshDebugQueueStatus(
            $"RESERVED: {vehicle.name} joined the queue.");

        Log(
            $"PARKING RESERVED | Space: {name} | " +
            $"Vehicle: {vehicle.name} | " +
            $"Queue Position: {waitingVehicles.Count}",
            this);

        return true;
    }

    public bool CanVehicleEnter(GameObject vehicle)
    {
        CleanWaitingVehicles();

        if (vehicle == null)
        {
            RefreshDebugQueueStatus(
                "ENTRY DENIED: Vehicle is null.");

            return false;
        }

        if (parkedVehicle != null)
        {
            RefreshDebugQueueStatus(
                $"ENTRY DENIED: Occupied by {parkedVehicle.name}.");

            return false;
        }

        if (waitingVehicles.Count == 0)
        {
            RefreshDebugQueueStatus(
                $"ENTRY DENIED: {vehicle.name} is not in the queue.");

            return false;
        }

        if (waitingVehicles[0] != vehicle)
        {
            RefreshDebugQueueStatus(
                $"WAITING: {vehicle.name} is not first in queue. " +
                $"Queue leader: {waitingVehicles[0].name}.");

            return false;
        }

        RefreshDebugQueueStatus(
            $"ENTRY GRANTED: {vehicle.name} is first in queue.");

        return true;
    }

    public bool ParkVehicle(
        GameObject vehicle,
        float parkingDuration,
        bool holdUntilReleased = false)
    {
        CleanWaitingVehicles();

        if (!CanVehicleEnter(vehicle))
        {
            LogWarning(
                $"PARKING FAILED | Space: {name} | " +
                $"Vehicle: {(vehicle != null ? vehicle.name : "null")} | " +
                "Vehicle is not allowed to enter.",
                this);

            return false;
        }

        waitingVehicles.Remove(vehicle);

        parkedVehicle = vehicle;
        AvailabilityChanged?.Invoke();

        occupiedUntil = holdUntilReleased
            ? double.PositiveInfinity
            : GameTimeManager.SimulationTime + Mathf.Max(0f, parkingDuration);

        RefreshDebugQueueStatus(
            $"PARKED: {vehicle.name}.");

        Log(
            $"PARKING OCCUPIED | Space: {name} | " +
            $"Vehicle: {vehicle.name} | " +
            $"Duration: {parkingDuration:F1}s",
            this);

        return true;
    }

    public void ReleaseVehicle(GameObject vehicle)
    {
        if (vehicle == null)
            return;

        if (parkedVehicle != vehicle)
            return;

        parkedVehicle = null;
        occupiedUntil = 0f;
        AvailabilityChanged?.Invoke();

        RefreshDebugQueueStatus(
            $"PARKING RELEASED by {vehicle.name}.");

        Log(
            $"PARKING RELEASED | Space: {name} | " +
            $"Vehicle: {vehicle.name}",
            this);
    }

    public void CancelReservation(GameObject vehicle)
    {
        CleanWaitingVehicles();

        if (vehicle == null)
            return;

        bool wasReserved =
            waitingVehicles.Remove(vehicle);

        if (wasReserved)
        {
            AvailabilityChanged?.Invoke();
            RefreshDebugQueueStatus(
                $"RESERVATION CANCELLED for {vehicle.name}.");

            Log(
                $"PARKING RESERVATION CANCELLED | " +
                $"Space: {name} | Vehicle: {vehicle.name}",
                this);
        }
    }

    public double GetEstimatedAvailableTime(
        float parkingDuration)
    {
        CleanWaitingVehicles();

        double availableTime = GameTimeManager.SimulationTime;

        if (parkedVehicle != null)
        {
            availableTime = System.Math.Max(
                availableTime,
                occupiedUntil);
        }

        availableTime +=
            waitingVehicles.Count *
            Mathf.Max(0f, parkingDuration);

        return availableTime;
    }

    public int GetQueuePosition(GameObject vehicle)
    {
        CleanWaitingVehicles();

        if (vehicle == null)
            return -1;

        int index = waitingVehicles.IndexOf(vehicle);

        if (index < 0)
            return -1;

        return index + 1;
    }

    private void CleanWaitingVehicles()
    {
        int removedCount = 0;
        bool availabilityChanged = false;

        // Iterate backwards so removing destroyed entries preserves the
        // relative order of the remaining waiting vehicles without a
        // RemoveAll predicate/delegate.
        for (int i = waitingVehicles.Count - 1; i >= 0; i--)
        {
            if (waitingVehicles[i] != null)
                continue;

            waitingVehicles.RemoveAt(i);
            removedCount++;
        }

        if (removedCount > 0)
        {
            availabilityChanged = true;

            LogWarning(
                $"PARKING QUEUE CLEANUP | Space: {name} | " +
                $"Removed {removedCount} destroyed vehicle(s).",
                this);
        }

        // Unity's destroyed-object null check also detects
        // destroyed parked vehicles. Clear the old reservation time
        // and notify listeners when the occupied vehicle no longer exists.
        if (parkedVehicle == null && occupiedUntil != 0d)
        {
            parkedVehicle = null;
            occupiedUntil = 0d;
            availabilityChanged = true;
        }

        if (availabilityChanged)
        {
            RefreshDebugQueueStatus(
                "CLEANUP: Removed destroyed vehicle state.");

            AvailabilityChanged?.Invoke();
        }
    }

    private void RefreshDebugQueueStatus(string reason)
    {
        string queue = "";

        for (int i = 0; i < waitingVehicles.Count; i++)
        {
            GameObject vehicle = waitingVehicles[i];

            if (vehicle == null)
                continue;

            TrafficTestVehicle traffic =
                vehicle.GetComponent<TrafficTestVehicle>();

            string vehicleState = traffic != null
                ? traffic.CurrentState.ToString()
                : "No TrafficTestVehicle";

            queue +=
                $"#{i + 1}: {vehicle.name} " +
                $"[{vehicleState}]\n";
        }

        if (string.IsNullOrEmpty(queue))
            queue = "Queue is empty.";

        string parkedVehicleName =
            parkedVehicle != null
                ? parkedVehicle.name
                : "None";

        double estimatedWait = System.Math.Max(
            0d,
            GetEstimatedAvailableTime(5f) - GameTimeManager.SimulationTime);

        debugQueueStatus =
            $"{reason}\n" +
            $"Space: {name}\n" +
            $"Occupied: {IsOccupied}\n" +
            $"Parked vehicle: {parkedVehicleName}\n" +
            $"Reserved: {IsReserved}\n" +
            $"Queue count: {waitingVehicles.Count}\n" +
            $"Estimated available in: {estimatedWait:F1}s\n" +
            $"Queue:\n{queue}";
    }

    [ContextMenu("Debug Parking Space")]
    private void DebugParkingSpace()
    {
        CleanWaitingVehicles();

        PlacedBuilding placedBuilding =
            GetComponent<PlacedBuilding>();

        string positionText = "Unknown";
        string sizeText = "Unknown";
        string rotationText = "Unknown";

        if (placedBuilding != null)
        {
            positionText = placedBuilding.Origin.ToString();

            sizeText =
                $"{placedBuilding.Width}x{placedBuilding.Depth}";

            rotationText = placedBuilding.Rotation.ToString();
        }

        RefreshDebugQueueStatus("MANUAL DEBUG CHECK");

        Log(
            $"PARKING SPACE | {name} | " +
            $"Origin: {positionText} | " +
            $"Size: {sizeText} | " +
            $"Rotation: {rotationText} | " +
            $"Occupied: {IsOccupied} | " +
            $"Reserved: {IsReserved} | " +
            $"Queue Count: {waitingVehicles.Count} | " +
            $"Estimated Available In: " +
            $"{System.Math.Max(0d, GetEstimatedAvailableTime(5f) - GameTimeManager.SimulationTime):F1}s\n" +
            debugQueueStatus,
            this);
    }

    private void Log(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.Log(message, context); else Debug.Log(message);
    }
    private void LogWarning(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message);
    }
    private void LogError(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogError(message, context); else Debug.LogError(message);
    }

}
