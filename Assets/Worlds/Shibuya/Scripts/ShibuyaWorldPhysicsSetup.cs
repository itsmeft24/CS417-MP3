using System;
using UnityEngine;

/// <summary>
/// Automatically adds sensible mesh-fitted BoxColliders to every building, lamp post, street light,
/// sign, and prop in Shibuya (MAP_15), and marks buildings (such as the 109 building OB_150_06*)
/// as ShibuyaSliceableBuilding so Sukuna's Dismantle can slice them in half cleanly.
/// </summary>
[DisallowMultipleComponent]
public class ShibuyaWorldPhysicsSetup : MonoBehaviour
{
    [Header("World Scale & Ground")]
    public float worldScale = 100f;
    public float groundY = 0f;

    [Header("Building Slicing Criteria (Real-World Meters)")]
    [Tooltip("Minimum mesh height (meters) for a non-ground structure to be marked as a sliceable building.")]
    public float minBuildingHeightMeters = 4.5f;
    [Tooltip("Minimum mesh height (meters) to receive a BoxCollider (skips flat road decals/markings).")]
    public float minColliderHeightMeters = 0.25f;

    private static readonly string[] SkipColliderKeywords =
    {
        "BF_150_01", "BF_150_02", "BF_150_03", "BF_150_00_GroundCol", "BF_150_00_BackGroundCol",
        "BF_150_01_Collision", "SkySphere", "_Sky", "Crosswalk"
    };

    private static readonly string[] ForceSliceableBuildingKeywords =
    {
        "OB_150_06", "BF_150_04", "BF_150_06", "BF_150_08", "BF_150_09",
        "BF_150_11", "BF_150_21", "BF_150_22", "BF_150_24", "BG_150_"
    };

    private void Awake()
    {
        GameObject mapRoot = GameObject.Find("MAP_15");
        if (mapRoot == null)
        {
            Debug.LogWarning("[ShibuyaWorldPhysicsSetup] Could not find 'MAP_15' in the scene.");
            return;
        }

        int collidersAdded = 0;
        int buildingsMarked = 0;

        float minColHeight = minColliderHeightMeters * worldScale;
        float minBldgHeight = minBuildingHeightMeters * worldScale;

        MeshRenderer[] renderers = mapRoot.GetComponentsInChildren<MeshRenderer>(false);
        foreach (MeshRenderer mr in renderers)
        {
            if (mr == null || !mr.enabled)
                continue;

            MeshFilter mf = mr.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null)
                continue;

            string fullName = GetContextName(mr.transform);
            if (ContainsAny(fullName, SkipColliderKeywords))
                continue;

            Bounds worldBounds = mr.bounds;
            if (worldBounds.size.y < minColHeight)
                continue;

            // Add a sensible, tight-fitting BoxCollider matching the object's mesh bounds
            if (mr.GetComponent<Collider>() == null)
            {
                BoxCollider box = mr.gameObject.AddComponent<BoxCollider>();
                box.center = mf.sharedMesh.bounds.center;
                box.size = mf.sharedMesh.bounds.size;
                collidersAdded++;
            }

            // Mark buildings (like 109 building OB_150_06* and all tall Shibuya structures) as sliceable
            bool isBuilding = worldBounds.size.y >= minBldgHeight || ContainsAny(fullName, ForceSliceableBuildingKeywords);
            if (isBuilding && mf.sharedMesh.isReadable && mr.GetComponent<ShibuyaSliceableBuilding>() == null)
            {
                var sliceable = mr.gameObject.AddComponent<ShibuyaSliceableBuilding>();
                sliceable.groundY = groundY;
                sliceable.worldScale = worldScale;
                sliceable.remainingSlices = 3;
                buildingsMarked++;
            }
        }

        Debug.Log($"[ShibuyaWorldPhysicsSetup] Configured {collidersAdded} BoxColliders and {buildingsMarked} sliceable buildings under MAP_15.");
    }

    private static string GetContextName(Transform t)
    {
        if (t.parent != null)
            return t.parent.name + "/" + t.name;
        return t.name;
    }

    private static bool ContainsAny(string haystack, string[] keywords)
    {
        for (int i = 0; i < keywords.Length; i++)
        {
            if (haystack.IndexOf(keywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
    }
}
