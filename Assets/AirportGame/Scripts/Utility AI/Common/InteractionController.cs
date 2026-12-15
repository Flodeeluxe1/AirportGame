using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Selects available interactions according to the pedestrian's current needs,
/// joins provider queues when enabled, walks to the assigned position,
/// performs the interaction and applies its need effects.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(UtilityNeeds))]
[RequireComponent(typeof(PedestrianMovementController))]
public class InteractionController : MonoBehaviour
{
    private struct InteractionCandidate
    {
        public InteractionProvider Provider;
        public InteractionDefinition Definition;
        public float Utility;
        public float Score;
        public float TravelTime;
        public float WaitingTime;
    }

    public sealed class DebugCandidateSnapshot
    {
        public InteractionProvider Provider { get; }
        public InteractionDefinition Definition { get; }
        public float Utility { get; }
        public float Score { get; }
        public float TravelTime { get; }
        public float WaitingTime { get; }
        public bool Selected { get; internal set; }

        public DebugCandidateSnapshot(
            InteractionProvider provider,
            InteractionDefinition definition,
            float utility,
            float score,
            float travelTime,
            float waitingTime)
        {
            Provider = provider;
            Definition = definition;
            Utility = utility;
            Score = score;
            TravelTime = travelTime;
            WaitingTime = waitingTime;
        }
    }

    [Header("Decision")]
    [Min(0.1f)]
    [SerializeField] private float decisionInterval = 2f;
    [Min(1)]
    [SerializeField] private int shortlistSize = 4;
    [Min(0f)]
    [SerializeField] private float timeCostPerSecond = 0.02f;
    [Min(1f)]
    [SerializeField] private float interactionSearchRadius = 100f;


    [Header("Room Preferences")]
    [Min(1f)]
    [SerializeField] private float pilotsLoungeUtilityMultiplier = 1.15f;

    [Header("Queue")]
    [Min(0.05f)]
    [SerializeField] private float queuePositionRefreshInterval = 0.25f;

    [Header("Interaction Exit")]
    [Min(1f)]
    [SerializeField] private float interactionExitTimeout = 20f;

    [Header("Debug")]
    [SerializeField] private bool logInteractionLifecycle;


    [Header("Runtime")]
    [SerializeField] private string currentStatus = "Idle";
    [SerializeField] private string currentInteractionName;

    private string lastCompletedProviderName;
    private string lastCompletedInteractionName;
    private Vector3 lastCompletedPosition;
    private double lastCompletedSimulationTime;
    private bool hasLastCompletedInteraction;

    public bool HasLastCompletedInteraction => hasLastCompletedInteraction;
    public string LastCompletedProviderName => lastCompletedProviderName;
    public string LastCompletedInteractionName => lastCompletedInteractionName;
    public Vector3 LastCompletedPosition => lastCompletedPosition;
    public double LastCompletedSimulationTime => lastCompletedSimulationTime;

    private readonly List<InteractionCandidate> shortlist =
        new List<InteractionCandidate>();
    private readonly List<DebugCandidateSnapshot> debugCandidates =
        new List<DebugCandidateSnapshot>();
    private readonly List<InteractionProvider> nearbyProviders =
        new List<InteractionProvider>(64);

    private GameTimeManager subscribedGameTimeManager;
    private const float SimulationUpdateIntervalSeconds = 0.1f;
    private float simulationUpdateAccumulator;
    private UtilityNeeds needs;
    private PedestrianMovementController movement;
    private PilotSocialInteractionController socialController;
    private PilotSocialSeatingController seatingController;
    private PilotGroupConversationController groupController;
    private RoomPurposeController roomPurposeController;
    private PedestrianAccessProfile accessProfile;
    private InteractionProvider reservedProvider;
    private InteractionDefinition reservedInteraction;
    private InteractionProvider queuedProvider;
    private InteractionDefinition queuedInteraction;
    private Coroutine interactionRoutine;
    private bool externallyControlled;
    private bool journeyInteractionsEnabled;
    private bool optionalInteractionsSuppressed;
    private bool mandatoryInteractionActive;
    private bool exitingInteraction;
    private Vector3 journeyDestination;
    private PlacedBuilding journeyAllowedStartFootprint;
    private PlacedBuilding journeyAllowedTargetFootprint;
    private double nextDecisionTime;
    private double nextQueuePositionRefresh;
    private Vector3 lastQueueDestination;
    private readonly List<UtilityNeeds.NeedType> replenishingNeeds =
        new List<UtilityNeeds.NeedType>();


    public string CurrentStatus => currentStatus;
    public bool IsExternallyControlled => externallyControlled;
    public bool HasActiveInteraction =>
        reservedProvider != null || queuedProvider != null || interactionRoutine != null;
    public event Action<InteractionProvider, InteractionDefinition> InteractionCompleted;
    public event Action<InteractionProvider, InteractionDefinition> MandatoryInteractionCompleted;
    public event Action<InteractionProvider, InteractionDefinition, string> MandatoryInteractionFailed;

    public bool IsHandlingInteraction =>
        (journeyInteractionsEnabled || mandatoryInteractionActive) &&
        !HasReachedJourneyDestination() &&
        (reservedProvider != null || queuedProvider != null || interactionRoutine != null);

    private bool HasReachedJourneyDestination()
    {
        if (!journeyInteractionsEnabled || movement == null || movement.IsMoving || movement.IsPathPending)
            return false;

        Vector3 current = transform.position;
        Vector3 destination = journeyDestination;
        current.y = 0f;
        destination.y = 0f;
        return (current - destination).sqrMagnitude <= 0.0625f;
    }

