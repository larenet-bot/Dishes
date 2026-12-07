using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

public class MainMenu : MonoBehaviour
{
    [Header("Scene Names")]
    public string introSceneName = "OpenScene";
    public string mainGameSceneName = "Game";

    public void Start()
    {
        
    }

    public void PlayGame()
    {
        SceneManager.LoadScene(introSceneName);

        // Check if player has seen the intro before
        if (PlayerPrefs.GetInt("HasSeenIntro", 0) == 0)
        {
            // First time playing — go to the intro cutscene
            PlayerPrefs.SetInt("HasSeenIntro", 1);
            PlayerPrefs.Save();

            SceneManager.LoadScene(introSceneName);
        }
        else
        {
            // Skip straight to the main game
            SceneManager.LoadScene(mainGameSceneName);
        }
    }

    // Wire the title-screen development button to this method.
    public void DevSkipIntro()
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (pendingDevScene != null)
            return;

        if (!Application.CanStreamedLevelBeLoaded(mainGameSceneName))
        {
            Debug.LogError("[MainMenu] Dev skip could not load the main game scene.");
            return;
        }

        // Both flags must be set before the gameplay scene starts.
        PlayerPrefs.SetInt("HasSeenIntro", 1);
        PlayerPrefs.SetInt("GuidedIntroCompleted", 1);
        PlayerPrefs.Save();

        pendingDevScene = System.IO.Path.GetFileNameWithoutExtension(mainGameSceneName);
        SceneManager.sceneLoaded += OnDevSceneLoaded;
        SceneManager.LoadScene(mainGameSceneName);
#else
        Debug.LogWarning("[MainMenu] Dev skip is available only in the Editor or Development Builds.");
#endif
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private static string pendingDevScene;

    private static void OnDevSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        // This is a one-shot request, not a grant on every kitchen load.
        SceneManager.sceneLoaded -= OnDevSceneLoaded;
        string expectedScene = pendingDevScene;
        pendingDevScene = null;

        if (scene.name != expectedScene)
        {
            Debug.LogWarning("[MainMenu] Dev skip loaded an unexpected scene; mop grant cancelled.");
            return;
        }

        MopUpgradeShelf mop = Object.FindFirstObjectByType<MopUpgradeShelf>();
        if (mop == null)
        {
            Debug.LogError("[MainMenu] Dev skip could not find MopUpgradeShelf.");
            return;
        }

        // Run on a gameplay object, not the title menu that was destroyed on load.
        mop.StartCoroutine(GrantFirstMopAfterLoad(mop));
    }

    private static IEnumerator GrantFirstMopAfterLoad(MopUpgradeShelf mop)
    {
        // SaveManager restores the kitchen during sceneLoaded/Start. Wait until
        // those initialization calls finish so the grant cannot be overwritten.
        yield return null;

        if (mop == null)
            yield break;

        mop.GetSaveState(out int tier, out string selectedFilter,
            out List<string> purchasedFilters, out string staticColorHtml);

        // Only grant the first upgrade. Never downgrade an existing save.
        // This is a dev-only grant, not a paid purchase or earned income.
        if (tier < 1)
        {
            mop.ApplySaveState(1, selectedFilter, purchasedFilters, staticColorHtml);

            if (mop.GetSaveState() < 1)
            {
                Debug.LogError("[MainMenu] Dev skip could not grant mop tier 1.");
                yield break;
            }
        }

        if (SaveManager.Instance != null)
            SaveManager.Instance.Save();
        else
            Debug.LogWarning("[MainMenu] No SaveManager; dev mop grant was not saved to disk.");

        Debug.Log("[MainMenu] Dev intro skip complete; first mop upgrade is owned.");
    }
#endif

    public void QuitGame()
    {
        Debug.Log("QUIT!");
        Application.Quit();
    }
}
