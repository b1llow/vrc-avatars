using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Layer = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.AnimLayerType;
using Blendable = VRC.SDKBase.VRC_AnimatorLayerControl.BlendableLayer;
using Setup = SelestiaDynamicExpressionSetup;
using Object = UnityEngine.Object;

[assembly: ExportsPlugin(typeof(SelestiaResceryModule))]
[assembly: ExportsPlugin(typeof(SelestiaResceryInputLayers))]

// Keep the pre-merge snapshot independent of the assembly plugin, which runs after MA and fixed clothing.
public sealed class SelestiaResceryInputLayers : Plugin<SelestiaResceryInputLayers>
{
    public override string QualifiedName => "selestia.avatar.rescery-input-layers";

    protected override void Configure()
    {
        InPhase(BuildPhase.Transforming).BeforePlugin("nadena.dev.modular-avatar")
            .WithRequiredExtension(typeof(AnimatorServicesContext), s => s.Run("Record cross-playable input slots", SelestiaResceryModule.CaptureInput));
    }
}

public sealed class SelestiaResceryModule : Plugin<SelestiaResceryModule>
{
    internal const string DynamicEnabled = "SA_DynamicExpressionsEnabled";

    public override string QualifiedName => "selestia.avatar.rescery";
    public override string DisplayName => "Selestia dynamic expressions";

    private sealed class Sources
    {
        public AnimatorController Fx, Additive;
        public ModularAvatarMergeAnimator FxMerge, AdditiveMerge;
        public readonly LayerOrigins FxLayers = new(), AdditiveLayers = new();
    }

    protected override void Configure()
    {
        // NadeSystem identifies its vendor controller before this module commits virtual controllers.
        var resolve = InPhase(BuildPhase.Resolving).AfterPlugin("selestia.avatar.nade-system").BeforePlugin("nadena.dev.modular-avatar")
            .BeforePlugin("selestia.avatar.expression-controls");
        resolve.Run("Install dynamic expression modules", Prepare);
        resolve.WithRequiredExtension(typeof(AnimatorServicesContext), s => s.Run("Identify purchased layers", Identify));
        var transform = InPhase(BuildPhase.Transforming).AfterPlugin("nadena.dev.modular-avatar")
            .BeforePlugin("selestia.avatar.expression-controls").BeforePlugin("com.zhuozhi.ma2btpro");
        transform.WithRequiredExtension(typeof(AnimatorServicesContext), s => s.Run("Locate merged expression layers", Locate));
        transform.Run("Resolve dynamic expression handoff", Assemble);
    }

    private static AnimatorController Controller(VRCAvatarDescriptor avatar, Layer type) =>
        (AnimatorController)avatar.baseAnimationLayers.Single(slot => slot.type == type).animatorController;

    private static void Prepare(BuildContext context)
    {
        var avatar = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
        var effects = avatar ? avatar.transform.Find(Setup.EffectsName) : null;
        if (!effects) return;
        if (!Setup.HasResceryModule(avatar)) return;
        var fx = avatar.baseAnimationLayers?.FirstOrDefault(slot => slot.type == Layer.FX).animatorController as AnimatorController;
        if (!fx) throw new InvalidOperationException("Dynamic expressions require the avatar's custom FX controller.");
        var source = context.GetState<Sources>();
        source.Fx = Setup.VendorFx();
        source.Additive = Setup.VendorAdditive();
        source.FxLayers.Remember(fx, source.Fx);
        // Resolve the same idle controller as NDMF when the SDK descriptor uses its default Additive.
        var additive = VRChatPlatformAnimatorBindings.Instance.GetInnateControllers(avatar.gameObject)
            .Single(slot => Equals(slot.Item1, Layer.Additive)).Item2;
        while (additive is AnimatorOverrideController overrides) additive = overrides.runtimeAnimatorController;
        source.AdditiveLayers.Remember((AnimatorController)additive, source.Additive);
        source.FxMerge = Setup.VendorMerge(effects.gameObject, Layer.FX, source.Fx);
        source.AdditiveMerge = Setup.VendorMerge(effects.gameObject, Layer.Additive, source.Additive);
        SelestiaBuildMenus.GetBuildKey(context);
        PrepareControls(context, avatar, effects.gameObject, source.Fx);
    }

    private static void Identify(BuildContext context)
    {
        var source = context.GetState<Sources>();
        if (!source.Fx) return;
        var controllers = context.Extension<AnimatorServicesContext>().ControllerContext.Controllers;
        source.FxLayers.Identify(controllers[Layer.FX], controllers[source.FxMerge]);
        source.AdditiveLayers.Identify(controllers[Layer.Additive], controllers[source.AdditiveMerge]);
    }

