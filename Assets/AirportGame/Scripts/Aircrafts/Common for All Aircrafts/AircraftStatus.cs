using UnityEngine;

[DisallowMultipleComponent]
public class AircraftStatus : MonoBehaviour
{
    public static event System.Action<AircraftStatus> StatusChanged;

    private AircraftFlightIdentity flightIdentity;
    private Vector3 groundColliderCenter;
    private Vector3 groundColliderSize;
    private bool hasGroundColliderGeometry;
    private bool groundHeightLocked;
    private float lockedGroundBottomY;

    private BoxCollider aircraftBoundsCollider;
    private GridManager obstacleGridManager;
    private GridSurface obstacleGridSurface;
    private bool hasRegisteredVehicleObstacle;
    private Vector2Int registeredObstacleOrigin;
    private int registeredObstacleWidth;
    private int registeredObstacleDepth;

    public bool IsGroundHeightLocked => groundHeightLocked;

    private void Awake()
    {
        flightIdentity = GetComponent<AircraftFlightIdentity>();

        // Cache the collider's local geometry once. Its world-space bottom
        // can then be calculated cheaply as the aircraft rotates.
        aircraftBoundsCollider = GetComponent<BoxCollider>();
        if (aircraftBoundsCollider != null)
        {
            groundColliderCenter = aircraftBoundsCollider.center;
            groundColliderSize = aircraftBoundsCollider.size;
            hasGroundColliderGeometry = true;
        }

        obstacleGridManager = FindAnyObjectByType<GridManager>();
        obstacleGridSurface = FindAnyObjectByType<GridSurface>();
    }

    private void OnEnable()
    {
        SynchronizeGroundVehicleObstacle();
    }

    private void OnDisable()
    {
        ReleaseGroundVehicleObstacle();
    }

    private void OnDestroy()
    {
        ReleaseGroundVehicleObstacle();
    }

    private void LateUpdate()
    {
        if (groundHeightLocked)
            ApplyGroundHeightLock();

        // Taxiing aircraft move through the airport. Refresh their occupied
        // grid cells only when the collider crosses a cell boundary.
        if (IsTaxiing)
            SynchronizeGroundVehicleObstacle();
    }

    private void ApplyGroundHeightLock()
    {
        Vector3 worldCenter = transform.TransformPoint(groundColliderCenter);
        Vector3 halfSize = groundColliderSize * 0.5f;

        Vector3 halfAxisX =
            transform.TransformVector(Vector3.right * halfSize.x);
        Vector3 halfAxisY =
            transform.TransformVector(Vector3.up * halfSize.y);
        Vector3 halfAxisZ =
            transform.TransformVector(Vector3.forward * halfSize.z);

        float currentBottomY = worldCenter.y -
            Mathf.Abs(halfAxisX.y) -
            Mathf.Abs(halfAxisY.y) -
            Mathf.Abs(halfAxisZ.y);

        if (float.IsNaN(currentBottomY) ||
            float.IsInfinity(currentBottomY))
        {
            return;
        }

        Vector3 position = transform.position;
        position.y += lockedGroundBottomY - currentBottomY;

        if (float.IsNaN(position.y) || float.IsInfinity(position.y))
            return;

        transform.position = position;
    }

    public void ReleaseGroundHeightLock()
    {
        groundHeightLocked = false;
    }

    private void NotifyStatusChanged()
    {
        SynchronizeGroundVehicleObstacle();
        StatusChanged?.Invoke(this);

        if (flightIdentity != null)
            flightIdentity.NotifyAircraftChanged();
    }

    private void SynchronizeGroundVehicleObstacle()
    {
        if (!isActiveAndEnabled ||
            (!IsParked && !IsTaxiing) ||
            aircraftBoundsCollider == null)
        {
            ReleaseGroundVehicleObstacle();
            return;
        }

        if (obstacleGridManager == null)
            obstacleGridManager = FindAnyObjectByType<GridManager>();

        if (obstacleGridSurface == null)
            obstacleGridSurface = FindAnyObjectByType<GridSurface>();

        if (obstacleGridManager == null || obstacleGridSurface == null)
            return;

        Bounds bounds = aircraftBoundsCollider.bounds;
        Vector2Int minCell = obstacleGridManager.WorldToGrid(
            new Vector3(bounds.min.x, transform.position.y, bounds.min.z));
        Vector3 gridLocalMax = bounds.max - obstacleGridManager.transform.position;
        Vector2Int maxCell = new Vector2Int(
            Mathf.CeilToInt(gridLocalMax.x / obstacleGridManager.CellSize) - 1,
            Mathf.CeilToInt(gridLocalMax.z / obstacleGridManager.CellSize) - 1);

        int width = maxCell.x - minCell.x + 1;
        int depth = maxCell.y - minCell.y + 1;

        if (width <= 0 || depth <= 0)
            return;

        if (hasRegisteredVehicleObstacle &&
            registeredObstacleOrigin == minCell &&
            registeredObstacleWidth == width &&
            registeredObstacleDepth == depth)
        {
            return;
        }

        obstacleGridSurface.SetDynamicObstacleArea(
            minCell,
            width,
            depth,
            gameObject);

        registeredObstacleOrigin = minCell;
        registeredObstacleWidth = width;
        registeredObstacleDepth = depth;
        hasRegisteredVehicleObstacle = true;
    }

