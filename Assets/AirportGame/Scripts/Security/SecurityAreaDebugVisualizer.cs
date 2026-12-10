using UnityEngine;

/// <summary>
/// Scene-view overlay for SecurityAreaClassifier.
/// Attach to the same GridManager GameObject as the classifier.
/// In Play mode, use the on-screen controls to replay the recorded flood-fill.
/// </summary>
[DisallowMultipleComponent]
public sealed class SecurityAreaDebugVisualizer : MonoBehaviour
{
    private static readonly string[] FloodToolbarOptions =
        { "Public flood", "Runway flood" };

    [SerializeField] private SecurityAreaClassifier classifier;
    [SerializeField] private bool showAreaCells = true;
    [SerializeField] private bool showBlockingEdges = true;
    [SerializeField] private bool showFloodReplay = true;
    [SerializeField, Range(0.1f, 1f)] private float cellFill = 0.82f;
    [SerializeField, Min(0f)] private float verticalOffset = 0.08f;
    [SerializeField, Min(1f)] private float replayCellsPerSecond = 20f;
    [SerializeField] private bool autoPlayOnNewTrace = true;

    private GridManager gridManager;
    private bool replayRunwayFlood;
    private bool isPlaying;
    private int replayStep;
    private int observedTraceVersion = -1;
    private float replayStepAccumulator;

    private void Update()
    {
        if (!showFloodReplay || classifier == null || !classifier.IsReady)
            return;

        if (observedTraceVersion != classifier.FloodTraceVersion)
        {
            observedTraceVersion = classifier.FloodTraceVersion;
            replayStep = 0;
            replayStepAccumulator = 0f;
            isPlaying = autoPlayOnNewTrace;
        }

        if (!isPlaying)
            return;

        int traceCount = GetSelectedTraceCount();
        if (replayStep >= traceCount)
        {
            isPlaying = false;
            return;
        }

        replayStepAccumulator += Time.unscaledDeltaTime * replayCellsPerSecond;
        int stepsToAdvance = Mathf.FloorToInt(replayStepAccumulator);
        if (stepsToAdvance <= 0)
            return;

        replayStepAccumulator -= stepsToAdvance;
        replayStep = Mathf.Min(traceCount, replayStep + stepsToAdvance);
        if (replayStep >= traceCount)
            isPlaying = false;
    }

    private void OnDrawGizmos()
    {
        if (!showAreaCells)
            return;

        ResolveReferences();
        if (classifier == null || gridManager == null || !classifier.IsReady)
            return;

        float size = gridManager.CellSize * cellFill;
        Vector3 cubeSize = new Vector3(size, 0.035f, size);

        for (int z = 0; z < gridManager.Height; z++)
        {
            for (int x = 0; x < gridManager.Width; x++)
            {
                SecurityArea area = classifier.GetArea(new Vector2Int(x, z));
                if (area == SecurityArea.Unclassified)
                    continue;

                Gizmos.color = GetAreaColor(area);
                Vector3 center = gridManager.GridToWorldCenter(new Vector2Int(x, z));
                center.y += verticalOffset;
                Gizmos.DrawCube(center, cubeSize);
            }
        }

        if (showBlockingEdges)
            DrawBlockingEdges();

        if (showFloodReplay && Application.isPlaying)
            DrawFloodReplay();

        DrawDiagnostics();
    }

    private void ResolveReferences()
    {
        if (gridManager == null)
            gridManager = GetComponent<GridManager>();

        if (classifier == null)
            classifier = GetComponent<SecurityAreaClassifier>();

        if (gridManager == null)
            gridManager = FindAnyObjectByType<GridManager>();

        if (classifier == null)
            classifier = FindAnyObjectByType<SecurityAreaClassifier>();
    }

    private int GetSelectedTraceCount()
    {
        return replayRunwayFlood
            ? classifier.RunwayFloodTraceCount
            : classifier.PublicFloodTraceCount;
    }

    private void DrawFloodReplay()
    {
        int count = Mathf.Min(replayStep, GetSelectedTraceCount());
        float size = gridManager.CellSize * 0.72f;
        Vector3 cubeSize = new Vector3(size, 0.065f, size);
        Vector2Int currentCell = default;
        Vector2Int currentParent = default;
        bool currentHasParent = false;

        for (int i = 0; i < count; i++)
        {
            if (!classifier.TryGetFloodTraceCell(
                    replayRunwayFlood, i, out Vector2Int cell, out Vector2Int parent, out bool hasParent))
                continue;

            currentCell = cell;
            currentParent = parent;
            currentHasParent = hasParent;

            Gizmos.color = i == count - 1
                ? new Color(1f, 0.9f, 0.05f, 0.95f)
                : replayRunwayFlood
                    ? new Color(0.85f, 0.2f, 1f, 0.68f)
                    : new Color(0.05f, 0.65f, 1f, 0.68f);

            Vector3 center = gridManager.GridToWorldCenter(cell);
            center.y += verticalOffset + 0.075f;
            Gizmos.DrawCube(center, cubeSize);
        }

        if (count > 0 && currentHasParent)
        {
            Gizmos.color = Color.yellow;
            Vector3 from = gridManager.GridToWorldCenter(currentParent);
            Vector3 to = gridManager.GridToWorldCenter(currentCell);
            from.y += verticalOffset + 0.12f;
            to.y += verticalOffset + 0.12f;
            Gizmos.DrawLine(from, to);
        }
    }

