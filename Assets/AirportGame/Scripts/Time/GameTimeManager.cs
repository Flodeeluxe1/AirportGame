
using System;
using UnityEngine;

[DefaultExecutionOrder(-32000)]
public class GameTimeManager : MonoBehaviour
{
    private static GameTimeManager instance;

    /// <summary>
    /// The active game-time controller, if one exists.
    /// </summary>
    public static GameTimeManager Instance => instance;

    /// <summary>
    /// Simulation seconds actually advanced by the fixed-step clock during
    /// the current rendered frame. Legacy Update-based systems may consume
    /// this aggregate; fixed-step systems should subscribe to
    /// SimulationStepAdvanced and use its supplied delta.
    /// </summary>
    public static float SimulationDeltaTime =>
        instance != null
            ? instance.simulationDeltaTimeThisFrame
            : Time.deltaTime;

    /// <summary>
    /// Monotonic in-game time in seconds since day one, independent of rendered frames.
    /// Use double precision for timers that can span many game days.
    /// </summary>
    public static double SimulationTime =>
        instance != null
            ? instance.GetAbsoluteGameSecondsPrecise()
            : Time.time;

    /// <summary>
    /// Real elapsed seconds for this rendered frame, unaffected by game speed or pause.
    /// </summary>
    public static float RealDeltaTime => Time.unscaledDeltaTime;
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    private const double SecondsPerDay = 86400.0;
    private const int MaximumScheduledEventsPerFrame = 1000;

    [Header("Initial Game Time")]
    [Range(0, 23)]
    [SerializeField] private int startHour = 8;

    [Range(0, 59)]
    [SerializeField] private int startMinute = 0;

    [Range(0, 59)]
    [SerializeField] private int startSecond = 0;

    [Header("Runtime")]
    [SerializeField] private int currentSpeedMultiplier = 1;
    [SerializeField] private long currentDay = 1;

    private double gameSeconds;
    private SimulationEventScheduler eventScheduler;

    [Header("Simulation Stepping")]
    [Min(0.001f)]
    [SerializeField] private float simulationStepSeconds = 1f / 60f;
    [Min(1)]
    [SerializeField] private int maximumSimulationStepsPerFrame = 512;
    private double pendingSimulationSeconds;
    private float simulationDeltaTimeThisFrame;
    private int simulationStepsProcessedThisFrame;
    private int scheduledEventsProcessedThisFrame;

    [Header("Live Diagnostics (Play Mode)")]
    [SerializeField, Tooltip("Unprocessed simulation seconds waiting for future frames. A steadily increasing value means the simulation is falling behind.")]
    private double inspectorPendingSimulationSeconds;
    [SerializeField, Tooltip("Fixed simulation steps processed during the latest rendered frame.")]
    private int inspectorSimulationStepsProcessedThisFrame;

    /// <summary>Raised once for each fixed simulation step.</summary>
    public event Action<float> SimulationStepAdvanced;

    /// <summary>Unprocessed simulation seconds waiting for future frames.</summary>
    public double PendingSimulationSeconds => pendingSimulationSeconds;

    /// <summary>Fixed simulation steps processed during the latest rendered frame.</summary>
    public int SimulationStepsProcessedThisFrame => simulationStepsProcessedThisFrame;

    /// <summary>Scheduled callbacks processed during the latest rendered frame.</summary>
    public int ScheduledEventsProcessedThisFrame => scheduledEventsProcessedThisFrame;

    /// <summary>
    /// Central queue for simulation-time events. Events only advance while game time advances.
    /// </summary>
    public SimulationEventScheduler EventScheduler => eventScheduler;
    private float baseFixedDeltaTime;

    public event Action<long, long> GameTimeAdvanced;
    public event Action<int> GameSpeedChanged;

    public int CurrentSpeedMultiplier =>
        currentSpeedMultiplier;

    public bool IsPaused =>
        currentSpeedMultiplier == 0;

    public long CurrentDay =>
        currentDay;

    public int Hour =>
        (int)(gameSeconds / 3600.0);

    public int Minute =>
        (int)((gameSeconds % 3600.0) / 60.0);

