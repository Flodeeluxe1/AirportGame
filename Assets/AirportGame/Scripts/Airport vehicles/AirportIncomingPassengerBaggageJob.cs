
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(AirportCargoVehicleController))]
public class AirportIncomingPassengerBaggageJob : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    private enum JobState
    {
        Idle,
        WaitingForCargoDoors,
        TransferringBaggage,
        ClosingCargoDoors,
        DrivingToCargoZone
    }

    private const float SecondsPerPassengerBaggageItem = 30f;

    [Header("References")]
    [SerializeField] private GameObject cargoBoxPrefab;
    [SerializeField] private GameTimeManager gameTimeManager;

    [Header("Runtime Status")]
    [SerializeField] private string currentOperationId;
    [SerializeField] private string currentRequestKey;
    [SerializeField] private string jobStatus = "Idle";
    [SerializeField] private int reservedPackageCount;
    [SerializeField] private int transferredPackageCount;
    [SerializeField] private float phaseElapsedGameSeconds;



    private AirportCargoVehicleController vehicle;
    private AircraftTurnaroundController aircraft;
    private AircraftLoadingManifest manifest;
    private JobState state = JobState.Idle;
    public bool IsBusy => state != JobState.Idle;

    private readonly List<string> reservedPackageIds =
        new List<string>();

    private CargoZone targetZone;
    private BaggageZone targetBaggageZone;
    private int nextPackageIndex;

    private void Awake()
    {
        vehicle = GetComponent<AirportCargoVehicleController>();

        if (gameTimeManager == null)
            gameTimeManager = FindAnyObjectByType<GameTimeManager>();
    }

    public bool BeginIncomingPassengerBaggageJob(
        AircraftTurnaroundController requestingAircraft,
        string operationId,
        int requestedCount,
        string requestKey = null)
    {
        if (state != JobState.Idle)
        {
            LogWarning(
                $"{name}: Cannot begin another baggage job; " +
                "this vehicle already has an active job.",
                this
            );

            return false;
        }

        if (requestingAircraft == null ||
            string.IsNullOrWhiteSpace(operationId))
        {
            return false;
        }

        if (cargoBoxPrefab == null)
        {
            LogError(
                $"{name}: Assign the CargoBox prefab to " +
                "AirportIncomingPassengerBaggageJob.",
                this
            );

            return false;
        }

        if (cargoBoxPrefab.GetComponent<CargoPackage>() == null)
        {
            LogError(
                $"{name}: The assigned CargoBox prefab must have a " +
                "CargoPackage component on its root GameObject.",
                cargoBoxPrefab
            );

            return false;
        }

        aircraft = requestingAircraft;
        manifest = aircraft.LoadingManifest;
        currentOperationId = operationId;
        currentRequestKey = string.IsNullOrWhiteSpace(requestKey)
            ? operationId
            : requestKey;

        if (manifest == null || !manifest.IsInitialized)
        {
            LogError(
                $"{name}: The aircraft's loading manifest is unavailable.",
                aircraft
            );

            ResetJob();
            return false;
        }

        AirportBaggageDispatcher baggageDispatcher =
            AirportBaggageDispatcher.Instance;
        targetBaggageZone = baggageDispatcher != null
            ? baggageDispatcher.GetBaggageClaimZoneForOperation(currentOperationId)
            : null;

        if (targetBaggageZone == null)
        {
            LogWarning(
                $"{name}: No Baggage Claim has been assigned for " +
                $"{currentOperationId}; passenger baggage cannot be unloaded.",
                aircraft
            );
            ResetJob();
            return false;
        }

        int capacity = Mathf.Min(
            vehicle.AvailableCargoCapacity,
            Mathf.Max(0, requestedCount)
        );

        if (capacity <= 0)
        {
            LogWarning(
                $"{name}: No available cargo capacity for " +
                $"{operationId}.",
                this
            );

            ResetJob();
            return false;
        }

        // Find a destination before taking baggage off the aircraft.
        if (!TrySelectCargoZone())
        {
            LogWarning(
                $"{name}: No suitable cargo zone was found for " +
                $"{operationId}.",
                this
            );

            ResetJob();
            return false;
        }

        reservedPackageIds.Clear();
        reservedPackageIds.AddRange(
            aircraft.ReserveIncomingPassengerBaggage(capacity)
        );

        reservedPackageCount = reservedPackageIds.Count;

        if (reservedPackageIds.Count == 0)
        {
            LogWarning(
                $"{name}: No incoming baggage could be reserved for " +
                $"{operationId}.",
                this
            );

            ResetJob();
            return false;
        }

        nextPackageIndex = 0;
        transferredPackageCount = 0;
        phaseElapsedGameSeconds = 0f;

        aircraft.ArriveAtCargoDoors(currentRequestKey);
        state = JobState.WaitingForCargoDoors;
        jobStatus = "Waiting for shared aircraft cargo doors";

        if (AirportBaggageDispatcher.Instance != null)
        {
            AirportBaggageDispatcher.Instance.NotifyIncomingPackagesReserved(
                vehicle,
                currentRequestKey,
                reservedPackageCount
            );
        }

        Log(
            $"{name}: Arrived at aircraft for {operationId}. " +
            $"Preparing to unload {reservedPackageIds.Count} baggage item(s).",
            this
        );

        return true;
    }

    private bool TrySelectCargoZone()
    {
        AirportBaggageDispatcher dispatcher =
            AirportBaggageDispatcher.Instance;

        if (dispatcher != null)
        {
            targetZone = dispatcher.GetOrReserveCargoZoneForOperation(
                currentOperationId,
                transform.position
            );
            return targetZone != null;
        }

        // Compatibility fallback for scenes without the central dispatcher.
        List<CargoZone> zones =
            CargoZone.GetZonesSortedByDistance(transform.position);

        foreach (CargoZone zone in zones)
        {
            if (zone == null ||
                zone.AirportVehicleStopPoint == null ||
                zone.CargoAreaPoint == null ||
                !zone.TryReserveForFlight(currentOperationId))
            {
                continue;
            }

            targetZone = zone;
            return true;
        }

        targetZone = null;
        targetBaggageZone = null;
        return false;
    }

    private void Update()
    {
        if (state == JobState.Idle)
            return;

        if (vehicle == null)
        {
            AbortJob("The cargo vehicle was destroyed.");
            return;
        }

        if (aircraft == null || manifest == null)
        {
            AbortJob("The aircraft or its loading manifest is unavailable.");
            return;
        }

        // These waits use the central in-game clock and pause at zero speed.
        float deltaGameSeconds = GameTimeManager.SimulationDeltaTime;

        switch (state)
        {
            case JobState.WaitingForCargoDoors:
                UpdateWaitingForDoors();
                break;

            case JobState.TransferringBaggage:
                UpdateBaggageTransfer(deltaGameSeconds);
                break;

            case JobState.ClosingCargoDoors:
                UpdateClosingDoors();
                break;

            case JobState.DrivingToCargoZone:
                UpdateDrivingToCargoZone();
                break;
        }
    }

    private void UpdateWaitingForDoors()
    {
        if (aircraft == null || !aircraft.IsCargoDoorOpen)
        {
            return;
        }

        phaseElapsedGameSeconds = 0f;
        state = JobState.TransferringBaggage;
        jobStatus = "Transferring baggage";

        Log(
            $"{name}: Shared aircraft cargo doors are open. " +
            "Beginning baggage transfer.",
            this
        );
    }

    private void UpdateBaggageTransfer(float deltaGameSeconds)
    {
        phaseElapsedGameSeconds += deltaGameSeconds;

        while (phaseElapsedGameSeconds >= SecondsPerPassengerBaggageItem &&
               nextPackageIndex < reservedPackageIds.Count)
        {
            phaseElapsedGameSeconds -= SecondsPerPassengerBaggageItem;

            string packageId =
                reservedPackageIds[nextPackageIndex];

            // Keep the package in the aircraft manifest until it has
            // been registered at the destination cargo zone. If the route
            // fails, the reservation can be released and the package retried.
            nextPackageIndex++;
            transferredPackageCount++;

            Log(
                $"{name}: Moved baggage " +
                $"{transferredPackageCount}/{reservedPackageIds.Count} " +
                $"into the vehicle for {currentOperationId}.",
                this
            );
        }

        if (nextPackageIndex < reservedPackageIds.Count)
            return;

        phaseElapsedGameSeconds = 0f;
        bool lastTug = aircraft != null &&
            aircraft.CompleteCargoDoorParticipant(
                currentRequestKey,
                manifest.AvailableIncomingCommercialCargo > 0 ||
                manifest.AvailableIncomingPassengerBaggage > 0 ||
                manifest.HasOutgoingLoadPackagesRemaining
            );

        if (lastTug)
        {
            state = JobState.ClosingCargoDoors;
            jobStatus = "Waiting for shared cargo doors to close";

            Log(
                $"{name}: All reserved baggage has been transferred. " +
                "This is the last active tug; closing cargo doors.",
                this
            );
        }
        else
        {
            BeginDrivingToCargoZone();
        }
    }

    private void UpdateClosingDoors()
    {
        if (aircraft != null &&
            !aircraft.CanDepartAfterCargoDoorsClose(currentRequestKey))
        {
            return;
        }

        BeginDrivingToCargoZone();
    }

    private void BeginDrivingToCargoZone()
    {
        if (targetZone == null ||
            !vehicle.MoveToCargoZone(targetZone))
        {
            AbortJob(
                "Could not start the route to the selected cargo zone."
            );

            return;
        }

        state = JobState.DrivingToCargoZone;
        jobStatus = "Driving to cargo zone";

        Log(
            $"{name}: Shared cargo-door handling is complete. " +
            $"Driving to cargo zone '{targetZone.name}'.",
            this
        );
    }

    private void UpdateDrivingToCargoZone()
    {
        if (vehicle.IsMoving)
            return;

        if (vehicle.MovementStatus.StartsWith("Failed:"))
        {
            AbortJob(
                "The route to the cargo zone failed: " +
                vehicle.MovementStatus
            );

            return;
        }

        if (vehicle.MovementStatus != "Arrived")
            return;

        DeliverPackagesToZone();
    }

    private void DeliverPackagesToZone()
    {
        if (targetZone == null ||
            targetZone.CargoAreaPoint == null)
        {
            AbortJob("The destination cargo zone is unavailable.");
            return;
        }

        int deliveredCount = 0;
        List<string> packagesToDeliver =
            new List<string>(reservedPackageIds);

        foreach (string packageId in packagesToDeliver)
        {
            GameObject box = Instantiate(
                cargoBoxPrefab,
                targetZone.CargoAreaPoint.position,
                targetZone.CargoAreaPoint.rotation
            );

            CargoPackage package = box.GetComponent<CargoPackage>();

            if (package == null)
            {
                Destroy(box);
                AbortJob(
                    $"Spawned cargo box for '{packageId}' has no CargoPackage component."
                );
                return;
            }

            package.Initialize(
                packageId,
                CargoDirection.Incoming,
                currentOperationId,
                targetZone,
                CargoPackageType.PassengerBaggage
            );
            package.SetVisualPrefab(cargoBoxPrefab);

            if (!targetZone.RegisterPackage(package.Data))
            {
                Destroy(box);
                AbortJob(
                    $"Could not stage passenger baggage '{packageId}' in cargo zone '{targetZone.name}'."
                );
                return;
            }

            // The CargoZone is the tug's hand-off point. Move the same package
            // data and visual into the flight's assigned passenger-facing claim.
            if (!targetBaggageZone.RegisterPassengerBaggage(package.Data))
            {
                targetZone.UnregisterPackage(package.Data);
                Destroy(box);
                AbortJob(
                    $"Could not transfer passenger baggage '{packageId}' to Baggage Claim '{targetBaggageZone.name}'."
                );
                return;
            }

            targetZone.UnregisterPackage(package.Data);

            // Commit removal from the aircraft only after the package is
            // physically stored at its assigned passenger baggage claim.
            if (!aircraft.ConfirmIncomingPassengerBaggageTransferred(packageId))
            {
                targetBaggageZone.UnregisterPassengerBaggage(package.Data, true);
                AbortJob(
                    $"The aircraft manifest rejected delivered passenger baggage '{packageId}'."
                );
                return;
            }

            AirportBaggageDispatcher.Instance?
                .NotifyIncomingPassengerBaggageTransferred(currentOperationId);
            targetBaggageZone.NotifyPassengerBaggageAvailable();

            reservedPackageIds.Remove(packageId);
            deliveredCount++;
        }

        if (!manifest.HasIncomingCommercialCargoRemaining &&
            !manifest.HasIncomingPassengerBaggageRemaining)
        {
            targetZone.ReleaseFlightReservation(currentOperationId);
        }

        if (!manifest.HasIncomingPassengerBaggageRemaining &&
            !aircraft.CompleteIncomingPassengerBaggageTransfer())
        {
            AbortJob(
                "The aircraft did not accept completion after all passenger baggage reached Baggage Claim."
            );
            return;
        }

        if (!manifest.HasIncomingPassengerBaggageRemaining)
        {
            AirportBaggageDispatcher.Instance?
                .ReleaseBaggageClaimZoneAssignment(currentOperationId);
        }

        Log(
            $"{name}: Delivered {deliveredCount} incoming passenger baggage " +
            $"package(s) via cargo zone '{targetZone.name}' to Baggage Claim " +
            $"'{targetBaggageZone.name}' for {currentOperationId}. " +
            "Remaining on aircraft: " +
            $"{manifest.RemainingIncomingPassengerBaggage}.",
            this
        );

        string completedOperationId = currentOperationId;
        string completedRequestKey = currentRequestKey;
        CargoZone completedZone = targetZone;

        reservedPackageIds.Clear();
        reservedPackageCount = 0;
        state = JobState.Idle;
        jobStatus = "Completed";

        if (AirportBaggageDispatcher.Instance != null)
        {
            AirportBaggageDispatcher.Instance
                .NotifyIncomingRequestCompletedAtCargoZone(
                    vehicle,
                    completedOperationId,
                    completedZone,
                    completedRequestKey
                );
        }

        aircraft = null;
        manifest = null;
        targetZone = null;
        targetBaggageZone = null;
        currentOperationId = string.Empty;
        currentRequestKey = string.Empty;
        nextPackageIndex = 0;
        phaseElapsedGameSeconds = 0f;
    }

    private void AbortJob(string reason)
    {
        ReleaseUntransferredReservations();

        if (aircraft != null)
        {
            aircraft.CancelCargoDoorParticipant(
                currentRequestKey,
                manifest != null &&
                (manifest.AvailableIncomingCommercialCargo > 0 ||
                 manifest.AvailableIncomingPassengerBaggage > 0 ||
                 manifest.HasOutgoingLoadPackagesRemaining)
            );
        }

        LogWarning(
            $"{name}: Incoming passenger baggage job failed. {reason}",
            this
        );

        string failedRequestKey = currentRequestKey;
        ResetJob();

        if (AirportBaggageDispatcher.Instance != null)
        {
            AirportBaggageDispatcher.Instance.NotifyAssignmentFailed(
                vehicle,
                failedRequestKey,
                reason
            );
        }
    }

    private void ReleaseUntransferredReservations()
    {
        if (aircraft != null)
        {
            foreach (string packageId in reservedPackageIds)
            {
                aircraft.ReleaseIncomingPassengerBaggageReservation(packageId);
            }
        }

        reservedPackageIds.Clear();
        reservedPackageCount = 0;
    }

    private void ResetJob()
    {
        if (targetZone != null &&
            (manifest == null ||
             (!manifest.HasIncomingCommercialCargoRemaining &&
              !manifest.HasIncomingPassengerBaggageRemaining)))
        {
            targetZone.ReleaseFlightReservation(currentOperationId);
        }

        aircraft = null;
        manifest = null;
        targetZone = null;
        currentOperationId = string.Empty;
        currentRequestKey = string.Empty;
        reservedPackageIds.Clear();
        reservedPackageCount = 0;
        transferredPackageCount = 0;
        nextPackageIndex = 0;
        phaseElapsedGameSeconds = 0f;
        state = JobState.Idle;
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
