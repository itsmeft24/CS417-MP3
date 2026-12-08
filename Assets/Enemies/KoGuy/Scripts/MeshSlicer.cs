using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Exact triangle-plane mesh slicer with planar cut-face cap generation.
/// Splits a convex or closed Mesh cleanly along a local-space Plane into positive and negative halves.
/// </summary>
public static class MeshSlicer
{
    public struct SliceResult
    {
        public Mesh PositiveMesh;
        public Mesh NegativeMesh;
        public bool WasSliced;
    }

    private class MeshBuilder
    {
        public readonly List<Vector3> Vertices = new List<Vector3>(64);
        public readonly List<Vector3> Normals = new List<Vector3>(64);
        public readonly List<Vector2> UVs = new List<Vector2>(64);
        public readonly List<int> Submesh0 = new List<int>(96);
        public readonly List<int> CapSubmesh = new List<int>(48);

        public int AddVertex(Vector3 v, Vector3 n, Vector2 uv)
        {
            int idx = Vertices.Count;
            Vertices.Add(v);
            Normals.Add(n);
            UVs.Add(uv);
            return idx;
        }

        public void AddTriangle(Vector3 v0, Vector3 n0, Vector2 uv0,
                                Vector3 v1, Vector3 n1, Vector2 uv1,
                                Vector3 v2, Vector3 n2, Vector2 uv2,
                                bool isCap)
        {
            int i0 = AddVertex(v0, n0, uv0);
            int i1 = AddVertex(v1, n1, uv1);
            int i2 = AddVertex(v2, n2, uv2);
            var target = isCap ? CapSubmesh : Submesh0;
            target.Add(i0);
            target.Add(i1);
            target.Add(i2);
        }

        public Mesh Build(string name)
        {
            if (Submesh0.Count == 0 && CapSubmesh.Count == 0)
                return null;

            Mesh mesh = new Mesh { name = name };
            mesh.SetVertices(Vertices);
            mesh.SetNormals(Normals);
            mesh.SetUVs(0, UVs);

            if (CapSubmesh.Count > 0)
            {
                mesh.subMeshCount = 2;
                mesh.SetTriangles(Submesh0, 0);
                mesh.SetTriangles(CapSubmesh, 1);
            }
            else
            {
                mesh.subMeshCount = 1;
                mesh.SetTriangles(Submesh0, 0);
            }

            mesh.RecalculateBounds();
            return mesh;
        }
    }

    /// <summary>
    /// Slices sourceMesh by worldPlane transformed into meshTransform's local space.
    /// </summary>
    public static SliceResult Slice(Mesh sourceMesh, Transform meshTransform, Plane worldPlane)
    {
        SliceResult result = default;
        if (sourceMesh == null || meshTransform == null)
            return result;

        // Transform world plane into local space of meshTransform
        Vector3 worldPoint = -worldPlane.normal * worldPlane.distance;
        Vector3 localPoint = meshTransform.InverseTransformPoint(worldPoint);
        Vector3 localNormal = meshTransform.InverseTransformVector(worldPlane.normal).normalized;
        // Account for non-uniform scale on normal using inverse transpose
        Matrix4x4 invT = meshTransform.localToWorldMatrix.transpose;
        Vector3 correctedLocalNormal = invT.MultiplyVector(worldPlane.normal).normalized;
        if (correctedLocalNormal.sqrMagnitude > 0.0001f)
            localNormal = correctedLocalNormal;

        Plane localPlane = new Plane(localNormal, localPoint);

        Vector3[] srcVerts = sourceMesh.vertices;
        Vector3[] srcNorms = sourceMesh.normals;
        Vector2[] srcUVs = sourceMesh.uv;
        bool hasNorms = srcNorms != null && srcNorms.Length == srcVerts.Length;
        bool hasUVs = srcUVs != null && srcUVs.Length == srcVerts.Length;

        var posBuilder = new MeshBuilder();
        var negBuilder = new MeshBuilder();
        var cutEdges = new List<Vector3>(32);

        for (int sub = 0; sub < sourceMesh.subMeshCount; sub++)
        {
            int[] tris = sourceMesh.GetTriangles(sub);
            for (int i = 0; i < tris.Length; i += 3)
            {
                int i0 = tris[i];
                int i1 = tris[i + 1];
                int i2 = tris[i + 2];

                Vector3 v0 = srcVerts[i0], v1 = srcVerts[i1], v2 = srcVerts[i2];
                Vector3 n0 = hasNorms ? srcNorms[i0] : Vector3.up;
                Vector3 n1 = hasNorms ? srcNorms[i1] : Vector3.up;
                Vector3 n2 = hasNorms ? srcNorms[i2] : Vector3.up;
                Vector2 u0 = hasUVs ? srcUVs[i0] : Vector2.zero;
                Vector2 u1 = hasUVs ? srcUVs[i1] : Vector2.zero;
                Vector2 u2 = hasUVs ? srcUVs[i2] : Vector2.zero;

                float d0 = localPlane.GetDistanceToPoint(v0);
                float d1 = localPlane.GetDistanceToPoint(v1);
                float d2 = localPlane.GetDistanceToPoint(v2);

                bool s0 = d0 >= 0f;
                bool s1 = d1 >= 0f;
                bool s2 = d2 >= 0f;

                if (s0 && s1 && s2)
                {
                    posBuilder.AddTriangle(v0, n0, u0, v1, n1, u1, v2, n2, u2, false);
                }
                else if (!s0 && !s1 && !s2)
                {
                    negBuilder.AddTriangle(v0, n0, u0, v1, n1, u1, v2, n2, u2, false);
                }
                else
                {
                    // Triangle straddles the cut plane: isolate the lone vertex on one side
                    if (s0 != s1 && s0 != s2)
                        ClipTriangle(v0, n0, u0, d0, v1, n1, u1, d1, v2, n2, u2, d2, s0, posBuilder, negBuilder, cutEdges);
                    else if (s1 != s0 && s1 != s2)
                        ClipTriangle(v1, n1, u1, d1, v2, n2, u2, d2, v0, n0, u0, d0, s1, posBuilder, negBuilder, cutEdges);
                    else
                        ClipTriangle(v2, n2, u2, d2, v0, n0, u0, d0, v1, n1, u1, d1, s2, posBuilder, negBuilder, cutEdges);
                }
            }
        }

        if (posBuilder.Submesh0.Count == 0 || negBuilder.Submesh0.Count == 0)
        {
            result.WasSliced = false;
            return result;
        }

        // Build planar cap fan on both cut faces
        if (cutEdges.Count >= 3)
            BuildCap(cutEdges, localNormal, posBuilder, negBuilder);

        result.PositiveMesh = posBuilder.Build(sourceMesh.name + "_Pos");
        result.NegativeMesh = negBuilder.Build(sourceMesh.name + "_Neg");
        result.WasSliced = result.PositiveMesh != null && result.NegativeMesh != null;
        return result;
    }