    public int Second =>
        (int)(gameSeconds % 60.0);

    public string FormattedTime =>
        $"{Hour:00}:{Minute:00}:{Second:00}";

    private void Awake()
    {
        instance = this;
        eventScheduler = new SimulationEventScheduler();

        baseFixedDeltaTime =
            Time.fixedDeltaTime;

        gameSeconds =
            startHour * 3600.0 +
            startMinute * 60.0 +
            startSecond;

        currentDay = 1;

        SetSpeed(1);
    }

    private void Update()
    {
        simulationDeltaTimeThisFrame = 0f;
        simulationStepsProcessedThisFrame = 0;
        scheduledEventsProcessedThisFrame = 0;

        if (currentSpeedMultiplier == 0)
        {
            UpdateInspectorDiagnostics();
            return;
        }

        double frameSimulationSeconds =
            (double)Time.unscaledDeltaTime * currentSpeedMultiplier;
        if (frameSimulationSeconds > 0.0 &&
            !double.IsNaN(frameSimulationSeconds) &&
            !double.IsInfinity(frameSimulationSeconds))
        {
            pendingSimulationSeconds += frameSimulationSeconds;
        }

        long previousAbsoluteSecond = GetAbsoluteGameSecond();
        double stepSeconds = simulationStepSeconds;
        if (double.IsNaN(stepSeconds) || double.IsInfinity(stepSeconds) ||
            stepSeconds < 0.001)
            stepSeconds = 1.0 / 60.0;

        int maximumSteps = System.Math.Max(1, maximumSimulationStepsPerFrame);
        int remainingEventBudget = MaximumScheduledEventsPerFrame;

        // Process callbacks already due at the current simulation time, even
        // when the accumulator does not yet contain a complete fixed step.
        ProcessDueEventsWithinBudget(ref remainingEventBudget);

        while (pendingSimulationSeconds + 0.000000001 >= stepSeconds &&
               simulationStepsProcessedThisFrame < maximumSteps)
        {
            // Never advance simulation time past due callbacks that could not
            // be processed because this frame's event budget was exhausted.
            if (eventScheduler != null &&
                eventScheduler.HasDueEvents(GetAbsoluteGameSecondsPrecise()))
                break;

            AdvanceSimulationClock(stepSeconds);
            pendingSimulationSeconds -= stepSeconds;
            if (pendingSimulationSeconds < 0.0)
                pendingSimulationSeconds = 0.0;

            simulationDeltaTimeThisFrame += (float)stepSeconds;
            simulationStepsProcessedThisFrame++;

            try
            {
                SimulationStepAdvanced?.Invoke((float)stepSeconds);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception, this);
            }

            ProcessDueEventsWithinBudget(ref remainingEventBudget);
        }

