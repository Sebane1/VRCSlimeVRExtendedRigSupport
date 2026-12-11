using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Configuration for a single hair section driven by 2 control points (P1, P2) on a 15x15 (X, Z) grid.
/// Supports multiple root bones sharing the same section OSC parameters, with per-chain collision solving.
/// </summary>
[Serializable]
public class HairSectionConfig
{
    public string sectionName = "Section1";
    public List<Transform> rootBones = new List<Transform>();
    public int excludeTipBones = 0;
    public float maxDisplacement = 2.0f;
}

/// <summary>
/// Lightweight 3D voxel Signed Distance Field for torso collision avoidance during offline baking.
/// </summary>
public class TorsoSdfVolume
{
    private Bounds bounds;
    private readonly int resolution;
    private readonly float[,,] distances;

    public TorsoSdfVolume(Bounds bounds, int resolution = 32)
    {
        this.bounds = bounds;
        this.resolution = Mathf.Max(8, resolution);
        this.distances = new float[this.resolution, this.resolution, this.resolution];
    }

    /// <summary>
    /// Populates a signed distance field from torso meshes in avatar-local space using vertex normals for inside/outside sign.
    /// </summary>
    public void BakeFromMeshes(Transform avatarRoot, IList<SkinnedMeshRenderer> renderers)
    {
        if (avatarRoot == null || renderers == null || renderers.Count == 0)
            return;

        List<Vector3> samplePoints = new List<Vector3>();
        List<Vector3> sampleNormals = new List<Vector3>();
        Mesh bakedMesh = new Mesh();

        foreach (var smr in renderers)
        {
            if (smr == null) continue;
            smr.BakeMesh(bakedMesh);
            var verts = bakedMesh.vertices;
            var norms = bakedMesh.normals;
            bool hasNormals = norms != null && norms.Length == verts.Length;
            Matrix4x4 localToAvatar = avatarRoot.worldToLocalMatrix * smr.transform.localToWorldMatrix;

            // Subsample vertices for fast editor-time SDF construction
            int step = Mathf.Max(1, verts.Length / 2500);
            for (int i = 0; i < verts.Length; i += step)
            {
                samplePoints.Add(localToAvatar.MultiplyPoint3x4(verts[i]));
                Vector3 n = hasNormals ? localToAvatar.MultiplyVector(norms[i]).normalized : Vector3.forward;
                sampleNormals.Add(n.sqrMagnitude > 1e-6f ? n : Vector3.forward);
            }
        }

        UnityEngine.Object.DestroyImmediate(bakedMesh);

        if (samplePoints.Count == 0)
            return;

        // Auto-fit bounds to sampled torso geometry with padding
        bounds = new Bounds(samplePoints[0], Vector3.zero);
        for (int i = 1; i < samplePoints.Count; i++)
            bounds.Encapsulate(samplePoints[i]);
        bounds.Expand(0.2f);

        Vector3 min = bounds.min;
        Vector3 size = bounds.size;

        for (int x = 0; x < resolution; x++)
        {
            float wx = min.x + (x / (float)(resolution - 1)) * size.x;
            for (int y = 0; y < resolution; y++)
            {
                float wy = min.y + (y / (float)(resolution - 1)) * size.y;
                for (int z = 0; z < resolution; z++)
                {
                    float wz = min.z + (z / (float)(resolution - 1)) * size.z;
                    Vector3 p = new Vector3(wx, wy, wz);

                    float minDistSq = float.MaxValue;
                    int nearestIdx = 0;
                    for (int i = 0; i < samplePoints.Count; i++)
                    {
                        float dSq = (p - samplePoints[i]).sqrMagnitude;
                        if (dSq < minDistSq)
                        {
                            minDistSq = dSq;
                            nearestIdx = i;
                        }
                    }

                    float dist = Mathf.Sqrt(minDistSq);
                    float sign = Vector3.Dot(p - samplePoints[nearestIdx], sampleNormals[nearestIdx]) < 0f ? -1f : 1f;
                    distances[x, y, z] = dist * sign;
                }
            }
        }
    }

    /// <summary>
    /// Samples approximate distance to the torso surface and an outward push gradient in avatar-local space.
    /// </summary>
    public void SampleDistanceAndGradient(Vector3 avatarLocalPos, out float distance, out Vector3 gradient)
    {
        Vector3 uvw = new Vector3(
            Mathf.InverseLerp(bounds.min.x, bounds.max.x, avatarLocalPos.x),
            Mathf.InverseLerp(bounds.min.y, bounds.max.y, avatarLocalPos.y),
            Mathf.InverseLerp(bounds.min.z, bounds.max.z, avatarLocalPos.z)
        );

        int ix = Mathf.Clamp(Mathf.RoundToInt(uvw.x * (resolution - 1)), 1, resolution - 2);
        int iy = Mathf.Clamp(Mathf.RoundToInt(uvw.y * (resolution - 1)), 1, resolution - 2);
        int iz = Mathf.Clamp(Mathf.RoundToInt(uvw.z * (resolution - 1)), 1, resolution - 2);

        distance = distances[ix, iy, iz];

        float dx = distances[ix + 1, iy, iz] - distances[ix - 1, iy, iz];
        float dy = distances[ix, iy + 1, iz] - distances[ix, iy - 1, iz];
        float dz = distances[ix, iy, iz + 1] - distances[ix, iy, iz - 1];

        gradient = new Vector3(dx, dy, dz);
        if (gradient.sqrMagnitude > 1e-6f)
            gradient.Normalize();
        else
            gradient = Vector3.forward;
    }
}

