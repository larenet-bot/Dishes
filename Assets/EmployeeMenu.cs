using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class EmployeeManager : MonoBehaviour
{
    [Serializable]
    public class EmployeeUpgradeTier
    {
        public string upgradeName;
        [TextArea] public string description;
        public Sprite icon;

        [Tooltip("Cost of this upgrade tier.")]
        public float cost = 100f;
    }

    [Serializable]
    public class EmployeeDefinition
    {
        [Header("Config")]
        public string employeeName;
        [TextArea] public string description;

        [Tooltip("Prevents this employee from spinning during purchases and the Happy Employees effect.")]
        public bool disableSpinAnimation;

        [Tooltip("Starting cost for this employee.")]
        public float baseCost = 1f;

        [Tooltip("Cost multiplier applied every time you buy one.")]
        public float costMultiplier = 1.15f;

        [Tooltip("Dishes this employee completes per second per one employee.")]
        public float dishesPerSecond = 0.5f;

        [Tooltip("Starting debuff applied to profit. 0.1 = 10% of dish value.")]
        public float startingDebuff = 0.1f;

        [Tooltip("How much the debuff increases per upgrade. Default 0.1 = +10%.")]
        public float debuffPerUpgrade = 0.1f;

        [Header("First Purchase Animation")]
        [Tooltip("Objects that appear when this employee type is bought for the first time.")]
        public GameObject[] firstPurchaseAnimationObjects;

        [Tooltip("Seconds to wait after the first purchase before the first-purchase objects appear. 0 spawns immediately.")]
        [Min(0f)] public float firstPurchaseAnimationDelaySeconds = 0f;

        [Header("Audio")]
        public AudioClip[] purchaseSfx;

        [Tooltip("Optional SFX that only plays the first time this employee type is bought. If empty, normal purchase SFX is used.")]
        public AudioClip[] firstPurchaseSfx;

        [Header("Upgrade Tiers")]
        public List<EmployeeUpgradeTier> upgrades = new List<EmployeeUpgradeTier>();

        [Header("UI References")]
        public GameObject panelRoot;
        public Button buyButton;
        public Button upgradeButton;

        public TMP_Text nameText;
        public TMP_Text costText;
        public TMP_Text countText;
        public TMP_Text dishesPerSecondText;
        public TMP_Text profitPerSecondText;
        public TMP_Text upgradeStatusText;

        public Image employeeImage;
        public Image employeeBlackoutImage;
        public Image upgradeImage;

        [HideInInspector] public int count;
        [HideInInspector] public float currentCost;
        [HideInInspector] public int currentUpgradeIndex;
        [HideInInspector] public float currentDebuff;

        public void InitializeRuntime()
        {
            count = 0;
            currentCost = baseCost;
            currentUpgradeIndex = 0;
            currentDebuff = startingDebuff;
        }

        public float GetTotalDishesPerSecond()
        {
            return dishesPerSecond * count;
        }
    }

    [Header("References")]
    [SerializeField] private ScoreManager scoreManager;
    [SerializeField] private AudioSource sfxSource;

    [Header("Employees")]
    [SerializeField] private List<EmployeeDefinition> employees = new List<EmployeeDefinition>();

    [Header("Employee Profit Tick")]
    [Tooltip("How often employee profit is added in seconds.")]
    [SerializeField] private float employeeProfitInterval = 1f;

    private float employeeProfitTimer = 0f;

    [Header("Happy Employees Animation")]
    [SerializeField] private float happyEmployeesSpinInterval = 0.6f;
    private Coroutine happyEmployeesSpinCoroutine;

    [Header("UI: Employees Menu")]
    [SerializeField] private GameObject employeesPanel;
    [SerializeField] private GameObject helpWantedButton;
    [SerializeField] private GameObject closeButton;

    [Header("Profit Multipliers")]
    [Tooltip("Extra global multiplier applied only to employee profit.")]
    [SerializeField] private float globalEmployeeProfitMultiplier = 1f;

    [Header("UI: Tooltip")]
    [Tooltip("General tooltip manager used for employee and upgrade descriptions. Leave empty to auto-find one.")]
    [SerializeField] private TooltipManager tooltipManager;

    [Tooltip("Old fixed employee tooltip root. Kept only so existing scene references can be disabled.")]
    [SerializeField] private RectTransform tooltipRoot;

    [SerializeField] private bool logEmployeeSfxPlayback = true;

    private void Reset()
    {
        scoreManager = FindFirstObjectByType<ScoreManager>();
    }

    private void Awake()
    {
        if (scoreManager == null)
            scoreManager = FindFirstObjectByType<ScoreManager>();

        if (sfxSource == null)
            sfxSource = gameObject.AddComponent<AudioSource>();

        // If there's a central AudioManager and it exposes an SFX group, route this source through it
        if (AudioManager.instance != null && AudioManager.instance.sfxGroup != null && sfxSource != null)
        {
            sfxSource.outputAudioMixerGroup = AudioManager.instance.sfxGroup;
        }

        if (tooltipManager == null)
            tooltipManager = FindFirstObjectByType<TooltipManager>();

        foreach (var emp in employees)
        {
            emp.InitializeRuntime();
            HideEmployeeAnimationObjects(emp);
        }

        WireButtons();
        WireFirstPurchaseAnimationObjects();
        InitMenuVisibility();

        if (tooltipRoot != null)
            tooltipRoot.gameObject.SetActive(false);
    }

    private void OnEnable()
    {
        ScoreManager.OnProfitChanged += HandleProfitChanged;
        RefreshAllEmployeeUI();
    }

    private void OnDisable()
    {
        ScoreManager.OnProfitChanged -= HandleProfitChanged;
    }

    private void Update()
    {
        employeeProfitTimer += Time.deltaTime;

        if (employeeProfitTimer >= employeeProfitInterval)
        {
            employeeProfitTimer = 0f;
            AddEmployeeProfits();
        }

        if (employeesPanel != null && employeesPanel.activeSelf && Input.GetMouseButtonDown(0))
        {
            if (EventSystem.current == null)
                return;

            PointerEventData pointerData = new PointerEventData(EventSystem.current)
            {
                position = Input.mousePosition
            };

            var results = new List<RaycastResult>();
            EventSystem.current.RaycastAll(pointerData, results);

            bool clickedInsidePanel = false;

            foreach (var r in results)
            {
                if (r.gameObject == null) continue;

                if (r.gameObject.transform.IsChildOf(employeesPanel.transform))
                {
                    clickedInsidePanel = true;
                    break;
                }
            }

            if (!clickedInsidePanel)
                CloseEmployeesPanel();
        }

    }

    private void WireButtons()
    {
        for (int i = 0; i < employees.Count; i++)
        {
            int index = i;
            var emp = employees[i];

            if (emp.buyButton != null)
            {
                emp.buyButton.onClick.RemoveAllListeners();
                emp.buyButton.onClick.AddListener(() => BuyEmployee(index));
            }

            if (emp.upgradeButton != null)
            {
                emp.upgradeButton.onClick.RemoveAllListeners();
                emp.upgradeButton.onClick.AddListener(() => BuyEmployeeUpgrade(index));
            }
        }
    }

    private void WireFirstPurchaseAnimationObjects()
    {
        for (int i = 0; i < employees.Count; i++)
        {
            EmployeeDefinition emp = employees[i];

            if (emp == null || emp.firstPurchaseAnimationObjects == null)
                continue;

            for (int j = 0; j < emp.firstPurchaseAnimationObjects.Length; j++)
            {
                GameObject obj = emp.firstPurchaseAnimationObjects[j];

                if (obj == null)
                    continue;

                EmployeeSceneInteractable interactable = obj.GetComponent<EmployeeSceneInteractable>();

                if (interactable == null)
                    interactable = obj.AddComponent<EmployeeSceneInteractable>();

                interactable.Configure(this, i);
            }
        }
    }

    private void HandleProfitChanged()
    {
        RefreshAllEmployeeUI();
    }

    private void InitMenuVisibility()
    {
        if (!employeesPanel || !helpWantedButton || !closeButton) return;

        employeesPanel.SetActive(false);
        helpWantedButton.SetActive(true);
        closeButton.SetActive(false);
    }

    public void OpenEmployeesPanel()
    {
        if (employeesPanel) employeesPanel.SetActive(true);
        if (helpWantedButton) helpWantedButton.SetActive(false);
        if (closeButton) closeButton.SetActive(true);

        RefreshAllEmployeeUI();
    }

    public void CloseEmployeesPanel()
    {
        if (employeesPanel) employeesPanel.SetActive(false);
        if (helpWantedButton) helpWantedButton.SetActive(true);
        if (closeButton) closeButton.SetActive(false);

        ClearDescription();
    }

    public void ToggleEmployeesPanel()
    {
        if (employeesPanel == null) return;

        bool newState = !employeesPanel.activeSelf;
        employeesPanel.SetActive(newState);

        if (helpWantedButton) helpWantedButton.SetActive(!newState);
        if (closeButton) closeButton.SetActive(newState);

        if (newState)
            RefreshAllEmployeeUI();
        else
            ClearDescription();
    }

    public void BuyEmployee(int index)
    {
        if (scoreManager == null) return;
        if (index < 0 || index >= employees.Count) return;

        var emp = employees[index];
        float wallet = scoreManager.GetTotalProfit();
        float cost = emp.currentCost;

        if (wallet < cost)
            return;

        bool thisEmployeeWasUnownedBeforePurchase = emp.count == 0;

        scoreManager.SubtractProfit(cost, isPurchase: true);

        emp.count++;

        // First-time purchase: show activation animation (may be delayed).
        // Subsequent purchases: immediately play the purchase spin on the scene objects.
        if (thisEmployeeWasUnownedBeforePurchase)
        {
            PlayEmployeeFirstPurchaseAnimationsWithOptionalDelay(emp);
        }
        else
        {
            TryPlayPurchaseSpin(emp);
        }

        if (thisEmployeeWasUnownedBeforePurchase &&
            emp.employeeName != null &&
            string.Equals(emp.employeeName.Trim(), "Helpful Critter", System.StringComparison.OrdinalIgnoreCase))
        {
            emp.currentCost = cost + 10f;
        }
        else
        {
            emp.currentCost = Mathf.Max(0.01f, emp.currentCost * emp.costMultiplier);
        }

        if (thisEmployeeWasUnownedBeforePurchase)
        {
            PlayFirstPurchaseSfx(emp);
        }
        else
        {
            PlayPurchaseSfx(emp);
        }

        RefreshAllEmployeeUI();
    }

    private void HideEmployeeAnimationObjects(EmployeeDefinition emp)
    {
        if (emp == null || emp.firstPurchaseAnimationObjects == null) return;

        for (int i = 0; i < emp.firstPurchaseAnimationObjects.Length; i++)
        {
            GameObject obj = emp.firstPurchaseAnimationObjects[i];

            if (obj != null)
                obj.SetActive(false);
        }
    }

    private void ShowEmployeeAnimationObjectsWithoutRestart(EmployeeDefinition emp)
    {
        if (emp == null || emp.firstPurchaseAnimationObjects == null) return;

        for (int i = 0; i < emp.firstPurchaseAnimationObjects.Length; i++)
        {
            GameObject obj = emp.firstPurchaseAnimationObjects[i];

            if (obj != null)
                obj.SetActive(true);
        }
    }

    private void PlayEmployeeFirstPurchaseAnimationsWithOptionalDelay(EmployeeDefinition emp)
    {
        if (emp == null) return;

        float delay = Mathf.Max(0f, emp.firstPurchaseAnimationDelaySeconds);

        if (delay <= 0f)
        {
            PlayEmployeeFirstPurchaseAnimations(emp);
            NotifyFirstPurchaseAnimationsIfOffscreen(emp);
            return;
        }

        StartCoroutine(PlayEmployeeFirstPurchaseAnimationsAfterDelay(emp, delay));
    }

    private IEnumerator PlayEmployeeFirstPurchaseAnimationsAfterDelay(EmployeeDefinition emp, float delay)
    {
        yield return new WaitForSeconds(delay);

        PlayEmployeeFirstPurchaseAnimations(emp);
        NotifyFirstPurchaseAnimationsIfOffscreen(emp);
    }

    private void PlayEmployeeFirstPurchaseAnimations(EmployeeDefinition emp)
    {
        if (emp == null || emp.firstPurchaseAnimationObjects == null) return;

        for (int i = 0; i < emp.firstPurchaseAnimationObjects.Length; i++)
        {
            GameObject obj = emp.firstPurchaseAnimationObjects[i];

            if (obj == null)
                continue;

            obj.SetActive(true);

            EmployeePurchaseSpin spin = obj.GetComponent<EmployeePurchaseSpin>();
            if (emp.disableSpinAnimation)
            {
                if (spin != null)
                    spin.StopSpin();

                Animator excludedAnimator = obj.GetComponent<Animator>();
                if (excludedAnimator != null)
                    excludedAnimator.enabled = false;

                continue;
            }

            Animator animator = obj.GetComponent<Animator>();

            if (animator != null)
            {
                animator.enabled = true;
                animator.Rebind();
                animator.Update(0f);
            }

            // If the object supports a spin on purchase, trigger it now that it's active.
                spin = obj.GetComponent<EmployeePurchaseSpin>();
            if (spin == null)
                spin = obj.AddComponent<EmployeePurchaseSpin>();

            spin.PlaySpin();
        }
    }

    private void TryPlayPurchaseSpin(EmployeeDefinition emp)
    {
        if (emp == null || emp.disableSpinAnimation || emp.firstPurchaseAnimationObjects == null) return;

        for (int i = 0; i < emp.firstPurchaseAnimationObjects.Length; i++)
        {
            GameObject obj = emp.firstPurchaseAnimationObjects[i];
            if (obj == null) continue;

            var spin = obj.GetComponent<EmployeePurchaseSpin>();
            if (spin == null)
                spin = obj.AddComponent<EmployeePurchaseSpin>();

            // Play immediately (no activation required for already-active objects).
            spin.PlaySpin();
        }
    }

    public void StartHappyEmployeesSpinning()
    {
        if (scoreManager == null)
            scoreManager = FindFirstObjectByType<ScoreManager>();

        if (scoreManager == null || happyEmployeesSpinCoroutine != null)
            return;

        happyEmployeesSpinCoroutine = StartCoroutine(SpinEmployeesWhileHappy());
    }

    public void StopHappyEmployeesSpinning()
    {
        if (happyEmployeesSpinCoroutine != null)
        {
            StopCoroutine(happyEmployeesSpinCoroutine);
            happyEmployeesSpinCoroutine = null;
        }

        StopEmployeePurchaseSpins();
    }

    private IEnumerator SpinEmployeesWhileHappy()
    {
        while (scoreManager != null && scoreManager.IsHappyEmployeesActive)
        {
            for (int i = 0; i < employees.Count; i++)
            {
                EmployeeDefinition emp = employees[i];
                if (emp != null && emp.count > 0 && !emp.disableSpinAnimation)
                    TryPlayPurchaseSpin(emp);
            }

            float elapsed = 0f;
            float interval = Mathf.Max(0.1f, happyEmployeesSpinInterval);
            while (elapsed < interval && scoreManager != null && scoreManager.IsHappyEmployeesActive)
            {
                elapsed += Time.deltaTime;
                yield return null;
            }
        }

        StopEmployeePurchaseSpins();
        happyEmployeesSpinCoroutine = null;
    }

    private void StopEmployeePurchaseSpins()
    {
        for (int i = 0; i < employees.Count; i++)
        {
            EmployeeDefinition emp = employees[i];
            if (emp == null || emp.firstPurchaseAnimationObjects == null)
                continue;

            for (int j = 0; j < emp.firstPurchaseAnimationObjects.Length; j++)
            {
                GameObject obj = emp.firstPurchaseAnimationObjects[j];
                if (obj == null)
                    continue;

                EmployeePurchaseSpin spin = obj.GetComponent<EmployeePurchaseSpin>();
                if (spin != null)
                    spin.StopSpin();
            }
        }
    }

    private void PlayFirstPurchaseSfx(EmployeeDefinition emp)
    {
        if (emp != null && emp.firstPurchaseSfx != null && emp.firstPurchaseSfx.Length > 0)
        {
            PlaySfxFromArray(emp.firstPurchaseSfx, emp, "first purchase");
            return;
        }

        PlayPurchaseSfx(emp, "first purchase (regular SFX fallback)");
    }

    private void PlayPurchaseSfx(EmployeeDefinition emp, string eventName = "purchase")
    {
        if (emp == null)
            return;

        PlaySfxFromArray(emp.purchaseSfx, emp, eventName);
    }

    private void PlaySfxFromArray(AudioClip[] clips, EmployeeDefinition emp, string eventName)
    {
        if (clips == null || clips.Length == 0)
            return;

        int idx = UnityEngine.Random.Range(0, clips.Length);
        AudioClip clip = clips[idx];

        if (clip == null)
            return;

        AudioManager audioManager = AudioManager.instance;
        AudioSource playbackSource = audioManager != null ? audioManager.sfxSource : sfxSource;

        if (logEmployeeSfxPlayback)
        {
            string route = audioManager != null
                ? "AudioManager.PlaySFX"
                : "EmployeeManager fallback";

            GameObject playbackObject = playbackSource != null
                ? playbackSource.gameObject
                : null;

            string playbackObjectName = playbackObject != null
                ? playbackObject.name
                : "<missing AudioSource>";

            int playbackObjectId = playbackObject != null
                ? playbackObject.GetInstanceID()
                : 0;

            string mixerGroupName = playbackSource != null && playbackSource.outputAudioMixerGroup != null
                ? playbackSource.outputAudioMixerGroup.name
                : "<none>";

            string employeeName = emp != null ? emp.employeeName : "<unknown>";

            Debug.Log(
                $"[Employee Purchase SFX] Playing GameObject='{playbackObjectName}' (InstanceID={playbackObjectId}), " +
                $"employee='{employeeName}', event='{eventName}', clip='{clip.name}', " +
                $"route='{route}', mixerGroup='{mixerGroupName}'.",
                playbackObject != null ? playbackObject : gameObject);
        }

        if (audioManager != null)
        {
            audioManager.PlaySFX(clip);
            return;
        }

        if (sfxSource != null)
            sfxSource.PlayOneShot(clip);
    }

    public void BuyEmployeeUpgrade(int index)
    {
        if (scoreManager == null) return;
        if (index < 0 || index >= employees.Count) return;

        var emp = employees[index];

        if (emp.upgrades == null || emp.upgrades.Count == 0)
            return;

        if (emp.currentUpgradeIndex >= emp.upgrades.Count)
            return;

        var tier = emp.upgrades[emp.currentUpgradeIndex];

        float wallet = scoreManager.GetTotalProfit();

        if (wallet < tier.cost)
            return;

        scoreManager.SubtractProfit(tier.cost, isPurchase: true);

        emp.currentDebuff += emp.debuffPerUpgrade;
        emp.currentUpgradeIndex++;

        RefreshAllEmployeeUI();
    }

    private void AddEmployeeProfits()
    {
        if (scoreManager == null) return;

        float totalProfitDelta = GetCurrentTotalEmployeeProfitPerSecond() * employeeProfitInterval;

        if (totalProfitDelta > 0f)
            scoreManager.AddProfit(totalProfitDelta);
    }

    private void RefreshAllEmployeeUI()
    {
        if (scoreManager == null) return;

        float wallet = scoreManager.GetTotalProfit();
        float baseDishProfit = scoreManager.GetProfitPerDish();
        float dishMultiplier = scoreManager.GetEffectiveDishProfitMultiplier();
        float effectivePerDish = baseDishProfit * dishMultiplier;
        float speedMultiplier = scoreManager.EmployeeSpeedMultiplier;

        for (int i = 0; i < employees.Count; i++)
        {
            RefreshEmployeeUI(employees[i], wallet, effectivePerDish, speedMultiplier);
        }
    }

    private void RefreshEmployeeUI(EmployeeDefinition emp, float wallet, float effectivePerDish, float speedMultiplier)
    {
        if (emp.panelRoot == null)
            return;

        if (emp.nameText != null)
            emp.nameText.text = emp.employeeName;

        if (emp.countText != null)
            emp.countText.text = $"Owned: {BigNumberFormatter.FormatNumber(emp.count)}";

        if (emp.costText != null)
            emp.costText.text = $"Cost: {BigNumberFormatter.FormatMoney(emp.currentCost)}";

        float totalDps = emp.GetTotalDishesPerSecond() * speedMultiplier;

        if (emp.dishesPerSecondText != null)
        {
            emp.dishesPerSecondText.text =
                $"Dishes/sec: {BigNumberFormatter.FormatNumber(totalDps)}";
        }

        float profitPerSecond = 0f;

        if (effectivePerDish > 0f && emp.count > 0)
        {
            float debuff = Mathf.Max(emp.currentDebuff, 0f);
            profitPerSecond = totalDps * effectivePerDish * debuff * globalEmployeeProfitMultiplier;
        }

        if (emp.profitPerSecondText != null)
        {
            emp.profitPerSecondText.text =
                $"{BigNumberFormatter.FormatMoney(profitPerSecond)}/sec";
        }

        bool canAffordEmployee = wallet >= emp.currentCost;

        if (emp.buyButton != null)
            emp.buyButton.interactable = canAffordEmployee;

        CanvasGroup cg = emp.panelRoot.GetComponent<CanvasGroup>();

        if (cg != null)
        {
            cg.alpha = canAffordEmployee ? 1f : 0.5f;
            cg.interactable = true;
        }

        if (emp.employeeBlackoutImage != null)
            emp.employeeBlackoutImage.gameObject.SetActive(!canAffordEmployee);

        if (emp.upgradeButton != null || emp.upgradeStatusText != null || emp.upgradeImage != null)
        {
            if (emp.upgrades != null && emp.upgrades.Count > 0 && emp.currentUpgradeIndex < emp.upgrades.Count)
            {
                var tier = emp.upgrades[emp.currentUpgradeIndex];

                if (emp.upgradeImage != null && tier.icon != null)
                    emp.upgradeImage.sprite = tier.icon;

                if (emp.upgradeStatusText != null)
                    emp.upgradeStatusText.text = BigNumberFormatter.FormatMoney(tier.cost);

                if (emp.upgradeButton != null)
                    emp.upgradeButton.interactable = wallet >= tier.cost;
            }
            else
            {
                if (emp.upgradeStatusText != null)
                    emp.upgradeStatusText.text = "MAX";

                if (emp.upgradeButton != null)
                    emp.upgradeButton.interactable = false;
            }
        }
    }

    public bool IsValidEmployeeIndex(int index)
    {
        return index >= 0 && index < employees.Count;
    }

    public bool IsEmployeeOwned(int index)
    {
        return IsValidEmployeeIndex(index) && employees[index].count > 0;
    }

    public void PlayEmployeePurchaseSfx(int index)
    {
        if (!IsValidEmployeeIndex(index))
            return;

        PlayPurchaseSfx(employees[index], "employee scene click");
    }

    public void ShowEmployeeDescription(int index)
    {
        if (!IsValidEmployeeIndex(index)) return;

        ShowDescriptionText(employees[index].description);
    }

    public void ShowEmployeeUpgradeDescription(int index)
    {
        if (index < 0 || index >= employees.Count) return;

        var emp = employees[index];
        string text;

        if (emp.upgrades == null || emp.upgrades.Count == 0)
        {
            text = "No upgrades for this employee.";
        }
        else if (emp.currentUpgradeIndex >= emp.upgrades.Count)
        {
            text = $"{emp.employeeName} upgrade maxed.";
        }
        else
        {
            var tier = emp.upgrades[emp.currentUpgradeIndex];
            text = tier.description;
        }

        ShowDescriptionText(text);
    }

    public void ClearDescription()
    {
        TooltipManager manager = GetTooltipManager();

        if (manager != null)
            manager.HideManualTooltip();

        if (tooltipRoot != null)
            tooltipRoot.gameObject.SetActive(false);
    }

    private void ShowDescriptionText(string text)
    {
        TooltipManager manager = GetTooltipManager();

        if (manager == null)
            return;

        if (tooltipRoot != null)
            tooltipRoot.gameObject.SetActive(false);

        manager.ShowManualTooltip(text);
    }

    private TooltipManager GetTooltipManager()
    {
        if (tooltipManager == null)
            tooltipManager = FindFirstObjectByType<TooltipManager>();

        return tooltipManager;
    }

    public float GetTotalDishesPerSecond()
    {
        float total = 0f;

        for (int i = 0; i < employees.Count; i++)
        {
            total += employees[i].GetTotalDishesPerSecond();
        }

        return total;
    }

    public float GetTotalEmployeeProfitPerSecond(float effectivePerDish, float speedMultiplier)
    {
        if (effectivePerDish <= 0f)
        {
            return 0f;
        }

        float total = 0f;

        for (int i = 0; i < employees.Count; i++)
        {
            var emp = employees[i];

            if (emp.count <= 0)
            {
                continue;
            }

            float dps = emp.GetTotalDishesPerSecond() * speedMultiplier;
            float debuff = Mathf.Max(emp.currentDebuff, 0f);
            float profitPerSecond = dps * effectivePerDish * debuff * globalEmployeeProfitMultiplier;
            total += profitPerSecond;
        }

        return Mathf.Max(0f, total);
    }

    public float GetCurrentTotalEmployeeProfitPerSecond()
    {
        if (scoreManager == null)
        {
            scoreManager = FindFirstObjectByType<ScoreManager>();
        }

        if (scoreManager == null)
        {
            return 0f;
        }

        float effectivePerDish = scoreManager.GetProfitPerDish() * scoreManager.GetEffectiveDishProfitMultiplier();
        return GetTotalEmployeeProfitPerSecond(effectivePerDish, scoreManager.EmployeeSpeedMultiplier);
    }

    public void MultiplyEmployeeProfit(float multiplier)
    {
        if (multiplier <= 0f) return;

        globalEmployeeProfitMultiplier *= multiplier;
        RefreshAllEmployeeUI();
    }

    public float GetGlobalEmployeeProfitMultiplierForSave()
    {
        return globalEmployeeProfitMultiplier > 0f ? globalEmployeeProfitMultiplier : 1f;
    }

    public void SetGlobalEmployeeProfitMultiplierFromSave(float multiplier)
    {
        globalEmployeeProfitMultiplier = multiplier > 0f ? multiplier : 1f;
        RefreshAllEmployeeUI();
    }

    public void ResetEmployeesToDefaults()
    {
        employeeProfitTimer = 0f;
        globalEmployeeProfitMultiplier = 1f;

        for (int i = 0; i < employees.Count; i++)
        {
            employees[i].InitializeRuntime();
            HideEmployeeAnimationObjects(employees[i]);
        }

        RefreshAllEmployeeUI();
    }

    public List<EmployeeSave> GetSaveState()
    {
        var list = new List<EmployeeSave>(employees.Count);

        for (int i = 0; i < employees.Count; i++)
        {
            var e = employees[i];

            list.Add(new EmployeeSave
            {
                count = e.count,
                currentCost = e.currentCost,
                currentUpgradeIndex = e.currentUpgradeIndex,
                currentDebuff = e.currentDebuff
            });
        }

        return list;
    }

    public void ApplySaveState(List<EmployeeSave> saved)
    {
        ApplySaveState(saved, 1f);
    }

    public void ApplySaveState(List<EmployeeSave> saved, float savedGlobalEmployeeProfitMultiplier)
    {
        ResetEmployeesToDefaults();

        globalEmployeeProfitMultiplier = savedGlobalEmployeeProfitMultiplier > 0f
            ? savedGlobalEmployeeProfitMultiplier
            : 1f;

        if (saved != null)
        {
            int n = Mathf.Min(saved.Count, employees.Count);

            for (int i = 0; i < n; i++)
            {
                var s = saved[i];
                var e = employees[i];

                e.count = Mathf.Max(0, s.count);
                e.currentCost = Mathf.Max(0.01f, s.currentCost);
                e.currentUpgradeIndex = Mathf.Max(0, s.currentUpgradeIndex);
                e.currentDebuff = Mathf.Max(0f, s.currentDebuff);

                if (e.count > 0)
                {
                    ShowEmployeeAnimationObjectsWithoutRestart(e);
                }
                else
                {
                    HideEmployeeAnimationObjects(e);
                }
            }
        }

        RefreshAllEmployeeUI();
    }
    public int GetTotalEmployeeCount()
    {
        int total = 0;

        for (int i = 0; i < employees.Count; i++)
        {
            total += employees[i].count;
        }

        return total;
    }

    // New: get the count of employees matching a given employee name (case-insensitive).
    public int GetEmployeeCountByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return 0;

        int total = 0;
        for (int i = 0; i < employees.Count; i++)
        {
            var e = employees[i];
            if (string.Equals(e.employeeName, name, StringComparison.OrdinalIgnoreCase))
                total += e.count;
        }

        return total;
    }

    private void NotifyFirstPurchaseAnimationsIfOffscreen(EmployeeDefinition emp)
    {
        if (emp == null || emp.firstPurchaseAnimationObjects == null)
            return;

        if (OffscreenNotificationManager.Instance == null)
            return;

        for (int i = 0; i < emp.firstPurchaseAnimationObjects.Length; i++)
        {
            GameObject obj = emp.firstPurchaseAnimationObjects[i];

            if (obj == null)
                continue;

            OffscreenNotificationManager.Instance.NotifyUntilVisible(obj.transform);
        }
    }
}