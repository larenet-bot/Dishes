using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

public class NoteSpawner : MonoBehaviour
{
    public GameObject notePrefab;
    public Transform[] laneSpawnPoints;

    [Header("Per-lane visuals")]
    [Tooltip("Optional: one sprite per lane used to override the spawned note's SpriteRenderer or UI Image.")]
    public Sprite[] laneSprites;

    [Tooltip("Optional: one sprite per lane used while the note is inside the hit area (hittable).")]
    public Sprite[] laneHitSprites;

    [Header("Note scale")]
    [Tooltip("Uniform scale applied to spawned note sprites (x and y).")]
    public float noteScale = 0.15f;

    [Header("Random rotation")]
    [Tooltip("Enable random rotation on spawn.")]
    public bool enableRandomRotation = true;
    [Tooltip("Chance (0..1) that a spawned note will get a random rotation.")]
    [Range(0f, 1f)]
    public float rotationChance = 0.5f;
    [Tooltip("Minimum rotation angle (degrees).")]
    public float minRotationDegrees = -30f;
    [Tooltip("Maximum rotation angle (degrees).")]
    public float maxRotationDegrees = 30f;

    public AudioSource musicSource;    // assign your rhythm track AudioSource
    public HitWindow hitWindow;        // assign in inspector

    public TextAsset chartFile;
    public float spawnYOffset = 0f;

    [Tooltip("Seconds that a note will be spawned before its target hit time.")]
    public float spawnLeadTime = 2f;

    [Tooltip("Seconds from now to schedule the audio start (DSP). Small positive value recommended: 0.05-0.2")]
    public float scheduleStartDelay = 0.1f;

    [Header("Timing tuning")]
    [Tooltip("Tweak this if your visuals/audio are consistently offset. Positive moves judgement later (use ~0.4s if logs show -0.4s).")]
    public float timingOffset = 0f;

    [Header("Spawn -> Hitline mapping")]
    [Tooltip("Transform of the hitline (HitBox). Used to compute the correct scroll speed so notes arrive on-beat.")]
    public Transform hitLineTransform;

    [Header("Countdown")]
    public TextMeshProUGUI countdownText;
    public float countdownTime = 3f;

    // public global DSP start time (used by LaneKey for judgement)
    public static double globalSongStartDspTime = -1.0;

    // global timing offset applied to judgement (seconds)
    public static float globalTimingOffset = 0f;

    private float songStartTime;

    // Exposed: fired when the parsed chart completes (after last note hit/miss buffer).
    public static event Action OnChartCompleted;

    // Exposed: count of notes parsed from the last loaded chart (helps ranking)
    public static int LastChartNoteCount { get; private set; } = 0;

    // Do NOT spawn notes automatically — wait for SPACE press
    void Start()
    {
        // intentionally empty
    }

    // Called by Rythmstart.cs when SPACE is pressed
    public void StartSpawning()
    {
        // basic validation to avoid silent failures
        if (notePrefab == null)
        {
            Debug.LogWarning("[NoteSpawner] notePrefab not assigned. No notes will be spawned.");
            return;
        }
        if (laneSpawnPoints == null || laneSpawnPoints.Length == 0)
        {
            Debug.LogWarning("[NoteSpawner] laneSpawnPoints not configured or empty.");
            return;
        }
        if (chartFile == null || string.IsNullOrWhiteSpace(chartFile.text))
        {
            Debug.LogWarning("[NoteSpawner] chartFile missing or empty.");
            return;
        }

        // If a hitLine wasn't assigned try to auto-locate so we can compute speeds later.
        if (hitLineTransform == null)
        {
            var hb = GameObject.FindWithTag("HitBox");
            if (hb != null)
            {
                hitLineTransform = hb.transform;
                Debug.Log("[NoteSpawner] Auto-located HitBox transform for hitLineTransform.");
            }
            else
            {
                Debug.LogWarning("[NoteSpawner] hitLineTransform not assigned and no GameObject with tag 'HitBox' found. Notes may not reach a hitline correctly.");
            }
        }

        // If countdownTime is positive, run the countdown coroutine which handles scheduling.
        // Otherwise schedule immediately (legacy behavior).
        if (countdownTime > 0f)
        {
            StartCoroutine(StartSongWithCountdown());
        }
        else
        {
            // schedule audio using DSP for accurate timing
            double dspStart = AudioSettings.dspTime + Math.Max(0.0, scheduleStartDelay);
            if (musicSource != null)
            {
                // Stop any previous playback then schedule
                musicSource.Stop();
                musicSource.PlayScheduled(dspStart);
            }

            // expose global DSP start time for judgement code
            globalSongStartDspTime = dspStart;

            // set global timing offset from inspector value
            globalTimingOffset = timingOffset;

            // still store Time.time-based start for any fallback diagnostics
            songStartTime = Time.time;

            StartCoroutine(SpawnNotesFromChartCoroutine());

            Debug.Log($"[NoteSpawner] Audio scheduled at DSP {dspStart:0.000}. spawnLeadTime={spawnLeadTime:0.00}s timingOffset={timingOffset:0.000}s");
        }
    }

