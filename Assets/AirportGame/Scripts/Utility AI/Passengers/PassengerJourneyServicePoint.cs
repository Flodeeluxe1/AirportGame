using System;
using System.Collections.Generic;
using UnityEngine;

public enum PassengerJourneyStationRole
{
    None = 0,
    AirlineCheckIn = 1,
    BaggageDrop = 2,
    BodySecurity = 3,
    LuggageSecurity = 4,
    BoardingGate = 5,
    // Value 6 was the old BaggageClaim buildable role. Baggage claim is
    // handled directly by BaggageZone, not as an interaction service point.
    BoardingDesk = 7
}

/// <summary>
/// Exposes one independently discoverable passenger-journey service from a
/// building. Place this on the same GameObject as that service's
/// InteractionProvider so each service can have its own interaction and queue.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(InteractionProvider))]
public sealed class PassengerJourneyServicePoint : MonoBehaviour
{
    public static event Action<PassengerJourneyServicePoint, AircraftTurnaroundController> BoardingCallIssued;
    private static readonly List<PassengerJourneyServicePoint> activeServicePoints =
        new List<PassengerJourneyServicePoint>(32);

    public static IReadOnlyList<PassengerJourneyServicePoint> ActiveServicePoints =>
        activeServicePoints;
    [SerializeField] private PassengerJourneyStationRole role =
        PassengerJourneyStationRole.None;
    [Tooltip("Services with the same key belong to the same passenger check-in route. A check-in route with checked-baggage support must have a matching BaggageDrop service.")]
    [SerializeField] private string compatibilityKey;

    private InteractionProvider provider;

    public static bool HasRole(
        PlacedBuilding building,
        PassengerJourneyStationRole requiredRole)
    {
        if (building == null || requiredRole == PassengerJourneyStationRole.None)
            return false;

        for (int i = 0; i < activeServicePoints.Count; i++)
        {
            PassengerJourneyServicePoint servicePoint = activeServicePoints[i];
            if (servicePoint != null &&
                servicePoint.role == requiredRole &&
                servicePoint.GetComponentInParent<PlacedBuilding>() == building)
            {
                return true;
            }
        }

        return false;
    }

    public PassengerJourneyStationRole Role => role;
    public string CompatibilityKey => compatibilityKey;
    public InteractionProvider Provider
    {
        get
        {
            if (provider == null)
                provider = GetComponent<InteractionProvider>();
            return provider;
        }
    }

    public bool IsCompatibleWith(PassengerJourneyServicePoint other)
    {
        return other != null &&
               !string.IsNullOrWhiteSpace(compatibilityKey) &&
               string.Equals(compatibilityKey, other.compatibilityKey,
                   System.StringComparison.Ordinal);
    }

    private void OnEnable()
    {
        if (!activeServicePoints.Contains(this))
            activeServicePoints.Add(this);

        AircraftTurnaroundController.BoardingReadyForDesk +=
            HandleAircraftReadyForBoarding;
    }

    private void OnDisable()
    {
        activeServicePoints.Remove(this);
        AircraftTurnaroundController.BoardingReadyForDesk -=
            HandleAircraftReadyForBoarding;
    }

    private void HandleAircraftReadyForBoarding(
        AircraftTurnaroundController turnaround)
    {
        if (role != PassengerJourneyStationRole.BoardingDesk ||
            turnaround == null)
        {
            return;
        }

        AircraftFlightIdentity identity =
            turnaround.GetComponent<AircraftFlightIdentity>();
        if (identity == null || !identity.IsInitialized ||
            string.IsNullOrWhiteSpace(identity.ActualGateStableId))
        {
            return;
        }

        PlacedBuilding building = GetComponentInParent<PlacedBuilding>();
        if (building == null || building.AssignedAircraftGateIds == null)
            return;

        IReadOnlyList<string> assignedGateIds =
            building.AssignedAircraftGateIds;
        for (int i = 0; i < assignedGateIds.Count; i++)
        {
            if (!string.Equals(
                    assignedGateIds[i],
                    identity.ActualGateStableId,
                    StringComparison.Ordinal))
            {
                continue;
            }

            // Every desk assigned to this aircraft's actual gate receives
            // the readiness message and independently issues its boarding call.
            BoardingCallIssued?.Invoke(this, turnaround);
            return;
        }
    }

    private void OnValidate()
    {
        if (provider == null)
            provider = GetComponent<InteractionProvider>();
        compatibilityKey = compatibilityKey != null
            ? compatibilityKey.Trim()
            : string.Empty;
    }
}
