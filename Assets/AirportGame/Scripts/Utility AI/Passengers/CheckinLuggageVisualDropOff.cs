using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Creates lightweight, static suitcase visuals at a check-in drop-off point.
/// The passenger journey and baggage manifest remain the authoritative data.
/// </summary>
[DisallowMultipleComponent]
public sealed class CheckinLuggageVisualDropOff : MonoBehaviour
{
    private const int MaxInactivePerPrefab = 128;

    [Header("Visual")]
    [SerializeField] private GameObject suitcasePrefab;

    [Header("Platform Layout")]
    [Min(0.1f)]
    [SerializeField] private float platformWidth = 1.2f;
    [Min(0.1f)]
    [SerializeField] private float platformDepth = 0.8f;
    [Min(0.05f)]
    [SerializeField] private float suitcaseSpacing = 0.3f;
    [Min(0.05f)]
    [SerializeField] private float suitcaseHeight = 0.22f;
    [Range(0f, 25f)]
    [SerializeField] private float randomYawDegrees = 12f;

    private readonly HashSet<int> spawnedPassengerIds = new HashSet<int>();
    private readonly List<GameObject> activeSuitcases = new List<GameObject>();

    private static readonly Dictionary<GameObject, Stack<GameObject>> pools =
        new Dictionary<GameObject, Stack<GameObject>>();

    private static Transform poolRoot;
    private bool warnedMissingPrefab;

    public int VisibleSuitcaseCount => activeSuitcases.Count;

    /// <summary>
    /// Spawns one suitcase per passenger handover. Repeated completion
    /// notifications for the same passenger are ignored.
    /// </summary>
    public bool TrySpawnForPassenger(AirlinePassengerAgent passenger)
    {
        if (passenger == null || suitcasePrefab == null)
        {
            if (!warnedMissingPrefab && suitcasePrefab == null)
            {
                warnedMissingPrefab = true;
                Debug.LogWarning(
                    $"{name}: Assign a suitcase visual prefab to " +
                    $"{nameof(CheckinLuggageVisualDropOff)}.",
                    this);
            }

            return false;
        }

        int passengerId = passenger.GetInstanceID();
        if (spawnedPassengerIds.Contains(passengerId))
            return true;

        int index = activeSuitcases.Count;
        int columns = Mathf.Max(
            1,
            Mathf.FloorToInt(platformWidth / suitcaseSpacing));
        int rows = Mathf.Max(
            1,
            Mathf.FloorToInt(platformDepth / suitcaseSpacing));
        int slotsPerLayer = columns * rows;

        int layer = index / slotsPerLayer;
        int slotOnLayer = index % slotsPerLayer;
        int column = slotOnLayer % columns;
        int row = slotOnLayer / columns;

        float usedWidth = (columns - 1) * suitcaseSpacing;
        float usedDepth = (rows - 1) * suitcaseSpacing;
        float localX = column * suitcaseSpacing - usedWidth * 0.5f;
        float localZ = row * suitcaseSpacing - usedDepth * 0.5f;
        float localY = layer * suitcaseHeight;

        Vector3 position = transform.TransformPoint(
            new Vector3(localX, localY, localZ));

        float yaw = randomYawDegrees > 0f
            ? Random.Range(-randomYawDegrees, randomYawDegrees)
            : 0f;
        Quaternion rotation =
            transform.rotation * Quaternion.Euler(0f, yaw, 0f);

        GameObject suitcase = Acquire(suitcasePrefab, position, rotation);
        if (suitcase == null)
            return false;

        suitcase.transform.SetParent(transform, true);
        suitcase.SetActive(true);

        activeSuitcases.Add(suitcase);
        spawnedPassengerIds.Add(passengerId);
        return true;
    }

    /// <summary>
    /// Returns visuals to the bounded pool and clears this platform.
    /// Intended for later baggage-transfer integration or building teardown.
    /// </summary>
    public void ClearVisuals()
    {
        for (int i = 0; i < activeSuitcases.Count; i++)
            Release(suitcasePrefab, activeSuitcases[i]);

        activeSuitcases.Clear();
        spawnedPassengerIds.Clear();
    }

    private void OnDestroy()
    {
        ClearVisuals();
    }

    private static GameObject Acquire(
        GameObject prefab,
        Vector3 position,
        Quaternion rotation)
    {
        if (pools.TryGetValue(prefab, out Stack<GameObject> pool))
        {
            while (pool.Count > 0)
            {
                GameObject pooled = pool.Pop();
                if (pooled == null)
                    continue;

                pooled.transform.SetParent(null, false);
                pooled.transform.SetPositionAndRotation(position, rotation);
                return pooled;
            }
        }

        return Instantiate(prefab, position, rotation);
    }

    private static void Release(GameObject prefab, GameObject instance)
    {
        if (instance == null)
            return;

        if (prefab == null)
        {
            Destroy(instance);
            return;
        }

        if (!pools.TryGetValue(prefab, out Stack<GameObject> pool))
        {
            pool = new Stack<GameObject>();
            pools.Add(prefab, pool);
        }

        if (pool.Count >= MaxInactivePerPrefab)
        {
            Destroy(instance);
            return;
        }

        if (poolRoot == null)
        {
            GameObject root = new GameObject("Check-in Luggage Visual Pool");
            DontDestroyOnLoad(root);
            poolRoot = root.transform;
        }

        instance.SetActive(false);
        instance.transform.SetParent(poolRoot, false);
        pool.Push(instance);
    }
}
