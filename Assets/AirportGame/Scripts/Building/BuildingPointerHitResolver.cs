using UnityEngine;

/// <summary>
/// Resolves the nearest physical object under a screen-space pointer.
/// Callers decide what actions are valid for that hit; they must not
/// continue through the hit to interact with an object behind it.
/// </summary>
public static class BuildingPointerHitResolver
{
    private const float MAX_RAY_DISTANCE = 1000f;

    public static bool TryGetFirstHit(
        Camera camera,
        Vector2 screenPosition,
        out RaycastHit hit,
        out PlacedBuilding building)
    {
        hit = default;
        building = null;

        if (camera == null)
            return false;

        Ray ray = camera.ScreenPointToRay(screenPosition);

        if (!Physics.Raycast(
                ray,
                out hit,
                MAX_RAY_DISTANCE))
        {
            return false;
        }

        if (hit.collider != null)
        {
            building =
                hit.collider.GetComponentInParent<PlacedBuilding>();
        }

        return true;
    }
}
