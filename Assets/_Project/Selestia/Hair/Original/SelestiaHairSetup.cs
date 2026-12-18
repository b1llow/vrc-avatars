using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;

public static class SelestiaHairSetup
{
    internal const string ScenePath = SelestiaPaths.MainScene;
    internal const string Folder = SelestiaPaths.Hair + "/Original";
    internal const string Feature = "Selestia Hair";
    internal const string SelectionLayer = SelestiaLogicMotions.HairSelectionLayer;
    internal const string Request = "SH_Select";
    internal const string Lavender = "SH_Lavender";
    internal const string MenuName = "头发";
    internal const string IconLabel = "\u200B";
    internal const string MaterialSlot = "m_Materials.Array.data[0]";
    internal const string SelectOriginal = "Select Original";
    internal const string SelectLavender = "Select Lavender";
    internal const string ColorName = "Rose and Periwinkle";
    internal const string StreakMask = ColorName + " Mask.png";
    internal const string Headband = "Selestia_hair_acc";

    private static readonly string[] HairMeshes =
    {
        "Selestia_hair_atama", "Selestia_hair_back_short", "Selestia_hair_back_long",
        "Selestia_hair_bang", "Selestia_hair_side", "Selestia_hair_tail"
    };

    // Resolving can run before NDMF removes EditorOnly roots. Inactive styles are still wearable.
    internal static bool IncludesHairstyle(Transform avatar, string name)
    {
        var style = avatar.Find(name);
        return style && !style.CompareTag("EditorOnly");
    }

    [MenuItem("Selestia/Hair/Install and Render Previews")]
    public static void Install()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Hair setup needs Edit Mode.");

        var avatar = OpenAvatar();
        string prefabPath = AssetPath(Feature + ".prefab");
        var instance = avatar.transform.Find(Feature);
        if (instance != null && PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(instance.gameObject) != prefabPath)
            throw new InvalidOperationException($"The name {Feature} is already in use under Selestia.");
        if (instance == null && avatar.gameObject.scene.isDirty)
            throw new InvalidOperationException("Save the open Selestia scene before first attaching the hair prefab.");

        var hair = GetHairRenderers(avatar.gameObject);
        var source = hair[0].sharedMaterial;
        if (!source.HasProperty("_MainGradationTex"))
            throw new InvalidOperationException("The original hair needs a lilToon material with gradation support.");

        ProjectPaths.EnsureFolder(Folder);

        var color = CreateHairMaterial(source);
        var originalClip = StyleClip(avatar.transform, hair, hair.Select(renderer => renderer.sharedMaterial).ToArray(), "Original Hair");
        var recolorClip = StyleClip(avatar.transform, hair, Enumerable.Repeat(color, hair.Length).ToArray(), ColorName + " Hair");
        var controller = GetController(originalClip, recolorClip);
        SelestiaLogicMotions.Repair(controller);

        var icons = RenderIcons(avatar.gameObject, color);
        var menu = GetMenu("Hair Choices");
        menu.controls = new List<Control> { Choice(icons[0], 1), Choice(icons[1], 2) };
        var entry = GetMenu("Hair Entry");
        entry.controls = new List<Control>
        {
            new Control { name = MenuName, type = Control.ControlType.SubMenu, icon = icons[0], subMenu = menu }
        };
        EditorUtility.SetDirty(menu);
        EditorUtility.SetDirty(entry);

        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        if (prefab == null)
            prefab = CreatePrefab(prefabPath, entry, controller);
        AssetDatabase.SaveAssets();

