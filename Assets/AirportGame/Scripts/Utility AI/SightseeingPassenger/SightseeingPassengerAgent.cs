using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Individual sightseeing passenger. Uses the airport's normal pedestrian
/// pathfinding, needs and interaction queue, and returns to its own car.
/// </summary>
[DisallowMultipleComponent]
public class SightseeingPassengerAgent : MonoBehaviour
{
    public enum PassengerState
    {
        Initializing, QueuedForCheckIn, WalkingToCheckIn, CheckingIn,
        WaitingInTerminal, SecurityScreening, GatheringForBoarding, WalkingToAircraft, OnBoard, WalkingToCar, OnCar, Completed, ExitingSecurityZone
    }

    [Header("Runtime")]
    [SerializeField] private PassengerState state = PassengerState.Initializing;
    [SerializeField] private int ticketPricePaid;
    [SerializeField] private bool hasTicket;

    private SightseeingPassengerManager manager;
    private TrafficTestVehicle vehicle;
    private PedestrianMovementController movement;
    private UtilityNeeds needs;
    private InteractionController interactionController;
    private PilotWanderingController pilotWanderingController;
    private PedestrianPathfinder pathfinder;
    private InteractionProvider checkInProvider;
    private InteractionDefinition checkInDefinition;
    private InteractionQueue checkInQueue;
    private Coroutine checkInRoutine;
    private Renderer[] renderers;
    private Collider[] colliders;
    private bool reservationHeld;
    private bool needsPaused;
    private double nextQueueRefresh;
    private Vector3 lastRequestedQueuePosition;
    private bool hasRequestedQueuePosition;
    private double nextWander;

    private sealed class FoundationCache
    {
        public readonly List<Vector2Int> cells = new List<Vector2Int>();
        public bool dirty = true;
    }

    private static readonly Dictionary<GridSurface, FoundationCache> FoundationCaches =
        new Dictionary<GridSurface, FoundationCache>();

    private static readonly HashSet<SightseeingPassengerAgent> ActivePassengers =
        new HashSet<SightseeingPassengerAgent>();

    private struct SeatOption
    {
        public InteractionProvider Provider;
        public InteractionDefinition Definition;
    }

    private static readonly List<InteractionProvider> NearbySeatProviders =
        new List<InteractionProvider>(64);
    private static readonly List<SeatOption> AvailableSeatOptions =
        new List<SeatOption>(32);
    private const double SeatRestDurationGameSeconds = 600d;

    private GridManager gridManager;
    private GridSurface gridSurface;
    private FoundationCache foundationCache;
    private GridSurface subscribedFoundationSurface;
    private RoomPurposeController roomPurposeController;
    private PedestrianAccessProfile accessProfile;
    private double nextCarRetry;
    private int carRetries;
    private AirportSecurityManager airportSecurityManager;
    private int lastAirportSecurityValue = -1;
    private InteractionProvider restingSeatProvider;
    private InteractionDefinition restingSeatDefinition;
    private Vector3 seatRouteStartPosition;
    private Coroutine seatRestRoutine;
    private bool restingAtSeat;
    private bool securityScreeningActive;
    private bool securityScreeningPending;
    private Coroutine securityZoneExitRoutine;
    [SerializeField, Range(0f, 100f)] private float securityNeedUrgencyThreshold = 50f;
    private bool bodySearchCompletedForVisit;
    private double nextSecurityRetry;
    private const float SecurityRetryInterval = 5f;

    private enum PendingBoardingAction { None, Gathering, Boarding }
    private PendingBoardingAction pendingBoardingAction;
    private Vector3 pendingBoardingPosition;
    private SightseeingAircraftParkingSpot pendingParkingSpot;
    private SightseeingAircraftParkingSpot activeParkingSpot;

    public PassengerState State => state;
    public bool HasTicket => hasTicket;
    public bool IsOnBoard => state == PassengerState.OnBoard;
    public bool IsWalkingToAircraft => state == PassengerState.WalkingToAircraft;
    public bool IsGatheringForBoarding => state == PassengerState.GatheringForBoarding;
    public bool IsWalkingToCar => state == PassengerState.WalkingToCar;
    public bool IsOnCar => state == PassengerState.OnCar;
    public bool IsWalkingToCheckIn => state == PassengerState.QueuedForCheckIn ||
        state == PassengerState.WalkingToCheckIn || state == PassengerState.CheckingIn;
    public PedestrianMovementController Movement => movement;
    public float DebugSecondsUntilWanderDecision =>
        state == PassengerState.WaitingInTerminal
            ? Mathf.Max(0f, (float)(nextWander - GameTimeManager.SimulationTime))
            : -1f;

    public string DebugWanderDecision
    {
        get
        {
            if (!isActiveAndEnabled) return "Sightseeing passenger agent disabled";
            if (state != PassengerState.WaitingInTerminal)
                return "Inactive: passenger state is " + state;
            if (securityScreeningPending)
                return "Paused: security screening is pending";
            if (securityScreeningActive)
                return "Paused: body-security interaction is active";
            if (restingSeatProvider != null || restingAtSeat)
                return "Paused: passenger is completing the 10-minute seat rest";
            if (movement == null) return "Blocked: PedestrianMovementController missing";
            if (movement.IsPathPending) return "Waiting: route is pending in shared A* queue";
            if (movement.IsMoving) return "Waiting: passenger is following an active route";
            if (interactionController == null) return "Blocked: InteractionController missing";
            if (!interactionController.enabled) return "Blocked: InteractionController disabled";
            if (interactionController.DebugActivity != "None")
                return "Paused: interaction activity is " + interactionController.DebugActivity;
            if (GameTimeManager.SimulationTime < nextWander)
                return "Waiting for next decision interval";
            if (pathfinder == null) return "Blocked: PedestrianPathfinder missing";
            return "Eligible: next Update checks unmet needs before seat-rest or wandering";
        }
    }

    public void SetDepartureUrgency(float urgency)
    {
        if (needs != null && state != PassengerState.OnBoard &&
            state != PassengerState.Completed)
            needs.SetDepartureUrgency(urgency);
    }

