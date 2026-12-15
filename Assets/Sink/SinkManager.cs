using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

public class SinkManager : MonoBehaviour
{
    public static SinkManager Instance { get; private set; }
    public const string PowerWasherOverdriveNodeId = "pw_technique2";

    public enum SinkType
    {
        Basic = 0,
        PowerWasher = 1,
        WashBasin = 2,
        Dishwasher = 3
    }

    [Serializable]
    public class SinkNode
    {
        [Header("Identity")]
        public string id;
        public SinkType branch = SinkType.PowerWasher;
        public int tier = 1;
        [Tooltip("Horizontal upgrade path. 0 = automatic for existing nodes; 1, 2, 3... = explicit row.")]
        [Min(0)] public int pathIndex = 0;

        [Header("Text")]
        public string displayName;
        [TextArea] public string description;
        [TextArea] public string loreDescription;

        [Header("Visuals")]
        [Tooltip("Optional artwork for this upgrade on the redesigned node prefab.")]
        public Sprite upgradeIcon;

        [Header("Purchase")]
        public float cost = 0f;
        public bool isTechnique = false;
        [Tooltip("Preserve retired upgrades in saves/refunds without displaying them in the menu.")]
        public bool hiddenFromMenu = false;

        [Tooltip("If true, purchasing this node commits the player to this sink branch (if still Basic).")]
        public bool unlocksSinkType = false;

        [Tooltip("All of these node IDs must be purchased before this node can be bought.")]
        public List<string> requires = new List<string>();
    }

    [Header("Power Washer - Base")]
    [Min(0.01f)]
    [Tooltip("Stage-units produced per second before nozzle, momentum and Turbo Jet bonuses.")]
    public float powerWasherBaseStagesPerSecond = 2f;

    [Header("Power Washer - Nozzles")]
    [Min(1f)] [Tooltip("Total wash-rate multiplier; 1.20 means +20%.")]
    public float pressureNozzleMultiplier = 1.20f;
    [Min(1f)] [Tooltip("Replaces the Pressure Nozzle multiplier.")]
    public float fireHoseMultiplier = 1.30f;
    [Min(1f)] [Tooltip("Replaces the Fire Hose multiplier.")]
    public float industrialPumpMultiplier = 1.40f;

    [Header("Power Washer - Momentum")]
    [Min(0f)] [Tooltip("Seconds of holding before momentum starts charging from empty.")]
    public float powerWasherMomentumWarmupSeconds = 3f;
    [Min(0f)] [Tooltip("Bonus gained each second; 0.06 means +6 percentage points per second.")]
    public float reinforcedHoseGainPerSecond = 0.06f;
    [Min(0f)] [Tooltip("Maximum additional wash-rate bonus; 0.30 means +30%.")]
    public float reinforcedHoseMaxBonus = 0.30f;
    [Min(0f)] public float kevlarLiningGainPerSecond = 0.08f;
    [Min(0f)] public float kevlarLiningMaxBonus = 0.45f;
    [Min(0f)] public float tanksBarrelGainPerSecond = 0.12f;
    [Min(0f)] public float tanksBarrelMaxBonus = 0.60f;

    [Header("Nodes")]
    [Tooltip("Define your whole tree here. If empty at runtime, this script will seed defaults.")]
    public List<SinkNode> nodes = new List<SinkNode>();

    [Header("Reset Settings")]
    [Range(0f, 1f)]
    public float refundEfficiency = 0.9f;

    [Header("Sink Sprites (optional)")]
    public Sprite basicSinkSprite;
    public Sprite powerWasherSinkSprite;
    public Sprite washBasinSinkSprite;
    public Sprite dishwasherSinkSprite;

    public event Action<SinkType> OnSinkTypeChanged;
    public event Action<string> OnNodePurchased;
    public event Action OnSinkReset;

    [SerializeField] private SinkType currentSinkType = SinkType.Basic;
    private readonly HashSet<string> purchased = new HashSet<string>();
    private readonly Dictionary<string, SinkNode> nodeById = new Dictionary<string, SinkNode>();

    // Overnight Soak tracking (wash basin technique)
    private long washBasinSoakProgress = 0;
    private bool washBasinSoakReady = false;

