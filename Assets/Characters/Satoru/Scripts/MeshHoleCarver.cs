using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Carves a clean cylindrical hole straight through any readable mesh along a world-space ray
/// (used by Satoru Gojo's Limitless Red to blow holes straight through buildings and static objects
/// without creating debris). Preserves all original submeshes, normals, and UVs.
/// </summary>
public static class MeshHoleCarver
{
    public struct CarveResult
    {
        public Mesh CarvedMesh;
        public bool WasModified;
        public bool WasCompletelyVaporized;
    }

    private struct VertexData
    {
        public Vector3 Pos;
        public Vector3 Norm;
        public Vector2 UV;

        public static VertexData Midpoint(in VertexData a, in VertexData b)
        {
            return new VertexData
            {
                Pos = (a.Pos + b.Pos) * 0.5f,
                Norm = (a.Norm + b.Norm).normalized,
                UV = (a.UV + b.UV) * 0.5f
            };
        }
    }

    private const int MaxSubdivideDepth = 4;

    /// <summary>
    /// Punches a cylindrical hole of radius holeRadiusWS along the infinite line (rayOriginWS, rayDirWS)
    /// through sourceMesh. Only triangles intersecting the cylinder are subdivided/removed.
    /// </summary>
    public static CarveResult CarveTunnel(
        Mesh sourceMesh,
        Transform meshTransform,
        Vector3 rayOriginWS,
        Vector3 rayDirWS,
        float holeRadiusWS)
    {
        CarveResult result = default;
        if (sourceMesh == null || meshTransform == null || !sourceMesh.isReadable)
            return result;

        Vector3 dirWS = rayDirWS.normalized;
        Vector3 localOrigin = meshTransform.InverseTransformPoint(rayOriginWS);
        Vector3 localDir = meshTransform.InverseTransformVector(dirWS);
        if (localDir.sqrMagnitude < 1e-8f)
            return result;
        localDir.Normalize();

        // Convert world-space hole radius to local-space radius accurately under arbitrary transform scale
        Vector3 perpWS = Vector3.Cross(dirWS, Vector3.up);
        if (perpWS.sqrMagnitude < 0.001f)
            perpWS = Vector3.Cross(dirWS, Vector3.right);
        perpWS.Normalize();
        float localRadius = meshTransform.InverseTransformVector(perpWS * holeRadiusWS).magnitude;
        if (localRadius < 1e-5f)
            return result;

        // Orthonormal 2D basis perpendicular to localDir
        Vector3 basisU = Vector3.Cross(localDir, Vector3.up);
        if (basisU.sqrMagnitude < 0.001f)
            basisU = Vector3.Cross(localDir, Vector3.right);
        basisU.Normalize();
        Vector3 basisV = Vector3.Cross(localDir, basisU).normalized;

        Vector3[] srcVerts = sourceMesh.vertices;
        Vector3[] srcNorms = sourceMesh.normals;
        Vector2[] srcUVs = sourceMesh.uv;
        bool hasNorms = srcNorms != null && srcNorms.Length == srcVerts.Length;
        bool hasUVs = srcUVs != null && srcUVs.Length == srcVerts.Length;

        int subCount = Mathf.Max(1, sourceMesh.subMeshCount);
        var outVerts = new List<Vector3>(srcVerts.Length);
        var outNorms = new List<Vector3>(srcVerts.Length);
        var outUVs = new List<Vector2>(srcVerts.Length);
        var outSubmeshes = new List<List<int>>(subCount);
        for (int s = 0; s < subCount; s++)
            outSubmeshes.Add(new List<int>(256));

        float rSq = localRadius * localRadius;
        float minEdgeSq = (localRadius * 0.42f) * (localRadius * 0.42f);
        bool anyModified = false;
        int totalOutTris = 0;

        for (int sub = 0; sub < subCount; sub++)
        {
            int[] tris = sourceMesh.GetTriangles(sub);
            List<int> subOut = outSubmeshes[sub];

            for (int i = 0; i < tris.Length; i += 3)
            {
                int i0 = tris[i];
                int i1 = tris[i + 1];
                int i2 = tris[i + 2];

                VertexData v0 = new VertexData
                {
                    Pos = srcVerts[i0],
                    Norm = hasNorms ? srcNorms[i0] : Vector3.up,
                    UV = hasUVs ? srcUVs[i0] : Vector2.zero
                };
                VertexData v1 = new VertexData
                {
                    Pos = srcVerts[i1],
                    Norm = hasNorms ? srcNorms[i1] : Vector3.up,
                    UV = hasUVs ? srcUVs[i1] : Vector2.zero
                };
                VertexData v2 = new VertexData
                {
                    Pos = srcVerts[i2],
                    Norm = hasNorms ? srcNorms[i2] : Vector3.up,
                    UV = hasUVs ? srcUVs[i2] : Vector2.zero
                };

                Vector2 p0 = Project2D(v0.Pos, localOrigin, basisU, basisV);
                Vector2 p1 = Project2D(v1.Pos, localOrigin, basisU, basisV);
                Vector2 p2 = Project2D(v2.Pos, localOrigin, basisU, basisV);

                // Fast reject: triangle completely outside the tunnel cylinder
                if (DistSqOriginToTriangle2D(p0, p1, p2) > rSq)
                {
                    EmitTri(v0, v1, v2, outVerts, outNorms, outUVs, subOut);
                    totalOutTris++;
                    continue;
                }

                anyModified = true;

                // Completely inside the tunnel cylinder -> vaporize with zero debris
                if (p0.sqrMagnitude <= rSq && p1.sqrMagnitude <= rSq && p2.sqrMagnitude <= rSq)
                    continue;

                // Straddles the tunnel boundary (or encloses it) -> adaptive subdivision
                SubdivideAndCarve(
                    v0, v1, v2,
                    p0, p1, p2,
                    localOrigin, basisU, basisV,
                    rSq, minEdgeSq, 0,
                    outVerts, outNorms, outUVs, subOut, ref totalOutTris);
            }
        }

        if (!anyModified)
            return result;

        result.WasModified = true;

        if (totalOutTris == 0)
        {
            result.WasCompletelyVaporized = true;
            return result;
        }

        Mesh carved = new Mesh { name = sourceMesh.name + "_RedCarved" };
        if (outVerts.Count > 65535)
            carved.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;

        carved.SetVertices(outVerts);
        carved.SetNormals(outNorms);
        carved.SetUVs(0, outUVs);
        carved.subMeshCount = subCount;
        for (int s = 0; s < subCount; s++)
            carved.SetTriangles(outSubmeshes[s], s);
        carved.RecalculateBounds();

        result.CarvedMesh = carved;
        return result;
    }

