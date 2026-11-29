
using UnityEngine;

public class Rythmstart : MonoBehaviour
{
    public NoteSpawner spawner;

    private bool hasStarted = false;

    private void OnEnable()
    {
        // Allow Space to start a new playthrough.
        hasStarted = false;
    }

    void Update()
    {
        if (!hasStarted && Input.GetKeyDown(KeyCode.Space))
        {
            hasStarted = true;

            if (spawner != null)
            {
                spawner.StartSpawning();
                Debug.Log("[Rythmstart] Spawning started!");
            }
            else
            {
                Debug.LogWarning("[Rythmstart] No spawner assigned!");
                hasStarted = false;
            }
        }
    }

    public void ResetStartState()
    {
        hasStarted = false;
        Debug.Log("[Rythmstart] Start state reset.");
    }
}
