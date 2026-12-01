using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Takes control of a hobby pilot when its aircraft is ready to depart.
/// The pilot returns to the aircraft, walks a complete circuit around it,
/// then walks to the boarding position and despawns through the callback.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(PedestrianMovementController))]
public class PilotDepartureController : MonoBehaviour
{
    [Header("Walk-Around")]
    [Min(0.1f)]
    [SerializeField] private float aircraftClearance = 1.25f;
    [Min(0.1f)]
    [SerializeField] private float retryInterval = 2f;

    [Header("Runtime")]
    [SerializeField] private bool isDeparting;
    [SerializeField] private string currentStatus = "Available";
    [SerializeField] private int currentWaypoint;
    [SerializeField] private int totalWaypoints;

    private readonly List<Vector3> route = new List<Vector3>();
    private PedestrianMovementController movement;
    private Transform aircraft;
    private Action boardedCallback;
    private double nextRetryTime;
    private GameTimeManager gameTimeManager;
    private long retryEventId;
    private PedestrianAccessProfile accessProfile;
    private AirportSecurityManager airportSecurityManager;
    private Coroutine securityScreeningRoutine;
    private InteractionProvider securityProvider;
    private InteractionDefinition securityDefinition;
    private InteractionQueue securityQueue;
    private bool securityReservationHeld;
    private bool securityPathFailed;
    private double nextSecurityQueueRefresh;
    private const float SecurityRetryInterval = 5f;

    public bool IsDeparting => isDeparting;
    public string CurrentStatus => currentStatus;
    public int DebugCurrentWaypoint => currentWaypoint;
    public int DebugTotalWaypoints => totalWaypoints;
    public string DebugAircraftName => aircraft != null ? aircraft.name : "None";
    public bool DebugSecurityScreening => securityScreeningRoutine != null;
    public bool DebugRetryScheduled => retryEventId != 0;

    private void Awake()
    {
        movement = GetComponent<PedestrianMovementController>();
        gameTimeManager = GameTimeManager.Instance;
        accessProfile = GetComponent<PedestrianAccessProfile>();
        airportSecurityManager = FindAnyObjectByType<AirportSecurityManager>();
    }

    private void OnEnable()
    {
        if (movement == null)
            movement = GetComponent<PedestrianMovementController>();
        if (gameTimeManager == null)
            gameTimeManager = GameTimeManager.Instance;

        if (movement != null)
        {
            movement.Arrived += HandleMovementArrived;
            movement.PathFailed += HandlePathFailed;
        }
        if (accessProfile == null)
            accessProfile = GetComponent<PedestrianAccessProfile>();
        if (airportSecurityManager == null)
            airportSecurityManager = FindAnyObjectByType<AirportSecurityManager>();

        if (isDeparting && currentWaypoint < route.Count &&
            movement != null && !movement.IsMoving)
            ScheduleRetry();
    }

    private void OnDisable()
    {
        if (movement != null)
        {
            movement.Arrived -= HandleMovementArrived;
            movement.PathFailed -= HandlePathFailed;
        }

        if (securityScreeningRoutine != null)
        {
            StopCoroutine(securityScreeningRoutine);
            securityScreeningRoutine = null;
        }
        ReleaseSecurityReservation();
        CancelRetryEvent();
    }

    private void Update()
    {
        if (!isDeparting || movement == null || movement.IsMoving ||
            currentWaypoint >= route.Count)
            return;

        if (gameTimeManager == null)
            gameTimeManager = GameTimeManager.Instance;

        // Keep a polling fallback only if the central scheduler is unavailable.
        if ((gameTimeManager == null || gameTimeManager.EventScheduler == null) &&
            GameTimeManager.SimulationTime >= nextRetryTime)
            MoveToCurrentWaypoint();
    }

