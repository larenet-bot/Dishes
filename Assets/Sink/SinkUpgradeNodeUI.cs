using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Presentation only. SinkMenuUI selects the node and SinkManager validates purchases.
[DisallowMultipleComponent]
[RequireComponent(typeof(Button))]
public class SinkUpgradeNodeUI : MonoBehaviour
{
    public enum VisualState { Owned, Available, Unaffordable, Locked }

    [Header("Required Labels (three separate TMP objects)")]
    public TMP_Text nameText;
    public TMP_Text priceText;
    public TMP_Text statusText;

    [Header("Optional Visuals")]
    public Image background;
    public Image upgradeIcon;
    public Sprite fallbackIcon;
    public TMP_Text tierText;
    [Tooltip("A separate non-interactive outline image, visible in addition to any purchase state.")]
    public Image selectionOutline;
    [Tooltip("Optional child GameObject containing the selection border graphics. Takes precedence over Selection Outline Image.")]
    public GameObject selectionOutlineObject;
    [Tooltip("Optional separate image or border for technique upgrades.")]
    public Image techniqueFrame;

    [System.Serializable]
    public class StateStyle
    {
        public Color backgroundColor = Color.white;
        public Color iconColor = Color.white;
        public Color statusColor = Color.white;
        [Tooltip("Optional replacement background sprite. Empty retains the original prefab sprite.")]
        public Sprite backgroundSprite;
        public string statusLabel;

        public StateStyle(Color backgroundColor, Color iconColor, Color statusColor, string statusLabel)
        {
            this.backgroundColor = backgroundColor;
            this.iconColor = iconColor;
            this.statusColor = statusColor;
            this.statusLabel = statusLabel;
        }
    }

    [Header("Purchase States (does not affect button interaction)")]
    public StateStyle owned = new StateStyle(new Color32(53, 105, 74, 255), Color.white, new Color32(188, 244, 196, 255), "Purchased");
    public StateStyle available = new StateStyle(new Color32(65, 89, 113, 255), Color.white, new Color32(235, 241, 250, 255), "Available");
    public StateStyle unaffordable = new StateStyle(new Color32(64, 69, 78, 255), new Color32(205, 210, 219, 255), new Color32(255, 207, 140, 255), "Need funds");
    public StateStyle locked = new StateStyle(new Color32(44, 48, 55, 255), new Color32(140, 149, 158, 255), new Color32(195, 200, 207, 255), "Locked");

    private bool initialized;
    private Sprite originalBackgroundSprite;

    public bool IsConfigured => nameText != null && priceText != null && statusText != null &&
        nameText != priceText && nameText != statusText && priceText != statusText;

    private void Initialize()
    {
        if (initialized) return;
        initialized = true;
        if (background == null) background = GetComponent<Button>().targetGraphic as Image;
        if (background != null) originalBackgroundSprite = background.sprite;
        SetNonRaycast(nameText);
        SetNonRaycast(priceText);
        SetNonRaycast(statusText);
        SetNonRaycast(tierText);
        SetNonRaycast(upgradeIcon);
        SetNonRaycast(selectionOutline);
        if (selectionOutlineObject != null)
        {
            foreach (Graphic graphic in selectionOutlineObject.GetComponentsInChildren<Graphic>(true))
                SetNonRaycast(graphic);
        }
        SetNonRaycast(techniqueFrame);
    }

    public void Refresh(SinkManager.SinkNode node, VisualState state, bool selected)
    {
        if (!IsConfigured || node == null) return;
        Initialize();
        var style = state == VisualState.Owned ? owned : state == VisualState.Available ? available :
            state == VisualState.Unaffordable ? unaffordable : locked;

        SetText(nameText, node.displayName);
        SetText(priceText, BigNumberFormatter.FormatMoney((double)node.cost));
        SetText(statusText, style != null && !string.IsNullOrEmpty(style.statusLabel) ? style.statusLabel : state.ToString());
        SetText(tierText, $"T{node.tier}" + (node.isTechnique ? " TECH" : ""));
        if (style != null)
        {
            if (background != null)
            {
                background.color = style.backgroundColor;
                Sprite sprite = style.backgroundSprite != null ? style.backgroundSprite : originalBackgroundSprite;
                if (background.sprite != sprite) background.sprite = sprite;
            }
            statusText.color = style.statusColor;
            if (upgradeIcon != null) upgradeIcon.color = style.iconColor;
        }
        if (upgradeIcon != null)
        {
            Sprite sprite = node.upgradeIcon != null ? node.upgradeIcon : fallbackIcon;
            if (upgradeIcon.sprite != sprite) upgradeIcon.sprite = sprite;
            upgradeIcon.enabled = sprite != null;
        }
        // A grouped outline can contain multiple graphics. Keep the old single-image option for existing prefabs.
        if (selectionOutlineObject != null)
        {
            if (selectionOutlineObject.activeSelf != selected)
                selectionOutlineObject.SetActive(selected);
        }
        else if (selectionOutline != null) selectionOutline.enabled = selected;
        if (techniqueFrame != null) techniqueFrame.enabled = node.isTechnique;
    }

    private static void SetText(TMP_Text target, string value)
    {
        if (target != null && target.text != (value ?? "")) target.SetText(value ?? "");
    }

    private static void SetNonRaycast(Graphic graphic)
    {
        if (graphic != null) graphic.raycastTarget = false;
    }
}
