using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Lets an airline passenger take short walks around the terminal while
/// waiting for boarding. Journey, interaction and security systems retain
/// control whenever they need the passenger.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(AirlinePassengerAgent))]
[RequireComponent(typeof(PedestrianMovementController))]
public class AirlinePassengerWanderingController : MonoBehaviour
{
    [Header("Wandering Area")]
    [Min(1)]
    [SerializeField] private int wanderRadiusCells = 5;
    [Tooltip("Maximum cached Foundation cells tested for each wander destination.")]
    [Min(1)]
    [SerializeField] private int destinationSearchAttempts = 12;
    [Header("Timing (In-Game Seconds)")]
    [Min(0f)]
    [SerializeField] private float minimumInitialDelaySeconds = 3f;
    [Min(0f)]
    [SerializeField] private float maximumInitialDelaySeconds = 8f;
    [Min(0f)]
    [SerializeField] private float minimumIdleIntervalSeconds = 8f;
    [Min(0f)]
    [SerializeField] private float maximumIdleIntervalSeconds = 18f;

    [Header("Runtime")]
    [SerializeField] private string currentStatus = "Idle";

    private sealed class FoundationCache
    {
        public readonly List<Vector2Int> cells = new List<Vector2Int>();
        public bool dirty = true;
    }

    private static readonly Dictionary<GridSurface, FoundationCache> FoundationCaches =
        new Dictionary<GridSurface, FoundationCache>();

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

    private AirlinePassengerAgent passenger;
    private GameTimeManager subscribedGameTimeManager;
    private const float SimulationUpdateIntervalSeconds = 0.1f;
    private float simulationUpdateAccumulator;
    private PedestrianMovementController movement;
    private InteractionController interactions;
    private PedestrianPathfinder pathfinder;
    private GridManager gridManager;
    private GridSurface gridSurface;
    private GridSurface subscribedFoundationSurface;
    private FoundationCache foundationCache;
    private RoomPurposeController roomPurposeController;
    private PedestrianAccessProfile accessProfile;

    private InteractionProvider restingSeatProvider;
    private InteractionDefinition restingSeatDefinition;
    private Vector3 seatRouteStartPosition;
    private Coroutine seatRestRoutine;
    private bool restingAtSeat;

    private bool waitingStateActive;
    private bool ownsCurrentMovement;
    private bool ownsSecurityExitMovement;
    private bool ownsSecurityExitExternalControl;
    private Vector2Int securityExitTargetCell;
    private readonly HashSet<Vector2Int> failedSecurityExitTargets =
        new HashSet<Vector2Int>();
    private Vector2Int waitingCentreCell;
    private Vector3 wanderingDestination;
    private double nextWanderTime;

    public string CurrentStatus => currentStatus;
    public float DebugSecondsUntilDecision =>
        waitingStateActive
            ? Mathf.Max(0f, (float)(nextWanderTime - GameTimeManager.SimulationTime))
            : -1f;

    public string DebugDecision
    {
        get
        {
            if (!isActiveAndEnabled) return "Wandering controller disabled";
            if (passenger == null) return "Waiting for AirlinePassengerAgent reference";
            if (passenger.State != AirlinePassengerAgent.JourneyState.WaitingForBoarding)
                return "Inactive: passenger state is " + passenger.State;
            if (ownsSecurityExitMovement) return "Leaving Security Zone before wandering";
            if (!waitingStateActive) return "Waiting to initialize boarding-area wandering";
            if (restingSeatProvider != null || restingAtSeat)
                return "Paused: passenger owns a seat-rest reservation";
            if (movement == null) return "Blocked: PedestrianMovementController missing";
            if (movement.IsPathPending) return "Waiting: route is pending in shared A* queue";
            if (movement.IsMoving) return "Waiting: passenger is following an active route";
            if (interactions == null) return "Blocked: InteractionController missing";
            if (!interactions.enabled) return "Blocked: InteractionController disabled";
            if (interactions.IsExternallyControlled) return "Paused: another system controls movement";
            if (interactions.IsHandlingInteraction) return "Paused: mandatory/journey interaction has priority";
            if (!interactions.CanWander) return "Paused: interaction, queue, social or seating reservation is active";
            if (interactions.DebugActivity != "None")
                return "Paused: interaction activity is " + interactions.DebugActivity;
            if (GameTimeManager.SimulationTime < nextWanderTime)
                return "Waiting for next decision interval";
            return "Eligible: next Update checks unmet needs before seat-rest or wandering";
        }
    }

