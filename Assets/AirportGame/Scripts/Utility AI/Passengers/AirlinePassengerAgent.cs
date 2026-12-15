using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Controls an airline passenger's scheduled-flight journey while reusing
/// the sightseeing passenger prefab's visitor, environment and needs systems.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(PedestrianMovementController))]
[RequireComponent(typeof(UtilityNeeds))]
[RequireComponent(typeof(PassengerIdentity))]
public class AirlinePassengerAgent : MonoBehaviour
{
    public enum JourneyState
    {
        Uninitialized,
        WalkingToBusStop,
        WaitingForBus,
        Boarding,
        OnBus,
        WalkingToTerminal,
        ProcessingDepartureJourney,
        WaitingForBoarding,
        AtTerminal,
        WalkingToCarPickup,
        AtCarPickup,
        OnCar,
        OnAircraft,
        Completed,
        Abandoned,
        WalkingToBaggageClaim,
        WaitingForBaggageClaimRoute,
        WaitingForBaggage,
        WaitingForArrivalShuttleRoute
    }

    [Header("Runtime")]
    [SerializeField] private string flightOperationId;
    [SerializeField] private JourneyState state;

    private GameTimeManager subscribedGameTimeManager;
    private const float SimulationUpdateIntervalSeconds = 0.1f;
    private float simulationUpdateAccumulator;

    private PedestrianMovementController movement;
    private PedestrianAccessProfile accessProfile;
    private UtilityNeeds needs;
    private PassengerIdentity identity;
    private InteractionController interactions;
    private EnvironmentScoreMonitor environmentMonitor;
    private AirportVisitorExperience visitorExperience;
    private PassengerJourneyController passengerJourney;
    private Vector3 departureGatePosition;
    private string departureGateStableId;
    private bool pendingTerminalFallback;
    private Vector3 pendingTerminalFallbackTarget;
    private PlacedBuilding pendingTerminalFallbackBuilding;
    private PlacedBuilding departureGateFootprint;
    private double nextDepartureStationRetryTime;
    private bool checkingNeedsBeforeSecurity;
    private int preSecurityNeedInteractionAttempts;
    private const int MaxPreSecurityNeedInteractionAttempts = 3;
    private bool boardingCallReceived;
    private Coroutine securityZoneExitRoutine;
    private Vector3 busStopPosition;
    private Vector3 airportShuttleStopPosition;
    private PlacedBuilding airportShuttleStopFootprint;
    private bool airportShuttleRouteEnabled;
    private bool airportArrivalShuttleRouteEnabled;
    private Vector3 airportArrivalShuttleStopPosition;
    private PlacedBuilding airportArrivalShuttleGateFootprint;
    private double nextAirportArrivalShuttleRetryTime;
    private BaggageZone assignedBaggageClaimZone;
    private double nextBaggageClaimRetryTime;
    private PlacedBuilding busStopGateFootprint;
    private PlacedBuilding waitingBusStopFootprint;
    private Renderer[] passengerRenderers;
    private bool[] rendererEnabledBeforeBoarding;
    private Collider[] passengerColliders;
    private bool[] colliderEnabledBeforeBoarding;

    public event System.Action<AirlinePassengerAgent> ReachedBusStop;
    public event System.Action<AirlinePassengerAgent> ReachedCarPickup;
    public event System.Action<AirlinePassengerAgent> ReachedBaggageClaim;

    public bool IsArrivingPassenger =>
        passengerJourney != null &&
        passengerJourney.Direction == PassengerJourneyController.JourneyDirection.Arrival;

    public string FlightOperationId => flightOperationId;
    public BaggageZone AssignedBaggageClaimZone => assignedBaggageClaimZone;

    public void SetDepartureGateStableId(string gateStableId)
    {
        departureGateStableId = string.IsNullOrWhiteSpace(gateStableId)
            ? null
            : gateStableId;
    }
    public JourneyState State => state;
    public bool HasCompletedCheckIn =>
        passengerJourney != null &&
        passengerJourney.Direction == PassengerJourneyController.JourneyDirection.Departure &&
        passengerJourney.CurrentStage != PassengerJourneyController.JourneyStage.CheckIn &&
        !(passengerJourney.HasLuggage &&
          passengerJourney.CurrentStage == PassengerJourneyController.JourneyStage.BaggageDrop);
    public UtilityNeeds Needs => needs;
    public PedestrianMovementController Movement => movement;
    public bool CanBoardBus
    {
        get
        {
            if (state != JourneyState.WaitingForBus || movement == null ||
                movement.IsMoving || (interactions != null && interactions.IsHandlingInteraction))
                return false;

            Vector3 current = transform.position;
            Vector3 stop = busStopPosition;
            current.y = 0f;
            stop.y = 0f;
            return (current - stop).sqrMagnitude <= 0.25f;
        }
    }

    private void Awake()
    {
        CacheComponents();
    }

    private void OnEnable()
    {
        CacheComponents();
        SubscribeToSimulationSteps();
        if (movement != null)
        {
            movement.Arrived += HandleMovementArrived;
            movement.PathFailed += HandleMovementPathFailed;
        }
        if (interactions != null)
        {
            interactions.MandatoryInteractionCompleted += HandleMandatoryInteractionCompleted;
            interactions.MandatoryInteractionFailed += HandleMandatoryInteractionFailed;
        }
        if (assignedBaggageClaimZone != null)
        {
            assignedBaggageClaimZone.PassengerBaggageAvailable -=
                HandleBaggageClaimPackagesAvailable;
            assignedBaggageClaimZone.PassengerBaggageAvailable +=
                HandleBaggageClaimPackagesAvailable;
        }
    }

    private void OnDisable()
    {
        UnsubscribeFromSimulationSteps();
        if (movement != null)
        {
            movement.Arrived -= HandleMovementArrived;
            movement.PathFailed -= HandleMovementPathFailed;
        }
        if (interactions != null)
        {
            interactions.MandatoryInteractionCompleted -= HandleMandatoryInteractionCompleted;
            interactions.MandatoryInteractionFailed -= HandleMandatoryInteractionFailed;
        }

        UnsubscribeFromBaggageClaimZone();
    }

    private void Update()
    {
        EnsureSimulationStepSubscription();
        if (subscribedGameTimeManager == null)
            UpdateJourneyState();
    }

    private void SubscribeToSimulationSteps()
    {
        EnsureSimulationStepSubscription();
    }

    private void EnsureSimulationStepSubscription()
    {
        GameTimeManager currentManager = GameTimeManager.Instance;
        if (subscribedGameTimeManager == currentManager)
            return;

        if (subscribedGameTimeManager != null)
            subscribedGameTimeManager.SimulationStepAdvanced -= HandleSimulationStepAdvanced;

        subscribedGameTimeManager = currentManager;
        if (subscribedGameTimeManager != null)
            subscribedGameTimeManager.SimulationStepAdvanced += HandleSimulationStepAdvanced;
    }

    private void UnsubscribeFromSimulationSteps()
    {
        if (subscribedGameTimeManager != null)
            subscribedGameTimeManager.SimulationStepAdvanced -= HandleSimulationStepAdvanced;
        subscribedGameTimeManager = null;
    }

    private const float SimulationUpdateIntervalSeconds = 0.1f;
    private float simulationUpdateAccumulator;