    internal static void CaptureInput(BuildContext context)
    {
        var source = context.GetState<Sources>();
        if (!source.Fx) return;
        var avatar = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
        var controllers = context.Extension<AnimatorServicesContext>().ControllerContext.Controllers;
        source.FxLayers.CaptureInput(controllers[Layer.FX], Controller(avatar, Layer.FX));
        source.AdditiveLayers.CaptureInput(controllers[Layer.Additive], Controller(avatar, Layer.Additive));
    }

    // MA normally moves the original virtual layers. Editing a native controller between passes
    // makes NDMF reclone it, so also retain the source state machines tracked by its object registry.
    private sealed class LayerOrigins
    {
        private VirtualLayer[] descriptor, purchased, input;
        private AnimatorControllerLayer[] authoredDescriptor, authoredPurchase, nativeInput;
        private int[] descriptorSlots, purchasedSlots, inputSlots;

        public void Remember(AnimatorController original, AnimatorController incoming)
        {
            authoredDescriptor = original.layers;
            authoredPurchase = incoming.layers;
        }

        public void Identify(VirtualAnimatorController original, VirtualAnimatorController incoming)
        {
            descriptor = original.Layers.ToArray();
            purchased = incoming.Layers.ToArray();
        }

        public void CaptureInput(VirtualAnimatorController controller, AnimatorController native)
        {
            input = controller.Layers.ToArray();
            nativeInput = native ? native.layers : authoredDescriptor;
        }

        public void Locate(VirtualAnimatorController controller)
        {
            var layers = controller.Layers.ToList();
            // NDMF prunes empty descriptor layers. Preserve the hole in the source-index map.
            descriptorSlots = descriptor.Select(layer => layers.IndexOf(layer)).ToArray();
            purchasedSlots = purchased.Select(layer => layers.IndexOf(layer)).ToArray();
            inputSlots = input.Select(layer => layers.IndexOf(layer)).ToArray();
        }

        public LayerOrder Order(AnimatorController controller, Layer playable)
        {
            var merged = controller.layers;
            var bySource = merged.Select((layer, index) => (layer, index)).Where(item => item.layer.stateMachine)
                .ToLookup(item => ObjectRegistry.GetReference(item.layer.stateMachine), item => item.index);
            void Recover(AnimatorControllerLayer[] authored, int[] slots, HashSet<int> claimed)
            {
                for (int i = 0; i < Math.Min(slots.Length, authored.Length); i++)
                {
                    if (slots[i] >= 0 || !authored[i].stateMachine) continue;
                    var origin = ObjectRegistry.GetReference(authored[i].stateMachine);
                    var matches = bySource[origin].Where(slot => !claimed.Contains(slot)).ToArray();
                    if (matches.Length > 1) matches = matches.Where(slot => merged[slot].name == authored[i].name).ToArray();
                    if (matches.Length > 1)
                        throw new InvalidOperationException($"Ambiguous source state machine for {playable} layer '{authored[i].name}' after a native controller edit.");
                    if (matches.Length == 0) continue; // MA can prune an empty descriptor layer.
                    slots[i] = matches[0];
                    claimed.Add(slots[i]);
                }
            }
            var claimed = descriptorSlots.Concat(purchasedSlots).Where(i => i >= 0).ToHashSet();
            Recover(authoredDescriptor, descriptorSlots, claimed);
            Recover(authoredPurchase, purchasedSlots, claimed);
            Recover(nativeInput, inputSlots, inputSlots.Where(i => i >= 0).ToHashSet());
            return new LayerOrder(controller, merged, authoredPurchase, descriptorSlots, purchasedSlots, playable, inputSlots);
        }
    }

    private static void Locate(BuildContext context)
    {
        var source = context.GetState<Sources>();
        if (!source.Fx) return;
        var controllers = context.Extension<AnimatorServicesContext>().ControllerContext.Controllers;
        source.FxLayers.Locate(controllers[Layer.FX]);
        source.AdditiveLayers.Locate(controllers[Layer.Additive]);
    }

    internal sealed class LayerOrder
    {
        public readonly AnimatorController Controller;
        private readonly AnimatorControllerLayer[] Final;
        public readonly AnimatorControllerLayer[] Purchased;
        private readonly AnimatorControllerLayer[] descriptor;
        private readonly int[] mergedIndices, inputIndices;
        private readonly Layer playable;

