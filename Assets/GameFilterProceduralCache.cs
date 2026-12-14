using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Renders the expensive animated lens fields to a small, reusable texture.
/// The existing overlay still owns presets, materials, ordering and persistence.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(GameFilterOverlay))]
[DefaultExecutionOrder(1000)]
public sealed class GameFilterProceduralCache : MonoBehaviour
{
    [Tooltip("Fraction of screen width and height used to render grease, heat and fog.")]
    [SerializeField, Range(0.25f, 1f)] private float renderScale = 0.5f;
    [Tooltip("Maximum procedural texture updates per second. Zero means every frame.")]
    [SerializeField, Range(0f, 120f)] private float updatesPerSecond = 30f;

    private const string ShaderName = "Hidden/IncrementalDishes/GameFilterProceduralLayer";
    private static readonly int Mode = Shader.PropertyToID("_Mode");
    private static readonly int ColorA = Shader.PropertyToID("_ColorA");
    private static readonly int ColorB = Shader.PropertyToID("_ColorB");
    private static readonly int Alpha = Shader.PropertyToID("_Alpha");
    private static readonly int Scale = Shader.PropertyToID("_Scale");
    private static readonly int Speed = Shader.PropertyToID("_Speed");
    private static readonly int Intensity = Shader.PropertyToID("_Intensity");
    private static readonly int Direction = Shader.PropertyToID("_Direction");
    private static readonly int CachedOverlay = Shader.PropertyToID("_CachedOverlay");
    private static readonly int UseCachedOverlay = Shader.PropertyToID("_UseCachedOverlay");
    private static readonly int BakeOverlay = Shader.PropertyToID("_BakeOverlay");
    private static readonly int SrcBlend = Shader.PropertyToID("_SrcBlend");
    private static readonly int DstBlend = Shader.PropertyToID("_DstBlend");

    private GameFilterOverlay owner;
    private RawImage lensImage;
    private Material displayMaterial;
    private Material bakeMaterial;
    private RenderTexture cache;
    private LensSettings lastSettings;
    private bool hasBaked;
    private bool failed;
    private double nextUpdateTime;

    // Existing scene instances need no new serialized references or scene changes.
    // Removing the handler first also supports Play Mode without domain reload.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void RegisterSceneHandler()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstallOnFirstScene()
    {
        InstallOnCurrentOverlay();
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        InstallOnCurrentOverlay();
    }

    private static void InstallOnCurrentOverlay()
    {
        GameFilterOverlay overlay = GameFilterOverlay.Instance;
        if (overlay != null && overlay.GetComponent<GameFilterProceduralCache>() == null)
            overlay.gameObject.AddComponent<GameFilterProceduralCache>();
    }

    private void OnEnable()
    {
        owner = GetComponent<GameFilterOverlay>();
        failed = false;
    }

    private void LateUpdate()
    {
        if (failed || owner == null || !owner.isActiveAndEnabled ||
            GameFilterOverlay.Instance != owner || !owner.IsFilterEnabled())
        {
            ReleaseCache();
            return;
        }

        // GameFilterOverlay builds its RawImage and sets all of the procedural
        // parameters before this LateUpdate. Only use the procedural material;
        // never touch its other layers or replace its assigned material.
        if (!IsProceduralImage(lensImage))
            lensImage = FindProceduralImage();

        if (lensImage == null || !lensImage.isActiveAndEnabled ||
            lensImage.canvas == null || !lensImage.canvas.isActiveAndEnabled)
        {
            ReleaseCache();
            return;
        }

        Material source = lensImage.material;
        LensSettings settings = new LensSettings(source);
        // Match shader modes, not preset names, so custom Inspector presets work.
        if (!(settings.mode > 0.5f && settings.mode < 3.5f) || settings.alpha <= 0f ||
            settings.intensity <= 0f || lensImage.color.a <= 0f)
        {
            ReleaseCache();
            return;
        }

        if (!SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGB32) ||
            !source.shader.isSupported)
        {
            ReleaseCache();
            return;
        }

        if (displayMaterial != source)
        {
            ReleaseCache();
            displayMaterial = source;
        }

        int width = Mathf.Clamp(Mathf.RoundToInt(Screen.width * Mathf.Clamp(renderScale, 0.25f, 1f)),
            1, SystemInfo.maxTextureSize);
        int height = Mathf.Clamp(Mathf.RoundToInt(Screen.height * Mathf.Clamp(renderScale, 0.25f, 1f)),
            1, SystemInfo.maxTextureSize);