    private void HandleSimulationStepAdvanced(float stepDeltaTime)
    {
        simulationUpdateAccumulator += stepDeltaTime;
        while (simulationUpdateAccumulator >= SimulationUpdateIntervalSeconds)
        {
            simulationUpdateAccumulator -= SimulationUpdateIntervalSeconds;
            UpdateJourneyState();
        }
    }

    private void UpdateJourneyState()
    {
        if (state == JourneyState.WaitingForBaggageClaimRoute &&
            GameTimeManager.SimulationTime >= nextBaggageClaimRetryTime)
        {
            TryStartBaggageClaimRoute();
        }

        if (state == JourneyState.WaitingForArrivalShuttleRoute &&
            GameTimeManager.SimulationTime >= nextAirportArrivalShuttleRetryTime)
        {
            TryStartArrivalAirportShuttleWalk();
        }

        if (checkingNeedsBeforeSecurity)
        {
            if (interactions == null)
            {
                checkingNeedsBeforeSecurity = false;
            }
            else if (!interactions.HasActiveInteraction)
            {
                if (preSecurityNeedInteractionAttempts < MaxPreSecurityNeedInteractionAttempts &&
                    interactions.TryStartUrgentNeedInteraction())
                {
                    preSecurityNeedInteractionAttempts++;
                    return;
                }

                checkingNeedsBeforeSecurity = false;
                BeginNextDepartureStage();
            }
        }

        if (state == JourneyState.ProcessingDepartureJourney &&
            !checkingNeedsBeforeSecurity &&
            interactions != null && !interactions.IsHandlingInteraction &&
            GameTimeManager.SimulationTime >= nextDepartureStationRetryTime)
        {
            BeginNextDepartureStage();
        }
    }

    private void HandleMovementArrived()
    {
        if (state == JourneyState.WalkingToBaggageClaim)
        {
            if (interactions != null && interactions.IsHandlingInteraction)
                return;

            if (!TryCollectBaggageAtClaim())
                state = JourneyState.WaitingForBaggage;
            return;
        }

        if (state == JourneyState.WalkingToBusStop)
        {
            if (interactions != null && interactions.IsHandlingInteraction)
                return;

            BeginWaitingForBus();
            ReachedBusStop?.Invoke(this);
            return;
        }

        if (state == JourneyState.WalkingToTerminal)
        {
            pendingTerminalFallback = false;
            if (interactions != null && interactions.IsHandlingInteraction)
                return;

            if (passengerJourney != null &&
                passengerJourney.Direction == PassengerJourneyController.JourneyDirection.Departure)
            {
                if (passengerJourney.CurrentStage ==
                    PassengerJourneyController.JourneyStage.TravellingToBoardingGate)
                    passengerJourney.ReachBoardingGate();
            }

            state = JourneyState.AtTerminal;
            if (interactions != null)
            {
                interactions.StopJourneyInteractions();
                interactions.SetExternallyControlled(false);
            }
            return;
        }

        if (state == JourneyState.WalkingToCarPickup)
        {
            if (interactions != null && interactions.IsHandlingInteraction)
                return;

            state = JourneyState.AtCarPickup;
            if (interactions != null)
            {
                interactions.StopJourneyInteractions();
                interactions.SetExternallyControlled(true);
            }
            if (passengerJourney != null)
                passengerJourney.ReachTransport();
            ReachedCarPickup?.Invoke(this);
        }
    }

    private void HandleMovementPathFailed()
    {
        if (securityZoneExitRoutine != null)
            return;

        if (state == JourneyState.WalkingToBaggageClaim)
        {
            state = JourneyState.WaitingForBaggageClaimRoute;
            nextBaggageClaimRetryTime =
                GameTimeManager.SimulationTime + 10d;
            return;
        }

        if (state == JourneyState.WalkingToTerminal &&
            pendingTerminalFallback)
        {
            pendingTerminalFallback = false;
            if (!movement.MoveToNearbyQueued(
                    pendingTerminalFallbackTarget,
                    transform.position,
                    pendingTerminalFallbackBuilding,
                    PedestrianPathfinder.PathRequestPriority.Mandatory))
            {
                Debug.LogWarning(
                    $"AirlinePassengerAgent: No fallback terminal route for {flightOperationId}.",
                    this);
            }
            return;
        }

        if (state == JourneyState.WalkingToTerminal &&
            passengerJourney != null &&
            passengerJourney.Direction == PassengerJourneyController.JourneyDirection.Departure &&
            passengerJourney.CurrentStage ==
                PassengerJourneyController.JourneyStage.TravellingToBoardingGate)
        {
            state = JourneyState.ProcessingDepartureJourney;
            nextDepartureStationRetryTime = GameTimeManager.SimulationTime + 10d;
            Debug.LogWarning(
                $"AirlinePassengerAgent: Boarding-gate route failed for {flightOperationId}; will retry.",
                this);
            return;
        }

        if (state == JourneyState.WalkingToBusStop &&
            airportArrivalShuttleRouteEnabled)
        {
            movement.Stop();
            if (interactions != null)
            {
                interactions.StopJourneyInteractions();
                interactions.SetExternallyControlled(false);
            }

            state = JourneyState.WaitingForArrivalShuttleRoute;
            nextAirportArrivalShuttleRetryTime =
                GameTimeManager.SimulationTime + 10d;
            return;
        }

        if (state == JourneyState.WalkingToBusStop &&
            passengerJourney != null &&
            passengerJourney.Direction ==
                PassengerJourneyController.JourneyDirection.Departure)
        {
            movement.Stop();
            if (interactions != null)
            {
                interactions.StopJourneyInteractions();
                interactions.SetExternallyControlled(false);
            }

            // Keep the gate-travel stage active so the passenger retries the
            // configured shuttle destination through its own journey state.
            state = JourneyState.ProcessingDepartureJourney;
            nextDepartureStationRetryTime =
                GameTimeManager.SimulationTime + 10d;
            return;
        }

        if (state == JourneyState.WalkingToBusStop ||
            state == JourneyState.WalkingToCarPickup)
        {
            movement.Stop();
            if (passengerJourney != null)
                passengerJourney.CancelTransport();
            if (interactions != null)
            {
                interactions.StopJourneyInteractions();
                interactions.SetExternallyControlled(false);
            }

            // An outbound airport shuttle passenger remains at the terminal
            // and can retry the walk to the shuttle stop.
            state = JourneyState.Uninitialized;
            Debug.LogWarning(
                $"AirlinePassengerAgent: Passenger route failed for {flightOperationId} while walking to transport.",
                this);
            return;
        }

        if (state == JourneyState.WalkingToTerminal)
        {
            movement.Stop();
            if (interactions != null)
            {
                interactions.StopJourneyInteractions();
                interactions.SetExternallyControlled(false);
            }

            state = JourneyState.Uninitialized;
            Debug.LogWarning(
                $"AirlinePassengerAgent: Terminal route failed for {flightOperationId}.",
                this);
        }
    }

