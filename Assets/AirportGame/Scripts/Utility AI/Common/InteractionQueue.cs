using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Manages a single-file waiting queue for the interactions offered by one provider.
/// The front agent reserves the interaction only after reaching the queue's front position.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(InteractionProvider))]
public class InteractionQueue : MonoBehaviour
{
    private sealed class QueueEntry
    {
        public MonoBehaviour Agent;
        public InteractionDefinition Definition;
        public float EstimatedTravelTime;
        public float JoinedAtRealtime;
        public float FrontPositionReachedAt = -1f;
    }

    [Header("Queue Settings")]
    [SerializeField] private bool queueEnabled = true;
    [Min(0)]
    [SerializeField] private int maximumWaitingAgents = 5;
    [Min(0.25f)]
    [SerializeField] private float queueSpacing = 1f;
    [Tooltip("Optional first waiting position. Its forward direction determines how the queue extends.")]
    [SerializeField] private Transform firstQueuePosition;
    [Tooltip("Logs queue completion, reservation release and next-agent promotion for debugging.")]
    [SerializeField] private bool logQueueLifecycle;
    [Header("Queue Diagnostics")]
    [SerializeField] private bool diagnosticsEnabled;
    [Min(1f)] [SerializeField] private float diagnosticsIntervalSeconds = 5f;
    private float nextDiagnosticsTime;

    private readonly List<QueueEntry> entries = new List<QueueEntry>();
    private InteractionProvider provider;
    private QueueEntry activeEntry;
    private double activeStartTime;
    private float activeEstimatedTotalTime;
    private bool queuePositionResolved;

    public bool QueueEnabled => queueEnabled && isActiveAndEnabled;
    public int WaitingCount => Mathf.Max(0, entries.Count - (activeEntry != null ? 1 : 0));
    public int MaximumWaitingAgents => maximumWaitingAgents;

    private void Awake()
    {
        provider = GetComponent<InteractionProvider>();
        ResolveQueuePosition();
    }

    private void ResolveQueuePosition()
    {
        if (queuePositionResolved || firstQueuePosition != null)
        {
            queuePositionResolved = true;
            return;
        }

        queuePositionResolved = true;

        // Queue markers can be siblings of the nested prefab object that
        // carries the InteractionQueue component. Search from the building root.
        PlacedBuilding building = GetComponentInParent<PlacedBuilding>();
        Transform markerRoot = building != null ? building.transform : transform;
        Transform[] childTransforms =
            markerRoot.GetComponentsInChildren<Transform>(true);

        for (int i = 0; i < childTransforms.Length; i++)
        {
            if (childTransforms[i] != markerRoot &&
                childTransforms[i].name == "FirstQueuePosition")
            {
                firstQueuePosition = childTransforms[i];
                return;
            }
        }
    }

    private void TraceQueueLifecycle(string phase, MonoBehaviour agent, InteractionDefinition definition)
    {
        if (!logQueueLifecycle)
            return;

        string agentName = agent != null ? agent.name : "<none>";
        string interactionName = definition != null ? definition.DisplayName : "<none>";
        string activeName = activeEntry != null && activeEntry.Agent != null
            ? activeEntry.Agent.name
            : "<none>";
        Debug.Log(
            "[InteractionQueueTrace] " + phase +
            " | frame=" + Time.frameCount +
            " | simTime=" + GameTimeManager.SimulationTime.ToString("F2") +
            " | provider=" + (provider != null ? provider.name : name) +
            " | agent=" + agentName +
            " | interaction=" + interactionName +
            " | active=" + activeName +
            " | entries=" + entries.Count,
            this);
    }
    private void Update()
    {
        CleanupInvalidEntries();
        UpdateQueueDiagnostics();
    }

