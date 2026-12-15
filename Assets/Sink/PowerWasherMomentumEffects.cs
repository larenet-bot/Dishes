using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Canvas-space sprite particle emitters for the Turbo Jet streak. Uses pooled
/// non-interactive Images instead of world-space ParticleSystem renderers so the
/// effects follow the meter's layout, scale and Canvas sorting without materials.
/// The controller owns all gameplay state; this component only draws particles.
/// </summary>
[DisallowMultipleComponent]
public class PowerWasherMomentumEffects : MonoBehaviour
{
    public enum PreviewEffect { FollowGameplay, Steam, Fire }

    [Serializable]
    public class ParticleStyle
    {
        [Min(0f)] public float emissionPerSecond = 30f;
        [Tooltip("Minimum and maximum lifetime in seconds.")]
        public Vector2 lifetime = new Vector2(0.8f, 1.4f);
        [Tooltip("Minimum and maximum starting sprite size in meter-local UI units.")]
        public Vector2 startSize = new Vector2(18f, 30f);
        [Tooltip("Minimum and maximum upward speed in meter-local UI units per second.")]
        public Vector2 riseSpeed = new Vector2(25f, 40f);
        [Min(0f)] public float horizontalDrift = 10f;
        [Min(0f)] public float wobbleSpeed = 5f;
        [Min(0f)] public float wobbleStrength = 10f;
        [Range(0f, 180f)] public float randomStartRotation = 30f;
        [Min(0f)] public float rotationSpeed = 15f;
        [Min(0f)] public float endSizeMultiplier = 1.8f;
        public Color startColor = new Color(1f, 1f, 1f, 0f);
        public Color middleColor = new Color(0.95f, 0.97f, 1f, 0.34f);
        public Color endColor = new Color(0.88f, 0.9f, 0.93f, 0f);
        [Range(0.05f, 0.95f)] public float colorMidpoint = 0.2f;
    }

    [Header("Artwork (white sprites, transparent background)")]
    public Sprite[] steamSprites;
    public Sprite[] flameSprites;
    public Sprite[] emberSprites;

    [Header("Placement")]
    [Tooltip("Emission point relative to the top of the meter; negative is inside the bar.")]
    public float emissionOffsetY = -4f;
    [Min(0f)] public float sidePadding = 6f;
    [Range(16, 300)] public int maximumParticles = 180;

    [Header("Steam - two successful checks")]
    public ParticleStyle steam = new ParticleStyle();

    [Header("Fire - three successful checks")]
    public ParticleStyle flame = new ParticleStyle
    {
        emissionPerSecond = 110f,
        lifetime = new Vector2(0.30f, 0.60f),
        startSize = new Vector2(24f, 44f),
        riseSpeed = new Vector2(30f, 65f),
        horizontalDrift = 14f,
        wobbleSpeed = 12f,
        wobbleStrength = 8f,
        randomStartRotation = 12f,
        rotationSpeed = 18f,
        endSizeMultiplier = 0.28f,
        startColor = new Color(1f, 0.88f, 0.45f, 1f),
        middleColor = new Color(1f, 0.48f, 0.10f, 1f),
        endColor = new Color(0.91f, 0.14f, 0.06f, 0f),
        colorMidpoint = 0.45f
    };

    [Header("Embers - emitted with fire")]
    public ParticleStyle ember = new ParticleStyle
    {
        emissionPerSecond = 10f,
        lifetime = new Vector2(0.45f, 0.85f),
        startSize = new Vector2(5f, 10f),
        riseSpeed = new Vector2(55f, 90f),
        horizontalDrift = 24f,
        wobbleSpeed = 8f,
        wobbleStrength = 10f,
        randomStartRotation = 25f,
        rotationSpeed = 35f,
        endSizeMultiplier = 0.45f,
        startColor = new Color(1f, 0.95f, 0.64f, 1f),
        middleColor = new Color(1f, 0.65f, 0.20f, 0.9f),
        endColor = new Color(1f, 0.32f, 0.10f, 0f),
        colorMidpoint = 0.45f
    };

