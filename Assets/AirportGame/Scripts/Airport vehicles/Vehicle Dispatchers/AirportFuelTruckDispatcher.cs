using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Owns FIFO scheduling and truck selection for airport refuelling.
/// Each truck controller retains its own assigned-job queue and refilling logic.
/// </summary>
public static class AirportFuelTruckDispatcher
{
    private static readonly List<AirportFuelTruckController> trucks =
        new List<AirportFuelTruckController>();

    private static readonly Queue<AircraftTurnaroundController> requests =
        new Queue<AircraftTurnaroundController>();

    private static readonly HashSet<AircraftTurnaroundController> requestedAircraft =
        new HashSet<AircraftTurnaroundController>();

    private static bool processing;

    public static int ActiveTruckCount => trucks.Count;
    public static int PendingRequestCount => requests.Count;

    public static int CurrentlyRefuellingAircraftCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < trucks.Count; i++)
            {
                AirportFuelTruckController truck = trucks[i];
                if (truck != null && truck.IsCurrentlyRefuelling)
                    count++;
            }
            return count;
        }
    }

    public static bool IsAircraftBeingRefuelled(
        AircraftTurnaroundController aircraft)
    {
        if (aircraft == null)
            return false;

        for (int i = 0; i < trucks.Count; i++)
        {
            AirportFuelTruckController truck = trucks[i];
            if (truck != null && truck.IsRefuellingAircraft(aircraft))
                return true;
        }

        return false;
    }

    public static bool RequestRefuelling(AircraftTurnaroundController aircraft)
    {
        if (aircraft == null)
            return false;

        if (!requestedAircraft.Add(aircraft))
            return true;

        requests.Enqueue(aircraft);
        ProcessQueue();
        return true;
    }

    public static void RegisterTruck(AirportFuelTruckController truck)
    {
        if (truck == null || trucks.Contains(truck))
            return;

        trucks.Add(truck);
        ProcessQueue();
    }

    public static void UnregisterTruck(AirportFuelTruckController truck)
    {
        if (truck == null)
            return;

        trucks.Remove(truck);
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
        if (processing)
            return;

        processing = true;
        try
        {
            while (requests.Count > 0)
            {
                AircraftTurnaroundController aircraft = requests.Peek();
                if (aircraft == null)
                {
                    requests.Dequeue();
                    continue;
                }

                AirportFuelTruckController selected = null;
                float bestDistance = float.PositiveInfinity;

                for (int i = trucks.Count - 1; i >= 0; i--)
                {
                    AirportFuelTruckController truck = trucks[i];
                    if (truck == null || !truck.isActiveAndEnabled)
                    {
                        trucks.RemoveAt(i);
                        continue;
                    }

                    if (!truck.CanAcceptDispatch)
                        continue;

                    float distance =
                        (truck.transform.position - aircraft.transform.position).sqrMagnitude;
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        selected = truck;
                    }
                }

                if (selected == null)
                    return;

                requests.Dequeue();
                if (!selected.TryQueueRefuelling(aircraft))
                {
                    requestedAircraft.Remove(aircraft);
                    aircraft.CancelExternalFueling();
                }
            }
        }
        finally
        {
            processing = false;
        }
    }
}