    private void UpdateQueueDiagnostics()
    {
        if (!diagnosticsEnabled)
            return;

        if (activeEntry == null && entries.Count > 0)
        {
            QueueEntry front = entries[0];
            if (front.Agent != null && IsAtQueuePosition(front.Agent))
            {
                if (front.FrontPositionReachedAt < 0f)
                    front.FrontPositionReachedAt = Time.unscaledTime;
            }
            else if (front != null)
            {
                front.FrontPositionReachedAt = -1f;
            }
        }

        if (nextDiagnosticsTime <= 0f)
            nextDiagnosticsTime = Time.unscaledTime + Mathf.Max(1f, diagnosticsIntervalSeconds);
        if (Time.unscaledTime < nextDiagnosticsTime)
            return;

        string frontName = "<none>";
        string frontDistance = "n/a";
        string frontWait = "n/a";
        string frontQueuedFor = "n/a";
        if (activeEntry == null && entries.Count > 0 && entries[0].Agent != null)
        {
            QueueEntry front = entries[0];
            frontName = front.Agent.name;
            frontQueuedFor = (Time.unscaledTime - front.JoinedAtRealtime).ToString("F1") + "s";
            Vector3 offset = front.Agent.transform.position - GetQueuePosition(front.Agent);
            offset.y = 0f;
            frontDistance = offset.magnitude.ToString("F2") + "m";
            frontWait = front.FrontPositionReachedAt >= 0f
                ? (Time.unscaledTime - front.FrontPositionReachedAt).ToString("F1") + "s"
                : "not-reached";
        }

        string activeName = activeEntry != null && activeEntry.Agent != null
            ? activeEntry.Agent.name
            : "<none>";
        Debug.Log(
            "[InteractionQueueDiagnostics] provider=" + (provider != null ? provider.name : name) +
            " | entries=" + entries.Count +
            " | waiting=" + WaitingCount +
            " | active=" + activeName +
            " | frontWaiting=" + frontName +
            " | frontQueuedFor=" + frontQueuedFor +
            " | frontDistance=" + frontDistance +
            " | frontAtPosition=" + frontWait,
            this);
        nextDiagnosticsTime = Time.unscaledTime + Mathf.Max(1f, diagnosticsIntervalSeconds);
    }

    public bool CanAccept(InteractionDefinition definition)
    {
        if (!queueEnabled || !isActiveAndEnabled ||
            definition == null || provider == null)
        {
            return false;
        }

        bool providerOffersDefinition = false;
        IReadOnlyList<InteractionDefinition> offered = provider.Interactions;

        for (int i = 0; i < offered.Count; i++)
        {
            if (offered[i] == definition)
            {
                providerOffersDefinition = true;
                break;
            }
        }

        if (!providerOffersDefinition)
            return false;

        CleanupInvalidEntries();

        if (activeEntry == null && entries.Count == 0)
            return true;

        return WaitingCount < maximumWaitingAgents;
    }

    /// <summary>
    /// Adds an agent to the end of the queue. Joining never reserves the
    /// provider; the front agent must physically reach its queue position first.
    /// </summary>
    public bool TryJoin(
        MonoBehaviour agent,
        InteractionDefinition definition,
        float estimatedTravelTime)
    {
        if (agent == null || definition == null || !CanAccept(definition))
            return false;

        if (FindEntry(agent) != null)
            return true;

        entries.Add(new QueueEntry
        {
            Agent = agent,
            Definition = definition,
            EstimatedTravelTime = Mathf.Max(0f, estimatedTravelTime),
            JoinedAtRealtime = Time.unscaledTime,
            FrontPositionReachedAt = -1f
        });

        return true;
    }

    public bool IsQueued(MonoBehaviour agent)
    {
        return FindEntry(agent) != null;
    }

    public bool IsActive(MonoBehaviour agent)
    {
        return activeEntry != null && activeEntry.Agent == agent;
    }

    public bool IsNext(MonoBehaviour agent)
    {
        return activeEntry == null &&
               entries.Count > 0 &&
               entries[0].Agent == agent;
    }

