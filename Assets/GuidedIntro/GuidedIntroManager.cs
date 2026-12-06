using UnityEngine;
using UnityEngine.UI;

public class GuidedIntroManager : MonoBehaviour
{
    private const string IntroCompletedKey = "GuidedIntroCompleted";

    [Header("Intro Steps")]
    [Tooltip("The steps of the guided introduction, in the order they should play.")]
    public GuidedIntroStep[] introSteps;

    [Header("UI")]
    public GuidedIntroUI introUI;
    [SerializeField] private GameObject clipboard;
    [SerializeField] private GameObject mopButton;
    [SerializeField] private GameObject duck;
    [SerializeField] private GameObject[] shelfUpgrades;

    [Header("References")]
    [SerializeField] private EmployeeManager employeeManager;
    [SerializeField] private MopUpgradeShelf mopUpgradeShelf;

    [Header("Mop Pulse")]
    [SerializeField, Range(0f, 1f)] private float minimumAlpha = 0.25f;
    [SerializeField, Min(0.1f)] private float pulseSeconds = 1.5f;

    [Header("Current Step")]
    [SerializeField] private int currentStepIndex = 0;

    private int currentActionCount = 0;
    private int stepEnteredFrame;
    private bool introActive = false;
    private bool cameraUnlocked;
    private float pulseElapsed;
    private CanvasGroup mopGroup;
    private CanvasGroup[] shelfGroups;
    private ClipboardHoverSlide clipboardSlide;
    private Button clipboardButton;
    private bool employeeMenuRequested;
    private Collider2D duckCollider;
    private bool duckInteractionPending;
    private EmployeeSceneInteractable[] employeeObjects;

    private void Start()
    {
        if (PlayerPrefs.GetInt(IntroCompletedKey, 0) == 1)
        {
            if (introUI != null)
                introUI.Hide();

            Debug.Log("GUIDED INTRO: Already completed. Skipping intro.");
            return;
        }

        StartIntro();
    }

    public void StartIntro()
    {
        if (introSteps == null || introSteps.Length == 0)
        {
            Debug.LogWarning("GuidedIntroManager has no intro steps assigned.");
            return;
        }

        if (!CacheReferences())
            return;

        currentStepIndex = 0;
        currentActionCount = 0;
        introActive = true;
        cameraUnlocked = false;
        employeeMenuRequested = false;
        duckInteractionPending = false;
        clipboardButton.onClick.RemoveListener(RequestEmployeeMenu);

        clipboard.SetActive(false);
        SetVisible(mopGroup, false);
        SetShelfVisible(false);
        duck.SetActive(false);

        ShowCurrentStep();
    }

    private bool CacheReferences()
    {
        if (employeeManager == null)
            employeeManager = FindFirstObjectByType<EmployeeManager>();

        if (mopUpgradeShelf == null)
            mopUpgradeShelf = FindFirstObjectByType<MopUpgradeShelf>();

        if (introUI == null || clipboard == null || mopButton == null || duck == null ||
            shelfUpgrades == null || shelfUpgrades.Length == 0 || employeeManager == null ||
            mopUpgradeShelf == null || OffscreenNotificationManager.Instance == null)
        {
            Debug.LogError("GUIDED INTRO: Assign the tutorial UI, clipboard, mop, duck, shelf upgrades and gameplay references.", this);
            return false;
        }

        clipboardSlide = clipboard.GetComponent<ClipboardHoverSlide>();
        clipboardButton = clipboard.GetComponent<Button>();
        if (clipboardSlide == null || clipboardButton == null)
        {
            Debug.LogError("GUIDED INTRO: Assign the clipboard with its Button and ClipboardHoverSlide components.", this);
            return false;
        }

        duckCollider = duck.GetComponentInChildren<Collider2D>(true);
        if (duckCollider == null)
            Debug.LogWarning("GUIDED INTRO: No Collider2D found on the duck.", this);

        mopGroup = GetCanvasGroup(mopButton);
        shelfGroups = new CanvasGroup[shelfUpgrades.Length];
        for (int i = 0; i < shelfUpgrades.Length; i++)
        {
            if (shelfUpgrades[i] != null)
                shelfGroups[i] = GetCanvasGroup(shelfUpgrades[i]);
        }

        return true;
    }

