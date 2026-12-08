using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Base class for anything the VR laser pointer (or the editor mouse) can hover, press, drag and click.
/// The widget's RectTransform is its hit area.
/// </summary>
[RequireComponent(typeof(RectTransform))]
public abstract class VrUiWidget : MonoBehaviour
{
    public static readonly List<VrUiWidget> Active = new List<VrUiWidget>();

    public bool interactable = true;

    private int _hoverCount;
    private int _pressCount;

    public RectTransform Rect => (RectTransform)transform;
    public bool IsHovered => _hoverCount > 0;
    public bool IsPressed => _pressCount > 0;

    protected virtual void OnEnable()
    {
        if (!Active.Contains(this))
            Active.Add(this);
    }

    protected virtual void OnDisable()
    {
        Active.Remove(this);
        _hoverCount = 0;
        _pressCount = 0;
    }

    public void PointerEnter()
    {
        _hoverCount++;
        RefreshVisual();
    }

    public void PointerExit()
    {
        _hoverCount = Mathf.Max(0, _hoverCount - 1);
        RefreshVisual();
    }

    public void PointerDown(Vector3 worldPoint)
    {
        _pressCount++;
        RefreshVisual();
        OnPress(worldPoint);
    }

    public void PointerDrag(Vector3 worldPoint)
    {
        OnDrag(worldPoint);
    }

    /// <param name="releasedInside">True when released while still over this widget (counts as a click).</param>
    public void PointerUp(bool releasedInside)
    {
        _pressCount = Mathf.Max(0, _pressCount - 1);
        RefreshVisual();
        if (releasedInside && interactable)
            OnClick();
    }

    /// <summary>Thumbstick left/right (-1 / +1) while hovered. Used by sliders for fine adjustment.</summary>
    public virtual void Nudge(int direction) { }

    protected virtual void OnPress(Vector3 worldPoint) { }
    protected virtual void OnDrag(Vector3 worldPoint) { }
    protected virtual void OnClick() { }
    public virtual void RefreshVisual() { }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => Active.Clear();
}
