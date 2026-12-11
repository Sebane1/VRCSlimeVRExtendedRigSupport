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
    /// Populates a signed distance field from raw mesh geometry (sharedMesh) in avatar-local space
    /// using exact triangle distances and face normals.
    /// </summary>
    public void BakeFromMeshes(Transform avatarRoot, IList<SkinnedMeshRenderer> renderers)
    {
        if (avatarRoot == null || renderers == null || renderers.Count == 0)
            return;

        List<Vector3> triA = new List<Vector3>();
        List<Vector3> triB = new List<Vector3>();
        List<Vector3> triC = new List<Vector3>();
        List<Vector3> triN = new List<Vector3>();

        foreach (var smr in renderers)
        {
            if (smr == null || smr.sharedMesh == null) continue;
            Mesh rawMesh = smr.sharedMesh;
            var verts = rawMesh.vertices;
            var tris = rawMesh.triangles;
            Matrix4x4 localToAvatar = avatarRoot.worldToLocalMatrix * smr.transform.localToWorldMatrix;

            Vector3[] avatarVerts = new Vector3[verts.Length];
            for (int i = 0; i < verts.Length; i++)
                avatarVerts[i] = localToAvatar.MultiplyPoint3x4(verts[i]);

            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                Vector3 a = avatarVerts[tris[i]];
                Vector3 b = avatarVerts[tris[i + 1]];
                Vector3 c = avatarVerts[tris[i + 2]];
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.sqrMagnitude < 1e-10f) continue;

                triA.Add(a);
                triB.Add(b);
                triC.Add(c);
                triN.Add(n.normalized);
            }
        }

        if (triA.Count == 0)
            return;

        // Auto-fit bounds to raw geometry with padding
        bounds = new Bounds(triA[0], Vector3.zero);
        for (int i = 0; i < triA.Count; i++)
        {
            bounds.Encapsulate(triA[i]);
            bounds.Encapsulate(triB[i]);
            bounds.Encapsulate(triC[i]);
        }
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
                    int nearestTri = 0;
                    Vector3 nearestPt = p;

                    for (int i = 0; i < triA.Count; i++)
                    {
                        Vector3 cp = ClosestPointOnTriangle(p, triA[i], triB[i], triC[i]);
                        float dSq = (p - cp).sqrMagnitude;
                        if (dSq < minDistSq)
                        {
                            minDistSq = dSq;
                            nearestTri = i;
                            nearestPt = cp;
                        }
                    }

                    float dist = Mathf.Sqrt(minDistSq);
                    float sign = Vector3.Dot(p - nearestPt, triN[nearestTri]) < 0f ? -1f : 1f;
                    distances[x, y, z] = dist * sign;
                }
            }
        }
    }

    private static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a;
        Vector3 ac = c - a;
        Vector3 ap = p - a;

        float d1 = Vector3.Dot(ab, ap);
        float d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return a;

        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp);
        float d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return b;

        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f)
        {
            float v = d1 / (d1 - d3);
            return a + v * ab;
        }

        Vector3 cp = p - c;
        float d5 = Vector3.Dot(ab, cp);
        float d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) return c;

        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f)
        {
            float w = d2 / (d2 - d6);
            return a + w * ac;
        }

        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
        {
            float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return b + w * (c - b);
        }

        float denom = 1f / (va + vb + vc);
        float v2 = vb * denom;
        float w2 = vc * denom;
        return a + ab * v2 + ac * w2;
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
    /// Solves local rotations for each bone in <paramref name="chain"/> for a given normalized (x, y, z) rotation in [-1, 1]
    /// mapped to [-90, 90] degrees around the root bone, applying torso SDF push-out per joint.
    /// </summary>
    public static Quaternion[] SolveChainRotations(
        Transform avatarRoot,
        List<Transform> chain,
        Vector3 normalizedXYZ,
        TorsoSdfVolume torsoSdf,
        float clearanceMargin)
    {
        const float MaxRotationDegrees = 90f;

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

        // Rotate the chain around the root bone in avatar-local space (-90 to 90 degrees on X, Y, Z)
        Quaternion rootDeltaRot = Quaternion.Euler(
            normalizedXYZ.x * MaxRotationDegrees,
            normalizedXYZ.y * MaxRotationDegrees,
            normalizedXYZ.z * MaxRotationDegrees);

        Vector3 rootPos = positions[0];
        for (int i = 1; i < count; i++)
        {
            positions[i] = rootPos + rootDeltaRot * (positions[i] - rootPos);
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