    private void Update()
    {
        CheckDuckInteraction();

        GuidedIntroStep currentStep = GetCurrentStep();
        if (currentStep == null || Time.frameCount == stepEnteredFrame)
            return;

        switch (currentStep.completionType)
        {
            case CompletionType.EmployeePurchased:
                CheckEmployeePurchased();
                break;
            case CompletionType.EmployeeViewed:
                CheckEmployeeViewed();
                break;
            case CompletionType.MopPurchased:
                CheckMopPurchased();
                break;
            case CompletionType.AnywhereClicked:
                CheckAnywhereClicked();
                break;
            case CompletionType.SettingsOpened:
                CheckEscapePressed();
                break;
        }
    }

    private void LateUpdate()
    {
        if (!employeeMenuRequested)
            return;

        employeeMenuRequested = false;
        GuidedIntroStep currentStep = GetCurrentStep();
        if (currentStep != null && currentStep.completionType == CompletionType.EmployeePurchased &&
            clipboard.activeSelf)
        {
            employeeManager.OpenEmployeesPanel();
        }
    }

    private void OnDestroy()
    {
        if (clipboardButton != null)
            clipboardButton.onClick.RemoveListener(RequestEmployeeMenu);
    }

    private void ShowCurrentStep()
    {
        if (!introActive)
            return;

        if (currentStepIndex >= introSteps.Length)
        {
            CompleteIntro();
            return;
        }

        GuidedIntroStep currentStep = introSteps[currentStepIndex];
        if (currentStep == null)
        {
            Debug.LogWarning($"Guided Intro Step {currentStepIndex} is empty.");
            AdvanceToNextStep();
            return;
        }

        stepEnteredFrame = Time.frameCount;

        switch (currentStep.completionType)
        {
            case CompletionType.EmployeePurchased:
                clipboardSlide.enabled = false;
                clipboardButton.onClick.AddListener(RequestEmployeeMenu);
                clipboard.SetActive(true);
                break;
            case CompletionType.EmployeeViewed:
                clipboardButton.onClick.RemoveListener(RequestEmployeeMenu);
                clipboardSlide.enabled = true;
                cameraUnlocked = true;
                employeeObjects = FindObjectsByType<EmployeeSceneInteractable>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                break;
            case CompletionType.MopPurchased:
                pulseElapsed = 0f;
                SetVisible(mopGroup, true);
                break;
            case CompletionType.AnywhereClicked:
                SetVisible(mopGroup, true);
                SetShelfVisible(true);
                break;
        }

        introUI.ShowStep(currentStep);
    }

    // Advance only after the player finishes cleaning a dish.
    public void ReportDishCleaned()
    {
        ReportCompletion(CompletionType.DishCleaned);
    }

    // Let the normal clipboard click finish before retrying a menu that did not open.
    private void RequestEmployeeMenu()
    {
        employeeMenuRequested = true;
    }

    // Check whether the player owns at least one employee.
    private void CheckEmployeePurchased()
    {
        if (employeeManager.GetTotalEmployeeCount() > 0)
            ReportCompletion(CompletionType.EmployeePurchased);
    }

    // Check whether an owned employee is visible using the notification system's viewport test.
    private void CheckEmployeeViewed()
    {
        if (MenuManager.Instance != null && MenuManager.Instance.HasAnyMenuOpen())
            return;

        OffscreenNotificationManager notifications = OffscreenNotificationManager.Instance;
        if (notifications == null || employeeObjects == null)
            return;

        foreach (EmployeeSceneInteractable employee in employeeObjects)
        {
            if (employee != null && employee.IsOwnedBy(employeeManager) &&
                notifications.IsTargetVisible(employee.transform))
            {
                ReportCompletion(CompletionType.EmployeeViewed);
                return;
            }
        }
    }

    // Check whether the first mop upgrade has been purchased.
    private void CheckMopPurchased()
    {
        if (mopUpgradeShelf.GetSaveState() > 0)
        {
            ReportCompletion(CompletionType.MopPurchased);
            return;
        }

        PulseMop();
    }

