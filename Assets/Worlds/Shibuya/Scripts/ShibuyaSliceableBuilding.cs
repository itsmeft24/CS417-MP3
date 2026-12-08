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

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticEvents() => OriginalBuildingDestroyed = null;

    private MeshFilter _meshFilter;
    private MeshRenderer _meshRenderer;
    private readonly List<int> _processedSlashIds = new List<int>(4);
    private static Material _sharedCutMaterial;

    public Bounds WorldBounds => _meshRenderer != null ? _meshRenderer.bounds : new Bounds(transform.position, Vector3.one);

    private void OnEnable()
    {
        _meshFilter = GetComponent<MeshFilter>();
        _meshRenderer = GetComponent<MeshRenderer>();
        if (!ActiveBuildings.Contains(this))
            ActiveBuildings.Add(this);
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

    public bool TryApplyDismantleSlice(int slashId, Vector3 cutPoint, Vector3 cutNormal)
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

        // Launch detached upper section(s) as heavy falling chunks
        if (!posIsAnchored)
        {
            var chunk = posGo.AddComponent<HeavySlicedChunk>();
            chunk.InitializeHeavyFall(worldPlane.normal, groundY, worldScale);
        }
        if (!negIsAnchored)
        {
            var chunk = negGo.AddComponent<HeavySlicedChunk>();
            chunk.InitializeHeavyFall(-worldPlane.normal, groundY, worldScale);
        }

        // Allow both resulting halves to be sliced again if remainingSlices > 1
        int nextSlices = remainingSlices - 1;
        if (nextSlices > 0)
        {
            AttachSliceable(posGo, nextSlices, slashId);
            AttachSliceable(negGo, nextSlices, slashId);
        }

        if (!isFragment)
            OriginalBuildingDestroyed?.Invoke(this);

        ActiveBuildings.Remove(this);
        Destroy(gameObject);
        return true;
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

    private void AttachSliceable(GameObject go, int nextSlices, int ignoreSlashId)
    {
        var sb = go.AddComponent<ShibuyaSliceableBuilding>();
        sb.groundY = groundY;
        sb.worldScale = worldScale;
        sb.remainingSlices = nextSlices;
        sb.isFragment = true;
        sb._processedSlashIds.Add(ignoreSlashId);
    }
}
