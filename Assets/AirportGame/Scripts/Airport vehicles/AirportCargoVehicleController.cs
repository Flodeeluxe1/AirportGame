using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(AirportGroundVehicleMovement))]
public class AirportCargoVehicleController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    [Header("Movement Component")]
    [SerializeField]
    private AirportGroundVehicleMovement groundVehicleMovement;

    [Header("Cargo Tug")]
    [SerializeField]
    private GuidedCargoTrailerFollower trailerFollower;

    [Header("Home Return")]
    [Tooltip("The live CargoTugLot transform that spawned this vehicle.")]
    [SerializeField] private Transform homeSpawnPoint;


    [Tooltip("The tug's original spawn offset relative to the lot.")]
    [SerializeField] private Vector3 homeSpawnOffset;

    [Tooltip("World-space height used for the tug's home position.")]
    [SerializeField] private float homeSpawnHeight = 0.23f;

    [SerializeField] private bool isReturningHome;

    [Header("Cargo Zone Navigation Test")]
    [SerializeField] private CargoZone cargoZoneTestTarget;
    [SerializeField] private bool testCargoZoneOnPlay = true;

    [Header("Cargo Collection Test")]
    [SerializeField] private bool testCollectionOnArrival = true;
    [SerializeField] private string testFlightOperationId = "0:AB109";

    [Header("Runtime Status")]
    [SerializeField] private int carriedPackageCount;

    private readonly List<CargoPackageData> carriedPackages =
        new List<CargoPackageData>();

    private bool testCollectionAttempted;
    private Vector3 lastHomeTarget;

    public bool IsMoving =>
        groundVehicleMovement != null &&
        groundVehicleMovement.IsMoving;

    public string MovementStatus =>
        groundVehicleMovement != null
            ? groundVehicleMovement.MovementStatus
            : "Failed: AirportGroundVehicleMovement is missing.";

    public bool IsReturningHome => isReturningHome;

    public int CarriedPackageCount => carriedPackages.Count;

    public int MaximumCargoCapacity =>
        trailerFollower != null ? trailerFollower.TotalCargoCapacity : 0;

    public int AvailableCargoCapacity =>
        Mathf.Max(0, MaximumCargoCapacity - carriedPackages.Count);

    public IReadOnlyList<CargoPackageData> CarriedPackages =>
        carriedPackages;

    private void Awake()
    {
        if (groundVehicleMovement == null)
        {
            groundVehicleMovement =
                GetComponent<AirportGroundVehicleMovement>();
        }

        if (groundVehicleMovement == null)
        {
            LogError(
                $"{name}: AirportGroundVehicleMovement is missing. " +
                "Add it to the cargo tug prefab.",
                this);
        }
        else if (homeSpawnPoint != null)
        {
            groundVehicleMovement.SetHomeArea(homeSpawnPoint);
        }

        if (trailerFollower == null)
            trailerFollower = GetComponent<GuidedCargoTrailerFollower>();

        RefreshCarriedPackageCount();
    }

    private void Start()
    {
        if (!testCargoZoneOnPlay)
            return;

        if (cargoZoneTestTarget == null)
        {
            LogWarning(
                $"{name}: Assign a Cargo Zone Test Target in the Inspector.",
                this);
            return;
        }

        MoveToCargoZone(cargoZoneTestTarget);
    }

    private void Update()
    {
        UpdateHomeReturnTarget();

        if (!IsMoving &&
            testCollectionOnArrival &&
            !testCollectionAttempted &&
            MovementStatus == "Arrived")
        {
            testCollectionAttempted = true;

            int collected = CollectOutgoingPackages(
                cargoZoneTestTarget,
                testFlightOperationId);

            Log(
                $"{name}: Collection test finished. " +
                $"Collected: {collected}, " +
                $"carried: {CarriedPackageCount}/{MaximumCargoCapacity}, " +
                $"remaining capacity: {AvailableCargoCapacity}.",
                this);
        }
    }

    // ---------------------------------------------------------------------
    // Home return
    // ---------------------------------------------------------------------

    /// <summary>
    /// Called by CargoTugLotSpawner to store the live home transform.
    /// </summary>
    public void SetHomeSpawnPoint(
        Transform spawnPoint,
        Vector3 localOffset,
        float worldHeight)
    {
        homeSpawnPoint = spawnPoint;
        homeSpawnOffset = localOffset;
        homeSpawnHeight = worldHeight;

        if (groundVehicleMovement == null)
        {
            groundVehicleMovement =
                GetComponent<AirportGroundVehicleMovement>();
        }

        if (groundVehicleMovement != null)
            groundVehicleMovement.SetHomeArea(spawnPoint);

        Log(
            $"{name}: Home spawn point set to " +
            $"{(spawnPoint != null ? spawnPoint.name : "None")}.",
            this);
    }

    /// <summary>
    /// Starts a return journey if the vehicle has no active assignment
    /// or baggage job and is not carrying packages.
    /// </summary>
    public bool BeginReturnHomeIfIdle()
    {
        if (homeSpawnPoint == null)
        {
            LogWarning(
                $"{name}: Cannot return home because no home spawn point " +
                "has been assigned.",
                this);
            return false;
        }

        AirportCargoVehicleDispatcherRegistration registration =
            GetComponent<AirportCargoVehicleDispatcherRegistration>();

        if (registration != null && registration.HasActiveAssignment)
            return false;

        AirportIncomingPassengerBaggageJob incomingJob =
            GetComponent<AirportIncomingPassengerBaggageJob>();

        AirportIncomingCommercialCargoJob incomingCommercialCargoJob =
            GetComponent<AirportIncomingCommercialCargoJob>();

        AirportOutgoingCommercialCargoJob outgoingCommercialJob =
            GetComponent<AirportOutgoingCommercialCargoJob>();

        AirportOutgoingPassengerBaggageJob outgoingPassengerJob =
            GetComponent<AirportOutgoingPassengerBaggageJob>();

        if ((incomingJob != null && incomingJob.IsBusy) ||
            (incomingCommercialCargoJob != null && incomingCommercialCargoJob.IsBusy) ||
            (outgoingCommercialJob != null && outgoingCommercialJob.IsBusy) ||
            (outgoingPassengerJob != null && outgoingPassengerJob.IsBusy))
        {
            return false;
        }

        if (IsMoving || carriedPackages.Count > 0)
            return false;

        if (groundVehicleMovement == null)
            return false;

        Vector3 target = GetCurrentHomeTarget();
        lastHomeTarget = target;

        isReturningHome = true;

        if (!PrepareTrailerChainForMovement())
        {
            isReturningHome = false;
            return false;
        }

        bool routeStarted = groundVehicleMovement.MoveTo(target);

        if (!routeStarted)
        {
            isReturningHome = false;
            CancelPreparedTrailerChain();
            return false;
        }

        Log(
            $"{name}: Returning to cargo tug lot '{homeSpawnPoint.name}' " +
            $"at {target}.",
            this);

        return true;
    }

    [ContextMenu("Recalculate Last Route")]
    public void RecalculateLastRoute()
    {
        if (groundVehicleMovement == null)
            return;

        if (IsMoving)
        {
            LogWarning(
                $"{name}: Cannot recalculate while the vehicle is moving. " +
                "Stop the vehicle first.",
                this);
            return;
        }

        bool routeStarted =
            groundVehicleMovement.RecalculateLastRoute();

        if (!routeStarted && isReturningHome)
            isReturningHome = false;
    }

    public void CancelReturnHome()
    {
        if (!isReturningHome)
            return;

        isReturningHome = false;

        Log(
            $"{name}: Return-home journey cancelled for a new assignment.",
            this);
    }

    private Vector3 GetCurrentHomeTarget()
    {
        Vector3 target =
            homeSpawnPoint.position +
            homeSpawnPoint.rotation * homeSpawnOffset;

        target.y = homeSpawnHeight;
        return target;
    }

    private void UpdateHomeReturnTarget()
    {
        if (!isReturningHome)
            return;

        if (homeSpawnPoint == null)
        {
            isReturningHome = false;
            return;
        }

        AirportCargoVehicleDispatcherRegistration registration =
            GetComponent<AirportCargoVehicleDispatcherRegistration>();

        if (registration != null && registration.HasActiveAssignment)
        {
            CancelReturnHome();
            return;
        }

        if (!IsMoving)
        {
            if (MovementStatus == "Arrived")
            {
                isReturningHome = false;

                Log(
                    $"{name}: Returned to the cargo tug lot.",
                    this);
            }

            return;
        }

        Vector3 currentTarget = GetCurrentHomeTarget();

        if (Vector3.Distance(currentTarget, lastHomeTarget) > 0.1f)
        {
            lastHomeTarget = currentTarget;

            if (groundVehicleMovement == null)
            {
                isReturningHome = false;
                return;
            }

            bool routeStarted =
                groundVehicleMovement.MoveTo(currentTarget);

            if (!routeStarted)
            {
                isReturningHome = false;

                LogWarning(
                    $"{name}: Could not recalculate the return route " +
                    "after the cargo tug lot moved.",
                    this);
            }
        }
    }

    // ---------------------------------------------------------------------
    // Movement interface
    // ---------------------------------------------------------------------

    /// <summary>
    /// Normal movement with an optional final facing transform.
    /// Kept for compatibility with existing cargo-tug callers.
    /// </summary>
    public bool MoveTo(
        Vector3 worldDestination,
        Transform facingTransform = null)
    {
        if (groundVehicleMovement == null)
            return ReportMissingMovementComponent();

        isReturningHome = false;

        if (!PrepareTrailerChainForMovement())
            return false;

        bool routeStarted = groundVehicleMovement.MoveTo(
            worldDestination,
            facingTransform);

        if (!routeStarted)
            CancelPreparedTrailerChain();

        return routeStarted;
    }

    /// <summary>
    /// Movement to a specific gate. The movement component permits
    /// only that gate's obstacle footprint for this route.
    /// </summary>
    public bool MoveTo(
        Vector3 worldDestination,
        GameObject destinationGate)
    {
        if (groundVehicleMovement == null)
            return ReportMissingMovementComponent();

        isReturningHome = false;

        if (!PrepareTrailerChainForMovement())
            return false;

        bool routeStarted = groundVehicleMovement.MoveTo(
            worldDestination,
            destinationGate);

        if (!routeStarted)
            CancelPreparedTrailerChain();

        return routeStarted;
    }

    /// <summary>
    /// Movement with both a final facing transform and a permitted gate.
    /// </summary>
    public bool MoveTo(
        Vector3 worldDestination,
        Transform facingTransform,
        GameObject destinationGate)
    {
        if (groundVehicleMovement == null)
            return ReportMissingMovementComponent();

        isReturningHome = false;

        if (!PrepareTrailerChainForMovement())
            return false;

        bool routeStarted = groundVehicleMovement.MoveTo(
            worldDestination,
            facingTransform,
            destinationGate);

        if (!routeStarted)
            CancelPreparedTrailerChain();

        return routeStarted;
    }

    public void StopMovement()
    {
        if (groundVehicleMovement != null)
            groundVehicleMovement.StopMovement();

        isReturningHome = false;
    }

    private bool PrepareTrailerChainForMovement()
    {
        AirportCargoVehicleDispatcherRegistration registration =
            GetComponent<AirportCargoVehicleDispatcherRegistration>();

        return registration == null ||
               registration.PrepareTrailerChainForMovement();
    }

    private void CancelPreparedTrailerChain()
    {
        AirportCargoVehicleDispatcherRegistration registration =
            GetComponent<AirportCargoVehicleDispatcherRegistration>();

        registration?.CancelPreparedTrailerChain();
    }

    private bool ReportMissingMovementComponent()
    {
        LogError(
            $"{name}: Cannot move because AirportGroundVehicleMovement " +
            "is missing.",
            this);

        return false;
    }

    // ---------------------------------------------------------------------
    // Cargo zone navigation
    // ---------------------------------------------------------------------

    public bool MoveToCargoZone(CargoZone zone)
    {
        if (zone == null)
        {
            LogWarning(
                $"{name}: Cannot move to cargo zone: the zone reference is missing.",
                this);
            return false;
        }

        if (zone.AirportVehicleStopPoint == null)
        {
            LogWarning(
                $"Cargo zone '{zone.name}' has no AirportVehicleStopPoint.",
                this);
            return false;
        }

        Transform stopPoint = zone.AirportVehicleStopPoint;
        PlacedBuilding placedBuilding = zone.GetComponent<PlacedBuilding>();
        GridManager grid = FindAnyObjectByType<GridManager>();

        string targetCell = grid != null
            ? grid.WorldToGrid(stopPoint.position).ToString()
            : "GridManager not found";

        Log(
            $"{name}: CARGO ZONE ROUTE DIAGNOSTICS\n" +
            $"Zone: {zone.name} (ID: {zone.gameObject.GetEntityId()})\n" +
            $"Zone parent: {(zone.transform.parent != null ? zone.transform.parent.name : "None")}\n" +
            $"PlacedBuilding on zone: {placedBuilding != null}\n" +
            $"Zone.Building matches component: {zone.Building == placedBuilding}\n" +
            $"Stop point: {stopPoint.name}\n" +
            $"Stop point parent: {stopPoint.parent?.name ?? "None"}\n" +
            $"Stop point world position: {stopPoint.position}\n" +
            $"Stop point grid cell: {targetCell}\n" +
            $"Tug position: {transform.position}",
            this);

        Log(
            $"{name}: Navigating to cargo zone '{zone.name}'.",
            this);

        return MoveTo(
            stopPoint.position,
            zone.gameObject);
    }

    // ---------------------------------------------------------------------
    // Cargo collection
    // ---------------------------------------------------------------------

    public int CollectOutgoingPackages(
        CargoZone zone,
        string flightOperationId)
    {
        return CollectOutgoingPackages(
            zone, flightOperationId, null);
    }

    public int CollectOutgoingPackages(
        CargoZone zone,
        string flightOperationId,
        CargoPackageType? requiredPackageType)
    {
        if (zone == null)
        {
            LogWarning(
                $"{name}: Cannot collect cargo because the zone is missing.",
                this);
            return 0;
        }

        if (string.IsNullOrWhiteSpace(flightOperationId))
        {
            LogWarning(
                $"{name}: Cannot collect cargo without a flight operation ID.",
                this);
            return 0;
        }

        int freeCapacity = AvailableCargoCapacity;

        if (freeCapacity <= 0)
        {
            Log(
                $"{name}: Cargo capacity is full " +
                $"({CarriedPackageCount}/{MaximumCargoCapacity}).",
                this);
            return 0;
        }

        List<CargoPackageData> availablePackages =
            zone.GetAvailablePackages(
                CargoDirection.Outgoing,
                flightOperationId);

        int collected = 0;

        foreach (CargoPackageData package in availablePackages)
        {
            if (collected >= freeCapacity)
                break;

            if (package == null ||
                (requiredPackageType.HasValue &&
                 package.PackageType != requiredPackageType.Value) ||
                !package.TryReserve())
                continue;

            zone.UnregisterPackage(package);
            package.SetInTransit();
            package.ReleaseVisual();
            carriedPackages.Add(package);
            collected++;
        }

        RefreshCarriedPackageCount();

        Log(
            $"{name}: Collected {collected} package(s) for flight " +
            $"{flightOperationId} from zone '{zone.name}'. " +
            $"Vehicle load: {CarriedPackageCount}/{MaximumCargoCapacity}.",
            this);

        return collected;
    }

    private void RefreshCarriedPackageCount()
    {
        carriedPackages.RemoveAll(package => package == null);
        carriedPackageCount = carriedPackages.Count;
    }

    // ---------------------------------------------------------------------
    // Cargo delivery and package resolution
    // ---------------------------------------------------------------------

    public bool ResolveCarriedPackage(
        CargoPackageData package,
        bool delivered,
        CargoZone returnZone = null)
    {
        if (package == null || !carriedPackages.Contains(package))
            return false;

        if (delivered)
        {
            package.SetDelivered();
            package.ReleaseVisual();
            carriedPackages.Remove(package);
        }
        else
        {
            if (returnZone == null ||
                returnZone.CargoAreaPoint == null)
            {
                return false;
            }

            package.ReturnToZone(returnZone);

            if (!package.CreateVisualAt(
                    returnZone.CargoAreaPoint.position,
                    returnZone.CargoAreaPoint.rotation))
            {
                LogWarning(
                    $"{name}: Could not recreate the visual for cargo " +
                    $"package '{package.PackageId}' when returning it to " +
                    $"zone '{returnZone.name}'.",
                    this);
                return false;
            }

            if (!returnZone.RegisterPackage(package))
            {
                package.ReleaseVisual();
                return false;
            }

            carriedPackages.Remove(package);
        }

        RefreshCarriedPackageCount();
        return true;
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}