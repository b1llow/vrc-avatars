using System;
using System.Collections.Immutable;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf.animator;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

internal static class SelestiaHairAccessories
{
    internal const string StockStyle = "原装发型";
    internal const string Accessories = "头饰";
    internal const string Ribbon = "Hair acc";
    internal const string OutfitHalo = "SH_OutfitHalo";
    internal const string HaloObject = "SELESTIA_halo_root";

    internal static void ExtractHair(ModularAvatarMenuInstaller installer, VRCAvatarDescriptor avatar)
    {
        if (!installer.menuToAppend) return;
        var header = installer.menuToAppend.controls.Single(c => c.name == SelestiaHairSetup.MenuName);
        var choices = header.subMenu.controls;
        var colors = choices.Where(c => c.parameter?.name == SelestiaHairSetup.Request && (c.value == 1 || c.value == 2))
            .OrderBy(c => c.value).ToArray();
        if (colors.Length != 2) throw new InvalidOperationException("Cannot locate both stock hair colors.");
        installer.gameObject.AddComponent<ModularAvatarMenuGroup>();
        var hair = SelestiaModularMenu.Submenu(installer.transform, header.name, header.icon);
        var stock = SelestiaModularMenu.Submenu(hair.transform, StockStyle, colors[0].icon);
        SelestiaModularMenu.Item(stock.transform, colors[0]).label = "原色";
        SelestiaModularMenu.Item(stock.transform, colors[1]).label = "挑染";
        foreach (var choice in choices.Except(colors))
        {
            if ((choice.name == SelestiaFancyHair.Root || choice.name == SelestiaHushHair.Root) &&
                !SelestiaHairSetup.IncludesHairstyle(avatar.transform, choice.name)) continue;
            SelestiaModularMenu.Item(hair.transform, choice);
        }
        SelestiaHairStyleMenu.Bind(hair.transform);
        installer.menuToAppend = null;
    }

    internal static Control MigratableHalo(VRCExpressionsMenu parent)
    {
        var halo = SelestiaModularMenu.ParameterControl(parent, "Halo");
        return halo?.parameter?.name == "Halo" && halo.type == Control.ControlType.Toggle && halo.value == 1 ? halo : null;
    }

    internal static void Exclude(VRCAvatarDescriptor avatar, VRCExpressionsMenu parent)
    {
        // Omitting the new submenu alone leaves the legacy Halo toggle, its saved value and both stock meshes.
        bool Headwear(string name) => name is "Halo" or OutfitHalo or Ribbon;
        parent.controls.RemoveAll(control => Headwear(control.parameter?.name));
        var parameters = avatar.expressionParameters;
        parameters.parameters = parameters.parameters.Where(p => p == null || !Headwear(p.name)).ToArray();
        UnityEditor.EditorUtility.SetDirty(parent);
        UnityEditor.EditorUtility.SetDirty(parameters);
        var halo = avatar.GetComponentsInChildren<Transform>(true).Single(t => t.name == HaloObject);
        var ribbon = avatar.transform.Find(SelestiaHairSetup.Headband);
        foreach (var part in new[] { halo.gameObject, ribbon.gameObject })
        {
            part.SetActive(false);
            part.tag = ModularRigUtility.EditorOnlyTag;
            ModularRigUtility.RecordPrefabModification(part);
        }
    }

