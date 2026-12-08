using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Owns FIFO scheduling for airport cleaning vehicles. Vehicles remain
/// unavailable until they have returned home and disposed of their waste.
/// </summary>
public static class AirportCleaningVehicleDispatcher
{
    private static readonly List<AircraftCleaningVehicleController> vehicles =
        new List<AircraftCleaningVehicleController>();

    private static readonly Queue<AircraftTurnaroundController> requests =
        new Queue<AircraftTurnaroundController>();

    private static readonly HashSet<AircraftTurnaroundController> requestedAircraft =
        new HashSet<AircraftTurnaroundController>();

    public static bool RequestCleaning(AircraftTurnaroundController aircraft)
    {
        if (aircraft == null)
            return false;

        if (!requestedAircraft.Add(aircraft))
            return true;

        requests.Enqueue(aircraft);
        ProcessQueue();
        return true;
    }

    public static void RegisterVehicle(AircraftCleaningVehicleController vehicle)
    {
        if (vehicle == null || vehicles.Contains(vehicle))
            return;

        vehicles.Add(vehicle);
        ProcessQueue();
    }

    public static void UnregisterVehicle(AircraftCleaningVehicleController vehicle)
    {
        if (vehicle == null)
            return;

        vehicles.Remove(vehicle);
        ProcessQueue();
    }

    public static void CompleteRequest(AircraftTurnaroundController aircraft)
    {
        if (aircraft == null)
            return;

        requestedAircraft.Remove(aircraft);
        ProcessQueue();
    }

    public static void ProcessQueue()
    {
        while (requests.Count > 0)
        {
            AircraftTurnaroundController aircraft = requests.Peek();
            if (aircraft == null)
            {
                requests.Dequeue();
                continue;
            }

            AircraftCleaningVehicleController selected = null;
            float bestDistance = float.PositiveInfinity;

            for (int i = vehicles.Count - 1; i >= 0; i--)
            {
                AircraftCleaningVehicleController vehicle = vehicles[i];
                if (vehicle == null || !vehicle.isActiveAndEnabled)
                {
                    vehicles.RemoveAt(i);
                    continue;
                }

                if (!vehicle.CanAcceptCleaningJob)
                    continue;

                float distance =
                    (vehicle.transform.position - aircraft.transform.position).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    selected = vehicle;
                }
            }

            if (selected == null)
                return;

            requests.Dequeue();
            if (!selected.TryBeginCleaningJob(aircraft))
            {
                requestedAircraft.Remove(aircraft);
                aircraft.CancelExternalCleaning();
            }
        }
    }
}
