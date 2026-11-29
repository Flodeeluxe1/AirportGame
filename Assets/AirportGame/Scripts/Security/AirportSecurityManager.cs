using UnityEngine;

/// <summary>
/// Holds the airport-wide sightseeing passenger security requirement.
/// 0 = no body screening required; 1 = body screening required.
/// </summary>
[DisallowMultipleComponent]
public sealed class AirportSecurityManager : MonoBehaviour
{
    [Header("Airport Security")]
    [Range(0, 1)]
    public int airportSecurity = 0;

    public int GetAirportSecurity()
    {
        return airportSecurity;
    }
}