    public void Initialize(
        SightseeingPassengerManager owner,
        TrafficTestVehicle assignedVehicle)
    {
        manager = owner;
        vehicle = assignedVehicle;
        ActivePassengers.Add(this);

        needs = GetComponent<UtilityNeeds>();
        if (needs == null) needs = gameObject.AddComponent<UtilityNeeds>();
        needs.enabled = true;

        movement = GetComponent<PedestrianMovementController>();
        if (movement == null) movement = gameObject.AddComponent<PedestrianMovementController>();
        movement.enabled = true;

        PedestrianAccessProfile accessProfile = GetComponent<PedestrianAccessProfile>();
        if (accessProfile == null)
            accessProfile = gameObject.AddComponent<PedestrianAccessProfile>();
        accessProfile.enabled = true;
        this.accessProfile = accessProfile;
        airportSecurityManager = FindAnyObjectByType<AirportSecurityManager>();
        ApplyInitialSecurityPolicy();

        interactionController = GetComponent<InteractionController>();
        if (interactionController == null)
            interactionController = gameObject.AddComponent<InteractionController>();
        interactionController.enabled = false;
        interactionController.InteractionCompleted -= HandleInteractionCompleted;
        interactionController.InteractionCompleted += HandleInteractionCompleted;
        interactionController.MandatoryInteractionCompleted -= HandleMandatoryInteractionCompleted;
        interactionController.MandatoryInteractionCompleted += HandleMandatoryInteractionCompleted;
        interactionController.MandatoryInteractionFailed -= HandleMandatoryInteractionFailed;
        interactionController.MandatoryInteractionFailed += HandleMandatoryInteractionFailed;

        // Passenger roaming is constrained to the assigned public terminal
        // area below; do not run the hobby-pilot's airport-wide wanderer.
        pilotWanderingController = GetComponent<PilotWanderingController>();
        if (pilotWanderingController != null)
            pilotWanderingController.enabled = false;

        pathfinder = FindAnyObjectByType<PedestrianPathfinder>();
        ResolveFoundationReferences();
        UpdateFoundationSurfaceSubscription();
        renderers = GetComponentsInChildren<Renderer>(true);
        colliders = GetComponentsInChildren<Collider>(true);

        movement.Arrived += HandleArrived;
        movement.PathFailed += HandlePathFailed;
        UpdateFoundationSurfaceSubscription();
        state = PassengerState.Initializing;
        nextWander = GameTimeManager.SimulationTime + Random.Range(3f, 8f);
    }

    public bool BeginCheckIn(InteractionProvider provider, InteractionDefinition definition, int price)
    {
        if (provider == null || definition == null || hasTicket ||
            state == PassengerState.OnBoard || state == PassengerState.Completed ||
            movement == null) return false;

        CancelCheckIn();
        checkInProvider = provider;
        checkInDefinition = definition;
        checkInQueue = provider.Queue;
        ticketPricePaid = Mathf.Max(0, price);

        if (checkInQueue != null && checkInQueue.QueueEnabled)
        {
            float travel = movement.EstimateDirectTravelTime(provider.InteractionPosition);
            if (float.IsInfinity(travel) || float.IsNaN(travel) ||
                !checkInQueue.TryJoin(this, definition, travel))
            {
                ClearCheckInReferences();
                return false;
            }

            state = PassengerState.QueuedForCheckIn;
            nextQueueRefresh = 0f;
            UpdateQueue();
            return true;
        }

        if (!provider.TryReserve(this, definition))
        {
            ClearCheckInReferences();
            return false;
        }

        reservationHeld = true;
        state = PassengerState.WalkingToCheckIn;
        if (!movement.MoveToQueued(provider, PedestrianPathfinder.PathRequestPriority.Mandatory))
        {
            CancelCheckIn();
            state = PassengerState.Initializing;
            return false;
        }
        return true;
    }

    private void Update()
    {
        RefreshSecurityPolicy();

        if (restingSeatProvider != null && state != PassengerState.WaitingInTerminal)
            CancelSeatRest();

        if (state == PassengerState.ExitingSecurityZone)
            return;

        if (state == PassengerState.SecurityScreening)
        {
            if (!securityScreeningActive &&
                GameTimeManager.SimulationTime >= nextSecurityRetry)
                TryBeginBodySecuritySearch();
            return;
        }

        if (state == PassengerState.QueuedForCheckIn)
        {
            UpdateQueue();
            return;
        }

        if (state == PassengerState.WaitingInTerminal)
        {
            UpdateWaiting();
            return;
        }

        if (state == PassengerState.WalkingToCar && !movement.IsMoving && !movement.IsPathPending &&
            GameTimeManager.SimulationTime >= nextCarRetry)
            TryReturnRoute();
    }

    private void UpdateQueue()
    {
        if (checkInProvider == null || !checkInProvider.InteractionsEnabled ||
            checkInQueue == null || !checkInQueue.QueueEnabled ||
            !checkInQueue.IsQueued(this))
        {
            CancelCheckIn();
            state = PassengerState.Initializing;
            return;
        }

        if (movement.IsPathPending)
            return;

        if (checkInQueue.IsActive(this))
        {
            hasRequestedQueuePosition = false;

            if (movement.IsAtInteractionApproach(checkInProvider))
            {
                BeginCheckInInteraction();
                return;
            }

            // A passenger may be promoted while walking to a waiting slot.
            // Replace that route immediately with the desk approach route.
            state = PassengerState.WalkingToCheckIn;
            if (!movement.MoveToQueued(checkInProvider, PedestrianPathfinder.PathRequestPriority.Mandatory)) HandleCheckInFailure();
            return;
        }

        if (GameTimeManager.SimulationTime < nextQueueRefresh) return;
        nextQueueRefresh = GameTimeManager.SimulationTime + 0.35f;
        Vector3 queuePosition = checkInQueue.GetQueuePosition(this);
        bool queueSlotChanged =
            !hasRequestedQueuePosition ||
            Vector3.Distance(lastRequestedQueuePosition, queuePosition) > 0.2f;

        // Compare against the requested slot, not movement.Destination.
        // The pathfinder may choose a nearby walkable cell, so those two
        // positions are not expected to be identical. Replanning every refresh
        // would continually interrupt the passenger before reaching the slot.
        if (queueSlotChanged)
        {
            PlacedBuilding deskBuilding =
                checkInProvider.GetComponentInParent<PlacedBuilding>();

            if (!movement.MoveToNearbyQueued(
                    queuePosition,
                    checkInProvider.InteractionPosition,
                    deskBuilding,
                    PedestrianPathfinder.PathRequestPriority.Mandatory))
            {
                HandleCheckInFailure();
                return;
            }

            lastRequestedQueuePosition = queuePosition;
            hasRequestedQueuePosition = true;
        }
    }