    private void HandleMandatoryInteractionCompleted(
        InteractionProvider provider,
        InteractionDefinition definition)
    {
        if (passengerJourney == null ||
            passengerJourney.Direction != PassengerJourneyController.JourneyDirection.Departure)
            return;

        switch (passengerJourney.CurrentStage)
        {
            case PassengerJourneyController.JourneyStage.CheckIn:
                passengerJourney.CompleteCheckIn();
                if (passengerJourney.HasLuggage &&
                    PassengerJourneyController.HasIntegratedBaggageDrop(
                        provider, passengerJourney.CheckInCompatibilityKey))
                {
                    // The integrated check-in-with-bags desk handles ticketing
                    // and baggage handover as one continuous service. Do not
                    // interrupt the interaction with optional needs or a walk
                    // to the nested baggage-drop marker.
                    if (passengerJourney.CompleteBaggageDrop())
                        SpawnHandLuggageVisual(provider);

                    checkingNeedsBeforeSecurity = false;
                    preSecurityNeedInteractionAttempts = 0;
                    state = JourneyState.ProcessingDepartureJourney;
                    nextDepartureStationRetryTime = GameTimeManager.SimulationTime;
                    BeginNextDepartureStage();
                    return;
                }

                // Separate check-in and baggage-drop machines retain the
                // existing opportunity to fulfil urgent needs after check-in.
                checkingNeedsBeforeSecurity = true;
                preSecurityNeedInteractionAttempts = 0;
                state = JourneyState.ProcessingDepartureJourney;
                nextDepartureStationRetryTime = double.PositiveInfinity;
                return;
            case PassengerJourneyController.JourneyStage.BaggageDrop:
                if (passengerJourney.HasLuggage &&
                    passengerJourney.CompleteBaggageDrop())
                {
                    SpawnHandLuggageVisual(provider);
                }
                break;
            case PassengerJourneyController.JourneyStage.BodySecurity:
                passengerJourney.CompleteBodySecurity();
                state = JourneyState.ProcessingDepartureJourney;
                nextDepartureStationRetryTime = double.PositiveInfinity;
                if (securityZoneExitRoutine != null)
                    StopCoroutine(securityZoneExitRoutine);
                securityZoneExitRoutine = StartCoroutine(
                    CompleteMandatorySecurityZoneExit());
                return;
            case PassengerJourneyController.JourneyStage.LuggageSecurity:
                passengerJourney.CompleteLuggageSecurity();
                break;
            case PassengerJourneyController.JourneyStage.BoardingDesk:
                passengerJourney.CompleteBoardingDesk();
                break;
            default:
                return;
        }

        BeginNextDepartureStage();
    }

    private IEnumerator CompleteMandatorySecurityZoneExit()
    {
        AirportSecurityManager securityManager =
            FindAnyObjectByType<AirportSecurityManager>();
        PedestrianPathfinder pathfinder =
            FindAnyObjectByType<PedestrianPathfinder>();

        yield return MandatorySecurityZoneExitUtility.ExitSecurityZone(
            securityManager, movement, pathfinder, interactions);

        if (state == JourneyState.Completed || state == JourneyState.Abandoned)
            yield break;

        if (interactions != null && interactions.IsExternallyControlled)
            interactions.SetExternallyControlled(false);

        securityZoneExitRoutine = null;
        state = JourneyState.ProcessingDepartureJourney;
        nextDepartureStationRetryTime = GameTimeManager.SimulationTime;
        BeginNextDepartureStage();
    }

    private void SpawnHandLuggageVisual(InteractionProvider provider)
    {
        if (provider == null)
            return;

        PlacedBuilding building = provider.GetComponentInParent<PlacedBuilding>();
        CheckinLuggageVisualDropOff dropOff = building != null
            ? building.GetComponentInChildren<CheckinLuggageVisualDropOff>(true)
            : provider.GetComponentInChildren<CheckinLuggageVisualDropOff>(true);

        if (dropOff == null)
            return;

        dropOff.TrySpawnForPassenger(this);
    }

    private void HandleMandatoryInteractionFailed(
        InteractionProvider provider,
        InteractionDefinition definition,
        string reason)
    {
        if (passengerJourney == null ||
            passengerJourney.Direction != PassengerJourneyController.JourneyDirection.Departure)
            return;

        nextDepartureStationRetryTime = GameTimeManager.SimulationTime + 10d;
        Debug.LogWarning(
            $"AirlinePassengerAgent: Could not complete departure stage " +
            $"{passengerJourney.CurrentStage} for {flightOperationId}: {reason}",
            this);
    }

    private void BeginNextDepartureStage()
    {
        if (passengerJourney == null || interactions == null ||
            movement == null || state == JourneyState.Completed ||
            state == JourneyState.Abandoned)
            return;

        PassengerJourneyStationRole requiredRole;

        switch (passengerJourney.CurrentStage)
        {
            case PassengerJourneyController.JourneyStage.CheckIn:
                requiredRole = PassengerJourneyStationRole.AirlineCheckIn;
                break;
            case PassengerJourneyController.JourneyStage.BaggageDrop:
                requiredRole = PassengerJourneyStationRole.BaggageDrop;
                break;
            case PassengerJourneyController.JourneyStage.BodySecurity:
                requiredRole = PassengerJourneyStationRole.BodySecurity;
                break;
            case PassengerJourneyController.JourneyStage.LuggageSecurity:
                requiredRole = PassengerJourneyStationRole.LuggageSecurity;
                break;
            case PassengerJourneyController.JourneyStage.AwaitingBoarding:
                if (!boardingCallReceived)
                {
                    state = JourneyState.WaitingForBoarding;
                    if (interactions != null)
                    {
                        interactions.StopJourneyInteractions();
                        interactions.SetExternallyControlled(false);
                    }
                    return;
                }

                if (!passengerJourney.CallForBoarding())
                    return;
                goto case PassengerJourneyController.JourneyStage.BoardingDesk;

            case PassengerJourneyController.JourneyStage.BoardingDesk:
                requiredRole = PassengerJourneyStationRole.BoardingDesk;
                break;
            case PassengerJourneyController.JourneyStage.DeparturesArea:
                if (!passengerJourney.BeginBoardingGateJourney())
                    return;
                goto case PassengerJourneyController.JourneyStage.TravellingToBoardingGate;

            case PassengerJourneyController.JourneyStage.TravellingToBoardingGate:
                if (airportShuttleRouteEnabled)
                {
                    TryStartAirportShuttleWalk();
                    return;
                }

                state = JourneyState.WalkingToTerminal;
                if (!movement.MoveToAllowingOccupiedEndpointsQueued(
                        departureGatePosition, null, departureGateFootprint))
                {
                    state = JourneyState.ProcessingDepartureJourney;
                    nextDepartureStationRetryTime = GameTimeManager.SimulationTime + 10d;
                    Debug.LogWarning(
                        $"AirlinePassengerAgent: No route to boarding gate for {flightOperationId}; will retry.",
                        this);
                }
                else
                {
                    nextDepartureStationRetryTime = double.PositiveInfinity;
                }
                return;
            default:
                return;
        }

        string requiredCompatibilityKey =
            passengerJourney.CurrentStage == PassengerJourneyController.JourneyStage.BaggageDrop
                ? passengerJourney.CheckInCompatibilityKey
                : null;
        bool requireCompatibleBaggageDrop =
            passengerJourney.CurrentStage == PassengerJourneyController.JourneyStage.CheckIn &&
            passengerJourney.HasLuggage;

        InteractionProvider provider = null;
        PlacedBuilding stationBuilding = null;
        string selectedCompatibilityKey = null;

        // Every mandatory journey station uses the same walking/queue/service
        // score. Boarding desks additionally remain restricted to this flight's
        // assigned aircraft gate; a missing gate must fail closed.
        bool hasRequiredGate =
            requiredRole != PassengerJourneyStationRole.BoardingDesk ||
            !string.IsNullOrWhiteSpace(departureGateStableId);
        movement.SetSecurityScreeningApproach(
            requiredRole == PassengerJourneyStationRole.LuggageSecurity ||
            requiredRole == PassengerJourneyStationRole.BodySecurity);
        bool foundStation = hasRequiredGate &&
            PassengerJourneyController.TryFindBestStation(
                requiredRole,
                transform.position,
                movement,
                requiredCompatibilityKey,
                requireCompatibleBaggageDrop,
                requiredRole == PassengerJourneyStationRole.BoardingDesk
                    ? departureGateStableId
                    : null,
                out provider,
                out stationBuilding,
                out selectedCompatibilityKey);

        if (!foundStation)
        {
            movement.SetSecurityScreeningApproach(false);
            nextDepartureStationRetryTime = GameTimeManager.SimulationTime + 10d;
            Debug.LogWarning(
                $"AirlinePassengerAgent: No available {requiredRole} station for {flightOperationId}.",
                this);
            return;
        }

        InteractionDefinition selectedDefinition = null;
        IReadOnlyList<InteractionDefinition> definitions = provider.Interactions;
        for (int i = 0; i < definitions.Count; i++)
        {
            if (provider.CanOffer(definitions[i]))
            {
                selectedDefinition = definitions[i];
                break;
            }
        }

        if (selectedDefinition != null &&
            passengerJourney.CurrentStage == PassengerJourneyController.JourneyStage.CheckIn &&
            passengerJourney.HasLuggage)
        {
            passengerJourney.SetCheckInCompatibilityKey(selectedCompatibilityKey);
        }

        if (selectedDefinition == null ||
            !interactions.BeginMandatoryInteraction(
                provider, selectedDefinition, null, stationBuilding))
        {
            movement.SetSecurityScreeningApproach(false);
            nextDepartureStationRetryTime = GameTimeManager.SimulationTime + 10d;
            Debug.LogWarning(
                $"AirlinePassengerAgent: Could not start {requiredRole} interaction for {flightOperationId}.",
                this);
            return;
        }

        state = JourneyState.ProcessingDepartureJourney;
        nextDepartureStationRetryTime = double.PositiveInfinity;
    }