        internal LayerOrder(AnimatorController controller, AnimatorControllerLayer[] merged, AnimatorControllerLayer[] authored,
            int[] descriptorSlots, int[] purchasedSlots, Layer playable, int[] inputSlots = null)
        {
            Controller = controller;
            this.playable = playable;
            descriptor = descriptorSlots.Where(i => i >= 0).Select(i => merged[i]).ToArray();
            Purchased = new AnimatorControllerLayer[authored.Length];
            for (int i = 0; i < authored.Length; i++)
            {
                int slot = i < purchasedSlots.Length ? purchasedSlots[i] : -1;
                if (slot < 0 || slot >= merged.Length || merged[slot].name != authored[i].name)
                    throw new InvalidOperationException($"Missing purchased {playable} layer '{authored[i].name}' in '{controller.name}' after Modular Avatar merge.");
                Purchased[i] = merged[slot];
                Purchased[i].defaultWeight = authored[i].defaultWeight;
            }
            var retained = merged.Except(Purchased).ToList();
            // Leave the original descriptor eyes and other MA contributions in their authored order.
            int boundary = playable == Layer.FX ? Array.IndexOf(merged, RequiredDescriptor("Facial_cheek")) :
                descriptorSlots.DefaultIfEmpty(-1).Max() + 1;
            int at = merged.Take(boundary).Count(retained.Contains);
            retained.InsertRange(at, Purchased);
            Final = retained.ToArray();
            mergedIndices = merged.Select(layer => Array.IndexOf(Final, layer)).ToArray();
            inputIndices = (inputSlots ?? descriptorSlots).Select(i => i < 0 ? -1 : mergedIndices[i]).ToArray();
        }

        private AnimatorControllerLayer FindNamed(AnimatorControllerLayer[] source, string name, string owner, bool required)
        {
            var matches = source.Where(layer => layer.name == name).ToArray();
            if (matches.Length > 1 || required && matches.Length == 0)
                throw new InvalidOperationException($"Expected one {owner} {playable} layer '{name}' in '{Controller.name}', found {matches.Length}.");
            return matches.FirstOrDefault();
        }

        public AnimatorControllerLayer RequiredPurchased(string name) => FindNamed(Purchased, name, "purchased", true);
        public AnimatorControllerLayer RequiredDescriptor(string name) => FindNamed(descriptor, name, "descriptor", true);
        public AnimatorControllerLayer OptionalDescriptor(string name) => FindNamed(descriptor, name, "descriptor", false);

        public int FinalIndex(AnimatorControllerLayer layer)
        {
            int index = Array.IndexOf(Final, layer);
            if (index < 0) throw new InvalidOperationException($"Missing {playable} target layer '{layer.name}' in '{Controller.name}'.");
            return index;
        }

        public int MergedIndex(int index) => index >= 0 && index < mergedIndices.Length && mergedIndices[index] >= 0 ? mergedIndices[index] :
            throw new InvalidOperationException($"Invalid merged {playable} layer {index} in '{Controller.name}'.");

        public int InputIndex(int index) => index >= 0 && index < inputIndices.Length && inputIndices[index] >= 0 ? inputIndices[index] :
            throw new InvalidOperationException($"Invalid descriptor {playable} layer {index} in '{Controller.name}'.");

        public void Commit()
        {
            foreach (var layer in Final.Where(l => l.syncedLayerIndex >= 0))
                layer.syncedLayerIndex = MergedIndex(layer.syncedLayerIndex);
            Controller.layers = Final;
        }
    }

