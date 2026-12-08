using System;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Clickable VR button / card / toggle row. Visuals are any Graphic background plus optional labels whose
/// colors follow the hover / pressed / selected state. A focus outline shows while hovered (accessibility).
/// </summary>
public class VrButton : VrUiWidget
{
    public Graphic background;
    public Text[] labels = Array.Empty<Text>();
    public Action onClick;

    public bool selected;

    [Header("Colors")]
    public Color normalColor = new Color(0.21f, 0.21f, 0.23f, 1f);
    public Color hoverColor = new Color(0.30f, 0.30f, 0.33f, 1f);
    public Color pressedColor = new Color(0.40f, 0.40f, 0.44f, 1f);
    public Color selectedColor = new Color(0.88f, 0.19f, 0.29f, 1f);
    public Color textColor = Color.white;
    public Color hoverTextColor = Color.white;
    public Color selectedTextColor = Color.white;

    [Header("Outline")]
    public Color focusRingColor = Color.white;
    public float focusRingPx = 4f;
    public Color restingOutlineColor = Color.clear;
    public float restingOutlinePx = 0f;

    /// <summary>Applies the current theme's button colors.</summary>
    public void ApplyPalette(UiPalette p, bool primary = false)
    {
        normalColor = primary ? p.Accent : p.ButtonBg;
        hoverColor = primary ? Color.Lerp(p.Accent, Color.white, 0.25f) : p.ButtonHover;
        pressedColor = primary ? Color.Lerp(p.Accent, Color.black, 0.25f) : p.ButtonPressed;
        selectedColor = p.Accent;
        textColor = primary ? p.AccentText : p.ButtonText;
        hoverTextColor = primary ? p.AccentText : p.ButtonHoverText;
        selectedTextColor = p.AccentText;
        focusRingColor = p.FocusRing;
        restingOutlineColor = p.PanelBorder;
        restingOutlinePx = p.UseOutlines ? 2f : 0f;

        if (GameSettings.HighContrast && primary)
        {
            // Keep primary buttons readable on hover in high contrast (yellow -> white, black text).
            hoverColor = Color.white;
            hoverTextColor = Color.black;
        }

        RefreshVisual();
    }

    public void SetSelected(bool value)
    {
        selected = value;
        RefreshVisual();
    }

    protected override void OnClick()
    {
        onClick?.Invoke();
    }

    public override void RefreshVisual()
    {
        Color bg;
        Color fg;
        if (IsPressed)
        {
            bg = pressedColor;
            fg = hoverTextColor;
        }
        else if (IsHovered)
        {
            bg = hoverColor;
            fg = hoverTextColor;
        }
        else if (selected)
        {
            bg = selectedColor;
            fg = selectedTextColor;
        }
        else
        {
            bg = normalColor;
            fg = textColor;
        }

        if (!interactable)
        {
            bg.a *= 0.45f;
            fg.a *= 0.45f;
        }

        if (background != null)
        {
            background.color = bg;
            if (IsHovered)
                UiTheme.SetOutline(background, focusRingColor, focusRingPx);
            else
                UiTheme.SetOutline(background, restingOutlineColor, restingOutlinePx);
        }

        if (labels != null)
        {
            foreach (Text t in labels)
                if (t != null) t.color = fg;
        }
    }
}
