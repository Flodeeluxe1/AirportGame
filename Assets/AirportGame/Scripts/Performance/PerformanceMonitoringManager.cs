using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.InputSystem;

/// <summary>
/// Lightweight runtime performance overlay. Add this component to an empty
/// GameObject to monitor frame rate, frame-time spikes, memory and GC activity.
/// </summary>
[DisallowMultipleComponent]
public class PerformanceMonitoringManager : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    [Header("Sampling")]
    [SerializeField, Min(0.1f)] private float sampleInterval = 1f;
    [SerializeField, Min(1f)] private float frameSpikeThresholdMs = 33.3f;
    [SerializeField] private bool startVisible = true;

    [Header("Spike Pause (Unity Editor)")]
    [SerializeField] private bool pauseEditorOnSpike = true;
    [SerializeField, Min(1f)] private float pauseThresholdMs = 100f;

    [Header("Overlay")]
    [SerializeField] private Vector2 overlayPosition = new Vector2(12f, 12f);
    [SerializeField] private float overlayWidth = 340f;

    private float sampleElapsed;
    private float sampleFrameTime;
    private int sampleFrameCount;
    private float minimumFrameTime = float.MaxValue;
    private float maximumFrameTime;
    private int spikeCount;
    private int totalSpikeCount;
    private int lastGen0Collections;
    private int lastGen1Collections;
    private int lastGen2Collections;
    private int gen0Collections;
    private int gen1Collections;
    private int gen2Collections;
    private long managedMemoryBytes;
    private long allocatedMemoryBytes;
    private long reservedMemoryBytes;
    private float averageFps;
    private float minimumFps;
    private float maximumFps;
    private float averageFrameTimeMs;
    private float worstFrameTimeMs;
    private string cachedOverlayText;
    private bool isVisible;
    private bool spikePauseTriggered;
    private bool skipSpikeDetectionAfterResume;

    private struct TrackedMethodTiming
    {
        public double TotalMilliseconds;
        public int Calls;
    }

    private static readonly Dictionary<string, TrackedMethodTiming> TrackedTimings =
        new Dictionary<string, TrackedMethodTiming>(8);

    // Security measurements are accumulated without per-rebuild allocations.
    private static int pendingSecurityRebuildCount;
    private static double pendingSecurityTotalMs, pendingSecurityWorstMs;
    private static double pendingSecurityEdgeMs, pendingSecurityScannerMs;
    private static double pendingSecurityPublicFloodMs, pendingSecurityRunwayFloodMs;
    private static double pendingSecurityRunwaySeedScanMs, pendingSecurityRunwayTraversalMs;
    private static double pendingSecurityClassificationMs;
    private static long pendingSecurityCellsVisited;

    // Room detection measurements are sampled alongside security metrics.
    private static int pendingRoomRefreshCount;
    private static double pendingRoomTotalMs, pendingRoomFloorScanMs;
    private static double pendingRoomFloodMs, pendingRoomEnclosureMs, pendingRoomFinalizationMs;
    private static long pendingRoomScannedCells;
    private static int pendingRoomComponents, pendingDetectedRooms;

    private int roomRefreshCount;
    private double roomAverageTotalMs, roomAverageFloorScanMs;
    private double roomAverageFloodMs, roomAverageEnclosureMs, roomAverageFinalizationMs;
    private long roomScannedCells;
    private int roomComponents, detectedRoomCount;

    private int securityRebuildCount;
    private double securityAverageRebuildMs, securityWorstRebuildMs;
    private double securityAverageEdgeMs, securityAverageScannerMs;
    private double securityAveragePublicFloodMs, securityAverageRunwayFloodMs;
    private double securityAverageRunwaySeedScanMs, securityAverageRunwayTraversalMs;
    private double securityAverageClassificationMs;
    private long securityCellsVisited;

    private void Awake()
    {
        isVisible = startVisible;
        lastGen0Collections = GC.CollectionCount(0);
        lastGen1Collections = GC.CollectionCount(1);
        lastGen2Collections = GC.CollectionCount(2);
        UpdateMemoryStats();
        UpdateOverlayText();
    }

    private void Update()
    {
        if (Keyboard.current != null && Keyboard.current.f8Key.wasPressedThisFrame)
            isVisible = !isVisible;

#if UNITY_EDITOR
        // Re-arm spike pausing after the Editor has been manually resumed.
        if (spikePauseTriggered && !UnityEditor.EditorApplication.isPaused)
        {
            spikePauseTriggered = false;
            skipSpikeDetectionAfterResume = true;
        }
#endif

        float frameTime = Time.unscaledDeltaTime;
        if (frameTime <= 0f)
            return;

        sampleElapsed += frameTime;
        sampleFrameTime += frameTime;
        sampleFrameCount++;

        minimumFrameTime = Mathf.Min(minimumFrameTime, frameTime);
        maximumFrameTime = Mathf.Max(maximumFrameTime, frameTime);

        if (frameTime * 1000f >= frameSpikeThresholdMs)
        {
            spikeCount++;
            totalSpikeCount++;
        }

        if (sampleElapsed >= sampleInterval)
            CompleteSample();
    }

    private void CompleteSample()
    {
        if (sampleFrameCount > 0)
        {
            averageFrameTimeMs = sampleFrameTime / sampleFrameCount * 1000f;
            averageFps = sampleFrameTime > 0f
                ? sampleFrameCount / sampleFrameTime
                : 0f;
            minimumFps = maximumFrameTime > 0f
                ? 1f / maximumFrameTime
                : 0f;
            maximumFps = minimumFrameTime > 0f
                ? 1f / minimumFrameTime
                : 0f;
            worstFrameTimeMs = maximumFrameTime * 1000f;
        }

        gen0Collections = GC.CollectionCount(0) - lastGen0Collections;
        gen1Collections = GC.CollectionCount(1) - lastGen1Collections;
        gen2Collections = GC.CollectionCount(2) - lastGen2Collections;
        lastGen0Collections += gen0Collections;
        lastGen1Collections += gen1Collections;
        lastGen2Collections += gen2Collections;

        UpdateMemoryStats();

        securityRebuildCount = pendingSecurityRebuildCount;
        securityAverageRebuildMs = securityRebuildCount > 0 ? pendingSecurityTotalMs / securityRebuildCount : 0.0;
        securityWorstRebuildMs = pendingSecurityWorstMs;
        securityAverageEdgeMs = securityRebuildCount > 0 ? pendingSecurityEdgeMs / securityRebuildCount : 0.0;
        securityAverageScannerMs = securityRebuildCount > 0 ? pendingSecurityScannerMs / securityRebuildCount : 0.0;
        securityAveragePublicFloodMs = securityRebuildCount > 0 ? pendingSecurityPublicFloodMs / securityRebuildCount : 0.0;
        securityAverageRunwayFloodMs = securityRebuildCount > 0 ? pendingSecurityRunwayFloodMs / securityRebuildCount : 0.0;
        securityAverageRunwaySeedScanMs = securityRebuildCount > 0 ? pendingSecurityRunwaySeedScanMs / securityRebuildCount : 0.0;
        securityAverageRunwayTraversalMs = securityRebuildCount > 0 ? pendingSecurityRunwayTraversalMs / securityRebuildCount : 0.0;
        securityAverageClassificationMs = securityRebuildCount > 0 ? pendingSecurityClassificationMs / securityRebuildCount : 0.0;
        securityCellsVisited = pendingSecurityCellsVisited;

        pendingSecurityRebuildCount = 0;
        pendingSecurityTotalMs = pendingSecurityWorstMs = 0.0;
        pendingSecurityEdgeMs = pendingSecurityScannerMs = 0.0;
        pendingSecurityPublicFloodMs = pendingSecurityRunwayFloodMs = 0.0;
        pendingSecurityRunwaySeedScanMs = pendingSecurityRunwayTraversalMs = 0.0;
        pendingSecurityClassificationMs = 0.0;
        pendingSecurityCellsVisited = 0;

        roomRefreshCount = pendingRoomRefreshCount;
        roomAverageTotalMs = roomRefreshCount > 0 ? pendingRoomTotalMs / roomRefreshCount : 0.0;
        roomAverageFloorScanMs = roomRefreshCount > 0 ? pendingRoomFloorScanMs / roomRefreshCount : 0.0;
        roomAverageFloodMs = roomRefreshCount > 0 ? pendingRoomFloodMs / roomRefreshCount : 0.0;
        roomAverageEnclosureMs = roomRefreshCount > 0 ? pendingRoomEnclosureMs / roomRefreshCount : 0.0;
        roomAverageFinalizationMs = roomRefreshCount > 0 ? pendingRoomFinalizationMs / roomRefreshCount : 0.0;
        roomScannedCells = pendingRoomScannedCells;
        roomComponents = pendingRoomComponents;
        detectedRoomCount = pendingDetectedRooms;

        pendingRoomRefreshCount = 0;
        pendingRoomTotalMs = pendingRoomFloorScanMs = 0.0;
        pendingRoomFloodMs = pendingRoomEnclosureMs = pendingRoomFinalizationMs = 0.0;
        pendingRoomScannedCells = 0;
        pendingRoomComponents = pendingDetectedRooms = 0;

        UpdateOverlayText();

        if (logToConsole && securityRebuildCount > 0)
        {
            Log(
                $"Security performance (last {sampleInterval:0.0}s): {securityRebuildCount} rebuild(s)\n" +
                $"Rebuild: {securityAverageRebuildMs:0.000} ms avg / {securityWorstRebuildMs:0.000} ms worst\n" +
                $"Edges {securityAverageEdgeMs:0.000} | Scanner {securityAverageScannerMs:0.000} ms\n" +
                $"Public flood {securityAveragePublicFloodMs:0.000} | Runway flood {securityAverageRunwayFloodMs:0.000} ms\n" +
                $"Runway seeds {securityAverageRunwaySeedScanMs:0.000} | Runway BFS {securityAverageRunwayTraversalMs:0.000} ms\n" +
                $"Classify {securityAverageClassificationMs:0.000} ms | Cells visited {securityCellsVisited}",
                this);
        }

        if (logToConsole && roomRefreshCount > 0)
        {
            Log(
                $"Room detection performance (last {sampleInterval:0.0}s): {roomRefreshCount} refresh(es)\n" +
                $"Refresh {roomAverageTotalMs:0.000} ms | Grid scan {roomAverageFloorScanMs:0.000} ms\n" +
                $"Flood fill {roomAverageFloodMs:0.000} ms | Enclosure {roomAverageEnclosureMs:0.000} ms\n" +
                $"Finalize {roomAverageFinalizationMs:0.000} ms | Cells {roomScannedCells} | Components {roomComponents} | Rooms {detectedRoomCount}",
                this);
        }

        sampleElapsed = 0f;
        sampleFrameTime = 0f;
        sampleFrameCount = 0;
        minimumFrameTime = float.MaxValue;
        maximumFrameTime = 0f;
        spikeCount = 0;
    }


    /// <summary>Records one security rebuild for the next monitoring sample.</summary>
    public static void RecordSecurityRebuild(
        double totalMs, double edgeCollectionMs, double scannerBoundaryMs,
        double publicFloodMs, double runwayFloodMs,
        double runwaySeedScanMs, double runwayTraversalMs,
        double classificationMs, int cellsVisited)
    {
        pendingSecurityRebuildCount++;
        pendingSecurityTotalMs += totalMs;
        if (totalMs > pendingSecurityWorstMs) pendingSecurityWorstMs = totalMs;
        pendingSecurityEdgeMs += edgeCollectionMs;
        pendingSecurityScannerMs += scannerBoundaryMs;
        pendingSecurityPublicFloodMs += publicFloodMs;
        pendingSecurityRunwayFloodMs += runwayFloodMs;
        pendingSecurityRunwaySeedScanMs += runwaySeedScanMs;
        pendingSecurityRunwayTraversalMs += runwayTraversalMs;
        pendingSecurityClassificationMs += classificationMs;
        pendingSecurityCellsVisited += cellsVisited;
    }

    /// <summary>Records one room-detection refresh for the next monitoring sample.</summary>
    public static void RecordRoomDetection(
        double totalMs, double floorScanMs, double floodMs,
        double enclosureMs, double finalizationMs,
        int scannedCells, int components, int detectedRooms)
    {
        pendingRoomRefreshCount++;
        pendingRoomTotalMs += totalMs;
        pendingRoomFloorScanMs += floorScanMs;
        pendingRoomFloodMs += floodMs;
        pendingRoomEnclosureMs += enclosureMs;
        pendingRoomFinalizationMs += finalizationMs;
        pendingRoomScannedCells += scannedCells;
        pendingRoomComponents += components;
        pendingDetectedRooms = detectedRooms;
    }

    /// <summary>Records elapsed time for selected methods; reports only on frame spikes.</summary>
    public static void RecordTrackedMethod(string methodName, long startTimestamp)
    {
        double elapsedMilliseconds =
            (System.Diagnostics.Stopwatch.GetTimestamp() - startTimestamp) *
            1000.0 / System.Diagnostics.Stopwatch.Frequency;

        TrackedTimings.TryGetValue(methodName, out TrackedMethodTiming timing);
        timing.TotalMilliseconds += elapsedMilliseconds;
        timing.Calls++;
        TrackedTimings[methodName] = timing;
    }

    private void LateUpdate()
    {
        float frameMilliseconds = Time.unscaledDeltaTime * 1000f;

        if (!skipSpikeDetectionAfterResume)
        {
            if (frameMilliseconds >= frameSpikeThresholdMs)
                LogSpikeTimings(frameMilliseconds);

            if (pauseEditorOnSpike &&
                !spikePauseTriggered &&
                frameMilliseconds >= pauseThresholdMs)
            {
                spikePauseTriggered = true;
                LogError(
                    $"Performance spike reached {frameMilliseconds:0.0} ms. " +
                    "Pausing the Unity Editor so this frame can be inspected in the Profiler.");

#if UNITY_EDITOR
                Debug.Break();
#else
                LogWarning("Automatic spike pausing is available only while running in the Unity Editor.");
                spikePauseTriggered = false;
#endif
            }
        }

        skipSpikeDetectionAfterResume = false;
        TrackedTimings.Clear();
    }

    private void LogSpikeTimings(float frameMilliseconds)
    {
        if (TrackedTimings.Count == 0)
        {
            LogWarning(
                $"Performance spike: {frameMilliseconds:0.0} ms. " +
                "No instrumented methods ran during this frame.");
            return;
        }

        List<KeyValuePair<string, TrackedMethodTiming>> timings =
            new List<KeyValuePair<string, TrackedMethodTiming>>(TrackedTimings);
        timings.Sort((a, b) => b.Value.TotalMilliseconds.CompareTo(a.Value.TotalMilliseconds));

        StringBuilder report = new StringBuilder(256);
        report.AppendLine($"Performance spike: {frameMilliseconds:0.0} ms. Slowest instrumented methods (inclusive timings):");
        int count = Mathf.Min(8, timings.Count);
        for (int i = 0; i < count; i++)
        {
            TrackedMethodTiming timing = timings[i].Value;
            report.AppendLine(
                $"{i + 1}. {timings[i].Key}: {timing.TotalMilliseconds:0.00} ms total " +
                $"({timing.Calls} call(s), {timing.TotalMilliseconds / timing.Calls:0.00} ms avg)");
        }

        LogWarning(report.ToString());
    }

    private void UpdateMemoryStats()
    {
        managedMemoryBytes = GC.GetTotalMemory(false);
        allocatedMemoryBytes = Profiler.GetTotalAllocatedMemoryLong();
        reservedMemoryBytes = Profiler.GetTotalReservedMemoryLong();
    }

    private void UpdateOverlayText()
    {
        cachedOverlayText =
            "PERFORMANCE MONITOR  (F8: toggle)\n" +
            $"FPS: {averageFps:0.0} avg   {minimumFps:0.0} min   {maximumFps:0.0} max\n" +
            $"Frame: {averageFrameTimeMs:0.0} ms avg   {worstFrameTimeMs:0.0} ms worst\n" +
            $"Spikes (>{frameSpikeThresholdMs:0} ms): {spikeCount} this sample   {totalSpikeCount} total\n" +
            $"GC collections: Gen0 {gen0Collections}   Gen1 {gen1Collections}   Gen2 {gen2Collections}\n" +
            $"Managed heap: {FormatBytes(managedMemoryBytes)}\n" +
            $"Unity allocated: {FormatBytes(allocatedMemoryBytes)}\n" +
            $"Unity reserved: {FormatBytes(reservedMemoryBytes)}\n" +
            $"SECURITY (last {sampleInterval:0.0}s): {securityRebuildCount} rebuild(s)\n" +
            (securityRebuildCount > 0
                ? $"Rebuild: {securityAverageRebuildMs:0.000} ms avg / {securityWorstRebuildMs:0.000} ms worst\n" +
                  $"Edges {securityAverageEdgeMs:0.000} | Scanner {securityAverageScannerMs:0.000} ms\n" +
                  $"Public flood {securityAveragePublicFloodMs:0.000} | Runway flood {securityAverageRunwayFloodMs:0.000} ms\n" +
                  $"Runway seeds {securityAverageRunwaySeedScanMs:0.000} | Runway BFS {securityAverageRunwayTraversalMs:0.000} ms\n" +
                  $"Classify {securityAverageClassificationMs:0.000} ms | Cells visited {securityCellsVisited}"
                : "No security rebuilds this sample") +
            "\\nROOM DETECTION (last " + sampleInterval.ToString("0.0") + "s): " + roomRefreshCount + " refresh(es)\\n" +
            (roomRefreshCount > 0
                ? $"Refresh {roomAverageTotalMs:0.000} ms | Grid scan {roomAverageFloorScanMs:0.000} ms\\n" +
                  $"Flood fill {roomAverageFloodMs:0.000} ms | Enclosure {roomAverageEnclosureMs:0.000} ms\\n" +
                  $"Finalize {roomAverageFinalizationMs:0.000} ms | Cells {roomScannedCells} | Components {roomComponents} | Rooms {detectedRoomCount}"
                : "No room refreshes this sample");
    }

    private static string FormatBytes(long bytes)
    {
        const float kilobyte = 1024f;
        const float megabyte = kilobyte * 1024f;
        const float gigabyte = megabyte * 1024f;

        if (bytes >= gigabyte)
            return (bytes / gigabyte).ToString("0.00") + " GB";
        if (bytes >= megabyte)
            return (bytes / megabyte).ToString("0.0") + " MB";
        if (bytes >= kilobyte)
            return (bytes / kilobyte).ToString("0.0") + " KB";
        return bytes + " B";
    }

    private void OnGUI()
    {
        if (!isVisible)
            return;

        GUI.depth = -100;
        GUIStyle style = GUI.skin.box;
        style.alignment = TextAnchor.UpperLeft;
        style.fontSize = 13;
        style.richText = false;

        float height = 250f;
        GUI.Box(
            new Rect(overlayPosition.x, overlayPosition.y, overlayWidth, height),
            cachedOverlayText,
            style);
    }

    private void OnValidate()
    {
        sampleInterval = Mathf.Max(0.1f, sampleInterval);
        frameSpikeThresholdMs = Mathf.Max(1f, frameSpikeThresholdMs);
        pauseThresholdMs = Mathf.Max(1f, pauseThresholdMs);
        overlayWidth = Mathf.Max(240f, overlayWidth);
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}