    private void CacheComponents()
    {
        if (movement == null)
            movement = GetComponent<PedestrianMovementController>();
        if (accessProfile == null)
            accessProfile = GetComponent<PedestrianAccessProfile>();
        if (needs == null)
            needs = GetComponent<UtilityNeeds>();
        if (identity == null)
            identity = GetComponent<PassengerIdentity>();
        if (interactions == null)
            interactions = GetComponent<InteractionController>();
        if (environmentMonitor == null)
            environmentMonitor = GetComponent<EnvironmentScoreMonitor>();
        if (visitorExperience == null)
            visitorExperience = GetComponent<AirportVisitorExperience>();
        if (passengerJourney == null)
            passengerJourney = GetComponent<PassengerJourneyController>();

        if (passengerRenderers == null)
        {
            passengerRenderers = GetComponentsInChildren<Renderer>(true);
            rendererEnabledBeforeBoarding = new bool[passengerRenderers.Length];
        }

        if (passengerColliders == null)
        {
            passengerColliders = GetComponentsInChildren<Collider>(true);
            colliderEnabledBeforeBoarding = new bool[passengerColliders.Length];
        }
    }

    private void HideWhileOnBus()
    {
        for (int i = 0; i < passengerRenderers.Length; i++)
        {
            Renderer passengerRenderer = passengerRenderers[i];
            if (passengerRenderer == null)
                continue;

            rendererEnabledBeforeBoarding[i] = passengerRenderer.enabled;
            passengerRenderer.enabled = false;
        }

        for (int i = 0; i < passengerColliders.Length; i++)
        {
            Collider passengerCollider = passengerColliders[i];
            if (passengerCollider == null)
                continue;

            colliderEnabledBeforeBoarding[i] = passengerCollider.enabled;
            passengerCollider.enabled = false;
        }
    }

    private void RestoreAfterBus()
    {
        for (int i = 0; i < passengerRenderers.Length; i++)
            if (passengerRenderers[i] != null)
                passengerRenderers[i].enabled = rendererEnabledBeforeBoarding[i];

        for (int i = 0; i < passengerColliders.Length; i++)
            if (passengerColliders[i] != null)
                passengerColliders[i].enabled = colliderEnabledBeforeBoarding[i];
    }

    /// <summary>
    /// Initializes a passenger for one scheduled flight. The operation ID
    /// prevents passengers from different flights being mixed in a bus group.
    /// </summary>
    public bool Initialize(
        string operationId,
        PassengerIdentity.TransportMode transportMode,
        bool isArrivingPassenger = false,
        bool hasCheckedBaggage = false,
        BaggageZone baggageClaimZone = null)
    {
        CacheComponents();

        if (string.IsNullOrWhiteSpace(operationId) ||
            movement == null || needs == null || identity == null)
        {
            return false;
        }

        if (isArrivingPassenger &&
            hasCheckedBaggage &&
            baggageClaimZone == null)
            return false;

        flightOperationId = operationId;
        airportShuttleRouteEnabled = false;
        airportShuttleStopFootprint = null;
        airportShuttleStopPosition = Vector3.zero;
        airportArrivalShuttleRouteEnabled = false;
        airportArrivalShuttleStopPosition = Vector3.zero;
        airportArrivalShuttleGateFootprint = null;
        nextAirportArrivalShuttleRetryTime = double.PositiveInfinity;
        identity.Initialize(transportMode);
        if (passengerJourney == null)
            passengerJourney = gameObject.AddComponent<PassengerJourneyController>();

        if (isArrivingPassenger)
        {
            assignedBaggageClaimZone =
                hasCheckedBaggage ? baggageClaimZone : null;
            passengerJourney.InitializeArrival(
                hasCheckedBaggage, assignedBaggageClaimZone);
            if (accessProfile == null)
                accessProfile = GetComponent<PedestrianAccessProfile>();
            if (accessProfile == null)
                accessProfile = gameObject.AddComponent<PedestrianAccessProfile>();

            // Arriving passengers were screened at their origin airport and
            // are allowed through the critical apron to reach the terminal exit.
            accessProfile.SetSecurityScreened(true);
            accessProfile.SetCriticalAreaAccess(true);
            // Passengers with checked baggage must remain in the secured area
            // until they have collected their assigned suitcase.
            accessProfile.SetUnsecureAreaAccess(!hasCheckedBaggage);
        }
        else
        {
            assignedBaggageClaimZone = null;
            passengerJourney.InitializeDeparture(hasCheckedBaggage);
            if (accessProfile == null)
                accessProfile = GetComponent<PedestrianAccessProfile>();
            if (accessProfile != null)
                accessProfile.ResetSecurityClearance();
        }

        needs.ResetForNewVisit();

        // These visitor systems must start with the passenger, just as they do
        // for other airport visitors. Enabling invokes their normal OnEnable
        // registration and experience-tracking setup.
        if (interactions != null)
        {
            interactions.enabled = true;
            interactions.ResetOptionalInteractionSuppression();
        }
        if (environmentMonitor != null)
            environmentMonitor.enabled = true;
        if (visitorExperience != null)
            visitorExperience.enabled = true;

        boardingCallReceived = false;
        state = JourneyState.Uninitialized;
        return true;
    }