    private static void Assemble(BuildContext context)
    {
        var source = context.GetState<Sources>();
        if (!source.Fx) return;
        var avatar = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
        var fx = source.FxLayers.Order(Controller(avatar, Layer.FX), Layer.FX);
        var additive = source.AdditiveLayers.Order(Controller(avatar, Layer.Additive), Layer.Additive);
        foreach (var slot in avatar.baseAnimationLayers.Concat(avatar.specialAnimationLayers))
        {
            if (!(slot.animatorController is AnimatorController controller) || slot.isDefault) continue;
            var controls = controller.GetBehaviours<VRCAnimatorLayerControl>().Distinct().ToArray();
            foreach (var control in controls)
            {
                var target = control.playable == Blendable.FX ? fx : control.playable == Blendable.Additive ? additive : null;
                if (target == null) continue;
                if (!context.IsTemporaryAsset(control)) throw new InvalidOperationException("Expected a cloned layer control on " + controller.name);
                // NDMF remaps references inside the originating playable. References into a
                // different playable address its last input layout, including native edits before MA.
                control.layer = target.Controller == controller ? target.MergedIndex(control.layer) : target.InputIndex(control.layer);
            }
        }
        if (!context.IsTemporaryAsset(fx.Controller) || !context.IsTemporaryAsset(additive.Controller))
            throw new InvalidOperationException("The rescery assembly pass requires build copies of both playables.");
        fx.Commit();
        additive.Commit();
        RestoreHandTargets(source.Fx, fx);
        // At this stage MA has resolved the add-on's public toggle names into the descriptor,
        // including on build clones that no longer have a connection to the authoring prefabs.
        bool hasFaceTracking = avatar.enableFaceTracking &&
            avatar.expressionParameters.FindParameter("FT/EyeTrackingEnabled")?.valueType == VRCExpressionParameters.ValueType.Bool &&
            avatar.expressionParameters.FindParameter("FT/MouthTrackingEnabled")?.valueType == VRCExpressionParameters.ValueType.Bool;
        Setup.ConfigureMergedControllers(fx, additive, hasFaceTracking);
    }

    private static void RestoreHandTargets(AnimatorController source, LayerOrder order)
    {
        // The vendor's weight behaviours explicitly address slots 1 and 2 on the stock
        // Selestia, external to the purchased controller. MA sees those as internal indices.
        const string name = "DE-Expression Layer Control";
        var built = order.RequiredPurchased(name).stateMachine;
        var vendor = source.layers.Single(layer => layer.name == name).stateMachine;
        foreach (string stateName in new[] { "Weight 0", "Weight 1" })
        {
            var original = vendor.states.Single(s => s.state.name == stateName).state;
            var authored = original.behaviours.OfType<VRCAnimatorLayerControl>().ToArray();
            var state = built.states.Single(s => s.state.name == stateName).state;
            var controls = state.behaviours.OfType<VRCAnimatorLayerControl>().ToArray();
            if (controls.Length != 2 || authored.Length != 2) throw new InvalidOperationException("Expected both stock-hand controls on " + state.name);
            for (int i = 0; i < authored.Length; i++)
            {
                string target = authored[i].layer == 1 ? "Left Hand" : authored[i].layer == 2 ? "Right Hand" : null;
                if (authored[i].playable != Blendable.FX || target == null)
                    throw new InvalidOperationException("Unrecognized purchased layer control on " + state.name);
                controls[i].layer = order.FinalIndex(order.RequiredDescriptor(target));
            }
        }
    }

