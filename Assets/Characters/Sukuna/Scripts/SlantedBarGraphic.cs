using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Lightweight UI quad graphic with slanted left/right edges (parallelogram) and normalized
/// [fillStart, fillEnd] horizontal span so progress bars and damage slivers match the SVG mockup's
/// diagonal anime styling cleanly.
/// </summary>
[RequireComponent(typeof(CanvasRenderer))]
public class SlantedBarGraphic : MaskableGraphic
{
    [Range(0f, 1f)] public float fillStart = 0f;
    [Range(0f, 1f)] public float fillEnd = 1f;
    [Tooltip("Horizontal slant offset (in UI units) applied to the top edge relative to the bottom edge.")]
    public float topSlantOffset = -8f;

    public void SetRange(float start01, float end01)
    {
        float s = Mathf.Clamp01(start01);
        float e = Mathf.Clamp01(end01);
        if (Mathf.Approximately(s, fillStart) && Mathf.Approximately(e, fillEnd))
            return;

        fillStart = s;
        fillEnd = e;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        if (fillEnd <= fillStart + 0.0001f)
            return;

        Rect r = GetPixelAdjustedRect();
        float x0 = Mathf.Lerp(r.xMin, r.xMax, fillStart);
        float x1 = Mathf.Lerp(r.xMin, r.xMax, fillEnd);
        float y0 = r.yMin;
        float y1 = r.yMax;

        // Slant top vertices left/right for the parallelogram bar cut
        float slantL = fillStart > 0.001f ? topSlantOffset : 0f;
        float slantR = fillEnd < 0.999f ? topSlantOffset : 0f;

        Color32 c = color;
        UIVertex v = UIVertex.simpleVert;
        v.color = c;

        // Bottom-left
        v.position = new Vector3(x0, y0, 0f);
        vh.AddVert(v);
        // Top-left
        v.position = new Vector3(x0 + slantL, y1, 0f);
        vh.AddVert(v);
        // Top-right
        v.position = new Vector3(x1 + slantR, y1, 0f);
        vh.AddVert(v);
        // Bottom-right
        v.position = new Vector3(x1, y0, 0f);
        vh.AddVert(v);

        vh.AddTriangle(0, 1, 2);
        vh.AddTriangle(2, 3, 0);
    }
}
