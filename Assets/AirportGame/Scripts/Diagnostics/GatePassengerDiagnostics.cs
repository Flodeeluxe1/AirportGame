using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Temporary diagnostics for investigating passenger stalls that occur when
/// fence gates are present. This component observes runtime state only; it
/// does not issue path requests or alter passenger behaviour.
/// </summary>
public sealed class GatePassengerDiagnostics : MonoBehaviour
{
    private const float SampleInterval = 1f;
    private const float StuckLogInterval = 5f;

    private readonly Dictionary<string, PassengerSample> passengerSamples =
        new Dictionary<string, PassengerSample>();

    private float nextSampleTime;
    private int lastGateSignature;

    private struct PassengerSample
    {
        public string Signature;
        public float Since;
        public float LastLogged;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindAnyObjectByType<GatePassengerDiagnostics>() != null)
            return;

        GameObject diagnosticsObject =
            new GameObject("[Gate Passenger Diagnostics]");
        DontDestroyOnLoad(diagnosticsObject);
        diagnosticsObject.AddComponent<GatePassengerDiagnostics>();
    }

    private void Update()
    {
        if (Time.unscaledTime < nextSampleTime)
            return;

        nextSampleTime = Time.unscaledTime + SampleInterval;
        SampleGates();
        SamplePassengers();
    }

    private void SampleGates()
    {
        IReadOnlyList<PlacedBuilding> buildings = PlacedBuilding.ActiveBuildings;
        int gateCount = 0;
        int signature = 17;

        for (int i = 0; i < buildings.Count; i++)
        {
            PlacedBuilding building = buildings[i];
            if (building == null || building.Definition == null)
                continue;

            string displayName = building.Definition.displayName ?? string.Empty;
            string definitionId = building.Definition.id ?? string.Empty;
            if (displayName.IndexOf("gate", StringComparison.OrdinalIgnoreCase) < 0 &&
                definitionId.IndexOf("gate", StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            gateCount++;
            signature = unchecked(signature * 31 + building.GetEntityId().GetHashCode());
            signature = unchecked(signature * 31 + building.Origin.GetHashCode());
            signature = unchecked(signature * 31 + (int)building.EdgeDirection);
        }

        if (signature == lastGateSignature)
            return;

        lastGateSignature = signature;
        Debug.Log(
            $"[GatePassengerDiagnostics] Gate layout changed: gates={gateCount}, " +
            $"activeBuildings={buildings.Count}. " +
            "Passenger path/queue samples will include the current gate layout.");
    }

    private void SamplePassengers()
    {
        PassengerJourneyController[] passengers =
            FindObjectsByType<PassengerJourneyController>(FindObjectsSortMode.None);

        HashSet<string> activeIds = new HashSet<string>();

        for (int i = 0; i < passengers.Length; i++)
        {
            PassengerJourneyController passenger = passengers[i];
            if (passenger == null || !passenger.isActiveAndEnabled)
                continue;

            string id = passenger.GetEntityId().ToString();
            activeIds.Add(id);

            PedestrianMovementController movement =
                passenger.GetComponent<PedestrianMovementController>();
            InteractionController interactions =
                passenger.GetComponent<InteractionController>();

            if (movement == null)
                continue;

            string movementStatus = movement.MovementStatus ?? string.Empty;
            string queueStatus = interactions != null
                ? interactions.DebugQueueStatus
                : "No InteractionController";

            bool suspicious =
                movement.IsPathPending ||
                movementStatus.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                movementStatus.IndexOf("retry", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (queueStatus.IndexOf("WAITING", StringComparison.OrdinalIgnoreCase) >= 0 &&
                 !movement.IsMoving && !movement.IsPathPending);

            if (!suspicious)
            {
                passengerSamples.Remove(id);
                continue;
            }

            string signature =
                $"{passenger.CurrentStage}|{movementStatus}|{movement.IsMoving}|" +
                $"{movement.IsPathPending}|{movement.Destination}|{queueStatus}";

            if (!passengerSamples.TryGetValue(id, out PassengerSample sample) ||
                sample.Signature != signature)
            {
                sample = new PassengerSample
                {
                    Signature = signature,
                    Since = Time.unscaledTime,
                    LastLogged = -StuckLogInterval
                };
            }

            if (Time.unscaledTime - sample.Since >= StuckLogInterval &&
                Time.unscaledTime - sample.LastLogged >= StuckLogInterval)
            {
                SecurityAreaClassifier classifier =
                    FindAnyObjectByType<SecurityAreaClassifier>();
                GridManager grid = FindAnyObjectByType<GridManager>();

                string currentArea = "Unavailable";
                string destinationArea = "Unavailable";
                if (classifier != null && classifier.IsReady && grid != null)
                {
                    currentArea = classifier.GetArea(
                        grid.WorldToGrid(passenger.transform.position)).ToString();
                    destinationArea = classifier.GetArea(
                        grid.WorldToGrid(movement.Destination)).ToString();
                }

                Debug.LogWarning(
                    $"[GatePassengerDiagnostics] Passenger appears stuck for " +
                    $"{Time.unscaledTime - sample.Since:F1}s. " +
                    $"Passenger={passenger.name} (ID {id}), stage={passenger.CurrentStage}, " +
                    $"direction={passenger.Direction}, position={passenger.transform.position}, " +
                    $"destination={movement.Destination}, movement='{movementStatus}', " +
                    $"moving={movement.IsMoving}, pathPending={movement.IsPathPending}, " +
                    $"currentSecurityArea={currentArea}, destinationSecurityArea={destinationArea}, " +
                    $"queue='{queueStatus}'.",
                    passenger);

                sample.LastLogged = Time.unscaledTime;
            }

            passengerSamples[id] = sample;
        }

        if (passengerSamples.Count > 0)
        {
            List<string> staleIds = new List<string>();
            foreach (KeyValuePair<string, PassengerSample> entry in passengerSamples)
            {
                if (!activeIds.Contains(entry.Key))
                    staleIds.Add(entry.Key);
            }

            for (int i = 0; i < staleIds.Count; i++)
                passengerSamples.Remove(staleIds[i]);
        }
    }
}
