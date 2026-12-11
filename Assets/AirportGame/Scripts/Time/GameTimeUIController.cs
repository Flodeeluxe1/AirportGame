
using UnityEngine;
using UnityEngine.UIElements;

public class GameTimeUIController : MonoBehaviour
{
    [Header("Debug")]
    [SerializeField] private bool logToConsole = false;
    [Header("References")]
    [SerializeField] private UIDocument uiDocument;
    [SerializeField] private GameTimeManager gameTimeManager;

    private Label clockLabel;

    private Button pauseButton;
    private Button normalButton;
    private Button doubleButton;
    private Button quadrupleButton;
    private Button fiveHundredfoldButton;
    private Button gameTimeMenuButton;
    private Button resetInitialGameTimeButton;
    private VisualElement gameTimeMenu;

    private string lastDisplayedTime;

    private void Awake()
    {
        if (uiDocument == null)
        {
            uiDocument = GetComponent<UIDocument>();
        }

        if (gameTimeManager == null)
        {
            gameTimeManager =
                FindAnyObjectByType<GameTimeManager>();
        }

        if (uiDocument == null)
        {
            LogError(
                "GameTimeUIController: UIDocument is missing."
            );

            enabled = false;
            return;
        }

        if (gameTimeManager == null)
        {
            LogError(
                "GameTimeUIController: GameTimeManager is missing."
            );

            enabled = false;
            return;
        }

        VisualElement root =
            uiDocument.rootVisualElement;

        clockLabel =
            root.Q<Label>("game-time-label");

        pauseButton =
            root.Q<Button>("time-pause-button");

        normalButton =
            root.Q<Button>("time-1x-button");

        doubleButton =
            root.Q<Button>("time-2x-button");

        quadrupleButton =
            root.Q<Button>("time-4x-button");

        fiveHundredfoldButton =
            root.Q<Button>("time-8x-button");

        gameTimeMenuButton =
            root.Q<Button>("game-time-menu-button");

        gameTimeMenu =
            root.Q<VisualElement>("game-time-menu");

        resetInitialGameTimeButton =
            root.Q<Button>("reset-initial-game-time-button");

        if (clockLabel == null ||
            pauseButton == null ||
            normalButton == null ||
            doubleButton == null ||
            quadrupleButton == null ||
            fiveHundredfoldButton == null ||
            gameTimeMenuButton == null ||
            gameTimeMenu == null ||
            resetInitialGameTimeButton == null)
        {
            LogError(
                "GameTimeUIController: One or more UI elements " +
                "could not be found. Check their UXML names."
            );

            enabled = false;
            return;
        }

        pauseButton.clicked += OnPauseClicked;
        normalButton.clicked += OnNormalClicked;
        doubleButton.clicked += OnDoubleClicked;
        quadrupleButton.clicked += OnQuadrupleClicked;
        fiveHundredfoldButton.clicked += OnFiveHundredfoldClicked;
        gameTimeMenuButton.clicked += OnGameTimeMenuClicked;
        resetInitialGameTimeButton.clicked += OnResetInitialGameTimeClicked;

        RefreshDisplay();

        gameTimeManager.GameTimeAdvanced += HandleGameTimeAdvanced;
        gameTimeManager.GameSpeedChanged += HandleGameSpeedChanged;
    }

    private void Start()
    {
        // Ensure the initial display reflects GameTimeManager after all Awake calls.
        RefreshDisplay();
    }

    private void HandleGameTimeAdvanced(long previousAbsoluteSecond, long currentAbsoluteSecond)
    {
        RefreshDisplay();
    }

    private void HandleGameSpeedChanged(int newSpeedMultiplier)
    {
        UpdateSpeedButtonStates();
    }

    private void OnPauseClicked()
    {
        gameTimeManager.SetSpeed(0);
    }

    private void OnNormalClicked()
    {
        gameTimeManager.SetSpeed(1);
    }

    private void OnDoubleClicked()
    {
        gameTimeManager.SetSpeed(10);
    }

    private void OnQuadrupleClicked()
    {
        gameTimeManager.SetSpeed(100);
    }

    private void OnFiveHundredfoldClicked()
    {
        gameTimeManager.SetSpeed(500);
    }

    private void OnGameTimeMenuClicked()
    {
        gameTimeMenu.style.display =
            gameTimeMenu.resolvedStyle.display == DisplayStyle.Flex
                ? DisplayStyle.None
                : DisplayStyle.Flex;
    }

    private void OnResetInitialGameTimeClicked()
    {
        gameTimeManager.ResetToStartTime();
        gameTimeMenu.style.display = DisplayStyle.None;
    }

    private void RefreshDisplay()
    {
        if (gameTimeManager == null)
            return;

        lastDisplayedTime =
            $"Day {gameTimeManager.CurrentDay} | " +
            gameTimeManager.FormattedTime;

        clockLabel.text = lastDisplayedTime;

        UpdateSpeedButtonStates();
    }

    private void UpdateSpeedButtonStates()
    {
        int speed =
            gameTimeManager.CurrentSpeedMultiplier;

        SetSelected(pauseButton, speed == 0);
        SetSelected(normalButton, speed == 1);
        SetSelected(doubleButton, speed == 10);
        SetSelected(quadrupleButton, speed == 100);
        SetSelected(fiveHundredfoldButton, speed == 500);
    }

    private void SetSelected(
        Button button,
        bool selected)
    {
        if (selected)
        {
            button.AddToClassList(
                "time-speed-selected"
            );
        }
        else
        {
            button.RemoveFromClassList(
                "time-speed-selected"
            );
        }
    }

    private void OnDestroy()
    {
        if (gameTimeManager != null)
        {
            gameTimeManager.GameTimeAdvanced -= HandleGameTimeAdvanced;
            gameTimeManager.GameSpeedChanged -= HandleGameSpeedChanged;
        }

        if (pauseButton != null)
            pauseButton.clicked -= OnPauseClicked;

        if (normalButton != null)
            normalButton.clicked -= OnNormalClicked;

        if (doubleButton != null)
            doubleButton.clicked -= OnDoubleClicked;

        if (quadrupleButton != null)
            quadrupleButton.clicked -= OnQuadrupleClicked;

        if (fiveHundredfoldButton != null)
            fiveHundredfoldButton.clicked -= OnFiveHundredfoldClicked;

        if (gameTimeMenuButton != null)
            gameTimeMenuButton.clicked -= OnGameTimeMenuClicked;

        if (resetInitialGameTimeButton != null)
            resetInitialGameTimeButton.clicked -= OnResetInitialGameTimeClicked;
    }

    private void Log(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.Log(message, context); else Debug.Log(message); }
    private void LogWarning(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogWarning(message, context); else Debug.LogWarning(message); }
    private void LogError(object message, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogError(message, context); else Debug.LogError(message); }
    private void LogException(System.Exception exception, UnityEngine.Object context = null) { if (!logToConsole) return; if (context != null) Debug.LogException(exception, context); else Debug.LogException(exception); }
}