    /// <summary>
    /// True for the first waiting slot, whether or not another agent is
    /// currently using the provider. This is the short, fixed approach point
    /// immediately beside the interaction provider.
    /// </summary>
    public bool IsFirstWaitingPosition(MonoBehaviour agent)
    {
        int index = GetEntryIndex(agent);
        int firstWaitingIndex = activeEntry != null ? 1 : 0;
        return index >= 0 && index == firstWaitingIndex;
    }

    public bool IsAtQueuePosition(MonoBehaviour agent)
    {
        if (!IsNext(agent))
            return false;

        Vector3 target = GetQueuePosition(agent);
        Vector3 offset = agent.transform.position - target;
        offset.y = 0f;
        float arrivalTolerance = Mathf.Max(0.5f, queueSpacing * 0.5f);
        return offset.sqrMagnitude <= arrivalTolerance * arrivalTolerance;
    }

    /// <summary>
    /// Reserves the provider for the front agent, but only once that agent
    /// has physically reached its assigned front-of-queue position.
    /// </summary>
    public bool TryActivateAtFront(MonoBehaviour agent)
    {
        if (!IsAtQueuePosition(agent) || provider == null)
            return false;

        QueueEntry next = entries[0];
        TraceQueueLifecycle("front-arrived-reservation-attempt", next.Agent, next.Definition);

        if (next.Agent == null || next.Definition == null ||
            !provider.TryReserve(next.Agent, next.Definition))
        {
            TraceQueueLifecycle("front-arrived-reservation-failed", next.Agent, next.Definition);
            return false;
        }

        activeEntry = next;
        activeStartTime = GameTimeManager.SimulationTime;

        PedestrianMovementController movement =
            next.Agent.GetComponent<PedestrianMovementController>();

        float travelTime = movement != null
            ? movement.EstimateDirectTravelTime(provider.InteractionPosition)
            : next.EstimatedTravelTime;

        activeEstimatedTotalTime =
            Mathf.Max(0f, travelTime) + next.Definition.DurationSeconds;
        TraceQueueLifecycle("front-arrived-reservation-succeeded", next.Agent, next.Definition);
        return true;
    }

    /// <summary>Returns a compact snapshot of this agent's current queue state for diagnostics.</summary>
    public string GetDebugStatus(MonoBehaviour agent)
    {
        QueueEntry entry = FindEntry(agent);
        if (entry == null)
            return "Not registered in this queue";

        int index = GetEntryIndex(agent);
        string activeName = activeEntry != null && activeEntry.Agent != null
            ? activeEntry.Agent.name
            : "<none>";
        string role = entry == activeEntry ? "ACTIVE USER" : "WAITING";
        string definitionName = entry.Definition != null
            ? entry.Definition.DisplayName
            : "<none>";

        return role +
            " / Interaction: " + definitionName +
            " / Position: " + (index + 1) + " of " + entries.Count +
            " / Active user: " + activeName +
            " / Waiting behind active: " + WaitingCount +
            " / Queue enabled: " + QueueEnabled;
    }

    /// <summary>
    /// Returns the assigned world position for an active user or waiting agent.
    /// </summary>
    public Vector3 GetQueuePosition(MonoBehaviour agent)
    {
        int index = GetEntryIndex(agent);
        if (index < 0 || provider == null)
            return transform.position;

        if (IsActive(agent))
            return provider.InteractionPosition;

        bool hasActiveUser = activeEntry != null;
        int positionBehindFront = hasActiveUser ? index - 1 : index;

        // Resolve the optional marker before selecting the direction.
        // Its rotation defines the queue direction; without a marker,
        // the desk prefab's own forward direction is used.
        ResolveQueuePosition();

        Vector3 direction = firstQueuePosition != null
            ? firstQueuePosition.forward
            : transform.forward;
        direction.y = 0f;

        if (direction.sqrMagnitude < 0.001f)
            direction = Vector3.forward;

        direction.Normalize();

        if (firstQueuePosition != null)
        {
            return firstQueuePosition.position +
                   direction * queueSpacing * Mathf.Max(0, positionBehindFront);
        }

        // Without a dedicated queue marker, place the first waiting agent
        // one queue spacing beyond the provider's interaction point.
        return provider.InteractionPosition +
               direction * queueSpacing * (positionBehindFront + 1);
    }

