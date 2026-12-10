using UnityEngine;
using UnityEngine.SceneManagement;

public class InGameSettingsButton : MonoBehaviour
{
    [SerializeField] private GameObject settingsMenu;
    [SerializeField] private string menuSceneName = "MainMenu";

    [Header("Guided Intro")]
    [SerializeField] private GuidedIntroManager guidedIntroManager;

    public void ToggleSettings()
    {
        bool isOpen = !settingsMenu.activeSelf;
        settingsMenu.SetActive(isOpen);

        // Tell the guided intro when the settings menu is opened.
        if (isOpen && guidedIntroManager != null)
        {
            guidedIntroManager.ReportSettingsOpened();
        }
    }

    public void CloseSettings()
    {
        settingsMenu.SetActive(false);
    }

    public void GoToMenu()
    {
        // Ensure time is running and settings UI closed
        CloseSettings();

        if (string.IsNullOrEmpty(menuSceneName))
        {
            Debug.LogWarning("Menu scene name is empty. Set `menuSceneName` in the inspector.");
            return;
        }

        SceneTransitionManager.LoadScene(menuSceneName);
    }
}