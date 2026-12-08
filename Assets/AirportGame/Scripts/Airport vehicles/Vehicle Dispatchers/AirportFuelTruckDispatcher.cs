/// <summary>
/// Public dispatch entry point for airport fuel-truck requests.
/// FIFO scheduling and truck selection remain managed by
/// AirportFuelTruckController until its queue is migrated here.
/// </summary>
public static class AirportFuelTruckDispatcher
{
    public static bool RequestRefuelling(AircraftTurnaroundController aircraft)
    {
        return AirportFuelTruckController.RequestRefuelling(aircraft);
    }
}