        NotifyGameTimeAdvanced(previousAbsoluteSecond);
        // Preserve the legacy behaviour for GameTimeAdvanced listeners that
        // schedule callbacks due at the current simulation time.
        ProcessDueEventsWithinBudget(ref remainingEventBudget);
        UpdateInspectorDiagnostics();
    }

    private void UpdateInspectorDiagnostics()
    {
        inspectorPendingSimulationSeconds = pendingSimulationSeconds;
        inspectorSimulationStepsProcessedThisFrame = simulationStepsProcessedThisFrame;
    }

    private void ProcessDueEventsWithinBudget(ref int remainingEventBudget)
    {
        if (eventScheduler == null || remainingEventBudget <= 0)
            return;

        int processedEvents = eventScheduler.ProcessDueEvents(
            GetAbsoluteGameSecondsPrecise(),
            remainingEventBudget);
        scheduledEventsProcessedThisFrame += processedEvents;
        remainingEventBudget -= processedEvents;
    }

    private void AdvanceSimulationClock(double elapsedSimulationSeconds)
    {
        double totalGameSeconds = gameSeconds + elapsedSimulationSeconds;
        if (totalGameSeconds >= SecondsPerDay)
        {
            long daysPassed =
                (long)System.Math.Floor(totalGameSeconds / SecondsPerDay);
            currentDay += daysPassed;
        }

        gameSeconds = totalGameSeconds % SecondsPerDay;
    }

    private long GetAbsoluteGameSecond()
    {
        return (currentDay - 1) * (long)SecondsPerDay +
               (long)System.Math.Floor(gameSeconds);
    }

    private double GetAbsoluteGameSecondsPrecise()
    {
        return (currentDay - 1) * SecondsPerDay + gameSeconds;
    }

    private void NotifyGameTimeAdvanced(long previousAbsoluteSecond)
    {
        long currentAbsoluteSecond = GetAbsoluteGameSecond();

        if (currentAbsoluteSecond != previousAbsoluteSecond)
        {
            GameTimeAdvanced?.Invoke(
                previousAbsoluteSecond,
                currentAbsoluteSecond
            );
        }
    }

    public void SetSpeed(int multiplier)
    {
        if (multiplier != 0 &&
            multiplier != 1 &&
            multiplier != 10 &&
            multiplier != 100 &&
            multiplier != 500)
        {
            LogWarning(
                $"GameTimeManager: Unsupported speed {multiplier}."
            );

            return;
        }

        int previousMultiplier = currentSpeedMultiplier;
        currentSpeedMultiplier = multiplier;

        // Unity Editor limits Time.timeScale to 100. Keep Unity's legacy
        // systems and physics at no more than that. Gameplay simulation time
        // advances through the independent fixed-step clock.
        int unityTimeScale = Mathf.Min(multiplier, 100);
        Time.timeScale = unityTimeScale;

        if (multiplier > 0)
        {
            Time.fixedDeltaTime =
                baseFixedDeltaTime * unityTimeScale;
        }

        if (previousMultiplier != multiplier)
            GameSpeedChanged?.Invoke(multiplier);

        Log(
            $"GAME SPEED | " +
            $"{(multiplier == 0 ? "PAUSED" : multiplier + "x")} | " +
            $"Day {currentDay} | Game Time: {FormattedTime}"
        );
    }

    public int GetGameTimeSeconds()
    {
        return Mathf.Clamp(
            (int)System.Math.Floor(gameSeconds),
            0,
            86399
        );
    }

    public void SetGameTimeSeconds(int seconds)
    {
        SetGameDate(currentDay, seconds);
    }

    public void SetGameDate(long day, int seconds)
    {
        long previousAbsoluteSecond = GetAbsoluteGameSecond();
        currentDay = System.Math.Max(1L, day);
        gameSeconds = Mathf.Clamp(seconds, 0, 86399);
        NotifyGameTimeAdvanced(previousAbsoluteSecond);
    }

    [ContextMenu("Reset to Initial Game Time")]
    public void ResetToStartTime()
    {
        long previousAbsoluteSecond = GetAbsoluteGameSecond();

        gameSeconds =
            startHour * 3600.0 +
            startMinute * 60.0 +
            startSecond;

        currentDay = 1;
        NotifyGameTimeAdvanced(previousAbsoluteSecond);
    }

    public void Pause()
    {
        SetSpeed(0);
    }

    public void SetNormalSpeed()
    {
        SetSpeed(1);
    }

    public void SetTenfoldSpeed()
    {
        SetSpeed(10);
    }

    public void SetHundredfoldSpeed()
    {
        SetSpeed(100);
    }

    public void SetFiveHundredfoldSpeed()
    {
        SetSpeed(500);
    }

    // Compatibility for any existing UnityEvent or script reference.
    public void SetThousandfoldSpeed()
    {
        SetFiveHundredfoldSpeed();
    }

    private void OnDestroy()
    {
        if (eventScheduler != null)
        {
            eventScheduler.Clear();
            eventScheduler = null;
        }

        SimulationStepAdvanced = null;
        pendingSimulationSeconds = 0.0;
        simulationDeltaTimeThisFrame = 0f;

        if (instance == this)
            instance = null;

        Time.timeScale = 1f;

        if (baseFixedDeltaTime > 0f)
        {
            Time.fixedDeltaTime =
                baseFixedDeltaTime;
        }
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}