        if (instance == null)
        {
            PrefabUtility.InstantiatePrefab(prefab, avatar.transform);
            var scene = avatar.gameObject.scene;
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene))
                throw new IOException("Could not save the Selestia scene with the hair prefab.");
        }
        Debug.Log("SELESTIA_HAIR_INSTALLED");
    }

    internal static VRCAvatarDescriptor OpenAvatar()
    {
        var scene = SceneManager.GetSceneByPath(ScenePath);
        if (!scene.isLoaded)
        {
            if (Enumerable.Range(0, SceneManager.sceneCount).Any(i => SceneManager.GetSceneAt(i).isDirty))
                throw new InvalidOperationException("Save the open scenes before opening Selestia.");
            scene = EditorSceneManager.OpenScene(ScenePath);
        }
        return scene.GetRootGameObjects().Single(root => root.name == "Selestia").GetComponent<VRCAvatarDescriptor>();
    }

    internal static SkinnedMeshRenderer[] GetHairRenderers(GameObject avatar)
    {
        var renderers = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var hair = HairMeshes.Select(name => renderers.Single(renderer => renderer.name == name)).ToArray();
        if (hair.Any(renderer => renderer.sharedMaterials.Length != 1 || renderer.sharedMaterial == null))
            throw new InvalidOperationException("Expected one assigned material slot on each of Selestia's six hair meshes.");
        return hair;
    }

    internal static string AssetPath(string name) => Folder + "/" + name;

    private static Material CreateHairMaterial(Material source)
    {
        string maskPath = AssetPath(StreakMask);
        if (!(AssetImporter.GetAtPath(maskPath) is TextureImporter importer))
            throw new FileNotFoundException("Missing the periwinkle gradient mask.", maskPath);
        if (importer.sRGBTexture || importer.wrapMode != TextureWrapMode.Clamp)
        {
            importer.sRGBTexture = false;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.SaveAndReimport();
        }

        string mapPath = AssetPath("Rose Base Gradient.asset");
        var map = AssetDatabase.LoadAssetAtPath<Texture2D>(mapPath);
        if (map == null)
        {
            map = new Texture2D(256, 1, TextureFormat.RGBA32, false);
            AssetDatabase.CreateAsset(map, mapPath);
        }
        map.name = "Rose Base Gradient";
        map.filterMode = FilterMode.Bilinear;
        map.wrapMode = TextureWrapMode.Clamp;

        var colors = new[] { HexColor("#9E5675"), HexColor("#C47799"), HexColor("#E8A2BF"), HexColor("#F7B7D5") };
        var positions = new[] { 0f, 0.54f, 0.86f, 1f };
        var pixels = new Color[map.width];
        int segment = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            float t = i / (float)(pixels.Length - 1);
            if (t > positions[segment + 1]) segment++;
            pixels[i] = Color.Lerp(colors[segment], colors[segment + 1],
                Mathf.InverseLerp(positions[segment], positions[segment + 1], t));
        }
        map.SetPixels(pixels);
        map.Apply(false);
        EditorUtility.SetDirty(map);

        string materialPath = AssetPath(ColorName + ".mat");
        var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
        if (material == null)
        {
            material = new Material(source);
            AssetDatabase.CreateAsset(material, materialPath);
        }
        material.name = ColorName;
        material.CopyPropertiesFromMaterial(source);
        material.SetVector("_MainTexHSVG", new Vector4(0f, 0f, 1f, 1f));
        material.SetFloat("_MainGradationStrength", 1f);
        material.SetTexture("_MainGradationTex", map);
        material.SetColor("_ShadowColor", HexColor("#DFC0D8"));
        material.SetColor("_OutlineColor", HexColor("#AB7595"));
        Color rim = HexColor("#DCE1FF");
        rim.a = 0.21f;
        material.SetColor("_RimColor", rim);
        material.SetFloat("_UseMain2ndTex", 1f);
        material.SetTexture("_Main2ndTex", source.GetTexture("_MainTex"));
        material.SetTexture("_Main2ndBlendMask", AssetDatabase.LoadAssetAtPath<Texture2D>(maskPath));
        material.SetColor("_Color2nd", new Color(0.80f, 0.895f, 1.12f, 1f));
        material.SetFloat("_Main2ndTexAlphaMode", 0f);
        EditorUtility.SetDirty(material);
        return material;
    }

    private static Color HexColor(string value)
    {
        if (!ColorUtility.TryParseHtmlString(value, out var color))
            throw new ArgumentException("Invalid hair palette color: " + value);
        return color;
    }

    private static AnimationClip StyleClip(Transform root, SkinnedMeshRenderer[] hair, Material[] materials, string name)
    {
        string path = AssetPath(name + ".anim");
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (clip == null)
        {
            clip = new AnimationClip { name = name, frameRate = 60f };
            AssetDatabase.CreateAsset(clip, path);
        }
        clip.name = name;
        clip.ClearCurves();
        for (int i = 0; i < hair.Length; i++)
        {
            string rendererPath = AnimationUtility.CalculateTransformPath(hair[i].transform, root);
            var binding = EditorCurveBinding.PPtrCurve(rendererPath, typeof(SkinnedMeshRenderer), MaterialSlot);
            AnimationUtility.SetObjectReferenceCurve(clip, binding, new[]
            {
                new ObjectReferenceKeyframe { time = 0f, value = materials[i] },
                new ObjectReferenceKeyframe { time = 1f / 60f, value = materials[i] }
            });
        }
        EditorUtility.SetDirty(clip);
        return clip;
    }

    private static AnimatorController GetController(AnimationClip original, AnimationClip recolor)
    {
        string path = AssetPath(Feature + ".controller");
        var fx = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        if (fx != null)
        {
            var colorLayer = fx.layers.Single(layer => layer.name == Feature).stateMachine;
            var current = colorLayer.states.Single(state => state.state != colorLayer.defaultState).state;
            current.name = ColorName;
            current.motion = recolor;
            colorLayer.defaultState.motion = original;
            EditorUtility.SetDirty(current);
            EditorUtility.SetDirty(colorLayer.defaultState);
            return fx;
        }

        fx = AnimatorController.CreateAnimatorControllerAtPath(path);
        AnimatorBuildUtility.EnsureParameter(fx, Lavender, AnimatorControllerParameterType.Bool);
        AnimatorBuildUtility.EnsureParameter(fx, Request, AnimatorControllerParameterType.Int);
        AnimatorBuildUtility.EnsureParameter(fx, AnimatorBuildUtility.IsLocal, AnimatorControllerParameterType.Bool);

        var colors = AnimatorBuildUtility.UseBaseLayer(fx, Feature);
        var stock = AnimatorBuildUtility.AddState(colors, "Original", original);
        colors.defaultState = stock;
        var dyed = AnimatorBuildUtility.AddState(colors, ColorName, recolor);
        AnimatorBuildUtility.When(stock.AddTransition(dyed), AnimatorConditionMode.If, 0, Lavender);
        AnimatorBuildUtility.When(dyed.AddTransition(stock), AnimatorConditionMode.IfNot, 0, Lavender);

        // The stock choices are Buttons on the transient request. Each sets the saved color choice and clears the request.
        var choices = AnimatorBuildUtility.AddLayer(fx, SelectionLayer);
        var idle = AnimatorBuildUtility.AddState(choices, "Wait for selection");
        choices.defaultState = idle;
        AddSelection(choices, idle, SelectOriginal, 1, false);
        AddSelection(choices, idle, SelectLavender, 2, true);
        EditorUtility.SetDirty(fx);
        return fx;
    }

    private static void AddSelection(AnimatorStateMachine choices, AnimatorState idle, string name, int request, bool useLavender) =>
        AnimatorBuildUtility.AddSelectionChoice(choices, idle, name, Request, request,
            new[] { AnimatorBuildUtility.Set(Lavender, useLavender ? 1 : 0), AnimatorBuildUtility.Set(Request, 0) });

    private static Texture2D[] RenderIcons(GameObject avatar, Material color)
    {
        var stage = EditorSceneManager.NewPreviewScene();
        byte[] original;
        byte[] recolor;
        try
        {
            var clone = CreatePreviewAvatar(avatar, stage);
            clone.transform.Find(Headband).gameObject.SetActive(false);
            original = AvatarPreviewCapture.CaptureHairIcon(clone);
            foreach (var renderer in GetHairRenderers(clone)) renderer.sharedMaterial = color;
            recolor = AvatarPreviewCapture.CaptureHairIcon(clone);
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(stage);
        }
        return new[] { ImportIcon("Original", original), ImportIcon(ColorName, recolor) };
    }

    private static GameObject CreatePreviewAvatar(GameObject avatar, Scene stage)
    {
        var clone = Object.Instantiate(avatar, new InstantiateParameters { scene = stage });
        foreach (var child in clone.GetComponentsInChildren<Transform>(true))
        {
            if (child.name == "SELESTIA_halo_root" || child.name == "Dynamic expression")
                child.gameObject.SetActive(false);
        }

        var animator = clone.GetComponent<Animator>();
        LowerArm(animator, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm);
        LowerArm(animator, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm);
        return clone;
    }

    private static void LowerArm(Animator animator, HumanBodyBones upper, HumanBodyBones lower)
    {
        var shoulder = animator.GetBoneTransform(upper);
        var elbow = animator.GetBoneTransform(lower);
        var across = elbow.position - shoulder.position;
        var up = animator.transform.up;
        var down = -up + 0.2f * Vector3.ProjectOnPlane(across, up).normalized;
        shoulder.rotation = Quaternion.FromToRotation(across, down) * shoulder.rotation;
    }

    // Name is relative to the hair folder and has no extension, such as Hush/Beige.
    internal static Texture2D ImportIcon(string name, byte[] png) => AvatarPreviewCapture.ImportMenuIcon(AssetPath(name + ".png"), png);

    private static VRCExpressionsMenu GetMenu(string name) => ModularMenuBuilder.LoadOrCreateMenu(AssetPath(name + ".asset"), false);

    private static Control Choice(Texture2D icon, int choice) => new Control
    {
        name = IconLabel,
        icon = icon,
        type = Control.ControlType.Button,
        parameter = new Control.Parameter { name = Request },
        value = choice
    };

    private static GameObject CreatePrefab(string path, VRCExpressionsMenu entry, AnimatorController controller)
    {
        var stage = EditorSceneManager.NewPreviewScene();
        try
        {
            var root = new GameObject(Feature);
            SceneManager.MoveGameObjectToScene(root, stage);
            root.AddComponent<ModularAvatarMenuInstaller>().menuToAppend = entry;
            root.AddComponent<ModularAvatarParameters>().parameters = new List<ParameterConfig>
            {
                new ParameterConfig { nameOrPrefix = Lavender, syncType = ParameterSyncType.Bool, saved = true, hasExplicitDefaultValue = true },
                new ParameterConfig { nameOrPrefix = Request, syncType = ParameterSyncType.Int, localOnly = true, hasExplicitDefaultValue = true }
            };
            var fx = root.AddComponent<ModularAvatarMergeAnimator>();
            fx.matchAvatarWriteDefaults = true;
            fx.animator = controller;
            fx.pathMode = MergeAnimatorPathMode.Absolute;
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
            if (prefab == null) throw new IOException("Could not save the Selestia hair prefab.");
            return prefab;
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(stage);
        }
    }
}
