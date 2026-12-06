using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Tracks the mandatory stages of an airline passenger's airport journey.
/// Optional needs and interactions remain owned by the existing Utility AI.
/// </summary>
[DisallowMultipleComponent]
public sealed class PassengerJourneyController : MonoBehaviour
{
    public enum JourneyDirection
    {
        Arrival,
        Departure
    }

    public enum JourneyStage
    {
        Uninitialized,
        Aircraft,

        // Arrival stages.
        BaggageClaim,
        AwaitingTransport,
        TravellingToTransport,
        AtTransport,

        // Departure stages.
        CheckIn,
        BaggageDrop,
        BodySecurity,
        AwaitingBoarding,
        LuggageSecurity,
        DeparturesArea,
        BoardingGate,
        TravellingToBoardingGate,
        AtBoardingGate,

        Completed,
        BoardingDesk
    }

    public enum TransportDestination
    {
        None,
        BusStop,
        PickupCar,
        TrainStation,
        UndergroundStation,
        TaxiPickup
    }

    [SerializeField] private JourneyDirection direction;
    [SerializeField] private JourneyStage currentStage;
    [SerializeField] private TransportDestination transportDestination;
    [SerializeField] private bool hasLuggage;
    [SerializeField] private BaggageZone assignedBaggageClaimZone;

    public JourneyDirection Direction => direction;
    public JourneyStage CurrentStage => currentStage;
    public TransportDestination CurrentTransportDestination => transportDestination;
    public bool HasLuggage => hasLuggage;
    public BaggageZone AssignedBaggageClaimZone => assignedBaggageClaimZone;
    public string CheckInCompatibilityKey { get; private set; }

    /// <summary>
    /// Finds the nearest available provider for a passenger-journey service.
    /// New service points allow multiple independent services on one building;
    /// the buildable role remains supported for existing airport prefabs.
    /// </summary>
    public static bool TryFindNearestStation(
        PassengerJourneyStationRole role,
        Vector3 worldPosition,
        out InteractionProvider provider,
        out PlacedBuilding building)
    {
        return TryFindNearestStation(
            role, worldPosition, null, false,
            out provider, out building, out _);
    }

    public static bool TryFindNearestStation(
        PassengerJourneyStationRole role,
        Vector3 worldPosition,
        string requiredCompatibilityKey,
        bool requireCompatibleBaggageDrop,
        out InteractionProvider provider,
        out PlacedBuilding building,
        out string selectedCompatibilityKey)
    {
        return TryFindNearestStation(
            role,
            worldPosition,
            requiredCompatibilityKey,
            requireCompatibleBaggageDrop,
            null,
            out provider,
            out building,
            out selectedCompatibilityKey);
    }

