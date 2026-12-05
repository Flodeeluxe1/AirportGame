using System;
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
public class CargoZone : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    private static readonly HashSet<CargoZone> registeredZones =
        new HashSet<CargoZone>();

    private static bool registryInitialized;

    public static IReadOnlyCollection<CargoZone> RegisteredZones
    {
        get
        {
            EnsureRegistryInitialized();
            return registeredZones;
        }
    }

    public static event Action<CargoZone> AvailabilityChanged;
    public static event Action CapacityChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        registeredZones.Clear();
        registryInitialized = false;
        AvailabilityChanged = null;
        CapacityChanged = null;
    }

    private static void EnsureRegistryInitialized()
    {
        if (registryInitialized)
            return;

        registryInitialized = true;

        CargoZone[] existingZones =
            FindObjectsByType<CargoZone>();

        foreach (CargoZone zone in existingZones)
        {
            if (zone != null)
                registeredZones.Add(zone);
        }
    }

    [Header("Zone Points")]
    [SerializeField] private Transform vanStopPoint;
    [SerializeField] private Transform cargoAreaPoint;
    [SerializeField] private Transform airportVehicleStopPoint;

    [Header("Cargo Display")]
    [SerializeField] private GameObject cargoBoxPrefab;
    [Min(0.1f)]
    [SerializeField] private float packageSpacing = 0.6f;
    [Min(1)]
    [SerializeField] private int packagesPerRow = 3;

    [Header("Airline Cargo Capacity")]
    [Tooltip("Maximum number of cargo packages this zone can store at one time.")]
    [Min(0)]
    [SerializeField] private int storageCapacityPackages = 100;

    [Tooltip("Number of cargo packages this zone can process per game hour.")]
    [Min(0f)]
    [SerializeField] private float handlingThroughputPackagesPerHour = 10f;

    public int StorageCapacityPackages => Mathf.Max(0, storageCapacityPackages);
    public float HandlingThroughputPackagesPerHour =>
        Mathf.Max(0f, handlingThroughputPackagesPerHour);

    [Header("Runtime Status")]
    [SerializeField] private int stagedPackageCount;

    private readonly HashSet<CargoPackageData> packages =
        new HashSet<CargoPackageData>();

    [Header("Flight Reservation")]
    [SerializeField] private bool hasFlightReservation;
    [SerializeField] private string reservedForFlightOperationId;

    private PlacedBuilding building;

    public PlacedBuilding Building
    {
        get
        {
            if (building == null)
                building = GetComponent<PlacedBuilding>();

            return building;
        }
    }

    public Transform VanStopPoint => vanStopPoint;

    public Transform CargoAreaPoint => cargoAreaPoint;

    public Transform AirportVehicleStopPoint =>
        airportVehicleStopPoint;

    public int StagedPackageCount => stagedPackageCount;

    public bool HasFlightReservation => hasFlightReservation;

    private void OnEnable()
    {
        registryInitialized = true;

        if (registeredZones.Add(this))
        {
            NotifyAvailabilityChanged();
            CapacityChanged?.Invoke();
        }
    }

    private void OnDisable()
    {
        if (registeredZones.Remove(this))
        {
            NotifyAvailabilityChanged();
            CapacityChanged?.Invoke();
        }
    }

    private void Awake()
    {
        FindZonePoints();
        ValidateZone();
    }

    private void OnValidate()
    {
        FindZonePoints();
        storageCapacityPackages = Mathf.Max(0, storageCapacityPackages);
        handlingThroughputPackagesPerHour =
            Mathf.Max(0f, handlingThroughputPackagesPerHour);
        packageSpacing = Mathf.Max(0.1f, packageSpacing);
        packagesPerRow = Mathf.Max(1, packagesPerRow);
        NotifyAvailabilityChanged();
        CapacityChanged?.Invoke();
    }

    private void FindZonePoints()
    {
        if (vanStopPoint == null)
            vanStopPoint = FindChildPoint("VanStopPoint");

        if (cargoAreaPoint == null)
            cargoAreaPoint = FindChildPoint("CargoAreaPoint");

        if (airportVehicleStopPoint == null)
        {
            airportVehicleStopPoint =
                FindChildPoint("AirportVehicleStopPoint");
        }
    }

    private Transform FindChildPoint(string pointName)
    {
        Transform[] children =
            GetComponentsInChildren<Transform>(true);

        foreach (Transform child in children)
        {
            if (child != transform && child.name == pointName)
                return child;
        }

        return null;
    }

    private void NotifyAvailabilityChanged()
    {
        AvailabilityChanged?.Invoke(this);
    }

    public static List<CargoZone> GetZonesSortedByDistance(Vector3 worldPosition)
    {
        List<CargoZone> zones = new List<CargoZone>(registeredZones);

        zones.Sort((a, b) =>
        {
            if (a == null) return 1;
            if (b == null) return -1;

            Vector3 positionA = a.AirportVehicleStopPoint != null
                ? a.AirportVehicleStopPoint.position
                : a.transform.position;

            Vector3 positionB = b.AirportVehicleStopPoint != null
                ? b.AirportVehicleStopPoint.position
                : b.transform.position;

            return HorizontalDistanceSquared(worldPosition, positionA)
                .CompareTo(HorizontalDistanceSquared(worldPosition, positionB));
        });

        return zones;
    }

    private static float HorizontalDistanceSquared(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return dx * dx + dz * dz;
    }

    private void ValidateZone()
    {
        if (vanStopPoint == null ||
            cargoAreaPoint == null ||
            airportVehicleStopPoint == null)
        {
            LogWarning(
                $"{name}: Cargo zone points are incomplete. " +
                "Required children: VanStopPoint, CargoAreaPoint, " +
                "and AirportVehicleStopPoint.",
                this
            );
            return;
        }

        Log(
            $"{name}: Cargo zone initialized successfully.",
            this
        );
    }

    public bool HasCargoFromOtherFlight(string operationId)
    {
        packages.RemoveWhere(package => package == null);

        string requestedOperationId = operationId ?? string.Empty;

        foreach (CargoPackageData package in packages)
        {
            // Only packages physically staged in this zone should reserve
            // it for a flight. In-transit or delivered package references
            // must not make an otherwise empty zone unavailable.
            if (package.State != CargoPackageState.Staged)
                continue;

            if (package.FlightOperationId != requestedOperationId)
                return true;
        }

        return false;
    }

    public bool IsAvailableForFlight(string operationId)
    {
        string requestedOperationId = operationId ?? string.Empty;

        if (hasFlightReservation &&
            reservedForFlightOperationId != requestedOperationId)
        {
            return false;
        }

        return !HasCargoFromOtherFlight(requestedOperationId);
    }

    public bool TryReserveForFlight(string operationId)
    {
        string requestedOperationId = operationId ?? string.Empty;

        if (!IsAvailableForFlight(requestedOperationId))
            return false;

        hasFlightReservation = true;
        reservedForFlightOperationId = requestedOperationId;
        NotifyAvailabilityChanged();
        return true;
    }

    public void ReleaseFlightReservation(string operationId)
    {
        string requestedOperationId = operationId ?? string.Empty;

        if (!hasFlightReservation ||
            reservedForFlightOperationId != requestedOperationId)
        {
            return;
        }

        hasFlightReservation = false;
        reservedForFlightOperationId = string.Empty;
        NotifyAvailabilityChanged();
    }

    public bool RegisterPackage(CargoPackageData package)
    {
        if (package == null)
            return false;

        if (!IsAvailableForFlight(package.FlightOperationId))
        {
            LogWarning(
                $"{name}: Rejected package '{package.PackageId}' because " +
                "the cargo zone is reserved for or occupied by another flight.",
                this
            );

            return false;
        }

        if (!packages.Add(package))
            return true;

        RefreshPackageCount();

        // CargoZone owns commercial-cargo presentation. Passenger baggage
        // keeps its suitcase visual (if any) until it reaches BaggageZone.
        if (package.PackageType == CargoPackageType.CommercialCargo)
            package.SetVisualPrefab(cargoBoxPrefab);

        int displayIndex = Mathf.Max(0, stagedPackageCount - 1);
        if (package.PackageType == CargoPackageType.CommercialCargo ||
            package.Visual != null)
        {
            package.CreateVisualAt(
                GetPackageVisualPosition(displayIndex),
                cargoAreaPoint != null ? cargoAreaPoint.rotation : transform.rotation);

            if (package.Visual != null)
                package.Visual.transform.SetParent(transform, true);
        }

        NotifyAvailabilityChanged();
        return true;
    }

    public void UnregisterPackage(CargoPackageData package)
    {
        if (package == null)
            return;

        if (!packages.Remove(package))
            return;

        RefreshPackageCount();
        NotifyAvailabilityChanged();
    }

    public int CountAvailablePackages(
        CargoDirection direction,
        string flightOperationId = null)
    {
        int count = 0;

        foreach (CargoPackageData package in packages)
        {
            if (package == null ||
                !package.IsAvailableForCollection ||
                package.Direction != direction ||
                (direction == CargoDirection.Incoming &&
                 package.PackageType == CargoPackageType.PassengerBaggage))
            {
                continue;
            }

            if (direction == CargoDirection.Outgoing &&
                !package.IsForFlight(flightOperationId))
            {
                continue;
            }

            count++;
        }

        return count;
    }

    public bool HasAvailablePackages(
        CargoDirection direction,
        string flightOperationId = null)
    {
        return CountAvailablePackages(direction, flightOperationId) > 0;
    }

    public bool TryGetFirstAvailablePackage(
        CargoDirection direction,
        out CargoPackageData firstPackage,
        string flightOperationId = null)
    {
        foreach (CargoPackageData package in packages)
        {
            if (package == null ||
                !package.IsAvailableForCollection ||
                package.Direction != direction ||
                (direction == CargoDirection.Incoming &&
                 package.PackageType == CargoPackageType.PassengerBaggage))
            {
                continue;
            }

            if (direction == CargoDirection.Outgoing &&
                !package.IsForFlight(flightOperationId))
            {
                continue;
            }

            firstPackage = package;
            return true;
        }

        firstPackage = null;
        return false;
    }

    public List<CargoPackageData> GetAvailablePackages(
        CargoDirection direction,
        string flightOperationId = null)
    {
        List<CargoPackageData> result =
            new List<CargoPackageData>();

        foreach (CargoPackageData package in packages)
        {
            if (package == null ||
                !package.IsAvailableForCollection ||
                package.Direction != direction ||
                (direction == CargoDirection.Incoming &&
                 package.PackageType == CargoPackageType.PassengerBaggage))
            {
                continue;
            }

            if (direction == CargoDirection.Outgoing &&
                !package.IsForFlight(flightOperationId))
            {
                continue;
            }

            result.Add(package);
        }

        return result;
    }

    public GameObject SpawnVisualOnlyCargoBox(int displayIndex)
    {
        if (cargoBoxPrefab == null || cargoAreaPoint == null)
            return null;

        GameObject instance = Instantiate(
            cargoBoxPrefab,
            GetPackageVisualPosition(displayIndex),
            cargoAreaPoint.rotation,
            transform);

        return instance;
    }

    private Vector3 GetPackageVisualPosition(int index)
    {
        Vector3 origin = cargoAreaPoint != null
            ? cargoAreaPoint.position
            : transform.position;

        int columns = Mathf.Max(1, packagesPerRow);
        int row = index / columns;
        int column = index % columns;
        float rowWidth = (columns - 1) * packageSpacing;

        Vector3 offset = new Vector3(
            column * packageSpacing - rowWidth * 0.5f,
            0.35f + row * 0.35f,
            row * packageSpacing);

        return origin + offset;
    }

    private void RefreshPackageCount()
    {
        packages.RemoveWhere(package => package == null);

        int count = 0;

        foreach (CargoPackageData package in packages)
        {
            if (package.State == CargoPackageState.Staged)
                count++;
        }

        stagedPackageCount = count;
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