    private static void ClipTriangle(
        Vector3 vLone, Vector3 nLone, Vector2 uLone, float dLone,
        Vector3 vA, Vector3 nA, Vector2 uA, float dA,
        Vector3 vB, Vector3 nB, Vector2 uB, float dB,
        bool loneIsPositive,
        MeshBuilder posBuilder, MeshBuilder negBuilder,
        List<Vector3> cutPoints)
    {
        float tA = dLone / (dLone - dA);
        float tB = dLone / (dLone - dB);

        Vector3 vLA = Vector3.Lerp(vLone, vA, tA);
        Vector3 nLA = Vector3.Lerp(nLone, nA, tA).normalized;
        Vector2 uLA = Vector2.Lerp(uLone, uA, tA);

        Vector3 vLB = Vector3.Lerp(vLone, vB, tB);
        Vector3 nLB = Vector3.Lerp(nLone, nB, tB).normalized;
        Vector2 uLB = Vector2.Lerp(uLone, uB, tB);

        cutPoints.Add(vLA);
        cutPoints.Add(vLB);

        MeshBuilder loneSide = loneIsPositive ? posBuilder : negBuilder;
        MeshBuilder pairSide = loneIsPositive ? negBuilder : posBuilder;

        // Single triangle on lone side
        loneSide.AddTriangle(vLone, nLone, uLone, vLA, nLA, uLA, vLB, nLB, uLB, false);

        // Quad split into 2 triangles on pair side
        pairSide.AddTriangle(vLA, nLA, uLA, vA, nA, uA, vB, nB, uB, false);
        pairSide.AddTriangle(vLA, nLA, uLA, vB, nB, uB, vLB, nLB, uLB, false);
    }

    private static void BuildCap(List<Vector3> cutPoints, Vector3 localNormal, MeshBuilder posBuilder, MeshBuilder negBuilder)
    {
        // Compute centroid of intersection points
        Vector3 center = Vector3.zero;
        for (int i = 0; i < cutPoints.Count; i++)
            center += cutPoints[i];
        center /= cutPoints.Count;

        // Orthonormal basis on the cut plane
        Vector3 refVec = Mathf.Abs(localNormal.y) < 0.9f ? Vector3.up : Vector3.right;
        Vector3 tangent = Vector3.Cross(localNormal, refVec).normalized;
        Vector3 bitangent = Vector3.Cross(localNormal, tangent).normalized;

        // Deduplicate and sort vertices radially around center for convex fan triangulation
        var unique = new List<(Vector3 pt, float angle)>(cutPoints.Count);
        for (int i = 0; i < cutPoints.Count; i++)
        {
            Vector3 p = cutPoints[i];
            bool dup = false;
            for (int j = 0; j < unique.Count; j++)
            {
                if ((unique[j].pt - p).sqrMagnitude < 1e-6f)
                {
                    dup = true;
                    break;
                }
            }
            if (dup) continue;

            Vector3 rel = p - center;
            float angle = Mathf.Atan2(Vector3.Dot(rel, bitangent), Vector3.Dot(rel, tangent));
            unique.Add((p, angle));
        }

        if (unique.Count < 3)
            return;

        unique.Sort((a, b) => a.angle.CompareTo(b.angle));

        Vector3 posCapNormal = -localNormal;
        Vector3 negCapNormal = localNormal;

        for (int i = 0; i < unique.Count; i++)
        {
            Vector3 p0 = unique[i].pt;
            Vector3 p1 = unique[(i + 1) % unique.Count].pt;

            // Positive side cap faces -localNormal; negative side cap faces +localNormal
            posBuilder.AddTriangle(center, posCapNormal, new Vector2(0.5f, 0.5f), p1, posCapNormal, Vector2.one, p0, posCapNormal, Vector2.zero, true);
            negBuilder.AddTriangle(center, negCapNormal, new Vector2(0.5f, 0.5f), p0, negCapNormal, Vector2.zero, p1, negCapNormal, Vector2.one, true);
        }
    }
}
