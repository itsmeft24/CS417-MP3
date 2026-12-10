using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Allows a Shibuya building (such as the 109 building) to be sliced cleanly along Sukuna's
/// Dismantle cut plane. Preserves all original submesh materials, adds a dark cut-interior cap,
/// keeps the grounded base planted, and drops the detached upper section heavily onto the ground
/// where it remains permanently. Resulting pieces can also be sliced again.
/// </summary>
public class ShibuyaSliceableBuilding : MonoBehaviour
{
    public static readonly List<ShibuyaSliceableBuilding> ActiveBuildings = new List<ShibuyaSliceableBuilding>(128);

    public float groundY = 0f;
    public float worldScale = 100f;
    public int remainingSlices = 3;
    [Tooltip("True for pieces created by slicing. Only original buildings count toward 'buildings destroyed'.")]
    public bool isFragment;

    /// <summary>Fired the first time an original (un-sliced) building is cut apart by Dismantle.</summary>
    public static event Action<ShibuyaSliceableBuilding> OriginalBuildingDestroyed;

    /// <summary>
    /// Fired when a local attack slices a building: (stableId, slashId, deterministicSeed, cutPoints, cutNormals).
    /// Used by LAN multiplayer to synchronize exact building debris across clients.
    /// </summary>
    public static event Action<string, int, int, Vector3[], Vector3[]> AnyBuildingSlicedForNetwork;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticEvents()
    {
        OriginalBuildingDestroyed = null;
        AnyBuildingSlicedForNetwork = null;
    }

    public string StableId { get; private set; }

    private MeshFilter _meshFilter;
    private MeshRenderer _meshRenderer;
    private readonly List<int> _processedSlashIds = new List<int>(4);
    private static Material _sharedCutMaterial;

    public Bounds WorldBounds => _meshRenderer != null ? _meshRenderer.bounds : new Bounds(transform.position, Vector3.one);

    private void OnEnable()
    {
        _meshFilter = GetComponent<MeshFilter>();
        _meshRenderer = GetComponent<MeshRenderer>();
        if (string.IsNullOrEmpty(StableId))
            StableId = ComputeHierarchyPath(transform);
        if (!ActiveBuildings.Contains(this))
            ActiveBuildings.Add(this);
    }

    public static ShibuyaSliceableBuilding FindByStableId(string stableId)
    {
        if (string.IsNullOrEmpty(stableId))
            return null;
        for (int i = 0; i < ActiveBuildings.Count; i++)
        {
            if (ActiveBuildings[i] != null && ActiveBuildings[i].StableId == stableId)
                return ActiveBuildings[i];
        }
        return null;
    }

    public static string ComputeHierarchyPath(Transform t)
    {
        if (t == null) return string.Empty;
        var stack = new Stack<string>();
        Transform cur = t;
        while (cur != null)
        {
            stack.Push(cur.name);
            cur = cur.parent;
        }
        return string.Join("/", stack);
    }

    private void OnDisable()
    {
        ActiveBuildings.Remove(this);
    }

    private static Material GetSharedCutMaterial()
    {
        if (_sharedCutMaterial == null)
        {
            Shader s = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            _sharedCutMaterial = new Material(s) { name = "M_BuildingCutInterior_Runtime" };
            Color darkConcrete = new Color(0.10f, 0.09f, 0.09f, 1f);
            if (_sharedCutMaterial.HasProperty("_BaseColor")) _sharedCutMaterial.SetColor("_BaseColor", darkConcrete);
            if (_sharedCutMaterial.HasProperty("_Color")) _sharedCutMaterial.SetColor("_Color", darkConcrete);
            if (_sharedCutMaterial.HasProperty("_Smoothness")) _sharedCutMaterial.SetFloat("_Smoothness", 0.15f);
        }
        return _sharedCutMaterial;
    }

