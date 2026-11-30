using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Opens the sliding panel of FenceGate1 when RoadTraffic vehicles approach
/// or pass through its detection area. Detection uses the existing
/// TrafficFollowing registry and does not require Rigidbody components,
/// trigger callbacks, or physics queries.
/// </summary>
[DefaultExecutionOrder(-10000)]
[DisallowMultipleComponent]
public sealed class AutomaticFenceGate : MonoBehaviour
{
    [Header("Sliding Panel")]
    [Tooltip("Distance to slide the panel along the gate's local X axis.")]
    [SerializeField] private float openLocalXOffset = 3f;

    [Min(0.01f)]
    [SerializeField] private float slideSpeed = 2.5f;

    [Header("Vehicle Access")]
    [Tooltip("Vehicle access groups permitted to open this gate. Empty means Public only.")]
    [SerializeField] private List<AccessGroup> allowedVehicleGroups =
        new List<AccessGroup>();

    [Header("Vehicle Detection")]
    [Min(0f)]
    [Tooltip("Real seconds an authorised vehicle must be stopped at the gate before it starts opening.")]
    [SerializeField] private float openingDelay = 2f;

    [Min(0f)]
    [Tooltip("Distance from the gate plane where the vehicle should stop. Increase for longer vehicles.")]
    [SerializeField] private float vehicleStoppingDistance = 3.5f;

    [Tooltip("Detection box size in this gate's local space. It covers both approach directions.")]
    [SerializeField] private Vector3 detectionBoxSize =
        new Vector3(8f, 4f, 12f);

    [Min(0f)]
    [Tooltip("Real seconds to keep the gate open after the last vehicle leaves the detection area.")]
    [SerializeField] private float holdOpenAfterClear = 3f;

    private static readonly HashSet<AutomaticFenceGate> ActiveGates =
        new HashSet<AutomaticFenceGate>();

    private Transform slidingPanel;
    private Vector3 closedLocalPosition;
    private Vector3 detectionBoxCenter;
    private float clearTimer;
    private float openingDelayRemaining;
    private bool initialized;

    public bool IsOpen { get; private set; }
    public bool IsPassageClear { get; private set; }
    public bool IsVehicleDetected { get; private set; }
    public bool IsAnyVehicleDetected { get; private set; }

    private void OnEnable()
    {
        ActiveGates.Add(this);
        openingDelayRemaining = Mathf.Max(0f, openingDelay);
    }

    private void OnDisable()
    {
        ActiveGates.Remove(this);
        IsOpen = false;
        IsPassageClear = false;
    }

    private void Awake()
    {
        openingDelayRemaining = Mathf.Max(0f, openingDelay);
        slidingPanel = FindSlidingPanel();

        if (slidingPanel == null)
        {
            Debug.LogError(
                "AutomaticFenceGate: Could not find child 'FenceGate'.",
                this);
            return;
        }

        BoxCollider prefabCollider = GetComponent<BoxCollider>();

        if (prefabCollider == null)
        {
            Debug.LogError(
                "AutomaticFenceGate: A BoxCollider is required to determine the prefab center.",
                this);
            return;
        }

        detectionBoxCenter = prefabCollider.center;
        closedLocalPosition = slidingPanel.localPosition;
        initialized = true;
    }

    /// <summary>
    /// Runs after vehicle Update movement but before TrafficFollowing stores
    /// the next frame's previous positions. This makes the swept detection
    /// reliable regardless of normal Update execution order.
    /// </summary>
    private void LateUpdate()
    {
        if (!initialized || slidingPanel == null)
            return;

        IsVehicleDetected =
            TrafficFollowing.IsAnyAuthorizedVehicleInsideOrCrossingBox(
                transform,
                detectionBoxCenter,
                detectionBoxSize,
                allowedVehicleGroups,
                out bool anyVehicleDetected);

        IsAnyVehicleDetected = anyVehicleDetected;

        bool authorisedVehicleStopped =
            IsVehicleDetected &&
            IsAnyAuthorizedVehicleStoppedAtGate(this);

        if (authorisedVehicleStopped)
        {
            openingDelayRemaining = Mathf.Max(
                0f,
                openingDelayRemaining - Time.unscaledDeltaTime);
        }
        else if (!IsVehicleDetected && !IsOpen)
        {
            // A vehicle that leaves before stopping does not leave a stale
            // opening request behind.
            openingDelayRemaining = Mathf.Max(0f, openingDelay);
        }

        if (IsVehicleDetected)
        {
            clearTimer = holdOpenAfterClear;
        }
        else
        {
            clearTimer = Mathf.Max(
                0f,
                clearTimer - Time.unscaledDeltaTime);
        }

        bool openingDelayElapsed = openingDelayRemaining <= 0.0001f;

        // Do not open for an unauthorised vehicle. If one follows an authorised
        // vehicle through an already-open gate, keep the panel open until the
        // detection area is clear to avoid closing on it.
        IsOpen = openingDelayElapsed &&
                 (IsVehicleDetected ||
                  (IsOpen && IsAnyVehicleDetected) ||
                  clearTimer > 0f);

        if (!IsOpen && !IsAnyVehicleDetected)
            openingDelayRemaining = Mathf.Max(0f, openingDelay);

        Vector3 targetLocalPosition = closedLocalPosition;

        if (IsOpen)
            targetLocalPosition.x += openLocalXOffset;

        float movementThisFrame =
            Mathf.Max(0.01f, slideSpeed) * Time.unscaledDeltaTime;

        slidingPanel.localPosition = Vector3.MoveTowards(
            slidingPanel.localPosition,
            targetLocalPosition,
            movementThisFrame);

        float requiredOpening = Mathf.Abs(openLocalXOffset) * 0.9f;
        IsPassageClear = IsOpen &&
            Mathf.Abs(slidingPanel.localPosition.x - closedLocalPosition.x) >=
            requiredOpening;
    }

