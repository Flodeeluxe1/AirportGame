using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Coordinates one shared cargo-door cycle for all tugs serving the same
/// aircraft operation and transfer direction.
/// </summary>
[DisallowMultipleComponent]
public class AirportCargoDoorCoordinator : MonoBehaviour
{
    private enum DoorState
    {
        Closed,
        Opening,
        Open,
        Closing
    }

    private const float DoorOpeningSeconds = 120f;
    private const float DoorClosingSeconds = 120f;

    private sealed class DoorSession
    {
        public readonly HashSet<string> participants =
            new HashSet<string>();

        public DoorState state = DoorState.Closed;
        public float elapsedGameSeconds;
        public string closingOwnerRequestKey;
    }

    private readonly Dictionary<string, DoorSession> sessions =
        new Dictionary<string, DoorSession>();

    private readonly List<string> sessionsToRemove =
        new List<string>();

    public static AirportCargoDoorCoordinator GetOrCreate(
        AircraftTurnaroundController aircraft)
    {
        if (aircraft == null)
            return null;

        AirportCargoDoorCoordinator coordinator =
            aircraft.GetComponent<AirportCargoDoorCoordinator>();

        if (coordinator == null)
            coordinator = aircraft.gameObject
                .AddComponent<AirportCargoDoorCoordinator>();

        return coordinator;
    }

    public static string GetSessionKey(string operationId, bool incoming)
    {
        return operationId + (incoming ? ":IN" : ":OUT");
    }

    /// <summary>
    /// Registers an assigned tug before it starts travelling to the aircraft.
    /// </summary>
    public void RegisterParticipant(string sessionKey, string requestKey)
    {
        if (string.IsNullOrWhiteSpace(sessionKey) ||
            string.IsNullOrWhiteSpace(requestKey))
        {
            return;
        }

        DoorSession session = GetOrCreateSession(sessionKey);
        session.participants.Add(requestKey);

        // A newly assigned tug can join while the last tug is still waiting
        // for the close timer. Keep the doors open for the new participant.
        if (session.state == DoorState.Closing)
        {
            session.state = DoorState.Open;
            session.elapsedGameSeconds = 0f;
            session.closingOwnerRequestKey = null;
        }
    }

    /// <summary>
    /// Marks a tug as arrived. The first arrival starts opening the doors.
    /// </summary>
    public void Arrive(string sessionKey, string requestKey)
    {
        if (string.IsNullOrWhiteSpace(sessionKey) ||
            string.IsNullOrWhiteSpace(requestKey))
        {
            return;
        }

        DoorSession session = GetOrCreateSession(sessionKey);
        session.participants.Add(requestKey);

        if (session.state == DoorState.Closed)
        {
            session.state = DoorState.Opening;
            session.elapsedGameSeconds = 0f;
        }
    }

    public bool AreDoorsOpen(string sessionKey)
    {
        return TryGetSession(sessionKey, out DoorSession session) &&
               session.state == DoorState.Open;
    }

    /// <summary>
    /// Releases a tug after its baggage transfer. Returns true only when
    /// this was the last participant and no further baggage trips remain.
    /// </summary>
    public bool CompleteParticipant(
        string sessionKey,
        string requestKey,
        bool hasMoreWork)
    {
        if (!TryGetSession(sessionKey, out DoorSession session) ||
            string.IsNullOrWhiteSpace(requestKey))
        {
            return true;
        }

        session.participants.Remove(requestKey);

        if (session.participants.Count > 0 || hasMoreWork)
        {
            // Keep the doors open across capacity-limited trips. The next tug
            // can return to an already-open aircraft without another delay.
            if (session.state != DoorState.Closed)
                session.state = DoorState.Open;

            session.elapsedGameSeconds = 0f;
            session.closingOwnerRequestKey = null;
            return false;
        }

        session.state = DoorState.Closing;
        session.elapsedGameSeconds = 0f;
        session.closingOwnerRequestKey = requestKey;
        return true;
    }

    /// <summary>
    /// The last tug may leave when the shared close timer finishes. If another
    /// tug was assigned during closing, the close was cancelled and this tug
    /// is free to leave.
    /// </summary>
    public bool CanDepartAfterClosing(
        string sessionKey,
        string requestKey)
    {
        if (!TryGetSession(sessionKey, out DoorSession session))
            return true;

        return session.state == DoorState.Closed ||
               session.closingOwnerRequestKey != requestKey;
    }

    /// <summary>
    /// Releases a participant after a failed job so it cannot block later work.
    /// </summary>
    public void CancelParticipant(
        string sessionKey,
        string requestKey,
        bool hasMoreWork)
    {
        if (!TryGetSession(sessionKey, out DoorSession session) ||
            string.IsNullOrWhiteSpace(requestKey))
        {
            return;
        }

        session.participants.Remove(requestKey);

        if (session.participants.Count > 0 || hasMoreWork)
        {
            if (session.state == DoorState.Closing)
            {
                session.state = DoorState.Open;
                session.elapsedGameSeconds = 0f;
                session.closingOwnerRequestKey = null;
            }

            return;
        }

        if (session.state != DoorState.Closed)
        {
            session.state = DoorState.Closing;
            session.elapsedGameSeconds = 0f;
            session.closingOwnerRequestKey = requestKey;
        }
    }

    private void Update()
    {
        float deltaGameSeconds = GameTimeManager.SimulationDeltaTime;
        if (deltaGameSeconds <= 0f)
            return;

        sessionsToRemove.Clear();

        foreach (KeyValuePair<string, DoorSession> pair in sessions)
        {
            DoorSession session = pair.Value;

            if (session.state == DoorState.Opening)
            {
                session.elapsedGameSeconds += deltaGameSeconds;

                if (session.elapsedGameSeconds >= DoorOpeningSeconds)
                {
                    session.elapsedGameSeconds = 0f;
                    session.state = DoorState.Open;
                }
            }
            else if (session.state == DoorState.Closing)
            {
                session.elapsedGameSeconds += deltaGameSeconds;

                if (session.elapsedGameSeconds >= DoorClosingSeconds)
                {
                    session.elapsedGameSeconds = 0f;
                    session.state = DoorState.Closed;
                    session.closingOwnerRequestKey = null;
                }
            }

            if (session.state == DoorState.Closed &&
                session.participants.Count == 0)
            {
                sessionsToRemove.Add(pair.Key);
            }
        }

        for (int i = 0; i < sessionsToRemove.Count; i++)
            sessions.Remove(sessionsToRemove[i]);
    }

    private DoorSession GetOrCreateSession(string sessionKey)
    {
        if (!sessions.TryGetValue(sessionKey, out DoorSession session))
        {
            session = new DoorSession();
            sessions.Add(sessionKey, session);
        }

        return session;
    }

    private bool TryGetSession(string sessionKey, out DoorSession session)
    {
        if (string.IsNullOrWhiteSpace(sessionKey))
        {
            session = null;
            return false;
        }

        return sessions.TryGetValue(sessionKey, out session);
    }
}
