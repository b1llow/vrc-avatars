using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using nadena.dev.modular_avatar.core;

public static class SelestiaWardrobeSetup
{
    const string Wardrobe = SelestiaWardrobe.Folder;
    const string Source = "Assets/SELESTIA/SELESTIA_3.0";
    const string Param = "SS_Outfit";

    [MenuItem("Selestia/Add SuccubusSister")]
    public static void Setup() => SelestiaWardrobe.EditWardrobe(Install);

    private static void Install(GameObject avatar)
    {
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        if (avatar.transform.Find("SuccubusSister") != null)
            throw new Exception("SuccubusSister is already installed; existing customization was preserved.");
        ProjectPaths.EnsureFolder(Wardrobe);
        string controllerPath = Wardrobe + "/SELESTIA_Wardrobe_FX.controller";
        if (!AssetDatabase.CopyAsset(Source + "/Controllers/SELESTIA_FX.controller", controllerPath))
            throw new Exception("Could not create independent wardrobe FX controller.");
        var fx = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
        AnimatorBuildUtility.EnsureParameter(fx, Param, AnimatorControllerParameterType.Int);

        // Each original layer remains the sole owner of its original bindings.
        foreach (var layerName in new[] { "SELESTIA_costume", "Stocking", "Glove", "Top", "Shoes", "Hair acc" })
        {
            var sm = fx.layers.Single(l => l.name == layerName).stateMachine;
            var originalStates = sm.states.Select(s => s.state).ToArray();
            foreach (var transition in sm.anyStateTransitions.Concat(originalStates.SelectMany(s => s.transitions)))
                transition.AddCondition(AnimatorConditionMode.Equals, 0, Param);
            var bindings = originalStates.Select(s => s.motion).OfType<AnimationClip>()
                .SelectMany(AnimationUtility.GetCurveBindings).Distinct().ToArray();
            var hiddenClip = new AnimationClip { name = "SS_" + layerName.Replace(' ', '_') + "_Hidden" };
            foreach (var binding in bindings)
            {
                float value;
                if (!AnimationUtility.GetFloatValue(avatar, binding, out value))
                    throw new Exception("Missing original animation binding: " + binding.path + " / " + binding.propertyName);
                if (layerName == "Top")
                {
                    var offClip = originalStates.Select(s => s.motion).OfType<AnimationClip>().First();
                    var curve = AnimationUtility.GetEditorCurve(offClip, binding);
                    if (curve != null) value = curve.Evaluate(0);
                }
                if (binding.propertyName == "m_IsActive") value = 0;
                if (binding.path == "Selestia_body" && new[] { "blendShape.Shrink_Elbow", "blendShape.Shrink_Knee" }.Contains(binding.propertyName)) value = 0;
                if (binding.path == "Selestia_body" && binding.propertyName == "blendShape.Stocking") value = 100;
                if (binding.propertyName == "blendShape.Foot_hill") value = 100;
                SetCurve(hiddenClip, binding, value);
            }
            SaveClip(hiddenClip);
            var hidden = AnimatorBuildUtility.AddState(sm, "SuccubusSister Hidden", hiddenClip);
            AnimatorBuildUtility.When(sm.AddAnyStateTransition(hidden), AnimatorConditionMode.Equals, 1, Param);
            if (layerName != "SELESTIA_costume")
            {
                foreach (var state in originalStates)
                {
                    var back = AnimatorBuildUtility.When(hidden.AddTransition(state), AnimatorConditionMode.Equals, 0, Param);
                    back.AddCondition(state.name.EndsWith("_ON") ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, layerName);
                }
            }
        }

        var outfitPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/YaokiSubWork/SuccubusSister/Selestia/SuccubusSister Selestia.prefab");
        if (outfitPrefab == null) throw new Exception("Missing purchased clothing prefab.");
        var outfit = (GameObject)PrefabUtility.InstantiatePrefab(outfitPrefab, avatar.transform);
        outfit.name = "SuccubusSister";
        outfit.transform.localPosition = Vector3.zero;
        outfit.transform.localRotation = Quaternion.identity;
        outfit.transform.localScale = Vector3.one;
        var merge = outfit.GetComponentInChildren<ModularAvatarMergeArmature>(true);
        if (merge == null) throw new Exception("Clothing's MA Merge Armature configuration is missing.");
        ModularRigUtility.AttachMergeArmature(merge.gameObject, avatar.transform.Find("Armature"));
        var body = avatar.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
        foreach (var renderer in outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            ModularRigUtility.SyncBlendshapesToBody(renderer, body, new[] { "Breast_big", "Breast_small" }, requireOnBody: false, replaceBindings: true);
        outfit.SetActive(false);
        PrefabUtility.RecordPrefabInstancePropertyModifications(outfit);

        var wardrobeSM = AnimatorBuildUtility.AddLayer(fx, "Wardrobe");
        var original = AnimatorBuildUtility.AddState(wardrobeSM, "Original");
        var succubus = AnimatorBuildUtility.AddState(wardrobeSM, "SuccubusSister");
        foreach (var pair in new[] { (state: original, value: 0), (state: succubus, value: 1) })
        {
            var clip = new AnimationClip { name = "SS_Outfit_" + pair.state.name };
            SetCurve(clip, EditorCurveBinding.FloatCurve("SuccubusSister", typeof(GameObject), "m_IsActive"), pair.value);
            SetCurve(clip, EditorCurveBinding.FloatCurve("Selestia_underwear_panty", typeof(GameObject), "m_IsActive"), 1 - pair.value);
            SaveClip(clip);
            pair.state.motion = clip;
        }
        wardrobeSM.defaultState = original;
        AnimatorBuildUtility.When(original.AddTransition(succubus), AnimatorConditionMode.Equals, 1, Param);
        AnimatorBuildUtility.When(succubus.AddTransition(original), AnimatorConditionMode.Equals, 0, Param);

        var parameters = UnityEngine.Object.Instantiate(descriptor.expressionParameters);
        parameters.name = "Selestia_Wardrobe_Parameters";
        parameters.parameters = parameters.parameters.Concat(new[] {
            new VRCExpressionParameters.Parameter {
                name = Param, valueType = VRCExpressionParameters.ValueType.Int, defaultValue = 0, saved = true, networkSynced = true
            },
            new VRCExpressionParameters.Parameter {
                name = SelestiaExpressionControls.OriginalWearAll, valueType = VRCExpressionParameters.ValueType.Bool,
                defaultValue = 0, saved = false, networkSynced = false
            }
        }).ToArray();
        AssetDatabase.CreateAsset(parameters, Wardrobe + "/Selestia_Wardrobe_Parameters.asset");
        var root = UnityEngine.Object.Instantiate(descriptor.expressionsMenu);
        root.name = "Selestia_Wardrobe_Menu";
        AssetDatabase.CreateAsset(root, Wardrobe + "/Selestia_Wardrobe_Menu.asset");
        var wardrobe = NewMenu("Clothes");
        var succubusMenu = NewMenu("SuccubusSister");
        succubusMenu.controls.Add(new VRCExpressionsMenu.Control { name = "全套", type = VRCExpressionsMenu.Control.ControlType.Toggle, parameter = new VRCExpressionsMenu.Control.Parameter { name = Param }, value = 1 });
        var oldEntry = root.controls.Single(c => c.name == "SELESTIA_costume");
        var originalMenu = UnityEngine.Object.Instantiate(oldEntry.subMenu);
        originalMenu.name = "Original";
        originalMenu.controls.Insert(0, new VRCExpressionsMenu.Control {
            name = "全套", type = VRCExpressionsMenu.Control.ControlType.Button, value = 1, icon = oldEntry.icon,
            parameter = new VRCExpressionsMenu.Control.Parameter { name = SelestiaExpressionControls.OriginalWearAll }
        });
        AssetDatabase.CreateAsset(originalMenu, SelestiaPaths.Outfits + "/Original/Original.asset");
        wardrobe.controls.Add(new VRCExpressionsMenu.Control { name = "原装", type = VRCExpressionsMenu.Control.ControlType.SubMenu, subMenu = originalMenu, icon = oldEntry.icon });
        wardrobe.controls.Add(new VRCExpressionsMenu.Control { name = "SuccubusSister", type = VRCExpressionsMenu.Control.ControlType.SubMenu, subMenu = succubusMenu });
        oldEntry.name = "衣服";
        oldEntry.subMenu = wardrobe;
        descriptor.expressionsMenu = root;
        descriptor.expressionParameters = parameters;
        descriptor.customExpressions = true;
        var layers = descriptor.baseAnimationLayers;
        int fxIndex = Array.FindIndex(layers, l => l.type == VRCAvatarDescriptor.AnimLayerType.FX);
        layers[fxIndex].animatorController = fx;
        layers[fxIndex].isDefault = false;
        descriptor.baseAnimationLayers = layers;
        PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
        foreach (var asset in new UnityEngine.Object[] { fx, root, wardrobe, originalMenu, succubusMenu, parameters }) EditorUtility.SetDirty(asset);
        AssetDatabase.SaveAssets();
        File.WriteAllText("Selestia-wardrobe-setup.txt", "SuccubusSister installed. Menu: 衣服/SuccubusSister/全套. SS_Outfit: 0=original,1=SuccubusSister.\nOriginal assets preserved; original outfit remains the first-use default.\n");
        Debug.Log("SELESTIA_WARDROBE_SETUP_COMPLETE");
    }

    static VRCExpressionsMenu NewMenu(string name)
    {
        var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
        menu.name = name;
        menu.controls = new List<VRCExpressionsMenu.Control>();
        AssetDatabase.CreateAsset(menu, (name == "SuccubusSister" ? SelestiaSuccubusSisterFit.Folder : Wardrobe) + "/" + name + ".asset");
        return menu;
    }
    static void SetCurve(AnimationClip clip, EditorCurveBinding binding, float value)
    {
        AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0, 1f / 60, value));
    }
    static void SaveClip(AnimationClip clip)
    {
        AssetDatabase.CreateAsset(clip, SelestiaSuccubusSisterFit.Folder + "/" + clip.name + ".anim");
    }
}