    private void BeginCheckInInteraction()
    {
        if (state == PassengerState.CheckingIn ||
            checkInProvider == null || checkInDefinition == null) return;
        if (checkInQueue != null && checkInQueue.QueueEnabled &&
            !checkInQueue.IsActive(this)) return;

        state = PassengerState.CheckingIn;
        movement.AlignToAnimationPoint(checkInProvider);
        if (checkInRoutine != null) StopCoroutine(checkInRoutine);
        checkInRoutine = StartCoroutine(CompleteCheckIn());
    }

    private IEnumerator CompleteCheckIn()
    {
        float duration = checkInDefinition != null
            ? Mathf.Max(0f, checkInDefinition.DurationSeconds) : 0f;
        float elapsed = 0f;
        while (elapsed < duration)
        {
            if (checkInProvider == null || !checkInProvider.InteractionsEnabled)
            {
                HandleCheckInFailure();
                yield break;
            }
            elapsed += GameTimeManager.SimulationDeltaTime;
            yield return null;
        }

        InteractionProvider completedProvider = checkInProvider;
        if (checkInQueue != null && checkInQueue.QueueEnabled)
            checkInQueue.Complete(this);
        else if (reservationHeld && completedProvider != null)
            completedProvider.ReleaseReservation(this, checkInDefinition);

        // The animation anchor can occupy the desk's blocked footprint.
        // Return to the saved walkable InteractionPoint before terminal roaming.
        if (completedProvider != null)
            movement.AlignToInteractionPoint(completedProvider);

        reservationHeld = false;
        ClearCheckInReferences();
        checkInRoutine = null;
        hasTicket = true;
        state = PassengerState.WaitingInTerminal;
        if (manager != null) manager.HandlePassengerCheckedIn(this, ticketPricePaid);
        if (interactionController != null) interactionController.enabled = true;
        nextWander = GameTimeManager.SimulationTime + Random.Range(3f, 8f);
        if (IsSecuritySearchRequired())
            securityScreeningPending = true;
    }

    private void UpdateWaiting()
    {
        // A reserved seat owns this passenger until the full rest timer ends.
        // Without this guard, the normal 8–18 second wander decision can run
        // during the rest, start another activity, and release/snap from the
        // current chair long before the 10-minute timer completes.
        if (securityScreeningPending)
        {
            if (movement == null || interactionController == null ||
                movement.IsMoving || movement.IsPathPending || interactionController.DebugActivity != "None")
                return;

            if (HasUrgentNeedsBeforeSecurity() &&
                interactionController.TryStartUrgentNeedInteraction())
                return;

            securityScreeningPending = false;
            BeginSecurityScreening();
            return;
        }

        if (restingSeatProvider != null || restingAtSeat)
            return;

        if (movement == null || movement.IsMoving || movement.IsPathPending ||
            interactionController == null || !interactionController.enabled ||
            interactionController.DebugActivity != "None" ||
            GameTimeManager.SimulationTime < nextWander || pathfinder == null)
            return;

        nextWander = GameTimeManager.SimulationTime + Random.Range(8f, 18f);

        // Handle any other worthwhile need before the optional seat-rest or
        // exploration roll. Candidate selection remains shared with all
        // other InteractionController users and respects access restrictions.
        if (interactionController.TryStartUrgentNeedInteraction())
            return;

        float activityRoll = Random.value;
        if (activityRoll < 0.95f && TryBeginSeatRest())
            return;
        if (activityRoll >= 0.95f && activityRoll < 0.96f &&
            interactionController.TryStartRandomNeedInteraction())
            return;

        if (gridManager == null || gridSurface == null)
        {
            ResolveFoundationReferences();
            if (gridManager == null || gridSurface == null) return;
        }

        UpdateFoundationSurfaceSubscription();
        RefreshFoundationCacheIfNeeded();
        if (foundationCache == null || foundationCache.cells.Count == 0) return;

        int candidateCount = foundationCache.cells.Count;
        int attempts = Mathf.Min(48, candidateCount);
        Vector2Int bestCandidate = default;
        float bestSeparation = -1f;
        bool foundCandidate = false;

        // Sample across the whole shared cache instead of a short contiguous
        // slice. Prefer cells that keep this passenger separated from others'
        // current positions and active wander destinations.
        for (int i = 0; i < attempts; i++)
        {
            Vector2Int candidate = foundationCache.cells[Random.Range(0, candidateCount)];
            if (!pathfinder.IsWalkable(candidate) ||
                (roomPurposeController != null &&
                 !roomPurposeController.IsCellAccessibleToPedestrian(candidate, accessProfile)))
                continue;

            Vector3 destination = gridManager.GridToWorldCenter(candidate);
            destination.y = transform.position.y;
            if (movement == null ||
                !movement.CanAccessSecurityAreaAtWorldPosition(destination))
                continue;

            float nearestPassengerDistance = float.MaxValue;

            foreach (SightseeingPassengerAgent other in ActivePassengers)
            {
                if (other == null || other == this ||
                    other.state != PassengerState.WaitingInTerminal)
                    continue;

                float distance = Vector3.Distance(destination, other.transform.position);
                if (other.movement != null && (other.movement.IsMoving || other.movement.IsPathPending))
                    distance = Mathf.Min(distance,
                        Vector3.Distance(destination, other.movement.Destination));

                nearestPassengerDistance = Mathf.Min(nearestPassengerDistance, distance);
            }

            // With no nearby passengers, prefer a point away from this agent's
            // current position so it actually explores the assigned area.
            if (nearestPassengerDistance == float.MaxValue)
                nearestPassengerDistance = Vector3.Distance(destination, transform.position);

            if (nearestPassengerDistance > bestSeparation)
            {
                bestSeparation = nearestPassengerDistance;
                bestCandidate = candidate;
                foundCandidate = true;
            }
        }

        if (foundCandidate)
        {
            Vector3 destination = gridManager.GridToWorldCenter(bestCandidate);
            destination.y = transform.position.y;
            movement.MoveToQueued(destination, PedestrianPathfinder.PathRequestPriority.Optional);
        }
    }

