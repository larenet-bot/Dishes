using UnityEngine;
using UnityEngine.Audio;

[DefaultExecutionOrder(-100)]
public class AudioSettingsPersist : MonoBehaviour
{
    public static AudioSettingsPersist instance;

    public AudioMixer audioMixer;

    private void Awake()
    {
        // Ensure only one instance exists across all scenes
        if (instance == null)
        {
            instance = this;
            DontDestroyOnLoad(gameObject);
        }
        else
        {
            Destroy(gameObject);
            return;
        }
    }

    private void Start()
    {
        // Unity initializes the mixer after Awake. Apply saved gains before normal playback.
        if (instance == this)
            ApplyAudioSettings();
    }

    // If Play starts directly in a kitchen, the main-menu singleton may not exist.
    // This callback only discovers the mixer and creates the component; Start applies it.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureStartupInstance()
    {
        if (instance != null)
            return;

        AudioMixer mixer = null;
        var manager = FindAnyObjectByType<AudioManager>();
        if (manager != null)
        {
            if (manager.musicGroup != null)
                mixer = manager.musicGroup.audioMixer;
            else if (manager.sfxGroup != null)
                mixer = manager.sfxGroup.audioMixer;
        }

        // The options panel may be inactive when a kitchen is loaded.
        if (mixer == null)
        {
            var settings = FindAnyObjectByType<SettingsMenu>(FindObjectsInactive.Include);
            if (settings != null)
                mixer = settings.audioMixer;
        }

        if (mixer == null)
            return;

        var root = new GameObject(nameof(AudioSettingsPersist));
        var persistence = root.AddComponent<AudioSettingsPersist>();
        persistence.audioMixer = mixer;
    }

    private void OnDestroy()
    {
        if (instance == this)
            instance = null;
    }

    private void ApplyAudioSettings()
    {
        if (audioMixer == null)
        {
            Debug.LogError("[AudioSettingsPersist] Audio mixer is not assigned!");
            return;
        }

        float master = PlayerPrefs.GetFloat("Master", 0.5f);
        float music = PlayerPrefs.GetFloat("Music", 0.5f);
        float sfx = PlayerPrefs.GetFloat("SFX", 0.5f);

        SetVolume("Master", master);
        SetVolume("Music", music);
        SetVolume("SFX", sfx);

        Debug.Log($"[AudioSettingsPersist] Audio settings applied - Master: {master}, Music: {music}, SFX: {sfx}");
    }

    private void SetVolume(string paramName, float value)
    {
        if (audioMixer == null) return;

        float dbValue = value <= 0.0001f ? -80f : Mathf.Log10(value) * 20;
        audioMixer.SetFloat(paramName, dbValue);
    }

    public void UpdateAndSaveVolume(string paramName, float value)
    {
        SetVolume(paramName, value);
        PlayerPrefs.SetFloat(paramName, value);
        PlayerPrefs.Save();
    }
}