using System;
using System.Collections.Generic;
using UnityEngine;

public class TrafficTestVehicle : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;

    public enum IntendedPurpose
    {
        GeneralTraffic,
        Departing,
        Arriving
    }

    public enum VehicleState
    {
        Idle,
        DrivingToParking,
        DrivingToRoadsideDropoff,
        WaitingAtRoadsideDropoff,
        WaitingForParking,
        AligningParkingApproach,
        ApproachingParkingEntry,
        EnteringParking,
        MovingIntoParking,
        Parked,
        LeavingParking,
        DrivingToExit,
        Arrived
    }

    [Header("References")]
    [SerializeField] private RoadNetwork roadNetwork;
    [SerializeField] private GridManager gridManager;
    [SerializeField] private IntersectionManager intersectionManager;

    [Header("Intersection Control")]
    [Tooltip("How many road modules before an intersection a vehicle should begin waiting.")]
    [SerializeField, Min(0)] private int intersectionLookAheadModules = 1;

    [Tooltip("How many road modules beyond an intersection the vehicle must travel before releasing it.")]
    [SerializeField, Min(1)] private int intersectionClearModules = 2;

    [Header("Movement")]
    [SerializeField] private float speed = 3f;
    [SerializeField] private float rotationSpeed = 10f;
    [SerializeField] private float heightOffset = 0.2f;

    [Header("Road Turn Smoothing")]
    [Tooltip("Requested turn radius in grid-cell units.")]
    [SerializeField, Min(0f)]
    private float turningRadiusInCells = 2f;

    [Tooltip("Number of segments used to approximate each Bezier curve.")]
    [SerializeField, Min(1)]
    private int turnCurveResolution = 8;

    private List<Vector3> smoothedMovementWaypoints =
        new List<Vector3>();

    private int currentSmoothedWaypointIndex;

    [Header("Parking")]
    [SerializeField] private float parkingDuration = 5f;
    private bool requireImmediatelyFreeParking;
    private bool roadsideFallbackEnabled;
    private Vector2Int roadsideDropoffCell;
    private float roadsideDropoffDuration;
    private double roadsideDepartureTime;

    [Tooltip("Distance outside the parking edge for the straight entry approach.")]
    [SerializeField] private float parkingEntryClearance = 0.75f;

    [Tooltip("Distance tolerance for reaching a parking waypoint.")]
    [SerializeField] private float parkingWaypointTolerance = 0.03f;

    private TrafficFollowing trafficFollowing;

    [Header("Debug - Runtime Information")]
    public string debugIntendedPurpose = "GeneralTraffic";
    public string debugState = "Idle";
    public float debugCurrentSpeed;

    [Tooltip("Closest vehicle currently blocking this car.")]
    public string debugBlockingCollider = "None";

    public string debugBlockingVehicleState = "None";
    public float debugBlockingDistance;

    public string debugTrafficDecision = "Not tested";

    private Vector2Int startCell;
    private Vector2Int exitCell;

    private List<Vector2Int> path = new List<Vector2Int>();

    private ParkingSpace parkingSpace;
    private Vector2Int parkingApproachCell;

    private Vector3 parkingAlignmentPosition;
    private Vector3 parkingPreEntryPosition;
    private Vector3 parkingEntryPosition;
    private Vector3 parkingCenterPosition;

    private int leavingParkingStep;

    private Vector3 parkingOutwardDirection;
    private Vector2Int parkingExitStartCell;

    private float parkingTimer;
    private float currentSpeed;
    private bool holdAtParking;

    private IntendedPurpose intendedPurpose = IntendedPurpose.GeneralTraffic;
    private VehicleState state = VehicleState.Idle;
    public IntendedPurpose CurrentIntendedPurpose => intendedPurpose;

    public void SetIntendedPurpose(IntendedPurpose purpose)
    {
        intendedPurpose = purpose;
        debugIntendedPurpose = purpose.ToString();
    }
    public VehicleState CurrentState => state;
    public ParkingSpace CurrentParkingSpace => parkingSpace;
    public Vector3 ParkingPosition => parkingCenterPosition;
    public bool IsParked => state == VehicleState.Parked;

    public event Action<TrafficTestVehicle> Parked;
    public event Action<TrafficTestVehicle> RoadsideDropoffStarted;
    public event Action<TrafficTestVehicle> Exited;

    // Intersection reservation currently held by this vehicle.
    private RoadIntersectionAgent intersectionAgent;
    private bool hasIntersectionReservation => intersectionAgent != null && intersectionAgent.HasReservation;
    private Vector2Int reservedIntersection => intersectionAgent != null ? intersectionAgent.ReservedIntersection : Vector2Int.zero;
    public bool waitingForIntersection => intersectionAgent != null && intersectionAgent.IsWaitingForIntersection;
    public Vector2Int requestedIntersection => intersectionAgent != null ? intersectionAgent.RequestedIntersection : Vector2Int.zero;
    public bool IsWaitingForIntersection => waitingForIntersection;
    public Vector2Int RequestedIntersection => requestedIntersection;

    

    // ---------------------------------------------------------
    // INITIALIZATION
    // ---------------------------------------------------------

    /// <summary>
    /// Aligns the bottom of the vehicle collider with the road and keeps
    /// the movement height consistent with the corrected spawn position.
    /// </summary>
    public bool AlignColliderBottomToGround(float groundY)
    {
        return VehicleGroundAlignmentUtility.AlignColliderBottomToGround(
            transform,
            ref heightOffset,
            groundY
        );
    }

    public void InitializeRoute(
        Vector2Int startCell,
        Vector2Int exitCell)
    {
        InitializeRoute(startCell, exitCell, false);
    }

    /// <summary>
    /// Initializes a route with optional externally controlled parking.
    /// When held, the vehicle remains parked until RequestDeparture is called.
    /// </summary>
    public void InitializeRoute(
        Vector2Int startCell,
        Vector2Int exitCell,
        bool holdAtParking)
    {
        this.startCell = startCell;
        this.exitCell = exitCell;
        this.holdAtParking = holdAtParking;
        requireImmediatelyFreeParking = false;
        roadsideFallbackEnabled = false;

        currentSpeed = speed;
        StartRoute();
    }

    /// <summary>
    /// Routes an arriving passenger car to a free parking space. If none is
    /// free immediately, it stops at the configured roadside drop-off cell
    /// for the short fallback duration and then exits.
    /// </summary>
    public void InitializePassengerArrivalRoute(
        Vector2Int startCell,
        Vector2Int exitCell,
        Vector2Int roadsideCell,
        float parkingDurationSeconds,
        float roadsideDurationSeconds)
    {
        this.startCell = startCell;
        this.exitCell = exitCell;
        SetIntendedPurpose(IntendedPurpose.Departing);
        parkingDuration = Mathf.Max(0f, parkingDurationSeconds);
        holdAtParking = false;
        requireImmediatelyFreeParking = true;
        roadsideFallbackEnabled = true;
        roadsideDropoffCell = roadsideCell;
        roadsideDropoffDuration = Mathf.Max(0f, roadsideDurationSeconds);
        currentSpeed = speed;
        StartRoute();
    }

    /// <summary>
    /// Starts the normal parking-exit manoeuvre for a vehicle held in a space.
    /// </summary>
    public bool RequestDeparture()
    {
        if (state != VehicleState.Parked)
            return false;

        parkingTimer = 0f;
        leavingParkingStep = 0;
        state = VehicleState.LeavingParking;
        return true;
    }

    private void Awake()
    {
        if (roadNetwork == null)
        {
            roadNetwork = FindAnyObjectByType<RoadNetwork>();
        }

        if (gridManager == null)
        {
            gridManager = FindAnyObjectByType<GridManager>();
        }

        if (intersectionManager == null)
        {
            intersectionManager = FindAnyObjectByType<IntersectionManager>();
        }

        intersectionAgent = new RoadIntersectionAgent(
            this, intersectionManager, roadNetwork, gridManager,
            intersectionLookAheadModules, intersectionClearModules);

        currentSpeed = speed;

        trafficFollowing = GetComponent<TrafficFollowing>();
        if (trafficFollowing == null)
            trafficFollowing = gameObject.AddComponent<TrafficFollowing>();

        RefreshDebugInformation();
    }

    private void StartRoute()
    {
        if (roadNetwork == null)
        {
            LogError(
                "TrafficTestVehicle: RoadNetwork is missing.");
            return;
        }

        if (gridManager == null)
        {
            LogError(
                "TrafficTestVehicle: GridManager is missing.");
            return;
        }

        if (!TryFindParkingSpace())
        {
            if (roadsideFallbackEnabled)
            {
                BeginRoadsideDropoffRoute();
                return;
            }

            Log(
                $"TRAFFIC NO PARKING CANDIDATE | Start: {startCell}");
            state = VehicleState.Idle;
            return;
        }

        if (!parkingSpace.Reserve(gameObject))
        {
            Log("TRAFFIC FAILED TO RESERVE PARKING.");

            state = VehicleState.Idle;
            return;
        }

        path = roadNetwork.FindPath(
            startCell,
            parkingApproachCell);

        if (path == null || path.Count == 0)
        {
            parkingSpace.CancelReservation(gameObject);
            parkingSpace = null;

            Log(
                $"TRAFFIC NO PATH TO PARKING | " +
                $"Start: {startCell} | " +
                $"Approach: {parkingApproachCell}");

            state = VehicleState.Idle;
            return;
        }

        Log(
            $"TRAFFIC PARKING ROUTE | " +
            $"Start: {startCell} | " +
            $"Approach: {parkingApproachCell} | " +
            $"Queue Position: {parkingSpace.GetQueuePosition(gameObject)}");

        LogPath("PARKING PATH");

        InitializeSmoothedMovementPath();

        if (path.Count == 1)
        {
            BeginParkingEntry();
            return;
        }

        state = VehicleState.DrivingToParking;
    }

    private void Update()
    {
        switch (state)
        {
            case VehicleState.DrivingToParking:
            case VehicleState.DrivingToRoadsideDropoff:
            case VehicleState.DrivingToExit:
                MoveAlongPath();
                break;

            case VehicleState.WaitingForParking:
                UpdateParkingWaiting();
                break;

            case VehicleState.AligningParkingApproach:
                MoveToParkingAlignment();
                break;

            case VehicleState.ApproachingParkingEntry:
                MoveToParkingPreEntry();
                break;

            case VehicleState.EnteringParking:
                MoveToParkingEdge();
                break;

            case VehicleState.MovingIntoParking:
                MoveIntoParking();
                break;

            case VehicleState.Parked:
                UpdateParking();
                break;

            case VehicleState.WaitingAtRoadsideDropoff:
                UpdateRoadsideDropoff();
                break;

            case VehicleState.LeavingParking:
                LeaveParking();
                break;
        }

        RefreshDebugInformation();
    }

    private void RefreshDebugInformation()
    {
        debugIntendedPurpose = intendedPurpose.ToString();
        debugState = state.ToString();
        debugCurrentSpeed = currentSpeed;
    }

    // ---------------------------------------------------------
    // PARKING SPACE SELECTION
    // ---------------------------------------------------------

    private bool TryFindParkingSpace()
    {
        if (!ParkingSpace.HasActiveSpaces)
            return false;

        // One breadth-first search gives shortest routes to every reachable
        // parking approach cell. Avoid running A* separately for each side
        // of every parking space.
        RoadNetwork.RoadPathTree pathTree =
            roadNetwork.BuildForwardPathTree(startCell);

        List<Vector2Int> approachCells = new List<Vector2Int>();
        ParkingSpace bestFreeSpace = null;
        Vector2Int bestFreeApproach = Vector2Int.zero;
        int bestFreePathLength = int.MaxValue;

        foreach (ParkingSpace candidate in ParkingSpace.ActiveSpaces)
        {
            if (candidate == null ||
                candidate.IsOccupied ||
                candidate.IsReserved)
            {
                continue;
            }

            if (!TryGetApproachCells(candidate, approachCells))
                continue;

            foreach (Vector2Int approachCell in approachCells)
            {
                int candidatePathLength =
                    pathTree.GetPathLength(approachCell);

                if (candidatePathLength <= 0)
                    continue;

                if (candidatePathLength < bestFreePathLength)
                {
                    bestFreePathLength = candidatePathLength;
                    bestFreeSpace = candidate;
                    bestFreeApproach = approachCell;
                }
            }
        }

        if (bestFreeSpace != null)
        {
            parkingSpace = bestFreeSpace;
            parkingApproachCell = bestFreeApproach;
            return true;
        }

        if (requireImmediatelyFreeParking)
            return false;

        ParkingSpace bestFutureSpace = null;
        Vector2Int bestFutureApproach = Vector2Int.zero;
        double bestAvailableTime = double.MaxValue;
        int bestFuturePathLength = int.MaxValue;

        foreach (ParkingSpace candidate in ParkingSpace.ActiveSpaces)
        {
            if (candidate == null)
                continue;

            if (!TryGetApproachCells(candidate, approachCells))
                continue;

            double availableTime =
                candidate.GetEstimatedAvailableTime(parkingDuration);

            foreach (Vector2Int approachCell in approachCells)
            {
                int candidatePathLength =
                    pathTree.GetPathLength(approachCell);

                if (candidatePathLength <= 0)
                    continue;

                bool isBetterAvailability =
                    bestFutureSpace == null ||
                    availableTime < bestAvailableTime;

                bool sameAvailability =
                    availableTime == bestAvailableTime;

                if (isBetterAvailability ||
                    (sameAvailability &&
                     candidatePathLength < bestFuturePathLength))
                {
                    bestAvailableTime = availableTime;
                    bestFuturePathLength = candidatePathLength;
                    bestFutureSpace = candidate;
                    bestFutureApproach = approachCell;
                }
            }
        }

        if (bestFutureSpace == null)
            return false;

        parkingSpace = bestFutureSpace;
        parkingApproachCell = bestFutureApproach;

        double waitTime = System.Math.Max(
            0d,
            bestAvailableTime - GameTimeManager.SimulationTime);

        Log(
            $"TRAFFIC WAITING PARKING SELECTED | " +
            $"Estimated Available In: {waitTime:F1}s");

        return true;
    }

    private bool TryGetApproachCells(
        ParkingSpace space,
        List<Vector2Int> approachCells)
    {
        approachCells.Clear();

        if (space == null || roadNetwork == null)
            return false;

        PlacedBuilding building =
            space.GetComponent<PlacedBuilding>();

        if (building == null)
            return false;

        Vector2Int origin = building.Origin;
        int width = building.Width;
        int depth = building.Depth;

        if (width <= 0 || depth <= 0)
            return false;

        for (int z = 0; z < depth; z++)
        {
            AddApproachIfRoad(
                approachCells,
                origin + new Vector2Int(-1, z),
                origin,
                width,
                depth);

            AddApproachIfRoad(
                approachCells,
                origin + new Vector2Int(width, z),
                origin,
                width,
                depth);
        }

        for (int x = 0; x < width; x++)
        {
            AddApproachIfRoad(
                approachCells,
                origin + new Vector2Int(x, -1),
                origin,
                width,
                depth);

            AddApproachIfRoad(
                approachCells,
                origin + new Vector2Int(x, depth),
                origin,
                width,
                depth);
        }

        return approachCells.Count > 0;
    }

    private void AddApproachIfRoad(
        List<Vector2Int> approachCells,
        Vector2Int cell,
        Vector2Int buildingOrigin,
        int buildingWidth,
        int buildingDepth)
    {
        if (roadNetwork == null)
            return;

        Vector2Int anchor = roadNetwork.GetRoadAnchor(cell);
        int moduleSize = RoadNetwork.RoadModuleSize;

        int buildingMaxX =
            buildingOrigin.x + buildingWidth - 1;

        int buildingMaxZ =
            buildingOrigin.y + buildingDepth - 1;

        int roadMaxX = anchor.x + moduleSize - 1;
        int roadMaxZ = anchor.y + moduleSize - 1;

        bool overlapsBuilding =
            anchor.x <= buildingMaxX &&
            roadMaxX >= buildingOrigin.x &&
            anchor.y <= buildingMaxZ &&
            roadMaxZ >= buildingOrigin.y;

        if (overlapsBuilding)
            return;

        if (!roadNetwork.IsRoad(anchor))
            return;

        if (!approachCells.Contains(anchor))
            approachCells.Add(anchor);
    }

    // ---------------------------------------------------------
    // PARKING MANEUVER GEOMETRY
    // ---------------------------------------------------------

    private bool ConfigureParkingManeuver()
    {
        if (parkingSpace == null ||
            gridManager == null ||
            roadNetwork == null)
        {
            return false;
        }

        PlacedBuilding building =
            parkingSpace.GetComponent<PlacedBuilding>();

        if (building == null ||
            building.Width <= 0 ||
            building.Depth <= 0)
        {
            LogError(
                "TrafficTestVehicle: Parking space has no valid PlacedBuilding.",
                this);

            return false;
        }

        parkingCenterPosition =
            GetParkingWorldPosition(parkingSpace);

        Vector3 roadPosition =
            GetRoadWorldPosition(parkingApproachCell);

        Vector3 directionToRoad =
            roadPosition - parkingCenterPosition;

        directionToRoad.y = 0f;

        if (directionToRoad.sqrMagnitude < 0.001f)
        {
            LogError(
                "TrafficTestVehicle: Road approach is too close " +
                "to the parking center to determine an exit direction.",
                this);

            return false;
        }

        Vector3 outwardDirection;

        if (Mathf.Abs(directionToRoad.x) >
            Mathf.Abs(directionToRoad.z))
        {
            outwardDirection =
                directionToRoad.x >= 0f
                    ? Vector3.right
                    : Vector3.left;

            float halfWidth =
                building.Width * gridManager.CellSize * 0.5f;

            parkingEntryPosition =
                parkingCenterPosition +
                outwardDirection * halfWidth;
        }
        else
        {
            outwardDirection =
                directionToRoad.z >= 0f
                    ? Vector3.forward
                    : Vector3.back;

            float halfDepth =
                building.Depth * gridManager.CellSize * 0.5f;

            parkingEntryPosition =
                parkingCenterPosition +
                outwardDirection * halfDepth;
        }

        parkingEntryPosition.y =
            parkingCenterPosition.y;

        float clearance = Mathf.Max(
            0.01f,
            parkingEntryClearance);

        parkingPreEntryPosition =
            parkingEntryPosition +
            outwardDirection * clearance;

        parkingPreEntryPosition.y =
            parkingCenterPosition.y;

        parkingAlignmentPosition = roadPosition;

        if (Mathf.Abs(outwardDirection.x) > 0.5f)
        {
            parkingAlignmentPosition.z =
                parkingPreEntryPosition.z;
        }
        else
        {
            parkingAlignmentPosition.x =
                parkingPreEntryPosition.x;
        }

        parkingAlignmentPosition.y =
            roadPosition.y;

        Vector3 exitDirection =
            parkingEntryPosition - parkingCenterPosition;

        exitDirection.y = 0f;

        if (exitDirection.sqrMagnitude < 0.001f)
        {
            LogError(
                "TrafficTestVehicle: Invalid parking exit direction.",
                this);

            return false;
        }

        parkingOutwardDirection =
            exitDirection.normalized;

        Log(
            $"PARKING MANEUVER CONFIGURED | " +
            $"Approach: {parkingApproachCell} | " +
            $"Outward: {parkingOutwardDirection} | " +
            $"Alignment: {parkingAlignmentPosition} | " +
            $"Pre-entry: {parkingPreEntryPosition} | " +
            $"Entry: {parkingEntryPosition} | " +
            $"Center: {parkingCenterPosition}");

        return true;
    }

    private void BeginRoadsideDropoffRoute()
    {
        if (roadNetwork == null || gridManager == null ||
            !roadNetwork.IsRoad(roadsideDropoffCell))
        {
            LogError("TrafficTestVehicle: Roadside drop-off cell is not a valid road cell.");
            state = VehicleState.Idle;
            return;
        }

        path = roadNetwork.FindPath(startCell, roadsideDropoffCell);
        if (path == null || path.Count == 0)
        {
            LogError("TrafficTestVehicle: No road route to roadside drop-off point.");
            state = VehicleState.Idle;
            return;
        }

        Log($"TRAFFIC ROADSIDE DROPOFF ROUTE | Start: {startCell} | Stop: {roadsideDropoffCell}");
        InitializeSmoothedMovementPath();
        state = VehicleState.DrivingToRoadsideDropoff;
    }

    private void UpdateRoadsideDropoff()
    {
        if (GameTimeManager.SimulationTime < roadsideDepartureTime)
            return;

        if (intersectionManager != null)
            intersectionManager.CancelRequest(this);
        hasIntersectionReservation = false;
        waitingForIntersection = false;
        reservedIntersectionPathIndex = -1;
        requestedIntersectionPathIndex = -1;

        path = roadNetwork.FindPath(roadsideDropoffCell, exitCell);
        if (path == null || path.Count == 0)
        {
            LogError("TrafficTestVehicle: No road route from roadside drop-off to exit.");
            state = VehicleState.Idle;
            return;
        }

        Log($"TRAFFIC ROADSIDE DROPOFF COMPLETE | Exit: {exitCell}");
        InitializeSmoothedMovementPath();
        state = VehicleState.DrivingToExit;
        if (path.Count == 1)
            HandleRoadPathFinished();
    }

    private void BeginParkingEntry()
    {
        if (parkingSpace == null)
        {
            state = VehicleState.Idle;
            return;
        }

        if (!parkingSpace.CanVehicleEnter(gameObject))
        {
            state = VehicleState.WaitingForParking;

            Log(
                $"TRAFFIC WAITING AT PARKING APPROACH | " +
                $"Cell: {parkingApproachCell} | " +
                $"Queue Position: {parkingSpace.GetQueuePosition(gameObject)}");

            return;
        }

        if (!ConfigureParkingManeuver())
        {
            state = VehicleState.Idle;
            return;
        }

        Log(
            $"TRAFFIC ALIGNING FOR PARKING | " +
            $"Cell: {parkingApproachCell}");

        state = VehicleState.AligningParkingApproach;
    }

    private void UpdateParkingWaiting()
    {
        if (parkingSpace == null)
        {
            state = VehicleState.Idle;
            return;
        }

        currentSpeed = trafficFollowing.BrakeToStop(currentSpeed);

        if (!parkingSpace.CanVehicleEnter(gameObject))
            return;

        Log("TRAFFIC PARKING SPACE NOW AVAILABLE");

        BeginParkingEntry();
    }

    private void MoveToParkingAlignment()
    {
        MoveTowards(parkingAlignmentPosition, speed);

        if (!ReachedPosition(parkingAlignmentPosition))
            return;

        transform.position = parkingAlignmentPosition;

        Log("TRAFFIC PARKING APPROACH ALIGNED");

        state = VehicleState.ApproachingParkingEntry;
    }

    private void MoveToParkingPreEntry()
    {
        MoveTowards(parkingPreEntryPosition, speed);

        if (!ReachedPosition(parkingPreEntryPosition))
            return;

        transform.position = parkingPreEntryPosition;

        Log("TRAFFIC REACHED PARKING PRE-ENTRY");

        state = VehicleState.EnteringParking;
    }

    private void MoveToParkingEdge()
    {
        MoveTowards(parkingEntryPosition, speed);

        if (!ReachedPosition(parkingEntryPosition))
            return;

        transform.position = parkingEntryPosition;

        Log("TRAFFIC REACHED PARKING EDGE");

        state = VehicleState.MovingIntoParking;
    }

    private void MoveIntoParking()
    {
        MoveTowards(parkingCenterPosition, speed);

        if (!ReachedPosition(parkingCenterPosition))
            return;

        transform.position = parkingCenterPosition;

        if (!parkingSpace.ParkVehicle(
                gameObject,
                parkingDuration,
                holdAtParking))
        {
            LogError(
                "TrafficTestVehicle: Failed to occupy parking space.");

            state = VehicleState.Idle;
            return;
        }

        parkingTimer = parkingDuration;
        currentSpeed = speed;
        state = VehicleState.Parked;

        Log(
            holdAtParking
                ? "TRAFFIC PARKED | Waiting for external departure request."
                : $"TRAFFIC PARKED | Duration: {parkingDuration} seconds");

        Parked?.Invoke(this);
    }

    private bool ReachedPosition(Vector3 targetPosition)
    {
        return Vector3.Distance(
            transform.position,
            targetPosition) <= parkingWaypointTolerance;
    }

    // ---------------------------------------------------------
    // PARKING WAIT, STAY AND DEPARTURE
    // ---------------------------------------------------------

    private void UpdateParking()
    {
        if (holdAtParking)
            return;

        parkingTimer -= GameTimeManager.SimulationDeltaTime;

        if (parkingTimer > 0f)
            return;

        Log("TRAFFIC PARKING COMPLETE");

        leavingParkingStep = 0;
        state = VehicleState.LeavingParking;
    }

    private void LeaveParking()
    {
        // Rotate outward before beginning the departure maneuver.
        if (leavingParkingStep == 0)
        {
            if (!RotateTowardsDirection(parkingOutwardDirection))
                return;

            leavingParkingStep = 1;
        }

        Vector3 targetPosition;

        switch (leavingParkingStep)
        {
            case 1:
                targetPosition = parkingEntryPosition;
                break;

            case 2:
                targetPosition = parkingPreEntryPosition;
                break;

            case 3:
                targetPosition = parkingAlignmentPosition;
                break;

            default:
                FinishLeavingParking();
                return;
        }

        MoveTowards(
            targetPosition,
            GetTrafficFollowingSpeed());

        if (!ReachedPosition(targetPosition))
            return;

        transform.position = targetPosition;

        leavingParkingStep++;

        if (leavingParkingStep > 3)
        {
            FinishLeavingParking();
        }
    }

    private bool RotateTowardsDirection(Vector3 direction)
    {
        direction.y = 0f;

        if (direction.sqrMagnitude < 0.001f)
            return true;

        Quaternion targetRotation =
            Quaternion.LookRotation(
                direction.normalized,
                Vector3.up);

        transform.rotation = Quaternion.RotateTowards(
            transform.rotation,
            targetRotation,
            rotationSpeed * 100f * GameTimeManager.SimulationDeltaTime);

        return Quaternion.Angle(
            transform.rotation,
            targetRotation) < 2f;
    }

    private void FinishLeavingParking()
    {
        if (parkingSpace != null)
        {
            parkingSpace.ReleaseVehicle(gameObject);
        }

        parkingExitStartCell =
            gridManager.WorldToGrid(parkingAlignmentPosition);

        Log(
            $"TRAFFIC LEFT PARKING | " +
            $"A* Start Cell: {parkingExitStartCell} | " +
            $"Exit: {exitCell}");

        if (intersectionManager != null)
            intersectionManager.CancelRequest(this);

        hasIntersectionReservation = false;
        waitingForIntersection = false;
        reservedIntersectionPathIndex = -1;
        requestedIntersectionPathIndex = -1;

        path = roadNetwork.FindPath(
            parkingExitStartCell,
            exitCell);

        if (path == null || path.Count == 0)
        {
            Log(
                $"TRAFFIC NO PATH TO EXIT | " +
                $"From: {parkingExitStartCell} | " +
                $"Exit: {exitCell}");

            smoothedMovementWaypoints.Clear();
            currentSmoothedWaypointIndex = 0;

            state = VehicleState.Idle;
            return;
        }

        LogPath("EXIT PATH");

        if (path.Count == 1)
        {
            Log(
                $"TRAFFIC ARRIVED AT EXIT | Cell: {exitCell}");

            state = VehicleState.Arrived;
            Exited?.Invoke(this);
            Destroy(gameObject);
            return;
        }

        // Build a fresh smoothed path for the departure route.
        InitializeSmoothedMovementPath();

        state = VehicleState.DrivingToExit;
    }

    // ---------------------------------------------------------
    // ROAD PATH SMOOTHING
    // ---------------------------------------------------------

    private void InitializeSmoothedMovementPath()
    {
        smoothedMovementWaypoints =
            BuildSmoothedMovementWaypoints(path);

        // Waypoint zero is the route's starting point.
        // The vehicle proceeds toward waypoint one.
        currentSmoothedWaypointIndex =
            smoothedMovementWaypoints.Count > 1 ? 1 : 0;
    }

    private List<Vector3> BuildSmoothedMovementWaypoints(
        List<Vector2Int> cells)
    {
        List<Vector3> originalWaypoints =
            new List<Vector3>();

        List<Vector3> smoothedWaypoints =
            new List<Vector3>();

        if (cells == null || cells.Count == 0)
            return smoothedWaypoints;

        foreach (Vector2Int cell in cells)
        {
            originalWaypoints.Add(
                GetRoadWorldPosition(cell));
        }

        if (originalWaypoints.Count <= 2)
            return originalWaypoints;

        int waypointCount = originalWaypoints.Count;

        float[] turnRadii = new float[waypointCount];

        float requestedRadius =
            turningRadiusInCells * gridManager.CellSize;

        // Identify each corner and calculate its curve radius.
        for (int i = 1; i < waypointCount - 1; i++)
        {
            Vector3 incoming =
                originalWaypoints[i] -
                originalWaypoints[i - 1];

            Vector3 outgoing =
                originalWaypoints[i + 1] -
                originalWaypoints[i];

            incoming.y = 0f;
            outgoing.y = 0f;

            if (incoming.sqrMagnitude < 0.001f ||
                outgoing.sqrMagnitude < 0.001f)
            {
                continue;
            }

            incoming.Normalize();
            outgoing.Normalize();

            float turnAngle =
                Vector3.Angle(incoming, outgoing);

            // Ignore straight segments and near-reversals.
            if (turnAngle < 1f || turnAngle > 179f)
                continue;

            float incomingLength = Vector3.Distance(
                originalWaypoints[i - 1],
                originalWaypoints[i]);

            float outgoingLength = Vector3.Distance(
                originalWaypoints[i],
                originalWaypoints[i + 1]);

            // Limit the radius so adjacent turns do not overlap.
            turnRadii[i] = Mathf.Min(
                requestedRadius,
                incomingLength * 0.5f,
                outgoingLength * 0.5f);
        }

        smoothedWaypoints.Add(originalWaypoints[0]);

        const float bezierCircleFactor = 0.55228475f;

        int resolution = Mathf.Max(1, turnCurveResolution);

        // Process corners in route order.
        for (int i = 1; i < waypointCount - 1; i++)
        {
            Vector3 corner = originalWaypoints[i];
            float radius = turnRadii[i];

            if (radius <= 0.001f)
            {
                AddWaypointIfDifferent(
                    smoothedWaypoints,
                    corner);

                continue;
            }

            Vector3 incoming =
                (corner - originalWaypoints[i - 1]).normalized;

            Vector3 outgoing =
                (originalWaypoints[i + 1] - corner).normalized;

            incoming.y = 0f;
            outgoing.y = 0f;

            incoming.Normalize();
            outgoing.Normalize();

            // The curve starts before the original corner.
            Vector3 entry =
                corner - incoming * radius;

            // It finishes beyond the original corner.
            Vector3 exit =
                corner + outgoing * radius;

            AddWaypointIfDifferent(
                smoothedWaypoints,
                entry);

            Vector3 control1 =
                entry +
                incoming * radius * bezierCircleFactor;

            Vector3 control2 =
                exit -
                outgoing * radius * bezierCircleFactor;

            // Sample the cubic Bezier into movement waypoints.
            for (int step = 1; step <= resolution; step++)
            {
                float t = step / (float)resolution;

                Vector3 point = EvaluateCubicBezier(
                    entry,
                    control1,
                    control2,
                    exit,
                    t);

                AddWaypointIfDifferent(
                    smoothedWaypoints,
                    point);
            }
        }

        // Retain the original route's final destination.
        AddWaypointIfDifferent(
            smoothedWaypoints,
            originalWaypoints[waypointCount - 1]);

        return smoothedWaypoints;
    }

    private Vector3 EvaluateCubicBezier(
        Vector3 p0,
        Vector3 p1,
        Vector3 p2,
        Vector3 p3,
        float t)
    {
        float u = 1f - t;

        return
            u * u * u * p0 +
            3f * u * u * t * p1 +
            3f * u * t * t * p2 +
            t * t * t * p3;
    }

    private void AddWaypointIfDifferent(
        List<Vector3> waypoints,
        Vector3 position)
    {
        if (waypoints.Count == 0 ||
            Vector3.Distance(
                waypoints[waypoints.Count - 1],
                position) > 0.001f)
        {
            waypoints.Add(position);
        }
    }

    // ---------------------------------------------------------
    // ROAD PATH FOLLOWING
    // ---------------------------------------------------------

    private void MoveAlongPath()
    {
        if (path == null || path.Count == 0)
        {
            HandleRoadPathFinished();
            return;
        }

        // Do not let road traffic enter an intersection until it owns the
        // reservation. Parking maneuvers are intentionally unaffected.
        if (HandleIntersectionControl())
            return;

        if (smoothedMovementWaypoints == null ||
            smoothedMovementWaypoints.Count == 0)
        {
            InitializeSmoothedMovementPath();
        }

        if (currentSmoothedWaypointIndex >=
            smoothedMovementWaypoints.Count)
        {
            HandleRoadPathFinished();
            return;
        }

        float movementSpeed = GetTrafficFollowingSpeed();
        float remainingTime = GameTimeManager.SimulationDeltaTime;
        const int maxWaypointsPerUpdate = 64;

        for (int step = 0;
             step < maxWaypointsPerUpdate &&
             remainingTime > 0.0001f &&
             currentSmoothedWaypointIndex < smoothedMovementWaypoints.Count;
             step++)
        {
            // Re-check reservations after each crossed waypoint so a large
            // time step cannot carry the vehicle through an unreserved junction.
            if (HandleIntersectionControl())
                return;

            Vector3 targetPosition =
                smoothedMovementWaypoints[currentSmoothedWaypointIndex];

            Vector3 offset = targetPosition - transform.position;
            offset.y = 0f;
            float distance = offset.magnitude;

            if (distance <= 0.01f)
            {
                transform.position = targetPosition;
                currentSmoothedWaypointIndex++;
                continue;
            }

            if (movementSpeed <= 0.001f)
                return;

            float timeToTarget = distance / movementSpeed;
            float segmentTime = Mathf.Min(remainingTime, timeToTarget);
            float travelDistance = movementSpeed * segmentTime;

            Quaternion targetRotation = Quaternion.LookRotation(
                offset.normalized,
                Vector3.up);

            transform.rotation = Quaternion.Slerp(
                transform.rotation,
                targetRotation,
                Mathf.Clamp01(rotationSpeed * segmentTime));

            if (segmentTime >= timeToTarget)
            {
                transform.position = targetPosition;
                currentSmoothedWaypointIndex++;
            }
            else
            {
                transform.position += offset.normalized * travelDistance;
            }

            remainingTime -= segmentTime;
        }

        if (currentSmoothedWaypointIndex >= smoothedMovementWaypoints.Count)
            HandleRoadPathFinished();
    }

    /// <summary>
    /// Compares this vehicle's existing entity-ID priority with another
    /// vehicle. A lower entity ID wins, matching ShouldDetectVehicle().
    /// </summary>
    public int CompareIntersectionPriority(TrafficTestVehicle other)
    {
        if (other == null)
            return -1;

        return gameObject.GetEntityId().CompareTo(
            other.gameObject.GetEntityId());
    }

    private bool HandleIntersectionControl()
    {
        if (intersectionManager == null ||
            roadNetwork == null ||
            gridManager == null ||
            path == null ||
            path.Count == 0)
        {
            return false;
        }

        int nearestPathIndex = GetNearestPathIndex();
        bool releasedReservationThisFrame = false;

        // Keep the reservation until the vehicle has moved completely past
        // the junction along its route. Releasing it earlier can allow a
        // crossing vehicle to visually overlap this vehicle.
        if (hasIntersectionReservation)
        {
            int releaseIndex = reservedIntersectionPathIndex +
                               Mathf.Max(1, intersectionClearModules);

            bool routeCleared = nearestPathIndex >= releaseIndex;
            bool pathEnded = nearestPathIndex >= path.Count - 1;

            if (routeCleared || pathEnded)
            {
                intersectionManager.Release(
                    reservedIntersection,
                    this);

                Log(
                    $"INTERSECTION RELEASED | Vehicle: {name} | " +
                    $"Intersection: {reservedIntersection}");

                hasIntersectionReservation = false;
                reservedIntersectionPathIndex = -1;
                releasedReservationThisFrame = true;
            }
            else
            {
                // This vehicle may continue through the intersection it owns.
                return false;
            }
        }

        // Find the next intersection on the remaining route.
        int nextIntersectionIndex = -1;
        Vector2Int nextIntersection = Vector2Int.zero;

        int scanStart = Mathf.Max(
            0,
            nearestPathIndex + (releasedReservationThisFrame ? 1 : 0));

        for (int i = scanStart; i < path.Count; i++)
        {
            Vector2Int anchor = roadNetwork.GetRoadAnchor(path[i]);

            if (!roadNetwork.IsIntersection(anchor))
                continue;

            nextIntersectionIndex = i;
            nextIntersection = anchor;
            break;
        }

        if (nextIntersectionIndex < 0)
        {
            if (waitingForIntersection)
            {
                intersectionManager.CancelRequest(this);
                waitingForIntersection = false;
                requestedIntersectionPathIndex = -1;
            }

            return false;
        }

        int holdingPathIndex = Mathf.Max(
            0,
            nextIntersectionIndex - Mathf.Max(0, intersectionLookAheadModules));

        // Before the holding area, let normal smoothed movement continue.
        if (nearestPathIndex < holdingPathIndex)
            return false;

        // If the next intersection changed because the route changed, cancel
        // the old request before submitting the new one.
        if (waitingForIntersection &&
            requestedIntersection != nextIntersection)
        {
            intersectionManager.CancelRequest(this);
            waitingForIntersection = false;
        }

        if (!waitingForIntersection)
        {
            requestedIntersection = nextIntersection;
            requestedIntersectionPathIndex = nextIntersectionIndex;
            waitingForIntersection = true;

            intersectionManager.RequestEntry(
                requestedIntersection,
                this);

            Log(
                $"INTERSECTION REQUESTED | Vehicle: {name} | " +
                $"Intersection: {requestedIntersection} | " +
                $"Holding Path Index: {holdingPathIndex}");
        }

        if (intersectionManager.HasReservation(
                requestedIntersection,
                this))
        {
            reservedIntersection = requestedIntersection;
            reservedIntersectionPathIndex = requestedIntersectionPathIndex;
            hasIntersectionReservation = true;
            waitingForIntersection = false;
            requestedIntersectionPathIndex = -1;

            Log(
                $"INTERSECTION GRANTED | Vehicle: {name} | " +
                $"Intersection: {reservedIntersection}");

            // Permission has been granted, so movement may continue this frame.
            return false;
        }

        // Brake while waiting. Do not advance the movement waypoint index.
        currentSpeed = trafficFollowing.BrakeToStop(currentSpeed);

        debugTrafficDecision =
            $"Waiting for intersection {requestedIntersection}";

        return true;
    }

    private int GetNearestPathIndex()
    {
        if (path == null || path.Count == 0 || roadNetwork == null || gridManager == null)
            return 0;

        int nearestIndex = 0;
        float nearestDistance = float.MaxValue;
        Vector3 currentPosition = transform.position;
        currentPosition.y = 0f;

        for (int i = 0; i < path.Count; i++)
        {
            Vector3 roadPosition = GetRoadWorldPosition(path[i]);
            roadPosition.y = 0f;

            float distance = (roadPosition - currentPosition).sqrMagnitude;

            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearestIndex = i;
            }
        }

        return nearestIndex;
    }

    private void OnDisable()
    {
        // Clean up parking reservations when this vehicle
        // is disabled or destroyed.
        if (parkingSpace != null)
        {
            parkingSpace.CancelReservation(gameObject);
            parkingSpace.ReleaseVehicle(gameObject);
        }


        if (intersectionManager != null)
        {
            intersectionManager.CancelRequest(this);

            if (hasIntersectionReservation)
            {
                intersectionManager.Release(reservedIntersection, this);
            }
        }

        hasIntersectionReservation = false;
        waitingForIntersection = false;
        reservedIntersectionPathIndex = -1;
        requestedIntersectionPathIndex = -1;
    }

    private void HandleRoadPathFinished()
    {
        if (state == VehicleState.DrivingToRoadsideDropoff)
        {
            state = VehicleState.WaitingAtRoadsideDropoff;
            roadsideDepartureTime =
                GameTimeManager.SimulationTime + roadsideDropoffDuration;
            currentSpeed = 0f;
            RoadsideDropoffStarted?.Invoke(this);
            return;
        }

        if (state == VehicleState.DrivingToParking)
        {
            BeginParkingEntry();
            return;
        }

        if (state == VehicleState.DrivingToExit)
        {
            Log(
                $"TRAFFIC ARRIVED AT EXIT | Cell: {exitCell}");

            state = VehicleState.Arrived;
            Exited?.Invoke(this);
            Destroy(gameObject);
        }
    }

    // ---------------------------------------------------------
    // TRAFFIC FOLLOWING
    // ---------------------------------------------------------

    private float GetTrafficFollowingSpeed()
    {
        bool skipFollowing =
            hasIntersectionReservation &&
            intersectionManager != null &&
            intersectionManager.HasReservation(reservedIntersection, this);

        float result = trafficFollowing.GetFollowingSpeed(
            speed,
            currentSpeed,
            path,
            roadNetwork,
            gridManager,
            skipFollowing,
            out float followingDistance);

        debugBlockingCollider = "None";
        debugBlockingVehicleState = "None";
        debugBlockingDistance = float.IsPositiveInfinity(followingDistance)
            ? 0f
            : followingDistance;
        debugTrafficDecision = float.IsPositiveInfinity(followingDistance)
            ? "No vehicle on the same route ahead"
            : $"Maintaining route gap: {followingDistance:F2}m";

        currentSpeed = result;
        return currentSpeed;
    }

    private bool ShouldBlockTrafficCollider(Collider collider)
    {
        if (collider == null)
            return false;

        TrafficTestVehicle normalVehicle = collider.GetComponentInParent<TrafficTestVehicle>();
        if (normalVehicle == this)
            return false;

        if (normalVehicle != null)
        {
            if (ShouldIgnoreIntersectionWaitingVehicle(normalVehicle))
                return false;
            return ShouldDetectVehicle(normalVehicle);
        }

        CargoDeliveryTruck cargoTruck = collider.GetComponentInParent<CargoDeliveryTruck>();
        if (cargoTruck != null)
        {
            CargoDeliveryTruck.TruckState truckState = cargoTruck.CurrentState;
            return truckState != CargoDeliveryTruck.TruckState.Idle &&
                   truckState != CargoDeliveryTruck.TruckState.WaitingForCargoZone &&
                   truckState != CargoDeliveryTruck.TruckState.Unloading &&
                   truckState != CargoDeliveryTruck.TruckState.Arrived;
        }

        GarbageCollectorController garbageCollector =
            collider.GetComponentInParent<GarbageCollectorController>();
        return garbageCollector != null && garbageCollector.IsActiveOnRoad;
    }

