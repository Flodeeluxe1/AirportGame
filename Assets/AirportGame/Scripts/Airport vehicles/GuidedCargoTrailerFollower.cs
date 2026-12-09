
using System.Collections.Generic;
using UnityEngine;

public struct TrailerPathPose
{
    // -1 identifies the tug; zero and above identify trailer-chain slots.
    public int TrailerIndex;
    public float SimulationTime;
    public Vector3 Position;
    public Quaternion Rotation;

    public TrailerPathPose(
        int trailerIndex,
        float simulationTime,
        Vector3 position,
        Quaternion rotation)
    {
        TrailerIndex = trailerIndex;
        SimulationTime = simulationTime;
        Position = position;
        Rotation = rotation;
    }
}

[DisallowMultipleComponent]
public class GuidedCargoTrailerFollower : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;

    [Header("References")]
    [Tooltip("Legacy single trailer reference. Normally assigned by the lot spawner.")]
    [SerializeField] private Transform trailer;

    [Tooltip("An empty child Transform at the rear towing point of the tug.")]
    [SerializeField] private Transform tugHitchPoint;

    [Header("Trailer Capacity")]
    [Min(1)]
    [SerializeField] private int cargoCapacityPerTrailer = 10;

    [Header("Trailer Position")]
    [Min(0.1f)]
    [Tooltip("Distance between the tug hitch and the first trailer.")]
    [SerializeField] private float hitchToTrailerDistance = 1.25f;

    [Min(0.1f)]
    [Tooltip("Distance between each trailer in the trailer chain.")]
    [SerializeField] private float trailerToTrailerDistance = 2.6f;

    [Min(0.1f)]
    [Tooltip("Maximum speed at which trailers catch up.")]
    [SerializeField] private float followSpeed = 8f;

    [Min(0.1f)]
    [Tooltip("How quickly trailers rotate to follow the vehicle in front.")]
    [SerializeField] private float rotationSpeed = 5f;

    [Header("Initialization")]
    [Tooltip("Position the assigned trailer behind the tug when play starts.")]
    [SerializeField] private bool positionTrailerAtStart = true;

    [Header("Debug")]

    [SerializeField] private bool showDebugMessages = true;
    [SerializeField] private bool isInitialized;
    [SerializeField] private float currentHitchDistance;

    private readonly List<Transform> trailers =
        new List<Transform>();

    private readonly List<float> trailerHeights =
        new List<float>();

    private bool hasExplicitTrailerSet;
    private float pendingSimulationTime;

    // Reused buffers for non-mutating route prediction.
    private Vector3[] simulatedTrailerPositions = new Vector3[0];
    private Quaternion[] simulatedTrailerRotations = new Quaternion[0];
    private float[] simulatedTrailerHeights = new float[0];

    public int AttachedTrailerCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < trailers.Count; i++)
            {
                if (trailers[i] != null)
                    count++;
            }

            return count;
        }
    }

    /// <summary>
    /// Number of slots in the configured trailer chain, including any
    /// temporarily missing references. Use GetAttachedTrailer to inspect
    /// individual entries.
    /// </summary>
    public int TrailerChainSlotCount => trailers.Count;

    public Transform TugHitchPoint => tugHitchPoint;
    public float HitchToTrailerDistance => hitchToTrailerDistance;
    public float TrailerToTrailerDistance => trailerToTrailerDistance;
    public float TrailerFollowSpeed => followSpeed;
    public float TrailerRotationSpeed => rotationSpeed;

    /// <summary>
    /// Returns the attached trailer at the requested chain index, or null
    /// when the index is outside the chain or that slot is currently empty.
    /// </summary>
    public Transform GetAttachedTrailer(int index)
    {
        if (index < 0 || index >= trailers.Count)
            return null;

        return trailers[index];
    }

    public int CargoCapacityPerTrailer =>
        Mathf.Max(1, cargoCapacityPerTrailer);

    public int TotalCargoCapacity =>
        AttachedTrailerCount * CargoCapacityPerTrailer;

    public void SetTrailer(Transform trailerTransform)
    {
        Transform[] newTrailers = trailerTransform != null
            ? new[] { trailerTransform }
            : new Transform[0];

        SetTrailers(newTrailers);
    }

    public void SetTrailers(Transform[] trailerTransforms)
    {
        hasExplicitTrailerSet = true;
        trailers.Clear();
        trailerHeights.Clear();
        pendingSimulationTime = 0f;

        if (trailerTransforms == null)
            return;

        foreach (Transform trailerTransform in trailerTransforms)
        {
            if (trailerTransform == null)
                continue;

            if (trailerTransform == transform ||
                trailerTransform.IsChildOf(transform))
            {
                LogError(
                    "GuidedCargoTrailerFollower: A trailer must be a " +
                    "separate scene object, not a child of the tug.",
                    this
                );
                continue;
            }

            trailers.Add(trailerTransform);
            trailerHeights.Add(trailerTransform.position.y);
        }

        if (tugHitchPoint == null)
        {
            LogError(
                "GuidedCargoTrailerFollower: Tug Hitch Point is not assigned.",
                this
            );
            return;
        }

        isInitialized = true;

        if (showDebugMessages && trailers.Count > 0)
        {
            Log(
                $"Guided trailer chain initialized with {trailers.Count} trailer(s).",
                this
            );
        }
    }

    public void ClearTrailers()
    {
        trailers.Clear();
        trailerHeights.Clear();
        pendingSimulationTime = 0f;

        isInitialized = false;

        if (showDebugMessages)
        {
            Log(
                "GuidedCargoTrailerFollower: Trailer chain detached.",
                this
            );
        }
    }

    private void Start()
    {
        if (tugHitchPoint == null)
        {
            LogError(
                "GuidedCargoTrailerFollower: Tug Hitch Point is not assigned.",
                this
            );

            enabled = false;
            return;
        }

        // Preserve support for a trailer assigned directly in the Inspector.
        if (!hasExplicitTrailerSet && trailer != null && trailers.Count == 0)
        {
            SetTrailers(new[] { trailer });

            if (positionTrailerAtStart && trailers.Count > 0)
                PositionTrailerBehindTug();
        }
    }

    private void LateUpdate()
    {
        if (!isInitialized ||
            trailers.Count == 0 ||
            tugHitchPoint == null)
        {
            return;
        }

        // Once the complete trailer chain has settled behind the tug,
        // there is no movement work to perform. This is especially important
        // at high simulation speeds, where otherwise the bounded catch-up
        // loop would run hundreds of times every frame while parked.
        if (IsTrailerChainSettled())
        {
            pendingSimulationTime = 0f;
            return;
        }

        // Keep trailer motion independent of Unity's capped timeScale.
        // Bounded substeps preserve gradual following and rotation at high
        // speeds without allowing an unbounded catch-up loop.
        const float maximumSimulationStep = 0.1f;
        const int maximumStepsPerFrame = 192;

        SimulationMovementUtility.AccumulateTime(
            ref pendingSimulationTime,
            GameTimeManager.SimulationDeltaTime);

        int steps = 0;
        while (steps < maximumStepsPerFrame &&
               SimulationMovementUtility.TryConsumeStep(
                   ref pendingSimulationTime,
                   maximumSimulationStep,
                   out float step))
        {
            UpdateTrailerChain(step);
            steps++;
        }
    }

    private bool IsTrailerChainSettled()
    {
        const float positionToleranceSqr = 0.0004f;
        const float rotationToleranceDegrees = 0.5f;

        for (int i = 0; i < trailers.Count; i++)
        {
            Transform currentTrailer = trailers[i];

            if (currentTrailer == null)
                continue;

            Transform objectInFront = i == 0
                ? tugHitchPoint
                : trailers[i - 1];

            if (objectInFront == null)
                continue;

            Vector3 directionToFront =
                objectInFront.position - currentTrailer.position;

            directionToFront.y = 0f;

            if (directionToFront.sqrMagnitude < 0.0001f)
                continue;

            directionToFront.Normalize();

            float spacing = i == 0
                ? hitchToTrailerDistance
                : trailerToTrailerDistance;

            Vector3 targetPosition =
                objectInFront.position - directionToFront * spacing;

            targetPosition.y = trailerHeights[i];

            if ((currentTrailer.position - targetPosition).sqrMagnitude >
                positionToleranceSqr)
            {
                return false;
            }

            Quaternion targetRotation =
                Quaternion.LookRotation(directionToFront, Vector3.up);

            if (Quaternion.Angle(currentTrailer.rotation, targetRotation) >
                rotationToleranceDegrees)
            {
                return false;
            }
        }

        return true;
    }

    private void UpdateTrailerChain(float deltaTime)
    {
        for (int i = 0; i < trailers.Count; i++)
        {
            Transform currentTrailer = trailers[i];

            if (currentTrailer == null)
                continue;

            Transform objectInFront = i == 0
                ? tugHitchPoint
                : trailers[i - 1];

            if (objectInFront == null)
                continue;

            Vector3 directionToFront =
                objectInFront.position - currentTrailer.position;

            directionToFront.y = 0f;

            if (directionToFront.sqrMagnitude < 0.0001f)
                continue;

            currentHitchDistance = directionToFront.magnitude;
            directionToFront.Normalize();

            float spacing = i == 0
                ? hitchToTrailerDistance
                : trailerToTrailerDistance;

            Vector3 targetPosition =
                objectInFront.position -
                directionToFront * spacing;

            targetPosition.y = trailerHeights[i];

            currentTrailer.position = Vector3.MoveTowards(
                currentTrailer.position,
                targetPosition,
                followSpeed * deltaTime
            );

            Quaternion targetRotation =
                Quaternion.LookRotation(directionToFront, Vector3.up);

            float rotationLerp = 1f - Mathf.Exp(-rotationSpeed * deltaTime);
            currentTrailer.rotation = Quaternion.Slerp(
                currentTrailer.rotation,
                targetRotation,
                rotationLerp
            );
        }
    }

    /// <summary>
    /// Predicts the trailer chain while the tug follows a candidate route.
    /// The simulation mirrors the current forward-only tug movement and
    /// GuidedCargoTrailerFollower update equations without moving scene objects.
    /// Results are appended to the caller's reusable list.
    /// </summary>
    public bool TrySimulateRoute(
        List<Vector3> tugPath,
        float tugMovementSpeed,
        float tugRotationSpeed,
        float waypointArrivalDistance,
        float simulationStep,
        List<TrailerPathPose> predictedPoses,
        bool includeTrailerChain,
        out string failureReason)
    {
        failureReason = null;

        if (tugPath == null || tugPath.Count == 0)
        {
            failureReason = "The tug route is empty.";
            return false;
        }

        if (predictedPoses == null)
        {
            failureReason = "The predicted-pose output list is null.";
            return false;
        }

        int trailerCount = includeTrailerChain ? trailers.Count : 0;
        if (includeTrailerChain && trailerCount > 0 && tugHitchPoint == null)
        {
            failureReason = "The tug hitch point is not assigned.";
            return false;
        }

        // The simulator also predicts the tug itself when no trailers are
        // attached, allowing the movement planner to validate its footprint
        // consistently for empty and loaded trips.
        EnsureSimulationBuffers(trailerCount);
        predictedPoses.Clear();

        for (int i = 0; i < trailerCount; i++)
        {
            Transform currentTrailer = trailers[i];
            simulatedTrailerPositions[i] = currentTrailer != null
                ? currentTrailer.position
                : Vector3.zero;
            simulatedTrailerRotations[i] = currentTrailer != null
                ? currentTrailer.rotation
                : Quaternion.identity;
            simulatedTrailerHeights[i] = currentTrailer != null
                ? currentTrailer.position.y
                : 0f;
        }

        Vector3 tugPosition = transform.position;
        Quaternion tugRotation = transform.rotation;
        Vector3 hitchOffset = includeTrailerChain && tugHitchPoint != null
            ? Quaternion.Inverse(transform.rotation) *
                (tugHitchPoint.position - transform.position)
            : Vector3.zero;

        float stepDuration = Mathf.Clamp(simulationStep, 0.02f, 0.1f);
        float speed = Mathf.Max(0.1f, tugMovementSpeed);
        float turnSpeed = Mathf.Max(0.1f, tugRotationSpeed);
        float arrivalDistance = Mathf.Max(0.001f, waypointArrivalDistance);
        float simulationTime = 0f;
        int waypointIndex = 0;
        const int maximumSimulationSteps = 10000;

        AppendPredictedPoses(
            predictedPoses,
            simulationTime,
            tugPosition,
            tugRotation,
            trailerCount);

        for (int stepIndex = 0;
             waypointIndex < tugPath.Count && stepIndex < maximumSimulationSteps;
             stepIndex++)
        {
            float remainingTime = stepDuration;

            // Match AirportGroundVehicleMovement's waypoint traversal:
            // movement is along the current segment while rotation eases
            // independently toward that segment's direction.
            while (remainingTime > 0.0001f && waypointIndex < tugPath.Count)
            {
                Vector3 waypoint = tugPath[waypointIndex];
                Vector3 direction = waypoint - tugPosition;
                direction.y = 0f;
                float distance = direction.magnitude;

                if (distance <= arrivalDistance)
                {
                    tugPosition = new Vector3(
                        waypoint.x,
                        tugPosition.y,
                        waypoint.z);
                    waypointIndex++;
                    continue;
                }

                float timeToWaypoint = distance / speed;
                float segmentTime = Mathf.Min(remainingTime, timeToWaypoint);
                Quaternion targetRotation = Quaternion.LookRotation(
                    direction.normalized,
                    Vector3.up);
                tugRotation = Quaternion.Slerp(
                    tugRotation,
                    targetRotation,
                    Mathf.Clamp01(turnSpeed * segmentTime));

                if (segmentTime >= timeToWaypoint)
                {
                    tugPosition = new Vector3(
                        waypoint.x,
                        tugPosition.y,
                        waypoint.z);
                    waypointIndex++;
                }
                else
                {
                    tugPosition += direction.normalized * (speed * segmentTime);
                }

                remainingTime -= segmentTime;
            }

            simulationTime += stepDuration;
            if (includeTrailerChain && trailerCount > 0)
            {
                Vector3 hitchPosition = tugPosition + tugRotation * hitchOffset;
                UpdateSimulatedTrailerChain(stepDuration, hitchPosition);
            }
            AppendPredictedPoses(
                predictedPoses,
                simulationTime,
                tugPosition,
                tugRotation,
                trailerCount);
        }

        if (waypointIndex < tugPath.Count)
        {
            predictedPoses.Clear();
            failureReason =
                "Tug route simulation exceeded the 10,000-step safety limit.";
            return false;
        }

        return true;
    }

    private void EnsureSimulationBuffers(int requiredCount)
    {
        if (simulatedTrailerPositions.Length == requiredCount)
            return;

        simulatedTrailerPositions = new Vector3[requiredCount];
        simulatedTrailerRotations = new Quaternion[requiredCount];
        simulatedTrailerHeights = new float[requiredCount];
    }

    private void UpdateSimulatedTrailerChain(
        float deltaTime,
        Vector3 hitchPosition)
    {
        for (int i = 0; i < trailers.Count; i++)
        {
            if (trailers[i] == null)
                continue;

            Vector3 objectInFrontPosition = i == 0
                ? hitchPosition
                : simulatedTrailerPositions[i - 1];

            if (i > 0 && trailers[i - 1] == null)
                continue;

            Vector3 directionToFront =
                objectInFrontPosition - simulatedTrailerPositions[i];
            directionToFront.y = 0f;

            if (directionToFront.sqrMagnitude < 0.0001f)
                continue;

            directionToFront.Normalize();
            float spacing = i == 0
                ? hitchToTrailerDistance
                : trailerToTrailerDistance;

            Vector3 targetPosition =
                objectInFrontPosition - directionToFront * spacing;
            targetPosition.y = simulatedTrailerHeights[i];

            simulatedTrailerPositions[i] = Vector3.MoveTowards(
                simulatedTrailerPositions[i],
                targetPosition,
                followSpeed * deltaTime);

            Quaternion targetRotation = Quaternion.LookRotation(
                directionToFront,
                Vector3.up);
            float rotationLerp = 1f - Mathf.Exp(-rotationSpeed * deltaTime);
            simulatedTrailerRotations[i] = Quaternion.Slerp(
                simulatedTrailerRotations[i],
                targetRotation,
                rotationLerp);
        }
    }

    private void AppendPredictedPoses(
        List<TrailerPathPose> output,
        float simulationTime,
        Vector3 tugPosition,
        Quaternion tugRotation,
        int trailerCount)
    {
        output.Add(new TrailerPathPose(
            -1,
            simulationTime,
            tugPosition,
            tugRotation));

        for (int i = 0; i < trailerCount; i++)
        {
            if (trailers[i] == null)
                continue;

            output.Add(new TrailerPathPose(
                i,
                simulationTime,
                simulatedTrailerPositions[i],
                simulatedTrailerRotations[i]));
        }
    }

    private void PositionTrailerBehindTug()
    {
        if (trailers.Count == 0 || tugHitchPoint == null)
            return;

        Vector3 tugForward = transform.forward;
        tugForward.y = 0f;

        if (tugForward.sqrMagnitude < 0.0001f)
            tugForward = Vector3.forward;

        tugForward.Normalize();

        Transform firstTrailer = trailers[0];

        firstTrailer.rotation = Quaternion.LookRotation(
            tugForward,
            Vector3.up
        );

        firstTrailer.position =
            tugHitchPoint.position -
            tugForward * hitchToTrailerDistance;

        Vector3 position = firstTrailer.position;
        position.y = trailerHeights[0];
        firstTrailer.position = position;
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}