    /// <summary>
    /// Finds the nearest available station, optionally restricting boarding
    /// desks to those assigned to the passenger's aircraft gate.
    /// </summary>
    public static bool TryFindNearestStation(
        PassengerJourneyStationRole role,
        Vector3 worldPosition,
        string requiredCompatibilityKey,
        bool requireCompatibleBaggageDrop,
        string requiredAircraftGateStableId,
        out InteractionProvider provider,
        out PlacedBuilding building,
        out string selectedCompatibilityKey)
    {
        provider = null;
        building = null;
        selectedCompatibilityKey = null;

        if (role == PassengerJourneyStationRole.None)
            return false;

        float nearestDistanceSquared = float.PositiveInfinity;
        IReadOnlyList<PlacedBuilding> buildings = PlacedBuilding.ActiveBuildings;

        for (int i = 0; i < buildings.Count; i++)
        {
            PlacedBuilding candidateBuilding = buildings[i];
            if (candidateBuilding == null)
                continue;

            if (role == PassengerJourneyStationRole.BoardingDesk &&
                !string.IsNullOrWhiteSpace(requiredAircraftGateStableId) &&
                !IsAssignedToAircraftGate(
                    candidateBuilding, requiredAircraftGateStableId))
            {
                continue;
            }

            IReadOnlyList<PassengerJourneyServicePoint> servicePoints =
                PassengerJourneyServicePoint.ActiveServicePoints;
            bool hasRoleServicePoint = false;

            for (int serviceIndex = 0; serviceIndex < servicePoints.Count; serviceIndex++)
            {
                PassengerJourneyServicePoint servicePoint = servicePoints[serviceIndex];
                if (servicePoint == null ||
                    servicePoint.GetComponentInParent<PlacedBuilding>() != candidateBuilding ||
                    servicePoint.Role != role)
                    continue;

                hasRoleServicePoint = true;
                InteractionProvider candidateProvider = servicePoint.Provider;
                if (candidateProvider == null ||
                    !candidateProvider.InteractionsEnabled ||
                    !IsCompatibilityMatch(servicePoint, requiredCompatibilityKey) ||
                    (requireCompatibleBaggageDrop &&
                     !HasCompatibleBaggageDrop(servicePoint)))
                    continue;

                if (!ProviderHasAvailableInteraction(candidateProvider))
                    continue;

                float distanceSquared =
                    (candidateProvider.InteractionPosition - worldPosition).sqrMagnitude;
                if (distanceSquared >= nearestDistanceSquared)
                    continue;

                nearestDistanceSquared = distanceSquared;
                provider = candidateProvider;
                building = candidateBuilding;
                selectedCompatibilityKey = servicePoint.CompatibilityKey;
            }

            // Legacy single-service buildings continue to use their root
            // BuildableDefinition and root InteractionProvider.
            if (hasRoleServicePoint ||
                candidateBuilding.Definition == null ||
                candidateBuilding.Definition.passengerJourneyStationRole != role ||
                !string.IsNullOrEmpty(requiredCompatibilityKey) ||
                requireCompatibleBaggageDrop)
                continue;

            InteractionProvider legacyProvider =
                candidateBuilding.GetComponent<InteractionProvider>();
            if (legacyProvider == null ||
                !legacyProvider.InteractionsEnabled ||
                !ProviderHasAvailableInteraction(legacyProvider))
                continue;

            float legacyDistanceSquared =
                (legacyProvider.InteractionPosition - worldPosition).sqrMagnitude;
            if (legacyDistanceSquared >= nearestDistanceSquared)
                continue;

            nearestDistanceSquared = legacyDistanceSquared;
            provider = legacyProvider;
            building = candidateBuilding;
            selectedCompatibilityKey = null;
        }

        return provider != null;
    }

