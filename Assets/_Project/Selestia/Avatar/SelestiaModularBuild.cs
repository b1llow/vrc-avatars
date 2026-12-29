using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using zhuozhi.MA2BTPro;

[assembly: ExportsPlugin(typeof(SelestiaModularBuild))]

[RunsOnPlatforms(WellKnownPlatforms.VRChatAvatar30)]
public sealed class SelestiaModularBuild : Plugin<SelestiaModularBuild>
{
    public override string QualifiedName => "selestia.avatar.modular-build";
    public override string DisplayName => "Selestia modular wardrobe";

    protected override void Configure()
    {
        InPhase(BuildPhase.Resolving).AfterPlugin("project.modular.flight").BeforePlugin("selestia.avatar.expression-controls")
            .BeforePlugin("nadena.dev.modular-avatar").Run("Prepare Selestia modules", Prepare);
        InPhase(BuildPhase.Transforming).AfterPlugin("nadena.dev.modular-avatar")
            .BeforePlugin(ModularBuildOptimization.BlendTreeConverterPlugin).WithRequiredExtension(typeof(AnimatorServicesContext),
                sequence => sequence.Run("Resolve optional hairstyles", ResolveHair));
        InPhase(BuildPhase.Optimizing).AfterPlugin(ModularBuildOptimization.AvatarOptimizerPlugin)
            .AfterPlugin(ModularBuildOptimization.TextureCompressorPlugin).Run("Check final FX Write Defaults", context =>
            {
                var avatar = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
                if (avatar?.expressionParameters?.FindParameter(SelestiaHairSetup.Lavender) == null) return;
                var slot = avatar.baseAnimationLayers.Single(layer => layer.type == VRCAvatarDescriptor.AnimLayerType.FX);
                if (slot.animatorController is not AnimatorController fx)
                    throw new InvalidOperationException("Missing compiled Selestia FX controller.");
                RequireWriteDefaults(fx);
            });
    }

    private static void Prepare(BuildContext context)
    {
        var root = context.AvatarRootTransform;
        var hair = root.Find(SelestiaHairSetup.Feature);
        if (!hair) return;
        UpgradeRestoredWardrobe(context);
        // Old generated scenes serialized the flag as false. Limit the migration to our controllers.
        var rig = ModularFlightModule.FindRig(root);
        foreach (var merge in root.GetComponentsInChildren<ModularAvatarMergeAnimator>(true))
        {
            string path = AssetDatabase.GetAssetPath(merge.animator);
            if (merge.transform == hair || merge.transform == rig ||
                (path.StartsWith(SelestiaPaths.Outfits + "/", StringComparison.Ordinal) &&
                 path.EndsWith("/Clothing.controller", StringComparison.Ordinal))) merge.matchAvatarWriteDefaults = true;
        }
        if (root.TryGetComponent<MAToBlendTreePro>(out var converter)) ModularBuildOptimization.ConfigureReactiveConverter(converter);

        if (SelestiaHairSetup.IncludesHairstyle(root, SelestiaHushHair.Root)) return;
        bool fancy = SelestiaHairSetup.IncludesHairstyle(root, SelestiaFancyHair.Root);
        var mergeHair = hair.GetComponent<ModularAvatarMergeAnimator>();
        var controllerPath = fancy ? SelestiaFancyHair.Controller : SelestiaHairSetup.AssetPath(SelestiaHairSetup.Feature + ".controller");
        var menuPath = fancy ? SelestiaFancyHair.Entry : SelestiaHairSetup.AssetPath("Hair Entry.asset");
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
        var menu = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(menuPath);
        if (!controller || !menu) throw new InvalidOperationException("Missing the installed hairstyle assets at " + controllerPath + " or " + menuPath);
        mergeHair.animator = controller;
        var installer = hair.GetComponent<ModularAvatarMenuInstaller>();
        if (installer && installer.menuToAppend) installer.menuToAppend = menu;
        if (!fancy) hair.GetComponent<ModularAvatarParameters>().parameters.RemoveAll(p => p.nameOrPrefix == SelestiaFancyHair.Color);
    }

