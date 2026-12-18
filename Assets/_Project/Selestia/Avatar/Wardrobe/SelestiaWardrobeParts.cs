using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;
using static SelestiaSuccubusSisterFit;

public static class SelestiaWardrobeParts
{
    [MenuItem("Selestia/Configure SuccubusSister Parts")]
    public static void Configure() => SelestiaWardrobe.EditWardrobe(Install);

    private static void Install(GameObject avatar)
    {
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        var fx = AssetDatabase.LoadAssetAtPath<AnimatorController>(SelestiaWardrobe.Folder + "/SELESTIA_Wardrobe_FX.controller");
        var parameters = descriptor.expressionParameters;
        var outfit = avatar.transform.Find("SuccubusSister");
        if (outfit == null || fx == null) throw new Exception("Existing wardrobe integration required.");
        foreach (var key in Keys) AddParameter(fx, parameters, "SS_P_" + key, true, true);
        AddParameter(fx, parameters, "SS_WearAll", false, false);

        for (int i = 0; i < Keys.Length; i++)
        {
            var renderer = outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(r => r.name == Meshes[i]);
            var path = AnimationUtility.CalculateTransformPath(renderer.transform, avatar.transform);
            var sm = Layer(fx, "SS Part " + Keys[i]);
            var on = State(sm, "On"); var off = State(sm, "Off");
            on.motion = ActiveClip("SS_P_" + Keys[i] + "_On", path, 1);
            off.motion = ActiveClip("SS_P_" + Keys[i] + "_Off", path, 0);
            sm.defaultState = on;
            ClearTransitions(sm);
            Transition(on, off, "SS_P_" + Keys[i], false);
            Transition(off, on, "SS_P_" + Keys[i], true);
            EditorUtility.SetDirty(sm);
        }

        var action = Layer(fx, "SS Wear All");
        var idle = State(action, "Idle"); var apply = State(action, "Apply");
        idle.motion = Clip("SS_WearAll_Idle"); apply.motion = Clip("SS_WearAll_Apply");
        action.defaultState = idle;
        ClearTransitions(action);
        Transition(idle, apply, "SS_WearAll", true); Transition(apply, idle, "SS_WearAll", false);
        var driver = apply.behaviours.OfType<VRCAvatarParameterDriver>().FirstOrDefault() ?? apply.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
        driver.localOnly = true;
        driver.parameters = new List<VRC_AvatarParameterDriver.Parameter> { AnimatorBuildUtility.Set("SS_Outfit", 1) };
        driver.parameters.AddRange(Keys.Select(key => AnimatorBuildUtility.Set("SS_P_" + key, 1)));
        EditorUtility.SetDirty(driver); EditorUtility.SetDirty(action);

        ConfigureBareFeet(fx, "Shoes", "blendShape.Foot_hill");
        ConfigureBareFeet(fx, "Stocking", "blendShape.Stocking");
        ConfigureFootMask(fx, avatar);

        var menu = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(Folder + "/SuccubusSister.asset");
        var page2 = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(Folder + "/SuccubusSister_Page2.asset");
        if (page2 == null) { page2 = ScriptableObject.CreateInstance<VRCExpressionsMenu>(); AssetDatabase.CreateAsset(page2, Folder + "/SuccubusSister_Page2.asset"); }
        menu.controls = new List<VRCExpressionsMenu.Control> {
            new VRCExpressionsMenu.Control { name = "全套", type = VRCExpressionsMenu.Control.ControlType.Button,
                parameter = new VRCExpressionsMenu.Control.Parameter { name = "SS_WearAll" }, value = 1, icon = Icon("Whole") }
        };
        page2.controls = new List<VRCExpressionsMenu.Control>();
        for (int i = 0; i < Keys.Length; i++)
            (i < 6 ? menu : page2).controls.Add(new VRCExpressionsMenu.Control {
                name = Labels[i], type = VRCExpressionsMenu.Control.ControlType.Toggle, value = 1,
                parameter = new VRCExpressionsMenu.Control.Parameter { name = "SS_P_" + Keys[i] }, icon = Icon(Keys[i])
            });
        menu.controls.Add(new VRCExpressionsMenu.Control { name = "下一页", type = VRCExpressionsMenu.Control.ControlType.SubMenu,
            subMenu = page2, icon = Icon("Wing") });
        var clothes = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(SelestiaWardrobe.Folder + "/Clothes.asset");
        clothes.controls.Single(c => c.name == "SuccubusSister").icon = Icon("Whole");
        foreach (var asset in new UnityEngine.Object[] { fx, menu, page2, clothes, parameters }) EditorUtility.SetDirty(asset);
        AssetDatabase.SaveAssets();
        File.WriteAllText("Selestia-wardrobe-parts-setup.txt", "Complete: whole outfit button + 11 independent toggles on two pages. Whole outfit resets all parts on. Shoes control foot pose and foot masking. Original outfit assets preserved.\n");
        Debug.Log("SELESTIA_WARDROBE_PARTS_COMPLETE");
    }