        try
        {
            EnsureResources(source, width, height);
            double now = Time.unscaledTimeAsDouble;
            bool settingsChanged = !hasBaked || !settings.SameAs(lastSettings);
            if (settingsChanged || updatesPerSecond <= 0f || now >= nextUpdateTime)
            {
                Bake(source);
                lastSettings = settings;
                hasBaked = true;
                // Advance a regular deadline rather than accumulating frame-time
                // rounding errors. Never try to render missed updates in a burst.
                double interval = updatesPerSecond > 0f ? 1.0 / updatesPerSecond : 0.0;
                double deadline = nextUpdateTime + interval;
                nextUpdateTime = settingsChanged || deadline <= now ? now + interval : deadline;
            }

            // Do not switch the displayed material or its _MainTex. The owner
            // continues to set those normally, without invalidating this cache.
            if (source.GetTexture(CachedOverlay) != cache)
                source.SetTexture(CachedOverlay, cache);
            if (source.GetFloat(UseCachedOverlay) != 1f)
                source.SetFloat(UseCachedOverlay, 1f);
        }
        catch (Exception exception)
        {
            // A platform/driver failure must not leave a frozen or black filter.
            ReleaseCache();
            failed = true;
            Debug.LogWarning("Procedural filter cache unavailable; using direct rendering. " + exception.Message, this);
        }
    }

    private static bool IsProceduralImage(RawImage image)
    {
        if (image == null)
            return false;
        Material material = image.material;
        return material != null && material.shader != null && material.shader.name == ShaderName &&
            material.HasProperty(UseCachedOverlay) && material.HasProperty(BakeOverlay) &&
            material.HasProperty(CachedOverlay);
    }

    private RawImage FindProceduralImage()
    {
        Transform namedChild = transform.Find("Filter_ProceduralLens");
        if (namedChild != null)
        {
            RawImage image = namedChild.GetComponent<RawImage>();
            if (IsProceduralImage(image))
                return image;
        }

        // Covers a procedural RawImage assigned under a different child name.
        foreach (RawImage image in GetComponentsInChildren<RawImage>(true))
        {
            if (IsProceduralImage(image))
                return image;
        }
        return null;
    }

    private void EnsureResources(Material source, int width, int height)
    {
        if (cache != null && (cache.width != width || cache.height != height || !cache.IsCreated()))
        {
            DetachCache();
            DestroyRenderTexture();
        }

        if (cache == null)
        {
            // Linear storage avoids an extra gamma conversion in a shader that
            // already computes colors in the project's working color space.
            RenderTextureFormat format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32;
            cache = new RenderTexture(width, height, 0, format, RenderTextureReadWrite.Linear)
            {
                name = "GameFilterProceduralCache",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false,
                antiAliasing = 1
            };
            if (!cache.Create())
                throw new InvalidOperationException("Could not create the procedural RenderTexture.");
            hasBaked = false;
        }

        if (bakeMaterial == null)
        {
            bakeMaterial = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
            hasBaked = false;
        }
    }

    private void Bake(Material source)
    {
        bakeMaterial.CopyPropertiesFromMaterial(source);
        bakeMaterial.SetFloat(UseCachedOverlay, 0f);
        bakeMaterial.SetTexture(CachedOverlay, null);
        bakeMaterial.SetFloat(BakeOverlay, 1f);
        // Overwrite every RGBA pixel; do not alpha-blend into the cache.
        bakeMaterial.SetFloat(SrcBlend, (float)BlendMode.One);
        bakeMaterial.SetFloat(DstBlend, (float)BlendMode.Zero);

        RenderTexture previous = RenderTexture.active;
        bool previousSrgbWrite = GL.sRGBWrite;
        try
        {
            GL.sRGBWrite = false;
            Graphics.Blit(Texture2D.whiteTexture, cache, bakeMaterial, 0);
        }
        finally
        {
            RenderTexture.active = previous;
            GL.sRGBWrite = previousSrgbWrite;
        }
    }

    private void DetachCache()
    {
        if (displayMaterial != null && displayMaterial.HasProperty(UseCachedOverlay))
        {
            displayMaterial.SetFloat(UseCachedOverlay, 0f);
            displayMaterial.SetTexture(CachedOverlay, null);
        }
        hasBaked = false;
    }

    private void DestroyRenderTexture()
    {
        if (cache == null)
            return;
        cache.Release();
        Destroy(cache);
        cache = null;
    }

    private void ReleaseCache()
    {
        DetachCache();
        DestroyRenderTexture();
        if (bakeMaterial != null)
        {
            Destroy(bakeMaterial);
            bakeMaterial = null;
        }
        displayMaterial = null;
    }

    private void OnDisable() => ReleaseCache();
    private void OnDestroy() => ReleaseCache();

    private struct LensSettings
    {
        public readonly float mode, alpha, scale, speed, intensity;
        private readonly Color colorA, colorB;
        private readonly Vector4 direction;

        public LensSettings(Material material)
        {
            mode = material.GetFloat(Mode);
            alpha = material.GetFloat(Alpha);
            scale = material.GetFloat(Scale);
            speed = material.GetFloat(Speed);
            intensity = material.GetFloat(Intensity);
            colorA = material.GetColor(ColorA);
            colorB = material.GetColor(ColorB);
            direction = material.GetVector(Direction);
        }

        public bool SameAs(LensSettings other)
        {
            return mode == other.mode && alpha == other.alpha && scale == other.scale &&
                speed == other.speed && intensity == other.intensity && colorA.Equals(other.colorA) &&
                colorB.Equals(other.colorB) && direction.Equals(other.direction);
        }
    }
}
