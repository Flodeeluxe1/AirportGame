
using UnityEngine;

public enum AircraftGateSize
{
    Grass = 0,
    Small = 1,
    Middle = 2,
    Big = 3
}

public class AircraftGate : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    [Header("Gate")]
    [SerializeField]
    private AircraftGateSize gateSize =
        AircraftGateSize.Small;

    [SerializeField] private string displayNamePrefix = "Gate";

    private Transform passengerBusStopPoint;

    /// <summary>
    /// The gate's airport-side passenger shuttle stop. Resolved lazily from
    /// the gate prefab's PassengerBusStopPoint child and cached.
    /// </summary>
    public Transform PassengerBusStopPoint
    {
        get
        {
            if (passengerBusStopPoint == null)
            {
                passengerBusStopPoint = FindChildPoint(
                    transform, "PassengerBusStopPoint");
            }

            return passengerBusStopPoint;
        }
    }

    private static Transform FindChildPoint(
        Transform root,
        string pointName)
    {
        if (root == null)
            return null;

        if (root.name == pointName)
            return root;

        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindChildPoint(root.GetChild(i), pointName);
            if (found != null)
                return found;
        }

        return null;
    }

    public AircraftGateSize Size => gateSize;

    public bool CanAccommodate(
        AircraftGateSize requiredSize)
    {
        return gateSize >= requiredSize;
    }

    public bool TryGetGridOrigin(
        out Vector2Int origin)
    {
        PlacedBuilding placedBuilding =
            GetComponent<PlacedBuilding>();

        if (placedBuilding == null)
        {
            origin = Vector2Int.zero;
            return false;
        }

        origin = placedBuilding.Origin;
        return true;
    }

    public string StableId
    {
        get
        {
            if (!TryGetGridOrigin(out Vector2Int origin))
                return string.Empty;

            return $"gate_{origin.x}_{origin.y}";
        }
    }

    public string DisplayName
    {
        get
        {
            if (!TryGetGridOrigin(out Vector2Int origin))
                return $"{displayNamePrefix} (Unplaced)";

            return $"{displayNamePrefix} ({origin.x}, {origin.y})";
        }
    }

    [ContextMenu("Debug Aircraft Gate")]
    private void DebugAircraftGate()
    {
        if (!TryGetGridOrigin(out Vector2Int origin))
        {
            LogWarning(
                $"{name}: This gate has no PlacedBuilding component. " +
                "Place it through the building system first.",
                this
            );

            return;
        }

        Log(
            $"AIRCRAFT GATE | " +
            $"Name: {DisplayName} | " +
            $"Size: {Size} | " +
            $"Grid Origin: {origin} | " +
            $"Stable ID: {StableId}",
            this
        );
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

    private void LogException(System.Exception exception, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception);
    }
}