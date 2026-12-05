using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Creates checked-baggage package records and optional suitcase visuals at
/// check-in. At flight check-in closure, matching packages are staged directly
/// in that flight's assigned cargo zone.
/// </summary>
[DisallowMultipleComponent]
public sealed class CheckinLuggageVisualDropOff : MonoBehaviour
{
    [Header("Visual")]
    [SerializeField] private GameObject suitcasePrefab;

    [Header("Platform Layout")]
    [Min(0.1f)]
    [SerializeField] private float platformWidth = 1.2f;
    [Min(0.1f)]
    [SerializeField] private float platformDepth = 0.8f;
    [Min(0.05f)]
    [SerializeField] private float suitcaseSpacing = 0.3f;
    [Min(0.05f)]
    [SerializeField] private float suitcaseHeight = 0.22f;
    [Range(0f, 25f)]
    [SerializeField] private float randomYawDegrees = 12f;

    private readonly HashSet<string> spawnedPassengerIds =
        new HashSet<string>();
    private readonly List<CargoPackageData> stagedPackages =
        new List<CargoPackageData>();

    private bool warnedMissingPrefab;

    public int VisibleSuitcaseCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < stagedPackages.Count; i++)
            {
                if (stagedPackages[i] != null &&
                    stagedPackages[i].Visual != null)
                    count++;
            }

            return count;
        }
    }

    /// <summary>
    /// Records one checked bag per successful passenger handover. The logical
    /// package is retained even when no suitcase visual prefab is assigned.
    /// </summary>
    public bool TrySpawnForPassenger(AirlinePassengerAgent passenger)
    {
        if (passenger == null ||
            string.IsNullOrWhiteSpace(passenger.FlightOperationId))
        {
            return false;
        }

        string passengerEntityId = passenger.GetEntityId().ToString();
        if (spawnedPassengerIds.Contains(passengerEntityId))
            return true;

        string operationId = passenger.FlightOperationId;
        string packageId =
            operationId + ":PAXBAG:" + passengerEntityId;

        CargoPackageData package = new CargoPackageData(
            packageId,
            CargoDirection.Outgoing,
            CargoPackageState.Staged,
            operationId,
            null,
            CargoPackageType.PassengerBaggage);

        package.SetVisualPrefab(suitcasePrefab);

        if (suitcasePrefab != null)
        {
            int index = stagedPackages.Count;
            int columns = Mathf.Max(
                1,
                Mathf.FloorToInt(platformWidth / suitcaseSpacing));
            int rows = Mathf.Max(
                1,
                Mathf.FloorToInt(platformDepth / suitcaseSpacing));
            int slotsPerLayer = columns * rows;

            int layer = index / slotsPerLayer;
            int slotOnLayer = index % slotsPerLayer;
            int column = slotOnLayer % columns;
            int row = slotOnLayer / columns;

            float usedWidth = (columns - 1) * suitcaseSpacing;
            float usedDepth = (rows - 1) * suitcaseSpacing;
            float localX = column * suitcaseSpacing - usedWidth * 0.5f;
            float localZ = row * suitcaseSpacing - usedDepth * 0.5f;
            float localY = layer * suitcaseHeight;

            Vector3 position = transform.TransformPoint(
                new Vector3(localX, localY, localZ));

            float yaw = randomYawDegrees > 0f
                ? Random.Range(-randomYawDegrees, randomYawDegrees)
                : 0f;
            Quaternion rotation =
                transform.rotation * Quaternion.Euler(0f, yaw, 0f);

            if (!package.CreateVisualAt(position, rotation))
            {
                if (!warnedMissingPrefab)
                {
                    warnedMissingPrefab = true;
                    Debug.LogWarning(
                        $"{name}: Could not create the checked-baggage visual.",
                        this);
                }
            }
            else if (package.Visual != null)
            {
                package.Visual.transform.SetParent(transform, true);
            }
        }
        else if (!warnedMissingPrefab)
        {
            warnedMissingPrefab = true;
            Debug.LogWarning(
                $"{name}: Assign a suitcase visual prefab to " +
                $"{nameof(CheckinLuggageVisualDropOff)}. Checked bags will " +
                "still be tracked and transferred without visuals.",
                this);
        }

        stagedPackages.Add(package);
        spawnedPassengerIds.Add(passengerEntityId);
        return true;
    }

    /// <summary>
    /// Transfers every checked bag for one flight from all check-in platforms
    /// to its assigned cargo zone. Other flights' packages remain untouched.
    /// </summary>
    public static int TransferFlightBaggageToCargoZone(
        string operationId,
        CargoZone cargoZone,
        AircraftLoadingManifest aircraftManifest)
    {
        if (string.IsNullOrWhiteSpace(operationId) ||
            cargoZone == null ||
            cargoZone.CargoAreaPoint == null ||
            aircraftManifest == null)
        {
            return 0;
        }

        CheckinLuggageVisualDropOff[] dropOffs =
            FindObjectsByType<CheckinLuggageVisualDropOff>();

        int transferred = 0;
        for (int i = 0; i < dropOffs.Length; i++)
        {
            CheckinLuggageVisualDropOff dropOff = dropOffs[i];
            if (dropOff != null)
            {
                transferred += dropOff.TransferFlightPackages(
                    operationId,
                    cargoZone,
                    aircraftManifest);
            }
        }

        return transferred;
    }

    private int TransferFlightPackages(
        string operationId,
        CargoZone cargoZone,
        AircraftLoadingManifest aircraftManifest)
    {
        int transferred = 0;
        int zoneSlot = cargoZone.StagedPackageCount;

        for (int i = stagedPackages.Count - 1; i >= 0; i--)
        {
            CargoPackageData package = stagedPackages[i];
            if (package == null)
            {
                stagedPackages.RemoveAt(i);
                continue;
            }

            if (package.FlightOperationId != operationId)
                continue;

            string packageId = package.PackageId;
            if (!aircraftManifest.RegisterPassengerBaggage(
                    packageId,
                    operationId))
            {
                continue;
            }

            CargoPackage visual = package.Visual;
            if (visual != null)
            {
                visual.Initialize(
                    packageId,
                    CargoDirection.Outgoing,
                    operationId,
                    cargoZone,
                    CargoPackageType.PassengerBaggage);
            }
            else
            {
                package.Initialize(
                    packageId,
                    CargoDirection.Outgoing,
                    CargoPackageState.Staged,
                    operationId,
                    cargoZone,
                    CargoPackageType.PassengerBaggage);
            }

            if (!cargoZone.RegisterPackage(package))
            {
                aircraftManifest.UnregisterPassengerBaggage(packageId);

                if (visual != null)
                {
                    visual.Initialize(
                        packageId,
                        CargoDirection.Outgoing,
                        operationId,
                        null,
                        CargoPackageType.PassengerBaggage);
                }
                else
                {
                    package.Initialize(
                        packageId,
                        CargoDirection.Outgoing,
                        CargoPackageState.Staged,
                        operationId,
                        null,
                        CargoPackageType.PassengerBaggage);
                }

                continue;
            }

            if (package.Visual != null)
            {
                const int columns = 5;
                const int rows = 4;
                const float spacing = 0.32f;
                const float layerHeight = 0.24f;

                int slot = zoneSlot++;
                Vector3 localOffset = new Vector3(
                    (slot % columns) * spacing,
                    (slot / (columns * rows)) * layerHeight,
                    ((slot / columns) % rows) * spacing);

                Transform area = cargoZone.CargoAreaPoint;
                package.Visual.transform.SetParent(cargoZone.transform, true);
                package.Visual.transform.SetPositionAndRotation(
                    area.TransformPoint(localOffset),
                    area.rotation);
            }

            stagedPackages.RemoveAt(i);
            transferred++;
        }

        return transferred;
    }

    public void ClearVisuals()
    {
        for (int i = 0; i < stagedPackages.Count; i++)
        {
            if (stagedPackages[i] != null)
                stagedPackages[i].ReleaseVisual();
        }

        stagedPackages.Clear();
        spawnedPassengerIds.Clear();
    }

    private void OnDestroy()
    {
        ClearVisuals();
    }
}
