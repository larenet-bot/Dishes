using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Serialization;

/// <summary>
/// Handles power-washer hold-to-clean behavior, persistent momentum between holds,
/// and the Turbo Jet skill-check streak. DishClicker remains responsible for washing
/// stages, completed dishes, and rewards.
/// </summary>
[DefaultExecutionOrder(-10)]
public class PowerWasherController : MonoBehaviour
{
    [Header("References")]
    [Tooltip("DishClicker owner to apply stage progress to.")]
    public DishClicker dishClicker;

    [Tooltip("Optional direct reference. Falls back to SinkManager.Instance at runtime.")]
    public SinkManager sinkManager;

    [Header("Hold Settings")]
    [Tooltip("Enables hold-to-clean behavior when the active sink is a power washer.")]
    public bool enablePowerWasherHold = true;

    [Tooltip("When enabled, hold input only counts while the pointer is over the dish image.")]
    public bool requirePointerOverDishImage = true;

    [Header("Technique / Skill Check")]
    [Tooltip("Optional Turbo Jet skill check UI used by the power washer.")]
    public PowerWasherSkillCheckUI powerWasherSkillCheckUI;

    [Tooltip("Node ID used to check whether the Turbo Jet technique has been purchased.")]
    public string powerWasherTechniqueNodeId = "pw_technique";

    [Header("Momentum Meter")]
    [Tooltip("Optional HUD parent containing the meter, multiplier and toggle. Must not contain this controller or skill-check UI.")]
    public GameObject momentumHUD;
    [Tooltip("Image Type = Filled, Fill Method = Horizontal, Fill Origin = Left.")]
    public Image momentumFill;
    public TMP_Text momentumMultiplierText;
    public Color emptyMomentumColor = new Color(0.25f, 0.85f, 0.25f, 1f);
    public Color fullMomentumColor = new Color(1f, 0.55f, 0.08f, 1f);
    public Color turboJetColor = new Color(1f, 0.18f, 0.18f, 1f);
    [Min(0.1f)]
    [Tooltip("Seconds for a full meter to drain when not washing.")]
    public float momentumDecaySeconds = 10f;

    [Header("Reward Text")]
    [Range(0.05f, 1f)]
    [Tooltip("Lifetime multiplier for dish rewards earned by the power washer at full momentum. 1 keeps the normal lifetime; 0.35 uses 35%. Upward speed is unchanged.")]
    public float fullMomentumRewardTextLifetimeMultiplier = 0.35f;

    [Header("Wash SFX Volume")]
    [Range(0f, 1f)]
    [Tooltip("Relative wash SFX volume at full momentum before the first successful skill check, including when skill checks are disabled.")]
    public float fullMomentumSfxVolumeMultiplier = 0.95f;
    [Range(0f, 1f)]
    [Tooltip("Relative volume of wash-tick and dish-completion sounds after the first successful skill check.")]
    public float firstSkillCheckSfxVolumeMultiplier = 0.90f;
    [Range(0f, 1f)]
    [Tooltip("Relative wash SFX volume at two consecutive successful skill checks (Overdrive).")]
    public float secondSkillCheckSfxVolumeMultiplier = 0.80f;
    [Range(0f, 1f)]
    [Tooltip("Relative wash SFX volume at three consecutive successful skill checks (Overdrive).")]
    public float thirdSkillCheckSfxVolumeMultiplier = 0.70f;

    [Header("Turbo Jet Timing")]
    [Min(0.1f)] public float firstSkillCheckMinSeconds = 10f;
    [Min(0.1f)] public float firstSkillCheckMaxSeconds = 15f;
    [Min(0.1f)] public float repeatSkillCheckMinSeconds = 4f;
    [Min(0.1f)] public float repeatSkillCheckMaxSeconds = 8f;
    [Min(1f)]
    [Tooltip("Wash-rate factor per successful Turbo Jet stack. Without Overdrive, only one stack applies. With Overdrive, successive stacks multiply together.")]
    public float turboJetRateMultiplier = 1f;
    [Tooltip("Optional checkbox. Checked means skill checks are enabled.")]
    [FormerlySerializedAs("disableSkillChecksToggle")]
    public Toggle enableSkillChecksToggle;
    [Tooltip("Initial setting and fallback if no checkbox is assigned.")]
    public bool enableSkillChecks = true;

    [Header("Turbo Jet Streak / Overdrive")]
    [Range(1, 3)]
    [Tooltip("Maximum consecutive multiplier stacks with Overdrive purchased. Without Overdrive, the maximum is one.")]
    public int maximumTurboJetStreakLevel = 3;
    [Tooltip("Optional UI particle effects. Automatically found on this GameObject if unassigned.")]
    public PowerWasherMomentumEffects momentumEffects;

