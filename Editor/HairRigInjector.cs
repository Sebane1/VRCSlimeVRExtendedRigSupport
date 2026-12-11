using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

/// <summary>
/// EditorWindow for generating precomputed 15x15 (X, Z) hair pose BlendTrees and OSC parameters
/// across 3 hair sections (2 control points each = 12 OSC parameters), with multi-root support
/// and per-chain torso SDF collision avoidance.
/// </summary>
public class HairRigInjector : EditorWindow
{
    private const int GridSize = 15;
    private const int GridCenter = 7;

    private GameObject avatarRoot;
    private AnimatorController targetController;
    private VRCExpressionParameters selectedExpParams;
    private string clipOutputFolder = "Assets/Animations/HairTracking";

    private float clearanceMargin = 0.02f;
    private bool bakeTorsoCollision = true;
    private List<SkinnedMeshRenderer> torsoRenderers = new List<SkinnedMeshRenderer>();

    private readonly HairSectionConfig[] sections = new HairSectionConfig[]
    {
        new HairSectionConfig { sectionName = "HairSec1" },
        new HairSectionConfig { sectionName = "HairSec2" },
        new HairSectionConfig { sectionName = "HairSec3" }
    };

    private Vector2 scroll;

    [MenuItem("Tools/Hair Rig/Add Precomputed Hair Rig")]
    public static void Open()
    {
        GetWindow<HairRigInjector>("Precomputed Hair Rig");
    }

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.LabelField("Precomputed Hair Rig Configurator", EditorStyles.boldLabel);
        EditorGUILayout.Space();

        avatarRoot = (GameObject)EditorGUILayout.ObjectField("Avatar Root", avatarRoot, typeof(GameObject), true);
        selectedExpParams = (VRCExpressionParameters)EditorGUILayout.ObjectField(
            "VRC Expression Parameters", selectedExpParams, typeof(VRCExpressionParameters), false);
        targetController = (AnimatorController)EditorGUILayout.ObjectField(
            "FX Animator Controller", targetController, typeof(AnimatorController), false);
        clipOutputFolder = EditorGUILayout.TextField("Clip Output Folder", clipOutputFolder);

        EditorGUILayout.Space();
        bakeTorsoCollision = EditorGUILayout.Toggle("Bake Torso SDF Collision", bakeTorsoCollision);
        if (bakeTorsoCollision)
        {
            clearanceMargin = EditorGUILayout.Slider("Clearance Margin (m)", clearanceMargin, 0.005f, 0.1f);
            DrawTorsoRenderersUI();
        }

        EditorGUILayout.Space();
        for (int s = 0; s < sections.Length; s++)
        {
            DrawSectionUI(sections[s], s + 1);
            EditorGUILayout.Space();
        }

        GUI.enabled = avatarRoot != null && targetController != null && selectedExpParams != null;
        if (GUILayout.Button("Bake & Inject Hair Rig", GUILayout.Height(32)))
        {
            BakeAndInject();
        }
        GUI.enabled = true;