    public void StopAndClear()
    {
        StopAllCoroutines();

        if (musicSource != null)
            musicSource.Stop();

        if (countdownText != null)
            countdownText.text = "";

        Note[] spawnedNotes = GetComponentsInChildren<Note>(true);
        foreach (Note note in spawnedNotes)
        {
            if (note == null)
                continue;

            note.wasHit = true;
            Destroy(note.gameObject);
        }

        NoteRegistry.ClearAll();
        globalSongStartDspTime = -1.0;
        LastChartNoteCount = 0;
    }

    private IEnumerator StartSongWithCountdown()
    {
        // validation (moved from StartSpawning)
        if (notePrefab == null)
        {
            Debug.LogWarning("[NoteSpawner] notePrefab not assigned. No notes will be spawned.");
            yield break;
        }

        if (laneSpawnPoints == null || laneSpawnPoints.Length == 0)
        {
            Debug.LogWarning("[NoteSpawner] laneSpawnPoints not configured or empty.");
            yield break;
        }

        if (chartFile == null || string.IsNullOrWhiteSpace(chartFile.text))
        {
            Debug.LogWarning("[NoteSpawner] chartFile missing or empty.");
            yield break;
        }

        // Try to auto-locate hitline if not assigned
        if (hitLineTransform == null)
        {
            var hb = GameObject.FindWithTag("HitBox");
            if (hb != null)
            {
                hitLineTransform = hb.transform;
                Debug.Log("[NoteSpawner] Auto-located HitBox transform for hitLineTransform.");
            }
            else
            {
                Debug.LogWarning("[NoteSpawner] hitLineTransform not assigned and no GameObject with tag 'HitBox' found.");
            }
        }

        // --------------------
        // COUNTDOWN
        // --------------------

        float timer = countdownTime;

        while (timer > 0)
        {
            if (countdownText != null)
                countdownText.text = Mathf.Ceil(timer).ToString();

            yield return new WaitForSeconds(1f);
            timer--;
        }

        if (countdownText != null)
            countdownText.text = "GO!";

        yield return new WaitForSeconds(0.5f);

        if (countdownText != null)
            countdownText.text = "";

        // --------------------
        // SCHEDULE SONG
        // --------------------

        double dspStart = AudioSettings.dspTime + Math.Max(0.0, scheduleStartDelay);

        if (musicSource != null)
        {
            musicSource.Stop();
            musicSource.PlayScheduled(dspStart);
        }

        globalSongStartDspTime = dspStart;
        globalTimingOffset = timingOffset;

        songStartTime = Time.time;

        StartCoroutine(SpawnNotesFromChartCoroutine());

        Debug.Log($"[NoteSpawner] Countdown finished. Song scheduled at DSP {dspStart:0.000}. spawnLeadTime={spawnLeadTime:0.00}s timingOffset={timingOffset:0.000}s");
    }

    private class NoteDef
    {
        public float timeMs;
        public float targetTime; // seconds
        public int lane;
    }