    public bool BeginDeparture(
        Transform aircraftTransform,
        Vector3 boardingLocalOffset,
        Action onBoarded)
    {
        if (isDeparting || aircraftTransform == null || movement == null)
            return false;

        aircraft = aircraftTransform;
        boardedCallback = onBoarded;
        isDeparting = true;
        currentStatus = "Returning to aircraft";

        // End any current interaction, queue, conversation or idle wandering.
        // Their OnDisable handlers release reservations and stop their routes.
        DisablePilotActivityControllers();
        movement.Stop();

        if (!BuildWalkAroundRoute(boardingLocalOffset))
        {
            currentStatus = "Could not create aircraft walk-around route";
            return false;
        }

        currentWaypoint = 0;
        totalWaypoints = route.Count;
        nextRetryTime = GameTimeManager.SimulationTime;

        if (airportSecurityManager == null)
            airportSecurityManager = FindAnyObjectByType<AirportSecurityManager>();
        if (accessProfile == null)
            accessProfile = GetComponent<PedestrianAccessProfile>();

        bool screeningRequired = airportSecurityManager != null &&
            airportSecurityManager.GetAirportSecurity() == 1;
        if (screeningRequired)
        {
            if (accessProfile == null)
                accessProfile = gameObject.AddComponent<PedestrianAccessProfile>();

            if (!accessProfile.IsSecurityScreened)
            {
                currentStatus = "Waiting for body security";
                securityScreeningRoutine = StartCoroutine(ScreenBeforeDeparture());
                return true;
            }

            accessProfile.SetCriticalAreaAccess(true);
        }
        else if (accessProfile != null)
        {
            accessProfile.SetSecurityScreened(true);
            accessProfile.SetCriticalAreaAccess(true);
            accessProfile.SetUnsecureAreaAccess(true);
        }

        MoveToCurrentWaypoint();
        return true;
    }

    private void DisablePilotActivityControllers()
    {
        PilotGroupConversationController group =
            GetComponent<PilotGroupConversationController>();
        if (group != null)
            group.enabled = false;

        PilotSocialSeatingController seating =
            GetComponent<PilotSocialSeatingController>();
        if (seating != null)
        {
            seating.PrepareForDeparture();
            seating.enabled = false;
        }

        PilotSocialInteractionController social =
            GetComponent<PilotSocialInteractionController>();
        if (social != null)
            social.enabled = false;

        PilotInteractionController interactions =
            GetComponent<PilotInteractionController>();
        if (interactions != null)
            interactions.enabled = false;

        PilotWanderingController wandering =
            GetComponent<PilotWanderingController>();
        if (wandering != null)
            wandering.enabled = false;
    }

