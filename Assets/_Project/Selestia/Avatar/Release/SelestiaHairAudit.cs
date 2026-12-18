using System;
using System.Linq;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Setup = SelestiaHairSetup;

internal static class SelestiaHairAudit
{
    internal static void CheckAccessories(VRCAvatarDescriptor source, VRCAvatarDescriptor avatar, AnimatorControllerPlayable playable, PlayableGraph graph)
    {
        bool stockOutfit = SelestiaStock.HasStockGarments(source.transform);
        var layout = SelestiaMainMenus.HeadwearLayout(source, out _);
        if (layout == SelestiaMainMenus.Headwear.Removed) return;
        var halo = avatar.GetComponentsInChildren<Transform>(true).Single(t => t.name == SelestiaHairAccessories.HaloObject).gameObject;
        var ribbon = avatar.transform.Find(Setup.Headband).gameObject;
        string haloParameter = stockOutfit || layout == SelestiaMainMenus.Headwear.Legacy ? "Halo" : SelestiaHairAccessories.OutfitHalo;
        var names = new[] { haloParameter, SelestiaHairAccessories.Ribbon };
        var defaults = names.Select(avatar.expressionParameters.FindParameter).ToArray();
        if (layout == SelestiaMainMenus.Headwear.Modular)
        {
            var extra = SelestiaMainMenus.AccessoryParent(avatar.expressionsMenu);
            var controls = SelestiaModularMenu.PageControls(extra).Single(c => c.name == SelestiaHairAccessories.Accessories).subMenu.controls;
            Require(controls.Select(c => c.parameter.name).SequenceEqual(names) &&
                controls.All(c => c.type == VRCExpressionsMenu.Control.ControlType.Toggle && c.value == 1), "Halo and ribbon are adjacent toggles.");
            Require(defaults.All(p => p != null && p.saved && p.networkSynced && p.valueType == VRCExpressionParameters.ValueType.Bool) &&
                defaults[0].defaultValue == (stockOutfit ? 1 : 0) && defaults[1].defaultValue == 1, "Saved accessory defaults match the outfit.");
        }
        Require((defaults[0] == null || halo.activeSelf == (defaults[0].defaultValue != 0)) &&
            (defaults[1] == null || ribbon.activeSelf == (defaults[1].defaultValue != 0)), "Initial accessory visibility matches its declaration.");
        foreach (bool haloOn in new[] { false, true })
            foreach (bool ribbonOn in new[] { false, true })
            {
                if (defaults[0] != null) playable.SetBool(haloParameter, haloOn);
                if (defaults[1] != null) playable.SetBool(SelestiaHairAccessories.Ribbon, ribbonOn);
                Tick(graph);
                Require((defaults[0] == null || halo.activeInHierarchy == haloOn) &&
                    (defaults[1] == null || ribbon.activeInHierarchy == ribbonOn), "The two accessory switches are independent.");
            }
        foreach (var parameter in defaults.Where(p => p != null)) playable.SetBool(parameter.name, parameter.defaultValue != 0);
        Tick(graph);
    }

    internal static void Tick(PlayableGraph graph)
    {
        for (int i = 0; i < 12; i++) graph.Evaluate(1f / 60f);
    }

