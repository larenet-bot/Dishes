using System.Collections;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class SceneTransitionManager : MonoBehaviour
{
    // Adjust these independently to control the fade out and fade in speeds.
    private const float FadeOutDuration = 0.5f;
    private const float FadeInDuration = 1.25f;
    private static SceneTransitionManager instance;
    private Image fadeImage;
    private bool isTransitioning;
    private bool hasLoadedFirstScene;

    // Create the transition overlay before the first scene starts loading.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Initialize()
    {
        if (instance != null)
            return;

        GameObject transitionObject = new GameObject("SceneTransitionManager");
        instance = transitionObject.AddComponent<SceneTransitionManager>();
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        DontDestroyOnLoad(gameObject);
        CreateFadeCanvas();
        // The first scene fades in here, later scene loads fade in after loading completes.
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;

        if (instance == this)
            instance = null;
    }

    public static void LoadScene(string sceneName)
    {
        if (string.IsNullOrWhiteSpace(sceneName))
        {
            Debug.LogError("SceneTransitionManager.LoadScene: scene name is empty.");
            return;
        }

        if (!Application.CanStreamedLevelBeLoaded(sceneName))
        {
            Debug.LogError($"SceneTransitionManager: Scene '{sceneName}' is not available in Build Settings.");
            return;
        }

        if (instance == null)
            Initialize();

        if (instance != null && !instance.isTransitioning)
            instance.StartCoroutine(instance.LoadSceneWithFade(sceneName));
    }

    private void CreateFadeCanvas()
    {
        // Keep a full screen black image above scene UI while the transition runs.
        GameObject canvasObject = new GameObject("SceneFadeCanvas");
        canvasObject.transform.SetParent(transform, false);

        Canvas canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.overrideSorting = true;
        canvas.sortingOrder = 32767;
        canvasObject.AddComponent<GraphicRaycaster>();

        GameObject imageObject = new GameObject("FadeImage");
        imageObject.transform.SetParent(canvasObject.transform, false);

        RectTransform rectTransform = imageObject.AddComponent<RectTransform>();
        rectTransform.anchorMin = Vector2.zero;
        rectTransform.anchorMax = Vector2.one;
        rectTransform.offsetMin = Vector2.zero;
        rectTransform.offsetMax = Vector2.zero;

        fadeImage = imageObject.AddComponent<Image>();
        fadeImage.color = Color.black;
        fadeImage.raycastTarget = true;
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (hasLoadedFirstScene || isTransitioning)
            return;

        hasLoadedFirstScene = true;
        StartCoroutine(FadeIn());
    }

    private IEnumerator LoadSceneWithFade(string sceneName)
    {
        isTransitioning = true;
        yield return FadeTo(1f, FadeOutDuration);

        // Load only after the outgoing scene is fully covered by black
        AsyncOperation loadOperation = SceneManager.LoadSceneAsync(sceneName);
        if (loadOperation == null)
        {
            Debug.LogError($"SceneTransitionManager: Could not load scene '{sceneName}'.");
            yield return FadeTo(0f, FadeInDuration);
            isTransitioning = false;
            yield break;
        }

        while (!loadOperation.isDone)
            yield return null;

        yield return FadeTo(0f, FadeInDuration);
        isTransitioning = false;
    }

    private IEnumerator FadeIn()
    {
        yield return FadeTo(0f, FadeInDuration);
    }

    private IEnumerator FadeTo(float targetAlpha, float duration)
    {
        if (fadeImage == null)
            yield break;

        fadeImage.raycastTarget = true;
        float startAlpha = fadeImage.color.a;
        float elapsed = 0f;

        // Use unscaled time so fades also work while gameplay is paused.
        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            SetAlpha(Mathf.Lerp(startAlpha, targetAlpha, elapsed / duration));
            yield return null;
        }

        SetAlpha(targetAlpha);
        fadeImage.raycastTarget = targetAlpha > 0f;
    }

    private void SetAlpha(float alpha)
    {
        Color color = fadeImage.color;
        color.a = alpha;
        fadeImage.color = color;
    }
}