    private void Awake()
    {
        CacheComponents();
        ResolveWorldReferences();
    }

    private void OnEnable()
    {
        CacheComponents();
        ResolveWorldReferences();
        EnsureSimulationStepSubscription();
        if (movement != null)
        {
            movement.Arrived += HandleMovementArrived;
            movement.PathFailed += HandlePathFailed;
        }
        if (interactions != null)
            interactions.InteractionCompleted += HandleInteractionCompleted;

        waitingStateActive = false;
        currentStatus = "Idle";
    }

    private void OnDisable()
    {
        UnsubscribeFromSimulationSteps();
        if (movement != null)
        {
            movement.Arrived -= HandleMovementArrived;
            movement.PathFailed -= HandlePathFailed;
            StopSecurityZoneExitMovement();
            StopOwnWanderMovement();
        }
        if (interactions != null)
            interactions.InteractionCompleted -= HandleInteractionCompleted;

        CancelSeatRest();

        if (subscribedFoundationSurface != null)
            subscribedFoundationSurface.FoundationSurfaceChanged -= HandleFoundationSurfaceChanged;

        subscribedFoundationSurface = null;
        waitingStateActive = false;
        currentStatus = "Disabled";
    }

    private void Update()
    {
        // The simulation clock may be created after this component is enabled.
        EnsureSimulationStepSubscription();
        if (subscribedGameTimeManager == null)
            UpdateWanderingState();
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

    private void HandleSimulationStepAdvanced(float stepDeltaTime)
    {
        simulationUpdateAccumulator += stepDeltaTime;
        while (simulationUpdateAccumulator >= SimulationUpdateIntervalSeconds)
        {
            simulationUpdateAccumulator -= SimulationUpdateIntervalSeconds;
            UpdateWanderingState();
        }
    }

    private void UpdateWanderingState()
    {
        if (passenger == null || movement == null)
            return;

        if (passenger.State != AirlinePassengerAgent.JourneyState.WaitingForBoarding)
        {
            if (waitingStateActive || ownsSecurityExitMovement)
                StopWaitingWander();
            else if (restingSeatProvider != null)
                CancelSeatRest();
            return;
        }

        // Screening exit has priority over all optional passenger activity.
        // Do not initialize the wandering radius until the passenger is in
        // the normal Secure Area outside the Security Zone.
        if (TryHandleSecurityZoneExit())
            return;

        if (!waitingStateActive)
            BeginWaitingWander();

        // A reserved seat owns this passenger until the complete rest timer ends.
        // Do not let the normal wandering decision interrupt the seated pose.
        if (restingSeatProvider != null || restingAtSeat)
            return;

        if (!CanWanderNow() || GameTimeManager.SimulationTime < nextWanderTime)
            return;

        nextWanderTime = GameTimeManager.SimulationTime +
            Random.Range(minimumIdleIntervalSeconds, maximumIdleIntervalSeconds);

        // Remaining needs take priority over optional seat-rest and wandering.
        // This lets a passenger visit another nearby provider before returning
        // to a chair after drinking, eating, washing, or using another station.
        if (interactions.TryStartUrgentNeedInteraction())
        {
            currentStatus = "Handling another passenger need";
            return;
        }

        float activityRoll = Random.value;
        if (activityRoll < 0.95f && TryBeginSeatRest())
            return;

        if (activityRoll >= 0.95f && activityRoll < 0.96f &&
            interactions.TryStartRandomNeedInteraction())
            return;

        TryStartWander();
    }

    private void HandleInteractionCompleted(
        InteractionProvider provider,
        InteractionDefinition definition)
    {
        if (waitingStateActive &&
            passenger != null &&
            passenger.State == AirlinePassengerAgent.JourneyState.WaitingForBoarding)
        {
            // Re-evaluate needs on the next Update instead of waiting for the
            // normal idle interval before considering another provider.
            nextWanderTime = GameTimeManager.SimulationTime;
        }
    }

    private void CacheComponents()
    {
        if (passenger == null)
            passenger = GetComponent<AirlinePassengerAgent>();
        if (movement == null)
            movement = GetComponent<PedestrianMovementController>();
        if (interactions == null)
            interactions = GetComponent<InteractionController>();
        if (accessProfile == null)
            accessProfile = GetComponent<PedestrianAccessProfile>();
    }

    private bool CanWanderNow()
    {
        return movement != null &&
            !movement.IsMoving && !movement.IsPathPending &&
            interactions != null &&
            interactions.enabled &&
            !interactions.IsExternallyControlled &&
            !interactions.IsHandlingInteraction &&
            interactions.CanWander &&
            interactions.DebugActivity == "None";
    }

    private void BeginWaitingWander()
    {
        waitingStateActive = true;
        waitingCentreCell = gridManager != null
            ? gridManager.WorldToGrid(transform.position)
            : Vector2Int.zero;
        nextWanderTime = GameTimeManager.SimulationTime +
            Random.Range(minimumInitialDelaySeconds, maximumInitialDelaySeconds);
        currentStatus = "Waiting for first wander";
    }

    private void StopWaitingWander()
    {
        StopSecurityZoneExitMovement();
        StopOwnWanderMovement();
        CancelSeatRest();
        waitingStateActive = false;
        currentStatus = "Journey activity has priority";
    }

    private bool TryHandleSecurityZoneExit()
    {
        if (pathfinder == null || gridManager == null || gridSurface == null)
            ResolveWorldReferences();

        if (pathfinder == null ||
            !pathfinder.TryGetSecurityAreaAtWorldPosition(
                transform.position, out SecurityArea currentArea) ||
            currentArea != SecurityArea.Security)
        {
            // The temporary one-way permission is removed only after the
            // passenger is physically outside the Security Zone.
            if (accessProfile != null && accessProfile.CanCompleteScreeningExit)
                movement.CompleteScreeningExitAtCurrentPosition();

            failedSecurityExitTargets.Clear();
            return false;
        }

        // Still inside the Security Zone: wandering and optional needs must
        // remain paused until a route reaches the normal Secure Area.
        if (movement.IsMoving || movement.IsPathPending ||
            GameTimeManager.SimulationTime < nextWanderTime)
            return true;

        if (accessProfile == null || !accessProfile.IsSecurityScreened)
        {
            currentStatus = "Waiting for screening clearance before Security Zone exit";
            nextWanderTime = GameTimeManager.SimulationTime + 1d;
            return true;
        }

        if (interactions != null && interactions.IsExternallyControlled)
        {
            currentStatus = "Waiting for screening interaction control to release";
            nextWanderTime = GameTimeManager.SimulationTime + 0.5d;
            return true;
        }

        if (!TryFindNearestSecureExitCell(out Vector2Int targetCell))
        {
            currentStatus = "No reachable Secure Area exit cell found";
            nextWanderTime = GameTimeManager.SimulationTime + 5d;
            failedSecurityExitTargets.Clear();
            return true;
        }

        Vector3 destination = gridManager.GridToWorldCenter(targetCell);
        destination.y = transform.position.y;

        if (interactions != null)
        {
            interactions.SetExternallyControlled(true);
            ownsSecurityExitExternalControl = true;
        }

        // SetExternallyControlled(true) clears screening-exit transit as part
        // of its normal interaction cleanup. Re-enable it afterwards so the
        // mandatory route can cross the Security Zone perimeter.
        if (!accessProfile.CanCompleteScreeningExit)
            movement.SetScreeningExitTransit(true);

        securityExitTargetCell = targetCell;
        ownsSecurityExitMovement = true;
        if (movement.MoveToQueued(
                destination, PedestrianPathfinder.PathRequestPriority.Mandatory))
        {
            currentStatus = "Leaving Security Zone";
            return true;
        }

        // MoveToQueued can reject immediately. Its failure callback may
        // already have handled ownership, so keep this cleanup idempotent.
        failedSecurityExitTargets.Add(targetCell);
        ownsSecurityExitMovement = false;
        ReleaseSecurityExitExternalControl();
        nextWanderTime = GameTimeManager.SimulationTime + 1d;
        currentStatus = "Retrying Security Zone exit route";
        return true;
    }

    private bool TryFindNearestSecureExitCell(out Vector2Int selectedCell)
    {
        selectedCell = default;
        Vector2Int currentCell = gridManager.WorldToGrid(transform.position);
        int bestDistance = int.MaxValue;
        bool found = false;

        for (int x = 0; x < gridManager.Width; x++)
        {
            for (int z = 0; z < gridManager.Height; z++)
            {
                Vector2Int candidate = new Vector2Int(x, z);
                if (candidate == currentCell ||
                    failedSecurityExitTargets.Contains(candidate) ||
                    !pathfinder.IsWalkable(candidate))
                    continue;

                Vector3 candidatePosition = gridManager.GridToWorldCenter(candidate);
                candidatePosition.y = transform.position.y;

                if (!pathfinder.TryGetSecurityAreaAtWorldPosition(
                        candidatePosition, out SecurityArea candidateArea) ||
                    candidateArea != SecurityArea.Secure ||
                    !movement.CanAccessSecurityAreaAtWorldPosition(candidatePosition) ||
                    (roomPurposeController != null &&
                     !roomPurposeController.IsCellAccessibleToPedestrian(
                         candidate, accessProfile)))
                    continue;

                int dx = candidate.x - currentCell.x;
                int dz = candidate.y - currentCell.y;
                int distance = dx * dx + dz * dz;
                if (distance >= bestDistance)
                    continue;

                bestDistance = distance;
                selectedCell = candidate;
                found = true;
            }
        }

        return found;
    }

    private void StopSecurityZoneExitMovement()
    {
        if (!ownsSecurityExitMovement)
            return;

        if (movement != null && (movement.IsMoving || movement.IsPathPending))
            movement.Stop();

        ownsSecurityExitMovement = false;
        ReleaseSecurityExitExternalControl();
    }

    private void ReleaseSecurityExitExternalControl()
    {
        if (!ownsSecurityExitExternalControl)
            return;

        ownsSecurityExitExternalControl = false;
        if (interactions != null && interactions.IsExternallyControlled)
            interactions.SetExternallyControlled(false);
    }

    private bool TryBeginSeatRest()
    {
        if (movement == null || interactions == null ||
            !interactions.CanWander || movement.IsMoving || movement.IsPathPending)
            return false;

        UtilityAISpatialRegistry<InteractionProvider>.GetNearby(
            transform.position, 100f, NearbySeatProviders);
        AvailableSeatOptions.Clear();

        for (int providerIndex = 0; providerIndex < NearbySeatProviders.Count; providerIndex++)
        {
            InteractionProvider provider = NearbySeatProviders[providerIndex];
            if (provider == null || !provider.InteractionsEnabled)
                continue;

            Vector3 interactionPosition = provider.InteractionPosition;
            if (!movement.CanAccessSecurityAreaAtWorldPosition(interactionPosition))
                continue;

            if (roomPurposeController != null &&
                !roomPurposeController.IsPositionAccessibleToPedestrian(
                    interactionPosition, accessProfile))
                continue;

            IReadOnlyList<InteractionDefinition> definitions = provider.Interactions;
            for (int definitionIndex = 0; definitionIndex < definitions.Count; definitionIndex++)
            {
                InteractionDefinition definition = definitions[definitionIndex];
                if (!IsSeatInteraction(definition) || !provider.CanOffer(definition))
                    continue;

                float travelTime = movement.EstimateDirectTravelTime(provider.InteractionPosition);
                if (float.IsNaN(travelTime) || float.IsInfinity(travelTime))
                    continue;

                AvailableSeatOptions.Add(new SeatOption
                {
                    Provider = provider,
                    Definition = definition
                });
            }
        }

        if (AvailableSeatOptions.Count == 0)
            return false;

        int startIndex = Random.Range(0, AvailableSeatOptions.Count);
        for (int i = 0; i < AvailableSeatOptions.Count; i++)
        {
            SeatOption option =
                AvailableSeatOptions[(startIndex + i) % AvailableSeatOptions.Count];
            if (option.Provider == null ||
                !option.Provider.TryReserve(this, option.Definition))
                continue;

            restingSeatProvider = option.Provider;
            restingSeatDefinition = option.Definition;
            seatRouteStartPosition = transform.position;
            interactions.SetExternallyControlled(true);

            if (movement.MoveToQueued(restingSeatProvider, PedestrianPathfinder.PathRequestPriority.Optional))
            {
                currentStatus = "Walking to a seat";
                return true;
            }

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
            CancelSeatRest();
            return;
        }

        Vector3 actualTravel = transform.position - seatRouteStartPosition;
        actualTravel.y = 0f;
        if (actualTravel.sqrMagnitude < 0.25f * 0.25f)
        {
            // Do not use the authored sitting anchor if pathfinding completed
            // without actually moving the passenger to the chair.
            CancelSeatRest();
            return;
        }

        movement.AlignToAnimationPoint(restingSeatProvider);
        movement.Stop();
        restingAtSeat = true;
        currentStatus = "Resting at a seat";
        if (seatRestRoutine != null)
            StopCoroutine(seatRestRoutine);
        seatRestRoutine = StartCoroutine(CompleteSeatRestAfterDuration());
    }

    private IEnumerator CompleteSeatRestAfterDuration()
    {
        double endTime = GameTimeManager.SimulationTime + SeatRestDurationGameSeconds;
        while (GameTimeManager.SimulationTime < endTime)
        {
            if (passenger == null ||
                passenger.State != AirlinePassengerAgent.JourneyState.WaitingForBoarding ||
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

        UtilityNeeds needs = passenger != null ? passenger.Needs : null;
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
        nextWanderTime = GameTimeManager.SimulationTime +
            Random.Range(minimumIdleIntervalSeconds, maximumIdleIntervalSeconds);
        currentStatus = "Rest complete";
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
            movement.AlignToInteractionPoint(provider);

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
        if (interactions != null && interactions.IsExternallyControlled)
            interactions.SetExternallyControlled(false);
        seatRestRoutine = null;
    }

    private void TryStartWander()
    {
        if (gridManager == null || gridSurface == null || pathfinder == null)
            ResolveWorldReferences();

        if (gridManager == null || gridSurface == null || pathfinder == null)
        {
            currentStatus = "Wandering unavailable: grid references missing";
            nextWanderTime = GameTimeManager.SimulationTime + 10d;
            return;
        }

        UpdateFoundationSurfaceSubscription();
        RefreshFoundationCacheIfNeeded();

        if (foundationCache == null || foundationCache.cells.Count == 0)
        {
            currentStatus = "No Foundation cells available";
            return;
        }

        Vector2Int currentCell = gridManager.WorldToGrid(transform.position);
        int candidateCount = foundationCache.cells.Count;
        int attempts = Mathf.Min(destinationSearchAttempts, candidateCount);
        int startIndex = Random.Range(0, candidateCount);

        for (int i = 0; i < attempts; i++)
        {
            Vector2Int candidate = foundationCache.cells[(startIndex + i) % candidateCount];
            if (candidate == currentCell)
                continue;

            if (Mathf.Abs(candidate.x - waitingCentreCell.x) > wanderRadiusCells ||
                Mathf.Abs(candidate.y - waitingCentreCell.y) > wanderRadiusCells)
                continue;

            if (!pathfinder.IsWalkable(candidate))
                continue;

            if (roomPurposeController != null &&
                !roomPurposeController.IsCellAccessibleToPedestrian(candidate, accessProfile))
                continue;

            Vector3 destination = gridManager.GridToWorldCenter(candidate);
            destination.y = transform.position.y;

            // Keep the passenger inside the areas allowed by their current
            // clearance. This is a cheap O(1) classifier lookup.
            if (!movement.CanAccessSecurityAreaAtWorldPosition(destination))
                continue;

            if (!movement.MoveToQueued(destination, PedestrianPathfinder.PathRequestPriority.Optional))
                continue;

            wanderingDestination = destination;
            ownsCurrentMovement = true;
            currentStatus = "Wandering while waiting for boarding";
            return;
        }

        currentStatus = "No reachable Foundation destination";
    }

    private void HandleMovementArrived()
    {
        if (ownsSecurityExitMovement)
        {
            ownsSecurityExitMovement = false;
            if (pathfinder != null &&
                pathfinder.TryGetSecurityAreaAtWorldPosition(
                    transform.position, out SecurityArea arrivalArea) &&
                arrivalArea == SecurityArea.Security)
            {
                failedSecurityExitTargets.Add(securityExitTargetCell);
                currentStatus = "Exit route ended inside Security Zone; retrying";
                nextWanderTime = GameTimeManager.SimulationTime + 1d;
            }
            else
            {
                movement.CompleteScreeningExitAtCurrentPosition();
                failedSecurityExitTargets.Clear();
                currentStatus = "Security Zone exited; wandering can begin";
                nextWanderTime = GameTimeManager.SimulationTime;
            }

            ReleaseSecurityExitExternalControl();
            return;
        }

        if (restingSeatProvider != null)
        {
            BeginSeatRest();
            return;
        }

        if (!ownsCurrentMovement)
            return;

        ownsCurrentMovement = false;
        currentStatus = "Paused while waiting for boarding";
    }

    private void HandlePathFailed()
    {
        if (ownsSecurityExitMovement)
        {
            failedSecurityExitTargets.Add(securityExitTargetCell);
            ownsSecurityExitMovement = false;
            ReleaseSecurityExitExternalControl();
            nextWanderTime = GameTimeManager.SimulationTime + 1d;
            currentStatus = "Security Zone exit route failed; retrying";
            return;
        }

        if (restingSeatProvider != null)
        {
            CancelSeatRest();
            return;
        }

        if (!ownsCurrentMovement)
            return;

        ownsCurrentMovement = false;
        currentStatus = "Wander path failed";
    }

    private void StopOwnWanderMovement()
    {
        if (!ownsCurrentMovement)
            return;

        if (movement != null && (movement.IsMoving || movement.IsPathPending) &&
            Vector3.Distance(movement.Destination, wanderingDestination) <= 0.1f)
            movement.Stop();

        ownsCurrentMovement = false;
    }

    private void ResolveWorldReferences()
    {
        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (gridSurface == null)
            gridSurface = gridManager != null
                ? gridManager.GetComponent<GridSurface>()
                : FindAnyObjectByType<GridSurface>();

        if (pathfinder == null)
            pathfinder = FindAnyObjectByType<PedestrianPathfinder>();

        if (roomPurposeController == null)
            roomPurposeController = FindAnyObjectByType<RoomPurposeController>();

        if (accessProfile == null)
            accessProfile = GetComponent<PedestrianAccessProfile>();

        UpdateFoundationSurfaceSubscription();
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

    private void OnValidate()
    {
        wanderRadiusCells = Mathf.Max(1, wanderRadiusCells);
        destinationSearchAttempts = Mathf.Max(1, destinationSearchAttempts);
        minimumInitialDelaySeconds = Mathf.Max(0f, minimumInitialDelaySeconds);
        maximumInitialDelaySeconds = Mathf.Max(minimumInitialDelaySeconds, maximumInitialDelaySeconds);
        minimumIdleIntervalSeconds = Mathf.Max(0f, minimumIdleIntervalSeconds);
        maximumIdleIntervalSeconds = Mathf.Max(minimumIdleIntervalSeconds, maximumIdleIntervalSeconds);
    }
}