    internal static void CheckHush(GameObject clone, VRCAvatarDescriptor avatar, PlayableGraph graph,
        AnimatorControllerPlayable playable, IObjectRegistry registry)
    {
        var style = clone.transform.Find(SelestiaHushHair.Root);
        var fancy = clone.transform.Find(SelestiaFancyHair.Root);
        var native = Setup.GetHairRenderers(clone);
        var ribbon = clone.transform.Find(Setup.Headband)?.GetComponent<SkinnedMeshRenderer>();
        var entry = avatar.expressionsMenu.controls.Single(c => c.name == Setup.MenuName).subMenu.controls.Single(c => c.name == SelestiaHushHair.Root);
        var colors = entry.subMenu.controls.SelectMany(c => c.subMenu.controls).ToArray();
        Require(colors.Length == SelestiaHushHair.Colors.Length && entry.subMenu.controls.All(p => p.subMenu.controls.Count <= VRCExpressionsMenu.MAX_CONTROLS),
            "Each authored Hush Cut palette fits on a menu page.");
        var meshes = style.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var head = clone.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
        Require(meshes.Length >= 2 && meshes.All(mesh => mesh.sharedMesh && mesh.bones.Any(b => b && b.IsChildOf(head))),
            "Hush Cut meshes use the avatar's head skeleton.");
        var fx = (AnimatorController)avatar.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
        var worn = (AnimationClip)fx.layers.Single(l => l.name == "Fancy Hair Visibility").stateMachine.states
            .Single(s => s.state.name == SelestiaHushHair.Root).state.motion;
        var physics = AnimationUtility.GetCurveBindings(worn)
            .Where(b => b.propertyName == "m_Enabled" && (typeof(VRCPhysBoneBase).IsAssignableFrom(b.type) ||
                typeof(VRCPhysBoneColliderBase).IsAssignableFrom(b.type)) && AnimationUtility.GetEditorCurve(worn, b).Evaluate(0) > 0.5f)
            .Select(b => AnimationUtility.GetAnimatedObject(clone, b) as Behaviour).ToArray();
        Require(physics.Distinct().Count() == 67 && physics.Count(b => b is VRCPhysBoneBase) == 64 &&
            physics.Count(b => b is VRCPhysBoneColliderBase) == 3, "All 64 Hush PhysBones and 3 colliders have distinct compiled bindings.");
        bool wasLocal = playable.GetBool("IsLocal");
        playable.SetBool("IsLocal", false);
        for (int i = 0; i < colors.Length; i++)
        {
            int value = SelestiaHushHair.FirstColor + i;
            Require(colors[i].parameter.name == SelestiaFancyHair.Color && colors[i].value == value && colors[i].icon &&
                colors[i].type == VRCExpressionsMenu.Control.ControlType.Toggle, "Hush Cut sync control " + i);
            playable.SetInteger(SelestiaFancyHair.Color, value);
            Tick(graph);
            var material = AssetDatabase.LoadAssetAtPath<Material>(SelestiaHushHair.Source + "/Material/" + SelestiaHushHair.Colors[i] + ".mat");
            Require(material && style.gameObject.activeInHierarchy && (!fancy || !fancy.gameObject.activeSelf) && native.All(r => !r.enabled) && (!ribbon || !ribbon.enabled) &&
                meshes.Where(r => r.gameObject.activeInHierarchy)
                    .Count(r => r.enabled && AvatarPreviewBuild.SourceAsset(r.sharedMaterial, registry) == material) == 2,
                "Only the authored physical Hush Cut and chosen palette are visible: " + colors[i].name);
            Require(physics.All(b => b && b.enabled), "Hush Cut enables its compiled physics on " + colors[i].name);
        }
        playable.SetInteger(SelestiaFancyHair.Color, 1);
        Tick(graph);
        Require(!style.gameObject.activeSelf && (fancy ? fancy.gameObject.activeSelf : native.Any(r => r.enabled)) && physics.All(b => !b.enabled),
            "Leaving Hush Cut restores an installed style and disables Hush physics.");
        playable.SetInteger(SelestiaFancyHair.Color, SelestiaHushHair.FirstColor);
        Tick(graph);
        Require(style.gameObject.activeSelf && (!fancy || !fancy.gameObject.activeSelf), "Hush Cut replaces Fancy Hair.");
        playable.SetInteger(SelestiaFancyHair.Color, 0);
        Tick(graph);
        Require(!style.gameObject.activeSelf && (!fancy || !fancy.gameObject.activeSelf) && native.Any(r => r.enabled) &&
            (avatar.expressionParameters.FindParameter(SelestiaHairAccessories.Ribbon) == null || ribbon && ribbon.enabled) &&
            physics.All(b => !b.enabled),
            "The original style and ribbon return after Hush Cut.");
        playable.SetBool("IsLocal", wasLocal);
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Selestia Hair: " + message);
    }
}