    public SinkType CurrentSinkType => currentSinkType;

    // 0 = hidden, 1 = revealed/pulsing, 2 = permanently revealed.
    public int SinkButtonDiscoveryState { get; private set; }

    public void MarkSinkButtonRevealed()
    {
        if (SinkButtonDiscoveryState == 0) SinkButtonDiscoveryState = 1;
    }

    private void Awake()
    {
        if (Instance != null && Instance != this) Destroy(gameObject);
        else Instance = this;

        if (nodes == null || nodes.Count == 0)
        {
            SeedDefaults();
        }

        EnsureWashBasinSoakPopupNode();
        EnsureDishwasherThirdRackVisible();
        EnsurePowerWasherTechniquePrerequisite();
        EnsurePowerWasherOverdriveNode();
        BuildLookup();
    }

    private void EnsureWashBasinSoakPopupNode()
    {
        const string nodeId = "wb_soak_popup";

        if (nodes == null)
            nodes = new List<SinkNode>();

        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i] != null && nodes[i].id == nodeId)
                return;
        }

        nodes.Add(new SinkNode
        {
            id = nodeId,
            branch = SinkType.WashBasin,
            tier = 3,
            displayName = "Soak slots",
            description = "When Overnight Soak is ready, clicking the next dish will roll a slot machine to increase profit on dish",
            loreDescription = "",
            cost = 1800f,
            requires = new List<string> { "wb_technique" }
        });
    }

    // Retain the existing third-rack visibility migration without changing authored text.
    private void EnsureDishwasherThirdRackVisible()
    {
        if (nodes == null) return;
        foreach (SinkNode node in nodes)
        {
            if (node != null && node.id == "dw_amount3")
                node.hiddenFromMenu = false;
        }
    }

    // Apply the additional prerequisite to existing scene-serialized trees as well.
    private void EnsurePowerWasherTechniquePrerequisite()
    {
        foreach (SinkNode node in nodes)
        {
            if (node == null || node.id != "pw_technique" || node.branch != SinkType.PowerWasher)
                continue;

            if (node.requires == null)
                node.requires = new List<string>();
            if (!node.requires.Contains("pw_momentum1"))
                node.requires.Add("pw_momentum1");
        }
    }

    // Add the new node to existing serialized trees before save restoration.
    // An Inspector-authored node with this ID is never replaced.
    private bool EnsurePowerWasherOverdriveNode()
    {
        if (nodes == null || nodes.Any(n => n != null && n.id == PowerWasherOverdriveNodeId))
            return false;

        SinkNode predecessor = nodes.Find(n => n != null && n.id == "pw_technique" &&
            n.branch == SinkType.PowerWasher);
        if (predecessor == null)
            return false;

        nodes.Add(new SinkNode
        {
            id = PowerWasherOverdriveNodeId,
            branch = SinkType.PowerWasher,
            tier = predecessor.tier + 1,
            pathIndex = predecessor.pathIndex > 0 ? predecessor.pathIndex : 3,
            displayName = "TECHNIQUE: Overdrive",
            description = "Consecutive successful Turbo Jet skill checks stack the wash-rate multiplier up to three times. Keep succeeding to maintain the boost.",
            loreDescription = "",
            cost = 100000f,
            isTechnique = true,
            requires = new List<string> { predecessor.id }
        });
        return true;
    }

    // Persist the automatically supplied node in the scene so its price, icon and
    // text can be edited outside Play mode. Runtime fallback also supports old scenes.
    [ContextMenu("Add Power Washer Overdrive Node")]
    private void AddPowerWasherOverdriveNodeInInspector()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("Add Overdrive outside Play mode to save the node in the scene.", this);
            return;
        }
#if UNITY_EDITOR
        UnityEditor.Undo.RecordObject(this, "Add Power Washer Overdrive Node");
