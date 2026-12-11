using UnityEngine;

public static class BuildGroundRaycaster
{
    public static bool TryGetHit(
        Camera camera,
        Vector2 screenPosition,
        LayerMask groundLayer,
        out Ray ray,
        out RaycastHit hit)
    {
        ray = default;
        hit = default;

        if (camera == null)
            return false;

        ray = camera.ScreenPointToRay(screenPosition);
        return Physics.Raycast(ray, out hit, 1000f, groundLayer);
    }
}