    private IEnumerator ScreenBeforeDeparture()
    {
        while (isDeparting && accessProfile != null &&
               !accessProfile.IsSecurityScreened)
        {
            if (!PassengerJourneyController.TryFindNearestStation(
                    PassengerJourneyStationRole.BodySecurity,
                    transform.position,
                    out InteractionProvider provider,
                    out PlacedBuilding building))
            {
                currentStatus = "Waiting for an available body security station";
                yield return WaitForSecurityRetry();
                continue;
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
                currentStatus = "Waiting for an available body security interaction";
                yield return WaitForSecurityRetry();
                continue;
            }

            securityProvider = provider;
            securityDefinition = definition;
            securityQueue = provider.Queue != null && provider.Queue.QueueEnabled
                ? provider.Queue
                : null;

            if (securityQueue != null)
            {
                float travelTime = movement.EstimateDirectTravelTime(
                    provider.InteractionPosition);
                if (!securityQueue.TryJoin(this, definition, travelTime))
                {
                    ReleaseSecurityReservation();
                    currentStatus = "Waiting for body security queue capacity";
                    yield return WaitForSecurityRetry();
                    continue;
                }
            }
            else
            {
                if (!provider.TryReserve(this, definition))
                {
                    ReleaseSecurityReservation();
                    currentStatus = "Waiting for body security reservation";
                    yield return WaitForSecurityRetry();
                    continue;
                }
                securityReservationHeld = true;
            }

            bool routeFailed = false;
            if (securityQueue != null)
            {
                nextSecurityQueueRefresh = 0d;
                while (isDeparting && !securityQueue.IsActive(this))
                {
                    if (GameTimeManager.SimulationTime >= nextSecurityQueueRefresh)
                    {
                        nextSecurityQueueRefresh = GameTimeManager.SimulationTime + 0.5d;
                        Vector3 queuePosition = securityQueue.GetQueuePosition(this);
                        if (!movement.IsMoving && !movement.IsPathPending &&
                            Vector3.Distance(transform.position, queuePosition) > 0.15f)
                        {
                            securityPathFailed = false;
                            if (!movement.MoveToQueued(
                                    queuePosition,
                                    PedestrianPathfinder.PathRequestPriority.Mandatory))
                            {
                                routeFailed = true;
                                break;
                            }
                        }
                    }

                    if (securityPathFailed)
                    {
                        routeFailed = true;
                        break;
                    }
                    yield return null;
                }

                if (!isDeparting)
                    yield break;
            }

            if (!routeFailed)
            {
                securityPathFailed = false;
                if (!movement.MoveToQueued(
                        provider,
                        PedestrianPathfinder.PathRequestPriority.Mandatory,
                        true))
                    routeFailed = true;
                else
                {
                    currentStatus = "Walking to body security";
                    while (movement.IsMoving || movement.IsPathPending)
                    {
                        if (securityPathFailed || !isDeparting)
                        {
                            routeFailed = true;
                            break;
                        }
                        yield return null;
                    }

                    if (!routeFailed && !movement.HasArrived)
                        routeFailed = true;
                }
            }

            if (!routeFailed && isDeparting && provider != null &&
                provider.isActiveAndEnabled && provider.CanOffer(definition))
            {
                movement.AlignToAnimationPoint(provider);
                currentStatus = "Performing body security";
                float elapsed = 0f;
                while (elapsed < definition.DurationSeconds)
                {
                    if (!provider.isActiveAndEnabled || !provider.CanOffer(definition))
                    {
                        routeFailed = true;
                        break;
                    }
                    elapsed += GameTimeManager.SimulationDeltaTime;
                    yield return null;
                }

                if (!routeFailed)
                {
                    accessProfile.SetSecurityScreened(true);
                    accessProfile.SetCriticalAreaAccess(false);
                    bool hasAnimationExitPoint = provider.HasAnimationExitPoint;
                    accessProfile.SetScreeningExitTransit(hasAnimationExitPoint);

                    if (hasAnimationExitPoint)
                    {
                        securityPathFailed = false;
                        if (!movement.MoveToAllowingOccupiedEndpointsQueued(
                                provider.AnimationExitPosition,
                                null,
                                null,
                                PedestrianPathfinder.PathRequestPriority.Mandatory))
                            routeFailed = true;
                        else
                        {
                            currentStatus = "Leaving body security";
                            while (movement.IsMoving || movement.IsPathPending)
                            {
                                if (securityPathFailed || !isDeparting)
                                {
                                    routeFailed = true;
                                    break;
                                }
                                yield return null;
                            }

                            if (!routeFailed && !movement.HasArrived)
                                routeFailed = true;
                        }
                    }

                    accessProfile.SetScreeningExitTransit(false);
                    if (!routeFailed)
                    {
                        // When an exit point exists, stay there. Returning to the
                        // interaction point can put the pilot back in the Unsecure
                        // area and make the aircraft route inaccessible.
                        if (!hasAnimationExitPoint)
                            movement.AlignToInteractionPoint(provider);

                        accessProfile.SetCriticalAreaAccess(true);
                        ReleaseSecurityReservation();
                        securityScreeningRoutine = null;
                        currentStatus = "Screened - returning to aircraft";
                        MoveToCurrentWaypoint();
                        yield break;
                    }
                }
            }

            accessProfile.ResetSecurityClearance();
            ReleaseSecurityReservation();
            if (isDeparting)
            {
                currentStatus = "Body security route failed - retrying";
                yield return WaitForSecurityRetry();
            }
        }

        securityScreeningRoutine = null;
    }

    private IEnumerator WaitForSecurityRetry()
    {
        double retryAt = GameTimeManager.SimulationTime + SecurityRetryInterval;
        while (isDeparting && GameTimeManager.SimulationTime < retryAt)
            yield return null;
    }

    private void HandlePathFailed()
    {
        if (securityScreeningRoutine != null)
        {
            securityPathFailed = true;
            return;
        }

        if (isDeparting)
            ScheduleRetry();
    }

    private void ReleaseSecurityReservation()
    {
        if (securityQueue != null)
            securityQueue.Leave(this);
        else if (securityReservationHeld &&
                 securityProvider != null &&
                 securityDefinition != null)
            securityProvider.ReleaseReservation(this, securityDefinition);

        securityReservationHeld = false;
        securityQueue = null;
        securityProvider = null;
        securityDefinition = null;
    }

