using UnityEngine;

public static class BoxColliderGroundAlignmentUtility
{
    /// <summary>
    /// Calculates the world-space bottom of a BoxCollider without relying on
    /// Collider.bounds, which may be stale immediately after a Transform change.
    /// </summary>
    public static bool TryGetWorldBottomY(
        BoxCollider boxCollider,
        out float bottomY)
    {
        bottomY = 0f;

        if (boxCollider == null || !boxCollider.enabled)
            return false;

        Transform colliderTransform = boxCollider.transform;

        Vector3 worldCenter =
            colliderTransform.TransformPoint(boxCollider.center);

        Vector3 halfAxisX =
            colliderTransform.TransformVector(
                Vector3.right * (boxCollider.size.x * 0.5f));

        Vector3 halfAxisY =
            colliderTransform.TransformVector(
                Vector3.up * (boxCollider.size.y * 0.5f));

        Vector3 halfAxisZ =
            colliderTransform.TransformVector(
                Vector3.forward * (boxCollider.size.z * 0.5f));

        float worldHalfHeight =
            Mathf.Abs(halfAxisX.y) +
            Mathf.Abs(halfAxisY.y) +
            Mathf.Abs(halfAxisZ.y);

        bottomY = worldCenter.y - worldHalfHeight;
        return true;
    }
}
