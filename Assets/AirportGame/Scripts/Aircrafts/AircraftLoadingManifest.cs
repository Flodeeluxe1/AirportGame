
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

[DisallowMultipleComponent]
[RequireComponent(typeof(AircraftStats))]
public class AircraftLoadingManifest : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    [Header("Incoming Commercial Cargo")]
    [Tooltip("Number of incoming commercial cargo packages generated for this flight.")]
    [Min(0)]
    [FormerlySerializedAs("initialIncomingBaggageCount")]
    [SerializeField] private int configuredIncomingCommercialCargoCount = 10;

    [Header("Incoming Passenger Baggage")]
    [Tooltip("Runtime count is set from the flight-wide arriving passenger baggage assignment before tug service starts.")]
    [Min(0)]
    [SerializeField] private int configuredIncomingPassengerBaggageCount = 0;

    [Min(0)]
    [FormerlySerializedAs("expectedOutgoingBaggageCount")]
    [SerializeField] private int expectedOutgoingCommercialCargoCount = 10;

    [Header("Incoming Commercial Cargo Runtime Status")]
    [FormerlySerializedAs("totalIncomingBaggage")]
    [SerializeField] private int totalIncomingCommercialCargo;
    [FormerlySerializedAs("remainingIncomingBaggage")]
    [SerializeField] private int remainingIncomingCommercialCargo;
    [FormerlySerializedAs("reservedIncomingBaggage")]
    [SerializeField] private int reservedIncomingCommercialCargo;

    [Header("Incoming Passenger Baggage Runtime Status")]
    [SerializeField] private int totalIncomingPassengerBaggage;
    [SerializeField] private int remainingIncomingPassengerBaggage;
    [SerializeField] private int reservedIncomingPassengerBaggage;

    [Header("Outgoing Cargo and Passenger Baggage Runtime Status")]
    [FormerlySerializedAs("totalOutgoingBaggageLoaded")]
    [SerializeField] private int totalOutgoingLoadPackagesLoaded;
    [FormerlySerializedAs("remainingOutgoingBaggage")]
    [SerializeField] private int remainingOutgoingCommercialCargo;
    [FormerlySerializedAs("reservedOutgoingBaggage")]
    [SerializeField] private int reservedOutgoingLoadPackages;
    [FormerlySerializedAs("remainingPassengerBaggage")]
    [SerializeField] private int remainingOutgoingPassengerBaggage;
    [FormerlySerializedAs("totalCommercialOutgoingBaggageLoaded")]
    [SerializeField] private int totalOutgoingCommercialCargoLoaded;
    [FormerlySerializedAs("reservedCommercialOutgoingBaggage")]
    private int reservedOutgoingCommercialCargo;

    private bool outgoingPackagesWaived;

    private AircraftFlightIdentity flightIdentity;
    private AircraftStats aircraftStats;

    private readonly List<string> incomingCommercialCargoPackageIds =
        new List<string>();

    private readonly HashSet<string> reservedIncomingCommercialCargoPackageIds =
        new HashSet<string>();

    private readonly List<string> incomingPassengerBaggagePackageIds =
        new List<string>();

    private readonly HashSet<string> reservedIncomingPassengerBaggagePackageIds =
        new HashSet<string>();

    private readonly HashSet<string> reservedOutgoingPackageIds =
        new HashSet<string>();

    private readonly HashSet<string> loadedOutgoingPackageIds =
        new HashSet<string>();

    private readonly HashSet<string> passengerBaggagePackageIds =
        new HashSet<string>();

    public int TotalIncomingCommercialCargo => totalIncomingCommercialCargo;
    public int RemainingIncomingCommercialCargo => remainingIncomingCommercialCargo;
    public int ReservedIncomingCommercialCargo => reservedIncomingCommercialCargo;
    public int AvailableIncomingCommercialCargo =>
        remainingIncomingCommercialCargo - reservedIncomingCommercialCargo;

    public int TotalIncomingPassengerBaggage => totalIncomingPassengerBaggage;
    public int RemainingIncomingPassengerBaggage => remainingIncomingPassengerBaggage;
    public int ReservedIncomingPassengerBaggage => reservedIncomingPassengerBaggage;

    public int AvailableIncomingPassengerBaggage =>
        remainingIncomingPassengerBaggage - reservedIncomingPassengerBaggage;

    public int ExpectedOutgoingCommercialCargoCount =>
        expectedOutgoingCommercialCargoCount;

    public int ExpectedOutgoingPassengerBaggageCount =>
        passengerBaggagePackageIds.Count;

    public int ExpectedOutgoingLoadPackageCount =>
        expectedOutgoingCommercialCargoCount + passengerBaggagePackageIds.Count;

    public int TotalOutgoingLoadPackagesLoaded =>
        totalOutgoingLoadPackagesLoaded;

    public int TotalOutgoingCommercialCargoLoaded =>
        totalOutgoingCommercialCargoLoaded;

    public int TotalOutgoingPassengerBaggageLoaded =>
        Mathf.Max(0,
            ExpectedOutgoingPassengerBaggageCount -
            remainingOutgoingPassengerBaggage);

    public int RemainingOutgoingCommercialCargo =>
        remainingOutgoingCommercialCargo;

    public int ReservedOutgoingCommercialCargo =>
        reservedOutgoingCommercialCargo;

    public int ReservedOutgoingPassengerBaggage =>
        Mathf.Max(0,
            reservedOutgoingLoadPackages -
            reservedOutgoingCommercialCargo);

    public int AvailableOutgoingCommercialCargo =>
        Mathf.Max(0,
            remainingOutgoingCommercialCargo -
            reservedOutgoingCommercialCargo);

    public int AvailableOutgoingPassengerBaggage =>
        Mathf.Max(0,
            remainingOutgoingPassengerBaggage -
            ReservedOutgoingPassengerBaggage);

    public int RemainingOutgoingLoadPackages =>
        remainingOutgoingCommercialCargo + remainingOutgoingPassengerBaggage;

    public int RemainingOutgoingPassengerBaggage =>
        remainingOutgoingPassengerBaggage;

    public int ReservedOutgoingLoadPackages =>
        reservedOutgoingLoadPackages;

    public int AvailableOutgoingLoadPackages =>
        RemainingOutgoingLoadPackages - reservedOutgoingLoadPackages;

    public bool IsInitialized { get; private set; }

    public bool HasIncomingCommercialCargoRemaining =>
        remainingIncomingCommercialCargo > 0;

    public bool HasIncomingPassengerBaggageRemaining =>
        remainingIncomingPassengerBaggage > 0;

    public bool HasOutgoingCommercialCargoRemaining =>
        remainingOutgoingCommercialCargo > 0;

    public bool HasOutgoingPassengerBaggageRemaining =>
        remainingOutgoingPassengerBaggage > 0;

    public bool HasOutgoingLoadPackagesRemaining =>
        RemainingOutgoingLoadPackages > 0;

    public bool HasOutgoingPackagesWaived => outgoingPackagesWaived;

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

        incomingCommercialCargoPackageIds.Clear();
        reservedIncomingCommercialCargoPackageIds.Clear();
        incomingPassengerBaggagePackageIds.Clear();
        reservedIncomingPassengerBaggagePackageIds.Clear();
        reservedOutgoingPackageIds.Clear();
        loadedOutgoingPackageIds.Clear();
        passengerBaggagePackageIds.Clear();
        remainingOutgoingPassengerBaggage = 0;
        totalOutgoingCommercialCargoLoaded = 0;
        reservedOutgoingCommercialCargo = 0;

        string operationId = flightIdentity.OperationId;

        RebuildIncomingCommercialCargoPackageIds();
        RebuildIncomingPassengerBaggagePackageIds();

        if (aircraftStats != null)
        {
            aircraftStats.SetIncomingCommercialCargo(
                remainingIncomingCommercialCargo);
            aircraftStats.SetIncomingPassengerBaggage(
                remainingIncomingPassengerBaggage);
        }

        totalOutgoingLoadPackagesLoaded = 0;
        if (aircraftStats != null)
        {
            aircraftStats.SetOutgoingCommercialCargo(0);
            aircraftStats.SetOutgoingPassengerBaggage(0);
        }
        remainingOutgoingCommercialCargo =
            Mathf.Max(0, expectedOutgoingCommercialCargoCount);
        reservedOutgoingLoadPackages = 0;

        IsInitialized = true;

        Log(
            $"{name}: Loading manifest initialized for " +
            $"{flightIdentity.FlightNumber} | " +
            $"Operation: {operationId} | " +
            $"Incoming commercial cargo: {totalIncomingCommercialCargo} | " +
            $"Incoming passenger baggage: {totalIncomingPassengerBaggage} | " +
            $"Expected outgoing commercial cargo: " +
            $"{expectedOutgoingCommercialCargoCount}.",
            this
        );

        return true;
    }

    public int ConfiguredIncomingCommercialCargoCount =>
        configuredIncomingCommercialCargoCount;

    public bool ConfigureIncomingCommercialCargoCount(int count)
    {
        if (reservedIncomingCommercialCargo > 0 ||
            totalIncomingCommercialCargo != remainingIncomingCommercialCargo)
            return false;

        configuredIncomingCommercialCargoCount = Mathf.Max(0, count);
        if (!IsInitialized)
            return true;

        RebuildIncomingCommercialCargoPackageIds();
        if (aircraftStats != null)
            aircraftStats.SetIncomingCommercialCargo(
                remainingIncomingCommercialCargo);
        return true;
    }

    public bool ConfigureIncomingPassengerBaggageCount(int count)
    {
        if (reservedIncomingPassengerBaggage > 0 ||
            totalIncomingPassengerBaggage !=
                remainingIncomingPassengerBaggage)
            return false;

        configuredIncomingPassengerBaggageCount = Mathf.Max(0, count);
        if (!IsInitialized)
            return true;

        RebuildIncomingPassengerBaggagePackageIds();
        if (aircraftStats != null)
            aircraftStats.SetIncomingPassengerBaggage(
                remainingIncomingPassengerBaggage);
        return true;
    }

    private void RebuildIncomingCommercialCargoPackageIds()
    {
        incomingCommercialCargoPackageIds.Clear();
        reservedIncomingCommercialCargoPackageIds.Clear();

        string operationId = flightIdentity != null
            ? flightIdentity.OperationId
            : string.Empty;

        for (int i = 1; i <= configuredIncomingCommercialCargoCount; i++)
        {
            string packageId = $"{operationId}:IN:CC:{i:00}";
            incomingCommercialCargoPackageIds.Add(packageId);
        }

        totalIncomingCommercialCargo = incomingCommercialCargoPackageIds.Count;
        remainingIncomingCommercialCargo = totalIncomingCommercialCargo;
        reservedIncomingCommercialCargo = 0;
    }

    // -----------------------------
    // INCOMING COMMERCIAL CARGO
    // -----------------------------

    public List<string> ReserveIncomingCommercialCargo(int maximumCount)
    {
        List<string> result = new List<string>();

        if (!IsInitialized && !InitializeManifest())
            return result;

        if (maximumCount <= 0)
            return result;

        foreach (string packageId in incomingCommercialCargoPackageIds)
        {
            if (result.Count >= maximumCount)
                break;

            if (reservedIncomingCommercialCargoPackageIds.Contains(packageId))
                continue;

            reservedIncomingCommercialCargoPackageIds.Add(packageId);
            result.Add(packageId);
        }

        reservedIncomingCommercialCargo =
            reservedIncomingCommercialCargoPackageIds.Count;

        return result;
    }

    public bool ConfirmIncomingCommercialCargoTransferred(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId) ||
            !reservedIncomingCommercialCargoPackageIds.Remove(packageId))
            return false;

        if (!incomingCommercialCargoPackageIds.Remove(packageId))
        {
            reservedIncomingCommercialCargoPackageIds.Add(packageId);
            reservedIncomingCommercialCargo =
                reservedIncomingCommercialCargoPackageIds.Count;
            return false;
        }

        remainingIncomingCommercialCargo = incomingCommercialCargoPackageIds.Count;
        reservedIncomingCommercialCargo =
            reservedIncomingCommercialCargoPackageIds.Count;

        if (aircraftStats != null)
            aircraftStats.SetIncomingCommercialCargo(
                remainingIncomingCommercialCargo);

        Log(
            $"{name}: Incoming commercial cargo transferred: {packageId} | " +
            $"Remaining on aircraft: {remainingIncomingCommercialCargo}.",
            this
        );

        return true;
    }

    public bool ReleaseIncomingCommercialCargoReservation(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return false;

        bool released =
            reservedIncomingCommercialCargoPackageIds.Remove(packageId);

        reservedIncomingCommercialCargo =
            reservedIncomingCommercialCargoPackageIds.Count;

        return released;
    }

    private void RebuildIncomingPassengerBaggagePackageIds()
    {
        incomingPassengerBaggagePackageIds.Clear();
        reservedIncomingPassengerBaggagePackageIds.Clear();

        string operationId = flightIdentity != null
            ? flightIdentity.OperationId
            : string.Empty;

        for (int i = 1; i <= configuredIncomingPassengerBaggageCount; i++)
        {
            string packageId = $"{operationId}:IN:PB:{i:00}";
            incomingPassengerBaggagePackageIds.Add(packageId);
        }

        totalIncomingPassengerBaggage =
            incomingPassengerBaggagePackageIds.Count;
        remainingIncomingPassengerBaggage =
            totalIncomingPassengerBaggage;
        reservedIncomingPassengerBaggage = 0;
    }

    // -----------------------------
    // INCOMING PASSENGER BAGGAGE
    // -----------------------------

    public List<string> ReserveIncomingPassengerBaggage(int maximumCount)
    {
        List<string> result = new List<string>();

        if (!IsInitialized && !InitializeManifest())
            return result;

        if (maximumCount <= 0)
            return result;

        foreach (string packageId in incomingPassengerBaggagePackageIds)
        {
            if (result.Count >= maximumCount)
                break;

            if (reservedIncomingPassengerBaggagePackageIds.Contains(packageId))
                continue;

            reservedIncomingPassengerBaggagePackageIds.Add(packageId);
            result.Add(packageId);
        }

        reservedIncomingPassengerBaggage =
            reservedIncomingPassengerBaggagePackageIds.Count;

        return result;
    }

    public bool ConfirmIncomingPassengerBaggageTransferred(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return false;

        if (!reservedIncomingPassengerBaggagePackageIds.Remove(packageId))
            return false;

        if (!incomingPassengerBaggagePackageIds.Remove(packageId))
        {
            reservedIncomingPassengerBaggagePackageIds.Add(packageId);

            reservedIncomingPassengerBaggage =
                reservedIncomingPassengerBaggagePackageIds.Count;

            return false;
        }

        remainingIncomingPassengerBaggage = incomingPassengerBaggagePackageIds.Count;

        if (aircraftStats != null)
            aircraftStats.SetIncomingPassengerBaggage(remainingIncomingPassengerBaggage);

        reservedIncomingPassengerBaggage =
            reservedIncomingPassengerBaggagePackageIds.Count;

        Log(
            $"{name}: Passenger baggage transferred: {packageId} | " +
            $"Remaining on aircraft: {remainingIncomingPassengerBaggage}.",
            this
        );

        return true;
    }

    public bool ReleaseIncomingPassengerBaggageReservation(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return false;

        bool released =
            reservedIncomingPassengerBaggagePackageIds.Remove(packageId);

        reservedIncomingPassengerBaggage =
            reservedIncomingPassengerBaggagePackageIds.Count;

        return released;
    }

    // -----------------------------
    // OUTGOING COMMERCIAL CARGO AND PASSENGER BAGGAGE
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
        if (outgoingPackagesWaived ||
            (!IsInitialized && !InitializeManifest()))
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
        remainingOutgoingPassengerBaggage++;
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

        remainingOutgoingPassengerBaggage =
            Mathf.Max(0, remainingOutgoingPassengerBaggage - 1);
        return true;
    }

    /// <summary>
    /// Waives outgoing packages that have not already been reserved by a tug.
    /// In-flight reservations remain valid and must finish before loading closes.
    /// </summary>
    public bool WaiveUnreservedOutgoingPackages()
    {
        if (!IsInitialized && !InitializeManifest())
            return false;

        outgoingPackagesWaived = true;
        remainingOutgoingCommercialCargo = reservedOutgoingCommercialCargo;
        remainingOutgoingPassengerBaggage = ReservedOutgoingPassengerBaggage;
        reservedOutgoingLoadPackages = reservedOutgoingPackageIds.Count;
        return true;
    }

    public bool TryReserveOutgoingCommercialCargoPackage(
        string packageId,
        string operationId)
    {
        if (passengerBaggagePackageIds.Contains(packageId))
            return false;

        return TryReserveOutgoingLoadPackage(packageId, operationId);
    }

    public bool TryReserveOutgoingPassengerBaggagePackage(
        string packageId,
        string operationId)
    {
        if (!passengerBaggagePackageIds.Contains(packageId))
            return false;

        return TryReserveOutgoingLoadPackage(packageId, operationId);
    }

    public bool TryReserveOutgoingLoadPackage(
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
            ? remainingOutgoingPassengerBaggage
            : remainingOutgoingCommercialCargo;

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
                reservedOutgoingCommercialCargo + 1))
        {
            return false;
        }

        reservedOutgoingPackageIds.Add(packageId);
        if (!isPassengerBaggage)
            reservedOutgoingCommercialCargo++;

        reservedOutgoingLoadPackages =
            reservedOutgoingPackageIds.Count;

        return true;
    }

    public bool ConfirmOutgoingLoadPackageLoaded(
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
            remainingOutgoingPassengerBaggage =
                Mathf.Max(0, remainingOutgoingPassengerBaggage - 1);
            if (aircraftStats != null)
                aircraftStats.SetOutgoingPassengerBaggage(
                    TotalOutgoingPassengerBaggageLoaded);
        }
        else
        {
            remainingOutgoingCommercialCargo =
                Mathf.Max(0, remainingOutgoingCommercialCargo - 1);
            reservedOutgoingCommercialCargo =
                Mathf.Max(0, reservedOutgoingCommercialCargo - 1);
            totalOutgoingCommercialCargoLoaded++;
        }

        totalOutgoingLoadPackagesLoaded =
            loadedOutgoingPackageIds.Count;

        // AircraftStats tracks commercial cargo only. Passenger luggage has
        // independent accounting and does not consume maxCargo.
        if (aircraftStats != null)
            aircraftStats.SetOutgoingCommercialCargo(
                totalOutgoingCommercialCargoLoaded);

        reservedOutgoingLoadPackages =
            reservedOutgoingPackageIds.Count;

        Log(
            $"{name}: Outgoing cargo/passenger baggage loaded: {packageId} | " +
            $"Flight: {operationId} | " +
            $"Loaded: {totalOutgoingLoadPackagesLoaded} | " +
            $"Commercial remaining: {remainingOutgoingCommercialCargo} | " +
            $"Passenger bags remaining: {remainingOutgoingPassengerBaggage}.",
            this
        );

        return true;
    }

    public bool ReleaseOutgoingLoadPackageReservation(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return false;

        bool wasPassengerBaggage =
            passengerBaggagePackageIds.Contains(packageId);
        bool released =
            reservedOutgoingPackageIds.Remove(packageId);

        if (released && !wasPassengerBaggage)
        {
            reservedOutgoingCommercialCargo =
                Mathf.Max(0, reservedOutgoingCommercialCargo - 1);
        }

        reservedOutgoingLoadPackages =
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
