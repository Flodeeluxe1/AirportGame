using UnityEngine;
using UnityEngine.UIElements;

public static class BuildPointerUIBlocker
{
    public static bool IsPointerOverBuildUI(
        VisualElement buildWindow,
        VisualElement bottomBar,
        Vector2 mousePosition)
    {
        bool hasBuildWindow =
            buildWindow != null && buildWindow.panel != null;
        bool hasBottomBar =
            bottomBar != null && bottomBar.panel != null;

        if (!hasBuildWindow && !hasBottomBar)
            return false;

        return (hasBuildWindow &&
                buildWindow.worldBound.Contains(mousePosition)) ||
               (hasBottomBar &&
                bottomBar.worldBound.Contains(mousePosition));
    }
}