    private bool BuildWalkAroundRoute(Vector3 boardingLocalOffset)
    {
        route.Clear();

        BoxCollider aircraftCollider =
            aircraft.GetComponentInChildren<BoxCollider>(true);

        Bounds bounds = aircraftCollider != null
            ? aircraftCollider.bounds
            : new Bounds(aircraft.position, new Vector3(2f, 1f, 4f));

        float halfWidth = bounds.extents.x + aircraftClearance;
        float halfDepth = bounds.extents.z + aircraftClearance;
        float y = transform.position.y;

        Vector3 center = bounds.center;
        center.y = y;

        // Eight perimeter points keep each leg short and make the walk-around
        // visibly follow the aircraft's outline rather than cutting across it.
        Vector3[] perimeter =
        {
            center + new Vector3(0f, 0f, halfDepth),
            center + new Vector3(halfWidth, 0f, halfDepth),
            center + new Vector3(halfWidth, 0f, 0f),
            center + new Vector3(halfWidth, 0f, -halfDepth),
            center + new Vector3(0f, 0f, -halfDepth),
            center + new Vector3(-halfWidth, 0f, -halfDepth),
            center + new Vector3(-halfWidth, 0f, 0f),
            center + new Vector3(-halfWidth, 0f, halfDepth)
        };

        Vector3 boardingPosition = aircraft.TransformPoint(boardingLocalOffset);
        boardingPosition.y = y;

        int startIndex = FindNearestPerimeterPoint(perimeter, transform.position);
        int boardingIndex = FindNearestPerimeterPoint(perimeter, boardingPosition);

        // Approach the nearest side, complete one full clockwise circuit,
        // then continue to the side nearest the boarding position.
        for (int i = 0; i <= perimeter.Length; i++)
            route.Add(perimeter[(startIndex + i) % perimeter.Length]);

        if (boardingIndex != startIndex)
        {
            int index = (startIndex + 1) % perimeter.Length;

            while (true)
            {
                route.Add(perimeter[index]);

                if (index == boardingIndex)
                    break;

                index = (index + 1) % perimeter.Length;
            }
        }

        route.Add(boardingPosition);
        return route.Count > 0;
    }

    private int FindNearestPerimeterPoint(Vector3[] points, Vector3 position)
    {
        int bestIndex = 0;
        float bestDistance = float.PositiveInfinity;

        for (int i = 0; i < points.Length; i++)
        {
            float distance = Vector3.Distance(position, points[i]);
            if (distance >= bestDistance)
                continue;

            bestDistance = distance;
            bestIndex = i;
        }

        return bestIndex;
    }

    private void MoveToCurrentWaypoint()
    {
        if (currentWaypoint >= route.Count)
        {
            CompleteBoarding();
            return;
        }

        CancelRetryEvent();
        nextRetryTime = GameTimeManager.SimulationTime + retryInterval;

        if (!movement.MoveTo(route[currentWaypoint]))
        {
            currentStatus = $"Waiting for a path to walk-around point {currentWaypoint + 1}";
            ScheduleRetry();
            return;
        }

        currentStatus = currentWaypoint == route.Count - 1
            ? "Walking to aircraft boarding position"
            : $"Walk-around {currentWaypoint + 1}/{route.Count - 1}";
    }

    private void HandleMovementArrived()
    {
        if (!isDeparting || securityScreeningRoutine != null)
            return;

        CancelRetryEvent();
        currentWaypoint++;

        if (currentWaypoint >= route.Count)
        {
            CompleteBoarding();
            return;
        }

        nextRetryTime = GameTimeManager.SimulationTime;
        MoveToCurrentWaypoint();
    }

    private void ScheduleRetry()
    {
        if (!isActiveAndEnabled || !isDeparting ||
            currentWaypoint >= route.Count || movement == null ||
            movement.IsMoving || retryEventId != 0)
            return;

        if (gameTimeManager == null)
            gameTimeManager = GameTimeManager.Instance;

        if (gameTimeManager == null || gameTimeManager.EventScheduler == null)
            return;

        retryEventId = gameTimeManager.EventScheduler.ScheduleAfter(
            Mathf.Max(0.1f, retryInterval),
            HandleScheduledRetry);
    }

    private void HandleScheduledRetry()
    {
        retryEventId = 0;

        if (!isActiveAndEnabled || !isDeparting ||
            movement == null || movement.IsMoving)
            return;

        MoveToCurrentWaypoint();
    }

    private void CancelRetryEvent()
    {
        if (retryEventId != 0 &&
            gameTimeManager != null && gameTimeManager.EventScheduler != null)
            gameTimeManager.EventScheduler.Cancel(retryEventId);

        retryEventId = 0;
    }

    private void CompleteBoarding()
    {
        if (!isDeparting)
            return;

        CancelRetryEvent();
        isDeparting = false;
        currentStatus = "Boarded";
        movement.Stop();

        Action callback = boardedCallback;
        boardedCallback = null;
        callback?.Invoke();
    }

    private void OnValidate()
    {
        aircraftClearance = Mathf.Max(0.1f, aircraftClearance);
        retryInterval = Mathf.Max(0.1f, retryInterval);
    }
}