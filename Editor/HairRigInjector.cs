
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

public class HairRigInjector : EditorWindow
{
    private const int GridSize = 15;
    private const int GridCenter = 7;
    private const int HeadYawSampleCount = 9;
    private const string SharedHeadYawParameter = "Head_Y";

    private GameObject avatarRoot;
    private AnimatorController targetController;
    private VRCExpressionParameters selectedExpParams;
    private string clipOutputFolder = "Assets/Animations/HairTracking";

    private float clearanceMargin = 0.02f;
    private bool bakeTorsoCollision = true;
    private List<SkinnedMeshRenderer> torsoRenderers =
        new List<SkinnedMeshRenderer>();

    private readonly HairSectionConfig[] sections =
    {
        new HairSectionConfig { sectionName = "Hair_Center" },
        new HairSectionConfig { sectionName = "Hair_Left" },
        new HairSectionConfig { sectionName = "Hair_Right" }
    };

    private Vector2 scroll;
    private bool useOSCSmoothPath;

    private const string PrefPrefix = "VRCSlimeVRHairRigSupport_";

    [MenuItem("Tools/Hair Rig/Add Precomputed Hair Rig")]
    public static void Open()
    {
        GetWindow<HairRigInjector>("Precomputed Hair Rig");
    }

    private void OnEnable()
    {
        useOSCSmoothPath = EditorPrefs.GetBool(
            PrefPrefix + "UseOSCSmooth", false);

        clipOutputFolder = EditorPrefs.GetString(
            PrefPrefix + "ClipOutputFolder",
            "Assets/Animations/HairTracking");

        clearanceMargin = EditorPrefs.GetFloat(
            PrefPrefix + "ClearanceMargin", 0.02f);

        bakeTorsoCollision = EditorPrefs.GetBool(
            PrefPrefix + "BakeTorsoCollision", true);

        avatarRoot = LoadObject<GameObject>(
            PrefPrefix + "AvatarRoot");

        targetController = LoadObject<AnimatorController>(
            PrefPrefix + "TargetController");

        selectedExpParams = LoadObject<VRCExpressionParameters>(
            PrefPrefix + "ExpressionParameters");

        torsoRenderers = LoadObjectList<SkinnedMeshRenderer>(
            PrefPrefix + "TorsoRenderers");

        for (int i = 0; i < sections.Length; i++)
        {
            string p = $"{PrefPrefix}Sec{i}_";

            sections[i].excludeTipBones = EditorPrefs.GetInt(
                p + "ExcludeTips",
                sections[i].excludeTipBones);

            sections[i].rootBones = LoadObjectList<Transform>(
                p + "RootBones");
        }
    }

    private void OnDisable()
    {
        EditorPrefs.SetBool(
            PrefPrefix + "UseOSCSmooth", useOSCSmoothPath);

        EditorPrefs.SetString(
            PrefPrefix + "ClipOutputFolder", clipOutputFolder);

        EditorPrefs.SetFloat(
            PrefPrefix + "ClearanceMargin", clearanceMargin);

        EditorPrefs.SetBool(
            PrefPrefix + "BakeTorsoCollision", bakeTorsoCollision);

        SaveObject(PrefPrefix + "AvatarRoot", avatarRoot);
        SaveObject(PrefPrefix + "TargetController", targetController);
        SaveObject(PrefPrefix + "ExpressionParameters", selectedExpParams);

        SaveObjectList(PrefPrefix + "TorsoRenderers", torsoRenderers);

        for (int i = 0; i < sections.Length; i++)
        {
            string p = $"{PrefPrefix}Sec{i}_";

            EditorPrefs.SetInt(
                p + "ExcludeTips",
                sections[i].excludeTipBones);

            SaveObjectList(p + "RootBones", sections[i].rootBones);
        }
    }

    private static void SaveObject(string key, Object obj)
    {
        EditorPrefs.SetString(
            key,
            obj != null
                ? GlobalObjectId.GetGlobalObjectIdSlow(obj).ToString()
                : string.Empty);
    }

    private static T LoadObject<T>(string key) where T : Object
    {
        string raw = EditorPrefs.GetString(key, string.Empty);

        if (!string.IsNullOrEmpty(raw) &&
            GlobalObjectId.TryParse(raw, out GlobalObjectId id))
        {
            return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as T;
        }

        return null;
    }

