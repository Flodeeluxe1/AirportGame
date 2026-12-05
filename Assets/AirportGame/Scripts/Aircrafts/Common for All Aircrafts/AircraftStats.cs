using UnityEngine;
using UnityEngine.Serialization;

[DisallowMultipleComponent]
public class AircraftStats : MonoBehaviour
{
    [Header("Aircraft Operation")]
    [SerializeField]
    private FlightOperationType operationType = FlightOperationType.None;

    public FlightOperationType OperationType => operationType;

    [Header("Passenger Capacity")]
    [Min(0)]
    public int maxPassengers;

    [SerializeField, Min(0)]
    private int incomingPassengers;

    [SerializeField, Min(0)]
    private int outgoingPassengers;

    [Header("Taxi Speed (knots)")]
    [Min(0f)]
    public float maxTaxiSpeed = 15f;

    [SerializeField, Min(0f)]
    private float currentTaxiSpeed;

    [Header("Cargo Capacity (packages)")]
    [Min(0)]
    public int maxCargo = 20;

    [Header("Commercial Cargo Status")]
    [SerializeField, Min(0)]
    private int incomingCommercialCargo;

    [FormerlySerializedAs("incomingCargo")]
    [SerializeField, Min(0)]
    private int incomingPassengerBaggage;

    [FormerlySerializedAs("outgoingCargo")]
    [SerializeField, Min(0)]
    private int outgoingCommercialCargo;

    public int IncomingPassengers => incomingPassengers;
    public int OutgoingPassengers => outgoingPassengers;
    public float CurrentTaxiSpeed => currentTaxiSpeed;
    public int IncomingCommercialCargo => incomingCommercialCargo;
    public int IncomingPassengerBaggage => incomingPassengerBaggage;
    public int OutgoingCommercialCargo => outgoingCommercialCargo;
    public int TotalCommercialCargo =>
        incomingCommercialCargo + outgoingCommercialCargo;

    public void SetIncomingPassengers(int count)
    {
        incomingPassengers = Mathf.Clamp(count, 0, maxPassengers);
    }

    public void SetOutgoingPassengers(int count)
    {
        outgoingPassengers = Mathf.Clamp(count, 0, maxPassengers);
    }

    public void SetCurrentTaxiSpeed(float speedKnots)
    {
        currentTaxiSpeed = Mathf.Clamp(speedKnots, 0f, maxTaxiSpeed);
    }

    public void SetIncomingCommercialCargo(int count)
    {
        incomingCommercialCargo = Mathf.Max(0, count);
    }

    public void SetIncomingPassengerBaggage(int count)
    {
        incomingPassengerBaggage = Mathf.Max(0, count);
    }

    public void SetOutgoingCommercialCargo(int count)
    {
        outgoingCommercialCargo = Mathf.Max(0, count);
    }

    public bool HasCargoCapacityFor(int additionalPackages)
    {
        return additionalPackages >= 0 &&
               TotalCommercialCargo + additionalPackages <= maxCargo;
    }
}