    [Header("Visual test (Play mode only)")]
    [Tooltip("Preview steam or fire while the momentum meter is visible. Does not grant a boost or change skill checks.")]
    public PreviewEffect preview = PreviewEffect.FollowGameplay;

    private class Particle
    {
        public Image image;
        public ParticleStyle style;
        public float age, life, size, x, y, vx, vy, rotation, angularVelocity, phase;
    }

    // A local RNG keeps cosmetic randomness separate from gameplay rewards.
    private readonly System.Random random = new System.Random();
    private readonly List<Particle> active = new List<Particle>();
    private readonly Stack<Particle> available = new Stack<Particle>();
    private RectTransform meter;
    private RectTransform particleRoot;
    private int requestedLevel, visibleLevel, createdCount;
    private float steamCarry, flameCarry, emberCarry;

    public void SetStreakLevel(int level, Image meterFill)
    {
        RectTransform nextMeter = meterFill != null ? meterFill.rectTransform : null;
        if (meter != nextMeter)
        {
            ReleaseRoot();
            meter = nextMeter;
        }
        requestedLevel = Mathf.Clamp(level, 0, 3);
        if (preview == PreviewEffect.FollowGameplay && requestedLevel < 2)
            ClearParticles();
    }

    private void Update()
    {
        if (meter == null || !meter.gameObject.activeInHierarchy)
        {
            ClearParticles();
            return;
        }

        int level = preview == PreviewEffect.Steam ? 2 :
            preview == PreviewEffect.Fire ? 3 : requestedLevel;
        if (level < 2)
        {
            ClearParticles();
            return;
        }
        if (visibleLevel != level)
        {
            ClearParticles();
            visibleLevel = level;
        }
        if (!EnsureRoot() || meter.rect.width <= 0f)
            return;

        float dt = Mathf.Min(Time.deltaTime, 0.1f);
        if (dt <= 0f) return;
        for (int i = active.Count - 1; i >= 0; i--)
        {
            Particle p = active[i];
            p.age += dt;
            if (p.age >= p.life)
            {
                RecycleAt(i);
                continue;
            }
            p.x += (p.vx + Mathf.Sin(p.phase + p.age * p.style.wobbleSpeed) * p.style.wobbleStrength) * dt;
            p.y += p.vy * dt;
            p.rotation += p.angularVelocity * dt;
            Draw(p);
        }
        if (level == 2)
            Emit(steam, steamSprites, ref steamCarry, dt);
        else
        {
            Emit(flame, flameSprites, ref flameCarry, dt);
            Emit(ember, emberSprites, ref emberCarry, dt);
        }
    }

    private bool EnsureRoot()
    {
        if (particleRoot != null) return true;
        if (meter == null) return false;
        // The hierarchy may have been rebuilt externally while this component survived.
        if (createdCount > 0) ReleaseRoot();
        // The root matches the fill's rect; its children are positioned relative to
        // the top centre, so changing the meter width automatically changes emission.
        GameObject go = new GameObject("Turbo Jet Sprite Particles (Runtime)", typeof(RectTransform), typeof(LayoutElement));
        particleRoot = (RectTransform)go.transform;
        particleRoot.SetParent(meter, false);
        particleRoot.anchorMin = Vector2.zero;
        particleRoot.anchorMax = Vector2.one;
        particleRoot.offsetMin = Vector2.zero;
        particleRoot.offsetMax = Vector2.zero;
        particleRoot.localScale = Vector3.one;
        go.GetComponent<LayoutElement>().ignoreLayout = true;
        return true;
    }