    // The licensed templates predate Rose. Upgrade the disposable clone, not the bound authoring scene.
    private static void UpgradeRestoredWardrobe(BuildContext context)
    {
        var root = context.AvatarRootTransform;
        var hush = root.Find(SelestiaHushHair.Root);
        if (!hush || root.Find(SelestiaNostalgicRose.MeshRoot)) return;
        string key = SelestiaBuildMenus.GetBuildKey(context);
        if (key == null) return;
        var definition = SelestiaAvatars.For(key);
        if (definition.Hairstyles.Contains(SelestiaHairstyle.Hush)) return;
        UnityEngine.Object.DestroyImmediate(hush.gameObject);

        // The fixed-stock pass has already removed the entire clothing menu.
        string primary = definition.Outfits[0].Key;
        if (!definition.Wears(SelestiaAccessory.NostalgicRose) || !root.Find(primary + "/衣服")) return;
        SelestiaNostalgicRose.Install(context.AvatarRootObject, primary, definition.IncludesStock);
        var rose = root.Find(SelestiaNostalgicRose.MeshRoot);
        // NDMF normally unpacks the source before plugins run. Do the same for the two new prefab instances.
        foreach (Transform child in rose)
            PrefabUtility.UnpackPrefabInstance(child.gameObject, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        if (!definition.Has(AvatarModules.WindowsOptimization)) return;
        var optimizer = ModularBuildOptimization.RequireTraceAndOptimize(context.AvatarRootObject);
        ModularBuildOptimization.AddTraceAndOptimizeExclusion(optimizer, rose.gameObject);
        foreach (var renderer in rose.GetComponentsInChildren<Renderer>(true))
            ModularBuildOptimization.AddTraceAndOptimizeExclusion(optimizer, renderer.gameObject);
    }

    private static void ResolveHair(BuildContext context)
    {
        var root = context.AvatarRootTransform;
        if (!root.Find(SelestiaHairSetup.Feature)) return;
        var fx = context.Extension<AnimatorServicesContext>().ControllerContext.Controllers[VRCAvatarDescriptor.AnimLayerType.FX];
        SelestiaHairStyleMenu.Apply(root.GetComponent<VRCAvatarDescriptor>(), fx);
        bool fancyInstalled = root.Find(SelestiaFancyHair.Root);
        bool hushInstalled = root.Find(SelestiaHushHair.Root);
        if (fancyInstalled == hushInstalled) return;
        if (fancyInstalled)
        {
            // Hush shares the saved integer with Fancy. Old Hush values should keep the stock hair visible.
            var visibilityLayer = fx.Layers.Single(l => l.Name == "Fancy Hair Visibility").StateMachine;
            var native = visibilityLayer.DefaultState;
            var fancy = visibilityLayer.States.Single(child => child.State.Name == "Fancy").State;
            var equip = native.Transitions.Single(t => t.DestinationState == fancy);
            equip.Conditions = equip.Conditions.Add(new AnimatorCondition { parameter = SelestiaFancyHair.Color,
                mode = AnimatorConditionMode.Less, threshold = SelestiaHushHair.FirstColor });
            var unavailable = (VirtualStateTransition)fancy.Transitions.Single(t => t.DestinationState == native).Clone();
            unavailable.Conditions = ImmutableList.Create(new AnimatorCondition { parameter = SelestiaFancyHair.Color,
                mode = AnimatorConditionMode.Greater, threshold = SelestiaFancyHair.Colors });
            fancy.Transitions = fancy.Transitions.Add(unavailable);
            return;
        }
        fx.RemoveLayers(l => l.Name == "Fancy Hair Colors");
        var select = fx.Layers.Single(l => l.Name == SelestiaHairSetup.SelectionLayer).StateMachine;
        RemoveStates(select, state => state.Name.StartsWith("Choose ", StringComparison.Ordinal));
        var visibility = fx.Layers.Single(l => l.Name == "Fancy Hair Visibility").StateMachine;
        RemoveStates(visibility, state => state.Name == "Fancy");
        var hush = visibility.States.Single(s => s.State.Name == SelestiaHushHair.Root).State;
        // A saved value from a removed Fancy style selects stock until the wearer chooses a new style.
        var restore = hush.Transitions.Single(t => t.DestinationState == visibility.DefaultState);
        restore.Conditions = restore.Conditions.Select(c => new AnimatorCondition { parameter = c.parameter,
            mode = AnimatorConditionMode.Less, threshold = SelestiaHushHair.FirstColor }).ToImmutableList();
    }

    private static void RemoveStates(VirtualStateMachine machine, Func<VirtualState, bool> remove)
    {
        var removed = machine.States.Select(s => s.State).Where(remove).ToHashSet();
        machine.States = machine.States.RemoveAll(s => removed.Contains(s.State));
        machine.AnyStateTransitions = machine.AnyStateTransitions.RemoveAll(t => removed.Contains(t.DestinationState));
        foreach (var child in machine.States)
            child.State.Transitions = child.State.Transitions.RemoveAll(t => removed.Contains(t.DestinationState));
    }

    internal static void RequireWriteDefaults(AnimatorController fx)
    {
        var errors = new List<string>();
        foreach (var layer in fx.layers)
        {
            var machine = layer.stateMachine;
            if (!machine || layer.blendingMode == AnimatorLayerBlendingMode.Additive) continue;
            if (machine.states.Length == 1 && machine.stateMachines.Length == 0 && machine.anyStateTransitions.Length == 0 &&
                machine.defaultState && machine.defaultState.transitions.Length == 0 && ContainsDirectTree(machine.defaultState.motion)) continue;
            void Visit(AnimatorStateMachine current, string path)
            {
                foreach (var child in current.states)
                    if (!child.state.writeDefaultValues) errors.Add(path + "/" + child.state.name);
                foreach (var sub in current.stateMachines) Visit(sub.stateMachine, path + "/" + sub.stateMachine.name);
            }
            Visit(machine, layer.name);
        }
        if (errors.Count > 0) throw new InvalidOperationException("Write Defaults Off in compiled Selestia FX: " + string.Join(", ", errors));
    }

    private static bool ContainsDirectTree(Motion motion) => motion is BlendTree tree &&
        (tree.blendType == BlendTreeType.Direct || tree.children.Any(child => ContainsDirectTree(child.motion)));
}
