using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Access-group membership for road vehicles detected by automatic fence gates.
/// An empty group list, or a missing profile, is treated as Public access.
/// </summary>
[DisallowMultipleComponent]
public sealed class VehicleAccessProfile : MonoBehaviour
{
    [SerializeField] private List<AccessGroup> accessGroups =
        new List<AccessGroup>();

    public IReadOnlyList<AccessGroup> AccessGroups => accessGroups;

    public static bool IsPublicAllowed(IReadOnlyList<AccessGroup> allowedGroups)
    {
        return allowedGroups == null ||
               allowedGroups.Count == 0 ||
               MatchesPublicGroup(allowedGroups);
    }

    public bool HasAnyAccessGroup(IReadOnlyList<AccessGroup> allowedGroups)
    {
        if (allowedGroups == null || allowedGroups.Count == 0)
            return HasPublicAccess();

        if (accessGroups == null || accessGroups.Count == 0)
            return MatchesPublicGroup(allowedGroups);

        for (int i = 0; i < accessGroups.Count; i++)
        {
            AccessGroup vehicleGroup = accessGroups[i];
            if (vehicleGroup == null)
                continue;

            for (int j = 0; j < allowedGroups.Count; j++)
            {
                if (vehicleGroup == allowedGroups[j])
                    return true;
            }
        }

        return false;
    }

    private bool HasPublicAccess()
    {
        if (accessGroups == null || accessGroups.Count == 0)
            return true;

        for (int i = 0; i < accessGroups.Count; i++)
        {
            AccessGroup group = accessGroups[i];
            if (group != null && group.IsPublic)
                return true;
        }

        return false;
    }

    private static bool MatchesPublicGroup(IReadOnlyList<AccessGroup> groups)
    {
        for (int i = 0; i < groups.Count; i++)
        {
            AccessGroup group = groups[i];
            if (group != null && group.IsPublic)
                return true;
        }

        return false;
    }
}