    private float warmupSeconds;
    private float momentumBonus;
    private float holdStageUnits;
    private float nextSkillCheckRemaining = -1f;
    private float activeSkillCheckElapsed;
    private bool isTurboJetSkillCheckActive;
    private int turboJetSuccessfulChecks;

    public void Initialize(DishClicker owner)
    {
        dishClicker = owner ?? dishClicker;
        if (sinkManager == null)
            sinkManager = SinkManager.Instance;
    }

    private void Awake()
    {
        if (dishClicker == null)
            dishClicker = GetComponent<DishClicker>();
        if (momentumEffects == null)
            momentumEffects = GetComponent<PowerWasherMomentumEffects>();
        if (momentumFill != null)
            momentumFill.raycastTarget = false;
        if (momentumMultiplierText != null)
            momentumMultiplierText.raycastTarget = false;
    }

    private void OnEnable()
    {
        if (enableSkillChecksToggle != null)
        {
            enableSkillChecksToggle.SetIsOnWithoutNotify(enableSkillChecks);
            enableSkillChecksToggle.onValueChanged.AddListener(SetSkillChecksEnabled);
        }
    }

    private void Start()
    {
        RefreshSinkReference();
        RefreshHUD(false, false, 0f);
    }

    private void OnDisable()
    {
        if (enableSkillChecksToggle != null)
            enableSkillChecksToggle.onValueChanged.RemoveListener(SetSkillChecksEnabled);
        ResetHoldState();
        RefreshHUD(false, false, 0f);
    }

    public void SetSkillChecksEnabled(bool enabled)
    {
        if (enableSkillChecks != enabled)
        {
            enableSkillChecks = enabled;
            // Opting out never destroys earned normal momentum. Opting back in
            // begins a fresh initial wait at full momentum.
            CancelTurboJet();
        }
        if (enableSkillChecksToggle != null)
            enableSkillChecksToggle.SetIsOnWithoutNotify(enabled);
    }

    // Compatibility for external callers using the old negative setter.
    public void SetSkillChecksDisabled(bool disabled)
    {
        SetSkillChecksEnabled(!disabled);
    }

    public void OnDishAssigned(DishData data)
    {
        // Momentum belongs to the current washing session, not the dish.
        // Preserve it even if a new dish appears between holds.
        holdStageUnits = 0f;
    }

    private void Update()
    {
        RefreshSinkReference();
        bool washerActive = enablePowerWasherHold && dishClicker != null &&
            sinkManager != null && sinkManager.CurrentSinkType == SinkManager.SinkType.PowerWasher;
        if (!washerActive)
        {
            ResetHoldState();
            RefreshHUD(false, false, 0f);
            return;
        }

        bool hasMomentum = sinkManager.HasPowerWasherMomentum();
        sinkManager.GetPowerWasherMomentumSettings(out float startAfter, out float perSecondBonus, out float maxBonus);
        bool hasTechnique = hasMomentum && !string.IsNullOrWhiteSpace(powerWasherTechniqueNodeId) &&
            sinkManager.IsPurchased(powerWasherTechniqueNodeId);

        float dt = Time.deltaTime;
        bool holding = IsWashingInputActive();
        if (!hasMomentum || maxBonus <= 0f || perSecondBonus <= 0f)
        {
            warmupSeconds = 0f;
            momentumBonus = 0f;
            CancelTurboJet();
        }
        else if (!holding)
        {
            // No washing or skill checks while released/off the dish/in a menu.
            // Cancel the streak, but decay rather than erase normal momentum.
            CancelTurboJet();
            momentumBonus = Mathf.MoveTowards(momentumBonus, 0f,
                maxBonus * dt / Mathf.Max(0.1f, momentumDecaySeconds));
            if (momentumBonus <= 0f)
                warmupSeconds = 0f;
        }
        else
        {
            momentumBonus = Mathf.Clamp(momentumBonus, 0f, maxBonus);
            float warmupRemaining = Mathf.Max(0f, startAfter - warmupSeconds);
            float warmupThisFrame = Mathf.Min(dt, warmupRemaining);
            warmupSeconds += warmupThisFrame;
            float chargeDt = dt - warmupThisFrame;
            float previousBonus = momentumBonus;
            momentumBonus = Mathf.MoveTowards(momentumBonus, maxBonus, perSecondBonus * chargeDt);
            bool full = momentumBonus >= maxBonus;
            float fullDt = full ? Mathf.Max(0f, chargeDt - (maxBonus - previousBonus) / perSecondBonus) : 0f;

            if (full && hasTechnique && enableSkillChecks && powerWasherSkillCheckUI != null && powerWasherSkillCheckUI.enabled)
                UpdateTurboJet(fullDt, dt);
            else
                CancelTurboJet();
        }

        if (holding)
        {
            // Keep the washer running during skill checks. Use the same multiplier
            // for production and the HUD, and the same DishClicker reward path as before.
            holdStageUnits += GetPowerWasherStagesPerSecond() * dt;
            if (holdStageUnits >= 1f)
            {
                int whole = Mathf.FloorToInt(holdStageUnits);
                holdStageUnits -= whole;
                // Read the current charge after Turbo Jet processing, which can reset momentum.
                bool atFullMomentum = hasMomentum && maxBonus > 0f && momentumBonus >= maxBonus;
                float rewardTextLifetimeMultiplier = atFullMomentum
                    ? Mathf.Clamp(fullMomentumRewardTextLifetimeMultiplier, 0.05f, 1f)
                    : 1f;
                dishClicker.ApplyStageUnitsFromPowerWasher(whole, rewardTextLifetimeMultiplier, GetWashSfxVolumeMultiplier(atFullMomentum));
            }
        }
        else
        {
            holdStageUnits = 0f;
        }

        RefreshHUD(hasMomentum, hasTechnique, maxBonus);
    }