    private static bool IsAssignedToAircraftGate(
        PlacedBuilding building,
        string gateStableId)
    {
        if (building == null || string.IsNullOrWhiteSpace(gateStableId))
            return false;

        IReadOnlyList<string> assignedGateIds =
            building.AssignedAircraftGateIds;
        if (assignedGateIds == null)
            return false;

        for (int i = 0; i < assignedGateIds.Count; i++)
        {
            if (string.Equals(
                assignedGateIds[i],
                gateStableId,
                System.StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private struct StationCandidate
    {
        public InteractionProvider Provider;
        public PlacedBuilding Building;
        public string CompatibilityKey;
        public float Score;
    }

    private static readonly List<StationCandidate> stationCandidates =
        new List<StationCandidate>(16);

    /// <summary>
    /// Selects a station using walking time, queue wait and interaction duration.
    /// Queue wait has extra weight, and every eligible station participates in
    /// the weighted choice so distant or lower-ranked desks are not excluded.
    /// </summary>
    public static bool TryFindBestStation(
        PassengerJourneyStationRole role,
        Vector3 worldPosition,
        PedestrianMovementController movement,
        out InteractionProvider provider,
        out PlacedBuilding building)
    {
        return TryFindBestStation(
            role, worldPosition, movement, null, false,
            out provider, out building, out _);
    }

    public static bool TryFindBestStation(
        PassengerJourneyStationRole role,
        Vector3 worldPosition,
        PedestrianMovementController movement,
        string requiredCompatibilityKey,
        bool requireCompatibleBaggageDrop,
        out InteractionProvider provider,
        out PlacedBuilding building,
        out string selectedCompatibilityKey)
    {
        return TryFindBestStation(
            role, worldPosition, movement,
            requiredCompatibilityKey, requireCompatibleBaggageDrop, null,
            out provider, out building, out selectedCompatibilityKey);
    }

    public static bool TryFindBestStation(
        PassengerJourneyStationRole role,
        Vector3 worldPosition,
        PedestrianMovementController movement,
        string requiredCompatibilityKey,
        bool requireCompatibleBaggageDrop,
        string requiredAircraftGateStableId,
        out InteractionProvider provider,
        out PlacedBuilding building,
        out string selectedCompatibilityKey)
    {
        provider = null;
        building = null;
        selectedCompatibilityKey = null;

        if (role == PassengerJourneyStationRole.None || movement == null)
            return false;

        stationCandidates.Clear();
        IReadOnlyList<PlacedBuilding> buildings = PlacedBuilding.ActiveBuildings;
        IReadOnlyList<PassengerJourneyServicePoint> servicePoints =
            PassengerJourneyServicePoint.ActiveServicePoints;

        for (int i = 0; i < buildings.Count; i++)
        {
            PlacedBuilding candidateBuilding = buildings[i];
            if (candidateBuilding == null)
                continue;

            if (role == PassengerJourneyStationRole.BoardingDesk &&
                !string.IsNullOrWhiteSpace(requiredAircraftGateStableId) &&
                !IsAssignedToAircraftGate(
                    candidateBuilding, requiredAircraftGateStableId))
                continue;

            bool hasRoleServicePoint = false;
            for (int serviceIndex = 0; serviceIndex < servicePoints.Count; serviceIndex++)
            {
                PassengerJourneyServicePoint servicePoint = servicePoints[serviceIndex];
                if (servicePoint == null ||
                    servicePoint.GetComponentInParent<PlacedBuilding>() != candidateBuilding ||
                    servicePoint.Role != role)
                    continue;

                hasRoleServicePoint = true;
                InteractionProvider candidateProvider = servicePoint.Provider;
                if (candidateProvider == null ||
                    !candidateProvider.InteractionsEnabled ||
                    !IsCompatibilityMatch(servicePoint, requiredCompatibilityKey) ||
                    (requireCompatibleBaggageDrop &&
                     !HasCompatibleBaggageDrop(servicePoint)))
                    continue;

                AddStationCandidate(
                    candidateProvider, candidateBuilding,
                    servicePoint.CompatibilityKey, movement);
            }

            if (hasRoleServicePoint ||
                candidateBuilding.Definition == null ||
                candidateBuilding.Definition.passengerJourneyStationRole != role ||
                !string.IsNullOrEmpty(requiredCompatibilityKey) ||
                requireCompatibleBaggageDrop)
                continue;

            InteractionProvider legacyProvider =
                candidateBuilding.GetComponent<InteractionProvider>();
            if (legacyProvider != null && legacyProvider.InteractionsEnabled)
            {
                AddStationCandidate(
                    legacyProvider, candidateBuilding, null, movement);
            }
        }

        if (stationCandidates.Count == 0)
            return false;

        float totalWeight = 0f;
        for (int i = 0; i < stationCandidates.Count; i++)
            totalWeight += stationCandidates[i].Score;

        float roll = Random.value * totalWeight;
        StationCandidate selected = stationCandidates[stationCandidates.Count - 1];
        for (int i = 0; i < stationCandidates.Count; i++)
        {
            roll -= stationCandidates[i].Score;
            if (roll <= 0f)
            {
                selected = stationCandidates[i];
                break;
            }
        }

        provider = selected.Provider;
        building = selected.Building;
        selectedCompatibilityKey = selected.CompatibilityKey;
        return provider != null;
    }

    private static void AddStationCandidate(
        InteractionProvider candidateProvider,
        PlacedBuilding candidateBuilding,
        string compatibilityKey,
        PedestrianMovementController movement)
    {
        InteractionDefinition definition = null;
        IReadOnlyList<InteractionDefinition> definitions = candidateProvider.Interactions;
        for (int i = 0; i < definitions.Count; i++)
        {
            if (candidateProvider.CanOffer(definitions[i]))
            {
                definition = definitions[i];
                break;
            }
        }

        if (definition == null)
            return;

        float travelTime = movement.EstimateTravelTime(candidateProvider);
        if (float.IsInfinity(travelTime) || float.IsNaN(travelTime))
            return;

        InteractionQueue queue = candidateProvider.Queue;
        float waitingTime = queue != null && queue.QueueEnabled
            ? queue.GetEstimatedWaitTime()
            : 0f;
        // Give queue wait twice the influence of walking and interaction
        // time, while keeping distance relevant to avoid excessive cross-airport
        // walking for only a small queue advantage.
        const float queueWaitWeight = 2f;
        float totalTime = travelTime +
                          waitingTime * queueWaitWeight +
                          definition.DurationSeconds;
        const float interactionTimeCost = 0.02f;
        float score = 1f / (1f + totalTime * interactionTimeCost);
        if (score <= 0f)
            return;

        stationCandidates.Add(new StationCandidate
        {
            Provider = candidateProvider,
            Building = candidateBuilding,
            CompatibilityKey = compatibilityKey,
            Score = score
        });
    }

    /// <summary>
    /// Returns true when the selected check-in service and its compatible
    /// baggage-drop service are part of the same placed building. This marks
    /// an integrated check-in-with-bags desk rather than two separate machines.
    /// </summary>
    public static bool HasIntegratedBaggageDrop(
        InteractionProvider checkInProvider,
        string compatibilityKey)
    {
        if (checkInProvider == null || string.IsNullOrWhiteSpace(compatibilityKey))
            return false;

        PassengerJourneyServicePoint checkInService =
            checkInProvider.GetComponent<PassengerJourneyServicePoint>();
        if (checkInService == null ||
            checkInService.Role != PassengerJourneyStationRole.AirlineCheckIn ||
            !string.Equals(
                checkInService.CompatibilityKey,
                compatibilityKey,
                System.StringComparison.Ordinal))
            return false;

        PlacedBuilding building =
            checkInService.GetComponentInParent<PlacedBuilding>();
        if (building == null)
            return false;

        IReadOnlyList<PassengerJourneyServicePoint> servicePoints =
            PassengerJourneyServicePoint.ActiveServicePoints;
        for (int i = 0; i < servicePoints.Count; i++)
        {
            PassengerJourneyServicePoint candidate = servicePoints[i];
            if (candidate == null ||
                candidate.Role != PassengerJourneyStationRole.BaggageDrop ||
                candidate.GetComponentInParent<PlacedBuilding>() != building ||
                !checkInService.IsCompatibleWith(candidate))
                continue;

            InteractionProvider baggageProvider = candidate.Provider;
            if (baggageProvider != null &&
                baggageProvider.InteractionsEnabled &&
                baggageProvider.Interactions.Count > 0)
                return true;
        }

        return false;
    }

    private static bool IsCompatibilityMatch(
        PassengerJourneyServicePoint servicePoint,
        string requiredCompatibilityKey)
    {
        return string.IsNullOrEmpty(requiredCompatibilityKey) ||
               string.Equals(
                   servicePoint.CompatibilityKey,
                   requiredCompatibilityKey,
                   System.StringComparison.Ordinal);
    }

    private static bool HasCompatibleBaggageDrop(
        PassengerJourneyServicePoint checkInService)
    {
        if (checkInService == null ||
            string.IsNullOrWhiteSpace(checkInService.CompatibilityKey))
            return false;

        IReadOnlyList<PassengerJourneyServicePoint> servicePoints =
            PassengerJourneyServicePoint.ActiveServicePoints;
        for (int serviceIndex = 0; serviceIndex < servicePoints.Count; serviceIndex++)
        {
            PassengerJourneyServicePoint candidate = servicePoints[serviceIndex];
            if (candidate == null ||
                candidate.Role != PassengerJourneyStationRole.BaggageDrop ||
                !checkInService.IsCompatibleWith(candidate))
                continue;

            InteractionProvider candidateProvider = candidate.Provider;
            if (candidateProvider != null &&
                candidateProvider.InteractionsEnabled &&
                candidateProvider.Interactions.Count > 0)
                return true;
        }

        return false;
    }

    private static bool ProviderHasAvailableInteraction(InteractionProvider candidateProvider)
    {
        IReadOnlyList<InteractionDefinition> definitions = candidateProvider.Interactions;
        for (int interactionIndex = 0;
             interactionIndex < definitions.Count;
             interactionIndex++)
        {
            if (candidateProvider.CanOffer(definitions[interactionIndex]))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Starts an arriving passenger's journey after they have been created
    /// from aircraft deboarding. Baggage claim is only mandatory when luggage
    /// is present; passengers without luggage proceed directly to transport.
    /// </summary>
    public void InitializeArrival(
        bool passengerHasLuggage,
        BaggageZone baggageClaimZone = null)
    {
        direction = JourneyDirection.Arrival;
        hasLuggage = passengerHasLuggage;
        assignedBaggageClaimZone = passengerHasLuggage
            ? baggageClaimZone
            : null;
        transportDestination = TransportDestination.None;
        currentStage = JourneyStage.Aircraft;
        AdvancePastAircraft();
    }

    /// <summary>Starts a departing passenger at the check-in stage.</summary>
    public void InitializeDeparture(bool passengerHasLuggage)
    {
        direction = JourneyDirection.Departure;
        hasLuggage = passengerHasLuggage;
        assignedBaggageClaimZone = null;
        CheckInCompatibilityKey = null;
        transportDestination = TransportDestination.None;
        currentStage = JourneyStage.CheckIn;
    }

    /// <summary>
    /// Advances from the aircraft stage. The baggage stage is skipped when
    /// the passenger has no luggage.
    /// </summary>
    public void AdvancePastAircraft()
    {
        if (direction != JourneyDirection.Arrival ||
            currentStage != JourneyStage.Aircraft)
            return;

        currentStage = hasLuggage
            ? JourneyStage.BaggageClaim
            : JourneyStage.AwaitingTransport;
    }

    /// <summary>
    /// Completes the future baggage-claim stage and makes transport the next
    /// mandatory destination. No current passenger is sent here unless their
    /// luggage flag is true.
    /// </summary>
    public bool CompleteBaggageClaim()
    {
        if (direction != JourneyDirection.Arrival ||
            currentStage != JourneyStage.BaggageClaim)
            return false;

        currentStage = JourneyStage.AwaitingTransport;
        assignedBaggageClaimZone = null;
        return true;
    }

    public bool BeginTransport(TransportDestination destination)
    {
        if (direction != JourneyDirection.Arrival ||
            currentStage != JourneyStage.AwaitingTransport ||
            destination == TransportDestination.None)
            return false;

        transportDestination = destination;
        currentStage = JourneyStage.TravellingToTransport;
        return true;
    }

    public void ReachTransport()
    {
        if (currentStage == JourneyStage.TravellingToTransport)
            currentStage = JourneyStage.AtTransport;
    }

    public void CancelTransport()
    {
        if (currentStage != JourneyStage.TravellingToTransport)
            return;

        transportDestination = TransportDestination.None;
        currentStage = JourneyStage.AwaitingTransport;
    }

    public void CompleteTransportJourney()
    {
        if (direction == JourneyDirection.Arrival &&
            (currentStage == JourneyStage.AtTransport ||
             currentStage == JourneyStage.TravellingToTransport))
            currentStage = JourneyStage.Completed;
    }

    public void SetCheckInCompatibilityKey(string compatibilityKey)
    {
        CheckInCompatibilityKey = compatibilityKey;
    }

    public bool CompleteCheckIn()
    {
        if (direction != JourneyDirection.Departure ||
            currentStage != JourneyStage.CheckIn)
            return false;

        currentStage = hasLuggage
            ? JourneyStage.BaggageDrop
            : JourneyStage.LuggageSecurity;
        return true;
    }

    public bool CompleteBaggageDrop()
    {
        if (direction != JourneyDirection.Departure ||
            !hasLuggage ||
            currentStage != JourneyStage.BaggageDrop)
            return false;

        currentStage = JourneyStage.LuggageSecurity;
        return true;
    }

    public bool CompleteBodySecurity()
    {
        if (direction != JourneyDirection.Departure ||
            currentStage != JourneyStage.BodySecurity)
            return false;

        currentStage = JourneyStage.AwaitingBoarding;
        return true;
    }

    public bool CallForBoarding()
    {
        if (direction != JourneyDirection.Departure ||
            currentStage != JourneyStage.AwaitingBoarding)
            return false;

        currentStage = JourneyStage.BoardingDesk;
        return true;
    }

    public bool CompleteLuggageSecurity()
    {
        if (direction != JourneyDirection.Departure ||
            currentStage != JourneyStage.LuggageSecurity)
            return false;

        currentStage = JourneyStage.BodySecurity;
        return true;
    }

    public bool CompleteBoardingDesk()
    {
        if (direction != JourneyDirection.Departure ||
            currentStage != JourneyStage.BoardingDesk)
            return false;

        currentStage = JourneyStage.DeparturesArea;
        return true;
    }

    public bool BeginBoardingGateJourney()
    {
        if (direction != JourneyDirection.Departure ||
            currentStage != JourneyStage.DeparturesArea)
            return false;

        currentStage = JourneyStage.TravellingToBoardingGate;
        return true;
    }

    public bool ReachBoardingGate()
    {
        if (direction != JourneyDirection.Departure ||
            currentStage != JourneyStage.TravellingToBoardingGate)
            return false;

        currentStage = JourneyStage.AtBoardingGate;
        return true;
    }

    public bool CompleteDepartureJourney()
    {
        if (direction != JourneyDirection.Departure ||
            currentStage != JourneyStage.AtBoardingGate)
            return false;

        currentStage = JourneyStage.Completed;
        return true;
    }
}