    private static void SubdivideAndCarve(
        in VertexData v0, in VertexData v1, in VertexData v2,
        Vector2 p0, Vector2 p1, Vector2 p2,
        Vector3 localOrigin, Vector3 basisU, Vector3 basisV,
        float rSq, float minEdgeSq, int depth,
        List<Vector3> outVerts, List<Vector3> outNorms, List<Vector2> outUVs,
        List<int> subOut, ref int totalOutTris)
    {
        // Fast reject for child triangle outside cylinder
        if (DistSqOriginToTriangle2D(p0, p1, p2) > rSq)
        {
            EmitTri(v0, v1, v2, outVerts, outNorms, outUVs, subOut);
            totalOutTris++;
            return;
        }

        // Completely inside cylinder -> vaporize
        if (p0.sqrMagnitude <= rSq && p1.sqrMagnitude <= rSq && p2.sqrMagnitude <= rSq)
            return;

        float maxEdgeSq = Mathf.Max(
            (p1 - p0).sqrMagnitude,
            Mathf.Max((p2 - p1).sqrMagnitude, (p0 - p2).sqrMagnitude));

        if (depth >= MaxSubdivideDepth || maxEdgeSq <= minEdgeSq)
        {
            // Leaf test: discard if centroid lies inside the tunnel radius
            Vector2 centroid = (p0 + p1 + p2) * (1f / 3f);
            if (centroid.sqrMagnitude < rSq)
                return;

            EmitTri(v0, v1, v2, outVerts, outNorms, outUVs, subOut);
            totalOutTris++;
            return;
        }

        // 4-way midpoint subdivision
        VertexData m01 = VertexData.Midpoint(v0, v1);
        VertexData m12 = VertexData.Midpoint(v1, v2);
        VertexData m20 = VertexData.Midpoint(v2, v0);

        Vector2 pm01 = (p0 + p1) * 0.5f;
        Vector2 pm12 = (p1 + p2) * 0.5f;
        Vector2 pm20 = (p2 + p0) * 0.5f;

        int nextDepth = depth + 1;
        SubdivideAndCarve(v0, m01, m20, p0, pm01, pm20, localOrigin, basisU, basisV, rSq, minEdgeSq, nextDepth, outVerts, outNorms, outUVs, subOut, ref totalOutTris);
        SubdivideAndCarve(m01, v1, m12, pm01, p1, pm12, localOrigin, basisU, basisV, rSq, minEdgeSq, nextDepth, outVerts, outNorms, outUVs, subOut, ref totalOutTris);
        SubdivideAndCarve(m20, m12, v2, pm20, pm12, p2, localOrigin, basisU, basisV, rSq, minEdgeSq, nextDepth, outVerts, outNorms, outUVs, subOut, ref totalOutTris);
        SubdivideAndCarve(m01, m12, m20, pm01, pm12, pm20, localOrigin, basisU, basisV, rSq, minEdgeSq, nextDepth, outVerts, outNorms, outUVs, subOut, ref totalOutTris);
    }

