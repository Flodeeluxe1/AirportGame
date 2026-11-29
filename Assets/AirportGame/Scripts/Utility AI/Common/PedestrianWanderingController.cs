using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Shared idle wandering for pedestrians. Higher-priority interactions and
/// journey controllers retain ownership of movement; this component only
/// starts short walks when the pedestrian is otherwise available.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(UtilityNeeds))]
[RequireComponent(typeof(PedestrianMovementController))]
public class PedestrianWanderingController : MonoBehaviour
{
    [Header("Wandering Area")]
    [Min(1)]
    [SerializeField] private int minimumRadiusCells = 3;
    [Min(1)]
    [SerializeField] private int maximumRadiusCells = 6;
    [Min(1)]
    [SerializeField] private int destinationSearchAttempts = 12;
    [Tooltip("Maximum candidate paths tested when a pilot needs to enter Foundation from outside it.")]
    [Min(1)]
    [SerializeField] private int maximumFoundationPathAttempts = 12;
    [SerializeField] private bool enterFoundationWhenOutside = true;

    [Header("Room Preferences")]
    [SerializeField] private bool preferPilotsLounge = true;
    [Min(1f)]
    [SerializeField] private float loungeDestinationWeight = 2f;
    [Min(1f)]
    [SerializeField] private float loungeStayWeight = 2f;

    [Header("Timing (In-Game Seconds)")]
    [Min(0f)]
    [SerializeField] private float minimumInitialDelaySeconds = 20f;
    [Min(0f)]
    [SerializeField] private float maximumInitialDelaySeconds = 40f;
    [Min(0f)]
    [SerializeField] private float minimumIdleIntervalSeconds = 20f;
    [Min(0f)]
    [SerializeField] private float maximumIdleIntervalSeconds = 40f;
    [Min(0f)]
    [SerializeField] private float minimumPauseSeconds = 5f;
    [Min(0f)]
    [SerializeField] private float maximumPauseSeconds = 15f;

    [Header("Social Priority")]
    [Range(0f, 100f)]
    [SerializeField] private float maximumSocialNeedValue = 80f;

    [Header("Runtime")]
    [SerializeField] private string currentStatus = "Idle";

    private sealed class FoundationCache
    {
        public readonly List<Vector2Int> cells = new List<Vector2Int>();
        public bool dirty = true;
    }

    private static readonly Dictionary<GridSurface, FoundationCache> FoundationCaches =
        new Dictionary<GridSurface, FoundationCache>();

    private UtilityNeeds needs;
    private PedestrianMovementController movement;
    private PilotInteractionController pilotInteractions;
    private InteractionController pedestrianInteractions;
    private AirlinePassengerAgent airlinePassenger;
    private SightseeingPassengerAgent sightseeingPassenger;
    private GridManager gridManager;
    private GridSurface gridSurface;
    private GridSurface subscribedFoundationSurface;
    private FoundationCache foundationCache;
    private PedestrianPathfinder pathfinder;
    private RoomPurposeController roomPurposeController;
    private PedestrianAccessProfile accessProfile;

    private Transform wanderAreaAnchor;
    private int wanderAreaRadius;
    private bool hasRestrictedWanderArea;
    private bool waitingAtDestination;
    private bool ownsCurrentMovement;
    private Vector3 wanderingDestination;
    private double nextWanderTime;
    private double waitUntilTime;
    private double nextEligibilityCheckTime;

    public string CurrentStatus => currentStatus;

    protected virtual void Awake()
    {
        needs = GetComponent<UtilityNeeds>();
        movement = GetComponent<PedestrianMovementController>();
        pilotInteractions = GetComponent<PilotInteractionController>();
        pedestrianInteractions = GetComponent<InteractionController>();
        airlinePassenger = GetComponent<AirlinePassengerAgent>();
        sightseeingPassenger = GetComponent<SightseeingPassengerAgent>();
        accessProfile = GetComponent<PedestrianAccessProfile>();
        ResolveWorldReferences();
    }

    protected virtual void OnEnable()
    {
        if (movement != null)
        {
            movement.Arrived += HandleMovementArrived;
            movement.PathFailed += HandleMovementPathFailed;
        }

        ResolveWorldReferences();
        nextWanderTime = GameTimeManager.SimulationTime +
            Random.Range(minimumInitialDelaySeconds, maximumInitialDelaySeconds);
        currentStatus = "Idle";
    }

