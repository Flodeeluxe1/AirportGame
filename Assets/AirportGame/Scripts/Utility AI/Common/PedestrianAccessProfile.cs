using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Access memberships assigned to a human/pedestrian prefab.
/// Public access is implicit for every profile.
/// </summary>
[DisallowMultipleComponent]
public class PedestrianAccessProfile : MonoBehaviour
{
    [SerializeField] private List<AccessGroup> accessGroups =
        new List<AccessGroup>();

    [Header("Security Clearance")]
    [SerializeField] private bool isSecurityScreened;
    [SerializeField] private bool canAccessCriticalArea;
    [SerializeField] private bool canAccessUnsecureArea;
    private bool canCompleteScreeningExit;

    public IReadOnlyList<AccessGroup> AccessGroups => accessGroups;
    public bool IsSecurityScreened => isSecurityScreened;
    public bool CanAccessCriticalArea => canAccessCriticalArea;
    public bool CanAccessUnsecureArea => canAccessUnsecureArea;
    public bool CanCompleteScreeningExit => canCompleteScreeningExit;

    public void SetScreeningExitTransit(bool allowed)
    {
        canCompleteScreeningExit = allowed && isSecurityScreened;
    }

    public void SetSecurityScreened(bool screened)
    {
        isSecurityScreened = screened;
        canAccessUnsecureArea = false;
        if (!screened)
        {
            canAccessCriticalArea = false;
            canCompleteScreeningExit = false;
        }
    }

    public void SetCriticalAreaAccess(bool allowed)
    {
        canAccessCriticalArea = allowed && isSecurityScreened;
    }

    public void SetUnsecureAreaAccess(bool allowed)
    {
        canAccessUnsecureArea = allowed && isSecurityScreened;
    }

    public void ResetSecurityClearance()
    {
        isSecurityScreened = false;
        canAccessCriticalArea = false;
        canAccessUnsecureArea = false;
        canCompleteScreeningExit = false;
    }

    public bool HasAccessGroup(AccessGroup group)
    {
        if (group == null)
            return false;

        // Public is a built-in membership shared by every pedestrian.
        return group.IsPublic || accessGroups.Contains(group);
    }

    public bool HasAnyAccessGroup(IReadOnlyList<AccessGroup> groups)
    {
        if (groups == null || groups.Count == 0)
            return true;

        for (int i = 0; i < groups.Count; i++)
        {
            if (HasAccessGroup(groups[i]))
                return true;
        }

        return false;
    }
}