    private static void PrepareControls(BuildContext context, VRCAvatarDescriptor avatar, GameObject module, AnimatorController fx)
    {
        var vendorMenu = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(Setup.VendorMenuPath);
        if (!vendorMenu) throw new InvalidOperationException("Missing purchased dynamic expression menu.");
        var menu = Object.Instantiate(vendorMenu);
        var master = menu.controls.Single(c => c.parameter?.name == Setup.VendorEnabled);
        master.name = "启用动态表情";
        master.parameter.name = DynamicEnabled;
        master.type = VRCExpressionsMenu.Control.ControlType.Toggle;
        master.value = 1;
        menu.controls.RemoveAll(c => Retired(c.parameter?.name));
        var selectors = menu.controls.Single(c => c.subMenu && c.subMenu.controls.Any(child => child.parameter?.name == "DE-L R C"));
        selectors.subMenu = Object.Instantiate(selectors.subMenu);
        selectors.subMenu.controls.RemoveAll(c => Retired(c.parameter?.name));
        var ui = menu.controls.Single(c => c.parameter?.name == "DE-UI off");
        ui.name = "本地表情UI";
        ui.parameter.name = Setup.LocalExpressionUI;
        ui.value = 1;

        var root = avatar.expressionsMenu;
        var facial = SelestiaMainMenus.FacialMenu(root);
        var items = avatar.GetComponentsInChildren<ModularAvatarMenuItem>(true);
        var extracted = items.Where(item => item.Control?.name == "动态表情").ToArray();
        foreach (var item in extracted) item.Control.subMenu = menu;
        var existing = SelestiaMainMenus.FindDynamic(root);
        if (existing != null)
        {
            // Clone the path from the root to this entry, including Avatar Extra when present.
            // MA installers and extracted menu items must follow the corresponding copies.
            var copies = new Dictionary<VRCExpressionsMenu, VRCExpressionsMenu>();
            var visitedMenus = new HashSet<VRCExpressionsMenu>();
            VRCExpressionsMenu ReplaceEntry(VRCExpressionsMenu current)
            {
                if (!current || !visitedMenus.Add(current)) return null;
                for (int i = 0; i < current.controls.Count; i++)
                {
                    var control = current.controls[i];
                    var replacement = control == existing ? menu : ReplaceEntry(control.subMenu);
                    if (!replacement) continue;
                    var copy = Object.Instantiate(current);
                    copy.controls[i].subMenu = replacement;
                    copies.Add(current, copy);
                    return copy;
                }
                return null;
            }
            var rootCopy = ReplaceEntry(root);
            if (!rootCopy) throw new InvalidOperationException("Could not resolve the path to the dynamic expression menu.");
            avatar.expressionsMenu = rootCopy;
            foreach (var item in items)
                if (item.Control?.subMenu && copies.TryGetValue(item.Control.subMenu, out var copy)) item.Control.subMenu = copy;
            foreach (var installer in avatar.GetComponentsInChildren<ModularAvatarMenuInstaller>(true))
                if (installer.installTargetMenu && copies.TryGetValue(installer.installTargetMenu, out var copy)) installer.installTargetMenu = copy;
        }
        else if (extracted.Length == 0)
        {
            if (!facial) throw new InvalidOperationException("Missing Selestia facial menu for dynamic expressions.");
            var entry = SelestiaModularMenu.Item(module.transform, new VRCExpressionsMenu.Control { name = "动态表情",
                type = VRCExpressionsMenu.Control.ControlType.SubMenu, icon = menu.controls.FirstOrDefault(c => c.icon)?.icon, subMenu = menu });
            entry.gameObject.AddComponent<ModularAvatarMenuInstaller>().installTargetMenu = facial;
        }
        var parameters = module.GetComponent<ModularAvatarParameters>();
        if (!parameters) parameters = module.AddComponent<ModularAvatarParameters>();
        var settings = new List<ParameterConfig>();
        void Add(string name, ParameterSyncType type, bool local = false, bool saved = false, float value = 0, int width = 0)
        {
            settings.Add(new ParameterConfig { nameOrPrefix = name, syncType = type, localOnly = local, saved = saved,
                defaultValue = value, hasExplicitDefaultValue = true, bitWidth = width });
        }
        Add(DynamicEnabled, ParameterSyncType.Bool, saved: true, value: 1, width: 1);
        Add(Setup.LeftGesture, ParameterSyncType.Int, width: 3);
        Add(Setup.RightGesture, ParameterSyncType.Int, width: 3);
        Add(Setup.LocalExpressionUI, ParameterSyncType.Bool, local: true, saved: true);
        settings.Add(new ParameterConfig { nameOrPrefix = Setup.AcceptedMouth, syncType = ParameterSyncType.Float, bitWidth = 8,
            representation = ParameterRepresentation.Unsigned, useCustomLerpDuration = true, customLerpDuration = 0, hasExplicitDefaultValue = true });
        var visited = new HashSet<VRCExpressionsMenu>();
        var declared = new HashSet<string>();
        void Walk(VRCExpressionsMenu current)
        {
            if (!current || !visited.Add(current)) return;
            foreach (var control in current.controls)
            {
                string name = control.parameter?.name;
                if (name != null && name.StartsWith("DE-", StringComparison.Ordinal) && declared.Add(name))
                {
                    var source = fx.parameters.Single(p => p.name == name && p.type == AnimatorControllerParameterType.Bool);
                    Add(name, ParameterSyncType.Bool, value: source.defaultBool ? 1 : 0);
                }
                Walk(control.subMenu);
            }
        }
        Walk(menu);
        var owned = settings.Select(p => p.nameOrPrefix).ToHashSet();
        parameters.parameters = parameters.parameters.Where(p => !owned.Contains(p.nameOrPrefix)).Concat(settings).ToList();
        var original = avatar.expressionParameters;
        if (original.parameters.Any(p => p != null && (owned.Contains(p.name) || Retired(p.name) || p.name == "DE-UI off")))
        {
            var copy = Object.Instantiate(original);
            copy.parameters = copy.parameters.Where(p => p == null || !owned.Contains(p.name) && !Retired(p.name) && p.name != "DE-UI off").ToArray();
            context.AssetSaver.SaveAsset(copy);
            avatar.expressionParameters = copy;
        }
    }

    private static bool Retired(string name) => name == Setup.FixedFace || name == Setup.Pause;
}
