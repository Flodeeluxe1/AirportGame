
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(AirportCargoVehicleController))]
public class AirportOutgoingPassengerBaggageJob : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    private enum JobState
    {
        Idle,
        DrivingToCargoZone,
        DrivingToAircraftGate,
        WaitingForCargoDoors,
        LoadingBaggage,
        ClosingCargoDoors
    }

    private const float SecondsPerBaggageItem = 30f;

    [Header("Time")]
    [SerializeField] private GameTimeManager gameTimeManager;

    [Header("Runtime Status")]
    [SerializeField] private string jobStatus = "Idle";
    [SerializeField] private string currentOperationId;
    [SerializeField] private string currentRequestKey;
    [SerializeField] private int reservedPackageCount;
    [SerializeField] private int loadedPackageCount;

    [Header("Transfer Timing")]
    [SerializeField] private float phaseElapsedGameSeconds;

    private AirportCargoVehicleController vehicle;
    private AircraftTurnaroundController aircraft;
    private AircraftLoadingManifest manifest;
    private AircraftGate actualGate;
    private CargoZone cargoZone;

    private JobState state = JobState.Idle;

    private readonly List<string> reservedPackageIds =
        new List<string>();

    public bool IsBusy => state != JobState.Idle;
    public string JobStatus => jobStatus;

    private void Awake()
    {
        vehicle = GetComponent<AirportCargoVehicleController>();

        if (gameTimeManager == null)
            gameTimeManager = FindAnyObjectByType<GameTimeManager>();
    }

    public bool BeginOutgoingPassengerBaggageJob(
        AircraftTurnaroundController requestingAircraft,
        AircraftGate assignedActualGate,
        string operationId,
        CargoZone startingZone = null,
        string requestKey = null)
    {
        if (IsBusy)
        {
            LogWarning(
                $"{name}: Cannot start outgoing passenger passenger baggage. " +
                "Another outgoing job is already active.",
                this
            );

            return false;
        }

        if (vehicle == null ||
            requestingAircraft == null ||
            assignedActualGate == null ||
            string.IsNullOrWhiteSpace(operationId))
        {
            LogWarning(
                $"{name}: Outgoing passenger passenger baggage job has missing references.",
                this
            );

            return false;
        }

        if (vehicle.IsMoving || vehicle.CarriedPackageCount > 0)
        {
            LogWarning(
                $"{name}: Vehicle must be stationary and empty " +
                "before starting outgoing passenger passenger baggage loading.",
                this
            );

            return false;
        }

        AircraftFlightIdentity identity =
            requestingAircraft.GetComponent<AircraftFlightIdentity>();

        if (identity == null ||
            !identity.IsInitialized ||
            identity.OperationId != operationId ||
            !identity.HasActualGate ||
            identity.ActualGateStableId != assignedActualGate.StableId)
        {
            LogWarning(
                $"{name}: Outgoing job rejected because the aircraft " +
                "identity or actual gate does not match.",
                this
            );

            return false;
        }

        AircraftLoadingManifest requestedManifest =
            requestingAircraft.LoadingManifest;

        if (requestedManifest == null ||
            !requestedManifest.IsInitialized)
        {
            LogWarning(
                $"{name}: Aircraft loading manifest is unavailable.",
                this
            );

            return false;
        }

        if (!requestedManifest.HasOutgoingLoadPackagesRemaining)
        {
            Log(
                $"{name}: No outgoing passenger passenger baggage remains for {operationId}.",
                this
            );

            return false;
        }

        aircraft = requestingAircraft;
        manifest = requestedManifest;
        actualGate = assignedActualGate;
        currentOperationId = operationId;
        currentRequestKey = string.IsNullOrWhiteSpace(requestKey)
            ? operationId
            : requestKey;

        reservedPackageIds.Clear();
        reservedPackageCount = 0;
        loadedPackageCount = 0;
        phaseElapsedGameSeconds = 0f;

        if (startingZone != null)
        {
            // Chained task: the incoming job has just left this
            // vehicle at the supplied cargo zone.
            if (startingZone.AirportVehicleStopPoint == null ||
                startingZone.CargoAreaPoint == null)
            {
                LogWarning(
                    $"{name}: The supplied starting cargo zone " +
                    "is missing a required stop or cargo-area point.",
                    this
                );

                ResetJob();
                return false;
            }

            cargoZone = startingZone;
            state = JobState.DrivingToCargoZone;
            jobStatus = "Collecting outgoing passenger passenger baggage at cargo zone";

            Log(
                $"{name}: Starting outgoing passenger passenger baggage for {operationId} " +
                $"directly at cargo zone '{cargoZone.name}'. " +
                $"Destination gate: {actualGate.StableId}.",
                this
            );

            CollectAndReservePackages();

            // After initialization, failures are handled by AbortJob
            // and the dispatcher callback.
            return true;
        }

        // Standalone task: find a cargo zone and drive there first.
        if (!TryDriveToCargoZone())
        {
            ResetJob();

            LogWarning(
                $"{name}: No reachable cargo zone was found for " +
                $"{operationId}.",
                this
            );

            return false;
        }

        state = JobState.DrivingToCargoZone;
        jobStatus = "Driving to cargo zone";

        Log(
            $"{name}: Outgoing passenger passenger baggage job started for {operationId}. " +
            $"Destination gate: {actualGate.StableId}.",
            this
        );

        return true;
    }

    private bool TryDriveToCargoZone()
    {
        AirportBaggageDispatcher dispatcher =
            AirportBaggageDispatcher.Instance;
        CargoZone assignedZone = dispatcher != null
            ? dispatcher.GetCargoZoneForOperation(currentOperationId)
            : null;

        if (assignedZone != null)
        {
            if (assignedZone.AirportVehicleStopPoint == null ||
                assignedZone.CargoAreaPoint == null ||
                !vehicle.MoveToCargoZone(assignedZone))
            {
                LogWarning(
                    $"{name}: The cargo zone assigned to {currentOperationId} " +
                    "is unavailable; refusing to collect this aircraft's " +
                    "outgoing passenger passenger baggage from a different zone.",
                    this
                );
                return false;
            }

            cargoZone = assignedZone;
            return true;
        }

        // Compatibility fallback for standalone jobs without an operation
        // cargo-zone assignment.
        List<CargoZone> zones =
            CargoZone.GetZonesSortedByDistance(transform.position);

        foreach (CargoZone zone in zones)
        {
            if (zone == null ||
                zone.AirportVehicleStopPoint == null ||
                zone.CargoAreaPoint == null)
            {
                continue;
            }

            if (vehicle.MoveToCargoZone(zone))
            {
                cargoZone = zone;
                return true;
            }
        }

        return false;
    }

    private void Update()
    {
        if (state == JobState.Idle || vehicle == null)
            return;

        // These phases are driven by in-game time, not vehicle movement.
        if (state == JobState.WaitingForCargoDoors ||
            state == JobState.LoadingBaggage ||
            state == JobState.ClosingCargoDoors)
        {
            UpdateTimedLoadingSequence();
            return;
        }

        if (vehicle.IsMoving)
            return;

        if (vehicle.MovementStatus.StartsWith("Failed:"))
        {
            AbortJob(
                "Vehicle navigation failed: " +
                vehicle.MovementStatus
            );

            return;
        }

        if (vehicle.MovementStatus != "Arrived")
            return;

        switch (state)
        {
            case JobState.DrivingToCargoZone:
                CollectAndReservePackages();
                break;

            case JobState.DrivingToAircraftGate:
                BeginAircraftLoadingSequence();
                break;
        }
    }


