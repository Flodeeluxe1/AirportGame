using System.Text;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class PassengerDebugInspector : MonoBehaviour
{
    [Header("Refresh")]
    [Tooltip("Refreshes the Inspector snapshot in unscaled real time; does not affect simulation.")]
    [Min(0.1f)] [SerializeField] private float refreshInterval = 0.5f;

    [Header("Passenger Overview")]
    [SerializeField] private string passengerType = "Unknown";
    [SerializeField] private string currentState = "Waiting for initialization";
    [SerializeField] private string lastObservedChange = "No state change observed yet";
    [SerializeField] private string nextIntendedAction = "Awaiting initialization";
    [SerializeField] private string waitingReason = "Not initialized";

    [Header("Transport and Journey")]
    [SerializeField] private string transportStatus = "Not assigned";
    [SerializeField] private string journeyStatus = "No journey assigned";

    [Header("Hobby Pilot Departure")]
    [SerializeField] private string pilotDepartureStatus = "No hobby pilot departure controller";
    [SerializeField] private string pilotAircraftAndRoute = "No aircraft assigned";

    [Header("Movement")]
    [SerializeField] private string movementStatus = "Movement component unavailable";
    [SerializeField] private string movementDestination = "None";
    [SerializeField] private string pathStatus = "No route requested";
    [SerializeField] private string distanceToDestination = "Unknown";
    [SerializeField] private string nextWaypointPosition = "No active waypoint";
    [SerializeField] private string distanceToNextWaypoint = "Unknown";
    [SerializeField] private string simulationSpeedStatus = "Game time manager unavailable";

    [Header("Interactions")]
    [SerializeField] private string interactionStatus = "No active interaction";
    [SerializeField] private string interactionDecision = "No decision available";

    [Header("Post-Interaction Position")]
    [SerializeField] private string lastCompletedInteraction = "No completed interaction recorded";
    [SerializeField] private string lastCompletionPosition = "Unknown";
    [SerializeField] private string distanceFromLastCompletion = "Unknown";

    [Header("Wandering")]
    [SerializeField] private string wanderingControllerStatus = "No wandering controller detected";
    [SerializeField] private string wanderingDecision = "No wandering decision available";

    [Header("Security")]
    [SerializeField] private string securityStatus = "No access profile";
    [SerializeField] private string accessStatus = "Area access not evaluated";

    [Header("Needs")]
    [SerializeField] private string mostUrgentNeed = "Needs unavailable";
    [SerializeField] private string needsOverview = "Needs unavailable";

    private AirlinePassengerAgent airlinePassenger;
    private SightseeingPassengerAgent sightseeingPassenger;
    private PilotDepartureController pilotDeparture;
    private PilotInteractionController pilotInteractions;
    private PilotWanderingController pilotWandering;
    private PassengerIdentity identity;
    private PassengerJourneyController journey;
    private PedestrianMovementController movement;
    private InteractionController interactions;
    private AirlinePassengerWanderingController airlineWandering;
    private PedestrianAccessProfile accessProfile;
    private UtilityNeeds needs;
    private float nextRefreshTime;
    private string previousObservedState;

    private static readonly UtilityNeeds.NeedType[] NeedTypes =
    {
        UtilityNeeds.NeedType.Thirst, UtilityNeeds.NeedType.Hunger,
        UtilityNeeds.NeedType.Bladder, UtilityNeeds.NeedType.Energy,
        UtilityNeeds.NeedType.Social, UtilityNeeds.NeedType.Entertainment,
        UtilityNeeds.NeedType.Comfort, UtilityNeeds.NeedType.Boredom,
        UtilityNeeds.NeedType.DepartureUrgency, UtilityNeeds.NeedType.Hygiene
    };

    private void Awake() { CacheComponents(); RefreshSnapshot(); }
    private void OnEnable() { CacheComponents(); nextRefreshTime = 0f; }

    private void Update()
    {
        if (Time.unscaledTime < nextRefreshTime) return;
        nextRefreshTime = Time.unscaledTime + Mathf.Max(0.1f, refreshInterval);
        RefreshSnapshot();
    }

    private void CacheComponents()
    {
        if (airlinePassenger == null) airlinePassenger = GetComponent<AirlinePassengerAgent>();
        if (sightseeingPassenger == null) sightseeingPassenger = GetComponent<SightseeingPassengerAgent>();
        if (pilotDeparture == null) pilotDeparture = GetComponent<PilotDepartureController>();
        if (pilotInteractions == null) pilotInteractions = GetComponent<PilotInteractionController>();
        if (pilotWandering == null) pilotWandering = GetComponent<PilotWanderingController>();
        if (identity == null) identity = GetComponent<PassengerIdentity>();
        if (journey == null) journey = GetComponent<PassengerJourneyController>();
        if (movement == null) movement = GetComponent<PedestrianMovementController>();
        if (interactions == null) interactions = GetComponent<InteractionController>();
        if (airlineWandering == null) airlineWandering = GetComponent<AirlinePassengerWanderingController>();
        if (accessProfile == null) accessProfile = GetComponent<PedestrianAccessProfile>();
        if (needs == null) needs = GetComponent<UtilityNeeds>();
    }

    private void RefreshSnapshot()
    {
        CacheComponents();
        UpdatePassengerState();
        UpdateJourneyAndTransport();
        UpdateMovement();
        UpdateInteractions();
        UpdatePostInteractionPosition();
        UpdateWandering();
        UpdateSecurity();
        UpdateNeeds();
        UpdateNextAction();
    }

    private void UpdatePassengerState()
    {
        string state;
        if (airlinePassenger != null)
        {
            passengerType = "Airline Passenger";
            state = airlinePassenger.State.ToString();
            if (!string.IsNullOrEmpty(airlinePassenger.FlightOperationId))
                transportStatus = "Flight operation: " + airlinePassenger.FlightOperationId;
        }
        else if (sightseeingPassenger != null)
        {
            passengerType = "Sightseeing Passenger";
            state = sightseeingPassenger.State.ToString();
        }
        else if (pilotDeparture != null)
        {
            passengerType = "Hobby Aircraft Pilot";
            state = pilotDeparture.IsDeparting
                ? "Departing - " + pilotDeparture.CurrentStatus
                : "Visiting / Available - " + pilotDeparture.CurrentStatus;
        }
        else { passengerType = "Pedestrian / Other"; state = "No passenger agent attached"; }

        if (state != previousObservedState)
        {
            lastObservedChange = previousObservedState == null
                ? "Initial observed state: " + state
                : previousObservedState + " -> " + state;
            previousObservedState = state;
        }
        currentState = state;
    }

    private void UpdateJourneyAndTransport()
    {
        if (pilotDeparture != null)
        {
            transportStatus = "Aircraft: " + pilotDeparture.DebugAircraftName;
            pilotDepartureStatus = pilotDeparture.CurrentStatus +
                " / Departing: " + pilotDeparture.IsDeparting +
                " / Security screening: " + pilotDeparture.DebugSecurityScreening +
                " / Retry scheduled: " + pilotDeparture.DebugRetryScheduled;
            pilotAircraftAndRoute = "Aircraft: " + pilotDeparture.DebugAircraftName +
                " / Waypoint: " + pilotDeparture.DebugCurrentWaypoint + "/" +
                pilotDeparture.DebugTotalWaypoints;
            journeyStatus = "Hobby pilot return-to-aircraft route";
            return;
        }

        pilotDepartureStatus = "No hobby pilot departure controller";
        pilotAircraftAndRoute = "No aircraft assigned";

        transportStatus = identity != null
            ? "Arrival transport: " + identity.ArrivalTransportMode
            : "PassengerIdentity missing";
        if (journey == null)
        {
            journeyStatus = airlinePassenger != null ? "Journey controller missing" : "No scheduled-flight journey";
            return;
        }
        journeyStatus = journey.Direction + " / " + journey.CurrentStage +
            " / Destination: " + journey.CurrentTransportDestination +
            " / Luggage: " + (journey.HasLuggage ? "Yes" : "No");
    }

    private void UpdateMovement()
    {
        if (movement == null)
        {
            movementStatus = "PedestrianMovementController missing";
            movementDestination = "None";
            pathStatus = "Cannot request a pedestrian route";
            distanceToDestination = "Unknown";
            nextWaypointPosition = "No active waypoint";
            distanceToNextWaypoint = "Unknown";
            simulationSpeedStatus = GetSimulationSpeedStatus();
            return;
        }
        movementStatus = movement.MovementStatus + " / Moving: " + movement.IsMoving +
            " / Speed: " + movement.CurrentSpeed.ToString("F2") +
            " / Waypoints: " + movement.CurrentWaypointIndex + "/" + movement.WaypointCount;
        bool hasActiveDestination = movement.HasPath || movement.IsMoving || movement.IsPathPending;
        movementDestination = hasActiveDestination
            ? FormatPosition(movement.Destination) : "No active destination";
        distanceToDestination = hasActiveDestination
            ? Vector3.Distance(transform.position, movement.Destination).ToString("F2") + " m"
            : "No active destination";

        if (movement.HasPath && movement.CurrentWaypointIndex >= 0 &&
            movement.CurrentWaypointIndex < movement.MovementPath.Count)
        {
            Vector3 waypoint = movement.MovementPath[movement.CurrentWaypointIndex];
            nextWaypointPosition = FormatPosition(waypoint);
            distanceToNextWaypoint = Vector3.Distance(transform.position, waypoint).ToString("F2") + " m";
        }
        else
        {
            nextWaypointPosition = "No active waypoint";
            distanceToNextWaypoint = "Unknown";
        }

        simulationSpeedStatus = GetSimulationSpeedStatus();
        if (movement.IsPathPending) pathStatus = "Queued for shared A* processing";
        else if (movement.IsMoving) pathStatus = "Following calculated route";
        else if (movement.HasArrived) pathStatus = "Destination reached";
        else if (movement.MovementStatus == "No path found") pathStatus = "Route failed; inspect retry and PathFailed handling";
        else pathStatus = "No route currently active";
    }

    private void UpdateInteractions()
    {
        if (interactions == null && pilotInteractions != null)
        {
            interactionStatus = "Activity: " + pilotInteractions.DebugActivity +
                " / Source: " + pilotInteractions.DebugActivitySource +
                " / Status: " + pilotInteractions.DebugActivityStatus +
                " / Current: " + pilotInteractions.CurrentInteractionName;
            interactionDecision = pilotInteractions.DebugDecisionStatus;
            return;
        }

        if (interactions == null)
        {
            interactionStatus = "InteractionController missing";
            interactionDecision = "No interaction decisions available";
            return;
        }
        interactionStatus = "Activity: " + interactions.DebugActivity +
            " / Source: " + interactions.DebugActivitySource +
            " / Status: " + interactions.DebugActivityStatus +
            " / Current: " + (string.IsNullOrEmpty(interactions.CurrentInteractionName) ? "None" : interactions.CurrentInteractionName) +
            " / Active: " + interactions.HasActiveInteraction +
            " / External control: " + interactions.IsExternallyControlled;
        interactionDecision = interactions.DebugDecisionStatus;
    }

    private void UpdatePostInteractionPosition()
    {
        if (interactions == null || !interactions.HasLastCompletedInteraction)
        {
            lastCompletedInteraction = "No completed interaction recorded";
            lastCompletionPosition = "Unknown";
            distanceFromLastCompletion = "Unknown";
            return;
        }

        lastCompletedInteraction = interactions.LastCompletedProviderName +
            " / " + interactions.LastCompletedInteractionName +
            " / " + Mathf.Max(0f, (float)(GameTimeManager.SimulationTime -
                interactions.LastCompletedSimulationTime)).ToString("F1") + " in-game seconds ago";

        Vector3 recordedPosition = interactions.LastCompletedPosition;
        lastCompletionPosition = FormatPosition(recordedPosition);

        Vector3 offset = transform.position - recordedPosition;
        offset.y = 0f;
        float distance = offset.magnitude;
        distanceFromLastCompletion = distance.ToString("F2") + " m" +
            (distance <= 0.75f ? " / STILL NEAR COMPLETION POSITION" : " / moved away");
    }

    private void UpdateWandering()
    {
        if (pilotWandering != null)
        {
            wanderingControllerStatus = "PilotWanderingController / Enabled: " +
                pilotWandering.isActiveAndEnabled + " / Status: " +
                pilotWandering.CurrentStatus;
            wanderingDecision = pilotDeparture != null && pilotDeparture.IsDeparting
                ? "Disabled while pilot is returning to aircraft"
                : "Hobby pilot wandering and foundation-entry controller";
            return;
        }

        if (airlineWandering != null)
        {
            wanderingControllerStatus = "AirlinePassengerWanderingController / Enabled: " +
                airlineWandering.isActiveAndEnabled + " / Status: " + airlineWandering.CurrentStatus +
                " / Next decision in: " + airlineWandering.DebugSecondsUntilDecision.ToString("F1") + " s";
            wanderingDecision = airlineWandering.DebugDecision;
            return;
        }

        if (sightseeingPassenger != null)
        {
            wanderingControllerStatus = "SightseeingPassengerAgent internal wandering / State: " +
                sightseeingPassenger.State + " / Next decision in: " +
                sightseeingPassenger.DebugSecondsUntilWanderDecision.ToString("F1") + " s";
            wanderingDecision = sightseeingPassenger.DebugWanderDecision;
            return;
        }

        wanderingControllerStatus = "No AirlinePassengerWanderingController or sightseeing wandering logic detected";
        wanderingDecision = airlinePassenger != null
            ? "Airline passenger has no attached wandering controller"
            : "This pedestrian has no supported wandering controller";
    }

    private void UpdateSecurity()
    {
        if (accessProfile == null)
        {
            securityStatus = "PedestrianAccessProfile missing";
            accessStatus = "No security permissions available";
            return;
        }
        securityStatus = "Screened: " + accessProfile.IsSecurityScreened +
            " / Critical: " + accessProfile.CanAccessCriticalArea +
            " / Unsecure: " + accessProfile.CanAccessUnsecureArea +
            " / Exit transit: " + accessProfile.CanCompleteScreeningExit;
        if (!accessProfile.IsSecurityScreened) accessStatus = "Secure and Critical areas denied until body screening";
        else if (accessProfile.CanAccessUnsecureArea) accessStatus = "Unsecure access explicitly permitted";
        else accessStatus = "Unsecure access denied; crossing into public area clears screening";
    }

    private void UpdateNeeds()
    {
        if (needs == null)
        {
            mostUrgentNeed = "UtilityNeeds missing";
            needsOverview = "No need values available";
            return;
        }
        UtilityNeeds.NeedType highestNeed = NeedTypes[0];
        float highestUrgency = -1f;
        for (int i = 0; i < NeedTypes.Length; i++)
        {
            float urgency = needs.GetUrgency(NeedTypes[i]);
            if (urgency > highestUrgency) { highestUrgency = urgency; highestNeed = NeedTypes[i]; }
        }
        mostUrgentNeed = highestUrgency <= 0.01f ? "No considered need is currently urgent" :
            highestNeed + " / urgency " + highestUrgency.ToString("F0") +
            " / satisfaction " + needs.GetValue(highestNeed).ToString("F0");
        needsOverview = "Thirst " + needs.GetValue(UtilityNeeds.NeedType.Thirst).ToString("F0") +
            " | Hunger " + needs.GetValue(UtilityNeeds.NeedType.Hunger).ToString("F0") +
            " | Bladder " + needs.GetValue(UtilityNeeds.NeedType.Bladder).ToString("F0") +
            " | Energy " + needs.GetValue(UtilityNeeds.NeedType.Energy).ToString("F0") +
            " | Social " + needs.GetValue(UtilityNeeds.NeedType.Social).ToString("F0") +
            " | Entertainment " + needs.GetValue(UtilityNeeds.NeedType.Entertainment).ToString("F0") +
            " | Comfort " + needs.GetValue(UtilityNeeds.NeedType.Comfort).ToString("F0") +
            " | Boredom " + needs.GetValue(UtilityNeeds.NeedType.Boredom).ToString("F0") +
            " | Departure " + needs.GetValue(UtilityNeeds.NeedType.DepartureUrgency).ToString("F0") +
            " | Hygiene " + needs.GetValue(UtilityNeeds.NeedType.Hygiene).ToString("F0");
    }

    private void UpdateNextAction()
    {
        if (movement != null && movement.IsPathPending)
        {
            nextIntendedAction = "Wait for shared pathfinding queue to calculate route";
            waitingReason = "Path request is pending in PedestrianPathfinder";
            return;
        }
        if (interactions != null && interactions.HasActiveInteraction)
        {
            nextIntendedAction = "Continue interaction or advance through its queue";
            waitingReason = interactions.DebugDecisionStatus;
            return;
        }
        if (movement != null && movement.IsMoving)
        {
            nextIntendedAction = "Continue moving to " + FormatPosition(movement.Destination);
            waitingReason = "Movement route is active";
            return;
        }
        if (airlinePassenger != null)
        {
            switch (airlinePassenger.State)
            {
                case AirlinePassengerAgent.JourneyState.Uninitialized:
                    if (journey != null && journey.Direction == PassengerJourneyController.JourneyDirection.Arrival &&
                        journey.CurrentStage == PassengerJourneyController.JourneyStage.AwaitingTransport)
                    {
                        nextIntendedAction = "Await coordinator transport assignment / dispatch";
                        waitingReason = "Arrival journey awaits transport; inspect car or bus dispatch and pickup registration";
                    }
                    else { nextIntendedAction = "Await passenger journey initialization"; waitingReason = "AirlinePassengerAgent remains Uninitialized"; }
                    return;
                case AirlinePassengerAgent.JourneyState.WaitingForBus:
                    nextIntendedAction = "Wait for assigned bus and board"; waitingReason = "At bus stop awaiting bus"; return;
                case AirlinePassengerAgent.JourneyState.AtCarPickup:
                    nextIntendedAction = "Wait for assigned car pickup"; waitingReason = "At pickup point awaiting vehicle boarding"; return;
                case AirlinePassengerAgent.JourneyState.WaitingForBoarding:
                    nextIntendedAction = "Wait for aircraft boarding call"; waitingReason = "Boarding not yet called"; return;
                case AirlinePassengerAgent.JourneyState.ProcessingDepartureJourney:
                    nextIntendedAction = "Find or perform next mandatory departure station"; waitingReason = "Inspect journey stage and station availability"; return;
                default:
                    nextIntendedAction = "Continue airline passenger journey"; waitingReason = "Current journey state controls next transition"; return;
            }
        }
        if (pilotDeparture != null)
        {
            nextIntendedAction = pilotDeparture.IsDeparting
                ? pilotDeparture.CurrentStatus
                : "Wait for hobby aircraft visit to finish or continue terminal activities";
            waitingReason = "Aircraft: " + pilotDeparture.DebugAircraftName +
                " / Waypoint: " + pilotDeparture.DebugCurrentWaypoint + "/" +
                pilotDeparture.DebugTotalWaypoints +
                " / Security screening: " + pilotDeparture.DebugSecurityScreening +
                " / Retry scheduled: " + pilotDeparture.DebugRetryScheduled;
            return;
        }
        if (sightseeingPassenger != null)
        {
            switch (sightseeingPassenger.State)
            {
                case SightseeingPassengerAgent.PassengerState.Initializing:
                    nextIntendedAction = "Await sightseeing manager initialization or check-in assignment"; waitingReason = "Still in Initializing state"; return;
                case SightseeingPassengerAgent.PassengerState.QueuedForCheckIn:
                    nextIntendedAction = "Proceed through check-in queue"; waitingReason = "Waiting for queue promotion"; return;
                case SightseeingPassengerAgent.PassengerState.SecurityScreening:
                    nextIntendedAction = "Find or perform body security search"; waitingReason = "Awaiting body-security provider or route"; return;
                case SightseeingPassengerAgent.PassengerState.WaitingInTerminal:
                    nextIntendedAction = "Choose seat, need interaction or wander destination"; waitingReason = "Waiting for next terminal activity decision"; return;
                default:
                    nextIntendedAction = "Continue sightseeing passenger journey"; waitingReason = "Current sightseeing state controls next transition"; return;
            }
        }
        nextIntendedAction = "No passenger agent detected";
        waitingReason = "No airline or sightseeing agent is attached";
    }

    [ContextMenu("Print Debug Info to Console")]
    private void PrintDebugInfoToConsole()
    {
        // Refresh immediately so the report reflects the selected passenger now,
        // rather than the last timed Inspector refresh.
        RefreshSnapshot();

        StringBuilder report = new StringBuilder(2048);
        report.AppendLine("========== PASSENGER DEBUG REPORT ==========");
        report.AppendLine("GameObject: " + gameObject.name);
        report.AppendLine("Instance ID: " + GetEntityId());
        report.AppendLine("Active: " + gameObject.activeInHierarchy +
            " / Component enabled: " + isActiveAndEnabled);
        report.AppendLine("World position: " + transform.position.ToString("F3"));
        report.AppendLine("Simulation time: " + GameTimeManager.SimulationTime.ToString("F2"));
        report.AppendLine();
        report.AppendLine("[Passenger Overview]");
        report.AppendLine("Type: " + passengerType);
        report.AppendLine("Current state: " + currentState);
        report.AppendLine("Last observed change: " + lastObservedChange);
        report.AppendLine("Next intended action: " + nextIntendedAction);
        report.AppendLine("Waiting reason: " + waitingReason);
        report.AppendLine();
        report.AppendLine("[Transport and Journey]");
        report.AppendLine("Transport: " + transportStatus);
        report.AppendLine("Journey: " + journeyStatus);
        report.AppendLine("[Hobby Pilot Departure]");
        report.AppendLine("Status: " + pilotDepartureStatus);
        report.AppendLine("Aircraft / Route: " + pilotAircraftAndRoute);
        report.AppendLine();
        report.AppendLine("[Movement]");
        report.AppendLine("Status: " + movementStatus);
        report.AppendLine("Destination: " + movementDestination);
        report.AppendLine("Path: " + pathStatus);
        report.AppendLine("Distance to destination: " + distanceToDestination);
        report.AppendLine("Next waypoint: " + nextWaypointPosition);
        report.AppendLine("Distance to next waypoint: " + distanceToNextWaypoint);
        report.AppendLine("Simulation speed: " + simulationSpeedStatus);
        report.AppendLine();
        report.AppendLine("[Interactions]");
        report.AppendLine("Status: " + interactionStatus);
        report.AppendLine("Decision: " + interactionDecision);
        report.AppendLine("Queue: " + (interactions != null ? interactions.DebugQueueStatus : "InteractionController missing"));
        report.AppendLine();
        report.AppendLine("[Post-Interaction Position]");
        report.AppendLine("Last completed interaction: " + lastCompletedInteraction);
        report.AppendLine("Completion position: " + lastCompletionPosition);
        report.AppendLine("Distance from completion: " + distanceFromLastCompletion);
        report.AppendLine();
        report.AppendLine("[Wandering]");
        report.AppendLine("Controller: " + wanderingControllerStatus);
        report.AppendLine("Decision: " + wanderingDecision);
        report.AppendLine();
        report.AppendLine("[Security]");
        report.AppendLine("Profile: " + securityStatus);
        report.AppendLine("Access: " + accessStatus);
        report.AppendLine();
        report.AppendLine("[Needs]");
        report.AppendLine("Most urgent: " + mostUrgentNeed);
        report.AppendLine("Overview: " + needsOverview);
        report.AppendLine("============================================");

        Debug.Log(report.ToString(), this);
    }

    private static string GetSimulationSpeedStatus()
    {
        int simulationMultiplier = GameTimeManager.Instance != null
            ? GameTimeManager.Instance.CurrentSpeedMultiplier
            : -1;
        string simulationSpeed = simulationMultiplier >= 0
            ? simulationMultiplier + "x"
            : "Unavailable";
        return "Unity timeScale: " + Time.timeScale.ToString("F1") +
            " / Simulation multiplier: " + simulationSpeed;
    }

    private static string FormatPosition(Vector3 p)
    {
        return "(" + p.x.ToString("F1") + ", " + p.y.ToString("F1") + ", " + p.z.ToString("F1") + ")";
    }
}