    /// <summary>
    /// Returns a safe speed cap for a vehicle approaching any closed gate.
    /// Vehicles of every access group stop; only an authorised vehicle that
    /// has stopped at the line can start the gate's opening-delay countdown.
    /// </summary>
    public static float GetVehicleApproachSpeedLimit(
        Transform vehicle,
        float braking)
    {
        if (vehicle == null)
            return float.PositiveInfinity;

        float speedLimit = float.PositiveInfinity;

        foreach (AutomaticFenceGate gate in ActiveGates)
        {
            if (gate == null || !gate.isActiveAndEnabled ||
                !gate.initialized || gate.IsPassageClear ||
                !gate.TryGetVehicleApproachDistance(vehicle, out float distance))
            {
                continue;
            }

            float availableBrakingDistance = Mathf.Max(
                0f,
                distance - gate.vehicleStoppingDistance);

            float safeSpeed = Mathf.Sqrt(
                2f * Mathf.Max(0.1f, braking) * availableBrakingDistance);

            speedLimit = Mathf.Min(speedLimit, safeSpeed);
        }

        return speedLimit;
    }

    internal bool IsVehicleAuthorized(VehicleAccessProfile profile)
    {
        return profile != null
            ? profile.HasAnyAccessGroup(allowedVehicleGroups)
            : VehicleAccessProfile.IsPublicAllowed(allowedVehicleGroups);
    }

    internal bool IsVehicleAtStopLine(Transform vehicle)
    {
        return vehicle != null &&
               TryGetVehicleApproachDistance(vehicle, out float distance) &&
               Mathf.Abs(distance - vehicleStoppingDistance) <= 0.9f;
    }

    private bool TryGetVehicleApproachDistance(
        Transform vehicle,
        out float distance)
    {
        distance = 0f;
        if (vehicle == null)
            return false;

        Vector3 localPosition =
            transform.InverseTransformPoint(vehicle.position);
        Vector3 localForward =
            transform.InverseTransformDirection(vehicle.forward);

        if (Mathf.Abs(localPosition.x - detectionBoxCenter.x) >
                detectionBoxSize.x * 0.5f ||
            Mathf.Abs(localPosition.y - detectionBoxCenter.y) >
                detectionBoxSize.y * 0.5f)
        {
            return false;
        }

        float signedDistance = localPosition.z - detectionBoxCenter.z;
        bool approachingFromPositiveZ =
            signedDistance > 0f && localForward.z < -0.25f;
        bool approachingFromNegativeZ =
            signedDistance < 0f && localForward.z > 0.25f;

        if (!approachingFromPositiveZ && !approachingFromNegativeZ)
            return false;

        distance = Mathf.Abs(signedDistance);
        return distance <= detectionBoxSize.z * 0.5f;
    }

    public static bool IsAnyAuthorizedVehicleStoppedAtGate(
        AutomaticFenceGate gate)
    {
        if (gate == null)
            return false;

        foreach (TrafficFollowing vehicle in TrafficFollowing.ActiveVehiclesForGate)
        {
            if (vehicle == null || !vehicle.isActiveAndEnabled ||
                vehicle.CurrentSpeed > 0.05f ||
                !gate.IsVehicleAuthorized(vehicle.AccessProfile) ||
                !gate.IsVehicleAtStopLine(vehicle.transform))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private Transform FindSlidingPanel()
    {
        Transform[] childTransforms =
            GetComponentsInChildren<Transform>(true);

        for (int i = 0; i < childTransforms.Length; i++)
        {
            if (childTransforms[i] != transform &&
                childTransforms[i].name == "FenceGate")
            {
                return childTransforms[i];
            }
        }

        return null;
    }

    private void OnDrawGizmosSelected()
    {
        Matrix4x4 previousMatrix = Gizmos.matrix;

        Gizmos.matrix = transform.localToWorldMatrix;

        BoxCollider prefabCollider = GetComponent<BoxCollider>();
        Vector3 gizmoCenter = prefabCollider != null
            ? prefabCollider.center
            : Vector3.zero;

        Gizmos.DrawWireCube(gizmoCenter, detectionBoxSize);

        Gizmos.matrix = previousMatrix;
    }

    private void OnValidate()
    {
        if (allowedVehicleGroups == null)
            allowedVehicleGroups = new List<AccessGroup>();

        allowedVehicleGroups.RemoveAll(group => group == null);
        detectionBoxSize.x = Mathf.Max(0.1f, detectionBoxSize.x);
        detectionBoxSize.y = Mathf.Max(0.1f, detectionBoxSize.y);
        detectionBoxSize.z = Mathf.Max(0.1f, detectionBoxSize.z);
        slideSpeed = Mathf.Max(0.01f, slideSpeed);
        holdOpenAfterClear = Mathf.Max(0f, holdOpenAfterClear);
        openingDelay = Mathf.Max(0f, openingDelay);
        vehicleStoppingDistance = Mathf.Max(0.1f, vehicleStoppingDistance);
    }
}