    /// <summary>
    /// Applies the flight-wide checked-baggage assignment after passenger
    /// initialization succeeds and before the departure journey begins.
    /// </summary>
    public void SetCheckedBaggage(bool hasCheckedBaggage)
    {
        if (passengerJourney == null)
            CacheComponents();

        if (passengerJourney != null &&
            passengerJourney.Direction == PassengerJourneyController.JourneyDirection.Departure &&
            passengerJourney.CurrentStage == PassengerJourneyController.JourneyStage.CheckIn)
        {
            passengerJourney.InitializeDeparture(hasCheckedBaggage);
        }
    }

    /// <summary>Sets the visitor's remaining airport experience to zero.</summary>
    public void SetVisitorExperienceToZero()
    {
        if (visitorExperience == null)
            visitorExperience = GetComponent<AirportVisitorExperience>();

        if (visitorExperience != null)
            visitorExperience.SetExperienceToZero();
    }

    /// <summary>
    /// Converts a departing passenger who missed the aircraft into an arriving
    /// visitor so the coordinator can return them using their original transport.
    /// </summary>
    public bool PrepareForMissedFlightReturn()
    {
        if (state == JourneyState.OnAircraft ||
            state == JourneyState.Completed ||
            state == JourneyState.Abandoned)
            return false;

        CacheComponents();
        if (passengerJourney == null)
            passengerJourney = gameObject.AddComponent<PassengerJourneyController>();

        SetVisitorExperienceToZero();
        passengerJourney.InitializeArrival(false);

        if (accessProfile == null)
            accessProfile = GetComponent<PedestrianAccessProfile>();
        if (accessProfile == null)
            accessProfile = gameObject.AddComponent<PedestrianAccessProfile>();

        accessProfile.SetSecurityScreened(true);
        accessProfile.SetCriticalAreaAccess(true);
        accessProfile.SetUnsecureAreaAccess(true);

        if (interactions != null)
        {
            interactions.SetExternallyControlled(false);
            interactions.ResetOptionalInteractionSuppression();
        }

        boardingCallReceived = false;
        return true;
    }

    /// <summary>Called by the flight coordinator when this passenger's aircraft starts boarding.</summary>
    public void NotifyBoardingStarted()
    {
        boardingCallReceived = true;
        if (interactions != null)
            interactions.SuppressOptionalInteractions();

        if (passengerJourney == null ||
            passengerJourney.Direction != PassengerJourneyController.JourneyDirection.Departure ||
            passengerJourney.CurrentStage != PassengerJourneyController.JourneyStage.AwaitingBoarding)
            return;

        if (accessProfile == null)
            accessProfile = GetComponent<PedestrianAccessProfile>();
        if (accessProfile != null)
            accessProfile.SetCriticalAreaAccess(true);

        state = JourneyState.ProcessingDepartureJourney;
        nextDepartureStationRetryTime = GameTimeManager.SimulationTime;
        BeginNextDepartureStage();
    }

    /// <summary>
    /// Starts the arriving passenger's walk from the aircraft to the
    /// airport-side shuttle waiting point. This leg does not advance the
    /// passenger's normal arrival journey.
    /// </summary>
    public bool WalkToArrivalAirportShuttleStop(
        Vector3 waitingPosition,
        PlacedBuilding gateFootprint)
    {
        CacheComponents();
        if (movement == null || !IsArrivingPassenger ||
            state == JourneyState.OnBus ||
            state == JourneyState.Completed ||
            state == JourneyState.Abandoned)
            return false;

        airportArrivalShuttleRouteEnabled = true;
        airportArrivalShuttleStopPosition = waitingPosition;
        airportArrivalShuttleGateFootprint = gateFootprint;
        busStopPosition = waitingPosition;
        busStopGateFootprint = gateFootprint;
        waitingBusStopFootprint = gateFootprint;
        nextAirportArrivalShuttleRetryTime = GameTimeManager.SimulationTime;
        state = JourneyState.WaitingForArrivalShuttleRoute;
        return TryStartArrivalAirportShuttleWalk();
    }

    private bool TryStartArrivalAirportShuttleWalk()
    {
        if (!airportArrivalShuttleRouteEnabled || movement == null)
            return false;

        if (movement.IsMoving || movement.IsPathPending)
            movement.Stop();

        if (interactions != null)
        {
            interactions.SetJourneyInteractions(
                true,
                airportArrivalShuttleStopPosition,
                airportArrivalShuttleGateFootprint,
                airportArrivalShuttleGateFootprint);
            interactions.SetExternallyControlled(true);
        }

        state = JourneyState.WalkingToBusStop;
        if (!movement.MoveToAllowingOccupiedEndpointsQueued(
                airportArrivalShuttleStopPosition,
                airportArrivalShuttleGateFootprint,
                airportArrivalShuttleGateFootprint))
        {
            state = JourneyState.WaitingForArrivalShuttleRoute;
            nextAirportArrivalShuttleRetryTime =
                GameTimeManager.SimulationTime + 10d;
            return false;
        }

        nextAirportArrivalShuttleRetryTime = double.PositiveInfinity;
        return true;
    }

    /// <summary>
    /// Leaves the airport shuttle at the terminal and restores the passenger
    /// without advancing the normal arrival journey. PassengerCoordinator
    /// then starts baggage claim or the passenger's usual onward transport.
    /// </summary>
    public bool DisembarkAtArrivalTerminal(
        Vector3 disembarkPosition,
        PlacedBuilding terminalStopFootprint)
    {
        CacheComponents();
        if (!airportArrivalShuttleRouteEnabled ||
            state != JourneyState.OnBus)
            return false;

        transform.SetParent(null, true);
        RestoreAfterBus();

        // The bus controller supplies the selected door's ground position.
        // Align the passenger's collider/renderer bounds to that ground point
        // instead of placing the passenger root pivot directly on the floor.
        transform.position = disembarkPosition;
        if (movement != null)
            movement.AlignFeetToGround(disembarkPosition);

        airportArrivalShuttleRouteEnabled = false;
        airportArrivalShuttleGateFootprint = null;
        busStopPosition = Vector3.zero;
        busStopGateFootprint = null;
        waitingBusStopFootprint = null;
        nextAirportArrivalShuttleRetryTime = double.PositiveInfinity;
        if (interactions != null)
        {
            interactions.StopJourneyInteractions();
            interactions.SetExternallyControlled(false);
        }

        state = JourneyState.Uninitialized;
        return true;
    }

    public bool WalkToBaggageClaim(BaggageZone baggageClaimZone)
    {
        CacheComponents();

        if (movement == null ||
            passengerJourney == null ||
            passengerJourney.Direction !=
                PassengerJourneyController.JourneyDirection.Arrival ||
            passengerJourney.CurrentStage !=
                PassengerJourneyController.JourneyStage.BaggageClaim ||
            baggageClaimZone == null ||
            baggageClaimZone != passengerJourney.AssignedBaggageClaimZone)
        {
            return false;
        }

        assignedBaggageClaimZone = baggageClaimZone;
        assignedBaggageClaimZone.PassengerBaggageAvailable -=
            HandleBaggageClaimPackagesAvailable;
        assignedBaggageClaimZone.PassengerBaggageAvailable +=
            HandleBaggageClaimPackagesAvailable;

        if (interactions != null)
        {
            interactions.SetJourneyInteractions(
                true,
                baggageClaimZone.PassengerAccessPosition,
                null,
                baggageClaimZone.Building);
        }

        state = JourneyState.WaitingForBaggageClaimRoute;
        nextBaggageClaimRetryTime = GameTimeManager.SimulationTime;
        TryStartBaggageClaimRoute();
        return true;
    }

