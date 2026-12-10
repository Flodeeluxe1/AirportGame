using UnityEngine;

/// <summary>
/// Resolves pointer hits for building interactions.
/// Callers choose the layer and trigger policy explicitly and then decide
/// whether the nearest physical hit is valid for their action.
/// </summary>
public static class BuildingPointerHitResolver
{
    private const float MAX_RAY_DISTANCE = 1000f;

    /// <summary>
    /// Resolves the nearest physical hit using Unity's standard default
    /// raycast layers and the project's global trigger-query setting.
    /// This overload preserves the behavior of existing callers.
    /// </summary>
    public static bool TryGetFirstHit(
        Camera camera,
        Vector2 screenPosition,
        out RaycastHit hit,
        out PlacedBuilding building)
    {
        return TryGetFirstHit(
            camera,
            screenPosition,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.UseGlobal,
            out hit,
            out building
        );
    }

    /// <summary>
    /// Resolves the nearest physical hit using an explicit layer mask and
    /// trigger policy. A non-building hit is still returned and blocks
    /// interactions with objects farther along the ray.
    /// </summary>
    public static bool TryGetFirstHit(
        Camera camera,
        Vector2 screenPosition,
        int layerMask,
        QueryTriggerInteraction triggerInteraction,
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
                MAX_RAY_DISTANCE,
                layerMask,
                triggerInteraction))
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
