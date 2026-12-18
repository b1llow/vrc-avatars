using System;
using static SelestiaNocturneFit;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;
using Object = UnityEngine.Object;

/// <summary>Adds Nocturne Classmate to the existing private Selestia wardrobe without changing purchased assets.</summary>
public static class SelestiaNocturneSetup
{
    private const string Wardrobe = SelestiaWardrobe.Folder;
    private const string OutfitParameter = "SS_Outfit";

    [MenuItem("Selestia/Add NocturneClassmate")]
    public static void Setup() => SelestiaWardrobe.EditWardrobe(Install);

    private static void Install(GameObject avatar)
    {
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        var fx = AssetDatabase.LoadAssetAtPath<AnimatorController>(Wardrobe + "/SELESTIA_Wardrobe_FX.controller");
        if (descriptor == null || fx == null || avatar.transform.Find("SuccubusSister") == null)
            throw new InvalidOperationException("The existing Selestia and SuccubusSister wardrobe is required.");
        var parameters = descriptor.expressionParameters;
        if (parameters == null) throw new InvalidOperationException("Missing existing expression parameters.");
        ProjectPaths.EnsureFolder(Folder);

        // Preflight every supplied color and material before adding the outfit to the scene.
        var palettes = Colors.ToDictionary(color => color, GetColorMaterials);
        var outfitTransform = avatar.transform.Find(RootName);
        bool created = outfitTransform == null;
        var outfit = created
            ? (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(ColorPrefabPath("Default")), avatar.transform)
            : outfitTransform.gameObject;
        outfit.name = RootName;
        if (created)
        {
            outfit.transform.localPosition = Vector3.zero;
            outfit.transform.localRotation = Quaternion.identity;
            outfit.transform.localScale = Vector3.one;
        }
        ConfigureOutfit(avatar, outfit, palettes["Default"]);

        foreach (string key in Keys) AddParameter(fx, parameters, "NC_P_" + key, AnimatorControllerParameterType.Bool, DefaultPart(key) ? 1 : 0, true);
        AddParameter(fx, parameters, "NC_WearAll", AnimatorControllerParameterType.Bool, 0, false);
        AddParameter(fx, parameters, "NC_Color", AnimatorControllerParameterType.Int, 0, true);
        ConfigureRootSwitch(fx);
        ConfigureOriginalClothes(fx);
        ConfigureFootMask(fx);
        ConfigureParts(fx, avatar, outfit);
        ConfigureWearAll(fx);
        ConfigureColors(fx, avatar, outfit, palettes);
        RefreshMenus();

        if (parameters.CalcTotalCost() > VRCExpressionParameters.MAX_PARAMETER_COST)
            throw new InvalidOperationException("The wardrobe exceeds the expression parameter budget.");
        outfit.SetActive(false);
        ModularRigUtility.RecordPrefabInstanceTree(outfit);
        EditorUtility.SetDirty(fx);
        EditorUtility.SetDirty(parameters);
        AssetDatabase.SaveAssets();
        Debug.Log("SELESTIA_NOCTURNE_SETUP_COMPLETE: 10 parts, 10 author palettes; Bra defaults off; Breast_big sync only. Synced bits=" + parameters.CalcTotalCost());
    }