    private bool IsWashingInputActive()
    {
        if (dishClicker == null || !dishClicker.isActiveAndEnabled || dishClicker.GetCurrentDishData() == null)
            return false;
        if (MenuManager.Instance != null && MenuManager.Instance.HasAnyMenuOpen())
            return false;
        return Input.GetMouseButton(0) && (!requirePointerOverDishImage || IsPointerOverDishImage());
    }

    private void UpdateTurboJet(float fullDt, float dt)
    {
        if (isTurboJetSkillCheckActive)
        {
            // The UI normally resolves its own timeout. The controller's watchdog
            // prevents an orphaned active check from leaving the streak stuck.
            if (!powerWasherSkillCheckUI.IsActive || !powerWasherSkillCheckUI.isActiveAndEnabled)
            {
                CancelTurboJet();
                return;
            }
            activeSkillCheckElapsed += dt;
            float timeout = Mathf.Max(0.1f, powerWasherSkillCheckUI.durationSeconds) + 0.35f;
            if (activeSkillCheckElapsed > timeout)
            {
                powerWasherSkillCheckUI.Cancel();
                OnTurboJetSkillCheckResolved(false);
            }
            return;
        }

        if (nextSkillCheckRemaining < 0f)
            nextSkillCheckRemaining = SampleInterval(firstSkillCheckMinSeconds, firstSkillCheckMaxSeconds);
        nextSkillCheckRemaining -= fullDt;
        if (nextSkillCheckRemaining <= 0f)
            TryBeginTurboJetSkillCheck();
    }

    private static float SampleInterval(float first, float second)
    {
        float min = Mathf.Max(0.1f, Mathf.Min(first, second));
        float max = Mathf.Max(min, Mathf.Max(first, second));
        return Random.Range(min, max);
    }

    private void TryBeginTurboJetSkillCheck()
    {
        isTurboJetSkillCheckActive = true;
        activeSkillCheckElapsed = 0f;
        nextSkillCheckRemaining = -1f;
        try
        {
            powerWasherSkillCheckUI.Begin(OnTurboJetSkillCheckResolved);
            if (!powerWasherSkillCheckUI.IsActive || !powerWasherSkillCheckUI.isActiveAndEnabled)
                CancelTurboJet();
        }
        catch (System.Exception ex)
        {
            Debug.LogException(ex, this);
            CancelTurboJet();
        }
    }

    private void OnTurboJetSkillCheckResolved(bool success)
    {
        if (!isTurboJetSkillCheckActive)
            return;
        isTurboJetSkillCheckActive = false;
        activeSkillCheckElapsed = 0f;

        if (!IsWashingInputActive() || !enableSkillChecks)
        {
            CancelTurboJet();
            return;
        }

        if (success)
        {
            turboJetSuccessfulChecks = Mathf.Min(turboJetSuccessfulChecks + 1, GetTurboJetStreakLimit());
            nextSkillCheckRemaining = SampleInterval(repeatSkillCheckMinSeconds, repeatSkillCheckMaxSeconds);
        }
        else
        {
            // Failed timing or timeout: reset only the momentum, not the actual
            // dish's already-completed stages, inventory, or earned profit.
            warmupSeconds = 0f;
            momentumBonus = 0f;
            holdStageUnits = 0f;
            CancelTurboJet();
        }

        // Reflect a result immediately rather than leaving the HUD red for a frame.
        if (sinkManager != null && sinkManager.CurrentSinkType == SinkManager.SinkType.PowerWasher)
        {
            sinkManager.GetPowerWasherMomentumSettings(out _, out _, out float maxBonus);
            RefreshHUD(sinkManager.HasPowerWasherMomentum(), sinkManager.IsPurchased(powerWasherTechniqueNodeId), maxBonus);
        }
    }

