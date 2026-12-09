using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(AirportCargoVehicleController))]
public class AirportCargoVehicleDispatcherRegistration : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;

    public bool HasActiveAssignment => waitingForPickupArrival;

    public int AvailableCargoCapacityForDispatch
    {
        get
        {
            if (vehicle == null)
                vehicle = GetComponent<AirportCargoVehicleController>();

            if (vehicle == null)
                return 0;

            // Purchased trailers may be parked separately until the tug
            // starts moving. Use the lot's full purchased capacity for dispatch
            // when the tug is empty; actual job capacity is checked again after
            // the spawner attaches the trailer chain.
            if (vehicle.CarriedPackageCount > 0 ||
                trailerAvailabilitySource == null ||
                trailerAvailabilitySource.PurchasedTrailerCount <= 0)
            {
                return vehicle.AvailableCargoCapacity;
            }

            GuidedCargoTrailerFollower follower =
                vehicle.GetComponent<GuidedCargoTrailerFollower>();

            return follower != null
                ? trailerAvailabilitySource.PurchasedTrailerCount *
                    follower.CargoCapacityPerTrailer
                : vehicle.AvailableCargoCapacity;
        }
    }
    private AirportCargoVehicleController vehicle;
    private CargoTugLotSpawner trailerAvailabilitySource;

    private string assignedRequestKey;
    private bool waitingForPickupArrival;
    private bool registeredWithDispatcher;

    private void Awake()
    {
        vehicle = GetComponent<AirportCargoVehicleController>();
    }

    private void Start()
    {
        if (AirportBaggageDispatcher.Instance == null)
        {
            LogError(
                $"{name}: Cannot register cargo vehicle because " +
                "AirportBaggageDispatcher was not found.",
                this
            );

            return;
        }

        SyncDispatcherAvailability();
    }

    private void Update()
    {
        SyncDispatcherAvailability();

        if (!waitingForPickupArrival || vehicle == null)
            return;

        if (vehicle.IsMoving)
            return;

        if (vehicle.MovementStatus == "Arrived")
        {
            waitingForPickupArrival = false;

            if (AirportBaggageDispatcher.Instance != null)
            {
                AirportBaggageDispatcher.Instance
                    .NotifyVehicleArrivedAtPickup(
                        vehicle,
                        assignedRequestKey
                    );
            }

            return;
        }

        if (vehicle.MovementStatus.StartsWith("Failed:"))
        {
            waitingForPickupArrival = false;

            if (AirportBaggageDispatcher.Instance != null)
            {
                AirportBaggageDispatcher.Instance.NotifyAssignmentFailed(
                    vehicle,
                    assignedRequestKey,
                    vehicle.MovementStatus
                );
            }
        }
    }


    public void SetTrailerAvailabilitySource(CargoTugLotSpawner source)
    {
        trailerAvailabilitySource = source;
        SyncDispatcherAvailability();
    }


    public bool PrepareTrailerChainForMovement()
    {
        return trailerAvailabilitySource == null ||
               trailerAvailabilitySource.PrepareTrailersForMovement();
    }

    public void CancelPreparedTrailerChain()
    {
        trailerAvailabilitySource?.CancelPreparedTrailers();
    }

    private void SyncDispatcherAvailability()
    {
        if (vehicle == null)
            return;

        AirportBaggageDispatcher dispatcher =
            AirportBaggageDispatcher.Instance;

        if (dispatcher == null)
            return;

        bool hasTrailerCapacity = trailerAvailabilitySource != null
            ? trailerAvailabilitySource.PurchasedTrailerCount > 0
            : vehicle.MaximumCargoCapacity > 0;

        if (hasTrailerCapacity && !registeredWithDispatcher)
        {
            dispatcher.RegisterVehicle(vehicle);
            registeredWithDispatcher = true;
        }
        else if (!hasTrailerCapacity && registeredWithDispatcher)
        {
            dispatcher.UnregisterVehicle(vehicle);
            registeredWithDispatcher = false;
        }
    }


    public bool MoveToGate(
        AircraftGate actualGate,
        string requestKey)
    {
        if (vehicle == null)
            vehicle = GetComponent<AirportCargoVehicleController>();

        if (vehicle == null || actualGate == null)
            return false;

        if (string.IsNullOrWhiteSpace(requestKey))
            return false;

        bool interruptingReturn = vehicle.IsReturningHome;

        if (interruptingReturn)
            vehicle.CancelReturnHome();

        if (vehicle.IsMoving && !interruptingReturn)
        {
            LogWarning(
                $"{name}: Cannot start the gate assignment because " +
                "the vehicle is already moving on another route.",
                this
            );

            return false;
        }

        Transform stopPoint = FindStopPoint(actualGate.transform);

        if (stopPoint == null)
        {
            LogError(
                $"{name}: Gate '{actualGate.name}' has no child named " +
                "'CargoVehicleStopPoint'.",
                actualGate
            );

            return false;
        }

        assignedRequestKey = requestKey;
        waitingForPickupArrival = true;

        Log(
            $"{name}: Driving to CargoVehicleStopPoint at gate " +
            $"'{actualGate.StableId}' for request {requestKey}.",
            this
        );

        bool routeStarted = vehicle.MoveTo(
            stopPoint.position,
            stopPoint,
            actualGate.gameObject);

        if (!routeStarted)
        {
            waitingForPickupArrival = false;
            assignedRequestKey = string.Empty;
            return false;
        }

        return true;
    }


    private Transform FindStopPoint(Transform gateRoot)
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

    private void OnDestroy()
    {
        waitingForPickupArrival = false;

        if (vehicle == null)
            return;

        if (registeredWithDispatcher &&
            AirportBaggageDispatcher.Instance != null)
        {
            AirportBaggageDispatcher.Instance.UnregisterVehicle(vehicle);
            registeredWithDispatcher = false;
        }
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}