private void CollectAndReservePackages()
    {
        if (cargoZone == null)
        {
            AbortJob("The selected cargo zone is no longer available.");
            return;
        }

        int collected = vehicle.CollectOutgoingPackages(
            cargoZone,
            currentOperationId,
            CargoPackageType.PassengerBaggage
        );

        // The selected zone may be empty because road trucks delivered
        // the packages to another zone. Search the other zones before
        // failing the outgoing passenger passenger baggage job.
        if (collected <= 0)
        {
            if (TryDriveToZoneWithAvailablePackages(cargoZone))
            {
                state = JobState.DrivingToCargoZone;
                jobStatus = "Driving to cargo zone with available passenger baggage";

                Log(
                    $"{name}: No matching packages at the current zone. " +
                    $"Searching another cargo zone for flight " +
                    $"{currentOperationId}.",
                    this
                );

                return;
            }

            AbortJob(
                $"No available outgoing packages were found in any other " +
                $"cargo zone for flight {currentOperationId}."
            );

            return;
        }

        // Reserve each collected package in the aircraft manifest.
        // Packages that cannot be reserved are returned to the zone.
        List<CargoPackageData> carriedPackages =
            new List<CargoPackageData>(vehicle.CarriedPackages);

        foreach (CargoPackageData package in carriedPackages)
        {
            if (package == null)
                continue;

            bool reserved = manifest.TryReserveOutgoingPassengerBaggagePackage(
                package.PackageId,
                currentOperationId
            );

            if (reserved)
            {
                reservedPackageIds.Add(package.PackageId);
                continue;
            }

            ReturnPackageToZone(package);

            LogWarning(
                $"{name}: Package '{package.PackageId}' could not be " +
                "reserved in the aircraft manifest and was returned.",
                this
            );
        }

        reservedPackageCount = reservedPackageIds.Count;

        if (reservedPackageCount == 0)
        {
            AbortJob(
                "None of the collected packages could be reserved " +
                "in the aircraft manifest."
            );

            return;
        }

        Transform stopPoint = FindGateStopPoint(actualGate.transform);

        if (stopPoint == null)
        {
            AbortJob(
                $"Gate '{actualGate.name}' has no " +
                "CargoVehicleStopPoint child."
            );

            return;
        }

        jobStatus = "Driving to aircraft gate";

        Log(
            $"{name}: Reserved {reservedPackageCount} outgoing package(s). " +
            $"Driving to actual gate '{actualGate.StableId}'.",
            this
        );

        if (!vehicle.MoveTo(
            stopPoint.position,
            stopPoint,
            actualGate.gameObject))
        {
            AbortJob(
                "Could not calculate a route to the aircraft gate."
            );

            return;
        }

        state = JobState.DrivingToAircraftGate;

        if (AirportBaggageDispatcher.Instance != null)
        {
            AirportBaggageDispatcher.Instance.NotifyOutgoingPackagesReserved(
                vehicle,
                currentRequestKey,
                reservedPackageCount
            );
        }
    }

    private bool TryDriveToZoneWithAvailablePackages(
        CargoZone excludedZone)
    {
        List<CargoZone> zones =
            CargoZone.GetZonesSortedByDistance(transform.position);

        foreach (CargoZone zone in zones)
        {
            if (zone == null || zone == excludedZone)
                continue;

            if (zone.AirportVehicleStopPoint == null ||
                zone.CargoAreaPoint == null)
            {
                continue;
            }

            // Only visit zones that currently have available outgoing
            // packages for this specific aircraft operation.
            int availablePackageCount = 0;
            List<CargoPackageData> zonePackages =
                zone.GetAvailablePackages(
                    CargoDirection.Outgoing,
                    currentOperationId);
            foreach (CargoPackageData zonePackage in zonePackages)
            {
                if (zonePackage != null &&
                    zonePackage.PackageType == CargoPackageType.PassengerBaggage)
                    availablePackageCount++;
            }

            if (availablePackageCount == 0)
                continue;

            if (!vehicle.MoveToCargoZone(zone))
                continue;

            cargoZone = zone;

            Log(
                $"{name}: Found {availablePackageCount} available " +
                $"outgoing package(s) for {currentOperationId} at " +
                $"cargo zone '{zone.name}'.",
                this
            );

            return true;
        }

        return false;
    }


    private void BeginAircraftLoadingSequence()
    {
        if (aircraft == null ||
            manifest == null ||
            actualGate == null)
        {
            AbortJob("Aircraft or manifest references were lost.");
            return;
        }

        AircraftFlightIdentity identity =
            aircraft.GetComponent<AircraftFlightIdentity>();

        if (identity == null ||
            !identity.IsInitialized ||
            identity.OperationId != currentOperationId ||
            !identity.HasActualGate ||
            identity.ActualGateStableId != actualGate.StableId)
        {
            AbortJob(
                "The aircraft identity or actual gate changed " +
                "during the job."
            );

            return;
        }

        if (!aircraft.BeginOutgoingLoadPackageTransfer())
        {
            AbortJob(
                "The aircraft could not begin its outgoing passenger passenger baggage transfer. " +
                "Check that its passenger baggage-loading task is in progress."
            );

            return;
        }

        aircraft.ArriveAtCargoDoors(currentRequestKey);
        phaseElapsedGameSeconds = 0f;
        state = JobState.WaitingForCargoDoors;
        jobStatus = "Waiting for shared aircraft cargo doors";

        Log(
            $"{name}: Arrived at aircraft gate '{actualGate.StableId}'. " +
            "Waiting for the shared cargo doors to open.",
            this
        );
    }

    private void UpdateTimedLoadingSequence()
    {
        if (state == JobState.WaitingForCargoDoors)
        {
            if (aircraft == null || !aircraft.IsCargoDoorOpen)
            {
                return;
            }

            phaseElapsedGameSeconds = 0f;
            state = JobState.LoadingBaggage;
            jobStatus = "Loading outgoing passenger passenger baggage";

            Log(
                $"{name}: Shared cargo doors are open. " +
                "Loading one passenger bag every 30 in-game seconds.",
                this
            );
        }

        phaseElapsedGameSeconds += GameTimeManager.SimulationDeltaTime;

        while (state != JobState.Idle)
        {
            switch (state)
            {
                case JobState.LoadingBaggage:
                    if (reservedPackageIds.Count == 0)
                    {
                        CompleteSharedDoorAccess();
                        if (state == JobState.Idle)
                            return;
                        break;
                    }

                    if (phaseElapsedGameSeconds < SecondsPerBaggageItem)
                        return;

                    phaseElapsedGameSeconds -= SecondsPerBaggageItem;

                    if (!LoadNextPackage())
                        return;

                    if (reservedPackageIds.Count == 0)
                    {
                        CompleteSharedDoorAccess();
                        if (state == JobState.Idle)
                            return;
                    }

                    break;

                case JobState.ClosingCargoDoors:
                    if (aircraft != null &&
                        !aircraft.CanDepartAfterCargoDoorsClose(currentRequestKey))
                    {
                        return;
                    }

                    phaseElapsedGameSeconds = 0f;
                    FinishAircraftLoadingSequence();
                    return;

                default:
                    return;
            }
        }
    }

    private void CompleteSharedDoorAccess()
    {
        bool lastTug = aircraft != null &&
            aircraft.CompleteCargoDoorParticipant(
                currentRequestKey,
                manifest.AvailableOutgoingLoadPackages > 0 ||
                manifest.AvailableIncomingCommercialCargo > 0 ||
                manifest.AvailableIncomingPassengerBaggage > 0
            );

        phaseElapsedGameSeconds = 0f;

        if (lastTug)
        {
            state = JobState.ClosingCargoDoors;
            jobStatus = "Waiting for shared cargo doors to close";

            Log(
                $"{name}: All reserved passenger bags have been loaded. " +
                "This is the last active tug; closing cargo doors.",
                this
            );
        }
        else
        {
            FinishAircraftLoadingSequence();
        }
    }

    private bool LoadNextPackage()
    {
        List<CargoPackageData> carriedPackages =
            new List<CargoPackageData>(vehicle.CarriedPackages);

        CargoPackageData packageToLoad = null;

        foreach (CargoPackageData package in carriedPackages)
        {
            if (package == null)
                continue;

            if (reservedPackageIds.Contains(package.PackageId))
            {
                packageToLoad = package;
                break;
            }
        }

        if (packageToLoad == null)
        {
            AbortJob(
                "A reserved passenger passenger baggage package could not be found " +
                "on the cargo vehicle."
            );

            return false;
        }

        // Confirm the individual passenger bag through the aircraft controller.
        // This updates both the manifest and the outgoing progress counter.
        bool confirmed = aircraft.ConfirmOutgoingLoadPackageTransferred(
            packageToLoad.PackageId,
            currentOperationId
        );

        if (!confirmed)
        {
            AbortJob(
                $"The aircraft manifest rejected package " +
                $"'{packageToLoad.PackageId}'."
            );

            return false;
        }

        // Remove the successfully confirmed passenger bag from the vehicle.
        if (!vehicle.ResolveCarriedPackage(packageToLoad, true))
        {
            AbortJob(
                $"Package '{packageToLoad.PackageId}' was confirmed by " +
                "the manifest but could not be removed from the vehicle."
            );

            return false;
        }

        reservedPackageIds.Remove(packageToLoad.PackageId);
        loadedPackageCount++;
        reservedPackageCount = reservedPackageIds.Count;

        if (AirportBaggageDispatcher.Instance != null)
        {
            AirportBaggageDispatcher.Instance.NotifyOutgoingPassengerBaggagePackageLoaded(
                vehicle,
                currentRequestKey
            );
        }

        Log(
            $"{name}: Loaded outgoing cargo/passenger passenger bag {loadedPackageCount}/" +
            $"{manifest.ExpectedOutgoingPassengerBaggageCount} for " +
            $"{currentOperationId}.",
            this
        );

        return true;
    }

    private void FinishAircraftLoadingSequence()
    {
        if (aircraft == null || manifest == null)
        {
            AbortJob(
                "Aircraft or manifest reference was lost before loading completed."
            );
            return;
        }

        // A tug may only carry part of the flight's outgoing passenger passenger baggage.
        // Completing this trip releases the tug for another collection run;
        // the aircraft loading task completes only after the final passenger bag.
        bool allOutgoingBaggageLoaded =
            !manifest.HasOutgoingPassengerBaggageRemaining;

        if (allOutgoingBaggageLoaded &&
            aircraft.BaggageLoadingStatus !=
                AircraftTurnaroundTaskStatus.Completed &&
            !aircraft.CompleteOutgoingLoadPackageTransfer())
        {
            AbortJob(
                "The aircraft could not complete passenger baggage loading after " +
                "the final outgoing package was transferred."
            );

            return;
        }

        Log(
            $"{name}: Outgoing cargo and passenger passenger baggage trip completed for " +
            $"{currentOperationId}. Loaded this trip: {loadedPackageCount}. " +
            $"Remaining outgoing load packages: {manifest.RemainingOutgoingPassengerBaggage}.",
            this
        );

        jobStatus = allOutgoingBaggageLoaded
            ? "Completed"
            : "Trip completed - more passenger baggage remains";

        string completedOperationId = currentOperationId;
        string completedRequestKey = currentRequestKey;

        ResetJob(keepStatus: true);

        if (AirportBaggageDispatcher.Instance != null)
        {
            AirportBaggageDispatcher.Instance
                .NotifyOutgoingPassengerBaggageRequestCompleted(
                    vehicle,
                    completedOperationId,
                    completedRequestKey
                );
        }

        if (vehicle != null)
        {
            vehicle.BeginReturnHomeIfIdle();
        }
    }

    private void ReturnPackageToZone(CargoPackageData package)
    {
        if (package == null || cargoZone == null)
            return;

        if (manifest != null &&
            !string.IsNullOrWhiteSpace(package.PackageId))
        {
            manifest.ReleaseOutgoingLoadPackageReservation(
                package.PackageId
            );
        }

        vehicle.ResolveCarriedPackage(
            package,
            false,
            cargoZone
        );

        reservedPackageIds.Remove(package.PackageId);
        reservedPackageCount = reservedPackageIds.Count;
    }

    private Transform FindGateStopPoint(Transform gateRoot)
    {
        Transform[] children =
            gateRoot.GetComponentsInChildren<Transform>(true);

        foreach (Transform child in children)
        {
            if (child != gateRoot &&
                child.name == "CargoVehicleStopPoint")
            {
                return child;
            }
        }

        return null;
    }

    private void AbortJob(string reason)
    {
        LogWarning(
            $"{name}: Outgoing passenger passenger baggage job failed. {reason}",
            this
        );

        // Return any cargo still on the tug to the selected zone.
        List<CargoPackageData> carriedPackages =
            new List<CargoPackageData>(vehicle.CarriedPackages);

        foreach (CargoPackageData package in carriedPackages)
        {
            if (package != null)
                ReturnPackageToZone(package);
        }

        // Release any reservations that remain.
        if (manifest != null)
        {
            foreach (string packageId in reservedPackageIds)
            {
                manifest.ReleaseOutgoingLoadPackageReservation(packageId);
            }
        }

        if (aircraft != null)
        {
            aircraft.CancelCargoDoorParticipant(
                currentRequestKey,
                manifest != null &&
                (manifest.AvailableOutgoingLoadPackages > 0 ||
                 manifest.AvailableIncomingCommercialCargo > 0 ||
                 manifest.AvailableIncomingPassengerBaggage > 0)
            );
        }

        reservedPackageIds.Clear();
        jobStatus = "Failed: " + reason;

        string failedOperationId = currentOperationId;
        string failedRequestKey = currentRequestKey;

        ResetJob(keepStatus: true);

        if (AirportBaggageDispatcher.Instance != null &&
            !string.IsNullOrWhiteSpace(failedOperationId))
        {
            AirportBaggageDispatcher.Instance
                .NotifyOutgoingPassengerBaggageAssignmentFailed(
                    vehicle,
                    failedRequestKey,
                    reason
                );
        }
    }

    private void ResetJob(bool keepStatus = false)
    {
        aircraft = null;
        manifest = null;
        actualGate = null;
        cargoZone = null;
        currentOperationId = string.Empty;
        currentRequestKey = string.Empty;

        reservedPackageIds.Clear();
        reservedPackageCount = 0;

        phaseElapsedGameSeconds = 0f;
        state = JobState.Idle;

        if (!keepStatus)
            jobStatus = "Idle";
    }

    private float HorizontalDistanceSquared(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return dx * dx + dz * dz;
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}