    public bool TryApplyDismantleSlice(int slashId, Vector3 cutPoint, Vector3 cutNormal, int deterministicSeed = 0, bool broadcastToNetwork = true)
    {
        if (remainingSlices <= 0 || _processedSlashIds.Contains(slashId))
            return false;

        if (_meshFilter == null || _meshFilter.sharedMesh == null || _meshRenderer == null)
            return false;

        if (!_meshFilter.sharedMesh.isReadable)
            return false;

        _processedSlashIds.Add(slashId);

        Plane worldPlane = new Plane(cutNormal.normalized, cutPoint);
        MeshSlicer.SliceResult sliced = MeshSlicer.Slice(_meshFilter.sharedMesh, transform, worldPlane);
        if (!sliced.WasSliced)
            return false;

        int seed = deterministicSeed != 0 ? deterministicSeed : ((slashId * 73856093) ^ StableId.GetHashCode() ^ 0x5A3C);
        if (seed == 0) seed = 1;

        Material[] origMats = _meshRenderer.sharedMaterials;
        Material cutMat = GetSharedCutMaterial();

        GameObject posGo = CreateHalfObject(name + "_CutA", sliced.PositiveMesh, origMats, cutMat, out MeshRenderer posMr);
        GameObject negGo = CreateHalfObject(name + "_CutB", sliced.NegativeMesh, origMats, cutMat, out MeshRenderer negMr);

        // Determine which half is anchored to the ground vs which half is the detached upper section
        float posMinY = posMr.bounds.min.y;
        float negMinY = negMr.bounds.min.y;
        float groundTol = 1.5f * worldScale;

        bool alreadyDetached = GetComponent<HeavySlicedChunk>() != null;
        bool posIsAnchored = !alreadyDetached && (posMinY <= negMinY + 0.05f * worldScale) && (posMinY <= groundY + groundTol);
        bool negIsAnchored = !alreadyDetached && !posIsAnchored && (negMinY <= groundY + groundTol);

        // Launch detached upper section(s) as heavy falling chunks (deterministic when seeded)
        if (!posIsAnchored)
        {
            var chunk = posGo.AddComponent<HeavySlicedChunk>();
            chunk.InitializeHeavyFall(worldPlane.normal, groundY, worldScale, 0.22f, seed);
        }
        if (!negIsAnchored)
        {
            var chunk = negGo.AddComponent<HeavySlicedChunk>();
            chunk.InitializeHeavyFall(-worldPlane.normal, groundY, worldScale, 0.22f, seed ^ 0x1F1F1F);
        }

        // Allow both resulting halves to be sliced again if remainingSlices > 1
        int nextSlices = remainingSlices - 1;
        if (nextSlices > 0)
        {
            AttachSliceable(posGo, nextSlices, slashId, StableId + "_CutA");
            AttachSliceable(negGo, nextSlices, slashId, StableId + "_CutB");
        }

        if (broadcastToNetwork)
            AnyBuildingSlicedForNetwork?.Invoke(StableId, slashId, seed, new[] { cutPoint }, new[] { cutNormal });

        if (!isFragment)
            OriginalBuildingDestroyed?.Invoke(this);

        ActiveBuildings.Remove(this);
        Destroy(gameObject);
        return true;
    }

    /// <summary>
    /// Slices this building in-memory along multiple world-space cut planes (e.g. a 3x3 Dismantle grid),
    /// instantiating only the final diced chunks so every intersecting grid line cuts cleanly without
    /// spawning/destroying intermediate GameObjects.
    /// </summary>
    public bool TryApplyDismantleMultiSlice(int slashId, Vector3[] cutPoints, Vector3[] cutNormals, int planeCount, int maxChunks = 25, int deterministicSeed = 0, bool broadcastToNetwork = true)
    {
        if (remainingSlices <= 0 || planeCount <= 0 || _processedSlashIds.Contains(slashId))
            return false;

        if (_meshFilter == null || _meshFilter.sharedMesh == null || _meshRenderer == null)
            return false;

        if (!_meshFilter.sharedMesh.isReadable)
            return false;

        _processedSlashIds.Add(slashId);

        Mesh originalMesh = _meshFilter.sharedMesh;
        var workingMeshes = new List<Mesh>(maxChunks) { originalMesh };
        var workingNormals = new List<Vector3>(maxChunks) { Vector3.zero };

        for (int p = 0; p < planeCount; p++)
        {
            Plane worldPlane = new Plane(cutNormals[p].normalized, cutPoints[p]);
            var nextMeshes = new List<Mesh>(workingMeshes.Count * 2);
            var nextNormals = new List<Vector3>(workingMeshes.Count * 2);

            for (int i = 0; i < workingMeshes.Count; i++)
            {
                Mesh srcMesh = workingMeshes[i];
                Vector3 accNormal = workingNormals[i];

                // Respect chunk cap so complex skyscrapers stay smooth in VR
                if (nextMeshes.Count + (workingMeshes.Count - i) >= maxChunks)
                {
                    nextMeshes.Add(srcMesh);
                    nextNormals.Add(accNormal);
                    continue;
                }

                // Quick bounds-vs-plane reject in world space before running triangle slicing
                if (!LocalBoundsCrossPlane(srcMesh.bounds, transform, worldPlane))
                {
                    float side = worldPlane.GetDistanceToPoint(transform.TransformPoint(srcMesh.bounds.center)) >= 0f ? 1f : -1f;
                    nextMeshes.Add(srcMesh);
                    nextNormals.Add(accNormal + worldPlane.normal * side);
                    continue;
                }

                MeshSlicer.SliceResult sliced = MeshSlicer.Slice(srcMesh, transform, worldPlane);
                if (!sliced.WasSliced)
                {
                    float side = worldPlane.GetDistanceToPoint(transform.TransformPoint(srcMesh.bounds.center)) >= 0f ? 1f : -1f;
                    nextMeshes.Add(srcMesh);
                    nextNormals.Add(accNormal + worldPlane.normal * side);
                    continue;
                }

                nextMeshes.Add(sliced.PositiveMesh);
                nextNormals.Add(accNormal + worldPlane.normal);

                nextMeshes.Add(sliced.NegativeMesh);
                nextNormals.Add(accNormal - worldPlane.normal);

                // Clean up intermediate procedural meshes (never destroy the original shared asset mesh)
                if (srcMesh != originalMesh)
                    Destroy(srcMesh);
            }

            workingMeshes = nextMeshes;
            workingNormals = nextNormals;
        }

        if (workingMeshes.Count <= 1)
            return false;

        Material[] origMats = _meshRenderer.sharedMaterials;
        Material cutMat = GetSharedCutMaterial();
        float groundTol = 1.5f * worldScale;
        bool alreadyDetached = GetComponent<HeavySlicedChunk>() != null;
        int nextSlices = remainingSlices - 1;
        int seed = deterministicSeed != 0 ? deterministicSeed : ((slashId * 73856093) ^ StableId.GetHashCode() ^ 0x2B4D);
        if (seed == 0) seed = 1;

        for (int i = 0; i < workingMeshes.Count; i++)
        {
            Mesh chunkMesh = workingMeshes[i];
            if (chunkMesh == null)
                continue;

            GameObject chunkGo = CreateHalfObject(name + "_GridCut" + i, chunkMesh, origMats, cutMat, out MeshRenderer chunkMr);

            bool isAnchored = !alreadyDetached && (chunkMr.bounds.min.y <= groundY + groundTol);
            if (!isAnchored)
            {
                Vector3 fallNormal = workingNormals[i].sqrMagnitude > 0.001f ? workingNormals[i].normalized : Vector3.up;
                var chunk = chunkGo.AddComponent<HeavySlicedChunk>();
                // Slight staggered tension pause per block so the diced skyscraper shears apart dramatically
                float stagger = 0.16f + (i % 5) * 0.03f;
                chunk.InitializeHeavyFall(fallNormal, groundY, worldScale, stagger, seed + i * 97);
            }

            if (nextSlices > 0)
                AttachSliceable(chunkGo, nextSlices, slashId, StableId + "_GridCut" + i);
        }

        if (broadcastToNetwork)
        {
            Vector3[] ptsCopy = new Vector3[planeCount];
            Vector3[] nrmCopy = new Vector3[planeCount];
            Array.Copy(cutPoints, ptsCopy, planeCount);
            Array.Copy(cutNormals, nrmCopy, planeCount);
            AnyBuildingSlicedForNetwork?.Invoke(StableId, slashId, seed, ptsCopy, nrmCopy);
        }

        if (!isFragment)
            OriginalBuildingDestroyed?.Invoke(this);

        ActiveBuildings.Remove(this);
        Destroy(gameObject);
        return true;
    }