    private void Emit(ParticleStyle style, Sprite[] sprites, ref float carry, float dt)
    {
        if (style == null || sprites == null || sprites.Length == 0 || style.emissionPerSecond <= 0f)
        {
            carry = 0f;
            return;
        }
        carry += Mathf.Min(style.emissionPerSecond, 1000f) * dt;
        int count = Mathf.FloorToInt(carry);
        carry -= count;
        int cap = Mathf.Clamp(maximumParticles, 16, 300);
        for (int i = 0; i < count && active.Count < cap; i++)
        {
            Sprite sprite = PickSprite(sprites);
            if (sprite == null) return;
            Particle p = TakeParticle(cap);
            if (p == null) break;
            p.style = style;
            p.age = 0f;
            p.life = Mathf.Max(0.05f, Between(style.lifetime));
            p.size = Mathf.Max(1f, Between(style.startSize));
            float half = Mathf.Max(0f, meter.rect.width * 0.5f - Mathf.Max(0f, sidePadding));
            p.x = Range(-half, half);
            p.y = emissionOffsetY;
            p.vx = Range(-style.horizontalDrift, style.horizontalDrift);
            p.vy = Mathf.Max(0f, Between(style.riseSpeed));
            p.rotation = Range(-style.randomStartRotation, style.randomStartRotation);
            p.angularVelocity = Range(-style.rotationSpeed, style.rotationSpeed);
            p.phase = Range(0f, Mathf.PI * 2f);
            p.image.sprite = sprite;
            Draw(p);
            p.image.gameObject.SetActive(true);
            active.Add(p);
        }
    }

    private Particle TakeParticle(int cap)
    {
        if (available.Count > 0) return available.Pop();
        if (createdCount >= cap) return null;
        GameObject go = new GameObject("Particle", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.SetActive(false);
        RectTransform rect = (RectTransform)go.transform;
        rect.SetParent(particleRoot, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        Image image = go.GetComponent<Image>();
        image.raycastTarget = false;
        image.preserveAspect = true;
        createdCount++;
        return new Particle { image = image };
    }

    private static void Draw(Particle p)
    {
        float t = Mathf.Clamp01(p.age / p.life);
        float size = p.size * Mathf.Lerp(1f, Mathf.Max(0f, p.style.endSizeMultiplier), t);
        float mid = Mathf.Clamp(p.style.colorMidpoint, 0.05f, 0.95f);
        Color color = t < mid
            ? Color.Lerp(p.style.startColor, p.style.middleColor, t / mid)
            : Color.Lerp(p.style.middleColor, p.style.endColor, (t - mid) / (1f - mid));
        RectTransform rect = p.image.rectTransform;
        rect.anchoredPosition = new Vector2(p.x, p.y);
        rect.sizeDelta = new Vector2(size, size);
        rect.localRotation = Quaternion.Euler(0f, 0f, p.rotation);
        p.image.color = color;
    }

    private Sprite PickSprite(Sprite[] sprites)
    {
        int start = random.Next(sprites.Length);
        for (int i = 0; i < sprites.Length; i++)
        {
            Sprite sprite = sprites[(start + i) % sprites.Length];
            if (sprite != null) return sprite;
        }
        return null;
    }

    private float Range(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());
    private float Between(Vector2 bounds) => Range(Mathf.Min(bounds.x, bounds.y), Mathf.Max(bounds.x, bounds.y));

    private void RecycleAt(int index)
    {
        Particle p = active[index];
        int last = active.Count - 1;
        active[index] = active[last];
        active.RemoveAt(last);
        if (p.image != null)
        {
            p.image.gameObject.SetActive(false);
            available.Push(p);
        }
    }

    private void ClearParticles()
    {
        for (int i = active.Count - 1; i >= 0; i--)
            RecycleAt(i);
        visibleLevel = 0;
        steamCarry = flameCarry = emberCarry = 0f;
    }

    private void ReleaseRoot()
    {
        ClearParticles();
        if (particleRoot != null)
        {
            particleRoot.gameObject.SetActive(false);
            Destroy(particleRoot.gameObject);
        }
        particleRoot = null;
        available.Clear();
        createdCount = 0;
    }

    private void OnDisable() => ClearParticles();
    private void OnDestroy() => ReleaseRoot();
}
