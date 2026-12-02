using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Exposes one independently discoverable passenger-journey service from a
/// building. Place this on the same GameObject as that service's
/// InteractionProvider so each service can have its own interaction and queue.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(InteractionProvider))]
public sealed class PassengerJourneyServicePoint : MonoBehaviour
{
    private static readonly List<PassengerJourneyServicePoint> activeServicePoints =
        new List<PassengerJourneyServicePoint>(32);

    public static IReadOnlyList<PassengerJourneyServicePoint> ActiveServicePoints =>
        activeServicePoints;
    [SerializeField] private PassengerJourneyStationRole role =
        PassengerJourneyStationRole.None;
    [Tooltip("Services with the same key belong to the same passenger check-in route. A check-in route with checked-baggage support must have a matching BaggageDrop service.")]
    [SerializeField] private string compatibilityKey;

    private InteractionProvider provider;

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
    }

    private void OnDisable()
    {
        activeServicePoints.Remove(this);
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