    private static bool LocalBoundsCrossPlane(Bounds localBounds, Transform t, Plane worldPlane)
    {
        Vector3 c = t.TransformPoint(localBounds.center);
        Vector3 e = localBounds.extents;
        Vector3 ax = t.TransformVector(new Vector3(e.x, 0f, 0f));
        Vector3 ay = t.TransformVector(new Vector3(0f, e.y, 0f));
        Vector3 az = t.TransformVector(new Vector3(0f, 0f, e.z));

        float r = Mathf.Abs(Vector3.Dot(worldPlane.normal, ax))
                + Mathf.Abs(Vector3.Dot(worldPlane.normal, ay))
                + Mathf.Abs(Vector3.Dot(worldPlane.normal, az));
        float d = Mathf.Abs(worldPlane.GetDistanceToPoint(c));
        return d < r * 0.98f;
    }

    private GameObject CreateHalfObject(string objName, Mesh mesh, Material[] origMats, Material cutMat, out MeshRenderer mr)
    {
        GameObject go = new GameObject(objName);
        go.transform.position = transform.position;
        go.transform.rotation = transform.rotation;
        go.transform.localScale = transform.lossyScale;

        MeshFilter mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = mesh;

        mr = go.AddComponent<MeshRenderer>();
        if (mesh.subMeshCount > origMats.Length)
        {
            Material[] mats = new Material[mesh.subMeshCount];
            for (int i = 0; i < origMats.Length; i++)
                mats[i] = origMats[i];
            for (int i = origMats.Length; i < mats.Length; i++)
                mats[i] = cutMat;
            mr.sharedMaterials = mats;
        }
        else
        {
            mr.sharedMaterials = origMats;
        }

        // Tight BoxCollider matching the sliced mesh
        BoxCollider col = go.AddComponent<BoxCollider>();
        col.center = mesh.bounds.center;
        col.size = mesh.bounds.size;

        return go;
    }

    private void AttachSliceable(GameObject go, int nextSlices, int ignoreSlashId, string childStableId)
    {
        var sb = go.AddComponent<ShibuyaSliceableBuilding>();
        sb.StableId = childStableId;
        sb.groundY = groundY;
        sb.worldScale = worldScale;
        sb.remainingSlices = nextSlices;
        sb.isFragment = true;
        sb._processedSlashIds.Add(ignoreSlashId);
    }
}
