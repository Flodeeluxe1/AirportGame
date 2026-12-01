using System.Collections.Generic;
using UnityEngine;

public class AircraftTaxiTrafficFollowing : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    private static readonly List<AircraftTaxiTrafficFollowing> activeAircraft =
        new List<AircraftTaxiTrafficFollowing>();

    private readonly List<Vector2Int> plannedTaxiRoute =
        new List<Vector2Int>();

    public static IReadOnlyList<AircraftTaxiTrafficFollowing> ActiveAircraft =>
        activeAircraft;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetActiveAircraft()
    {
        activeAircraft.Clear();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void RebuildActiveAircraftRegistry()
    {
        activeAircraft.Clear();

        AircraftTaxiTrafficFollowing[] foundAircraft =
            FindObjectsByType<AircraftTaxiTrafficFollowing>();

        for (int i = 0; i < foundAircraft.Length; i++)
            RegisterActiveAircraft(foundAircraft[i]);
    }

    public static void RegisterActiveAircraft(
        AircraftTaxiTrafficFollowing aircraft)
    {
        if (aircraft == null || !aircraft.isActiveAndEnabled)
            return;

        for (int i = activeAircraft.Count - 1; i >= 0; i--)
        {
            if (activeAircraft[i] == null)
                activeAircraft.RemoveAt(i);
        }

        if (!activeAircraft.Contains(aircraft))
            activeAircraft.Add(aircraft);
    }

    public static void UnregisterActiveAircraft(
        AircraftTaxiTrafficFollowing aircraft)
    {
        if (aircraft != null)
            activeAircraft.Remove(aircraft);
    }

    public IReadOnlyList<Vector2Int> PlannedTaxiRoute => plannedTaxiRoute;

    public void SetPlannedTaxiRoute(IReadOnlyList<Vector2Int> route)
    {
        plannedTaxiRoute.Clear();

        if (route == null)
            return;

        for (int i = 0; i < route.Count; i++)
            plannedTaxiRoute.Add(route[i]);
    }

    public void ClearPlannedTaxiRoute()
    {
        plannedTaxiRoute.Clear();
    }

    private void OnEnable()
    {
        RegisterActiveAircraft(this);
    }
    [Header("Route Matching")]
    [Min(0.1f)]
    [Tooltip("Maximum lateral distance from a shared directed taxi route segment for an aircraft to be considered on that route.")]
    [SerializeField] private float routeMatchTolerance = 2f;

    [Header("Following Distance")]
    [Min(0.1f)]
    [Tooltip("Additional nose-to-tail safety gap after accounting for both aircraft BoxColliders.")]
    [SerializeField] private float safeFollowingDistance = 3f;

    [Header("Speed Adjustment")]
    [Min(0.01f)]
    [SerializeField] private float acceleration = 1.5f;

    [Min(0.01f)]
    [SerializeField] private float braking = 3f;

    [Header("Traffic Debug (Inspector)")]
    [SerializeField] private float debugCurrentSpeed;
    [SerializeField] private string debugBlockingAircraft = "None";
    [SerializeField] private float debugBlockingDistance;
    [SerializeField] private string debugTrafficDecision = "Not tested";
    [SerializeField] private string debugATCClearance = "Not requested";
    [SerializeField] private Vector2Int debugCurrentGridCell;

    private GridManager gridManager;

    [SerializeField] private string debugRouteMatch = "Not evaluated";
    [SerializeField] private float debugFollowingGap;
    [SerializeField] private string debugFollowingAircraft = "None";

    private AircraftStatus aircraftStatus;
    private BoxCollider aircraftCollider;

    private void Awake()
    {
        aircraftStatus = GetComponent<AircraftStatus>();
        aircraftCollider = GetComponent<BoxCollider>();
        if (aircraftCollider == null)
            aircraftCollider = GetComponentInChildren<BoxCollider>(true);

        gridManager = FindAnyObjectByType<GridManager>();
        UpdateDebugGridCell();
    }

    private void Update()
    {
        UpdateDebugGridCell();
    }

    private void UpdateDebugGridCell()
    {
        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (gridManager != null)
            debugCurrentGridCell = gridManager.WorldToGrid(transform.position);
    }

    private void CorrectATCHoldOvershoot(Vector3 holdPosition)
    {
        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (gridManager == null || plannedTaxiRoute.Count < 2)
            return;

        Vector2Int holdCell = gridManager.WorldToGrid(holdPosition);
        int holdRouteIndex = -1;

        for (int i = 1; i < plannedTaxiRoute.Count; i++)
        {
            if (plannedTaxiRoute[i] == holdCell)
            {
                holdRouteIndex = i;
                break;
            }
        }

        if (holdRouteIndex < 1)
            return;

        Vector3 previousCellPosition =
            gridManager.GridToWorldCenter(plannedTaxiRoute[holdRouteIndex - 1]);
        Vector3 holdCellPosition =
            gridManager.GridToWorldCenter(holdCell);

        Vector3 approachDirection = holdCellPosition - previousCellPosition;
        approachDirection.y = 0f;

        if (approachDirection.sqrMagnitude < 0.0001f)
            return;

        approachDirection.Normalize();

        Vector3 beyondHoldPoint = transform.position - holdCellPosition;
        beyondHoldPoint.y = 0f;

        if (Vector3.Dot(beyondHoldPoint, approachDirection) <= 0.01f)
            return;

        Vector3 correctedPosition = holdCellPosition;
        correctedPosition.y = transform.position.y;
        transform.position = correctedPosition;
        UpdateDebugGridCell();

        LogWarning(
            $"{name}: ATC hold point overshoot detected. " +
            $"Corrected position to holding cell {holdCell}.",
            this);
    }

    public float GetTrafficFollowingSpeed(float cruisingSpeedKnots)
    {
        cruisingSpeedKnots = Mathf.Max(0f, cruisingSpeedKnots);

        if (aircraftStatus == null)
        {
            aircraftStatus = GetComponent<AircraftStatus>();
        }

        if (aircraftStatus == null)
        {
            LogWarning(
                $"{name}: AircraftStatus is missing. Traffic following cannot manage current speed.",
                this
            );

            return cruisingSpeedKnots;
        }

        float currentSpeedKnots = aircraftStatus.CurrentSpeedKnots;

        // Stop traffic raycasts once the aircraft starts moving onto the runway.
        AircraftCargoPaxDepartureTaxiController departureController =
            GetComponent<AircraftCargoPaxDepartureTaxiController>();

        if (departureController != null &&
            (departureController.CurrentState ==
                AircraftCargoPaxDepartureTaxiController.DepartureState.TaxiingToRunwayEntry ||
             departureController.CurrentState ==
                AircraftCargoPaxDepartureTaxiController.DepartureState.MovingOntoRunway ||
             departureController.CurrentState ==
                AircraftCargoPaxDepartureTaxiController.DepartureState.AligningOnRunway))
        {
            bool isTaxiingToRunwayEntry =
                departureController.CurrentState ==
                AircraftCargoPaxDepartureTaxiController.DepartureState.TaxiingToRunwayEntry;

            float runwayEntrySpeed = cruisingSpeedKnots;
            bool hasATCClearance = true;
            string atcDecision = "ATC not required in runway movement state";

            if (isTaxiingToRunwayEntry &&
                ATCGroundTrafficManager.Instance != null)
            {
                hasATCClearance =
                    ATCGroundTrafficManager.Instance.HasTaxiClearance(
                        this,
                        out atcDecision);

                if (!hasATCClearance)
                {
                    float brakingRateKnots =
                        braking / AircraftStatus.WorldUnitsPerSecondPerKnot;

                    runwayEntrySpeed = Mathf.MoveTowards(
                        currentSpeedKnots,
                        0f,
                        brakingRateKnots * GameTimeManager.SimulationDeltaTime);
                }
            }

            if (!hasATCClearance &&
                GameTimeManager.SimulationDeltaTime > 0.0001f &&
                ATCGroundTrafficManager.Instance != null &&
                ATCGroundTrafficManager.Instance.TryGetTaxiHoldPosition(
                    this,
                    out Vector3 runwayHoldPosition))
            {
                CorrectATCHoldOvershoot(runwayHoldPosition);

                float distanceToHold = Vector3.Distance(
                    transform.position,
                    runwayHoldPosition);
                float maximumWorldSpeed = distanceToHold / GameTimeManager.SimulationDeltaTime;

                runwayEntrySpeed = Mathf.Min(
                    runwayEntrySpeed,
                    maximumWorldSpeed /
                    AircraftStatus.WorldUnitsPerSecondPerKnot);
            }

            aircraftStatus.SetCurrentSpeedKnots(runwayEntrySpeed);
            debugCurrentSpeed = runwayEntrySpeed;
            debugATCClearance = atcDecision;

            debugBlockingAircraft = "Route following disabled";
            debugBlockingDistance = 0f;
            debugTrafficDecision = hasATCClearance
                ? "Runway entry: route following disabled"
                : "ATC hold: " + atcDecision;

            debugRouteMatch = "Disabled during runway entry and alignment";
            debugFollowingGap = 0f;
            debugFollowingAircraft = "None";

            return runwayEntrySpeed;
        }

        float targetSpeedKnots = cruisingSpeedKnots;

        debugBlockingAircraft = "None";
        debugBlockingDistance = 0f;
        debugTrafficDecision = "Path clear";

        if (TryFindAircraftAhead(out Transform blockingAircraft, out float distance))
        {
            debugBlockingAircraft = blockingAircraft.name;
            debugBlockingDistance = distance;
            debugFollowingAircraft = blockingAircraft.name;
            debugFollowingGap = distance;

            float safeDistance = Mathf.Max(0.1f, safeFollowingDistance);
            float availableBrakingDistance = Mathf.Max(
                0f,
                distance - safeDistance);

            float safeWorldSpeed = Mathf.Sqrt(
                2f * Mathf.Max(0.1f, braking) * availableBrakingDistance);

            float safeSpeedKnots =
                safeWorldSpeed / AircraftStatus.WorldUnitsPerSecondPerKnot;

            targetSpeedKnots = Mathf.Min(
                targetSpeedKnots,
                safeSpeedKnots);

            if (distance <= safeDistance)
                debugTrafficDecision = "Stopped: aircraft too close";
            else if (targetSpeedKnots < cruisingSpeedKnots * 0.95f)
                debugTrafficDecision = "Slowing to follow aircraft";
            else
                debugTrafficDecision = "Aircraft detected; near cruising speed";
        }
        else
        {
            debugFollowingAircraft = "None";
            debugFollowingGap = 0f;
        }

        if (ATCGroundTrafficManager.Instance != null)
        {
            if (!ATCGroundTrafficManager.Instance.HasTaxiClearance(
                    this,
                    out string atcDecision))
            {
                targetSpeedKnots = 0f;
                debugATCClearance = atcDecision;
                debugTrafficDecision = "ATC hold: " + atcDecision;
            }
            else
            {
                debugATCClearance = atcDecision;
            }
        }
        else
        {
            debugATCClearance = "ATC manager unavailable";
        }

        // The Inspector acceleration and braking values are still
        // expressed in world units per second squared.
        // Convert those rates to knots per second.
        float adjustmentRate = targetSpeedKnots < currentSpeedKnots
            ? braking
            : acceleration;

        float adjustmentRateKnots =
            adjustmentRate / AircraftStatus.WorldUnitsPerSecondPerKnot;

        currentSpeedKnots = Mathf.MoveTowards(
            currentSpeedKnots,
            targetSpeedKnots,
            adjustmentRateKnots * GameTimeManager.SimulationDeltaTime
        );

        currentSpeedKnots = Mathf.Clamp(
            currentSpeedKnots,
            0f,
            cruisingSpeedKnots
        );

        // A denied ATC clearance is a physical boundary, not just a
        // requested speed reduction. Limit this frame's travel so a large
        // time step cannot carry the aircraft past its holding position.
        if (GameTimeManager.SimulationDeltaTime > 0.0001f &&
            ATCGroundTrafficManager.Instance != null &&
            ATCGroundTrafficManager.Instance.TryGetTaxiHoldPosition(
                this,
                out Vector3 holdPosition))
        {
            CorrectATCHoldOvershoot(holdPosition);

            float distanceToHold = Vector3.Distance(
                transform.position,
                holdPosition);
            float maximumWorldSpeed = distanceToHold / GameTimeManager.SimulationDeltaTime;
            float maximumKnots =
                maximumWorldSpeed /
                AircraftStatus.WorldUnitsPerSecondPerKnot;

            currentSpeedKnots = Mathf.Min(
                currentSpeedKnots,
                maximumKnots);
        }

        aircraftStatus.SetCurrentSpeedKnots(currentSpeedKnots);

        debugCurrentSpeed = currentSpeedKnots;

        return currentSpeedKnots;
    }

    private bool TryFindAircraftAhead(
        out Transform blockingAircraft,
        out float closestGap)
    {
        blockingAircraft = null;
        closestGap = float.PositiveInfinity;

        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (gridManager == null ||
            plannedTaxiRoute.Count < 2 ||
            !TryGetRouteProgress(
                plannedTaxiRoute,
                transform.position,
                transform.forward,
                out float ownProgress,
                out Vector3 ownDirection))
        {
            debugRouteMatch = "No usable current taxi route";
            return false;
        }

        bool foundAircraft = false;
        int matchedAircraftCount = 0;

        for (int i = activeAircraft.Count - 1; i >= 0; i--)
        {
            AircraftTaxiTrafficFollowing other = activeAircraft[i];

            if (other == null)
            {
                activeAircraft.RemoveAt(i);
                continue;
            }

            if (other == this ||
                !other.isActiveAndEnabled ||
                !other.gameObject.activeInHierarchy)
                continue;

            AircraftStatus otherStatus = other.aircraftStatus;
            if (otherStatus == null)
                otherStatus = other.GetComponent<AircraftStatus>();

            if (otherStatus == null ||
                otherStatus.IsParked ||
                otherStatus.IsFlying ||
                IsAircraftTakingOff(other.transform))
                continue;

            float leaderProgress;
            Vector3 leaderDirection;
            bool matchedRoute;

            if (other.plannedTaxiRoute.Count >= 2)
            {
                matchedRoute = TryGetLeaderProgressOnRoute(
                    other,
                    plannedTaxiRoute,
                    out leaderProgress,
                    out leaderDirection);
            }
            else
            {
                // Preserve the old behaviour for a non-parked aircraft that
                // has stopped on a taxiway but has no published route.
                matchedRoute = TryGetPositionProgressOnRoute(
                    plannedTaxiRoute,
                    other.transform.position,
                    other.transform.forward,
                    out leaderProgress,
                    out leaderDirection);
            }

            if (!matchedRoute)
                continue;

            float centerGap = leaderProgress - ownProgress;
            if (centerGap <= 0f)
                continue;

            matchedAircraftCount++;

            float gap = centerGap;
            if (aircraftCollider != null &&
                other.aircraftCollider != null &&
                TryGetProjectedColliderExtents(
                    transform,
                    aircraftCollider,
                    ownDirection,
                    out _,
                    out float followerFrontExtent) &&
                TryGetProjectedColliderExtents(
                    other.transform,
                    other.aircraftCollider,
                    leaderDirection,
                    out float leaderRearExtent,
                    out _))
            {
                gap -= followerFrontExtent + leaderRearExtent;
            }

            if (gap >= closestGap)
                continue;

            closestGap = gap;
            blockingAircraft = other.transform;
            foundAircraft = true;
        }

        debugRouteMatch = foundAircraft
            ? "Shared directed route; matched aircraft: " + matchedAircraftCount
            : "No aircraft ahead on the same directed route";

        return foundAircraft;
    }

    private bool TryGetLeaderProgressOnRoute(
        AircraftTaxiTrafficFollowing leader,
        IReadOnlyList<Vector2Int> followerRoute,
        out float leaderProgress,
        out Vector3 leaderDirection)
    {
        leaderProgress = 0f;
        leaderDirection = Vector3.zero;

        if (leader == null || leader.plannedTaxiRoute.Count < 2)
            return false;

        float bestDistanceSqr = float.PositiveInfinity;
        float cumulativeDistance = 0f;
        bool found = false;

        for (int i = 0; i < followerRoute.Count - 1; i++)
        {
            Vector3 a = GetCellPosition(followerRoute[i]);
            Vector3 b = GetCellPosition(followerRoute[i + 1]);
            Vector3 segment = b - a;
            float length = segment.magnitude;

            if (length <= 0.001f)
                continue;

            if (!ContainsDirectedSegment(
                    leader.plannedTaxiRoute,
                    followerRoute[i],
                    followerRoute[i + 1]))
            {
                cumulativeDistance += length;
                continue;
            }

            Vector3 toLeader = leader.transform.position - a;
            toLeader.y = 0f;
            float t = Mathf.Clamp01(
                Vector3.Dot(toLeader, segment) / (length * length));

            Vector3 closest = a + segment * t;
            Vector3 offset = leader.transform.position - closest;
            offset.y = 0f;
            float distanceSqr = offset.sqrMagnitude;
            Vector3 direction = segment / length;

            float headingAgreement = Vector3.Dot(
                leader.transform.forward.normalized,
                direction);

            if (headingAgreement >= 0.2f &&
                distanceSqr < bestDistanceSqr)
            {
                bestDistanceSqr = distanceSqr;
                leaderProgress = cumulativeDistance + t * length;
                leaderDirection = direction;
                found = true;
            }

            cumulativeDistance += length;
        }

        return found &&
               bestDistanceSqr <= routeMatchTolerance * routeMatchTolerance;
    }

    private bool TryGetPositionProgressOnRoute(
        IReadOnlyList<Vector2Int> route,
        Vector3 position,
        Vector3 forward,
        out float progress,
        out Vector3 routeDirection)
    {
        progress = 0f;
        routeDirection = Vector3.zero;

        float bestDistanceSqr = float.PositiveInfinity;
        float cumulativeDistance = 0f;
        bool found = false;

        for (int i = 0; i < route.Count - 1; i++)
        {
            Vector3 a = GetCellPosition(route[i]);
            Vector3 b = GetCellPosition(route[i + 1]);
            Vector3 segment = b - a;
            float length = segment.magnitude;

            if (length <= 0.001f)
                continue;

            Vector3 toPosition = position - a;
            toPosition.y = 0f;
            float t = Mathf.Clamp01(
                Vector3.Dot(toPosition, segment) / (length * length));

            Vector3 closest = a + segment * t;
            Vector3 offset = position - closest;
            offset.y = 0f;
            float distanceSqr = offset.sqrMagnitude;
            Vector3 direction = segment / length;

            float headingAgreement = Vector3.Dot(
                forward.normalized,
                direction);

            if (headingAgreement >= 0.2f &&
                distanceSqr < bestDistanceSqr)
            {
                bestDistanceSqr = distanceSqr;
                progress = cumulativeDistance + t * length;
                routeDirection = direction;
                found = true;
            }

            cumulativeDistance += length;
        }

        return found &&
               bestDistanceSqr <= routeMatchTolerance * routeMatchTolerance;
    }

    private bool TryGetRouteProgress(
        IReadOnlyList<Vector2Int> route,
        Vector3 position,
        Vector3 forward,
        out float progress,
        out Vector3 routeDirection)
    {
        progress = 0f;
        routeDirection = Vector3.zero;

        float bestDistanceSqr = float.PositiveInfinity;
        float cumulativeDistance = 0f;
        bool found = false;

        for (int i = 0; i < route.Count - 1; i++)
        {
            Vector3 a = GetCellPosition(route[i]);
            Vector3 b = GetCellPosition(route[i + 1]);
            Vector3 segment = b - a;
            float length = segment.magnitude;

            if (length <= 0.001f)
                continue;

            Vector3 toPosition = position - a;
            toPosition.y = 0f;
            float t = Mathf.Clamp01(
                Vector3.Dot(toPosition, segment) / (length * length));

            Vector3 closest = a + segment * t;
            Vector3 offset = position - closest;
            offset.y = 0f;
            float distanceSqr = offset.sqrMagnitude;
            Vector3 direction = segment / length;

            float headingAgreement = Vector3.Dot(
                forward.normalized,
                direction);

            if (headingAgreement >= -0.25f &&
                distanceSqr < bestDistanceSqr)
            {
                bestDistanceSqr = distanceSqr;
                progress = cumulativeDistance + t * length;
                routeDirection = direction;
                found = true;
            }

            cumulativeDistance += length;
        }

        return found &&
               bestDistanceSqr <= routeMatchTolerance * routeMatchTolerance;
    }

    private Vector3 GetCellPosition(Vector2Int cell)
    {
        Vector3 position = gridManager.GridToWorldCenter(cell);
        position.y = 0f;
        return position;
    }

    private static bool ContainsDirectedSegment(
        IReadOnlyList<Vector2Int> route,
        Vector2Int from,
        Vector2Int to)
    {
        for (int i = 0; i < route.Count - 1; i++)
        {
            if (route[i] == from && route[i + 1] == to)
                return true;
        }

        return false;
    }

    private static bool TryGetProjectedColliderExtents(
        Transform aircraftRoot,
        BoxCollider collider,
        Vector3 routeDirection,
        out float rearExtent,
        out float frontExtent)
    {
        rearExtent = 0f;
        frontExtent = 0f;

        if (aircraftRoot == null || collider == null)
            return false;

        routeDirection.y = 0f;
        if (routeDirection.sqrMagnitude <= 0.0001f)
            return false;

        routeDirection.Normalize();

        Transform colliderTransform = collider.transform;
        Vector3 scale = colliderTransform.lossyScale;
        Vector3 size = collider.size;

        float halfLength =
            Mathf.Abs(Vector3.Dot(routeDirection, colliderTransform.right)) *
                size.x * Mathf.Abs(scale.x) * 0.5f +
            Mathf.Abs(Vector3.Dot(routeDirection, colliderTransform.up)) *
                size.y * Mathf.Abs(scale.y) * 0.5f +
            Mathf.Abs(Vector3.Dot(routeDirection, colliderTransform.forward)) *
                size.z * Mathf.Abs(scale.z) * 0.5f;

        Vector3 colliderCenter = colliderTransform.TransformPoint(collider.center);
        float centerOffset = Vector3.Dot(
            colliderCenter - aircraftRoot.position,
            routeDirection);

        frontExtent = centerOffset + halfLength;
        rearExtent = halfLength - centerOffset;
        return true;
    }

    private bool IsAircraftTakingOff(Transform aircraftRoot)
    {
        if (aircraftRoot == null)
            return false;

        AircraftCargoPaxTakeoffController cargoPax =
            aircraftRoot.GetComponentInChildren<AircraftCargoPaxTakeoffController>(true);

        if (cargoPax != null && cargoPax.IsTakingOff)
            return true;

        AircraftHobbyTakeoffController hobby =
            aircraftRoot.GetComponentInChildren<AircraftHobbyTakeoffController>(true);

        if (hobby != null && hobby.IsTakingOff)
            return true;

        AircraftSSTakeoffController sightseeing =
            aircraftRoot.GetComponentInChildren<AircraftSSTakeoffController>(true);

        if (sightseeing != null && sightseeing.IsTakingOff)
            return true;

        AircraftTrainingTakeoffController training =
            aircraftRoot.GetComponentInChildren<AircraftTrainingTakeoffController>(true);

        if (training != null && training.IsTakingOff)
            return true;

        return false;
    }

    private void OnDisable()
    {
        if (ATCGroundTrafficManager.Instance != null)
            ATCGroundTrafficManager.Instance.ReleaseAircraft(this);

        plannedTaxiRoute.Clear();
        UnregisterActiveAircraft(this);
    }

    private void OnDrawGizmosSelected()
    {
        if (!Application.isPlaying)
            return;

        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(transform.position, routeMatchTolerance);

        if (debugFollowingAircraft == "None")
            return;

        for (int i = 0; i < activeAircraft.Count; i++)
        {
            AircraftTaxiTrafficFollowing aircraft = activeAircraft[i];
            if (aircraft != null && aircraft.name == debugFollowingAircraft)
            {
                Gizmos.color = Color.yellow;
                Gizmos.DrawLine(transform.position, aircraft.transform.position);
                break;
            }
        }
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}