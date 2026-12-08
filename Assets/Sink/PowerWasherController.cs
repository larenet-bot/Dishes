using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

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

    [Header("Turbo Jet Timing")]
    [Min(0.1f)] public float firstSkillCheckMinSeconds = 10f;
    [Min(0.1f)] public float firstSkillCheckMaxSeconds = 15f;
    [Min(0.1f)] public float repeatSkillCheckMinSeconds = 4f;
    [Min(0.1f)] public float repeatSkillCheckMaxSeconds = 8f;
    [Min(1f)]
    [Tooltip("Extra wash-rate factor after the first successful check. 1 keeps the normal maximum; 2 preserves the old double-speed bonus as a sustained reward.")]
    public float turboJetRateMultiplier = 1f;
    [Tooltip("Optional checkbox. Checked means skill checks are disabled; normal momentum is unaffected.")]
    public Toggle disableSkillChecksToggle;
    [Tooltip("Initial setting and fallback if no checkbox is assigned.")]
    public bool disableSkillChecks = false;

    private float warmupSeconds;
    private float momentumBonus;
    private float holdStageUnits;
    private float nextSkillCheckRemaining = -1f;
    private float activeSkillCheckElapsed;
    private bool isTurboJetSkillCheckActive;
    private bool turboJetMode;
    private bool turboJetStreakEstablished;
    private SinkManager describedSinkManager;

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
        if (momentumFill != null)
            momentumFill.raycastTarget = false;
        if (momentumMultiplierText != null)
            momentumMultiplierText.raycastTarget = false;
    }

    private void OnEnable()
    {
        if (disableSkillChecksToggle != null)
        {
            disableSkillChecksToggle.SetIsOnWithoutNotify(disableSkillChecks);
            disableSkillChecksToggle.onValueChanged.AddListener(SetSkillChecksDisabled);
        }
    }

    private void Start()
    {
        RefreshSinkReference();
        RefreshHUD(false, false, 0f);
    }

    private void OnDisable()
    {
        if (disableSkillChecksToggle != null)
            disableSkillChecksToggle.onValueChanged.RemoveListener(SetSkillChecksDisabled);
        ResetHoldState();
        RefreshHUD(false, false, 0f);
    }

    public void SetSkillChecksDisabled(bool disabled)
    {
        if (disableSkillChecks != disabled)
        {
            disableSkillChecks = disabled;
            // Opting out never destroys earned normal momentum. Opting back in
            // begins a fresh initial wait at full momentum.
            CancelTurboJet();
        }
        if (disableSkillChecksToggle != null)
            disableSkillChecksToggle.SetIsOnWithoutNotify(disabled);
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

            if (full && hasTechnique && !disableSkillChecks && powerWasherSkillCheckUI != null && powerWasherSkillCheckUI.enabled)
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
                dishClicker.ApplyStageUnitsFromPowerWasher(whole);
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
        turboJetMode = true;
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

        if (!IsWashingInputActive() || disableSkillChecks)
        {
            CancelTurboJet();
            return;
        }

        if (success)
        {
            turboJetStreakEstablished = true;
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

    private float GetMomentumMultiplier()
    {
        float multiplier = 1f + momentumBonus;
        if (turboJetStreakEstablished && !disableSkillChecks)
            multiplier *= Mathf.Max(1f, turboJetRateMultiplier);
        return multiplier;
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
        turboJetMode = false;
        turboJetStreakEstablished = false;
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
        if (disableSkillChecksToggle != null)
            SetVisible(disableSkillChecksToggle.gameObject, showMomentum && showTechniqueToggle);

        float fill = maxBonus > 0f ? Mathf.Clamp01(momentumBonus / maxBonus) : 0f;
        Color color = turboJetMode ? turboJetColor : Color.Lerp(emptyMomentumColor, fullMomentumColor, fill);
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
        if (sinkManager == null || describedSinkManager == sinkManager)
            return;

        // Refresh only the four affected runtime node descriptions, including
        // scene-serialized trees. Leave partner-authored SinkManager, prerequisites,
        // IDs, costs, visuals, and all other branches untouched.
        describedSinkManager = sinkManager;
        SetNodeDescription("pw_momentum1", "Hold click for 3 seconds to build momentum at +5% per second, up to +25%. Releasing click slowly drains momentum.");
        SetNodeDescription("pw_momentum2", "Momentum builds at +7% per second, up to +40%. Releasing click slowly drains momentum.");
        SetNodeDescription("pw_momentum3", "Momentum builds at +10% per second, up to +50%. Releasing click slowly drains momentum.");
        string techniqueDescription = "With a momentum upgrade, hold at full momentum to trigger Turbo Jet skill checks. Keep hitting checks to maintain the streak; missing one resets momentum. Disable checks to hold normal maximum momentum.";
        if (turboJetRateMultiplier > 1f)
            techniqueDescription += " Successful checks multiply wash speed by " +
                turboJetRateMultiplier.ToString("0.0#", CultureInfo.InvariantCulture) + "x during the streak.";
        SetNodeDescription(powerWasherTechniqueNodeId, techniqueDescription);
    }

    private void SetNodeDescription(string id, string description)
    {
        SinkManager.SinkNode node = sinkManager.GetNode(id);
        if (node != null && node.branch == SinkManager.SinkType.PowerWasher)
            node.description = description;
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