    // Wait for a separate click after the other shelf upgrades appear.
    private void CheckAnywhereClicked()
    {
        if (Input.GetMouseButtonUp(0))
            ReportCompletion(CompletionType.AnywhereClicked);
    }

    // Check for Escape during the final step without changing its normal menu behavior.
    private void CheckEscapePressed()
    {
        if (Input.GetKeyDown(KeyCode.Escape))
            ReportSettingsOpened();
    }

    // Only the final step responds to the settings cog or Escape.
    public void ReportSettingsOpened()
    {
        GuidedIntroStep currentStep = GetCurrentStep();
        if (currentStep != null && currentStep.completionType == CompletionType.SettingsOpened &&
            currentStepIndex == introSteps.Length - 1 && Time.frameCount != stepEnteredFrame)
        {
            ReportCompletion(CompletionType.SettingsOpened);
        }
    }

    // Check whether the intro has unlocked camera movement.
    public bool CanMoveCamera()
    {
        return !introActive || cameraUnlocked;
    }

    // Restore the duck's collider once the final menu and its click protection are closed.
    private void CheckDuckInteraction()
    {
        if (!duckInteractionPending || (MenuManager.Instance != null && MenuManager.Instance.HasAnyMenuOpen()))
            return;

        if (duckCollider != null)
            duckCollider.enabled = true;

        duckInteractionPending = false;
    }

    private void PulseMop()
    {
        float duration = Mathf.Max(0.1f, pulseSeconds);
        float wave = 0.5f - 0.5f * Mathf.Cos(2f * Mathf.PI * pulseElapsed / duration);
        mopGroup.alpha = Mathf.Lerp(Mathf.Clamp01(minimumAlpha), 1f, wave);
        pulseElapsed = Mathf.Repeat(pulseElapsed + Time.unscaledDeltaTime, duration);
    }

    private CanvasGroup GetCanvasGroup(GameObject target)
    {
        CanvasGroup group = target.GetComponent<CanvasGroup>();
        return group != null ? group : target.AddComponent<CanvasGroup>();
    }

    private void SetVisible(CanvasGroup group, bool visible)
    {
        if (group == null)
            return;

        group.alpha = visible ? 1f : 0f;
        group.interactable = visible;
        group.blocksRaycasts = visible;
    }

    private void SetShelfVisible(bool visible)
    {
        foreach (CanvasGroup group in shelfGroups)
            SetVisible(group, visible);
    }

    public void CompleteCurrentStep()
    {
        if (!introActive)
            return;

        Debug.Log($"GUIDED INTRO: Completed step {currentStepIndex + 1}");
        AdvanceToNextStep();
    }

    private void AdvanceToNextStep()
    {
        currentStepIndex++;
        currentActionCount = 0;
        ShowCurrentStep();
    }

    private void CompleteIntro()
    {
        introActive = false;
        cameraUnlocked = true;
        clipboardButton.onClick.RemoveListener(RequestEmployeeMenu);
        employeeMenuRequested = false;
        clipboardSlide.enabled = true;
        SetVisible(mopGroup, true);
        SetShelfVisible(true);
        if (duckCollider != null)
        {
            duckCollider.enabled = false;
            duckInteractionPending = true;
        }
        duck.SetActive(true);
        introUI.Hide();

        PlayerPrefs.SetInt(IntroCompletedKey, 1);
        PlayerPrefs.Save();

        Debug.Log("GUIDED INTRO: Introduction complete!");
    }

    public GuidedIntroStep GetCurrentStep()
    {
        if (!introActive || currentStepIndex < 0 || currentStepIndex >= introSteps.Length)
            return null;

        return introSteps[currentStepIndex];
    }

    public int GetCurrentStepIndex()
    {
        return currentStepIndex;
    }

    public bool IsIntroActive()
    {
        return introActive;
    }

    // Count an action only when it matches the current step.
    public void ReportCompletion(CompletionType completionType)
    {
        GuidedIntroStep currentStep = GetCurrentStep();
        if (currentStep == null || currentStep.completionType != completionType)
            return;

        currentActionCount++;
        if (currentActionCount >= currentStep.requiredActions)
            CompleteCurrentStep();
    }
}