    private bool TryStartBaggageClaimRoute()
    {
        if (movement == null || assignedBaggageClaimZone == null)
            return false;

        if (movement.IsMoving || movement.IsPathPending)
            movement.Stop();

        state = JourneyState.WalkingToBaggageClaim;
        if (!movement.MoveToAllowingOccupiedEndpointsQueued(
                assignedBaggageClaimZone.PassengerAccessPosition,
                null,
                assignedBaggageClaimZone.Building))
        {
            state = JourneyState.WaitingForBaggageClaimRoute;
            nextBaggageClaimRetryTime =
                GameTimeManager.SimulationTime + 10d;
            return false;
        }

        nextBaggageClaimRetryTime = double.PositiveInfinity;
        return true;
    }

    private void HandleBaggageClaimPackagesAvailable()
    {
        if (state == JourneyState.WaitingForBaggage &&
            assignedBaggageClaimZone != null)
        {
            TryCollectBaggageAtClaim();
        }
    }

    private bool TryCollectBaggageAtClaim()
    {
        if (assignedBaggageClaimZone == null ||
            !assignedBaggageClaimZone.TryCollectPassengerBaggage(flightOperationId))
            return false;

        if (passengerJourney == null ||
            !passengerJourney.CompleteBaggageClaim())
            return false;

        UnsubscribeFromBaggageClaimZone();
        assignedBaggageClaimZone = null;

        // Baggage claim is the point at which arriving checked-baggage
        // passengers are allowed to leave the secured area.
        if (accessProfile != null)
            accessProfile.SetUnsecureAreaAccess(true);

        state = JourneyState.Uninitialized;

        if (interactions != null)
        {
            interactions.StopJourneyInteractions();
            interactions.SetExternallyControlled(false);
        }

        ReachedBaggageClaim?.Invoke(this);
        return true;
    }

    private void UnsubscribeFromBaggageClaimZone()
    {
        if (assignedBaggageClaimZone != null)
        {
            assignedBaggageClaimZone.PassengerBaggageAvailable -=
                HandleBaggageClaimPackagesAvailable;
        }
    }

    /// <summary>
    /// Configures the passenger's own departure route to use the airport shuttle.
    /// The route is selected by BeginNextDepartureStage, not by the bus controller.
    /// </summary>
    public void ConfigureAirportShuttleRoute(
        Vector3 stopPosition,
        PlacedBuilding stopFootprint)
    {
        airportShuttleStopPosition = stopPosition;
        airportShuttleStopFootprint = stopFootprint;
        airportShuttleRouteEnabled = true;
    }

    private void TryStartAirportShuttleWalk()
    {
        if (airportShuttleStopFootprint == null)
        {
            state = JourneyState.ProcessingDepartureJourney;
            nextDepartureStationRetryTime =
                GameTimeManager.SimulationTime + 10d;
            Debug.LogWarning(
                $"AirlinePassengerAgent: Airport shuttle stop building is missing for flight {flightOperationId}; will retry.",
                this);
            return;
        }

        // The bus is already parked at this exact stop position. Route the
        // passenger straight to the bus instead of selecting a separate
        // pavement-side waiting position.
        busStopPosition = airportShuttleStopPosition;
        busStopGateFootprint = null;
        waitingBusStopFootprint = airportShuttleStopFootprint;

        if (interactions != null)
        {
            interactions.SetJourneyInteractions(
                true, busStopPosition, null, airportShuttleStopFootprint);
        }

        state = JourneyState.WalkingToBusStop;
        if (!movement.MoveToAllowingOccupiedEndpointsQueued(
                busStopPosition, null, airportShuttleStopFootprint))
        {
            state = JourneyState.ProcessingDepartureJourney;
            nextDepartureStationRetryTime =
                GameTimeManager.SimulationTime + 10d;
            if (interactions != null)
            {
                interactions.StopJourneyInteractions();
                interactions.SetExternallyControlled(false);
            }
            Debug.LogWarning(
                $"AirlinePassengerAgent: Could not start the direct pedestrian route to the waiting airport bus for flight {flightOperationId}; will retry.",
                this);
            return;
        }

        nextDepartureStationRetryTime = double.PositiveInfinity;
    }

    /// <summary>
    /// Leaves the airport shuttle at the aircraft stop point and returns
    /// the passenger to the existing aircraft-boarding state machine.
    /// </summary>
    public bool DisembarkAtAircraftGate(
        Vector3 disembarkPosition,
        PlacedBuilding gateFootprint = null)
    {
        CacheComponents();

        if (state != JourneyState.OnBus)
            return false;

        transform.SetParent(null, true);
        RestoreAfterBus();

        // The selected aircraft door marks the ground-level exit position.
        // Keep its horizontal placement, but align the passenger's body bounds
        // so the root pivot height does not sink the passenger into the ground.
        transform.position = disembarkPosition;
        if (movement != null)
            movement.AlignFeetToGround(disembarkPosition);

        departureGatePosition = disembarkPosition;
        departureGateFootprint = gateFootprint;
        pendingTerminalFallback = false;
        airportShuttleRouteEnabled = false;
        airportShuttleStopFootprint = null;

        if (gateFootprint != null &&
            passengerJourney != null &&
            passengerJourney.CurrentStage ==
                PassengerJourneyController.JourneyStage.TravellingToBoardingGate)
        {
            passengerJourney.ReachBoardingGate();
        }

        if (interactions != null)
        {
            interactions.StopJourneyInteractions();
            // The shuttle has delivered this departing passenger to the
            // aircraft gate. Keep Utility AI interactions disabled while the
            // coordinator completes the immediate aircraft boarding handoff.
            interactions.SetExternallyControlled(true);
        }

        // AtBoardingGate is preserved. PassengerCoordinator can now pick
        // this passenger up through its existing AtTerminal boarding flow.
        state = JourneyState.AtTerminal;
        return true;
    }

    /// <summary>
    /// Leaves the shuttle at its bus door, then walks to the selected aircraft
    /// door before becoming eligible for the normal aircraft boarding queue.
    /// </summary>
    public bool DisembarkAtAircraftGateAndWalk(
        Vector3 busExitPosition,
        Vector3 aircraftDoorPosition,
        PlacedBuilding gateFootprint)
    {
        CacheComponents();

        if (state != JourneyState.OnBus || movement == null)
            return false;

        transform.SetParent(null, true);
        RestoreAfterBus();
        transform.position = busExitPosition;
        movement.AlignFeetToGround(busExitPosition);

        departureGatePosition = aircraftDoorPosition;
        departureGateFootprint = gateFootprint;
        pendingTerminalFallback = false;
        airportShuttleRouteEnabled = false;
        airportShuttleStopFootprint = null;

        if (interactions != null)
        {
            interactions.StopJourneyInteractions();
            interactions.SetExternallyControlled(true);
        }

        // Keep the journey at TravellingToBoardingGate while walking. The
        // arrival callback advances it only after the passenger reaches the
        // aircraft door, so the boarding queue cannot board them prematurely.
        state = JourneyState.WalkingToTerminal;
        if (movement.MoveToAllowingOccupiedEndpointsQueued(
                aircraftDoorPosition, null, gateFootprint))
            return true;

        state = JourneyState.ProcessingDepartureJourney;
        nextDepartureStationRetryTime = GameTimeManager.SimulationTime + 1d;
        return true;
    }

