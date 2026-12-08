/// <summary>
/// Public dispatch entry point for airport cleaning requests.
/// FIFO scheduling and vehicle availability remain managed by
/// AircraftCleaningVehicleController until its queue is migrated here.
/// </summary>
public static class AirportCleaningVehicleDispatcher
{
    public static bool RequestCleaning(AircraftTurnaroundController aircraft)
    {
        return AircraftCleaningVehicleController.RequestCleaning(aircraft);
    }
}