    /// <summary>Temporarily hands movement and decisions to a transport system without disabling visitor systems.</summary>
    public void SetExternallyControlled(bool controlled)
    {
        if (externallyControlled == controlled)
            return;

        externallyControlled = controlled;
        if (controlled)
        {
            journeyInteractionsEnabled = false;
            mandatoryInteractionActive = false;
            exitingInteraction = false;
            if (movement != null)
                movement.SetScreeningExitTransit(false);
            else if (accessProfile != null)
                accessProfile.SetScreeningExitTransit(false);
            if (interactionRoutine != null)
            {
                StopCoroutine(interactionRoutine);
                interactionRoutine = null;
            }

            ResumeInteractionNeedDecay();
            ReleaseCurrentReservation();
            if (movement != null && (movement.IsMoving || movement.IsPathPending))
                movement.Stop();
            currentStatus = "Externally controlled";
        }
        else
        {
            nextDecisionTime = GameTimeManager.SimulationTime;
            currentStatus = "Idle";
        }
    }
    /// <summary>Allows need-driven interactions to temporarily interrupt and then resume a mandatory passenger route.</summary>
    public void SetJourneyInteractions(
        bool enabled,
        Vector3 mandatoryDestination,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null)
    {
        journeyInteractionsEnabled = enabled;
        if (!enabled)
            return;

        externallyControlled = false;
        journeyDestination = mandatoryDestination;
        journeyAllowedStartFootprint = allowedStartFootprint;
        journeyAllowedTargetFootprint = allowedTargetFootprint;
        nextDecisionTime = GameTimeManager.SimulationTime;
    }

    public void StopJourneyInteractions()
    {
        journeyInteractionsEnabled = false;
    }

    /// <summary>
    /// Prevents optional need-driven interactions after aircraft boarding is
    /// released, while still allowing mandatory journey interactions.
    /// </summary>
    public void SuppressOptionalInteractions()
    {
        optionalInteractionsSuppressed = true;

        if (mandatoryInteractionActive)
            return;

        bool resumeJourney = journeyInteractionsEnabled;
        if (interactionRoutine != null)
        {
            StopCoroutine(interactionRoutine);
            interactionRoutine = null;
        }

        ResumeInteractionNeedDecay();
        ReleaseCurrentReservation();

        if (movement != null && (movement.IsMoving || movement.IsPathPending))
            movement.Stop();

        currentStatus = "Optional interactions suppressed for boarding";

        if (resumeJourney)
            ResumeJourneyRoute();
    }

    public void ResetOptionalInteractionSuppression()
    {
        optionalInteractionsSuppressed = false;
        nextDecisionTime = GameTimeManager.SimulationTime;
    }

    /// <summary>
    /// Starts a specific journey-stage interaction, bypassing utility scoring
    /// while retaining the provider's normal reservation and queue behaviour.
    /// </summary>
    public bool BeginMandatoryInteraction(
        InteractionProvider provider,
        InteractionDefinition definition,
        PlacedBuilding allowedStartFootprint = null,
        PlacedBuilding allowedTargetFootprint = null)
    {
        if (externallyControlled || needs == null || movement == null ||
            provider == null || definition == null ||
            reservedProvider != null || queuedProvider != null ||
            interactionRoutine != null || !provider.CanOffer(definition))
        {
            return false;
        }

        journeyInteractionsEnabled = false;
        journeyAllowedStartFootprint = allowedStartFootprint;
        journeyAllowedTargetFootprint = allowedTargetFootprint;
        mandatoryInteractionActive = true;

        if (provider.Queue != null && provider.Queue.QueueEnabled)
        {
            float travelTime = movement.EstimateDirectTravelTime(provider.InteractionPosition);
            if (float.IsInfinity(travelTime) || float.IsNaN(travelTime) ||
                !provider.Queue.TryJoin(this, definition, travelTime))
            {
                FailMandatoryInteraction(provider, definition,
                    "Could not join mandatory interaction queue");
                return false;
            }

            queuedProvider = provider;
            queuedInteraction = definition;
            currentInteractionName = definition.DisplayName;
            nextQueuePositionRefresh = 0f;
            UpdateQueueState();
            return true;
        }

        if (!provider.TryReserve(this, definition))
        {
            FailMandatoryInteraction(provider, definition,
                "Mandatory interaction reservation unavailable");
            return false;
        }

        reservedProvider = provider;
        reservedInteraction = definition;
        currentInteractionName = definition.DisplayName;

        if (movement.IsAtInteractionApproach(provider))
        {
            HandleMovementArrived();
            return true;
        }

        if (!movement.MoveToQueued(provider, PedestrianPathfinder.PathRequestPriority.Mandatory, false))
        {
            FailMandatoryInteraction(provider, definition,
                "No path to mandatory interaction");
            return false;
        }

        currentStatus = "Walking to " + currentInteractionName;
        return true;
    }

    private void FailMandatoryInteraction(
        InteractionProvider provider,
        InteractionDefinition definition,
        string reason)
    {
        bool wasMandatory = mandatoryInteractionActive;
        mandatoryInteractionActive = false;
        if (queuedProvider != null && queuedProvider.Queue != null)
            queuedProvider.Queue.Leave(this);
        else if (reservedProvider != null && reservedInteraction != null)
            reservedProvider.ReleaseReservation(this, reservedInteraction);

        queuedProvider = null;
        queuedInteraction = null;
        reservedProvider = null;
        reservedInteraction = null;
        currentInteractionName = string.Empty;
        currentStatus = reason;

        if (wasMandatory)
            MandatoryInteractionFailed?.Invoke(provider, definition, reason);
    }

    private void ResumeJourneyRoute()
    {
        if (!journeyInteractionsEnabled || movement == null ||
            reservedProvider != null || queuedProvider != null ||
            interactionRoutine != null)
            return;

        if (!movement.MoveToAllowingOccupiedEndpointsQueued(
                journeyDestination,
                journeyAllowedStartFootprint,
                journeyAllowedTargetFootprint))
        {
            journeyInteractionsEnabled = false;
            currentStatus = "Mandatory journey route could not be resumed";
        }
        else
        {
            currentStatus = "Resuming passenger journey";
        }
    }

    private PedestrianPathfinder.PathRequestPriority CurrentInteractionPathPriority =>
        mandatoryInteractionActive
            ? PedestrianPathfinder.PathRequestPriority.Mandatory
            : PedestrianPathfinder.PathRequestPriority.Optional;

    public string CurrentInteractionName => currentInteractionName;