    public bool WalkToBusStop(
        Vector3 stopPosition,
        PlacedBuilding gateFootprint = null,
        PlacedBuilding busStopFootprint = null)
    {
        CacheComponents();

        if (movement == null || state == JourneyState.OnBus ||
            state == JourneyState.Completed || state == JourneyState.Abandoned)
        {
            return false;
        }

        if (passengerJourney != null &&
            !passengerJourney.BeginTransport(
                PassengerJourneyController.TransportDestination.BusStop))
            return false;

        busStopPosition = stopPosition;
        busStopGateFootprint = gateFootprint;
        waitingBusStopFootprint = busStopFootprint;

        if (interactions != null)
            interactions.SetJourneyInteractions(
                true, stopPosition, gateFootprint, busStopFootprint);

        state = JourneyState.WalkingToBusStop;
        if (!movement.MoveToAllowingOccupiedEndpointsQueued(
                stopPosition, gateFootprint, busStopFootprint))
        {
            state = JourneyState.Uninitialized;
            if (passengerJourney != null)
                passengerJourney.CancelTransport();
            if (interactions != null)
            {
                interactions.StopJourneyInteractions();
                interactions.SetExternallyControlled(false);
            }
            return false;
        }

        return true;
    }

    public void BeginWaitingForBus()
    {
        if (state == JourneyState.WalkingToBusStop ||
            state == JourneyState.Uninitialized)
        {
            if (movement != null && movement.IsMoving)
                movement.Stop();

            state = JourneyState.WaitingForBus;
            if (passengerJourney != null &&
                !airportArrivalShuttleRouteEnabled)
                passengerJourney.ReachTransport();

            if (airportShuttleRouteEnabled ||
                airportArrivalShuttleRouteEnabled)
            {
                // The airport shuttle is already at the destination. Do not
                // start a separate waiting-area or need-interaction phase;
                // leave the passenger ready for the bus to board immediately.
                if (interactions != null)
                {
                    interactions.StopJourneyInteractions();
                    interactions.SetExternallyControlled(true);
                }
            }
            else
            {
                // Other bus journeys retain their normal waiting behaviour.
                ResumeWaitingForBusNeeds();
            }
        }
    }

    public void ResumeWaitingForBusNeeds()
    {
        if (state != JourneyState.WaitingForBus || interactions == null)
            return;

        interactions.SetJourneyInteractions(
            true,
            busStopPosition,
            busStopGateFootprint,
            waitingBusStopFootprint);
    }

    public void PauseWaitingForBusNeedsForBoarding()
    {
        if (state != JourneyState.WaitingForBus || interactions == null)
            return;

        interactions.StopJourneyInteractions();
        interactions.SetExternallyControlled(true);
    }

    public void BeginBoarding()
    {
        if (state == JourneyState.WaitingForBus)
            state = JourneyState.Boarding;
    }

    public void SetOnBus()
    {
        if (state == JourneyState.Boarding)
        {
            if (movement != null && movement.IsMoving)
                movement.Stop();

            state = JourneyState.OnBus;
            if (passengerJourney != null)
                passengerJourney.CompleteTransportJourney();
        }
    }

    /// <summary>Boards a bus, including passengers spawned directly into its departing manifest.</summary>
    public bool BoardBus(Transform busTransform)
    {
        return BoardBus(busTransform, null);
    }

    /// <summary>
    /// Boards through the selected physical bus door. The passenger remains
    /// parented to the bus root while travelling, positioned at that door's
    /// local position until hidden by the existing onboard representation.
    /// </summary>
    public bool BoardBus(Transform busTransform, Transform busDoor)
    {
        CacheComponents();
        if (busTransform == null || state == JourneyState.Completed ||
            state == JourneyState.Abandoned || state == JourneyState.OnBus)
            return false;

        if (movement != null && (movement.IsMoving || movement.IsPathPending))
            movement.Stop();

        if (interactions != null)
            interactions.SetExternallyControlled(true);

        Vector3 boardingPosition = busDoor != null
            ? busDoor.position
            : transform.position;

        // Parent to the bus root so door transforms remain stable children
        // and passenger cleanup does not depend on a particular door object.
        transform.SetParent(busTransform, true);
        transform.position = boardingPosition;
        transform.localRotation = Quaternion.identity;
        HideWhileOnBus();

        state = JourneyState.OnBus;
        if (passengerJourney != null &&
            !airportArrivalShuttleRouteEnabled)
            passengerJourney.CompleteTransportJourney();
        return true;
    }

    /// <summary>
    /// Starts an outbound passenger at a car drop-off point and walks them
    /// towards their assigned aircraft gate/terminal destination.
    /// </summary>
    public bool WalkToTerminalFromCar(
        Vector3 terminalPosition,
        PlacedBuilding carFootprint = null,
        PlacedBuilding gateFootprint = null)
    {
        CacheComponents();
        if (movement == null || state == JourneyState.OnCar ||
            state == JourneyState.Completed || state == JourneyState.Abandoned)
            return false;

        departureGatePosition = terminalPosition;
        departureGateFootprint = gateFootprint;

        if (passengerJourney != null &&
            passengerJourney.Direction == PassengerJourneyController.JourneyDirection.Departure)
        {
            if (interactions != null)
                interactions.SetExternallyControlled(false);

            state = JourneyState.ProcessingDepartureJourney;
            nextDepartureStationRetryTime = GameTimeManager.SimulationTime;
            BeginNextDepartureStage();
            return state == JourneyState.ProcessingDepartureJourney;
        }

        if (interactions != null)
            interactions.SetJourneyInteractions(
                true, terminalPosition, carFootprint, gateFootprint);

        state = JourneyState.WalkingToTerminal;
        pendingTerminalFallback = true;
        pendingTerminalFallbackTarget = terminalPosition;
        pendingTerminalFallbackBuilding = gateFootprint;
        if (!movement.MoveToAllowingOccupiedEndpointsQueued(
                terminalPosition, carFootprint, gateFootprint))
        {
            state = JourneyState.Uninitialized;
            if (interactions != null)
            {
                interactions.StopJourneyInteractions();
                interactions.SetExternallyControlled(false);
            }
            return false;
        }

        return true;
    }

    /// <summary>Walks from the arrival gate to the assigned parked pickup car.</summary>
    public bool WalkToCarPickup(
        Vector3 pickupPosition,
        PlacedBuilding gateFootprint = null,
        PlacedBuilding parkingFootprint = null)
    {
        CacheComponents();
        if (movement == null || state == JourneyState.OnCar ||
            state == JourneyState.Completed || state == JourneyState.Abandoned)
            return false;

        if (passengerJourney != null &&
            !passengerJourney.BeginTransport(
                PassengerJourneyController.TransportDestination.PickupCar))
            return false;

        if (interactions != null)
            interactions.SetJourneyInteractions(
                true, pickupPosition, gateFootprint, parkingFootprint);

        state = JourneyState.WalkingToCarPickup;
        if (!movement.MoveToAllowingOccupiedEndpointsQueued(
                pickupPosition, gateFootprint, parkingFootprint))
        {
            state = JourneyState.Uninitialized;
            if (passengerJourney != null)
                passengerJourney.CancelTransport();
            if (interactions != null)
            {
                interactions.StopJourneyInteractions();
                interactions.SetExternallyControlled(false);
            }
            return false;
        }
        return true;
    }