    private void DrawBlockingEdges()
    {
        float halfCell = gridManager.CellSize * 0.5f;
        float y = gridManager.transform.position.y + verticalOffset + 0.045f;

        for (int z = 0; z < gridManager.Height; z++)
        {
            for (int x = 0; x < gridManager.Width; x++)
            {
                Vector2Int cell = new Vector2Int(x, z);
                Vector3 center = gridManager.GridToWorldCenter(cell);

                if (x + 1 < gridManager.Width)
                {
                    Vector2Int right = cell + Vector2Int.right;
                    bool forwardBlocked = classifier.IsFloodEdgeBlocked(cell, right);
                    bool reverseBlocked = classifier.IsFloodEdgeBlocked(right, cell);
                    if (forwardBlocked || reverseBlocked)
                    {
                        Gizmos.color = forwardBlocked && reverseBlocked
                            ? new Color(1f, 0.15f, 0.12f, 0.95f)
                            : new Color(1f, 0.65f, 0.05f, 0.95f);
                        Vector3 edgeCenter = center + Vector3.right * halfCell;
                        edgeCenter.y = y;
                        Gizmos.DrawLine(
                            edgeCenter + Vector3.forward * halfCell,
                            edgeCenter - Vector3.forward * halfCell);
                    }
                }

                if (z + 1 < gridManager.Height)
                {
                    Vector2Int up = cell + Vector2Int.up;
                    bool forwardBlocked = classifier.IsFloodEdgeBlocked(cell, up);
                    bool reverseBlocked = classifier.IsFloodEdgeBlocked(up, cell);
                    if (forwardBlocked || reverseBlocked)
                    {
                        Gizmos.color = forwardBlocked && reverseBlocked
                            ? new Color(1f, 0.15f, 0.12f, 0.95f)
                            : new Color(1f, 0.65f, 0.05f, 0.95f);
                        Vector3 edgeCenter = center + Vector3.forward * halfCell;
                        edgeCenter.y = y;
                        Gizmos.DrawLine(
                            edgeCenter + Vector3.right * halfCell,
                            edgeCenter - Vector3.right * halfCell);
                    }
                }
            }
        }
    }

    private void OnGUI()
    {
        ResolveReferences();
        if (!Application.isPlaying || !showFloodReplay || classifier == null ||
            !classifier.IsReady)
            return;

        GUILayout.BeginArea(new Rect(12f, 12f, 300f, 172f), GUI.skin.box);
        GUILayout.Label("Security flood-fill replay");

        int selectedFlood = GUILayout.Toolbar(
            replayRunwayFlood ? 1 : 0,
            FloodToolbarOptions);
        bool selectRunway = selectedFlood == 1;
        if (selectRunway != replayRunwayFlood)
        {
            replayRunwayFlood = selectRunway;
            replayStep = 0;
            replayStepAccumulator = 0f;
            isPlaying = false;
        }

        GUILayout.BeginHorizontal();
        if (GUILayout.Button(isPlaying ? "Pause" : "Play"))
            isPlaying = !isPlaying;
        if (GUILayout.Button("Step"))
        {
            replayStep = Mathf.Min(GetSelectedTraceCount(), replayStep + 1);
            isPlaying = false;
        }
        if (GUILayout.Button("Restart"))
        {
            replayStep = 0;
            replayStepAccumulator = 0f;
            isPlaying = false;
        }
        GUILayout.EndHorizontal();

        GUILayout.Label("Speed: " + replayCellsPerSecond.ToString("0") + " cells/sec");
        replayCellsPerSecond = GUILayout.HorizontalSlider(
            replayCellsPerSecond, 1f, 120f);
        GUILayout.Label(
            "Visited: " + replayStep + " / " + GetSelectedTraceCount());
        GUILayout.EndArea();
    }

    private void DrawDiagnostics()
    {
        if (!classifier.HasSecurityBoundaryLeak)
            return;

        Gizmos.color = new Color(1f, 0.55f, 0.1f, 1f);
        float size = gridManager.CellSize * 0.96f;
        Vector3 markerSize = new Vector3(size, 0.08f, size);

        for (int z = 0; z < gridManager.Height; z++)
        {
            for (int x = 0; x < gridManager.Width; x++)
            {
                if (x != 0 && x != gridManager.Width - 1 &&
                    z != 0 && z != gridManager.Height - 1)
                {
                    continue;
                }

                if (classifier.GetArea(new Vector2Int(x, z)) != SecurityArea.Secure)
                    continue;

                Vector3 center = gridManager.GridToWorldCenter(new Vector2Int(x, z));
                center.y += verticalOffset + 0.06f;
                Gizmos.DrawWireCube(center, markerSize);
            }
        }
    }

    private static Color GetAreaColor(SecurityArea area)
    {
        switch (area)
        {
            case SecurityArea.Unsecure:
                return new Color(0.2f, 0.55f, 1f, 0.22f);
            case SecurityArea.Security:
                return new Color(0.95f, 0.75f, 0.15f, 0.3f);
            case SecurityArea.Secure:
                return new Color(0.2f, 0.9f, 0.4f, 0.3f);
            case SecurityArea.Critical:
                return new Color(1f, 0.25f, 0.2f, 0.28f);
            default:
                return Color.clear;
        }
    }
}