    static void AddParameter(AnimatorController fx, VRCExpressionParameters parameters, string name, bool initial, bool synced)
    {
        if (!fx.parameters.Any(p => p.name == name)) fx.AddParameter(new AnimatorControllerParameter { name = name, type = AnimatorControllerParameterType.Bool, defaultBool = initial });
        var p = parameters.FindParameter(name);
        if (p == null) { p = new VRCExpressionParameters.Parameter { name = name }; parameters.parameters = parameters.parameters.Concat(new[] { p }).ToArray(); }
        p.valueType = VRCExpressionParameters.ValueType.Bool; p.defaultValue = initial ? 1 : 0; p.saved = synced; p.networkSynced = synced;
    }
    static AnimatorStateMachine Layer(AnimatorController fx, string name)
    {
        var existing = fx.layers.FirstOrDefault(l => l.name == name);
        if (existing != null) return existing.stateMachine;
        var sm = new AnimatorStateMachine { name = name }; AssetDatabase.AddObjectToAsset(sm, fx);
        fx.AddLayer(new AnimatorControllerLayer { name = name, stateMachine = sm, defaultWeight = 1, blendingMode = AnimatorLayerBlendingMode.Override });
        return sm;
    }
    static AnimatorState State(AnimatorStateMachine sm, string name)
    {
        var state = sm.states.Select(s => s.state).FirstOrDefault(s => s.name == name) ?? sm.AddState(name);
        state.writeDefaultValues = true; EditorUtility.SetDirty(state); return state;
    }
    static void ClearTransitions(AnimatorStateMachine sm)
    {
        foreach (var t in sm.anyStateTransitions) sm.RemoveAnyStateTransition(t);
        foreach (var s in sm.states) foreach (var t in s.state.transitions) s.state.RemoveTransition(t);
    }
    static AnimationClip Clip(string name)
    {
        var path = name == "SS_WearAll_Idle" ? SelestiaLogicMotions.IdleClipPath : Folder + "/" + name + ".anim";
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (clip == null) { clip = new AnimationClip { name = name }; AssetDatabase.CreateAsset(clip, path); }
        return clip;
    }
    static AnimationClip ActiveClip(string name, string path, float value)
    {
        var clip = Clip(name); Set(clip, path, typeof(GameObject), "m_IsActive", value); return clip;
    }
    static void Set(AnimationClip clip, string path, Type type, string property, float value)
    {
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, type, property), AnimationCurve.Constant(0, 1f / 60f, value)); EditorUtility.SetDirty(clip);
    }
    static void Transition(AnimatorState from, AnimatorState to, string parameter, bool value) =>
        AnimatorBuildUtility.When(from.AddTransition(to), value ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, parameter);

    static void ConfigureBareFeet(AnimatorController fx, string layerName, string property)
    {
        var sm = fx.layers.Single(l => l.name == layerName).stateMachine;
        var hidden = sm.states.Select(s => s.state).Single(s => s.name == "SuccubusSister Hidden");
        foreach (var t in sm.anyStateTransitions.Where(t => t.destinationState == hidden)) {
            foreach (var c in t.conditions.Where(c => c.parameter == "SS_P_Shoes")) t.RemoveCondition(c);
            t.AddCondition(AnimatorConditionMode.If, 0, "SS_P_Shoes");
        }
        var bare = State(sm, "SuccubusSister Bare Feet");
        var clip = Clip("SS_" + layerName + "_BareFeet");
        EditorUtility.CopySerialized(hidden.motion, clip); clip.name = "SS_" + layerName + "_BareFeet";
        foreach (var b in AnimationUtility.GetCurveBindings(clip).Where(b => b.propertyName == property))
            AnimationUtility.SetEditorCurve(clip, b, AnimationCurve.Constant(0, 1f / 60f, 0));
        bare.motion = clip;
        foreach (var t in sm.anyStateTransitions.Where(t => t.destinationState == bare).ToArray()) sm.RemoveAnyStateTransition(t);
        foreach (var t in bare.transitions) bare.RemoveTransition(t);
        var enter = AnimatorBuildUtility.Instant(sm.AddAnyStateTransition(bare));
        enter.AddCondition(AnimatorConditionMode.Equals, 1, "SS_Outfit"); enter.AddCondition(AnimatorConditionMode.IfNot, 0, "SS_P_Shoes");
        foreach (var state in sm.states.Select(s => s.state).Where(s => s.name.EndsWith("_ON") || s.name.EndsWith("_OFF"))) {
            var t = AnimatorBuildUtility.When(bare.AddTransition(state), AnimatorConditionMode.Equals, 0, "SS_Outfit");
            t.AddCondition(state.name.EndsWith("_ON") ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, layerName);
        }
        EditorUtility.SetDirty(clip); EditorUtility.SetDirty(sm);
    }
    static void ConfigureFootMask(AnimatorController fx, GameObject avatar)
    {
        var body = avatar.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
        var sm = Layer(fx, "SS Foot Mask"); var normal = State(sm, "Normal"); var boots = State(sm, "Boots");
        var normalClip = Clip("SS_FootMask_Normal"); var bootsClip = Clip("SS_FootMask_Boots");
        foreach (var name in new[] { "Shrink_Foot", "Shrink_Toe" }) {
            var index = body.sharedMesh.GetBlendShapeIndex(name); if (index < 0) throw new Exception("Missing foot shape " + name);
            Set(normalClip, "Selestia_body", typeof(SkinnedMeshRenderer), "blendShape." + name, body.GetBlendShapeWeight(index));
            Set(bootsClip, "Selestia_body", typeof(SkinnedMeshRenderer), "blendShape." + name, 100);
        }
        normal.motion = normalClip; boots.motion = bootsClip; sm.defaultState = normal; ClearTransitions(sm);
        var enter = AnimatorBuildUtility.When(normal.AddTransition(boots), AnimatorConditionMode.Equals, 1, "SS_Outfit");
        enter.AddCondition(AnimatorConditionMode.If, 0, "SS_P_Shoes");
        AnimatorBuildUtility.When(boots.AddTransition(normal), AnimatorConditionMode.NotEqual, 1, "SS_Outfit");
        AnimatorBuildUtility.When(boots.AddTransition(normal), AnimatorConditionMode.IfNot, 0, "SS_P_Shoes");
        EditorUtility.SetDirty(sm);
    }
}
