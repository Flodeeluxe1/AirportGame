
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(AircraftStats))]
public class AircraftLoadingManifest : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    [Header("Initial Baggage")]
    [Min(0)]
    [SerializeField] private int initialIncomingBaggageCount = 10;

    [Min(0)]
    [SerializeField] private int expectedOutgoingBaggageCount = 10;

    [Header("Incoming Baggage Runtime Status")]
    [SerializeField] private int totalIncomingBaggage;
    [SerializeField] private int remainingIncomingBaggage;
    [SerializeField] private int reservedIncomingBaggage;

    [Header("Outgoing Baggage Runtime Status")]
    [SerializeField] private int totalOutgoingBaggageLoaded;
    [SerializeField] private int remainingOutgoingBaggage;
    [SerializeField] private int reservedOutgoingBaggage;
    [SerializeField] private int remainingPassengerBaggage;
    [SerializeField] private int totalCommercialOutgoingBaggageLoaded;
    private int reservedCommercialOutgoingBaggage;

    private AircraftFlightIdentity flightIdentity;
    private AircraftStats aircraftStats;

    private readonly List<string> incomingPackageIds =
        new List<string>();

    private readonly HashSet<string> reservedIncomingPackageIds =
        new HashSet<string>();

    private readonly HashSet<string> reservedOutgoingPackageIds =
        new HashSet<string>();

    private readonly HashSet<string> loadedOutgoingPackageIds =
        new HashSet<string>();

    private readonly HashSet<string> passengerBaggagePackageIds =
        new HashSet<string>();

    public int TotalIncomingBaggage => totalIncomingBaggage;
    public int RemainingIncomingBaggage => remainingIncomingBaggage;
    public int ReservedIncomingBaggage => reservedIncomingBaggage;

    public int AvailableIncomingBaggage =>
        remainingIncomingBaggage - reservedIncomingBaggage;

    public int ExpectedOutgoingBaggageCount =>
        expectedOutgoingBaggageCount + passengerBaggagePackageIds.Count;

    public int TotalOutgoingBaggageLoaded =>
        totalOutgoingBaggageLoaded;

    public int RemainingOutgoingBaggage =>
        remainingOutgoingBaggage + remainingPassengerBaggage;

    public int RemainingPassengerBaggage =>
        remainingPassengerBaggage;

    public int ReservedOutgoingBaggage =>
        reservedOutgoingBaggage;

    public int AvailableOutgoingBaggage =>
        RemainingOutgoingBaggage - reservedOutgoingBaggage;

    public bool IsInitialized { get; private set; }

    public bool HasIncomingBaggageRemaining =>
        remainingIncomingBaggage > 0;

    public bool HasOutgoingBaggageRemaining =>
        RemainingOutgoingBaggage > 0;

    private void Awake()
    {
        flightIdentity = GetComponent<AircraftFlightIdentity>();
        aircraftStats = GetComponent<AircraftStats>();
    }

    public bool InitializeManifest()
    {
        if (IsInitialized)
            return true;

        if (flightIdentity == null)
            flightIdentity = GetComponent<AircraftFlightIdentity>();

        if (aircraftStats == null)
            aircraftStats = GetComponent<AircraftStats>();

        if (flightIdentity == null ||
            !flightIdentity.IsInitialized)
        {
            LogWarning(
                $"{name}: Cannot initialize the loading manifest " +
                "until AircraftFlightIdentity is initialized.",
                this
            );

            return false;
        }

        incomingPackageIds.Clear();
        reservedIncomingPackageIds.Clear();
        reservedOutgoingPackageIds.Clear();
        loadedOutgoingPackageIds.Clear();
        passengerBaggagePackageIds.Clear();
        remainingPassengerBaggage = 0;
        totalCommercialOutgoingBaggageLoaded = 0;
        reservedCommercialOutgoingBaggage = 0;

        string operationId = flightIdentity.OperationId;

        for (int i = 1; i <= initialIncomingBaggageCount; i++)
        {
            string packageId = $"{operationId}:IN:{i:00}";
            incomingPackageIds.Add(packageId);
        }

        totalIncomingBaggage = incomingPackageIds.Count;
        remainingIncomingBaggage = totalIncomingBaggage;
        reservedIncomingBaggage = 0;

        if (aircraftStats != null)
            aircraftStats.SetIncomingCargo(remainingIncomingBaggage);

        totalOutgoingBaggageLoaded = 0;
        if (aircraftStats != null)
            aircraftStats.SetOutgoingCargo(0);
        remainingOutgoingBaggage =
            Mathf.Max(0, expectedOutgoingBaggageCount);
        reservedOutgoingBaggage = 0;

        IsInitialized = true;

        Log(
            $"{name}: Loading manifest initialized for " +
            $"{flightIdentity.FlightNumber} | " +
            $"Operation: {operationId} | " +
            $"Incoming baggage: {totalIncomingBaggage} | " +
            $"Expected outgoing baggage: " +
            $"{expectedOutgoingBaggageCount}.",
            this
        );

        return true;
    }

    // -----------------------------
    // INCOMING BAGGAGE
    // -----------------------------

    public List<string> ReserveIncomingBaggage(int maximumCount)
    {
        List<string> result = new List<string>();

        if (!IsInitialized && !InitializeManifest())
            return result;

        if (maximumCount <= 0)
            return result;

        foreach (string packageId in incomingPackageIds)
        {
            if (result.Count >= maximumCount)
                break;

            if (reservedIncomingPackageIds.Contains(packageId))
                continue;

            reservedIncomingPackageIds.Add(packageId);
            result.Add(packageId);
        }

        reservedIncomingBaggage =
            reservedIncomingPackageIds.Count;

        return result;
    }

    public bool ConfirmIncomingBaggageTransferred(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return false;

        if (!reservedIncomingPackageIds.Remove(packageId))
            return false;

        if (!incomingPackageIds.Remove(packageId))
        {
            reservedIncomingPackageIds.Add(packageId);

            reservedIncomingBaggage =
                reservedIncomingPackageIds.Count;

            return false;
        }

        remainingIncomingBaggage = incomingPackageIds.Count;

        if (aircraftStats != null)
            aircraftStats.SetIncomingCargo(remainingIncomingBaggage);

        reservedIncomingBaggage =
            reservedIncomingPackageIds.Count;

        Log(
            $"{name}: Baggage transferred: {packageId} | " +
            $"Remaining on aircraft: {remainingIncomingBaggage}.",
            this
        );

        return true;
    }

    public bool ReleaseIncomingBaggageReservation(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return false;

        bool released =
            reservedIncomingPackageIds.Remove(packageId);

        reservedIncomingBaggage =
            reservedIncomingPackageIds.Count;

        return released;
    }

    // -----------------------------
    // OUTGOING BAGGAGE
    // -----------------------------

    /// <summary>
    /// Adds a checked passenger bag to this flight's separate baggage count.
    /// The package is still staged and loaded through the shared cargo-tug
    /// workflow, but remains distinguishable from commercial cargo.
    /// </summary>
    public bool RegisterPassengerBaggage(
        string packageId,
        string operationId)
    {
        if (!IsInitialized && !InitializeManifest())
            return false;

        if (string.IsNullOrWhiteSpace(packageId) ||
            string.IsNullOrWhiteSpace(operationId) ||
            flightIdentity == null ||
            operationId != flightIdentity.OperationId)
        {
            return false;
        }

        if (passengerBaggagePackageIds.Contains(packageId))
            return true;

        if (loadedOutgoingPackageIds.Contains(packageId) ||
            reservedOutgoingPackageIds.Contains(packageId))
        {
            return false;
        }

        passengerBaggagePackageIds.Add(packageId);
        remainingPassengerBaggage++;
        return true;
    }

    public bool UnregisterPassengerBaggage(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId) ||
            reservedOutgoingPackageIds.Contains(packageId) ||
            loadedOutgoingPackageIds.Contains(packageId) ||
            !passengerBaggagePackageIds.Remove(packageId))
        {
            return false;
        }

        remainingPassengerBaggage =
            Mathf.Max(0, remainingPassengerBaggage - 1);
        return true;
    }

    public bool TryReserveOutgoingBaggage(
        string packageId,
        string operationId)
    {
        if (!IsInitialized && !InitializeManifest())
            return false;

        if (string.IsNullOrWhiteSpace(packageId) ||
            string.IsNullOrWhiteSpace(operationId))
        {
            return false;
        }

        if (flightIdentity == null ||
            operationId != flightIdentity.OperationId)
        {
            LogWarning(
                $"{name}: Rejected outgoing package '{packageId}'. " +
                "It belongs to a different flight operation.",
                this
            );

            return false;
        }

        if (loadedOutgoingPackageIds.Contains(packageId) ||
            reservedOutgoingPackageIds.Contains(packageId))
        {
            return false;
        }

        bool isPassengerBaggage =
            passengerBaggagePackageIds.Contains(packageId);

        int remainingForPackageType = isPassengerBaggage
            ? remainingPassengerBaggage
            : remainingOutgoingBaggage;

        int reservedForPackageType = 0;
        foreach (string reservedId in reservedOutgoingPackageIds)
        {
            if (passengerBaggagePackageIds.Contains(reservedId) ==
                isPassengerBaggage)
            {
                reservedForPackageType++;
            }
        }

        if (remainingForPackageType <= reservedForPackageType)
            return false;

        // Checked passenger luggage is not part of the aircraft's commercial
        // cargo capacity. Only commercial packages reserve cargo capacity.
        if (!isPassengerBaggage &&
            aircraftStats != null &&
            !aircraftStats.HasCargoCapacityFor(
                reservedCommercialOutgoingBaggage + 1))
        {
            return false;
        }

        reservedOutgoingPackageIds.Add(packageId);
        if (!isPassengerBaggage)
            reservedCommercialOutgoingBaggage++;

        reservedOutgoingBaggage =
            reservedOutgoingPackageIds.Count;

        return true;
    }

    public bool ConfirmOutgoingBaggageLoaded(
        string packageId,
        string operationId)
    {
        if (string.IsNullOrWhiteSpace(packageId) ||
            string.IsNullOrWhiteSpace(operationId))
        {
            return false;
        }

        if (flightIdentity == null ||
            !flightIdentity.IsInitialized ||
            operationId != flightIdentity.OperationId)
        {
            LogWarning(
                $"{name}: Rejected outgoing baggage '{packageId}'. " +
                "The flight operation does not match this aircraft.",
                this
            );

            return false;
        }

        if (!reservedOutgoingPackageIds.Contains(packageId))
        {
            LogWarning(
                $"{name}: Cannot confirm outgoing baggage " +
                $"'{packageId}' because it has not been reserved.",
                this
            );

            return false;
        }

        if (loadedOutgoingPackageIds.Contains(packageId))
            return false;

        reservedOutgoingPackageIds.Remove(packageId);
        loadedOutgoingPackageIds.Add(packageId);

        bool isPassengerBaggage =
            passengerBaggagePackageIds.Contains(packageId);
        if (isPassengerBaggage)
        {
            remainingPassengerBaggage =
                Mathf.Max(0, remainingPassengerBaggage - 1);
        }
        else
        {
            remainingOutgoingBaggage =
                Mathf.Max(0, remainingOutgoingBaggage - 1);
            reservedCommercialOutgoingBaggage =
                Mathf.Max(0, reservedCommercialOutgoingBaggage - 1);
            totalCommercialOutgoingBaggageLoaded++;
        }

        totalOutgoingBaggageLoaded =
            loadedOutgoingPackageIds.Count;

        // AircraftStats tracks commercial cargo only. Passenger luggage has
        // independent accounting and does not consume maxCargo.
        if (aircraftStats != null)
            aircraftStats.SetOutgoingCargo(
                totalCommercialOutgoingBaggageLoaded);

        reservedOutgoingBaggage =
            reservedOutgoingPackageIds.Count;

        Log(
            $"{name}: Outgoing baggage loaded: {packageId} | " +
            $"Flight: {operationId} | " +
            $"Loaded: {totalOutgoingBaggageLoaded} | " +
            $"Commercial remaining: {remainingOutgoingBaggage} | " +
            $"Passenger bags remaining: {remainingPassengerBaggage}.",
            this
        );

        return true;
    }

    public bool ReleaseOutgoingBaggageReservation(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return false;

        bool wasPassengerBaggage =
            passengerBaggagePackageIds.Contains(packageId);
        bool released =
            reservedOutgoingPackageIds.Remove(packageId);

        if (released && !wasPassengerBaggage)
        {
            reservedCommercialOutgoingBaggage =
                Mathf.Max(0, reservedCommercialOutgoingBaggage - 1);
        }

        reservedOutgoingBaggage =
            reservedOutgoingPackageIds.Count;

        return released;
    }

    public bool IsOutgoingBaggageLoaded(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return false;

        return loadedOutgoingPackageIds.Contains(packageId);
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