/// <summary>
/// Solves bone local rotations for a hair chain given a 2D (X, Z) grid offset and optional torso SDF collision.
/// </summary>
public static class HairCurveSolver
{
    /// <summary>
    /// Collects linear bone chain from a root bone, excluding the last <paramref name="excludeTipBones"/> bones.
    /// </summary>
    public static List<Transform> CollectBoneChain(Transform root, int excludeTipBones)
    {
        List<Transform> chain = new List<Transform>();
        Transform current = root;
        while (current != null)
        {
            chain.Add(current);
            current = current.childCount > 0 ? current.GetChild(0) : null;
        }

        int removeCount = Mathf.Clamp(excludeTipBones, 0, Mathf.Max(0, chain.Count - 1));
        if (removeCount > 0)
            chain.RemoveRange(chain.Count - removeCount, removeCount);

        return chain;
    }

    /// <summary>
    /// Solves local rotations for each bone in <paramref name="chain"/> for a given normalized (x, z) offset in [-1, 1],
    /// applying torso SDF push-out per joint.
    /// </summary>
    public static Quaternion[] SolveChainRotations(
        Transform avatarRoot,
        List<Transform> chain,
        Vector2 normalizedXZ,
        float maxDisplacement,
        TorsoSdfVolume torsoSdf,
        float clearanceMargin)
    {
        int count = chain.Count;
        Quaternion[] result = new Quaternion[count];
        for (int i = 0; i < count; i++)
            result[i] = chain[i].localRotation;

        if (count < 2)
            return result;

        // Build avatar-local joint positions from rest pose
        Vector3[] positions = new Vector3[count];
        float[] lengths = new float[count - 1];
        for (int i = 0; i < count; i++)
        {
            positions[i] = avatarRoot.InverseTransformPoint(chain[i].position);
            if (i > 0)
                lengths[i - 1] = Vector3.Distance(positions[i - 1], positions[i]);
        }

        Vector3 offset = new Vector3(normalizedXZ.x * maxDisplacement, 0f, normalizedXZ.y * maxDisplacement);

        // Apply smooth curve displacement along the chain toward the endpoint
        for (int i = 1; i < count; i++)
        {
            float t = i / (float)(count - 1);
            positions[i] += offset * (t * t);
        }

        // Enforce segment lengths & torso SDF collision between root and ending bone
        for (int iter = 0; iter < 4; iter++)
        {
            for (int i = 1; i < count; i++)
            {
                Vector3 dir = positions[i] - positions[i - 1];
                if (dir.sqrMagnitude > 1e-6f)
                    positions[i] = positions[i - 1] + dir.normalized * lengths[i - 1];

                if (torsoSdf != null)
                {
                    // Push joint out of torso
                    torsoSdf.SampleDistanceAndGradient(positions[i], out float dist, out Vector3 grad);
                    if (dist < clearanceMargin)
                    {
                        positions[i] += grad * (clearanceMargin - dist);
                    }

                    // Push segment midpoint out so long bones wrap around instead of cutting through
                    Vector3 mid = (positions[i - 1] + positions[i]) * 0.5f;
                    torsoSdf.SampleDistanceAndGradient(mid, out float midDist, out Vector3 midGrad);
                    if (midDist < clearanceMargin)
                    {
                        Vector3 push = midGrad * (clearanceMargin - midDist);
                        positions[i] += push;
                        if (i - 1 > 0)
                            positions[i - 1] += push * 0.5f;
                    }

                    dir = positions[i] - positions[i - 1];
                    if (dir.sqrMagnitude > 1e-6f)
                        positions[i] = positions[i - 1] + dir.normalized * lengths[i - 1];
                }
            }
        }

        // Convert solved joint positions back to local rotations
        Quaternion parentWorldRot = chain[0].parent != null ? chain[0].parent.rotation : Quaternion.identity;
        for (int i = 0; i < count - 1; i++)
        {
            Vector3 restDirWorld = (chain[i + 1].position - chain[i].position).normalized;
            Vector3 solvedDirWorld = (avatarRoot.TransformPoint(positions[i + 1]) - avatarRoot.TransformPoint(positions[i])).normalized;

            Quaternion deltaWorld = Quaternion.FromToRotation(restDirWorld, solvedDirWorld);
            Quaternion targetWorldRot = deltaWorld * chain[i].rotation;
            result[i] = Quaternion.Inverse(parentWorldRot) * targetWorldRot;
            parentWorldRot = targetWorldRot;
        }

        return result;
    }
}