        EditorGUILayout.EndScrollView();
    }

    private void DrawTorsoRenderersUI()
    {
        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.LabelField("Torso Collision Meshes", EditorStyles.miniBoldLabel);
        for (int i = 0; i < torsoRenderers.Count; i++)
        {
            EditorGUILayout.BeginHorizontal();
            torsoRenderers[i] = (SkinnedMeshRenderer)EditorGUILayout.ObjectField(
                $"Mesh {i + 1}", torsoRenderers[i], typeof(SkinnedMeshRenderer), true);
            if (GUILayout.Button("-", GUILayout.Width(24)))
            {
                torsoRenderers.RemoveAt(i);
                i--;
            }
            EditorGUILayout.EndHorizontal();
        }
        if (GUILayout.Button("+ Add Torso Mesh"))
            torsoRenderers.Add(null);
        EditorGUILayout.EndVertical();
    }

    private void DrawSectionUI(HairSectionConfig section, int index)
    {
        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.LabelField($"Section {index} (4 OSC Params: {section.sectionName}_P1_X/Z, P2_X/Z)", EditorStyles.boldLabel);
        section.sectionName = EditorGUILayout.TextField("Section Name", section.sectionName);
        section.maxDisplacement = EditorGUILayout.Slider("Max Displacement (m)", section.maxDisplacement, 0.05f, 0.6f);
        section.excludeTipBones = EditorGUILayout.IntField("Exclude Tip Bones (PhysBones)", section.excludeTipBones);

        EditorGUILayout.LabelField("Root Bones (shared section data, per-chain collision):", EditorStyles.miniBoldLabel);
        for (int i = 0; i < section.rootBones.Count; i++)
        {
            EditorGUILayout.BeginHorizontal();
            section.rootBones[i] = (Transform)EditorGUILayout.ObjectField(
                $"Root {i + 1}", section.rootBones[i], typeof(Transform), true);
            if (GUILayout.Button("-", GUILayout.Width(24)))
            {
                section.rootBones.RemoveAt(i);
                i--;
            }
            EditorGUILayout.EndHorizontal();
        }
        if (GUILayout.Button("+ Add Root Bone"))
            section.rootBones.Add(null);

        EditorGUILayout.EndVertical();
    }

    private void BakeAndInject()
    {
        if (!Directory.Exists(clipOutputFolder))
            Directory.CreateDirectory(clipOutputFolder);

        TorsoSdfVolume torsoSdf = null;
        if (bakeTorsoCollision && torsoRenderers.Count > 0)
        {
            Bounds torsoBounds = new Bounds(new Vector3(0f, 1.1f, 0f), new Vector3(0.8f, 1.0f, 0.6f));
            torsoSdf = new TorsoSdfVolume(torsoBounds, 32);
            torsoSdf.BakeFromMeshes(avatarRoot.transform, torsoRenderers);
        }

        foreach (var section in sections)
        {
            if (section.rootBones.Count == 0)
                continue;

            RegisterSectionParameters(section.sectionName);
            BuildPointLayer(section, isTipControlPoint: false, torsoSdf);
            BuildPointLayer(section, isTipControlPoint: true, torsoSdf);
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        EditorUtility.DisplayDialog("Hair Rig Injector", "Precomputed Hair Rig baked and injected successfully.", "OK");
    }

    private void RegisterSectionParameters(string sectionName)
    {
        string[] paramNames =
        {
            $"{sectionName}_P1_X", $"{sectionName}_P1_Z",
            $"{sectionName}_P2_X", $"{sectionName}_P2_Z"
        };

        foreach (string pName in paramNames)
        {
            EnsureAnimatorFloatParam(pName);
            VRCExpressionUtility.AddMissingParameter(
                selectedExpParams,
                pName,
                VRCExpressionParameters.ValueType.Float,
                saved: false,
                defaultValue: 0f,
                networkSynced: true);
        }
    }

    private void EnsureAnimatorFloatParam(string paramName)
    {
        foreach (var p in targetController.parameters)
        {
            if (p.name == paramName) return;
        }
        targetController.AddParameter(paramName, AnimatorControllerParameterType.Float);
    }

    private void BuildPointLayer(HairSectionConfig section, bool isTipControlPoint, TorsoSdfVolume torsoSdf)
    {
        string pointTag = isTipControlPoint ? "P2" : "P1";
        string layerName = $"{section.sectionName}_{pointTag}";
        string paramX = $"{section.sectionName}_{pointTag}_X";
        string paramZ = $"{section.sectionName}_{pointTag}_Z";

        var blendTree = new BlendTree
        {
            name = layerName,
            blendType = BlendTreeType.FreeformCartesian2D,
            blendParameter = paramX,
            blendParameterY = paramZ,
            useAutomaticThresholds = false
        };

        // Collect all valid bone chains mapped to this section
        List<List<Transform>> chains = new List<List<Transform>>();
        foreach (var root in section.rootBones)
        {
            if (root != null)
                chains.Add(HairCurveSolver.CollectBoneChain(root, section.excludeTipBones));
        }

        for (int ix = 0; ix < GridSize; ix++)
        {
            float nx = (ix - GridCenter) / (float)GridCenter;
            for (int iz = 0; iz < GridSize; iz++)
            {
                float nz = (iz - GridCenter) / (float)GridCenter;
                AnimationClip clip = GenerateGridClip(section, chains, nx, nz, ix, iz, isTipControlPoint, torsoSdf);
                blendTree.AddChild(clip, new Vector2(nx, nz));
            }
        }

        AssetDatabase.AddObjectToAsset(blendTree, targetController);

        var layer = new AnimatorControllerLayer
        {
            name = layerName,
            defaultWeight = 1f,
            stateMachine = new AnimatorStateMachine { name = layerName }
        };
        AssetDatabase.AddObjectToAsset(layer.stateMachine, targetController);

        var state = layer.stateMachine.AddState(layerName);
        state.motion = blendTree;
        targetController.AddLayer(layer);
    }

    private AnimationClip GenerateGridClip(
        HairSectionConfig section,
        List<List<Transform>> chains,
        float nx,
        float nz,
        int ix,
        int iz,
        bool isTipControlPoint,
        TorsoSdfVolume torsoSdf)
    {
        string pointTag = isTipControlPoint ? "P2" : "P1";
        string clipPath = Path.Combine(clipOutputFolder, $"{section.sectionName}_{pointTag}_{ix}_{iz}.anim");

        AnimationClip clip = new AnimationClip();
        Vector2 normalizedXZ = new Vector2(nx, nz);

        foreach (var chain in chains)
        {
            Quaternion[] rotations = HairCurveSolver.SolveChainRotations(
                avatarRoot.transform,
                chain,
                normalizedXZ,
                section.maxDisplacement,
                isTipControlPoint,
                torsoSdf,
                clearanceMargin);

            for (int i = 0; i < chain.Count - 1; i++)
            {
                string relPath = AnimationUtility.CalculateTransformPath(chain[i], avatarRoot.transform);
                Quaternion r = rotations[i];
                clip.SetCurve(relPath, typeof(Transform), "localRotation.x", AnimationCurve.Constant(0f, 0f, r.x));
                clip.SetCurve(relPath, typeof(Transform), "localRotation.y", AnimationCurve.Constant(0f, 0f, r.y));
                clip.SetCurve(relPath, typeof(Transform), "localRotation.z", AnimationCurve.Constant(0f, 0f, r.z));
                clip.SetCurve(relPath, typeof(Transform), "localRotation.w", AnimationCurve.Constant(0f, 0f, r.w));
            }
        }

        AssetDatabase.CreateAsset(clip, clipPath);
        return clip;
    }
}