    private bool TryBeginSeatRest()
    {
        if (movement == null || movement.IsMoving || movement.IsPathPending || interactionController == null ||
            !interactionController.CanWander || accessProfile == null)
            return false;

        UtilityAISpatialRegistry<InteractionProvider>.GetNearby(
            transform.position, 100f, NearbySeatProviders);
        AvailableSeatOptions.Clear();

        for (int i = 0; i < NearbySeatProviders.Count; i++)
        {
            InteractionProvider provider = NearbySeatProviders[i];
            if (provider == null || !provider.InteractionsEnabled ||
                !movement.CanAccessSecurityAreaAtWorldPosition(provider.InteractionPosition) ||
                (roomPurposeController != null &&
                 !roomPurposeController.IsPositionAccessibleToPedestrian(
                     provider.InteractionPosition, accessProfile)))
                continue;

            IReadOnlyList<InteractionDefinition> definitions = provider.Interactions;
            for (int j = 0; j < definitions.Count; j++)
            {
                InteractionDefinition definition = definitions[j];
                if (definition == null || !IsSeatInteraction(definition) ||
                    !provider.CanOffer(definition))
                    continue;

                float travelTime = movement.EstimateDirectTravelTime(provider.InteractionPosition);
                if (float.IsInfinity(travelTime) || float.IsNaN(travelTime))
                    continue;

                AvailableSeatOptions.Add(new SeatOption
                {
                    Provider = provider,
                    Definition = definition
                });
                break;
            }
        }

        if (AvailableSeatOptions.Count == 0)
            return false;

        int startIndex = Random.Range(0, AvailableSeatOptions.Count);
        for (int i = 0; i < AvailableSeatOptions.Count; i++)
        {
            SeatOption option = AvailableSeatOptions[(startIndex + i) % AvailableSeatOptions.Count];
            if (option.Provider == null ||
                !option.Provider.TryReserve(this, option.Definition))
                continue;

            restingSeatProvider = option.Provider;
            restingSeatDefinition = option.Definition;
            seatRouteStartPosition = transform.position;
            interactionController.SetExternallyControlled(true);

            if (movement.MoveToQueued(restingSeatProvider, PedestrianPathfinder.PathRequestPriority.Optional))
                return true;

            CancelSeatRest();
        }

        return false;
    }

