using UnityEngine;

[DisallowMultipleComponent]
public class PassengerBusDepotSmallSpawner : MonoBehaviour
{
    [Header("Passenger Bus")]
    [SerializeField] private GameObject passengerBusPrefab;

    private GameObject spawnedPassengerBus;

    public GameObject SpawnedPassengerBus => spawnedPassengerBus;

    private void Start()
    {
        SpawnPassengerBus();
    }

    private void SpawnPassengerBus()
    {
        if (passengerBusPrefab == null)
        {
            Debug.LogError(
                "PassengerBusDepotSmallSpawner: Passenger bus prefab is not assigned.",
                this
            );
            return;
        }

        // Use the depot's position and forward direction as the bus spawn pose.
        spawnedPassengerBus = Instantiate(
            passengerBusPrefab,
            transform.position,
            transform.rotation
        );

        spawnedPassengerBus.name = passengerBusPrefab.name;

        // The bus collider is the ground reference, not the prefab pivot.
        // Move the root so the collider's lowest world point rests on the depot's ground height.
        Collider busCollider = spawnedPassengerBus.GetComponent<Collider>();

        if (busCollider == null)
            busCollider = spawnedPassengerBus.GetComponentInChildren<Collider>();

        if (busCollider == null)
        {
            Debug.LogError(
                "PassengerBusDepotSmallSpawner: The passenger bus prefab has no collider.",
                spawnedPassengerBus
            );
            return;
        }

        float groundHeight = transform.position.y;
        float colliderBottom = busCollider.bounds.min.y;
        float verticalCorrection = groundHeight - colliderBottom;

        spawnedPassengerBus.transform.position +=
            Vector3.up * verticalCorrection;

        AirportPassengerBusController busController =
            spawnedPassengerBus.GetComponent<AirportPassengerBusController>();
        if (busController != null)
            busController.SetHomeSpawnPoint(transform);
    }
}
