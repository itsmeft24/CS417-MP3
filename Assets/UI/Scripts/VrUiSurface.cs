using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Marks a world-space canvas as a pointable surface: the VR laser stops on it and the game knows a menu is up.
/// Add to the root RectTransform of any runtime menu (settings, achievements, tutorials...).
/// </summary>
[RequireComponent(typeof(RectTransform))]
public class VrUiSurface : MonoBehaviour
{
    public static readonly List<VrUiSurface> Active = new List<VrUiSurface>();

    public RectTransform Rect => (RectTransform)transform;

    private void OnEnable()
    {
        if (!Active.Contains(this))
            Active.Add(this);
    }

    private void OnDisable()
    {
        Active.Remove(this);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => Active.Clear();
}

/// <summary>Ray vs. RectTransform math shared by the pointer and widgets.</summary>
public static class VrUiRaycast
{
    /// <summary>Intersects a ray with the front face of a rect's plane.</summary>
    public static bool TryPlanePoint(RectTransform rt, Ray ray, out float distance, out Vector3 worldPoint)
    {
        distance = 0f;
        worldPoint = Vector3.zero;
        if (rt == null) return false;

        Vector3 normal = rt.forward;
        // UI front faces the viewer when the viewer looks along +forward.
        if (Vector3.Dot(ray.direction, normal) <= 0.0001f)
            return false;

        Plane plane = new Plane(normal, rt.position);
        if (!plane.Raycast(ray, out distance))
            return false;

        worldPoint = ray.GetPoint(distance);
        return true;
    }

    /// <summary>Intersects a ray with a rect and checks the hit lies inside its bounds.</summary>
    public static bool TryHitRect(RectTransform rt, Ray ray, out float distance, out Vector3 worldPoint)
    {
        if (!TryPlanePoint(rt, ray, out distance, out worldPoint))
            return false;

        Vector2 local = rt.InverseTransformPoint(worldPoint);
        return rt.rect.Contains(local);
    }
}