    private static void EmitTri(
        in VertexData v0, in VertexData v1, in VertexData v2,
        List<Vector3> outVerts, List<Vector3> outNorms, List<Vector2> outUVs,
        List<int> subOut)
    {
        int idx = outVerts.Count;
        outVerts.Add(v0.Pos); outNorms.Add(v0.Norm); outUVs.Add(v0.UV);
        outVerts.Add(v1.Pos); outNorms.Add(v1.Norm); outUVs.Add(v1.UV);
        outVerts.Add(v2.Pos); outNorms.Add(v2.Norm); outUVs.Add(v2.UV);
        subOut.Add(idx);
        subOut.Add(idx + 1);
        subOut.Add(idx + 2);
    }

    private static Vector2 Project2D(Vector3 pos, Vector3 origin, Vector3 basisU, Vector3 basisV)
    {
        Vector3 rel = pos - origin;
        return new Vector2(Vector3.Dot(rel, basisU), Vector3.Dot(rel, basisV));
    }

    /// <summary>
    /// Exact squared distance from the 2D origin (0,0) to the 2D triangle (a, b, c).
    /// Returns 0 if the origin lies inside the triangle.
    /// </summary>
    private static float DistSqOriginToTriangle2D(Vector2 a, Vector2 b, Vector2 c)
    {
        // Check if origin is inside triangle using signed cross products
        float c1 = Cross2D(b - a, -a);
        float c2 = Cross2D(c - b, -b);
        float c3 = Cross2D(a - c, -c);
        bool hasNeg = (c1 < 0f) || (c2 < 0f) || (c3 < 0f);
        bool hasPos = (c1 > 0f) || (c2 > 0f) || (c3 > 0f);
        if (!(hasNeg && hasPos))
            return 0f;

        float d0 = DistSqOriginToSegment2D(a, b);
        float d1 = DistSqOriginToSegment2D(b, c);
        float d2 = DistSqOriginToSegment2D(c, a);
        return Mathf.Min(d0, Mathf.Min(d1, d2));
    }

    private static float DistSqOriginToSegment2D(Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lenSq = ab.sqrMagnitude;
        if (lenSq < 1e-10f)
            return a.sqrMagnitude;
        float t = Mathf.Clamp01(-Vector2.Dot(a, ab) / lenSq);
        Vector2 closest = a + ab * t;
        return closest.sqrMagnitude;
    }

    private static float Cross2D(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;
}