    private int GetTurboJetStreakLimit()
    {
        bool hasOverdrive = sinkManager != null &&
            sinkManager.IsPurchased(SinkManager.PowerWasherOverdriveNodeId);
        return hasOverdrive ? Mathf.Clamp(maximumTurboJetStreakLevel, 1, 3) : 1;
    }

    private int GetTurboJetStreakLevel()
    {
        return enableSkillChecks ? Mathf.Clamp(turboJetSuccessfulChecks, 0, GetTurboJetStreakLimit()) : 0;
    }

    private float GetWashSfxVolumeMultiplier(bool atFullMomentum)
    {
        switch (GetTurboJetStreakLevel())
        {
            case 3: return Mathf.Clamp01(thirdSkillCheckSfxVolumeMultiplier);
            case 2: return Mathf.Clamp01(secondSkillCheckSfxVolumeMultiplier);
            case 1: return Mathf.Clamp01(firstSkillCheckSfxVolumeMultiplier);
            default: return atFullMomentum ? Mathf.Clamp01(fullMomentumSfxVolumeMultiplier) : 1f;
        }
    }

    private float GetMomentumMultiplier()
    {
        return (1f + momentumBonus) * Mathf.Pow(Mathf.Max(1f, turboJetRateMultiplier), GetTurboJetStreakLevel());
    }

    private float GetPowerWasherStagesPerSecond()
    {
        float stagesPerSecond = sinkManager.GetPowerWasherBaseStagesPerSecond();
        stagesPerSecond *= sinkManager.GetPowerWasherNozzleMultiplier();
        return stagesPerSecond * GetMomentumMultiplier();
    }

    private void CancelTurboJet()
    {
        bool hadActiveCheck = isTurboJetSkillCheckActive;
        isTurboJetSkillCheckActive = false;
        turboJetSuccessfulChecks = 0;
        activeSkillCheckElapsed = 0f;
        nextSkillCheckRemaining = -1f;
        if (hadActiveCheck && powerWasherSkillCheckUI != null)
            powerWasherSkillCheckUI.Cancel();
    }

    private void ResetHoldState()
    {
        warmupSeconds = 0f;
        momentumBonus = 0f;
        holdStageUnits = 0f;
        CancelTurboJet();
    }

    private void RefreshHUD(bool showMomentum, bool showTechniqueToggle, float maxBonus)
    {
        if (momentumHUD != null)
            SetVisible(momentumHUD, showMomentum);
        else
        {
            if (momentumFill != null) SetVisible(momentumFill.gameObject, showMomentum);
            if (momentumMultiplierText != null) SetVisible(momentumMultiplierText.gameObject, showMomentum);
        }
        if (enableSkillChecksToggle != null)
            SetVisible(enableSkillChecksToggle.gameObject, showMomentum && showTechniqueToggle);

        float fill = maxBonus > 0f ? Mathf.Clamp01(momentumBonus / maxBonus) : 0f;
        int streakLevel = showMomentum && showTechniqueToggle ? GetTurboJetStreakLevel() : 0;
        Color color = streakLevel > 0 ? turboJetColor : Color.Lerp(emptyMomentumColor, fullMomentumColor, fill);
        if (momentumEffects != null)
            momentumEffects.SetStreakLevel(streakLevel, momentumFill);
        if (momentumFill != null)
        {
            momentumFill.fillAmount = fill;
            momentumFill.color = color;
        }
        if (momentumMultiplierText != null)
        {
            string label = GetMomentumMultiplier().ToString("0.0#", CultureInfo.InvariantCulture) + "x";
            if (momentumMultiplierText.text != label)
                momentumMultiplierText.text = label;
            momentumMultiplierText.color = color;
        }
    }

    private static void SetVisible(GameObject target, bool visible)
    {
        if (target != null && target.activeSelf != visible)
            target.SetActive(visible);
    }

    private void RefreshSinkReference()
    {
        if (sinkManager == null)
            sinkManager = SinkManager.Instance;
    }

    private bool IsPointerOverDishImage()
    {
        if (dishClicker == null || dishClicker.dishVisual == null || dishClicker.dishVisual.dishImage == null)
            return true;

        Canvas canvas = dishClicker.dishVisual.dishImage.canvas;
        Camera canvasCamera = null;
        if (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay)
            canvasCamera = canvas.worldCamera;

        return RectTransformUtility.RectangleContainsScreenPoint(
            dishClicker.dishVisual.dishImage.rectTransform,
            Input.mousePosition,
            canvasCamera);
    }
}