    protected virtual void OnDisable()
    {
        if (movement != null)
        {
            movement.Arrived -= HandleMovementArrived;
            movement.PathFailed -= HandleMovementPathFailed;
            StopOwnWanderMovement();
        }

        if (subscribedFoundationSurface != null)
            subscribedFoundationSurface.FoundationSurfaceChanged -= HandleFoundationSurfaceChanged;

        subscribedFoundationSurface = null;
        waitingAtDestination = false;
        currentStatus = "Disabled";
    }

    /// <summary>
    /// Constrains wandering to a square radius around an assigned area anchor.
    /// Used by sightseeing passengers while they wait in their assigned area.
    /// </summary>
    public void SetWanderArea(
        Transform areaAnchor,
        int radiusCells,
        float initialDelayMin = 3f,
        float initialDelayMax = 8f,
        float intervalMin = 8f,
        float intervalMax = 18f,
        float pauseMin = 0f,
        float pauseMax = 0f)
    {
        wanderAreaAnchor = areaAnchor;
        wanderAreaRadius = Mathf.Max(1, radiusCells);
        hasRestrictedWanderArea = true;
        preferPilotsLounge = false;
        destinationSearchAttempts = 12;

        minimumInitialDelaySeconds = Mathf.Max(0f, initialDelayMin);
        maximumInitialDelaySeconds = Mathf.Max(minimumInitialDelaySeconds, initialDelayMax);
        minimumIdleIntervalSeconds = Mathf.Max(0f, intervalMin);
        maximumIdleIntervalSeconds = Mathf.Max(minimumIdleIntervalSeconds, intervalMax);
        minimumPauseSeconds = Mathf.Max(0f, pauseMin);
        maximumPauseSeconds = Mathf.Max(minimumPauseSeconds, pauseMax);

        nextWanderTime = GameTimeManager.SimulationTime +
            Random.Range(minimumInitialDelaySeconds, maximumInitialDelaySeconds);
    }

