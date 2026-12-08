using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Exact triangle-plane mesh slicer with planar cut-face cap generation and multi-submesh preservation.
/// Splits any readable Mesh cleanly along a world-space Plane into positive and negative halves,
/// preserving per-submesh material slots and appending the cut cap as the final submesh.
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
        public readonly List<Vector3> Vertices = new List<Vector3>(128);
        public readonly List<Vector3> Normals = new List<Vector3>(128);
        public readonly List<Vector2> UVs = new List<Vector2>(128);
        public readonly List<List<int>> Submeshes;
        public readonly List<int> CapSubmesh = new List<int>(64);
        public int TotalSurfaceTriangles;

        public MeshBuilder(int sourceSubmeshCount)
        {
            Submeshes = new List<List<int>>(sourceSubmeshCount);
            for (int i = 0; i < sourceSubmeshCount; i++)
                Submeshes.Add(new List<int>(64));
        }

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
                                int submeshIndex,
                                bool isCap)
        {
            int i0 = AddVertex(v0, n0, uv0);
            int i1 = AddVertex(v1, n1, uv1);
            int i2 = AddVertex(v2, n2, uv2);
            var target = isCap ? CapSubmesh : Submeshes[submeshIndex];
            target.Add(i0);
            target.Add(i1);
            target.Add(i2);
            if (!isCap)
                TotalSurfaceTriangles++;
        }

        public Mesh Build(string name)
        {
            if (TotalSurfaceTriangles == 0 && CapSubmesh.Count == 0)
                return null;

            Mesh mesh = new Mesh { name = name };
            if (Vertices.Count > 65535)
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;

            mesh.SetVertices(Vertices);
            mesh.SetNormals(Normals);
            mesh.SetUVs(0, UVs);

            int subCount = Submeshes.Count + (CapSubmesh.Count > 0 ? 1 : 0);
            mesh.subMeshCount = subCount;
            for (int s = 0; s < Submeshes.Count; s++)
                mesh.SetTriangles(Submeshes[s], s);

            if (CapSubmesh.Count > 0)
                mesh.SetTriangles(CapSubmesh, Submeshes.Count);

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
        if (sourceMesh == null || meshTransform == null || !sourceMesh.isReadable)
            return result;

        Vector3 worldPoint = -worldPlane.normal * worldPlane.distance;
        Vector3 localPoint = meshTransform.InverseTransformPoint(worldPoint);
        Vector3 localNormal = meshTransform.InverseTransformVector(worldPlane.normal).normalized;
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

        int srcSubCount = Mathf.Max(1, sourceMesh.subMeshCount);
        var posBuilder = new MeshBuilder(srcSubCount);
        var negBuilder = new MeshBuilder(srcSubCount);
        var cutEdges = new List<Vector3>(64);

        for (int sub = 0; sub < srcSubCount; sub++)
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
                    posBuilder.AddTriangle(v0, n0, u0, v1, n1, u1, v2, n2, u2, sub, false);
                }
                else if (!s0 && !s1 && !s2)
                {
                    negBuilder.AddTriangle(v0, n0, u0, v1, n1, u1, v2, n2, u2, sub, false);
                }
                else
                {
                    if (s0 != s1 && s0 != s2)
                        ClipTriangle(v0, n0, u0, d0, v1, n1, u1, d1, v2, n2, u2, d2, s0, sub, posBuilder, negBuilder, cutEdges);
                    else if (s1 != s0 && s1 != s2)
                        ClipTriangle(v1, n1, u1, d1, v2, n2, u2, d2, v0, n0, u0, d0, s1, sub, posBuilder, negBuilder, cutEdges);
                    else
                        ClipTriangle(v2, n2, u2, d2, v0, n0, u0, d0, v1, n1, u1, d1, s2, sub, posBuilder, negBuilder, cutEdges);
                }
            }
        }

        if (posBuilder.TotalSurfaceTriangles == 0 || negBuilder.TotalSurfaceTriangles == 0)
        {
            result.WasSliced = false;
            return result;
        }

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
        bool loneIsPositive, int submeshIndex,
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

        loneSide.AddTriangle(vLone, nLone, uLone, vLA, nLA, uLA, vLB, nLB, uLB, submeshIndex, false);
        pairSide.AddTriangle(vLA, nLA, uLA, vA, nA, uA, vB, nB, uB, submeshIndex, false);
        pairSide.AddTriangle(vLA, nLA, uLA, vB, nB, uB, vLB, nLB, uLB, submeshIndex, false);
    }

    private static void BuildCap(List<Vector3> cutPoints, Vector3 localNormal, MeshBuilder posBuilder, MeshBuilder negBuilder)
    {
        Vector3 center = Vector3.zero;
        for (int i = 0; i < cutPoints.Count; i++)
            center += cutPoints[i];
        center /= cutPoints.Count;

        Vector3 refVec = Mathf.Abs(localNormal.y) < 0.9f ? Vector3.up : Vector3.right;
        Vector3 tangent = Vector3.Cross(localNormal, refVec).normalized;
        Vector3 bitangent = Vector3.Cross(localNormal, tangent).normalized;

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

            posBuilder.AddTriangle(center, posCapNormal, new Vector2(0.5f, 0.5f), p1, posCapNormal, Vector2.one, p0, posCapNormal, Vector2.zero, 0, true);
            negBuilder.AddTriangle(center, negCapNormal, new Vector2(0.5f, 0.5f), p0, negCapNormal, Vector2.zero, p1, negCapNormal, Vector2.one, 0, true);
        }
    }
}