    private IEnumerator SpawnNotesFromChartCoroutine()
    {
        var noteDefs = new List<NoteDef>();
        LastChartNoteCount = 0;

        // split lines robustly (handle CRLF)
        string[] lines = chartFile.text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();

            // Skip header or empty lines
            if (string.IsNullOrEmpty(line) || line.StartsWith("["))
                continue;

            string[] parts = line.Split(':');

            // Must have exactly 5 values
            if (parts.Length != 5)
            {
                Debug.LogWarning("[NoteSpawner] Invalid line (expected 5 values): " + line);
                continue;
            }

            // Parse time (milliseconds in chart)
            if (!float.TryParse(parts[0], out float timeMs))
            {
                Debug.LogWarning("[NoteSpawner] Invalid TIME value: " + line);
                continue;
            }

            // Parse lane and auto-wrap
            if (!int.TryParse(parts[1], out int lane))
            {
                Debug.LogWarning("[NoteSpawner] Invalid LANE value: " + line);
                continue;
            }

            // AUTO-WRAP lane to valid range
            if (laneSpawnPoints != null && laneSpawnPoints.Length > 0)
            {
                lane = lane % laneSpawnPoints.Length;
                if (lane < 0) lane += laneSpawnPoints.Length;
            }
            else
            {
                Debug.LogWarning("[NoteSpawner] laneSpawnPoints not configured, skipping note.");
                continue;
            }

            // store note def
            noteDefs.Add(new NoteDef
            {
                timeMs = timeMs,
                targetTime = timeMs / 1000f,
                lane = lane
            });
        }

        if (noteDefs.Count == 0)
        {
            Debug.LogWarning("[NoteSpawner] No valid notes were parsed from chart.");
            yield break;
        }

        LastChartNoteCount = noteDefs.Count;

        // sort by targetTime ascending
        noteDefs.Sort((a, b) => a.targetTime.CompareTo(b.targetTime));
        Debug.Log($"[NoteSpawner] Scheduled {noteDefs.Count} notes (lead {spawnLeadTime:0.00}s)");

        // iterate and spawn at appropriate DSP times relative to globalSongStartDspTime
        foreach (var nd in noteDefs)
        {
            // noteBeatTime = nd.targetTime (seconds relative to song start)
            // leadTime = spawnLeadTime (seconds)
            // spawnTime = noteBeatTime - leadTime  (seconds relative to song start)
            float spawnTime = nd.targetTime - spawnLeadTime;

            // desired DSP time to instantiate this note
            // subtract globalTimingOffset so when you tune timingOffset the visual spawn timing follows the judgement offset.
            double desiredSpawnDsp = globalSongStartDspTime + spawnTime;

            // If the desired spawn DSP time is already in the past, spawn immediately on next frame.
            if (AudioSettings.dspTime >= desiredSpawnDsp)
            {
                SpawnSingleNote(nd.timeMs, nd.lane);
                continue;
            }

            // otherwise wait until DSP reaches the desired spawn time (accurate)
            while (AudioSettings.dspTime < desiredSpawnDsp)
            {
                yield return null;
            }

            // spawn on the frame after the DSP wait completes
            SpawnSingleNote(nd.timeMs, nd.lane);
        }

