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

    private AirlinePassengerAgent passenger;
    private PedestrianMovementController movement;
    private InteractionController interactions;
    private PedestrianPathfinder pathfinder;
    private GridManager gridManager;
    private GridSurface gridSurface;
    private GridSurface subscribedFoundationSurface;
    private FoundationCache foundationCache;
    private RoomPurposeController roomPurposeController;
    private PedestrianAccessProfile accessProfile;

    private bool waitingStateActive;
    private bool ownsCurrentMovement;
    private Vector2Int waitingCentreCell;
    private Vector3 wanderingDestination;
    private double nextWanderTime;

    public string CurrentStatus => currentStatus;

    private void Awake()
    {
        CacheComponents();
        ResolveWorldReferences();
    }

    private void OnEnable()
    {
        CacheComponents();
        ResolveWorldReferences();
        if (movement != null)
        {
            movement.Arrived += HandleMovementArrived;
            movement.PathFailed += HandlePathFailed;
        }
        waitingStateActive = false;
        currentStatus = "Idle";
    }

    private void OnDisable()
    {
        if (movement != null)
        {
            movement.Arrived -= HandleMovementArrived;
            movement.PathFailed -= HandlePathFailed;
            StopOwnWanderMovement();
        }

        if (subscribedFoundationSurface != null)
            subscribedFoundationSurface.FoundationSurfaceChanged -= HandleFoundationSurfaceChanged;

        subscribedFoundationSurface = null;
        waitingStateActive = false;
        currentStatus = "Disabled";
    }

    private void Update()
    {
        if (passenger == null || movement == null)
            return;

        if (passenger.State != AirlinePassengerAgent.JourneyState.WaitingForBoarding)
        {
            if (waitingStateActive)
                StopWaitingWander();
            return;
        }

        if (!waitingStateActive)
            BeginWaitingWander();

        if (!CanWanderNow() || GameTimeManager.SimulationTime < nextWanderTime)
            return;

        TryStartWander();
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
            !movement.IsMoving &&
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
        StopOwnWanderMovement();
        waitingStateActive = false;
        currentStatus = "Journey activity has priority";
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

        // Schedule the next attempt before searching so a failed candidate
        // search cannot run every frame.
        nextWanderTime = GameTimeManager.SimulationTime +
            Random.Range(minimumIdleIntervalSeconds, maximumIdleIntervalSeconds);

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

            if (!movement.TryMoveTo(destination))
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
        if (!ownsCurrentMovement)
            return;

        ownsCurrentMovement = false;
        currentStatus = "Paused while waiting for boarding";
    }

    private void HandlePathFailed()
    {
        if (!ownsCurrentMovement)
            return;

        ownsCurrentMovement = false;
        currentStatus = "Wander path failed";
    }

    private void StopOwnWanderMovement()
    {
        if (!ownsCurrentMovement)
            return;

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