private bool ShouldDetectVehicle(TrafficTestVehicle vehicle)
    {
        if (vehicle == null || vehicle == this)
            return false;

        // Ignore vehicles that are not actively participating in traffic.
        if (vehicle.state == VehicleState.Parked ||
            vehicle.state == VehicleState.Idle ||
            vehicle.state == VehicleState.Arrived)
        {
            return false;
        }

        // Preserve existing parking behavior:
        // A vehicle leaving parking does not wait for road traffic
        // or for vehicles performing parking maneuvers.
        if (state == VehicleState.LeavingParking)
        {
            if (vehicle.state == VehicleState.WaitingForParking ||
                vehicle.state == VehicleState.AligningParkingApproach ||
                vehicle.state == VehicleState.ApproachingParkingEntry ||
                vehicle.state == VehicleState.EnteringParking ||
                vehicle.state == VehicleState.MovingIntoParking)
            {
                return false;
            }

            if (vehicle.state == VehicleState.DrivingToParking ||
                vehicle.state == VehicleState.DrivingToExit)
            {
                return false;
            }
        }

        // Road traffic must still detect a vehicle leaving parking.
        if (vehicle.state == VehicleState.LeavingParking)
        {
            if (state == VehicleState.DrivingToParking ||
                state == VehicleState.DrivingToExit)
            {
                return true;
            }
        }

        // No entity-ID crossing priority here.
        // IntersectionManager controls intersection entry.
        // Keep detecting moving vehicles for normal traffic following.
        return true;
    }

    private bool ShouldIgnoreIntersectionWaitingVehicle(
    TrafficTestVehicle other)
    {
        if (other == null)
            return false;

        // This vehicle must own an intersection reservation.
        if (!hasIntersectionReservation)
            return false;

        if (intersectionManager == null)
            return false;

        // The other vehicle must actually be waiting for an intersection.
        if (!other.waitingForIntersection)
            return false;

        // Both vehicles must be approaching the same intersection.
        if (reservedIntersection != other.requestedIntersection)
            return false;

        // Verify that this vehicle still owns the reservation.
        return intersectionManager.HasReservation(
            reservedIntersection,
            this);
    }

    // ---------------------------------------------------------
    // WORLD POSITIONS AND MOVEMENT
    // ---------------------------------------------------------

    private Vector3 GetRoadWorldPosition(Vector2Int cell)
    {
        Vector3 position =
            roadNetwork.GetRoadCenterWorldPosition(
                cell,
                gridManager);

        position.y += heightOffset;

        return position;
    }

    private Vector3 GetParkingWorldPosition(ParkingSpace space)
    {
        PlacedBuilding building =
            space.GetComponent<PlacedBuilding>();

        Vector3 position =
            gridManager.GridToWorld(building.Origin);

        position += new Vector3(
            building.Width * gridManager.CellSize * 0.5f,
            0f,
            building.Depth * gridManager.CellSize * 0.5f);

        position.y += heightOffset;

        return position;
    }

    private void MoveTowards(
        Vector3 targetPosition,
        float movementSpeed)
    {
        Vector3 movement =
            targetPosition - transform.position;

        movement.y = 0f;

        if (movement.sqrMagnitude > 0.001f)
        {
            Quaternion targetRotation =
                Quaternion.LookRotation(
                    movement.normalized,
                    Vector3.up);

            transform.rotation =
                Quaternion.Slerp(
                    transform.rotation,
                    targetRotation,
                    rotationSpeed * GameTimeManager.SimulationDeltaTime);
        }

        transform.position =
            Vector3.MoveTowards(
                transform.position,
                targetPosition,
                Mathf.Max(0f, movementSpeed) * GameTimeManager.SimulationDeltaTime);
    }

    private void LogPath(string title)
    {
        string pathText = "";

        foreach (Vector2Int cell in path)
        {
            pathText += cell + " ";
        }

        Log($"{title}: {pathText}");
    }

    // ---------------------------------------------------------
    // TRAFFIC SENSOR GIZMOS
    // ---------------------------------------------------------


    private void Log(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole)
            return;

        if (context != null)
            Debug.Log(message, context);
        else
            Debug.Log(message);
    }

    private void LogWarning(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole)
            return;

        if (context != null)
            Debug.LogWarning(message, context);
        else
            Debug.LogWarning(message);
    }

    private void LogError(object message, UnityEngine.Object context = null)
    {
        if (!logToConsole)
            return;

        if (context != null)
            Debug.LogError(message, context);
        else
            Debug.LogError(message);
    }

}