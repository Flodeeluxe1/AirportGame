
using System;
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
public class AircraftFlightIdentity : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;

    private static readonly HashSet<AircraftFlightIdentity> activeAircraft = new();

    public static IReadOnlyCollection<AircraftFlightIdentity> ActiveAircraft =>
        activeAircraft;

    public static bool IsRegistered(AircraftFlightIdentity identity)
    {
        return identity != null && activeAircraft.Contains(identity);
    }

    public static event Action<AircraftFlightIdentity> AircraftRegistered;
    public static event Action<AircraftFlightIdentity> AircraftUnregistered;
    public static event Action<AircraftFlightIdentity> AircraftChanged;

    [Header("Flight Identity")]
    [SerializeField] private string flightNumber;

    [Header("Gate Identity")]
    [Tooltip("The intended gate from the flight schedule.")]
    [SerializeField] private string plannedGateStableId;

    [Tooltip("The gate actually assigned to this aircraft.")]
    [SerializeField] private string actualGateStableId;

    public FlightDefinition Definition { get; private set; }

    public string FlightNumber =>
        Definition != null ? Definition.FlightNumber : flightNumber;

    public string PlannedGateStableId => plannedGateStableId;
    public string ActualGateStableId => actualGateStableId;

    public int PlannedStartMinute { get; private set; }
    public long ScheduledDayIndex { get; private set; }

    public string OperationId =>
        $"{ScheduledDayIndex}:{FlightNumber}";

    public bool IsInitialized { get; private set; }
    public bool IsHobbyFlight { get; private set; }
    public bool IsTrainingFlight { get; private set; }

    public bool HasActualGate =>
        !string.IsNullOrEmpty(actualGateStableId);

    private void OnEnable()
    {
        activeAircraft.Add(this);
        AircraftRegistered?.Invoke(this);
    }

    private void OnDisable()
    {
        if (activeAircraft.Remove(this))
            AircraftUnregistered?.Invoke(this);
    }

    public void NotifyAircraftChanged()
    {
        if (isActiveAndEnabled)
            AircraftChanged?.Invoke(this);
    }

    public void Initialize(
        FlightDefinition definition,
        string plannedGateStableId,
        int plannedStartMinute,
        long scheduledDayIndex)
    {
        if (definition == null)
        {
            LogError(
                $"{nameof(AircraftFlightIdentity)} on {name}: " +
                "Cannot initialize without a flight definition.",
                this
            );
            return;
        }

        Definition = definition;
        flightNumber = definition.FlightNumber;
        this.plannedGateStableId = plannedGateStableId;
        PlannedStartMinute = plannedStartMinute;
        ScheduledDayIndex = scheduledDayIndex;

        actualGateStableId = string.Empty;

        IsHobbyFlight = false;
        IsTrainingFlight = false;
        IsInitialized = true;
        NotifyAircraftChanged();

        Log(
            $"Aircraft initialized | Flight: {FlightNumber} | " +
            $"Planned gate: {PlannedGateStableId} | " +
            $"Scheduled time: {FormatTime(PlannedStartMinute)} | " +
            $"Operation: {OperationId}",
            this
        );
    }

    public void InitializeHobbyFlight(
        string hobbyFlightNumber,
        int startMinute,
        long dayIndex)
    {
        if (string.IsNullOrWhiteSpace(hobbyFlightNumber))
        {
            LogError(
                $"{nameof(AircraftFlightIdentity)} on {name}: " +
                "Cannot initialize a hobby flight without a flight number.",
                this
            );
            return;
        }

        Definition = null;
        flightNumber = hobbyFlightNumber.Trim();

        plannedGateStableId = string.Empty;
        actualGateStableId = string.Empty;

        PlannedStartMinute = Mathf.Clamp(startMinute, 0, 1440);
        ScheduledDayIndex = dayIndex;

        IsHobbyFlight = true;
        IsTrainingFlight = false;
        IsInitialized = true;
        NotifyAircraftChanged();

        Log(
            $"Hobby aircraft initialized | Flight: {FlightNumber} | " +
            $"Operation: {OperationId}",
            this
        );
    }

    public void InitializeTrainingFlight(
        string trainingFlightNumber,
        int startMinute,
        long dayIndex)
    {
        if (string.IsNullOrWhiteSpace(trainingFlightNumber))
        {
            LogError(
                $"{nameof(AircraftFlightIdentity)} on {name}: " +
                "Cannot initialize a training flight without a flight number.",
                this
            );
            return;
        }

        Definition = null;
        flightNumber = trainingFlightNumber.Trim();

        plannedGateStableId = string.Empty;
        actualGateStableId = string.Empty;

        PlannedStartMinute = Mathf.Clamp(startMinute, 0, 1440);
        ScheduledDayIndex = dayIndex;

        IsHobbyFlight = false;
        IsTrainingFlight = true;
        IsInitialized = true;
        NotifyAircraftChanged();

        Log(
            $"Training aircraft initialized | Flight: {FlightNumber} | " +
            $"Operation: {OperationId}",
            this
        );
    }

    public void SetActualGate(string gateStableId)
    {
        if (string.IsNullOrWhiteSpace(gateStableId))
        {
            LogError(
                $"{FlightNumber}: Cannot assign an empty actual gate ID.",
                this
            );
            return;
        }

        if (actualGateStableId == gateStableId)
            return;

        actualGateStableId = gateStableId;
        NotifyAircraftChanged();
    }

    public void ClearActualGate()
    {
        if (string.IsNullOrEmpty(actualGateStableId))
            return;

        actualGateStableId = string.Empty;
        NotifyAircraftChanged();
    }

    private string FormatTime(int minutes)
    {
        minutes = Mathf.Clamp(minutes, 0, 1440);

        if (minutes == 1440)
            return "24:00";

        return $"{minutes / 60:00}:{minutes % 60:00}";
    }

    private void OnDestroy()
    {
        if (!Application.isPlaying || !IsInitialized)
            return;

        PassengerCoordinator.Instance?
            .ReleaseIncomingPassengerBaggageAssignment(OperationId);

        if (GetComponent<AircraftCargoPaxTakeoffController>() == null)
            return;

        IncomingCommercialCargoCollectionSpawner
            .QueueOutgoingCargoAndPassengerBaggageRecoveryForFlight(OperationId);
    }

    private void Log(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.Log(message, context); else Debug.Log(message);
    }
    private void LogWarning(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message);
    }
    private void LogError(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole) return;
        if (context != null) Debug.LogError(message, context); else Debug.LogError(message);
    }

}