    private void ReleaseGroundVehicleObstacle()
    {
        if (obstacleGridSurface != null && hasRegisteredVehicleObstacle)
            obstacleGridSurface.ReleaseDynamicObstacleOwner(gameObject);

        hasRegisteredVehicleObstacle = false;
        registeredObstacleWidth = 0;
        registeredObstacleDepth = 0;
    }

    public bool IsTaxiing { get; private set; }
    public bool IsParked { get; private set; }
    public bool IsFlying { get; private set; }

    public bool HasCompletedLanding { get; private set; }

    public float CurrentSpeedKnots { get; private set; }

    public const float WorldUnitsPerSecondPerKnot = 0.15f;

    public static float KnotsToWorldSpeed(float knots)
    {
        return Mathf.Max(0f, knots) * WorldUnitsPerSecondPerKnot;
    }

    public static float WorldSpeedToKnots(float worldSpeed)
    {
        return Mathf.Max(0f, worldSpeed) / WorldUnitsPerSecondPerKnot;
    }

    public void SetTaxiing(bool value)
    {
        bool changed = IsTaxiing != value ||
                       (value && (IsParked || IsFlying));

        IsTaxiing = value;

        if (value)
        {
            IsParked = false;
            IsFlying = false;
        }
        else
        {
            AircraftStats stats = GetComponent<AircraftStats>();
            if (stats != null)
                stats.SetCurrentTaxiSpeed(0f);
        }

        if (changed)
            NotifyStatusChanged();
    }

    public void SetParked(bool value)
    {
        bool changed = IsParked != value ||
                       (value && (IsTaxiing || IsFlying));

        IsParked = value;

        if (value)
        {
            IsTaxiing = false;
            IsFlying = false;
            CurrentSpeedKnots = 0f;

            AircraftStats stats = GetComponent<AircraftStats>();
            if (stats != null)
                stats.SetCurrentTaxiSpeed(0f);
        }

        if (changed)
            NotifyStatusChanged();
    }

    public void SetFlying(bool value)
    {
        if (value)
            ReleaseGroundHeightLock();

        bool changed = IsFlying != value ||
                       (value && (IsTaxiing || IsParked));

        IsFlying = value;

        if (value)
        {
            IsTaxiing = false;
            IsParked = false;
        }

        if (changed)
            NotifyStatusChanged();
    }

    public void SetCurrentSpeedKnots(float speed)
    {
        CurrentSpeedKnots = Mathf.Max(0f, speed);

        if (IsTaxiing)
        {
            AircraftStats stats = GetComponent<AircraftStats>();
            if (stats != null)
                stats.SetCurrentTaxiSpeed(CurrentSpeedKnots);
        }
    }

    public void ResetForTrainingLesson()
    {
        bool changed = IsTaxiing || !IsParked || IsFlying ||
                       HasCompletedLanding;

        IsTaxiing = false;
        IsParked = true;
        IsFlying = false;
        HasCompletedLanding = false;
        CurrentSpeedKnots = 0f;

        AircraftStats stats = GetComponent<AircraftStats>();
        if (stats != null)
            stats.SetCurrentTaxiSpeed(0f);

        if (changed)
            NotifyStatusChanged();
    }

    public void ResetForReturnFlight(float currentSpeedKnots)
    {
        bool changed = IsTaxiing || IsParked || !IsFlying || HasCompletedLanding;
        IsTaxiing = false;
        IsParked = false;
        IsFlying = true;
        HasCompletedLanding = false;
        ReleaseGroundHeightLock();
        CurrentSpeedKnots = Mathf.Max(0f, currentSpeedKnots);

        AircraftStats stats = GetComponent<AircraftStats>();
        if (stats != null)
            stats.SetCurrentTaxiSpeed(0f);

        if (changed)
            NotifyStatusChanged();
    }

    public void MarkLandingComplete()
    {
        if (HasCompletedLanding)
            return;

        HasCompletedLanding = true;
        NotifyStatusChanged();
    }

    public void LockGroundHeight(float groundSurfaceY)
    {
        if (groundHeightLocked ||
            !hasGroundColliderGeometry ||
            float.IsNaN(groundSurfaceY) ||
            float.IsInfinity(groundSurfaceY))
        {
            return;
        }

        lockedGroundBottomY = groundSurfaceY;
        groundHeightLocked = true;
        ApplyGroundHeightLock();
    }

}