    public string DebugQueueStatus
    {
        get
        {
            InteractionProvider provider = queuedProvider != null
                ? queuedProvider
                : reservedProvider;
            InteractionDefinition definition = queuedInteraction != null
                ? queuedInteraction
                : reservedInteraction;

            if (provider == null)
                return "No queued or reserved provider";

            string providerName = provider.name;
            string interactionName = definition != null
                ? definition.DisplayName
                : currentInteractionName;

            if (provider.Queue == null)
                return "Provider: " + providerName +
                    " / Interaction: " + interactionName +
                    " / Provider has no InteractionQueue";

            return "Provider: " + providerName +
                " / Interaction: " + interactionName +
                " / " + provider.Queue.GetDebugStatus(this);
        }
    }
    public IReadOnlyList<DebugCandidateSnapshot> DebugCandidates => debugCandidates;

    public string DebugActivity
    {
        get
        {
            if (groupController != null && groupController.IsBusy)
                return groupController.CurrentStatus;
            if (seatingController != null && seatingController.IsBusy)
                return seatingController.CurrentStatus;
            if (socialController != null && socialController.IsBusy)
                return socialController.CurrentStatus;
            if (reservedProvider != null || queuedProvider != null ||
                interactionRoutine != null)
                return string.IsNullOrEmpty(currentInteractionName)
                    ? currentStatus
                    : currentInteractionName;
            if (movement != null && (movement.IsMoving || movement.IsPathPending))
                return movement.MovementStatus;
            return "None";
        }
    }

    public string DebugActivitySource
    {
        get
        {
            if (groupController != null && groupController.IsBusy)
                return "Group Conversation Controller";
            if (seatingController != null && seatingController.IsBusy)
                return "Seating Controller";
            if (socialController != null && socialController.IsBusy)
                return "Social Interaction Controller";
            if (reservedProvider != null || queuedProvider != null ||
                interactionRoutine != null)
                return "Interaction Controller";
            if (movement != null && (movement.IsMoving || movement.IsPathPending))
                return "Pedestrian Movement Controller";
            return "None";
        }
    }

    public string DebugActivityStatus
    {
        get
        {
            if (groupController != null && groupController.IsBusy)
                return groupController.CurrentStatus;
            if (seatingController != null && seatingController.IsBusy)
                return seatingController.CurrentStatus;
            if (socialController != null && socialController.IsBusy)
                return socialController.CurrentStatus;
            if (reservedProvider != null || queuedProvider != null ||
                interactionRoutine != null)
                return currentStatus;
            if (movement != null && (movement.IsMoving || movement.IsPathPending))
                return movement.MovementStatus;
            return currentStatus;
        }
    }

    public string DebugDecisionStatus
    {
        get
        {
            if (groupController != null && groupController.IsBusy)
                return "Paused: pedestrian is in a group conversation.";
            if (seatingController != null && seatingController.IsBusy)
                return "Paused: pilot is participating in a seated activity.";
            if (socialController != null && socialController.IsBusy)
                return "Paused: pilot is socializing.";
            if (queuedProvider != null)
                return "Paused: pilot is handling an interaction queue.";
            if (reservedProvider != null || interactionRoutine != null)
                return "Paused: pedestrian has an active interaction.";
            if (movement != null && (movement.IsMoving || movement.IsPathPending))
                return "Paused: pilot is moving.";
            if (currentStatus == "No suitable available interactions")
                return "Latest decision found no suitable available interactions.";
            return "No decision shortlist recorded yet.";
        }
    }

    public bool CanPauseForSocial =>
        reservedProvider == null &&
        queuedProvider == null &&
        interactionRoutine == null &&
        (socialController == null || !socialController.IsBusy) &&
        (seatingController == null || !seatingController.IsBusy) &&
        (groupController == null || !groupController.IsBusy) &&
        movement != null &&
        !movement.IsMoving && !movement.IsPathPending;

    private void Awake()
    {
        needs = GetComponent<UtilityNeeds>();
        movement = GetComponent<PedestrianMovementController>();
        socialController = GetComponent<PilotSocialInteractionController>();
        seatingController = GetComponent<PilotSocialSeatingController>();
        groupController = GetComponent<PilotGroupConversationController>();
        accessProfile = GetComponent<PedestrianAccessProfile>();
        roomPurposeController = FindAnyObjectByType<RoomPurposeController>();
    }

    private void OnEnable()
    {
        SubscribeToSimulationSteps();
        if (movement == null)
            movement = GetComponent<PedestrianMovementController>();

        if (movement != null)
        {
            movement.Arrived += HandleMovementArrived;
            movement.PathFailed += HandlePathFailed;
        }
    }

    private void OnDisable()
    {
        UnsubscribeFromSimulationSteps();
        exitingInteraction = false;
        if (movement != null)
            movement.SetScreeningExitTransit(false);
        else if (accessProfile != null)
            accessProfile.SetScreeningExitTransit(false);
        if (movement != null)
        {
            movement.Arrived -= HandleMovementArrived;
            movement.PathFailed -= HandlePathFailed;
            movement.Stop();
        }

        if (interactionRoutine != null)
        {
            StopCoroutine(interactionRoutine);
            interactionRoutine = null;
        }

        ResumeInteractionNeedDecay();
        mandatoryInteractionActive = false;
        ReleaseCurrentReservation();
        currentStatus = "Disabled";
    }

