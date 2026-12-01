using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Retracts a HUD clipboard below the screen until the pointer enters it.
/// The authored RectTransform position is always the fully raised position.
/// Attach to the same object as the existing UI Button and raycastable Image.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(RectTransform))]
public sealed class ClipboardHoverSlide : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    [Header("Slide Settings")]
    [SerializeField, Min(0f)]
    [Tooltip("Distance below the authored position when not hovered, in RectTransform units.")]
    private float retractDistance = 265f;

    [SerializeField, Min(0f)]
    [Tooltip("Seconds to travel from fully retracted to fully raised.")]
    private float raiseDuration = 0.18f;

    [SerializeField, Min(0f)]
    [Tooltip("Seconds to travel from fully raised to fully retracted.")]
    private float retractDuration = 0.22f;

    private RectTransform rectTransform;
    private Vector2 raisedPosition;
    private float reveal;
    private bool hovered;

    private void Awake()
    {
        rectTransform = GetComponent<RectTransform>();
        raisedPosition = rectTransform.anchoredPosition;
    }

    private void OnEnable()
    {
        hovered = false;
        reveal = 0f;
        ApplyPosition();
    }

    private void OnDisable()
    {
        hovered = false;
        reveal = 0f;

        // Restore the authored position if the component itself is disabled.
        // When EmployeeManager re-enables the button, OnEnable retracts it again.
        if (rectTransform != null)
            rectTransform.anchoredPosition = raisedPosition;
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (!isActiveAndEnabled)
            return;

        hovered = true;
        if (raiseDuration <= 0f)
        {
            reveal = 1f;
            ApplyPosition();
        }
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (!isActiveAndEnabled)
            return;

        hovered = false;
        if (retractDuration <= 0f)
        {
            reveal = 0f;
            ApplyPosition();
        }
    }

    private void Update()
    {
        float target = hovered ? 1f : 0f;
        if (reveal == target)
            return;

        float duration = hovered ? raiseDuration : retractDuration;
        reveal = duration <= 0f
            ? target
            : Mathf.MoveTowards(reveal, target, Time.unscaledDeltaTime / duration);

        ApplyPosition();
    }

    private void ApplyPosition()
    {
        float easedReveal = Mathf.SmoothStep(0f, 1f, reveal);
        rectTransform.anchoredPosition = raisedPosition + Vector2.down *
            (Mathf.Max(0f, retractDistance) * (1f - easedReveal));
    }
}