    private static void ConfigureOutfit(GameObject avatar, GameObject outfit, Dictionary<string, Material[]> palette)
    {
        var body = avatar.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
        var armature = avatar.transform.Find("Armature");
        // Retarget the author's armature merges and keep their lock modes.
        foreach (var merge in outfit.GetComponentsInChildren<ModularAvatarMergeArmature>(true))
            ModularRigUtility.AttachMergeArmature(merge.gameObject, armature);
        var renderers = outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < Keys.Length; i++)
        {
            var renderer = renderers.Single(r => r.name == RendererNames[i]);
            renderer.gameObject.SetActive(DefaultPart(Keys[i]));
            renderer.sharedMaterials = palette[renderer.name];
            // Nocturne garments follow only the body's Breast_big. This replaces any other author binding.
            ModularRigUtility.SyncBlendshapesToBody(renderer, body, new[] { "Breast_big" }, requireOnBody: false, replaceBindings: true);
        }
        foreach (var changer in outfit.GetComponentsInChildren<ModularAvatarShapeChanger>(true))
        {
            if (changer.name == "UV6_Shoes")
            {
                if (changer.Shapes.Any(s => s.ChangeType != ShapeChangeType.Set || s.ShapeName != "Foot_hill"))
                    throw new InvalidOperationException("Unexpected extra shoe shape changer configuration; refusing to remove it.");
                Object.DestroyImmediate(changer);
                continue;
            }
            if (changer.Shapes.Any(s => s.ChangeType != ShapeChangeType.Delete))
                throw new InvalidOperationException("Unexpected non-delete body fitting rule on " + changer.name);
            foreach (var shape in changer.Shapes) shape.Object = new AvatarObjectReference(body.gameObject);
            EditorUtility.SetDirty(changer);
        }
        var retained = outfit.GetComponentsInChildren<ModularAvatarShapeChanger>(true);
        if (retained.Length != 3 || retained.Sum(c => c.Shapes.Count) != 8)
            throw new InvalidOperationException("Expected the author's three dynamic delete components with eight rules.");
    }

    private static void ConfigureRootSwitch(AnimatorController fx)
    {
        var sm = RequiredLayer(fx, "Wardrobe");
        ClearTransitions(sm);
        var names = new[] { "Original", "SuccubusSister", RootName };
        for (int i = 0; i < names.Length; i++)
        {
            var state = State(sm, names[i]);
            var clip = i < 2
                ? AssetDatabase.LoadAssetAtPath<AnimationClip>(SelestiaSuccubusSisterFit.Folder + "/SS_Outfit_" + names[i] + ".anim")
                : Clip("NC_Outfit");
            if (clip == null) throw new InvalidOperationException("Missing original wardrobe root animation: " + names[i]);
            Set(clip, "SuccubusSister", typeof(GameObject), "m_IsActive", i == 1 ? 1 : 0);
            Set(clip, RootName, typeof(GameObject), "m_IsActive", i == 2 ? 1 : 0);
            Set(clip, "Selestia_underwear_panty", typeof(GameObject), "m_IsActive", i == 0 ? 1 : 0);
            state.motion = clip;
            var transition = Any(sm, state);
            transition.AddCondition(AnimatorConditionMode.Equals, i, OutfitParameter);
            if (i == 0) sm.defaultState = state;
        }
        EditorUtility.SetDirty(sm);
    }

    private static void ConfigureOriginalClothes(AnimatorController fx)
    {
        foreach (string layer in new[] { "SELESTIA_costume", "Glove", "Top", "Hair acc" })
        {
            var sm = RequiredLayer(fx, layer);
            var hidden = sm.states.Select(s => s.state).Single(s => s.name == "SuccubusSister Hidden");
            foreach (var transition in sm.anyStateTransitions.Where(t => t.destinationState == hidden))
            {
                RemoveConditions(transition, OutfitParameter);
                transition.AddCondition(AnimatorConditionMode.NotEqual, 0, OutfitParameter);
                EditorUtility.SetDirty(transition);
            }
            EditorUtility.SetDirty(sm);
        }

        var shoes = RequiredLayer(fx, "Shoes");
        foreach (bool worn in new[] { true, false })
        {
            var state = State(shoes, worn ? "Nocturne Shoes" : "Nocturne Bare Feet");
            var clip = Clip(worn ? "NC_Shoes_Worn" : "NC_Shoes_BareFeet");
            Set(clip, "Selestia_costume_shoes", typeof(GameObject), "m_IsActive", 0);
            Set(clip, "Selestia_body", typeof(SkinnedMeshRenderer), "blendShape.Foot_hill", worn ? 100 : 0);
            Set(clip, "Selestia_costume_stocking", typeof(SkinnedMeshRenderer), "blendShape.Foot_hill", worn ? 100 : 0);
            state.motion = clip;
            RemoveAnyTo(shoes, state);
            ClearStateTransitions(state);
            var enter = Any(shoes, state);
            enter.AddCondition(AnimatorConditionMode.Equals, 2, OutfitParameter);
            enter.AddCondition(worn ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, "NC_P_Shoes");
            ReturnToOriginal(shoes, state, "Shoes");
        }
        var stocking = RequiredLayer(fx, "Stocking");
        var nc = State(stocking, "Nocturne Hidden");
        var ncClip = Clip("NC_Stocking_Hidden");
        Set(ncClip, "Selestia_costume_stocking", typeof(GameObject), "m_IsActive", 0);
        Set(ncClip, "Selestia_body", typeof(SkinnedMeshRenderer), "blendShape.Stocking", 0);
        Set(ncClip, "Selestia_body", typeof(SkinnedMeshRenderer), "blendShape.Shrink_Knee", 0);
        nc.motion = ncClip;
        RemoveAnyTo(stocking, nc);
        ClearStateTransitions(nc);
        Any(stocking, nc).AddCondition(AnimatorConditionMode.Equals, 2, OutfitParameter);
        ReturnToOriginal(stocking, nc, "Stocking");
        EditorUtility.SetDirty(shoes);
        EditorUtility.SetDirty(stocking);
    }

    private static void ConfigureFootMask(AnimatorController fx)
    {
        var sm = RequiredLayer(fx, "SS Foot Mask");
        var boots = sm.states.Select(s => s.state).Single(s => s.name == "Boots");
        var normal = sm.states.Select(s => s.state).Single(s => s.name == "Normal");
        var exits = boots.transitions.Where(t => t.destinationState == normal && t.conditions.Any(c => c.parameter == OutfitParameter)).ToArray();
        if (exits.Length != 1) throw new InvalidOperationException("Expected one outfit exit from the SS foot mask.");
        RemoveConditions(exits[0], OutfitParameter);
        exits[0].AddCondition(AnimatorConditionMode.NotEqual, 1, OutfitParameter);
        EditorUtility.SetDirty(exits[0]);
        var normalClip = (AnimationClip)normal.motion;
        foreach (string shape in new[] { "Shrink_Foot", "Shrink_Toe" })
            Set(normalClip, "Selestia_body", typeof(SkinnedMeshRenderer), "blendShape." + shape, 0);
        EditorUtility.SetDirty(sm);
    }

    private static void ConfigureParts(AnimatorController fx, GameObject avatar, GameObject outfit)
    {
        var renderers = outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < Keys.Length; i++)
        {
            string key = Keys[i];
            var renderer = renderers.Single(r => r.name == RendererNames[i]);
            string path = AnimationUtility.CalculateTransformPath(renderer.transform, avatar.transform);
            var sm = Layer(fx, "NC Part " + key);
            var on = State(sm, "On"); var off = State(sm, "Off");
            on.motion = ActiveClip("NC_P_" + key + "_On", path, 1);
            off.motion = ActiveClip("NC_P_" + key + "_Off", path, 0);
            sm.defaultState = off;
            ClearTransitions(sm);
            var enter = Any(sm, on);
            enter.AddCondition(AnimatorConditionMode.Equals, 2, OutfitParameter);
            enter.AddCondition(AnimatorConditionMode.If, 0, "NC_P_" + key);
            // Two transitions implement OR. This also hides Bag after MA reparents it to Hand_L.
            Any(sm, off).AddCondition(AnimatorConditionMode.NotEqual, 2, OutfitParameter);
            Any(sm, off).AddCondition(AnimatorConditionMode.IfNot, 0, "NC_P_" + key);
            EditorUtility.SetDirty(sm);
        }
    }

    private static void ConfigureWearAll(AnimatorController fx)
    {
        var sm = Layer(fx, "NC Wear All");
        var idle = State(sm, "Idle"); var apply = State(sm, "Apply");
        idle.motion = Clip("NC_WearAll_Idle"); apply.motion = Clip("NC_WearAll_Apply");
        sm.defaultState = idle;
        ClearTransitions(sm);
        AnimatorBuildUtility.When(idle.AddTransition(apply), AnimatorConditionMode.If, 0, "NC_WearAll");
        AnimatorBuildUtility.When(apply.AddTransition(idle), AnimatorConditionMode.IfNot, 0, "NC_WearAll");
        var driver = apply.behaviours.OfType<VRCAvatarParameterDriver>().FirstOrDefault() ?? apply.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
        driver.localOnly = true;
        driver.parameters = new List<VRC_AvatarParameterDriver.Parameter> { AnimatorBuildUtility.Set("SS_Outfit", 2) };
        driver.parameters.AddRange(Keys.Select(key => AnimatorBuildUtility.Set("NC_P_" + key, key != "Bag" && DefaultPart(key) ? 1 : 0)));
        // NC_Color is deliberately not reset by the full-outfit button.
        EditorUtility.SetDirty(driver);
        EditorUtility.SetDirty(sm);
    }

    private static void ConfigureColors(AnimatorController fx, GameObject avatar, GameObject outfit,
        Dictionary<string, Dictionary<string, Material[]>> palettes)
    {
        var renderers = outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var sm = Layer(fx, "NC Color");
        ClearTransitions(sm);
        for (int index = 0; index < Colors.Length; index++)
        {
            string color = Colors[index];
            var state = State(sm, color);
            var clip = Clip("NC_Color_" + color);
            foreach (string rendererName in RendererNames)
            {
                var renderer = renderers.Single(r => r.name == rendererName);
                var materials = palettes[color][rendererName];
                if (materials.Length != renderer.sharedMaterials.Length)
                    throw new InvalidOperationException("Material slot mismatch on " + rendererName + ": " + color);
                string path = AnimationUtility.CalculateTransformPath(renderer.transform, avatar.transform);
                for (int slot = 0; slot < materials.Length; slot++)
                    AnimationUtility.SetObjectReferenceCurve(clip,
                        EditorCurveBinding.PPtrCurve(path, typeof(SkinnedMeshRenderer), "m_Materials.Array.data[" + slot + "]"),
                        new[] { new ObjectReferenceKeyframe { time = 0, value = materials[slot] },
                            new ObjectReferenceKeyframe { time = 1f / 60, value = materials[slot] } });
            }
            EditorUtility.SetDirty(clip);
            state.motion = clip;
            Any(sm, state).AddCondition(AnimatorConditionMode.Equals, index, "NC_Color");
            if (index == 0) sm.defaultState = state;
        }
        EditorUtility.SetDirty(sm);
    }

    [MenuItem("Selestia/Refresh Nocturne Menu Icons")]
    public static void RefreshMenus()
    {
        ProjectPaths.EnsureFolder(Folder);
        var main = Menu("NocturneClassmate");
        var second = Menu("NocturneClassmate_Page2");
        var color = Menu("Colors");
        var colorSecond = Menu("Colors_Page2");
        main.controls = new List<VRCExpressionsMenu.Control> { new VRCExpressionsMenu.Control {
            name = "全套", type = VRCExpressionsMenu.Control.ControlType.Button,
            parameter = new VRCExpressionsMenu.Control.Parameter { name = "NC_WearAll" }, value = 1, icon = Icon("Whole")
        } };
        second.controls = new List<VRCExpressionsMenu.Control>();
        for (int i = 0; i < Keys.Length; i++)
            (i < 5 ? main : second).controls.Add(new VRCExpressionsMenu.Control {
                name = Labels[i], type = VRCExpressionsMenu.Control.ControlType.Toggle,
                parameter = new VRCExpressionsMenu.Control.Parameter { name = "NC_P_" + Keys[i] }, value = 1, icon = Icon(Keys[i])
            });
        main.controls.Add(Submenu("配色", color, Icon("Color_Default")));
        main.controls.Add(Submenu("下一页", second, Icon("Stocking")));
        color.controls = new List<VRCExpressionsMenu.Control>();
        colorSecond.controls = new List<VRCExpressionsMenu.Control>();
        for (int i = 0; i < Colors.Length; i++)
            (i < 7 ? color : colorSecond).controls.Add(new VRCExpressionsMenu.Control {
                name = ColorLabels[i], type = VRCExpressionsMenu.Control.ControlType.Toggle,
                parameter = new VRCExpressionsMenu.Control.Parameter { name = "NC_Color" }, value = i, icon = Icon("Color_" + Colors[i])
            });
        color.controls.Add(Submenu("下一页", colorSecond, Icon("Color_CoolGray")));
        var clothes = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(Wardrobe + "/Clothes.asset");
        if (clothes == null) throw new InvalidOperationException("Missing existing Clothes menu.");
        var entry = clothes.controls.FirstOrDefault(c => c.name == RootName);
        if (entry == null) clothes.controls.Add(Submenu(RootName, main, Icon("Whole")));
        else { entry.type = VRCExpressionsMenu.Control.ControlType.SubMenu; entry.subMenu = main; entry.icon = Icon("Whole"); }
        foreach (var asset in new[] { main, second, color, colorSecond, clothes }) EditorUtility.SetDirty(asset);
        AssetDatabase.SaveAssets();
    }

    private static void ReturnToOriginal(AnimatorStateMachine sm, AnimatorState from, string oldBool)
    {
        foreach (var original in sm.states.Select(s => s.state).Where(s => s.name == oldBool + "_ON" || s.name == oldBool + "_OFF"))
        {
            var transition = AnimatorBuildUtility.When(from.AddTransition(original), AnimatorConditionMode.Equals, 0, OutfitParameter);
            transition.AddCondition(original.name.EndsWith("_ON", StringComparison.Ordinal) ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, oldBool);
        }
    }

    private static void AddParameter(AnimatorController fx, VRCExpressionParameters parameters, string name,
        AnimatorControllerParameterType type, float initial, bool synced)
    {
        var existing = fx.parameters.FirstOrDefault(p => p.name == name);
        if (existing == null) fx.AddParameter(new AnimatorControllerParameter { name = name, type = type, defaultBool = initial != 0, defaultInt = (int)initial });
        else if (existing.type != type) throw new InvalidOperationException("Animator parameter has unexpected type: " + name);
        var parameter = parameters.FindParameter(name);
        if (parameter == null)
        {
            parameter = new VRCExpressionParameters.Parameter { name = name };
            parameters.parameters = parameters.parameters.Concat(new[] { parameter }).ToArray();
        }
        parameter.valueType = type == AnimatorControllerParameterType.Bool ? VRCExpressionParameters.ValueType.Bool : VRCExpressionParameters.ValueType.Int;
        parameter.defaultValue = initial; parameter.saved = synced; parameter.networkSynced = synced;
        EditorUtility.SetDirty(parameters);
    }

    private static AnimatorStateMachine RequiredLayer(AnimatorController fx, string name)
    {
        return fx.layers.Single(l => l.name == name).stateMachine;
    }
    private static AnimatorStateMachine Layer(AnimatorController fx, string name)
    {
        var existing = fx.layers.FirstOrDefault(l => l.name == name);
        if (existing != null) return existing.stateMachine;
        var sm = new AnimatorStateMachine { name = name }; AssetDatabase.AddObjectToAsset(sm, fx);
        fx.AddLayer(new AnimatorControllerLayer { name = name, stateMachine = sm, defaultWeight = 1, blendingMode = AnimatorLayerBlendingMode.Override });
        return sm;
    }
    private static AnimatorState State(AnimatorStateMachine sm, string name)
    {
        var state = sm.states.Select(s => s.state).FirstOrDefault(s => s.name == name) ?? sm.AddState(name);
        state.writeDefaultValues = true; EditorUtility.SetDirty(state); return state;
    }
    private static void ClearTransitions(AnimatorStateMachine sm)
    {
        foreach (var transition in sm.anyStateTransitions) sm.RemoveAnyStateTransition(transition);
        foreach (var state in sm.states) ClearStateTransitions(state.state);
    }
    private static void ClearStateTransitions(AnimatorState state)
    {
        foreach (var transition in state.transitions) state.RemoveTransition(transition);
    }
    private static void RemoveAnyTo(AnimatorStateMachine sm, AnimatorState state)
    {
        foreach (var transition in sm.anyStateTransitions.Where(t => t.destinationState == state).ToArray()) sm.RemoveAnyStateTransition(transition);
    }
    private static void RemoveConditions(AnimatorStateTransition transition, string parameter)
    {
        foreach (var condition in transition.conditions.Where(c => c.parameter == parameter).ToArray()) transition.RemoveCondition(condition);
    }
    private static AnimatorStateTransition Any(AnimatorStateMachine sm, AnimatorState state) => AnimatorBuildUtility.Instant(sm.AddAnyStateTransition(state));
    private static AnimationClip Clip(string name)
    {
        string path = Folder + "/" + name + ".anim";
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (clip == null) { clip = new AnimationClip { name = name }; AssetDatabase.CreateAsset(clip, path); }
        return clip;
    }
    private static AnimationClip ActiveClip(string name, string path, float value)
    {
        var clip = Clip(name);
        Set(clip, path, typeof(GameObject), "m_IsActive", value);
        return clip;
    }
    private static void Set(AnimationClip clip, string path, Type type, string property, float value)
    {
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, type, property), AnimationCurve.Constant(0, 1f / 60, value));
        EditorUtility.SetDirty(clip);
    }
    private static VRCExpressionsMenu Menu(string name)
    {
        string path = Folder + "/" + name + ".asset";
        var menu = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(path);
        if (menu == null) { menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>(); menu.name = name; AssetDatabase.CreateAsset(menu, path); }
        return menu;
    }
    private static VRCExpressionsMenu.Control Submenu(string name, VRCExpressionsMenu submenu, Texture2D icon)
    {
        return new VRCExpressionsMenu.Control { name = name, type = VRCExpressionsMenu.Control.ControlType.SubMenu, subMenu = submenu, icon = icon };
    }
}