    private void Update()
    {
        EnsureSimulationStepSubscription();
        if (subscribedGameTimeManager == null)
            UpdateInteractionState();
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

    private void HandleSimulationStepAdvanced(float stepDeltaTime)
    {
        simulationUpdateAccumulator += stepDeltaTime;
        while (simulationUpdateAccumulator >= SimulationUpdateIntervalSeconds)
        {
            simulationUpdateAccumulator -= SimulationUpdateIntervalSeconds;
            UpdateInteractionState();
        }
    }

    private void UpdateInteractionState()
    {
        if (externallyControlled || needs == null || movement == null)
            return;

        if ((socialController != null && socialController.IsBusy) ||
            (seatingController != null && seatingController.IsBusy) ||
            (groupController != null && groupController.IsBusy))
            return;

        // Keep the queue reservation while an interaction is being performed
        // or while its post-interaction exit route is active. Queue maintenance
        // must not replace that route with the old queue-slot destination.
        if (interactionRoutine != null || exitingInteraction)
            return;

        if (queuedProvider != null)
        {
            UpdateQueueState();
            return;
        }

        if (reservedProvider != null && !reservedProvider.isActiveAndEnabled)
        {
            CancelCurrentInteraction("Interaction provider became unavailable");
            return;
        }

        if (reservedInteraction != null || movement.IsPathPending ||
            (movement.IsMoving && !journeyInteractionsEnabled))
            return;

        if (GameTimeManager.SimulationTime < nextDecisionTime)
            return;

        nextDecisionTime = GameTimeManager.SimulationTime + decisionInterval;
        TryStartSelectedInteraction(false);
    }

    private static bool IsBodySecurityProvider(InteractionProvider provider)
    {
        if (provider == null)
            return false;

        PassengerJourneyServicePoint servicePoint =
            provider.GetComponent<PassengerJourneyServicePoint>();
        return servicePoint != null &&
               servicePoint.Role == PassengerJourneyStationRole.BodySecurity;
    }

    /// <summary>
    /// Returns true when at least one available interaction can improve a current need
    /// and has a finite direct-distance travel estimate. The queued movement request
    /// validates the actual path before the pedestrian starts walking.
    /// </summary>
    public bool HasSuitableAvailableInteraction()
    {
        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
        if (needs == null || movement == null)
            return false;

        UtilityAISpatialRegistry<InteractionProvider>.GetNearby(
            transform.position, interactionSearchRadius, nearbyProviders);

        for (int providerIndex = 0; providerIndex < nearbyProviders.Count; providerIndex++)
        {
            InteractionProvider provider = nearbyProviders[providerIndex];
            if (provider == null || !provider.InteractionsEnabled ||
                !movement.CanAccessSecurityAreaAtWorldPosition(
                    provider.InteractionPosition,
                    IsBodySecurityProvider(provider)) ||
                (roomPurposeController != null &&
                 !roomPurposeController.IsPositionAccessibleToPedestrian(
                     provider.InteractionPosition, accessProfile)))
                continue;

            bool travelTimeCalculated = false;
            float providerTravelTime = float.PositiveInfinity;

            foreach (InteractionDefinition definition in provider.Interactions)
            {
                if (definition == null || !provider.CanOffer(definition) ||
                    CalculateUtility(definition) <= 0f)
                    continue;

                if (!travelTimeCalculated)
                {
                    travelTimeCalculated = true;
                    providerTravelTime = movement.EstimateDirectTravelTime(provider.InteractionPosition);
                }

                if (!float.IsInfinity(providerTravelTime) &&
                    !float.IsNaN(providerTravelTime))
                {
                    return true;
                }
            }
        }

        return false;
    
        }
        finally
        {
            PerformanceMonitoringManager.RecordTrackedMethod("HasSuitableAvailableInteraction", performanceTimingStart);
        }
}

    /// <summary>
    /// True while no utility interaction or social activity currently owns this pedestrian.
    /// </summary>
    public bool CanWander =>
        reservedProvider == null &&
        queuedProvider == null &&
        interactionRoutine == null &&
        (socialController == null || !socialController.IsBusy) &&
        (seatingController == null || !seatingController.IsBusy) &&
        (groupController == null || !groupController.IsBusy);

    /// <summary>
    /// Immediately attempts the normal utility-selected interaction for a current need.
    /// Unlike the random activity hook, this respects need thresholds and utility weights.
    /// </summary>
    public bool TryStartUrgentNeedInteraction()
    {
        if (!isActiveAndEnabled || externallyControlled ||
            optionalInteractionsSuppressed || !CanWander ||
            movement == null || movement.IsMoving || movement.IsPathPending)
            return false;

        nextDecisionTime = GameTimeManager.SimulationTime + decisionInterval;
        return TryStartSelectedInteraction(false);
    }

    /// <summary>Starts a random need-improving interaction even when its need is already satisfied.</summary>
    public bool TryStartRandomNeedInteraction()
    {
        if (!isActiveAndEnabled || externallyControlled || !CanWander ||
            movement == null || movement.IsMoving || movement.IsPathPending)
            return false;

        nextDecisionTime = GameTimeManager.SimulationTime + decisionInterval;
        return TryStartSelectedInteraction(true);
    }