    private static bool IsSeatInteraction(InteractionDefinition definition)
    {
        if (definition == null || string.IsNullOrEmpty(definition.InteractionId))
            return false;

        string id = definition.InteractionId;
        return id.IndexOf("sit", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
               id.IndexOf("seat", System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void BeginSeatRest()
    {
        if (restingSeatProvider == null ||
            !restingSeatProvider.InteractionsEnabled ||
            movement == null ||
            !movement.IsAtInteractionApproach(restingSeatProvider))
        {
            // Arrived can be raised by another movement request. Never snap to
            // a chair unless this passenger actually reached its approach point.
            CancelSeatRest();
            return;
        }

        Vector3 actualTravel = transform.position - seatRouteStartPosition;
        actualTravel.y = 0f;
        if (actualTravel.sqrMagnitude < 0.25f * 0.25f)
        {
            // A* can consider the current grid cell a valid approach even when
            // the authored InteractionPoint is elsewhere in that cell. In that
            // case movement completes immediately; do not teleport to the
            // chair's AnimationPoint from across the room.
            CancelSeatRest();
            return;
        }

        // The chair's AnimationPoint is the authored seated pose/anchor.
        // Move there only after pathfinding has confirmed arrival at this chair.
        movement.AlignToAnimationPoint(restingSeatProvider);
        movement.Stop();
        restingAtSeat = true;
        if (seatRestRoutine != null)
            StopCoroutine(seatRestRoutine);
        seatRestRoutine = StartCoroutine(CompleteSeatRestAfterDuration());
    }

    private IEnumerator CompleteSeatRestAfterDuration()
    {
        double endTime = GameTimeManager.SimulationTime + SeatRestDurationGameSeconds;
        while (GameTimeManager.SimulationTime < endTime)
        {
            if (state != PassengerState.WaitingInTerminal ||
                restingSeatProvider == null ||
                !restingSeatProvider.InteractionsEnabled ||
                !movement.CanAccessSecurityAreaAtWorldPosition(
                    restingSeatProvider.InteractionPosition))
            {
                CancelSeatRest();
                yield break;
            }

            yield return null;
        }

        if (needs != null && restingSeatDefinition != null)
        {
            IReadOnlyList<InteractionDefinition.NeedEffect> effects =
                restingSeatDefinition.NeedEffects;
            for (int i = 0; i < effects.Count; i++)
            {
                InteractionDefinition.NeedEffect effect = effects[i];
                if (effect != null && effect.satisfactionAmount > 0f)
                    needs.SatisfyNeed(effect.need, effect.satisfactionAmount);
            }
        }

        ReleaseSeatRest();
        nextWander = GameTimeManager.SimulationTime + Random.Range(8f, 18f);
    }

    private void CancelSeatRest()
    {
        if (seatRestRoutine != null)
        {
            StopCoroutine(seatRestRoutine);
            seatRestRoutine = null;
        }

        ReleaseSeatRest();
    }

    private void ReleaseSeatRest()
    {
        InteractionProvider provider = restingSeatProvider;
        InteractionDefinition definition = restingSeatDefinition;
        if (restingAtSeat && provider != null && movement != null)
        {
            // Return from the authored seated anchor to the saved walkable
            // approach point when the rest ends or is interrupted.
            movement.AlignToInteractionPoint(provider);
        }

        restingSeatProvider = null;
        restingSeatDefinition = null;

        if (provider != null && definition != null)
        {
            if (movement != null && (movement.IsMoving || movement.IsPathPending) &&
                Vector3.Distance(movement.Destination, provider.InteractionPosition) <= 0.25f)
                movement.Stop();
            provider.ReleaseReservation(this, definition);
        }
        restingAtSeat = false;

        if (interactionController != null && interactionController.IsExternallyControlled)
            interactionController.SetExternallyControlled(false);
        seatRestRoutine = null;
    }

    private bool IsSecuritySearchRequired()
    {
        return airportSecurityManager != null &&
               airportSecurityManager.GetAirportSecurity() >= 1;
    }

    private bool HasUrgentNeedsBeforeSecurity()
    {
        if (needs == null)
            return false;

        foreach (UtilityNeeds.NeedType need in System.Enum.GetValues(typeof(UtilityNeeds.NeedType)))
        {
            if (need == UtilityNeeds.NeedType.DepartureUrgency)
                continue;

            if (needs.GetUrgency(need) >= securityNeedUrgencyThreshold)
                return true;
        }

        return false;
    }

    private void ApplyInitialSecurityPolicy()
    {
        if (accessProfile == null)
            return;

        lastAirportSecurityValue = IsSecuritySearchRequired() ? 1 : 0;
        bodySearchCompletedForVisit = false;
        // Until boarding starts, an unscreened sightseeing passenger stays
        // in public space even when airport screening is not required.
        accessProfile.ResetSecurityClearance();
    }

    private void ApplyNoScreeningBoardingAccess()
    {
        if (accessProfile == null)
            return;

        // Airport security is disabled, so grant the apron access needed for
        // sightseeing boarding without requiring a body-search interaction.
        accessProfile.SetSecurityScreened(true);
        accessProfile.SetCriticalAreaAccess(true);
        accessProfile.SetUnsecureAreaAccess(true);
    }

    private void RefreshSecurityPolicy()
    {
        int securityValue = IsSecuritySearchRequired() ? 1 : 0;
        if (securityValue == lastAirportSecurityValue)
        {
            // The movement controller clears clearance when a screened
            // pedestrian returns to Unsecure. Require a fresh search before
            // that passenger can enter Secure again.
            if (securityValue == 1 &&
                state == PassengerState.WaitingInTerminal &&
                bodySearchCompletedForVisit &&
                !accessProfile.IsSecurityScreened)
            {
                bodySearchCompletedForVisit = false;
                securityScreeningPending = true;
            }
            return;
        }

        lastAirportSecurityValue = securityValue;
        securityScreeningActive = false;

        if (securityValue == 0)
        {
            if (interactionController != null && interactionController.isActiveAndEnabled)
            {
                interactionController.SetExternallyControlled(true);
                interactionController.SetExternallyControlled(false);
            }

            bodySearchCompletedForVisit = false;
            securityScreeningPending = false;
            accessProfile.SetSecurityScreened(true);
            accessProfile.SetCriticalAreaAccess(true);
            accessProfile.SetUnsecureAreaAccess(true);
            pendingBoardingAction = PendingBoardingAction.None;
            if (state == PassengerState.SecurityScreening)
                state = PassengerState.WaitingInTerminal;
            return;
        }

        bodySearchCompletedForVisit = false;

        // Passengers already returning home or onboard do not need a new
        // screening cycle. Preserve their current route clearance.
        if (state == PassengerState.OnBoard ||
            state == PassengerState.WalkingToCar ||
            state == PassengerState.Completed)
            return;

        if (state == PassengerState.GatheringForBoarding ||
            state == PassengerState.WalkingToAircraft)
        {
            // Keep the existing route clearance just long enough to reach the
            // screening station; the completed search replaces that clearance.
            pendingBoardingAction = state == PassengerState.GatheringForBoarding
                ? PendingBoardingAction.Gathering
                : PendingBoardingAction.Boarding;
            pendingBoardingPosition = movement.Destination;
            pendingParkingSpot = activeParkingSpot;
            state = PassengerState.SecurityScreening;
            if (interactionController != null)
                interactionController.enabled = true;
            if (movement.IsMoving || movement.IsPathPending)
                movement.Stop();
            BeginSecurityScreening();
            return;
        }

        accessProfile.ResetSecurityClearance();
        if (state == PassengerState.WaitingInTerminal)
            securityScreeningPending = true;
    }

    private void BeginSecurityScreening()
    {
        securityScreeningPending = false;
        CancelSeatRest();
        if (!IsSecuritySearchRequired() || accessProfile == null ||
            (bodySearchCompletedForVisit && accessProfile.IsSecurityScreened) ||
            state == PassengerState.OnBoard ||
            state == PassengerState.WalkingToCar ||
            state == PassengerState.Completed)
            return;

        state = PassengerState.SecurityScreening;
        nextSecurityRetry = GameTimeManager.SimulationTime;
        TryBeginBodySecuritySearch();
    }

    private void TryBeginBodySecuritySearch()
    {
        if (securityScreeningActive || !IsSecuritySearchRequired() ||
            interactionController == null || !interactionController.isActiveAndEnabled ||
            movement == null)
        {
            nextSecurityRetry = GameTimeManager.SimulationTime + SecurityRetryInterval;
            return;
        }

        // Security screening takes priority over optional need-driven activity.
        // Release an optional interaction so it cannot delay mandatory screening.
        if (!interactionController.CanWander)
        {
            interactionController.SetExternallyControlled(true);
            interactionController.SetExternallyControlled(false);
        }

        if (movement.IsMoving || movement.IsPathPending)
            movement.Stop();

        if (!interactionController.CanWander)
        {
            nextSecurityRetry = GameTimeManager.SimulationTime + SecurityRetryInterval;
            return;
        }

        // Station scoring estimates a complete route before movement is queued.
        // Grant the screening-only Security Zone permission for that estimate.
        movement.SetSecurityScreeningApproach(true);
        if (!PassengerJourneyController.TryFindBestStation(
                PassengerJourneyStationRole.BodySecurity,
                transform.position,
                movement,
                out InteractionProvider provider,
                out PlacedBuilding building))
        {
            movement.SetSecurityScreeningApproach(false);
            nextSecurityRetry = GameTimeManager.SimulationTime + SecurityRetryInterval;
            return;
        }

        InteractionDefinition definition = null;
        IReadOnlyList<InteractionDefinition> definitions = provider.Interactions;
        for (int i = 0; i < definitions.Count; i++)
        {
            if (definitions[i] != null && provider.CanOffer(definitions[i]))
            {
                definition = definitions[i];
                break;
            }
        }

        if (definition == null)
        {
            movement.SetSecurityScreeningApproach(false);
            nextSecurityRetry = GameTimeManager.SimulationTime + SecurityRetryInterval;
            return;
        }

        securityScreeningActive = true;
        if (!interactionController.BeginMandatoryInteraction(
                provider, definition, null, building))
        {
            securityScreeningActive = false;
            nextSecurityRetry = GameTimeManager.SimulationTime + SecurityRetryInterval;
        }
    }

    private void HandleInteractionCompleted(
        InteractionProvider provider,
        InteractionDefinition definition)
    {
        if (state == PassengerState.WaitingInTerminal)
        {
            // Reconsider other unmet needs immediately after releasing the
            // completed provider, rather than waiting through another wander interval.
            nextWander = GameTimeManager.SimulationTime;
        }
    }

    private void HandleMandatoryInteractionCompleted(
        InteractionProvider provider,
        InteractionDefinition definition)
    {
        PassengerJourneyServicePoint servicePoint = provider != null
            ? provider.GetComponent<PassengerJourneyServicePoint>()
            : null;
        if (servicePoint == null ||
            servicePoint.Role != PassengerJourneyStationRole.BodySecurity)
            return;

        securityScreeningActive = false;
        securityScreeningPending = false;
        if (IsSecuritySearchRequired() && accessProfile != null &&
            accessProfile.IsSecurityScreened)
        {
            bodySearchCompletedForVisit = true;
            state = PassengerState.ExitingSecurityZone;
            if (securityZoneExitRoutine != null)
                StopCoroutine(securityZoneExitRoutine);
            securityZoneExitRoutine = StartCoroutine(
                CompleteMandatorySecurityZoneExit());
        }
    }

    private void HandleMandatoryInteractionFailed(
        InteractionProvider provider,
        InteractionDefinition definition,
        string reason)
    {
        if (provider == null)
            return;

        PassengerJourneyServicePoint servicePoint =
            provider.GetComponent<PassengerJourneyServicePoint>();
        if (servicePoint == null ||
            servicePoint.Role != PassengerJourneyStationRole.BodySecurity)
            return;

        securityScreeningActive = false;
        bodySearchCompletedForVisit = false;
        if (IsSecuritySearchRequired() && state != PassengerState.WalkingToCar)
        {
            state = PassengerState.SecurityScreening;
            nextSecurityRetry = GameTimeManager.SimulationTime + SecurityRetryInterval;
        }
    }

    private IEnumerator CompleteMandatorySecurityZoneExit()
    {
        yield return MandatorySecurityZoneExitUtility.ExitSecurityZone(
            airportSecurityManager,
            movement,
            pathfinder,
            interactionController);

        if (state != PassengerState.ExitingSecurityZone)
            yield break;

        // Do not expose terminal activities or resume boarding until the
        // shared exit routine has confirmed the passenger is outside the zone.
        if (interactionController != null && interactionController.IsExternallyControlled)
            interactionController.SetExternallyControlled(false);

        state = PassengerState.WaitingInTerminal;
        if (pendingBoardingAction != PendingBoardingAction.None)
            accessProfile.SetCriticalAreaAccess(true);

        if (interactionController != null)
        {
            interactionController.enabled = true;
            if (interactionController.IsExternallyControlled)
                interactionController.SetExternallyControlled(false);
        }

        securityZoneExitRoutine = null;
        ResumePendingBoardingAction();
        nextWander = GameTimeManager.SimulationTime + Random.Range(3f, 8f);
    }

    private void ResumePendingBoardingAction()
    {
        PendingBoardingAction action = pendingBoardingAction;
        Vector3 destination = pendingBoardingPosition;
        SightseeingAircraftParkingSpot parkingSpot = pendingParkingSpot;
        pendingBoardingAction = PendingBoardingAction.None;
        pendingParkingSpot = null;

        if (action == PendingBoardingAction.Gathering && parkingSpot != null)
            BeginGatheringForBoarding(destination, parkingSpot);
        else if (action == PendingBoardingAction.Boarding && parkingSpot != null)
            StartBoardingRoute(destination, parkingSpot);
    }

    private void ResolveFoundationReferences()
    {
        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (gridSurface == null)
            gridSurface = gridManager != null
                ? gridManager.GetComponent<GridSurface>()
                : FindAnyObjectByType<GridSurface>();

        if (roomPurposeController == null)
            roomPurposeController = FindAnyObjectByType<RoomPurposeController>();

        if (accessProfile == null)
            accessProfile = GetComponent<PedestrianAccessProfile>();
    }

    private void UpdateFoundationSurfaceSubscription()
    {
        if (subscribedFoundationSurface == gridSurface)
            return;

        if (subscribedFoundationSurface != null)
            subscribedFoundationSurface.FoundationSurfaceChanged -= HandleFoundationSurfaceChanged;

        subscribedFoundationSurface = gridSurface;
        foundationCache = null;

        if (subscribedFoundationSurface == null)
            return;

        subscribedFoundationSurface.FoundationSurfaceChanged += HandleFoundationSurfaceChanged;

        if (!FoundationCaches.TryGetValue(subscribedFoundationSurface, out foundationCache))
        {
            foundationCache = new FoundationCache();
            FoundationCaches.Add(subscribedFoundationSurface, foundationCache);
        }
    }

    private void HandleFoundationSurfaceChanged()
    {
        if (foundationCache != null)
            foundationCache.dirty = true;
    }

    private void RefreshFoundationCacheIfNeeded()
    {
        if (gridManager == null || gridSurface == null)
            return;

        if (foundationCache == null)
        {
            if (!FoundationCaches.TryGetValue(gridSurface, out foundationCache))
            {
                foundationCache = new FoundationCache();
                FoundationCaches.Add(gridSurface, foundationCache);
            }
        }

        if (!foundationCache.dirty)
            return;

        foundationCache.cells.Clear();
        for (int x = 0; x < gridManager.Width; x++)
        {
            for (int z = 0; z < gridManager.Height; z++)
            {
                Vector2Int cell = new Vector2Int(x, z);
                if (gridSurface.GetSurface(cell) == BuildSurface.Foundation)
                    foundationCache.cells.Add(cell);
            }
        }

        foundationCache.dirty = false;
    }

    public bool BeginGatheringForBoarding(
        Vector3 gatheringPosition,
        SightseeingAircraftParkingSpot parkingSpot)
    {
        if (parkingSpot == null || !hasTicket ||
            state == PassengerState.OnBoard || state == PassengerState.Completed ||
            movement == null)
            return false;

        activeParkingSpot = parkingSpot;
        if (IsSecuritySearchRequired() &&
            (!bodySearchCompletedForVisit || !accessProfile.IsSecurityScreened))
        {
            pendingBoardingAction = PendingBoardingAction.Gathering;
            pendingBoardingPosition = gatheringPosition;
            pendingParkingSpot = parkingSpot;
            BeginSecurityScreening();
            return true;
        }

        if (IsSecuritySearchRequired())
            accessProfile.SetCriticalAreaAccess(true);
        else
            ApplyNoScreeningBoardingAccess();

        CancelCheckIn();
        if (interactionController != null) interactionController.enabled = false;
        movement.enabled = true;
        state = PassengerState.GatheringForBoarding;

        bool started = movement.MoveToNearbyQueued(
            gatheringPosition,
            parkingSpot.transform.position,
            parkingSpot.GetComponent<PlacedBuilding>(),
            PedestrianPathfinder.PathRequestPriority.Mandatory);

        if (!started)
            state = PassengerState.WaitingInTerminal;
        return started;
    }

    public bool BeginBoarding(Transform boardingPoint, SightseeingAircraftParkingSpot parkingSpot)
    {
        if (boardingPoint == null || parkingSpot == null || !hasTicket ||
            state == PassengerState.OnBoard || state == PassengerState.Completed)
            return false;

        activeParkingSpot = parkingSpot;
        if (IsSecuritySearchRequired() &&
            (!bodySearchCompletedForVisit || !accessProfile.IsSecurityScreened))
        {
            pendingBoardingAction = PendingBoardingAction.Boarding;
            pendingBoardingPosition = boardingPoint.position;
            pendingParkingSpot = parkingSpot;
            BeginSecurityScreening();
            return true;
        }

        if (IsSecuritySearchRequired())
            accessProfile.SetCriticalAreaAccess(true);
        else
            ApplyNoScreeningBoardingAccess();

        return StartBoardingRoute(boardingPoint.position, parkingSpot);
    }

    private bool StartBoardingRoute(
        Vector3 boardingPosition,
        SightseeingAircraftParkingSpot parkingSpot)
    {
        if (parkingSpot == null || movement == null)
            return false;

        CancelCheckIn();
        if (interactionController != null) interactionController.enabled = false;
        movement.enabled = true;
        state = PassengerState.WalkingToAircraft;

        bool started = movement.MoveToNearbyQueued(
            boardingPosition,
            parkingSpot.transform.position,
            parkingSpot.GetComponent<PlacedBuilding>(),
            PedestrianPathfinder.PathRequestPriority.Mandatory);
        if (!started) state = PassengerState.WaitingInTerminal;
        return started;
    }

    public void MarkOnBoard()
    {
        if (state != PassengerState.WalkingToAircraft) return;
        state = PassengerState.OnBoard;
        movement.enabled = false;
        if (interactionController != null) interactionController.enabled = false;

        if (needs != null)
        {
            needs.SetDepartureUrgency(0f);
            foreach (UtilityNeeds.NeedType need in System.Enum.GetValues(typeof(UtilityNeeds.NeedType)))
                needs.PauseNeedDecay(need);
            needsPaused = true;
        }
        SetVisible(false);
    }

    public void DisembarkToCar()
    {
        DisembarkToCar(null, null);
    }

    public void DisembarkToCar(Transform aircraftRoot, Transform aircraftDoor)
    {
        if (state != PassengerState.OnBoard) return;

        // The aircraft's dynamic collider remains blocked for pedestrians.
        // If the door marker falls inside that grid footprint, place the
        // passenger on the nearest walkable cell just outside the door before
        // requesting the return-to-car route. This gives them a clear first
        // step without making the aircraft interior traversable.
        if (aircraftDoor != null)
        {
            if (gridManager == null)
                gridManager = FindAnyObjectByType<GridManager>();
            if (pathfinder == null)
                pathfinder = FindAnyObjectByType<PedestrianPathfinder>();

            if (gridManager != null && pathfinder != null)
            {
                Vector2Int doorCell = gridManager.WorldToGrid(aircraftDoor.position);
                if (pathfinder.IsWalkable(doorCell))
                {
                    transform.position = aircraftDoor.position;
                }
                else
                {
                    Vector3 aircraftCenter = aircraftRoot != null
                        ? aircraftRoot.position
                        : aircraftDoor.position - aircraftDoor.forward;
                    Vector3 outward = aircraftDoor.position - aircraftCenter;
                    outward.y = 0f;
                    if (outward.sqrMagnitude < 0.001f)
                    {
                        outward = aircraftDoor.forward;
                        outward.y = 0f;
                    }

                    if (outward.sqrMagnitude > 0.001f)
                    {
                        outward.Normalize();
                        float cellSize = Mathf.Max(0.1f, gridManager.CellSize);
                        Vector3 outsideDoorPosition =
                            aircraftDoor.position + outward * cellSize;

                        if (pathfinder.TryFindNearestWalkablePosition(
                                outsideDoorPosition, 3, out Vector3 walkablePosition))
                        {
                            transform.position = walkablePosition;
                        }
                    }
                }
            }
        }

        SetVisible(true);
        if (needs != null && needsPaused)
        {
            foreach (UtilityNeeds.NeedType need in System.Enum.GetValues(typeof(UtilityNeeds.NeedType)))
                needs.ResumeNeedDecay(need);
            needsPaused = false;
        }
        movement.enabled = true;
        BeginReturnToCar();
    }

    public void BeginReturnToCar()
    {
        if (state == PassengerState.Completed || vehicle == null) return;

        if (hasTicket && state != PassengerState.OnBoard)
        {
            if (manager != null)
                manager.HandlePassengerRefund(this, ticketPricePaid);
            hasTicket = false;
        }

        CancelCheckIn();
        if (accessProfile != null && accessProfile.IsSecurityScreened)
            accessProfile.SetUnsecureAreaAccess(true);
        if (interactionController != null) interactionController.enabled = false;

        // Disabling InteractionController clears screening-exit transit.
        // Restore it only when the passenger is still inside the Security Zone,
        // so the return-to-car route can leave the zone but cannot re-enter it.
        if (movement != null && accessProfile != null &&
            accessProfile.IsSecurityScreened)
        {
            if (pathfinder == null)
                pathfinder = FindAnyObjectByType<PedestrianPathfinder>();

            if (pathfinder != null &&
                pathfinder.TryGetSecurityAreaAtWorldPosition(
                    transform.position, out SecurityArea currentArea) &&
                currentArea == SecurityArea.Security)
            {
                movement.SetScreeningExitTransit(true);
            }
        }

        movement.enabled = true;
        SetVisible(true);
        state = PassengerState.WalkingToCar;
        carRetries = 0;
        nextCarRetry = 0f;
        TryReturnRoute();
    }

    private void TryReturnRoute()
    {
        if (vehicle == null || movement == null)
        {
            CompleteWithoutCar();
            return;
        }
        if (!vehicle.IsParked)
        {
            nextCarRetry = GameTimeManager.SimulationTime + 1f;
            return;
        }

        Transform carDoor = FindChildByName(vehicle.transform, "CarDoor");
        if (carDoor == null)
        {
            carRetries++;
            nextCarRetry = GameTimeManager.SimulationTime + 1f;
            if (carRetries >= 8) CompleteWithoutCar();
            return;
        }

        ParkingSpace parking = vehicle.CurrentParkingSpace;
        PlacedBuilding building = parking != null ? parking.GetComponent<PlacedBuilding>() : null;

        if (movement.MoveToAllowingOccupiedEndpointsQueued(
                carDoor.position, null, building, PedestrianPathfinder.PathRequestPriority.Mandatory))
        {
            nextCarRetry = float.PositiveInfinity;
            return;
        }

        carRetries++;
        nextCarRetry = GameTimeManager.SimulationTime + 1f;
        if (carRetries >= 8) CompleteWithoutCar();
    }

    private static Transform FindChildByName(Transform root, string childName)
    {
        if (root == null) return null;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name == childName) return child;
            Transform nested = FindChildByName(child, childName);
            if (nested != null) return nested;
        }
        return null;
    }

    public bool BoardCar(Transform carTransform, Transform carDoor)
    {
        if (carTransform == null || carDoor == null ||
            state != PassengerState.WalkingToCar)
            return false;

        if (movement != null)
        {
            if (movement.IsMoving || movement.IsPathPending)
                movement.Stop();
            movement.enabled = false;
        }

        if (interactionController != null)
            interactionController.enabled = false;

        transform.SetParent(carTransform, true);
        transform.position = carDoor.position;
        transform.rotation = carDoor.rotation;
        SetVisible(false);
        state = PassengerState.OnCar;
        return true;
    }

    public void CompleteReturnCarJourney()
    {
        if (state != PassengerState.OnCar) return;
        transform.SetParent(null, true);
        state = PassengerState.Completed;
        Destroy(gameObject);
    }

    private void HandleArrived()
    {
        if (restingSeatProvider != null)
        {
            BeginSeatRest();
            return;
        }

        if (state == PassengerState.WalkingToCheckIn)
        {
            if (checkInQueue != null && checkInQueue.QueueEnabled &&
                !checkInQueue.IsActive(this))
            {
                state = PassengerState.QueuedForCheckIn;
                return;
            }
            BeginCheckInInteraction();
        }
        else if (state == PassengerState.GatheringForBoarding)
        {
            if (manager != null) manager.HandlePassengerReachedGatheringSpot(this);
        }
        else if (state == PassengerState.WalkingToAircraft)
        {
            if (manager != null) manager.HandlePassengerReachedAircraft(this);
        }
        else if (state == PassengerState.WalkingToCar)
        {
            if (manager != null) manager.HandlePassengerReachedCar(this);
            else CompleteWithoutCar();
        }
    }

    private void HandlePathFailed()
    {
        if (state == PassengerState.ExitingSecurityZone)
            return;

        if (restingSeatProvider != null)
        {
            CancelSeatRest();
            return;
        }

        if (state == PassengerState.WalkingToCar)
        {
            nextCarRetry = GameTimeManager.SimulationTime + 1f;
            return;
        }
        if (state == PassengerState.WaitingInTerminal) return;
        if (manager != null) manager.HandlePassengerRouteFailed(this);
    }

    private void HandleCheckInFailure()
    {
        CancelCheckIn();
        state = PassengerState.Initializing;
        if (manager != null) manager.HandlePassengerRouteFailed(this);
    }

    public void CancelCheckIn()
    {
        if (checkInRoutine != null)
        {
            StopCoroutine(checkInRoutine);
            checkInRoutine = null;
        }

        if (checkInQueue != null && checkInQueue.QueueEnabled)
            checkInQueue.Leave(this);
        else if (reservationHeld && checkInProvider != null && checkInDefinition != null)
            checkInProvider.ReleaseReservation(this, checkInDefinition);

        reservationHeld = false;
        ClearCheckInReferences();
    }

    private void ClearCheckInReferences()
    {
        checkInQueue = null;
        checkInProvider = null;
        checkInDefinition = null;
    }

    private void SetVisible(bool visible)
    {
        if (renderers != null)
            for (int i = 0; i < renderers.Length; i++)
                if (renderers[i] != null) renderers[i].enabled = visible;
        if (colliders != null)
            for (int i = 0; i < colliders.Length; i++)
                if (colliders[i] != null) colliders[i].enabled = visible;
    }

    private void CompleteWithoutCar()
    {
        state = PassengerState.Completed;
        if (vehicle != null && vehicle.IsParked) vehicle.RequestDeparture();
        Destroy(gameObject);
    }

    private void OnDestroy()
    {
        CancelSeatRest();
        ActivePassengers.Remove(this);
        CancelCheckIn();
        if (subscribedFoundationSurface != null)
            subscribedFoundationSurface.FoundationSurfaceChanged -= HandleFoundationSurfaceChanged;
        subscribedFoundationSurface = null;
        if (movement != null)
        {
            movement.Arrived -= HandleArrived;
            movement.PathFailed -= HandlePathFailed;
        }
        if (interactionController != null)
        {
            interactionController.InteractionCompleted -= HandleInteractionCompleted;
            interactionController.MandatoryInteractionCompleted -= HandleMandatoryInteractionCompleted;
            interactionController.MandatoryInteractionFailed -= HandleMandatoryInteractionFailed;
        }
    }
}