    private static void SaveObjectList<T>(
        string key, List<T> list) where T : Object
    {
        var ids = new List<string>(list.Count);

        foreach (var item in list)
        {
            ids.Add(
                item != null
                    ? GlobalObjectId.GetGlobalObjectIdSlow(item).ToString()
                    : string.Empty);
        }

        EditorPrefs.SetString(key, string.Join("|", ids));
    }

    private static List<T> LoadObjectList<T>(string key) where T : Object
    {
        var result = new List<T>();

        string raw = EditorPrefs.GetString(key, string.Empty);

        if (string.IsNullOrEmpty(raw))
            return result;

        foreach (string part in raw.Split('|'))
        {
            if (!string.IsNullOrEmpty(part) &&
                GlobalObjectId.TryParse(part, out GlobalObjectId id))
            {
                if (GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) is T obj)
                    result.Add(obj);
            }
        }

        return result;
    }

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.LabelField(
            "Precomputed Hair Rig Configurator",
            EditorStyles.boldLabel);

        EditorGUILayout.LabelField(
            $"Shared head yaw parameter: {SharedHeadYawParameter} (-1 to 1 = -90° to 90°)",
            EditorStyles.miniLabel);

        EditorGUILayout.Space();

        avatarRoot = (GameObject)EditorGUILayout.ObjectField(
            "Avatar Root", avatarRoot, typeof(GameObject), true);

        selectedExpParams = (VRCExpressionParameters)EditorGUILayout.ObjectField(
            "VRC Expression Parameters",
            selectedExpParams,
            typeof(VRCExpressionParameters),
            false);

        targetController = (AnimatorController)EditorGUILayout.ObjectField(
            "FX Animator Controller",
            targetController,
            typeof(AnimatorController),
            false);

        clipOutputFolder = EditorGUILayout.TextField(
            "Clip Output Folder", clipOutputFolder);

        EditorGUILayout.Space();

        useOSCSmoothPath = EditorGUILayout.Toggle(
            "Uses OSC Smooth", useOSCSmoothPath);

        bakeTorsoCollision = EditorGUILayout.Toggle(
            "Bake Torso SDF Collision", bakeTorsoCollision);

        if (bakeTorsoCollision)
        {
            clearanceMargin = EditorGUILayout.Slider(
                "Clearance Margin (m)",
                clearanceMargin,
                0.005f,
                0.1f);

            DrawTorsoRenderersUI();
        }

        EditorGUILayout.Space();

        for (int s = 0; s < sections.Length; s++)
        {
            DrawSectionUI(sections[s], s + 1);
            EditorGUILayout.Space();
        }

        GUI.enabled =
            avatarRoot != null &&
            targetController != null &&
            selectedExpParams != null;

        if (GUILayout.Button(
            "Bake & Inject Hair Rig",
            GUILayout.Height(32)))
        {
            BakeAndInject();
        }

        GUI.enabled = true;

        EditorGUILayout.EndScrollView();
    }

    private void DrawTorsoRenderersUI()
    {
        EditorGUILayout.BeginVertical("box");

        EditorGUILayout.LabelField(
            "Torso Collision Meshes",
            EditorStyles.miniBoldLabel);

        for (int i = 0; i < torsoRenderers.Count; i++)
        {
            EditorGUILayout.BeginHorizontal();

            torsoRenderers[i] = (SkinnedMeshRenderer)EditorGUILayout.ObjectField(
                $"Mesh {i + 1}",
                torsoRenderers[i],
                typeof(SkinnedMeshRenderer),
                true);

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

        EditorGUILayout.LabelField(
            $"{section.sectionName} (2 OSC Params: {section.sectionName}_X, {section.sectionName}_Z)",
            EditorStyles.boldLabel);

        section.excludeTipBones = EditorGUILayout.IntField(
            "Exclude Tip Bones (PhysBones)",
            section.excludeTipBones);

        EditorGUILayout.LabelField(
            "Root Bones (shared section data, per-chain collision):",
            EditorStyles.miniBoldLabel);

        for (int i = 0; i < section.rootBones.Count; i++)
        {
            EditorGUILayout.BeginHorizontal();

            section.rootBones[i] = (Transform)EditorGUILayout.ObjectField(
                $"Root {i + 1}",
                section.rootBones[i],
                typeof(Transform),
                true);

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
        {
            Directory.CreateDirectory(clipOutputFolder);
            AssetDatabase.Refresh();
        }

        CleanupOldHairLayers();

        EnsureAnimatorFloatParam(SharedHeadYawParameter);

        EditorUtility.SetDirty(targetController);
        AssetDatabase.SaveAssets();

        VRCExpressionUtility.AddMissingParameter(
            selectedExpParams,
            SharedHeadYawParameter,
            VRCExpressionParameters.ValueType.Float,
            saved: false,
            defaultValue: 0f,
            networkSynced: true);

        TorsoSdfVolume torsoSdf = null;

        if (bakeTorsoCollision && torsoRenderers.Count > 0)
        {
            Bounds torsoBounds = new Bounds(
                new Vector3(0f, 1.1f, 0f),
                new Vector3(0.8f, 1.0f, 0.6f));

            torsoSdf = new TorsoSdfVolume(torsoBounds, 48);

            torsoSdf.BakeFromMeshes(
                avatarRoot.transform,
                torsoRenderers);
        }

        foreach (var section in sections)
        {
            if (section.rootBones.Count == 0)
                continue;

            RegisterSectionParameters(section.sectionName);

            BuildSectionLayer(section, torsoSdf);
        }

        EditorUtility.SetDirty(targetController);
        EditorUtility.SetDirty(selectedExpParams);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        EditorUtility.DisplayDialog(
            "Hair Rig Injector",
            "Precomputed Hair Rig baked and injected successfully.",
            "OK");
    }

    private void RegisterSectionParameters(string sectionName)
    {
        string[] paramNames =
        {
            $"{sectionName}_X",
            $"{sectionName}_Z"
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
            if (p.name == paramName)
                return;
        }

        targetController.AddParameter(
            paramName,
            AnimatorControllerParameterType.Float);

        EditorUtility.SetDirty(targetController);

        Debug.Log(
            $"Added Animator float parameter '{paramName}' to '{targetController.name}'.",
            targetController);
    }

    private static int QuantizedIndexToWireCode(int quantizedIndex)
    {
        return 0;
    }

    private static string GetMotionParameter(
        string logicalParameter,
        bool useOSCSmoothPath)
    {
        return useOSCSmoothPath
            ? "OSCm/Proxy/" + logicalParameter
            : logicalParameter;
    }

    private void BuildSectionLayer(
        HairSectionConfig section,
        TorsoSdfVolume torsoSdf)
    {
        string layerName = section.sectionName;

        string paramX = $"{section.sectionName}_X";
        string paramZ = $"{section.sectionName}_Z";

        string resolvedHeadYawParam =
            GetMotionParameter(SharedHeadYawParameter, useOSCSmoothPath);

        string resolvedParamX =
            GetMotionParameter(paramX, useOSCSmoothPath);

        string resolvedParamZ =
            GetMotionParameter(paramZ, useOSCSmoothPath);

        var headYawTree = new BlendTree
        {
            name = layerName,
            blendType = BlendTreeType.Simple1D,
            blendParameter = resolvedHeadYawParam,
            useAutomaticThresholds = false
        };

        List<List<Transform>> chains = new List<List<Transform>>();

        foreach (var root in section.rootBones)
        {
            if (root != null)
            {
                chains.Add(
                    HairCurveSolver.CollectBoneChain(
                        root,
                        section.excludeTipBones));
            }
        }

        for (int iy = 0; iy < HeadYawSampleCount; iy++)
        {
            float ny =
                (iy / (float)(HeadYawSampleCount - 1)) * 2f - 1f;

            var xzTree = new BlendTree
            {
                name = $"{layerName}_HeadYaw_{iy}",
                blendType = BlendTreeType.FreeformCartesian2D,
                blendParameter = resolvedParamX,
                blendParameterY = resolvedParamZ,
                useAutomaticThresholds = false
            };

            for (int ix = 0; ix < GridSize; ix++)
            {
                float nx = (ix - GridCenter) / (float)GridCenter;

                for (int iz = 0; iz < GridSize; iz++)
                {
                    float nz = (iz - GridCenter) / (float)GridCenter;

                    AnimationClip clip = GenerateGridClip(
                        section,
                        chains,
                        nx,
                        ny,
                        nz,
                        iy,
                        ix,
                        iz,
                        torsoSdf);

                    xzTree.AddChild(
                        clip,
                        new Vector2(nx, nz));
                }
            }

            AssetDatabase.AddObjectToAsset(
                xzTree,
                targetController);

            headYawTree.AddChild(xzTree, ny);
        }

        AssetDatabase.AddObjectToAsset(
            headYawTree,
            targetController);

        var layer = new AnimatorControllerLayer
        {
            name = layerName,
            defaultWeight = 1f,
            stateMachine = new AnimatorStateMachine
            {
                name = layerName
            }
        };

        AssetDatabase.AddObjectToAsset(
            layer.stateMachine,
            targetController);

        var state = layer.stateMachine.AddState(layerName);

        state.motion = headYawTree;

        targetController.AddLayer(layer);
    }

    private void CleanupOldHairLayers()
    {
        HashSet<string> hairLayerNames = new HashSet<string>();

        foreach (var section in sections)
        {
            hairLayerNames.Add(section.sectionName);
        }

        for (int i = targetController.layers.Length - 1; i >= 0; i--)
        {
            var layer = targetController.layers[i];

            if (hairLayerNames.Contains(layer.name))
            {
                Debug.Log(
                    $"Removing previous hair layer: {layer.name}",
                    targetController);

                targetController.RemoveLayer(i);
            }
        }

        string controllerPath =
            AssetDatabase.GetAssetPath(targetController);

        Object[] subAssets =
            AssetDatabase.LoadAllAssetsAtPath(controllerPath);

        foreach (Object asset in subAssets)
        {
            if (asset == null || asset == targetController)
                continue;

            if (asset is BlendTree blendTree)
            {
                bool isHairTree = false;

                foreach (string sectionName in hairLayerNames)
                {
                    if (blendTree.name == sectionName ||
                        blendTree.name.StartsWith(sectionName + "_"))
                    {
                        isHairTree = true;
                        break;
                    }
                }

                if (isHairTree)
                {
                    Debug.Log(
                        $"Removing orphaned hair BlendTree: {blendTree.name}",
                        targetController);

                    Object.DestroyImmediate(blendTree, true);
                }
            }

            else if (asset is AnimatorStateMachine stateMachine)
            {
                if (hairLayerNames.Contains(stateMachine.name))
                {
                    Debug.Log(
                        $"Removing orphaned hair StateMachine: {stateMachine.name}",
                        targetController);

                    Object.DestroyImmediate(stateMachine, true);
                }
            }
        }

        EditorUtility.SetDirty(targetController);
        AssetDatabase.SaveAssets();
    }

    private AnimationClip GenerateGridClip(
        HairSectionConfig section,
        List<List<Transform>> chains,
        float nx,
        float ny,
        float nz,
        int iy,
        int ix,
        int iz,
        TorsoSdfVolume torsoSdf)
    {
        string clipPath = Path.Combine(
            clipOutputFolder,
            $"{section.sectionName}_y{iy}_{ix}_{iz}.anim"
        ).Replace('\\', '/');

        AnimationClip clip = new AnimationClip();

        Vector3 normalizedXYZ = new Vector3(nx, ny, nz);

        foreach (var chain in chains)
        {
            Quaternion[] rotations =
                HairCurveSolver.SolveChainRotations(
                    avatarRoot.transform,
                    chain,
                    normalizedXYZ,
                    torsoSdf,
                    clearanceMargin);

            for (int i = 0; i < chain.Count - 1; i++)
            {
                string relPath =
                    AnimationUtility.CalculateTransformPath(
                        chain[i],
                        avatarRoot.transform);

                Quaternion r = rotations[i];

                clip.SetCurve(
                    relPath,
                    typeof(Transform),
                    "localRotation.x",
                    AnimationCurve.Constant(0f, 0f, r.x));

                clip.SetCurve(
                    relPath,
                    typeof(Transform),
                    "localRotation.y",
                    AnimationCurve.Constant(0f, 0f, r.y));

                clip.SetCurve(
                    relPath,
                    typeof(Transform),
                    "localRotation.z",
                    AnimationCurve.Constant(0f, 0f, r.z));

                clip.SetCurve(
                    relPath,
                    typeof(Transform),
                    "localRotation.w",
                    AnimationCurve.Constant(0f, 0f, r.w));
            }
        }
        AnimationClip existingClip =
            AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);

        if (existingClip != null)
        {
            EditorUtility.CopySerialized(clip, existingClip);

            EditorUtility.SetDirty(existingClip);

            Object.DestroyImmediate(clip);

            return existingClip;
        }

        AssetDatabase.CreateAsset(clip, clipPath);

        return clip;
    }
}