    private bool TryStartSelectedInteraction(bool ignoreNeedThreshold)
    {
        if (optionalInteractionsSuppressed)
            return false;

        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
        shortlist.Clear();
        debugCandidates.Clear();

        UtilityAISpatialRegistry<InteractionProvider>.GetNearby(
            transform.position, interactionSearchRadius, nearbyProviders);

        for (int providerIndex = 0; providerIndex < nearbyProviders.Count; providerIndex++)
        {
            InteractionProvider provider = nearbyProviders[providerIndex];
            if (provider == null || !provider.InteractionsEnabled ||
                !movement.CanAccessSecurityAreaAtWorldPosition(
                    provider.InteractionPosition,
                    IsBodySecurityProvider(provider)) ||
                (roomPurposeController != null &&
                 !roomPurposeController.IsPositionAccessibleToPedestrian(
                     provider.InteractionPosition, accessProfile)))
                continue;

            bool travelTimeCalculated = false;
            float providerTravelTime = float.PositiveInfinity;

            foreach (InteractionDefinition definition in provider.Interactions)
            {
                if (definition == null || !provider.CanOffer(definition))
                    continue;

                if (ignoreNeedThreshold && IsSeatingInteraction(definition))
                    continue;

                float utility = CalculateUtility(definition, ignoreNeedThreshold);
                if (utility <= 0f)
                    continue;

                Vector3 interactionPosition = provider.InteractionPosition;

                if (roomPurposeController != null &&
                    roomPurposeController.IsPositionInPilotsLounge(interactionPosition))
                {
                    utility *= pilotsLoungeUtilityMultiplier;
                }

                if (!travelTimeCalculated)
                {
                    travelTimeCalculated = true;
                    providerTravelTime = movement.EstimateDirectTravelTime(provider.InteractionPosition);
                }

                float travelTime = providerTravelTime;
                if (float.IsInfinity(travelTime) || float.IsNaN(travelTime))
                    continue;

                float waitingTime = provider.Queue != null &&
                                    provider.Queue.QueueEnabled
                    ? provider.Queue.GetEstimatedWaitTime()
                    : 0f;

                float totalTime =
                    travelTime + waitingTime + definition.DurationSeconds;

                float departureUrgency = needs.GetUrgency(UtilityNeeds.NeedType.DepartureUrgency) / 100f;
                float departureInfluence = Mathf.Clamp01(
                    departureUrgency * needs.GetUtilityWeight(UtilityNeeds.NeedType.DepartureUrgency));
                float urgencyAdjustedTimeCost = timeCostPerSecond *
                    (1f + departureInfluence * 4f);

                float timeAdjustedScore =
                    utility / (1f + totalTime * urgencyAdjustedTimeCost);

                if (timeAdjustedScore <= 0f)
                    continue;

                AddToShortlist(new InteractionCandidate
                {
                    Provider = provider,
                    Definition = definition,
                    Utility = utility,
                    Score = timeAdjustedScore,
                    TravelTime = travelTime,
                    WaitingTime = waitingTime
                });
            }
        }

        if (shortlist.Count == 0)
        {
            currentStatus = "No suitable available interactions";
            return false;
        }

        foreach (InteractionCandidate candidate in shortlist)
        {
            debugCandidates.Add(new DebugCandidateSnapshot(
                candidate.Provider,
                candidate.Definition,
                candidate.Utility,
                candidate.Score,
                candidate.TravelTime,
                candidate.WaitingTime));
        }

        InteractionCandidate selected = SelectWeightedCandidate();
        for (int i = 0; i < debugCandidates.Count; i++)
        {
            DebugCandidateSnapshot snapshot = debugCandidates[i];
            if (snapshot.Provider == selected.Provider &&
                snapshot.Definition == selected.Definition)
            {
                snapshot.Selected = true;
                break;
            }
        }

        if (selected.Provider == null || selected.Definition == null)
        {
            currentStatus = "Selected interaction became unavailable";
            return false;
        }

        if (selected.Provider.Queue != null &&
            selected.Provider.Queue.QueueEnabled)
        {
            if (!selected.Provider.Queue.TryJoin(
                    this,
                    selected.Definition,
                    selected.TravelTime))
            {
                currentStatus = "Could not join interaction queue";
                return false;
            }

            queuedProvider = selected.Provider;
            queuedInteraction = selected.Definition;
            currentInteractionName = selected.Definition.DisplayName;
            nextQueuePositionRefresh = 0f;
            UpdateQueueState();
            return true;
        }

        if (!selected.Provider.TryReserve(this, selected.Definition))
        {
            currentStatus = "Interaction reservation unavailable";
            return false;
        }

        reservedProvider = selected.Provider;
        reservedInteraction = selected.Definition;
        currentInteractionName = selected.Definition.DisplayName;

        if (movement.IsAtInteractionApproach(selected.Provider))
        {
            HandleMovementArrived();
            return true;
        }

        if (!movement.MoveToQueued(selected.Provider, PedestrianPathfinder.PathRequestPriority.Optional))
        {
            CancelCurrentInteraction("Could not find a path to interaction");
            return false;
        }

        currentStatus = "Walking to " + currentInteractionName;
        return true;
    
        }
        finally
        {
            PerformanceMonitoringManager.RecordTrackedMethod("TryStartSelectedInteraction", performanceTimingStart);
        }
}

    private void AddToShortlist(InteractionCandidate candidate)
    {
        int insertIndex = shortlist.Count;

        for (int i = 0; i < shortlist.Count; i++)
        {
            if (candidate.Score > shortlist[i].Score)
            {
                insertIndex = i;
                break;
            }
        }

        shortlist.Insert(insertIndex, candidate);

        int maximumCandidates = Mathf.Max(1, shortlistSize);
        if (shortlist.Count > maximumCandidates)
            shortlist.RemoveAt(shortlist.Count - 1);
    }

    private InteractionCandidate SelectWeightedCandidate()
    {
        float totalWeight = 0f;

        foreach (InteractionCandidate candidate in shortlist)
            totalWeight += candidate.Score;

        if (totalWeight <= 0f)
            return shortlist[0];

        float roll = UnityEngine.Random.value * totalWeight;

        foreach (InteractionCandidate candidate in shortlist)
        {
            roll -= candidate.Score;

            if (roll <= 0f)
                return candidate;
        }

        return shortlist[shortlist.Count - 1];
    }

    private static bool IsSeatingInteraction(InteractionDefinition definition)
    {
        if (definition == null || string.IsNullOrEmpty(definition.InteractionId))
            return false;

        string id = definition.InteractionId;
        return id.IndexOf("sit", StringComparison.OrdinalIgnoreCase) >= 0 ||
               id.IndexOf("seat", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private float CalculateUtility(InteractionDefinition definition, bool ignoreNeedThreshold = false)
    {
        float score = 0f;

        foreach (InteractionDefinition.NeedEffect effect in definition.NeedEffects)
        {
            if (effect == null || effect.satisfactionAmount <= 0f)
                continue;

            float currentNeedValue = needs.GetValue(effect.need);

            if (!ignoreNeedThreshold && currentNeedValue >= effect.maximumNeedValueToConsider)
                continue;

            float urgency = ignoreNeedThreshold
                ? Mathf.Max(1f, needs.GetUrgency(effect.need))
                : needs.GetUrgency(effect.need);
            float utilityWeight = ignoreNeedThreshold
                ? Mathf.Max(0.1f, needs.GetUtilityWeight(effect.need))
                : needs.GetUtilityWeight(effect.need);
            float potentialSatisfaction = Mathf.Min(100f, effect.satisfactionAmount);
            score += urgency * utilityWeight * potentialSatisfaction / 100f;
        }

        if (score <= 0f)
            return 0f;


        foreach (InteractionDefinition.NeedConflict conflict in definition.NeedConflicts)
        {
            if (conflict == null || conflict.penaltyAtMaximumUrgency <= 0f)
                continue;

            float conflictingUrgency = needs.GetUrgency(conflict.need) / 100f;
            float penalty = conflictingUrgency * conflict.penaltyAtMaximumUrgency;
            score *= 1f - Mathf.Clamp01(penalty);
        }

        return score;
    }

    private void UpdateQueueState()
    {
        if (queuedProvider == null || queuedInteraction == null ||
            !queuedProvider.isActiveAndEnabled ||
            queuedProvider.Queue == null ||
            !queuedProvider.Queue.QueueEnabled ||
            !queuedProvider.Queue.IsQueued(this))
        {
            CancelQueuedInteraction("Interaction queue became unavailable");
            return;
        }

        InteractionQueue queue = queuedProvider.Queue;

        // Reaching the front waiting position, not joining the queue, grants
        // the provider reservation. This prevents a distant agent from holding
        // the active interaction slot while it is still walking across the terminal.
        if (!queue.IsActive(this) &&
            queue.IsNext(this) &&
            queue.IsAtQueuePosition(this))
        {
            queue.TryActivateAtFront(this);
        }

        if (queue.IsActive(this))
        {
            reservedProvider = queuedProvider;
            reservedInteraction = queuedInteraction;

            // The passenger may already be standing at this provider's
            // approach point (for example, after choosing the same station
            // again). In that case there will be no new Arrived event to start
            // the interaction, so begin it directly instead of leaving the
            // passenger holding the active queue slot indefinitely.
            if (interactionRoutine != null)
                return;

            if (movement.IsAtInteractionApproach(queuedProvider))
            {
                HandleMovementArrived();
                return;
            }

            if (!movement.IsMoving && !movement.IsPathPending &&
                GameTimeManager.SimulationTime >= nextQueuePositionRefresh)
            {
                nextQueuePositionRefresh = GameTimeManager.SimulationTime + queuePositionRefreshInterval;
                lastQueueDestination = queuedProvider.InteractionPosition;

                if (!movement.MoveDirectToInteraction(queuedProvider))
                    CancelQueuedInteraction("Could not reach interaction");
                else
                    currentStatus = "Walking to " + currentInteractionName;
            }

            return;
        }

        reservedProvider = null;
        reservedInteraction = null;

        if (GameTimeManager.SimulationTime < nextQueuePositionRefresh)
            return;

        nextQueuePositionRefresh = GameTimeManager.SimulationTime + queuePositionRefreshInterval;
        Vector3 queuePosition = queue.GetQueuePosition(this);

        bool destinationChanged =
            Vector3.Distance(lastQueueDestination, queuePosition) > 0.15f;

        if (!movement.IsMoving && !movement.IsPathPending && destinationChanged)
        {
            lastQueueDestination = queuePosition;

            bool queueMovementStarted = queue.IsFirstWaitingPosition(this)
                ? movement.MoveDirectTo(queuePosition)
                : movement.MoveToWithRetryQueued(
                    queuePosition, CurrentInteractionPathPriority);
            if (!queueMovementStarted)
            {
                CancelQueuedInteraction("Could not reach queue position");
                return;
            }
        }
        else if (movement.IsMoving && destinationChanged &&
                 Vector3.Distance(movement.Destination, queuePosition) > 0.15f)
        {
            lastQueueDestination = queuePosition;

            bool queueMovementStarted = queue.IsFirstWaitingPosition(this)
                ? movement.MoveDirectTo(queuePosition)
                : movement.MoveToWithRetryQueued(
                    queuePosition, CurrentInteractionPathPriority);
            if (!queueMovementStarted)
            {
                CancelQueuedInteraction("Could not reach updated queue position");
                return;
            }
        }

        currentStatus = "Waiting in queue for " + currentInteractionName;
    }

    private void HandleMovementArrived()
    {
        // The arrival at an optional post-interaction exit point completes the
        // interaction route; it must not start the interaction a second time.
        if (exitingInteraction)
            return;

        if (queuedProvider != null)
        {
            InteractionQueue queue = queuedProvider.Queue;
            if (queue == null)
                return;

            // A queue entry becomes active only after physically reaching the
            // front waiting position. Until then it cannot reserve the provider.
            if (!queue.IsActive(this) && !queue.TryActivateAtFront(this))
                return;

            // A passenger can be promoted while still walking to their old
            // queue slot. Reaching that slot is not reaching the provider.
            // Keep the queue reservation and let UpdateQueueState redirect
            // them to the actual interaction approach on its next update.
            if (!movement.IsAtInteractionApproach(queuedProvider))
            {
                // The active queue entry may have arrived at its old
                // FirstQueuePoint after being promoted. Redirect immediately
                // instead of relying on UpdateQueueState, which can be
                // skipped while another controller temporarily owns the agent.
                reservedProvider = queuedProvider;
                reservedInteraction = queuedInteraction;

                if (!movement.MoveDirectToInteraction(queuedProvider))
                {
                    CancelQueuedInteraction(
                        "Could not reach interaction after queue promotion");
                }
                else
                {
                    currentStatus = "Walking to " + currentInteractionName;
                }

                return;
            }

            reservedProvider = queuedProvider;
            reservedInteraction = queuedInteraction;
        }

        if (reservedProvider == null || reservedInteraction == null)
            return;

        // A passenger can arrive at its mandatory transport destination while
        // an optional interaction is reserved. Only treat an Arrived event as
        // interaction arrival when the movement controller confirms that the
        // passenger reached this provider's approach point.
        if (journeyInteractionsEnabled &&
            !movement.IsAtInteractionApproach(reservedProvider))
            return;

        float distance =
            Vector3.Distance(transform.position, movement.Destination);

        if (distance > reservedInteraction.InteractionRange)
        {
            if (queuedProvider != null)
                CancelQueuedInteraction("Arrived outside interaction range");
            else
                CancelCurrentInteraction("Arrived outside interaction range");

            return;
        }

        // Move from the reachable approach point to the object's animation position.
        // This point may intentionally be inside the object's occupied footprint.
        movement.AlignToAnimationPoint(reservedProvider);

        currentStatus = "Performing " + reservedInteraction.DisplayName;
        interactionRoutine = StartCoroutine(PerformInteraction());
    }

    private IEnumerator PerformInteraction()
    {
        PauseInteractionNeedDecay();
        float duration = reservedInteraction.DurationSeconds;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            if (reservedProvider == null ||
                !reservedProvider.isActiveAndEnabled ||
                reservedInteraction == null)
            {
                CancelCurrentInteraction("Interaction interrupted");
                yield break;
            }

            elapsed += GameTimeManager.SimulationDeltaTime;
            yield return null;
        }

        InteractionDefinition completedInteraction = reservedInteraction;
        InteractionProvider completedProvider = reservedProvider;
        ResumeInteractionNeedDecay();

        if (completedInteraction == null || needs == null)
        {
            CancelCurrentInteraction("Interaction data became unavailable");
            yield break;
        }

        IReadOnlyList<InteractionDefinition.NeedEffect> needEffects =
            completedInteraction.NeedEffects;

        if (needEffects != null)
        {
            foreach (InteractionDefinition.NeedEffect effect in needEffects)
            {
                if (effect == null || Mathf.Approximately(effect.satisfactionAmount, 0f))
                    continue;

                needs.ModifyNeed(effect.need, effect.satisfactionAmount);
            }
        }


        PlacedBuilding completedBuilding =
            completedProvider != null
                ? completedProvider.GetComponentInParent<PlacedBuilding>()
                : null;

        PassengerJourneyServicePoint completedServicePoint =
            completedProvider != null
                ? completedProvider.GetComponent<PassengerJourneyServicePoint>()
                : null;

        if (completedBuilding != null && completedServicePoint != null &&
            completedServicePoint.Role == PassengerJourneyStationRole.BodySecurity)
        {
            if (accessProfile == null)
                accessProfile = GetComponent<PedestrianAccessProfile>();
            if (accessProfile == null)
                accessProfile = gameObject.AddComponent<PedestrianAccessProfile>();

            accessProfile.SetSecurityScreened(true);
            accessProfile.SetCriticalAreaAccess(false);
            if (movement != null)
                movement.SetScreeningExitTransit(
                    completedProvider != null &&
                    completedProvider.HasAnimationExitPoint);
            else
                accessProfile.SetScreeningExitTransit(false);
        }

        currentStatus = "Completed " + completedInteraction.DisplayName;
        TraceInteractionLifecycle("completion-started", completedProvider, completedInteraction);

        // Some interactions (for example, body security) are pass-through
        // stations. Walk to their optional exit point before releasing the
        // reservation or reporting the mandatory interaction as complete.
        if (completedProvider != null &&
            completedProvider.HasAnimationExitPoint &&
            movement != null)
        {
            exitingInteraction = true;
            if (!movement.MoveDirectTo(
                    completedProvider.AnimationExitPosition,
                    completedBuilding))
            {
                exitingInteraction = false;
                CancelCurrentInteraction("Could not find a path through interaction exit");
                yield break;
            }

            currentStatus = "Walking through " + completedInteraction.DisplayName;
            double exitStartTime = GameTimeManager.SimulationTime;
            bool exitTimedOut = false;

            while (movement != null && (movement.IsMoving || movement.IsPathPending))
            {
                if (GameTimeManager.SimulationTime - exitStartTime >=
                    interactionExitTimeout)
                {
                    exitTimedOut = true;
                    break;
                }

                yield return null;
            }

            if (movement == null)
            {
                exitingInteraction = false;
                CancelCurrentInteraction("Movement controller became unavailable during interaction exit");
                yield break;
            }

            // Never keep a provider reservation indefinitely because its
            // optional exit route is blocked or cannot be completed. Return
            // the pedestrian to the reachable approach point before freeing
            // the slot so the next queued user can proceed.
            if (exitTimedOut || !movement.HasArrived)
            {
                if (mandatoryInteractionActive)
                {
                    exitingInteraction = false;
                    CancelCurrentInteraction(
                        exitTimedOut
                            ? "Mandatory interaction exit timed out"
                            : "Could not reach mandatory interaction exit point");
                    yield break;
                }

                movement.Stop();
                movement.AlignToInteractionPoint(completedProvider);
                currentStatus = "Completed " + completedInteraction.DisplayName +
                    " (returned to approach point)";
            }

            movement.CompleteScreeningExitAtCurrentPosition();
            exitingInteraction = false;
        }
        else if (completedProvider != null && movement != null)
        {
            // Preserve the existing return-to-approach behaviour by default.
            TraceInteractionLifecycle("align-approach-start", completedProvider, completedInteraction);
            movement.AlignToInteractionPoint(completedProvider);
            TraceInteractionLifecycle("align-approach-finished", completedProvider, completedInteraction);
        }

        interactionRoutine = null;

        if (queuedProvider != null && queuedProvider.Queue != null)
        {
            TraceInteractionLifecycle("queue-complete-start", queuedProvider, queuedInteraction);
            queuedProvider.Queue.Complete(this);
            TraceInteractionLifecycle("queue-complete-returned", queuedProvider, queuedInteraction);
            queuedProvider = null;
            queuedInteraction = null;
            reservedProvider = null;
            reservedInteraction = null;
            currentInteractionName = string.Empty;
        }
        else
        {
            TraceInteractionLifecycle("reservation-release-start", completedProvider, completedInteraction);
            ReleaseCurrentReservation();
            TraceInteractionLifecycle("reservation-release-finished", completedProvider, completedInteraction);
        }

        TraceInteractionLifecycle("completion-cleanup-finished", completedProvider, completedInteraction);

        if (completedProvider != null)
        {
            hasLastCompletedInteraction = true;
            lastCompletedProviderName = completedProvider.name;
            lastCompletedInteractionName = completedInteraction.DisplayName;
            lastCompletedPosition = transform.position;
            lastCompletedSimulationTime = GameTimeManager.SimulationTime;
        }

        nextDecisionTime = GameTimeManager.SimulationTime + decisionInterval;

        // Notify passenger activity controllers only after the provider queue
        // and reservation have been released. They can immediately reconsider
        // any other unmet needs before starting optional wandering or seat rest.
        InteractionCompleted?.Invoke(completedProvider, completedInteraction);

        if (mandatoryInteractionActive)
        {
            mandatoryInteractionActive = false;
            MandatoryInteractionCompleted?.Invoke(
                completedProvider, completedInteraction);
            yield break;
        }

        ResumeJourneyRoute();
    }

    private void TraceInteractionLifecycle(string phase, InteractionProvider provider, InteractionDefinition definition)
    {
        if (!logInteractionLifecycle)
            return;

        string providerName = provider != null ? provider.name : "<none>";
        string interactionName = definition != null ? definition.DisplayName : "<none>";
        string queueState = provider != null && provider.Queue != null
            ? "queueActive=" + provider.Queue.IsActive(this) + ", queueWaiting=" + provider.Queue.WaitingCount
            : "queue=none";

        Debug.Log(
            "[InteractionTrace] " + phase +
            " | frame=" + Time.frameCount +
            " | simTime=" + GameTimeManager.SimulationTime.ToString("F2") +
            " | agent=" + name +
            " | provider=" + providerName +
            " | interaction=" + interactionName +
            " | status=" + currentStatus +
            " | routine=" + (interactionRoutine != null) +
            " | reserved=" + (reservedProvider != null) +
            " | queued=" + (queuedProvider != null) +
            " | pathPending=" + (movement != null && movement.IsPathPending) +
            " | " + queueState,
            this);
    }
    private void PauseInteractionNeedDecay()
    {
        ResumeInteractionNeedDecay();

        if (needs == null || reservedInteraction == null)
            return;

        IReadOnlyList<InteractionDefinition.NeedEffect> effects =
            reservedInteraction.NeedEffects;

        if (effects == null)
            return;

        foreach (InteractionDefinition.NeedEffect effect in effects)
        {
            if (effect == null || effect.satisfactionAmount <= 0f ||
                replenishingNeeds.Contains(effect.need))
                continue;

            needs.PauseNeedDecay(effect.need);
            replenishingNeeds.Add(effect.need);
        }

    }

    private void ResumeInteractionNeedDecay()
    {
        if (needs != null)
        {
            foreach (UtilityNeeds.NeedType need in replenishingNeeds)
                needs.ResumeNeedDecay(need);
        }

        replenishingNeeds.Clear();
    }

    private void HandlePathFailed()
    {
        if (exitingInteraction)
        {
            CancelCurrentInteraction("Path through interaction exit failed");
            return;
        }

        if (queuedProvider != null)
            CancelQueuedInteraction("Path to queue position failed");
        else if (reservedInteraction != null)
            CancelCurrentInteraction("Path to interaction failed");
    }

    private void CancelQueuedInteraction(string reason)
    {
        bool wasMandatory = mandatoryInteractionActive;
        InteractionProvider failedProvider = queuedProvider;
        InteractionDefinition failedDefinition = queuedInteraction;
        mandatoryInteractionActive = false;
        ResumeInteractionNeedDecay();

        if (interactionRoutine != null)
        {
            StopCoroutine(interactionRoutine);
            interactionRoutine = null;
        }

        if (movement != null && (movement.IsMoving || movement.IsPathPending))
            movement.Stop();

        if (queuedProvider != null && queuedProvider.Queue != null)
            queuedProvider.Queue.Leave(this);

        queuedProvider = null;
        queuedInteraction = null;
        reservedProvider = null;
        reservedInteraction = null;
        currentInteractionName = string.Empty;
        currentStatus = reason;
        nextDecisionTime = GameTimeManager.SimulationTime + decisionInterval;
        if (wasMandatory)
            MandatoryInteractionFailed?.Invoke(failedProvider, failedDefinition, reason);
        else
            ResumeJourneyRoute();
    }

    private void CancelCurrentInteraction(string reason)
    {
        exitingInteraction = false;
        if (movement != null)
            movement.SetScreeningExitTransit(false);
        else if (accessProfile != null)
            accessProfile.SetScreeningExitTransit(false);
        bool wasMandatory = mandatoryInteractionActive;
        InteractionProvider failedProvider = reservedProvider;
        InteractionDefinition failedDefinition = reservedInteraction;
        mandatoryInteractionActive = false;
        ResumeInteractionNeedDecay();

        if (interactionRoutine != null)
        {
            StopCoroutine(interactionRoutine);
            interactionRoutine = null;
        }

        if (movement != null && (movement.IsMoving || movement.IsPathPending))
            movement.Stop();

        ReleaseCurrentReservation();
        currentStatus = reason;
        nextDecisionTime = GameTimeManager.SimulationTime + decisionInterval;
        if (wasMandatory)
            MandatoryInteractionFailed?.Invoke(failedProvider, failedDefinition, reason);
        else
            ResumeJourneyRoute();
    }

    private void ReleaseCurrentReservation()
    {
        if (queuedProvider != null && queuedProvider.Queue != null)
            queuedProvider.Queue.Leave(this);
        else if (reservedProvider != null && reservedInteraction != null)
            reservedProvider.ReleaseReservation(this, reservedInteraction);

        queuedProvider = null;
        queuedInteraction = null;
        reservedProvider = null;
        reservedInteraction = null;
        currentInteractionName = string.Empty;
    }

    private void OnValidate()
    {
        decisionInterval = Mathf.Max(0.1f, decisionInterval);
        shortlistSize = Mathf.Max(1, shortlistSize);
        timeCostPerSecond = Mathf.Max(0f, timeCostPerSecond);
        interactionSearchRadius = Mathf.Max(1f, interactionSearchRadius);
        queuePositionRefreshInterval = Mathf.Max(0.05f, queuePositionRefreshInterval);
        interactionExitTimeout = Mathf.Max(1f, interactionExitTimeout);
    }
}