    /// <summary>Boards a parked pickup car and is hidden while travelling home.</summary>
    public bool BoardCar(Transform carTransform)
    {
        CacheComponents();
        if (carTransform == null || state != JourneyState.AtCarPickup)
            return false;

        if (movement != null && (movement.IsMoving || movement.IsPathPending))
            movement.Stop();
        if (interactions != null)
            interactions.SetExternallyControlled(true);

        transform.SetParent(carTransform, false);
        transform.localPosition = Vector3.zero;
        transform.localRotation = Quaternion.identity;
        HideWhileOnBus();
        state = JourneyState.OnCar;
        if (passengerJourney != null)
            passengerJourney.CompleteTransportJourney();
        return true;
    }

    /// <summary>Completes the passenger's car journey when the pickup car exits.</summary>
    public void CompleteReturnCarJourney()
    {
        if (state != JourneyState.OnCar)
            return;

        transform.SetParent(null, true);
        state = JourneyState.Completed;
        Destroy(gameObject);
    }

    /// <summary>Boards the assigned aircraft through its selected AircraftDoor.</summary>
    public bool BoardAircraft(Transform aircraftTransform)
    {
        return BoardAircraft(aircraftTransform, null);
    }

    /// <summary>
    /// Places the passenger at the exact aircraft door transform before
    /// parenting them to the aircraft and hiding them for the flight.
    /// </summary>
    public bool BoardAircraft(
        Transform aircraftTransform,
        Transform aircraftDoor)
    {
        CacheComponents();
        if (aircraftTransform == null ||
            state != JourneyState.AtTerminal)
            return false;

        if (movement != null && (movement.IsMoving || movement.IsPathPending))
            movement.Stop();

        if (interactions != null)
            interactions.SetExternallyControlled(true);

        if (passengerJourney != null)
            passengerJourney.CompleteDepartureJourney();

        if (aircraftDoor != null)
        {
            transform.SetParent(aircraftTransform, true);
            transform.position = aircraftDoor.position;
            transform.rotation = aircraftDoor.rotation;
        }
        else
        {
            transform.SetParent(aircraftTransform, false);
            transform.localPosition = Vector3.zero;
            transform.localRotation = Quaternion.identity;
        }

        HideWhileOnBus();
        state = JourneyState.OnAircraft;
        return true;
    }

    /// <summary>Leaves the bus and resumes normal visitor behaviour while walking to the flight terminal.</summary>
    public bool DisembarkToTerminal(Vector3 terminalPosition)
    {
        return DisembarkToTerminal(transform.position, terminalPosition);
    }

    public bool DisembarkToTerminal(
        Vector3 disembarkPosition,
        Vector3 terminalPosition,
        PlacedBuilding busStopFootprint = null,
        PlacedBuilding gateFootprint = null)
    {
        CacheComponents();
        if (state != JourneyState.OnBus || movement == null)
            return false;

        // Detach before doing anything that can fail. A passenger who has
        // left the bus must never be re-parented to it: otherwise the bus
        // carries the passenger to its road exit and destroys the passenger.
        transform.SetParent(null, true);
        RestoreAfterBus();

        // Pedestrian pathfinding starts from walkable pedestrian space, not
        // the road cell at the bus's transform. Place the passenger at the
        // stop's pedestrian approach area before requesting the gate route.
        transform.position = disembarkPosition;

        // Match Flight School student spawning: the pathfinder supplies the
        // walkable ground point, then the body collider half-height raises
        // the passenger pivot clear of the floor.
        Collider passengerCollider = GetComponent<Collider>();
        if (passengerCollider == null)
            passengerCollider = GetComponentInChildren<Collider>();

        if (passengerCollider != null)
            transform.position += Vector3.up * passengerCollider.bounds.extents.y;

        departureGatePosition = terminalPosition;
        departureGateFootprint = gateFootprint;

        if (passengerJourney != null &&
            passengerJourney.Direction == PassengerJourneyController.JourneyDirection.Departure)
        {
            if (interactions != null)
                interactions.SetExternallyControlled(false);

            state = JourneyState.ProcessingDepartureJourney;
            nextDepartureStationRetryTime = GameTimeManager.SimulationTime;
            BeginNextDepartureStage();
            return true;
        }

        if (interactions != null)
            interactions.SetExternallyControlled(true);
        state = JourneyState.WalkingToTerminal;
        pendingTerminalFallback = true;
        pendingTerminalFallbackTarget = terminalPosition;
        pendingTerminalFallbackBuilding = gateFootprint;

        // Prefer a direct route. If the exact gate point is blocked, the
        // queued failure callback requests a nearby walkable approach.
        if (!movement.MoveToAllowingOccupiedEndpointsQueued(
                terminalPosition, busStopFootprint, gateFootprint))
        {
            Debug.LogWarning(
                $"AirlinePassengerAgent: Passenger {flightOperationId} was detached at the bus stop but no pedestrian route to the terminal could be found.",
                this);
        }

        // Disembarking succeeds even if pathfinding fails: the passenger is
        // no longer onboard and must not be carried away with the bus.
        return true;
    }

    public bool RedirectToTerminal(Vector3 terminalPosition)
    {
        CacheComponents();
        if (movement == null ||
            (state != JourneyState.WalkingToTerminal && state != JourneyState.AtTerminal))
            return false;

        JourneyState previousState = state;
        state = JourneyState.WalkingToTerminal;
        pendingTerminalFallback = true;
        pendingTerminalFallbackTarget = terminalPosition;
        pendingTerminalFallbackBuilding = departureGateFootprint;
        if (interactions != null)
            interactions.SetExternallyControlled(true);

        if (!movement.MoveToQueued(terminalPosition, PedestrianPathfinder.PathRequestPriority.Mandatory))
        {
            state = previousState;
            if (interactions != null && previousState == JourneyState.AtTerminal)
                interactions.SetExternallyControlled(false);
            return false;
        }

        return true;
    }

    public void BeginWalkingToTerminal(Vector3 terminalPosition)
    {
        if (state == JourneyState.OnBus)
            DisembarkToTerminal(terminalPosition);
    }

    public void CompleteJourney()
    {
        if (movement != null && (movement.IsMoving || movement.IsPathPending))
            movement.Stop();

        state = JourneyState.Completed;
    }

    /// <summary>Completes a homebound passenger's bus trip as the bus leaves the airport road network.</summary>
    public void CompleteReturnBusJourney()
    {
        if (state != JourneyState.OnBus)
            return;

        transform.SetParent(null, true);
        if (interactions != null)
            interactions.SetExternallyControlled(false);
        CompleteJourney();
        Destroy(gameObject);
    }

    public void AbandonJourney()
    {
        if (movement != null && (movement.IsMoving || movement.IsPathPending))
            movement.Stop();

        UnsubscribeFromBaggageClaimZone();
        assignedBaggageClaimZone = null;
        state = JourneyState.Abandoned;
    }
}