    protected virtual void Update()
    {
        long performanceTimingStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            if (movement == null || needs == null)
                return;

            if (!IsAgentStateAllowed() || !CanWander())
            {
                StopOwnWanderMovement();
                waitingAtDestination = false;
                currentStatus = "Another activity has priority";
                return;
            }

            if (pilotInteractions != null &&
                needs.GetValue(UtilityNeeds.NeedType.Social) <= maximumSocialNeedValue)
            {
                StopWandering("Social need has priority");
                return;
            }

            if (GameTimeManager.SimulationTime < nextEligibilityCheckTime)
                return;

            nextEligibilityCheckTime = GameTimeManager.SimulationTime + 1d;

            if (HasSuitableAvailableInteraction())
            {
                StopWandering("A need can be satisfied");
                return;
            }

            double currentTime = GameTimeManager.SimulationTime;
            if (waitingAtDestination)
            {
                if (currentTime < waitUntilTime)
                    return;

                waitingAtDestination = false;
                currentStatus = "Idle";
                nextWanderTime = currentTime +
                    Random.Range(minimumIdleIntervalSeconds, maximumIdleIntervalSeconds);
            }

            if (movement.IsMoving || currentTime < nextWanderTime)
                return;

            TryStartWander();
        }
        finally
        {
            PerformanceMonitoringManager.RecordTrackedMethod(
                "PedestrianWanderingController.Update", performanceTimingStart);
        }
    }

    private bool IsAgentStateAllowed()
    {
        if (sightseeingPassenger != null)
            return sightseeingPassenger.State == SightseeingPassengerAgent.PassengerState.WaitingInTerminal;

        if (airlinePassenger != null)
            return airlinePassenger.State == AirlinePassengerAgent.JourneyState.WaitingForBoarding;

        return pilotInteractions != null || pedestrianInteractions != null;
    }

    private bool CanWander()
    {
        // Passenger agents use the shared pedestrian interaction system even
        // when their prefab also contains the legacy pilot interaction system.
        if (sightseeingPassenger != null || airlinePassenger != null)
        {
            return pedestrianInteractions != null &&
                pedestrianInteractions.enabled &&
                !pedestrianInteractions.IsExternallyControlled &&
                !pedestrianInteractions.IsHandlingInteraction &&
                pedestrianInteractions.DebugActivity == "None" &&
                pedestrianInteractions.CanWander;
        }

        if (pilotInteractions != null)
            return pilotInteractions.enabled && pilotInteractions.CanWander;

        return pedestrianInteractions != null &&
            pedestrianInteractions.enabled &&
            !pedestrianInteractions.IsExternallyControlled &&
            !pedestrianInteractions.IsHandlingInteraction &&
            pedestrianInteractions.DebugActivity == "None" &&
            pedestrianInteractions.CanWander;
    }

    private bool HasSuitableAvailableInteraction()
    {
        // The standard InteractionController already claims need-driven
        // activities itself. Avoid repeating its provider scan and route
        // estimates here; CanWander/DebugActivity tells us when it owns one.
        return pilotInteractions != null &&
            sightseeingPassenger == null &&
            airlinePassenger == null &&
            pilotInteractions.HasSuitableAvailableInteraction();
    }

    private bool IsOnFoundation()
    {
        if (gridManager == null || gridSurface == null)
            ResolveWorldReferences();

        if (gridManager == null || gridSurface == null)
            return false;

        Vector2Int currentCell = gridManager.WorldToGrid(transform.position);
        return gridManager.IsInsideGrid(currentCell) &&
            gridSurface.GetSurface(currentCell) == BuildSurface.Foundation;
    }

    private void TryStartWander()
    {
        if (gridManager == null || gridSurface == null || pathfinder == null)
            ResolveWorldReferences();

        if (hasRestrictedWanderArea && wanderAreaAnchor == null)
        {
            currentStatus = "Wandering unavailable: assigned area missing";
            nextWanderTime = GameTimeManager.SimulationTime + 30d;
            return;
        }

        if (gridManager == null || gridSurface == null || pathfinder == null)
        {
            currentStatus = "Wandering unavailable: grid references missing";
            nextWanderTime = GameTimeManager.SimulationTime + 30d;
            return;
        }

        UpdateFoundationSurfaceSubscription();
        RefreshFoundationCacheIfNeeded();

        if (foundationCache == null || foundationCache.cells.Count == 0)
        {
            currentStatus = "No Foundation cells available";
            double retryDelay = hasRestrictedWanderArea
                ? Random.Range(minimumIdleIntervalSeconds, maximumIdleIntervalSeconds)
                : 30d;
            nextWanderTime = GameTimeManager.SimulationTime + retryDelay;
            return;
        }

        bool enteringFoundation = !hasRestrictedWanderArea &&
            enterFoundationWhenOutside && !IsOnFoundation();

        Vector2Int origin = hasRestrictedWanderArea && wanderAreaAnchor != null
            ? gridManager.WorldToGrid(wanderAreaAnchor.position)
            : gridManager.WorldToGrid(transform.position);

        bool currentlyInsideLounge = preferPilotsLounge &&
            roomPurposeController != null &&
            roomPurposeController.IsPositionInPilotsLounge(transform.position);

        float loungeWeight = Mathf.Max(1f, loungeDestinationWeight);
        float stayWeight = currentlyInsideLounge ? Mathf.Max(1f, loungeStayWeight) : 1f;
        float maximumCandidateWeight = preferPilotsLounge ? loungeWeight * stayWeight : 1f;

        Vector2Int currentCell = gridManager.WorldToGrid(transform.position);
        int candidateCount = foundationCache.cells.Count;
        int maximumAttempts = enteringFoundation
            ? Mathf.Min(maximumFoundationPathAttempts, candidateCount)
            : Mathf.Min(destinationSearchAttempts, candidateCount);
        int startIndex = Random.Range(0, candidateCount);

        for (int attempt = 0; attempt < maximumAttempts; attempt++)
        {
            Vector2Int candidate = foundationCache.cells[(startIndex + attempt) % candidateCount];
            if (candidate == currentCell)
                continue;

            if (hasRestrictedWanderArea)
            {
                if (Mathf.Abs(candidate.x - origin.x) > wanderAreaRadius ||
                    Mathf.Abs(candidate.y - origin.y) > wanderAreaRadius)
                    continue;
            }
            else if (!enteringFoundation)
            {
                int dx = candidate.x - origin.x;
                int dz = candidate.y - origin.y;
                int distanceSquared = dx * dx + dz * dz;
                if (distanceSquared < minimumRadiusCells * minimumRadiusCells ||
                    distanceSquared > maximumRadiusCells * maximumRadiusCells)
                    continue;
            }

            if (!pathfinder.IsWalkable(candidate))
                continue;

            if (roomPurposeController != null &&
                !roomPurposeController.IsCellAccessibleToPedestrian(candidate, accessProfile))
                continue;

            Vector3 destination = gridManager.GridToWorldCenter(candidate);
            destination.y = transform.position.y;

            if (!movement.CanAccessSecurityAreaAtWorldPosition(destination))
                continue;

            bool candidateInsideLounge = preferPilotsLounge &&
                roomPurposeController != null &&
                roomPurposeController.IsPositionInPilotsLounge(destination);
            float candidateWeight = candidateInsideLounge ? loungeWeight * stayWeight : 1f;

            if (Random.value > candidateWeight / maximumCandidateWeight)
                continue;

            if (!movement.MoveTo(destination))
                continue;

            wanderingDestination = destination;
            ownsCurrentMovement = true;
            waitingAtDestination = false;
            currentStatus = enteringFoundation ? "Entering foundation" : "Wandering";
            return;
        }

        currentStatus = "No reachable Foundation destination";
        double failureRetryDelay = hasRestrictedWanderArea
            ? Random.Range(minimumIdleIntervalSeconds, maximumIdleIntervalSeconds)
            : 30d;
        nextWanderTime = GameTimeManager.SimulationTime + failureRetryDelay;
    }

    private void HandleMovementArrived()
    {
        if (!ownsCurrentMovement ||
            (currentStatus != "Wandering" && currentStatus != "Entering foundation"))
            return;

        ownsCurrentMovement = false;
        waitingAtDestination = true;

        float pause = Random.Range(minimumPauseSeconds, maximumPauseSeconds);
        waitUntilTime = GameTimeManager.SimulationTime + pause;
        currentStatus = "Pausing after wandering";
    }

    private void HandleMovementPathFailed()
    {
        if (!ownsCurrentMovement)
            return;

        ownsCurrentMovement = false;
        waitingAtDestination = false;
        currentStatus = "Wander path failed";
        nextWanderTime = GameTimeManager.SimulationTime + 5d;
    }

    private void StopWandering(string reason)
    {
        StopOwnWanderMovement();
        waitingAtDestination = false;
        currentStatus = reason;
        nextWanderTime = GameTimeManager.SimulationTime +
            Random.Range(minimumIdleIntervalSeconds, maximumIdleIntervalSeconds);
    }

    private void StopOwnWanderMovement()
    {
        if (!ownsCurrentMovement)
            return;

        // Do not cancel a route that another controller has replaced.
        if (movement != null && movement.IsMoving &&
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

    protected virtual void OnValidate()
    {
        minimumRadiusCells = Mathf.Max(1, minimumRadiusCells);
        maximumRadiusCells = Mathf.Max(minimumRadiusCells, maximumRadiusCells);
        destinationSearchAttempts = Mathf.Max(1, destinationSearchAttempts);
        maximumFoundationPathAttempts = Mathf.Max(1, maximumFoundationPathAttempts);
        loungeDestinationWeight = Mathf.Max(1f, loungeDestinationWeight);
        loungeStayWeight = Mathf.Max(1f, loungeStayWeight);
        minimumInitialDelaySeconds = Mathf.Max(0f, minimumInitialDelaySeconds);
        maximumInitialDelaySeconds = Mathf.Max(minimumInitialDelaySeconds, maximumInitialDelaySeconds);
        minimumIdleIntervalSeconds = Mathf.Max(0f, minimumIdleIntervalSeconds);
        maximumIdleIntervalSeconds = Mathf.Max(minimumIdleIntervalSeconds, maximumIdleIntervalSeconds);
        minimumPauseSeconds = Mathf.Max(0f, minimumPauseSeconds);
        maximumPauseSeconds = Mathf.Max(minimumPauseSeconds, maximumPauseSeconds);
        maximumSocialNeedValue = Mathf.Clamp(maximumSocialNeedValue, 0f, 100f);
    }
}