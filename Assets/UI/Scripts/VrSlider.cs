using System;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// VR slider: point + hold trigger and drag, or hover and push the thumbstick left/right to step.
/// The widget's own rect is a generous hit area; <see cref="track"/> is the visible bar.
/// </summary>
public class VrSlider : VrUiWidget
{
    public RectTransform track;
    public RectTransform fill;
    public RectTransform handle;
    public Graphic trackGraphic;
    public Graphic handleGraphic;

    public float minValue;
    public float maxValue = 1f;
    public float step = 0.05f;

    public Action<float> onValueChanged;

    public Color handleColor = Color.white;
    public Color focusRingColor = Color.white;

    private float _value;

    public float Value => _value;

    public void SetValueWithoutNotify(float v)
    {
        _value = Snap(v);
        UpdateVisual();
    }

    private float Snap(float v)
    {
        v = Mathf.Clamp(v, minValue, maxValue);
        if (step > 0f)
            v = minValue + Mathf.Round((v - minValue) / step) * step;
        return Mathf.Clamp(v, minValue, maxValue);
    }

    private void SetValue(float v)
    {
        float snapped = Snap(v);
        if (Mathf.Approximately(snapped, _value))
            return;
        _value = snapped;
        UpdateVisual();
        onValueChanged?.Invoke(_value);
    }

    protected override void OnPress(Vector3 worldPoint) => SetFromWorldPoint(worldPoint);
    protected override void OnDrag(Vector3 worldPoint) => SetFromWorldPoint(worldPoint);

    public override void Nudge(int direction)
    {
        if (!interactable) return;
        SetValue(_value + Mathf.Sign(direction) * (step > 0f ? step : (maxValue - minValue) * 0.05f));
    }

    private void SetFromWorldPoint(Vector3 worldPoint)
    {
        if (!interactable) return;
        RectTransform reference = track != null ? track : Rect;
        Vector2 local = reference.InverseTransformPoint(worldPoint);
        Rect r = reference.rect;
        float t = Mathf.InverseLerp(r.xMin, r.xMax, local.x);
        SetValue(Mathf.Lerp(minValue, maxValue, t));
    }

    private void UpdateVisual()
    {
        float t = Mathf.Approximately(maxValue, minValue) ? 0f : Mathf.InverseLerp(minValue, maxValue, _value);

        if (fill != null)
        {
            fill.anchorMin = new Vector2(0f, 0f);
            fill.anchorMax = new Vector2(t, 1f);
            fill.offsetMin = Vector2.zero;
            fill.offsetMax = Vector2.zero;
        }

        if (handle != null)
        {
            handle.anchorMin = new Vector2(t, 0.5f);
            handle.anchorMax = new Vector2(t, 0.5f);
            handle.pivot = new Vector2(0.5f, 0.5f);
            handle.anchoredPosition = Vector2.zero;
        }
    }

    public override void RefreshVisual()
    {
        if (handleGraphic != null)
        {
            handleGraphic.color = handleColor;
            UiTheme.SetOutline(handleGraphic, focusRingColor, IsHovered || IsPressed ? 4f : 0f);
        }
    }
}