    /// <summary>
    /// Estimates the wait before a new arrival can begin its interaction.
    /// Includes the active user's remaining walk/use time and all waiting users ahead.
    /// </summary>
    public float GetEstimatedWaitTime()
    {
        CleanupInvalidEntries();

        float waitTime = 0f;

        if (activeEntry != null)
        {
            float elapsed = (float)System.Math.Max(0.0, GameTimeManager.SimulationTime - activeStartTime);
            waitTime += Mathf.Max(0f, activeEstimatedTotalTime - elapsed);
        }

        foreach (QueueEntry entry in entries)
        {
            if (entry == activeEntry)
                continue;

            waitTime += entry.EstimatedTravelTime;
            waitTime += entry.Definition != null
                ? entry.Definition.DurationSeconds
                : 0f;
        }

        return waitTime;
    }

    /// <summary>
    /// Removes an agent from the queue. If it was the active user,
    /// its reservation is released and the next agent is promoted.
    /// </summary>
    public void Leave(MonoBehaviour agent)
    {
        if (agent == null)
            return;

        QueueEntry entry = FindEntry(agent);
        if (entry == null)
            return;

        bool wasActive = entry == activeEntry;
        TraceQueueLifecycle(wasActive ? "active-release-start" : "waiting-entry-removed", agent, entry.Definition);

        if (wasActive && provider != null && entry.Definition != null)
            provider.ReleaseReservation(agent, entry.Definition);

        entries.Remove(entry);

        if (wasActive)
        {
            activeEntry = null;
            activeEstimatedTotalTime = 0f;
        }

        TraceQueueLifecycle("leave-finished", agent, entry.Definition);
    }

    /// <summary>
    /// Completes the active interaction, releases its reservation and promotes
    /// the next waiting agent.
    /// </summary>
    public void Complete(MonoBehaviour agent)
    {
        QueueEntry entry = FindEntry(agent);
        bool isActive = IsActive(agent);
        TraceQueueLifecycle(isActive ? "complete-active" : "complete-ignored-not-active", agent, entry != null ? entry.Definition : null);
        if (!isActive)
            return;

        Leave(agent);
        TraceQueueLifecycle("complete-returned", agent, null);
    }

    private QueueEntry FindEntry(MonoBehaviour agent)
    {
        if (agent == null)
            return null;

        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Agent == agent)
                return entries[i];
        }

        return null;
    }

    private int GetEntryIndex(MonoBehaviour agent)
    {
        if (agent == null)
            return -1;

        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Agent == agent)
                return i;
        }

        return -1;
    }

    private void CleanupInvalidEntries()
    {
        if (entries.Count == 0)
            return;

        for (int i = entries.Count - 1; i >= 0; i--)
        {
            QueueEntry entry = entries[i];

            if (entry.Agent == null || !entry.Agent.isActiveAndEnabled ||
                entry.Definition == null)
            {
                if (entry == activeEntry)
                {
                    if (provider != null && entry.Agent != null &&
                        entry.Definition != null)
                    {
                        provider.ReleaseReservation(entry.Agent, entry.Definition);
                    }

                    activeEntry = null;
                    activeEstimatedTotalTime = 0f;
                }

                entries.RemoveAt(i);
            }
        }
    }

    private void OnDisable()
    {
        if (provider != null)
        {
            foreach (QueueEntry entry in entries)
            {
                if (entry.Agent != null && entry.Definition != null)
                    provider.ReleaseReservation(entry.Agent, entry.Definition);
            }
        }

        entries.Clear();
        activeEntry = null;
        activeEstimatedTotalTime = 0f;
    }

    private void OnValidate()
    {
        maximumWaitingAgents = Mathf.Max(0, maximumWaitingAgents);
        queueSpacing = Mathf.Max(0.25f, queueSpacing);
    }
}