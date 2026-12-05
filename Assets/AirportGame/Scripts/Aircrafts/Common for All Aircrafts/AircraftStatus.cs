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

    public bool IsGroundHeightLocked => groundHeightLocked;

    private void Awake()
    {
        flightIdentity = GetComponent<AircraftFlightIdentity>();

        // Cache the collider's local geometry once. Its world-space bottom
        // can then be calculated cheaply as the aircraft rotates.
        BoxCollider groundCollider = GetComponent<BoxCollider>();
        if (groundCollider != null)
        {
            groundColliderCenter = groundCollider.center;
            groundColliderSize = groundCollider.size;
            hasGroundColliderGeometry = true;
        }
    }

    private void LateUpdate()
    {
        if (groundHeightLocked)
            ApplyGroundHeightLock();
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
        StatusChanged?.Invoke(this);

        if (flightIdentity != null)
            flightIdentity.NotifyAircraftChanged();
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

    public void MarkLandingComplete(float groundSurfaceY)
    {
        MarkLandingComplete();
        LockGroundHeight(groundSurfaceY);
    }
}