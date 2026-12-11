using UnityEngine;

/// <summary>
/// Shared ground-vehicle steering and point-to-point movement.
/// Vehicle controllers retain route, speed and state decisions; this helper
/// applies the common rotation and transform movement step.
/// </summary>
public static class RoadVehicleMovementUtility
{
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