    internal static void InstallMenu(VRCAvatarDescriptor avatar, Transform owner, VRCExpressionsMenu parent)
    {
        var halo = MigratableHalo(parent);
        if (halo == null) return;
        var menu = SelestiaModularMenu.Submenu(owner, Accessories, halo.icon);
        menu.gameObject.AddComponent<ModularAvatarMenuInstaller>().installTargetMenu = parent;
        var parameters = menu.gameObject.AddComponent<ModularAvatarParameters>();
        bool stockOutfit = SelestiaStock.HasStockGarments(avatar.transform);
        void Add(string label, string name, bool initial, Texture2D icon = null)
        {
            parameters.parameters.Add(new ParameterConfig { nameOrPrefix = name, syncType = ParameterSyncType.Bool,
                saved = true, hasExplicitDefaultValue = true, defaultValue = initial ? 1 : 0 });
            SelestiaModularMenu.Item(menu.transform, new Control { name = label, type = Control.ControlType.Toggle,
                value = 1, icon = icon, parameter = new Control.Parameter { name = name } });
        }
        Add("光环", stockOutfit ? "Halo" : OutfitHalo, stockOutfit, halo.icon);
        Add("原发缎带", Ribbon, true);
    }

    internal static void Apply(VRCAvatarDescriptor avatar, AnimatorServicesContext services, VirtualAnimatorController fx)
    {
        var ribbon = avatar.transform.Find(SelestiaHairSetup.Headband).gameObject;
        string ribbonPath = services.ObjectPathRemapper.GetVirtualPathForObject(ribbon);
        var native = fx.Layers.Single(l => l.Name == SelestiaHairSetup.Feature);
        // Older generated color clips also key the ribbon. Its saved toggle owns visibility on both colors.
        foreach (var clip in native.StateMachine.AllStates().Select(s => s.Motion).OfType<VirtualClip>())
            clip.SetFloatCurve(ribbonPath, typeof(GameObject), "m_IsActive", null);

        var parameters = avatar.expressionParameters;
        var haloParameter = SelestiaStock.HasStockGarments(avatar.transform) ? null : parameters.FindParameter(OutfitHalo);
        haloParameter ??= parameters.FindParameter("Halo");
        if (haloParameter != null)
        {
            var halo = avatar.GetComponentsInChildren<Transform>(true).Single(t => t.name == HaloObject).gameObject;
            BindToggle(services, fx, "Halo", haloParameter.name, halo, haloParameter.defaultValue != 0);
        }
        BindToggle(services, fx, Ribbon, Ribbon, ribbon, parameters.FindParameter(Ribbon).defaultValue != 0);
    }

    private static void BindToggle(AnimatorServicesContext services, VirtualAnimatorController fx, string layerName,
        string parameter, GameObject target, bool initial)
    {
        target.SetActive(initial);
        fx.Parameters = fx.Parameters.SetItem(parameter, new AnimatorControllerParameter
            { name = parameter, type = AnimatorControllerParameterType.Bool, defaultBool = initial });
        var layer = fx.Layers.Single(l => l.Name == layerName);
        // Reuse the stock layer's position so indexed layer-control behaviours keep their targets.
        var machine = VirtualStateMachine.Create(services.ControllerContext.CloneContext, layerName);
        layer.StateMachine = machine;
        string path = services.ObjectPathRemapper.GetVirtualPathForObject(target);
        VirtualState CreateState(bool shown)
        {
            string label = shown ? "Shown" : "Hidden";
            var clip = VirtualClip.Create(layerName + " " + label);
            clip.SetFloatCurve(path, typeof(GameObject), "m_IsActive", AnimationCurve.Constant(0, 1f / 60, shown ? 1 : 0));
            var state = machine.AddState(label, clip);
            state.WriteDefaultValues = true;
            return state;
        }
        var on = CreateState(true);
        var off = CreateState(false);
        machine.DefaultState = initial ? on : off;
        void Transition(VirtualState from, VirtualState to, AnimatorConditionMode mode)
        {
            var change = VirtualStateTransition.Create();
            change.SetDestination(to);
            change.Duration = 0;
            change.ExitTime = null;
            change.HasFixedDuration = true;
            change.Conditions = ImmutableList.Create(new AnimatorCondition { parameter = parameter, mode = mode });
            from.Transitions = from.Transitions.Add(change);
        }
        Transition(on, off, AnimatorConditionMode.IfNot);
        Transition(off, on, AnimatorConditionMode.If);
    }
}