        // All notes spawned. Schedule an end-of-chart monitor using last note's targetTime.
        float lastTargetTime = noteDefs[noteDefs.Count - 1].targetTime;
        StartCoroutine(EndOfChartCoroutine(lastTargetTime));
    }

    private IEnumerator EndOfChartCoroutine(float lastTargetTime)
    {
        // Wait until last note's hit window has elapsed.
        // Compute a safe DSP time after which no more hits/misses should occur.
        float badWindow = (hitWindow != null) ? hitWindow.badRange : 0.5f;
        float safetyBuffer = 0.25f; // small extra buffer
        double waitUntilDsp = globalSongStartDspTime + lastTargetTime + badWindow + safetyBuffer;

        while (AudioSettings.dspTime < waitUntilDsp)
            yield return null;

        // Stop audio if still playing
        if (musicSource != null)
        {
            try { musicSource.Stop(); } catch { }
        }

        // Small delay to let any final OnTriggerExit/OnHit logic finish
        yield return new WaitForSeconds(0.05f);

        // Fire the completion event for any UI/logic to consume
        OnChartCompleted?.Invoke();
    }

    private void SpawnSingleNote(float timeMs, int lane)
    {
        if (notePrefab == null)
        {
            Debug.LogWarning("[NoteSpawner] notePrefab null when trying to spawn a note.");
            return;
        }

        if (laneSpawnPoints == null || laneSpawnPoints.Length == 0)
        {
            Debug.LogWarning("[NoteSpawner] laneSpawnPoints not configured.");
            return;
        }

        int safeLane = Mathf.Clamp(lane, 0, laneSpawnPoints.Length - 1);
        Transform spawnPoint = laneSpawnPoints[safeLane];
        Vector3 spawnPosition = spawnPoint.position + new Vector3(0, spawnYOffset, 0);

        // Defensive check: ensure spawn is not at the same Y as the hit line.
        if (hitLineTransform != null)
        {
            float distance = spawnPosition.y - hitLineTransform.position.y;
            const float minDistance = 0.05f; // small safe minimum distance in world units

            if (Mathf.Abs(distance) < minDistance)
            {
                // nudge spawn position above the hit line so the note can scroll
                spawnPosition.y = hitLineTransform.position.y + minDistance;
                Debug.LogWarning($"[NoteSpawner] Spawn point {spawnPoint.name} is too close to HitLine. Nudging spawn Y by {minDistance:0.00} to avoid zero scrollSpeed.");
            }
        }

        // normalize z for common 2D camera setups so sprite is in front of camera
        if (Camera.main != null)
            spawnPosition.z = 0f;

        GameObject noteObj = Instantiate(notePrefab, spawnPosition, Quaternion.identity);

        // parent for scene tidiness (keeps world position)
        noteObj.transform.SetParent(this.transform, true);

        // Debug: log world position and viewport coordinates (helps identify off-screen spawns)
        if (Camera.main != null)
        {
            Vector3 vp = Camera.main.WorldToViewportPoint(spawnPosition);
            Debug.Log($"[NoteSpawner] Spawned note '{notePrefab.name}' at world {spawnPosition} viewport {vp} (lane {lane})");
        }
        else
        {
            Debug.Log($"[NoteSpawner] Spawned note '{notePrefab.name}' at world {spawnPosition} (no Camera.main)");
        }

        // Common visibility fixes for debugging:
        // - ensure scale isn't zero
        if (noteObj.transform.localScale == Vector3.zero)
            noteObj.transform.localScale = Vector3.one;

        // - find any SpriteRenderer (child or root) and force alpha = 1 and high sorting order for visibility
        var sr = noteObj.GetComponentInChildren<SpriteRenderer>();
        Image uiImage = null;
        if (sr == null)
            uiImage = noteObj.GetComponentInChildren<Image>();

        if (sr != null)
        {
            sr.enabled = true;
            Color c = sr.color;
            sr.color = new Color(c.r, c.g, c.b, 1f);
            try
            {
                sr.sortingLayerName = "Default";
                sr.sortingOrder = 1000;
            }
            catch { /* ignore if sorting layer not found */ }

            // Apply per-lane sprite if provided
            if (laneSprites != null && laneSprites.Length > 0)
            {
                int spriteIndex = Mathf.Clamp(safeLane, 0, laneSprites.Length - 1);
                Sprite laneSprite = laneSprites[spriteIndex];
                if (laneSprite != null)
                    sr.sprite = laneSprite;
            }

            // Apply random rotation (to the sprite transform) and fixed uniform scale
            ApplyRandomRotation(sr.transform, uiImage?.rectTransform);
            TryApplyFixedScale(sr);
        }
        else
        {
            // If prefab is a UI element it will have a RectTransform instead of a SpriteRenderer
            if (uiImage != null)
            {
                Debug.LogWarning("[NoteSpawner] Spawned prefab uses a RectTransform (UI). If you intended a world-space sprite, convert the prefab or use a World Space Canvas.");

                // Apply per-lane sprite if provided
                if (laneSprites != null && laneSprites.Length > 0)
                {
                    int spriteIndex = Mathf.Clamp(safeLane, 0, laneSprites.Length - 1);
                    Sprite laneSprite = laneSprites[spriteIndex];
                    if (laneSprite != null)
                        uiImage.sprite = laneSprite;
                }

                // Apply random rotation (to the RectTransform) and fixed uniform scale
                ApplyRandomRotation(null, uiImage.rectTransform);
                TryApplyFixedScale(uiImage);
            }
            else
            {
                Debug.LogWarning("[NoteSpawner] No SpriteRenderer or UI Image found on spawned note prefab. The prefab may not be visible.");
            }
        }

        Note n = noteObj.GetComponent<Note>();
        if (n != null)
        {
            n.lane = lane;
            float noteTime = timeMs / 1000f; // convert ms to seconds relative to song start
            n.musicSource = musicSource;
            n.hitWindow = hitWindow;
            n.targetTime = noteTime;

            // Provide the spawned note with the global DSP song start time so it can compute exact time-until-hit if desired.
            n.Initialize(noteTime, globalSongStartDspTime);

            // If Note exposes a noteSprite reference, set its sprite as well so Note's visual matches lane sprite
            if (n.noteSprite != null && laneSprites != null && laneSprites.Length > 0)
            {
                int spriteIndex = Mathf.Clamp(safeLane, 0, laneSprites.Length - 1);
                Sprite laneSprite = laneSprites[spriteIndex];
                if (laneSprite != null)
                    n.noteSprite.sprite = laneSprite;

                // Also apply fixed scale to the reference sprite (in case it's a different object)
                TryApplyFixedScale(n.noteSprite);
            }

            // Assign lane-specific hit sprite to the spawned Note so it swaps to the correct lane's hit graphic
            if (laneHitSprites != null && laneHitSprites.Length > 0)
            {
                int hitIndex = Mathf.Clamp(safeLane, 0, laneHitSprites.Length - 1);
                Sprite laneHitSprite = laneHitSprites[hitIndex];
                if (laneHitSprite != null)
                    n.hitSprite = laneHitSprite;
            }
        }

        // ensure movement starts and adjust speed so the note reaches hitline exactly after spawnLeadTime
        var scroller = noteObj.GetComponent<BeatScroller>();
        if (scroller != null)
        {
            if (hitLineTransform != null && spawnLeadTime > 0f)
            {
                float distance = spawnPosition.y - hitLineTransform.position.y;
                float requiredSpeed = distance / spawnLeadTime;

                scroller.scrollSpeed = requiredSpeed;

                scroller.Initialize(
                    timeMs / 1000f,
                    globalSongStartDspTime,
                    hitLineTransform
                );
            }
        }
    }

    /// <summary>
    /// Apply a fixed uniform scale to a SpriteRenderer (x and y = noteScale).
    /// </summary>
    private void TryApplyFixedScale(SpriteRenderer sr)
    {
        if (sr == null) return;
        sr.transform.localScale = new Vector3(noteScale, noteScale, 1f);
    }

    /// <summary>
    /// Apply a fixed uniform scale to a UI Image's RectTransform (x and y = noteScale).
    /// </summary>
    private void TryApplyFixedScale(Image uiImage)
    {
        if (uiImage == null) return;
        var rt = uiImage.GetComponent<RectTransform>();
        if (rt == null) return;
        rt.localScale = new Vector3(noteScale, noteScale, 1f);
    }

    /// <summary>
    /// Apply a fixed uniform scale to a Sprite (Note.noteSprite).
    /// </summary>
    private void TryApplyFixedScale(Note noteSpriteHolder)
    {
        if (noteSpriteHolder == null) return;
        if (noteSpriteHolder.noteSprite == null) return;
        noteSpriteHolder.noteSprite.transform.localScale = new Vector3(noteScale, noteScale, 1f);
    }

    /// <summary>
    /// Applies a random Z rotation to either a sprite transform or a RectTransform (UI).
    /// If both provided, spriteTransform is used.
    /// </summary>
    private void ApplyRandomRotation(Transform spriteTransform, RectTransform uiRect)
    {
        if (!enableRandomRotation)
            return;

        if (UnityEngine.Random.value > rotationChance)
            return;

        float angle = UnityEngine.Random.Range(minRotationDegrees, maxRotationDegrees);

        if (spriteTransform != null)
        {
            spriteTransform.localRotation = Quaternion.Euler(0f, 0f, angle);
            return;
        }

        if (uiRect != null)
        {
            uiRect.localEulerAngles = new Vector3(0f, 0f, angle);
            return;
        }

        // If no specific child found, rotate the spawner-created GameObject's root (best-effort)
        // (Note: we don't have the root here - caller handled child transforms; kept for completeness)
    }
}