#endif
        if (EnsurePowerWasherOverdriveNode())
        {
#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetDirty(this);
            UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(this);
            if (gameObject.scene.IsValid())
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
#endif
        }
    }

    private void BuildLookup()
    {
        nodeById.Clear();

        if (nodes == null) return;

        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            if (n == null) continue;
            if (string.IsNullOrWhiteSpace(n.id)) continue;

            if (!nodeById.ContainsKey(n.id))
                nodeById.Add(n.id, n);
            else
                Debug.LogWarning($"[SinkManager] Duplicate node id '{n.id}' found. IDs must be unique.");
        }
    }

    // --------------------------
    // Public API (state)
    // --------------------------

    public bool IsPurchased(string nodeId) => !string.IsNullOrWhiteSpace(nodeId) && purchased.Contains(nodeId);

    public SinkNode GetNode(string nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return null;
        nodeById.TryGetValue(nodeId, out var node);
        return node;
    }

    public List<SinkNode> GetNodesForBranch(SinkType branch)
    {
        if (nodes == null) return new List<SinkNode>();

        return nodes
            .Select((n, idx) => new { n, idx })
            .Where(x => x.n != null && x.n.branch == branch && !x.n.hiddenFromMenu)
            .OrderBy(x => x.n.tier)
            .ThenBy(x => x.idx) // keeps your inspector order within a tier
            .Select(x => x.n)
            .ToList();
    }

    public bool CanPurchase(string nodeId)
    {
        var node = GetNode(nodeId);
        if (node == null) return false;
        if (node.hiddenFromMenu) return false;
        if (IsPurchased(nodeId)) return false;

        // Lockout after commit
        if (currentSinkType != SinkType.Basic && node.branch != currentSinkType)
            return false;

        // Must buy unlock node first if still Basic
        if (currentSinkType == SinkType.Basic && !node.unlocksSinkType)
            return false;

        // Prereqs
        if (node.requires != null && node.requires.Count > 0)
        {
            for (int i = 0; i < node.requires.Count; i++)
            {
                if (!IsPurchased(node.requires[i])) return false;
            }
        }

        return true;
    }

    public bool TryPurchase(string nodeId)
    {
        Debug.Log($"Purchase Manager: {GetInstanceID()}");
        var node = GetNode(nodeId);
        if (node == null) return false;
        if (!CanPurchase(nodeId)) return false;

        if (ScoreManager.Instance == null)
        {
            Debug.LogWarning("[SinkManager] ScoreManager.Instance not found.");
            return false;
        }

        float wallet = ScoreManager.Instance.GetTotalProfit();
        if (wallet < node.cost) return false;

        // Pay (purchase should be ignored by profit-rate average)
        ScoreManager.Instance.SubtractProfit(node.cost, isPurchase: true);

        purchased.Add(node.id);
        Debug.Log($"Purchased {node.id}");
        Debug.Log($"pw_rate1? {IsPurchased("pw_rate1")}");
        Debug.Log($"pw_technique? {IsPurchased("pw_technique")}");

        // Commit if this was the first unlock
        if (node.unlocksSinkType && currentSinkType == SinkType.Basic)
        {
            currentSinkType = node.branch;
            SinkButtonDiscoveryState = 2;
            OnSinkTypeChanged?.Invoke(currentSinkType);
        }

        OnNodePurchased?.Invoke(node.id);
        return true;
    }

    public float GetTotalSpentOnSinks()
    {
        float sum = 0f;

        foreach (var id in purchased)
        {
            var n = GetNode(id);
            if (n != null) sum += Mathf.Max(0f, n.cost);
        }

        return sum;
    }

    public float GetRefundAmount()
    {
        return GetTotalSpentOnSinks() * Mathf.Clamp01(refundEfficiency);
    }

    public bool ResetToBasicAndRefund()
    {
        if (ScoreManager.Instance == null)
        {
            Debug.LogWarning("[SinkManager] ScoreManager.Instance not found.");
            return false;
        }

        if (currentSinkType == SinkType.Basic && purchased.Count == 0)
            return false;

        float refund = GetRefundAmount();

        purchased.Clear();
        currentSinkType = SinkType.Basic;

        washBasinSoakProgress = 0;
        washBasinSoakReady = false;
        // Refund should be ignored by ProfitRate average
        if (refund > 0f)
            ScoreManager.Instance.AddBubbleReward(refund);

        OnSinkTypeChanged?.Invoke(currentSinkType);
        OnSinkReset?.Invoke();
        return true;
    }

    public Sprite GetCurrentSinkSprite()
    {
        switch (currentSinkType)
        {
            case SinkType.PowerWasher: return powerWasherSinkSprite != null ? powerWasherSinkSprite : basicSinkSprite;
            case SinkType.WashBasin: return washBasinSinkSprite != null ? washBasinSinkSprite : basicSinkSprite;
            case SinkType.Dishwasher: return dishwasherSinkSprite != null ? dishwasherSinkSprite : basicSinkSprite;
            default: return basicSinkSprite;
        }
    }

    // --------------------------
    // Public API (modifiers)
    // These are read-only helpers for DishClicker later.
    // --------------------------

    // Power Washer
    public float GetPowerWasherBaseStagesPerSecond() => Mathf.Max(0.01f, powerWasherBaseStagesPerSecond);

    public float GetPowerWasherNozzleMultiplier()
    {
        if (IsPurchased("pw_rate3")) return Mathf.Max(1f, industrialPumpMultiplier);
        if (IsPurchased("pw_rate2")) return Mathf.Max(1f, fireHoseMultiplier);
        if (IsPurchased("pw_rate1")) return Mathf.Max(1f, pressureNozzleMultiplier);
        return 1f;
    }


    public bool HasPowerWasherMomentum() => HasAny("pw_momentum1", "pw_momentum2", "pw_momentum3");
    public void GetPowerWasherMomentumSettings(out float startAfterSeconds, out float perSecondBonus, out float maxBonus)
    {
        startAfterSeconds = Mathf.Max(0f, powerWasherMomentumWarmupSeconds);

        if (IsPurchased("pw_momentum3"))
        {
            perSecondBonus = Mathf.Max(0f, tanksBarrelGainPerSecond);
            maxBonus = Mathf.Max(0f, tanksBarrelMaxBonus);
            return;
        }
        if (IsPurchased("pw_momentum2"))
        {
            perSecondBonus = Mathf.Max(0f, kevlarLiningGainPerSecond);
            maxBonus = Mathf.Max(0f, kevlarLiningMaxBonus);
            return;
        }
        if (IsPurchased("pw_momentum1"))
        {
            perSecondBonus = Mathf.Max(0f, reinforcedHoseGainPerSecond);
            maxBonus = Mathf.Max(0f, reinforcedHoseMaxBonus);
            return;
        }

        perSecondBonus = 0f;
        maxBonus = 0f;
    }


    public bool HasTurboJetTechnique() => IsPurchased("pw_technique");
    // Wash Basin
    public int GetWashBasinManualMultiplier()
    {
        if (currentSinkType != SinkType.WashBasin) return 1;
        return 2;
    }

    public int GetWashBasinFlatBonusDishes()
    {
        int bonus = 0;
        if (IsPurchased("wb_hole1")) bonus += 2;
        if (IsPurchased("wb_hole2")) bonus += 2;
        if (IsPurchased("wb_hole3")) bonus += 2;
        return bonus;
    }


    public bool HasOvernightSoakTechnique() => IsPurchased("wb_technique");
    public bool TryRollWashBasinExtraDishes(out int extra)
    {
        extra = 0;

        if (IsPurchased("wb_chance3"))
        {
            extra = 1;

            int more = RollFromChances(new (int dishes, float chance)[]
            {
                (2, 0.25f),
                (3, 0.10f),
                (4, 0.10f),
                (5, 0.05f)
            });

            extra = Mathf.Max(extra, more);
            return true;
        }

        if (IsPurchased("wb_chance2"))
        {
            extra = RollFromChances(new (int dishes, float chance)[]
            {
                (1, 0.50f),
                (2, 0.25f),
                (3, 0.10f),
                (4, 0.05f)
            });
            return extra > 0;
        }

        if (IsPurchased("wb_chance1"))
        {
            extra = RollFromChances(new (int dishes, float chance)[]
            {
                (1, 0.40f),
                (2, 0.15f),
                (3, 0.05f)
            });
            return extra > 0;
        }

        return false;
    }


    // Overnight Soak (Wash Basin technique)
    public bool IsOvernightSoakReady()
    {
        return washBasinSoakReady;
    }

    public void AddOvernightSoakProgress(long dishesCleaned)
    {
        if (currentSinkType != SinkType.WashBasin) return;
        if (!HasOvernightSoakTechnique()) return;
        if (washBasinSoakReady) return;

        if (dishesCleaned < 0) dishesCleaned = 0;

        washBasinSoakProgress += dishesCleaned;

        if (washBasinSoakProgress >= 100)
            washBasinSoakReady = true;
    }

    public long ApplyOvernightSoakIfReady(long dishesAwarded)
    {
        if (currentSinkType != SinkType.WashBasin) return dishesAwarded;
        if (!HasOvernightSoakTechnique()) return dishesAwarded;
        if (!washBasinSoakReady) return dishesAwarded;

        washBasinSoakReady = false;
        washBasinSoakProgress = 0;

        return dishesAwarded * 2;
    }

    // Dishwasher
    public bool HasDishwasher() => currentSinkType == SinkType.Dishwasher;

    public float GetDishwasherCycleSeconds()
    {
        float seconds = 90f;

        if (IsPurchased("dw_time1")) seconds -= 30f;
        if (IsPurchased("dw_time2")) seconds -= 30f;
        if (IsPurchased("dw_time3")) seconds -= 30f;

        // Zero-second cycles would allow a continuous, unbounded profit loop.
        return Mathf.Max(5f, seconds);
    }


    // Legacy API: capacity upgrades now grant separate racks, not extra rewards.
    public float GetDishwasherDishesMultiplier() => 1f;


    public bool HasDishpodTechnique() => IsPurchased("dw_technique");
    public bool HasHeatDryBoostTechnique() => IsPurchased("dw_technique");
    // --------------------------
    // Save hooks (optional)
    // --------------------------

    public List<string> GetPurchasedNodeIds()
    {
        return purchased.ToList();
    }

    public void LoadFromSave(SinkType sinkType, List<string> purchasedNodeIds, int sinkButtonDiscoveryState = 0)
    {
        purchased.Clear();

        if (purchasedNodeIds != null)
        {
            for (int i = 0; i < purchasedNodeIds.Count; i++)
            {
                string id = purchasedNodeIds[i];
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (GetNode(id) == null) continue;
                purchased.Add(id);
            }
        }

        currentSinkType = sinkType;
        SinkButtonDiscoveryState = sinkType != SinkType.Basic ? 2 : Mathf.Clamp(sinkButtonDiscoveryState, 0, 2);
        OnSinkTypeChanged?.Invoke(currentSinkType);
    }

    // --------------------------
    // Helpers
    // --------------------------

    private bool HasAny(params string[] ids)
    {
        if (ids == null) return false;
        for (int i = 0; i < ids.Length; i++)
        {
            if (IsPurchased(ids[i])) return true;
        }
        return false;
    }

    private int RollFromChances((int dishes, float chance)[] table)
    {
        // Returns the MAX dishes hit by any entry (so 4 includes hitting 1, 2, etc).
        float r = UnityEngine.Random.value;
        int best = 0;

        float cumulative = 0f;
        for (int i = 0; i < table.Length; i++)
        {
            cumulative += Mathf.Clamp01(table[i].chance);
            if (r <= cumulative)
            {
                best = table[i].dishes;
                break;
            }
        }

        return best;
    }

    private void SeedDefaults()
    {
        nodes = new List<SinkNode>();

        // -------- Power Washer --------
        nodes.Add(new SinkNode
        {
            id = "pw_unlock",
            branch = SinkType.PowerWasher,
            tier = 1,
            displayName = "The Power Washer",
            description = "Unlock the power washer sink. Hold left click to wash. While held, stages auto-complete at 2 stages per second.",
            loreDescription = "",
            cost = 250f,
            unlocksSinkType = true
        });

        nodes.Add(new SinkNode
        {
            id = "pw_rate1",
            branch = SinkType.PowerWasher,
            tier = 2,
            displayName = "Pressure Nozzle",
            description = "Increase stage completion rate by 15% while holding click.",
            loreDescription = "",
            cost = 600f,
            requires = new List<string> { "pw_unlock" }
        });

        nodes.Add(new SinkNode
        {
            id = "pw_momentum1",
            branch = SinkType.PowerWasher,
            tier = 2,
            displayName = "Reinforced Hose",
            description = "Holding click for more than 3 seconds builds momentum, +5% per second, up to +25%.",
            loreDescription = "",
            cost = 600f,
            requires = new List<string> { "pw_unlock" }
        });

        nodes.Add(new SinkNode
        {
            id = "pw_technique",
            branch = SinkType.PowerWasher,
            tier = 2,
            displayName = "TECHNIQUE: Turbo Jet Mode",
            description = "Holding click for 30 seconds triggers a skill check. Success adds a burn effect that cleans twice as fast for 4 seconds.",
            loreDescription = "",
            cost = 1800f,
            isTechnique = true,
            requires = new List<string> { "pw_unlock", "pw_momentum1" }
        });

        nodes.Add(new SinkNode
        {
            id = "pw_rate2",
            branch = SinkType.PowerWasher,
            tier = 3,
            displayName = "Fire Hose",
            description = "Upgrade Pressure Nozzle. Hold wash rate becomes +20%.",
            loreDescription = "",
            cost = 1800f,
            requires = new List<string> { "pw_rate1" }
        });

        nodes.Add(new SinkNode
        {
            id = "pw_momentum2",
            branch = SinkType.PowerWasher,
            tier = 3,
            displayName = "Kevlar Lining",
            description = "Upgrade Reinforced Hose. Momentum becomes +7% per second, up to +40%.",
            loreDescription = "",
            cost = 1800f,
            requires = new List<string> { "pw_momentum1" }
        });

        nodes.Add(new SinkNode
        {
            id = "pw_rate3",
            branch = SinkType.PowerWasher,
            tier = 4,
            displayName = "Industrial Pump",
            description = "Upgrade Fire Hose. Hold wash rate becomes +25%.",
            loreDescription = "",
            cost = 5000f,
            requires = new List<string> { "pw_rate2" }
        });

        nodes.Add(new SinkNode
        {
            id = "pw_momentum3",
            branch = SinkType.PowerWasher,
            tier = 4,
            displayName = "A Tank's Barrel",
            description = "Upgrade Kevlar Lining. Momentum becomes +10% per second, up to +50%.",
            loreDescription = "",
            cost = 5000f,
            requires = new List<string> { "pw_momentum2" }
        });

        // -------- Wash Basin --------
        nodes.Add(new SinkNode
        {
            id = "wb_unlock",
            branch = SinkType.WashBasin,
            tier = 1,
            displayName = "The Wash Basin",
            description = "Unlock the wash basin sink. Base manual dishes and all per-click dish upgrades are doubled.",
            loreDescription = "",
            cost = 250f,
            unlocksSinkType = true
        });

        nodes.Add(new SinkNode
        {
            id = "wb_hole1",
            branch = SinkType.WashBasin,
            tier = 2,
            displayName = "Deeper Hole",
            description = "Increase basin depth. After manual washes, +2 dishes.",
            loreDescription = "",
            cost = 600f,
            requires = new List<string> { "wb_unlock" }
        });

        nodes.Add(new SinkNode
        {
            id = "wb_chance1",
            branch = SinkType.WashBasin,
            tier = 2,
            displayName = "Ambidextrous",
            description = "Chance to clean extra dishes: 40% for +1, 15% for +2, 5% for +3.",
            loreDescription = "",
            cost = 600f,
            requires = new List<string> { "wb_unlock" }
        });

        nodes.Add(new SinkNode
        {
            id = "wb_technique",
            branch = SinkType.WashBasin,
            tier = 2,
            displayName = "TECHNIQUE: Overnight Soak",
            description = "Every 100 dishes cleaned, your next manual wash cleans double dishes.",
            loreDescription = "",
            cost = 1800f,
            isTechnique = true,
            requires = new List<string> { "wb_unlock" }
        });

        nodes.Add(new SinkNode
        {
            id = "wb_hole2",
            branch = SinkType.WashBasin,
            tier = 3,
            displayName = "An Even Deeper Hole",
            description = "Increase depth further. +2 more dishes.",
            loreDescription = "",
            cost = 1800f,
            requires = new List<string> { "wb_hole1" }
        });

        nodes.Add(new SinkNode
        {
            id = "wb_chance2",
            branch = SinkType.WashBasin,
            tier = 3,
            displayName = "Hands and Feet",
            description = "Increases extra dish odds and cap: 50% +1, 25% +2, 10% +3, 5% +4.",
            loreDescription = "",
            cost = 1800f,
            requires = new List<string> { "wb_chance1" }
        });

        nodes.Add(new SinkNode
        {
            id = "wb_hole3",
            branch = SinkType.WashBasin,
            tier = 4,
            displayName = "A Quarry",
            description = "Increase depth again. +2 more dishes.",
            loreDescription = "",
            cost = 5000f,
            requires = new List<string> { "wb_hole2" }
        });

        nodes.Add(new SinkNode
        {
            id = "wb_chance3",
            branch = SinkType.WashBasin,
            tier = 4,
            displayName = "The Perfect Soaker",
            description = "Guarantees +1 extra dish. Improves odds for more: 25% +2, 10% +3, 10% +4, 5% +5.",
            loreDescription = "",
            cost = 5000f,
            requires = new List<string> { "wb_chance2" }
        });

        // -------- Dishwasher --------
        nodes.Add(new SinkNode
        {
            id = "dw_unlock",
            branch = SinkType.Dishwasher,
            tier = 1,
            displayName = "The Dishwashing Machine",
            description = "Unlock the dishwasher sink. Adds a 5 minute rinse cycle. When complete, it auto-washes the amount of dishes your manual wash would do.",
            loreDescription = "",
            cost = 250f,
            unlocksSinkType = true
        });

        nodes.Add(new SinkNode
        {
            id = "dw_amount1",
            branch = SinkType.Dishwasher,
            tier = 2,
            displayName = "More Racks",
            description = "Increase dishes done per cycle by 50%.",
            loreDescription = "",
            cost = 600f,
            requires = new List<string> { "dw_unlock" }
        });

        nodes.Add(new SinkNode
        {
            id = "dw_time1",
            branch = SinkType.Dishwasher,
            tier = 2,
            displayName = "Faster Cycle",
            description = "Decrease rinse cycle by 1 minute.",
            loreDescription = "",
            cost = 600f,
            requires = new List<string> { "dw_unlock" }
        });

        nodes.Add(new SinkNode
        {
            id = "dw_technique",
            branch = SinkType.Dishwasher,
            tier = 2,
            displayName = "TECHNIQUE: Heat Dry Boost",
            description = "Every 10th auto-wash yields double cash.",
            loreDescription = "",
            cost = 1800f,
            isTechnique = true,
            requires = new List<string> { "dw_unlock" }
        });

        nodes.Add(new SinkNode
        {
            id = "dw_amount2",
            branch = SinkType.Dishwasher,
            tier = 3,
            displayName = "Efficient Placement",
            description = "Increase dishes done per cycle by 100%.",
            loreDescription = "",
            cost = 1800f,
            requires = new List<string> { "dw_amount1" }
        });

        nodes.Add(new SinkNode
        {
            id = "dw_time2",
            branch = SinkType.Dishwasher,
            tier = 3,
            displayName = "Increase Water Pressure",
            description = "Decrease rinse cycle by an additional minute.",
            loreDescription = "",
            cost = 1800f,
            requires = new List<string> { "dw_time1" }
        });

        nodes.Add(new SinkNode
        {
            id = "dw_amount3",
            branch = SinkType.Dishwasher,
            tier = 4,
            displayName = "Triple Decker",
            description = "Unlock a fourth rack matching the Top Rack in size.",
            loreDescription = "",
            cost = 5000f,
            requires = new List<string> { "dw_amount2" }
        });

        nodes.Add(new SinkNode
        {
            id = "dw_time3",
            branch = SinkType.Dishwasher,
            tier = 4,
            displayName = "Turbo Dishwasher",
            description = "Decrease rinse cycle by an additional minute.",
            loreDescription = "",
            cost = 5000f,
            requires = new List<string> { "dw_time2" }
        });
    }
}
