using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Stores arriving passenger luggage after cargo tugs deliver it from a
/// flight's assigned CargoZone. Passengers collect one package each here.
/// </summary>
[DisallowMultipleComponent]
public sealed class BaggageZone : MonoBehaviour
{
    private static readonly List<BaggageZone> activeZones =
        new List<BaggageZone>(8);

    [Header("Passenger Access")]
    [SerializeField] private Transform passengerAccessPoint;

    [Header("Baggage Display")]
    [SerializeField] private Transform baggageAreaPoint;
    [SerializeField] private GameObject suitcasePrefab;
    [SerializeField, Min(0.1f)] private float packageSpacing = 0.65f;
    [SerializeField, Min(1)] private int packagesPerRow = 5;

    private readonly List<CargoPackageData> packages =
        new List<CargoPackageData>(16);

    private int reservedPackageCount;
    private PlacedBuilding building;

    public static IReadOnlyList<BaggageZone> ActiveZones => activeZones;
    public event System.Action PassengerBaggageAvailable;

    public int PassengerBaggageCount => packages.Count;
    public int ReservedPackageCount => reservedPackageCount;
    public int TotalAssignedLoad => packages.Count + reservedPackageCount;

    public PlacedBuilding Building
    {
        get
        {
            if (building == null)
                building = GetComponent<PlacedBuilding>();
            return building;
        }
    }

    public Vector3 PassengerAccessPosition =>
        passengerAccessPoint != null
            ? passengerAccessPoint.position
            : transform.position;

    private void Awake()
    {
        FindZonePoints();
        building = GetComponent<PlacedBuilding>();
    }

    private void OnEnable()
    {
        if (!activeZones.Contains(this))
            activeZones.Add(this);
    }

    private void OnDisable()
    {
        activeZones.Remove(this);

    }

    private void OnValidate()
    {
        FindZonePoints();
        packageSpacing = Mathf.Max(0.1f, packageSpacing);
        packagesPerRow = Mathf.Max(1, packagesPerRow);
    }

    private void FindZonePoints()
    {
        if (passengerAccessPoint == null)
            passengerAccessPoint = FindChildPoint("PassengerAccessPoint");
        if (baggageAreaPoint == null)
            baggageAreaPoint = FindChildPoint("BaggageAreaPoint");
    }

    private Transform FindChildPoint(string pointName)
    {
        Transform[] children = GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < children.Length; i++)
        {
            Transform child = children[i];
            if (child != transform && child.name == pointName)
                return child;
        }

        return null;
    }

    public void ReservePackages(int count)
    {
        reservedPackageCount += Mathf.Max(0, count);

    }

    public void ReleaseReservedPackages(int count)
    {
        reservedPackageCount = Mathf.Max(
            0, reservedPackageCount - Mathf.Max(0, count));

    }

    public bool RegisterPassengerBaggage(CargoPackageData package)
    {
        if (package == null ||
            package.PackageType != CargoPackageType.PassengerBaggage)
            return false;

        if (packages.Contains(package))
            return true;

        if (!package.TransferToBaggageZone(this))
            return false;

        packages.Add(package);
        if (reservedPackageCount > 0)
            reservedPackageCount--;

        // Baggage Claim owns the passenger-luggage visual. The tug and
        // intermediate CargoZone hand-off only transport package data.
        package.SetVisualPrefab(suitcasePrefab);
        PositionPackageVisual(package, packages.Count - 1);

        return true;
    }

    public void NotifyPassengerBaggageAvailable()
    {
        PassengerBaggageAvailable?.Invoke();
    }

    public void UnregisterPassengerBaggage(
        CargoPackageData package,
        bool restoreReservation = false)
    {
        if (package == null || !packages.Remove(package))
            return;

        package.SetDelivered();
        package.ReleaseVisual();
        if (restoreReservation)
            reservedPackageCount++;
    }

    public bool TryCollectPassengerBaggage(string operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId))
            return false;

        for (int i = 0; i < packages.Count; i++)
        {
            CargoPackageData package = packages[i];
            if (package == null ||
                !string.Equals(
                    package.FlightOperationId,
                    operationId,
                    System.StringComparison.Ordinal))
                continue;

            packages.RemoveAt(i);
            package.SetDelivered();
            package.ReleaseVisual();
            RefreshPackageVisualPositions();
            return true;
        }

        return false;
    }

    private void PositionPackageVisual(CargoPackageData package, int index)
    {
        if (package == null || package.Visual == null)
            return;

        Vector3 origin = baggageAreaPoint != null
            ? baggageAreaPoint.position
            : transform.position;

        package.CreateVisualAt(
            origin,
            baggageAreaPoint != null ? baggageAreaPoint.rotation : transform.rotation);

        if (package.Visual == null)
            return;

        package.Visual.transform.SetParent(transform, true);

        int row = index / packagesPerRow;
        int column = index % packagesPerRow;
        float rowWidth = (packagesPerRow - 1) * packageSpacing;
        Vector3 offset = new Vector3(
            column * packageSpacing - rowWidth * 0.5f,
            0.35f + row * 0.35f,
            row * packageSpacing);

        package.Visual.transform.SetPositionAndRotation(
            origin + offset,
            baggageAreaPoint != null
                ? baggageAreaPoint.rotation
                : transform.rotation);
    }

    private void RefreshPackageVisualPositions()
    {
        for (int i = 0; i < packages.Count; i++)
            PositionPackageVisual(packages[i], i);
    }
}
