using UnityEngine;

/// <summary>
/// Shared ground-vehicle steering and point-to-point movement.
/// Vehicle controllers retain route, speed and state decisions; this helper
/// applies the common rotation and transform movement step.
/// </summary>
public static class RoadVehicleMovementUtility
{
    public static bool AdvanceTowardsWaypoint(
        Transform vehicle,
        Vector3 target,
        float speed,
        float rotationSpeed,
        float waypointTolerance,
        ref float remainingTime)
    {
        if (vehicle == null)
            return false;

        Vector3 offset = target - vehicle.position;
        offset.y = 0f;
        float distance = offset.magnitude;

        if (distance <= waypointTolerance)
        {
            vehicle.position = target;
            return true;
        }

        if (speed <= 0.001f || remainingTime <= 0f)
            return false;

        float timeToTarget = distance / speed;
        float segmentTime = Mathf.Min(remainingTime, timeToTarget);
        Vector3 direction = offset / distance;

        Quaternion targetRotation =
            Quaternion.LookRotation(direction, Vector3.up);

        vehicle.rotation = Quaternion.Slerp(
            vehicle.rotation,
            targetRotation,
            Mathf.Clamp01(rotationSpeed * segmentTime));

        if (segmentTime >= timeToTarget)
        {
            vehicle.position = target;
            remainingTime -= segmentTime;
            return true;
        }

        vehicle.position += direction * speed * segmentTime;
        remainingTime -= segmentTime;
        return false;
    }

    public static void MoveTowards(
        Transform vehicle,
        Vector3 target,
        float speed,
        float rotationSpeed,
        float deltaTime,
        bool preserveCurrentHeight,
        bool clampNegativeSpeed,
        float rotationThresholdSqr = 0.0001f)
    {
        if (vehicle == null)
            return;

        Vector3 offset = target - vehicle.position;
        offset.y = 0f;

        if (offset.sqrMagnitude > rotationThresholdSqr)
        {
            Quaternion targetRotation =
                Quaternion.LookRotation(offset.normalized, Vector3.up);

            vehicle.rotation = Quaternion.Slerp(
                vehicle.rotation,
                targetRotation,
                rotationSpeed * deltaTime);
        }

        if (preserveCurrentHeight)
            target.y = vehicle.position.y;

        float movementSpeed = clampNegativeSpeed
            ? Mathf.Max(0f, speed)
            : speed;

        vehicle.position = Vector3.MoveTowards(
            vehicle.position,
            target,
            movementSpeed * deltaTime);
    }
}
