using System;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Blendable = VRC.SDKBase.VRC_AnimatorLayerControl.BlendableLayer;
using Layer = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.AnimLayerType;
using Object = UnityEngine.Object;

[assembly: ExportsPlugin(typeof(SelestiaNativeControllerEditChecks))]

public sealed class SelestiaNativeControllerEditChecks : Plugin<SelestiaNativeControllerEditChecks>
{
    private const string Marker = "Independent layer state";
    private static bool testing;
    private static bool defaultAdditive;
    public override string QualifiedName => "selestia.validation.native-controller-edit";

    protected override void Configure()
    {
        // Register this third-party-style pass only during this regression's synchronous build.
        if (testing) InPhase(BuildPhase.Generating).Run("Edit native FX before MA merge", EditNative);
    }

    private static AnimatorController Controller(VRCAvatarDescriptor avatar, Layer type) =>
        (AnimatorController)avatar.baseAnimationLayers.Single(slot => slot.type == type).animatorController;

    private static AnimatorState AddLayer(AnimatorController controller, string name)
    {
        var machine = new AnimatorStateMachine { name = name };
        var state = machine.AddState(Marker);
        state.writeDefaultValues = true;
        state.motion = AssetDatabase.LoadAssetAtPath<AnimationClip>(SelestiaDynamicExpressionSetup.VendorPath + "/Animation/Empty空.anim");
        controller.layers = controller.layers.Append(new AnimatorControllerLayer { name = name, stateMachine = machine, defaultWeight = 1f }).ToArray();
        return state;
    }

    private static void EditNative(BuildContext context)
    {
        var avatar = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
        var fx = Controller(avatar, Layer.FX);
        var additive = Controller(avatar, Layer.Additive);
        var effects = avatar.transform.Find(SelestiaDynamicExpressionSetup.EffectsName);
        var vendor = (AnimatorController)effects.GetComponents<ModularAvatarMergeAnimator>().Single(m => m.layerType == Layer.FX).animator;
        if (new[] { fx, additive, vendor }.Any(c => !context.IsTemporaryAsset(c))) throw new InvalidOperationException("Expected native build copies.");
        int hand = Array.FindIndex(fx.layers, l => l.name == "Left Hand");
        if (hand < 0) throw new InvalidOperationException("Expected the descriptor's Left Hand.");
        var independentHand = AddLayer(fx, "Left Hand");
        if (defaultAdditive)
        {
            int idle = Array.FindIndex(additive.layers, l => l.name == "Idle");
            if (idle < 0) throw new InvalidOperationException("Expected the SDK default Additive Idle layer.");
            var target = independentHand.AddStateMachineBehaviour<VRCAnimatorLayerControl>();
            target.playable = Blendable.Additive;
            target.layer = idle;
        }
        var cross = AddLayer(additive, "Native cross-playable");
        foreach (int index in new[] { hand, fx.layers.Length - 1 })
        {
            var target = cross.AddStateMachineBehaviour<VRCAnimatorLayerControl>();
            target.playable = Blendable.FX;
            target.layer = index;
        }
        AddLayer(vendor, "Independent purchased-controller edit");
    }

    [MenuItem("Selestia/Validate Dynamic Expressions After Native Controller Edits")]
    public static void Verify()
    {
        foreach (var (key, useDefault) in new[] { ("Original", false), ("VelvetCurse", false), ("Original", true) })
        {
            var scene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.ScenePath(key));
            var other = new AnimatorController { name = "Independent hand" };
            var independent = AddLayer(other, "Right Hand");
            var machine = other.layers[0].stateMachine;
            try
            {
                var source = SelestiaOutfitVariants.Avatar(scene);
                if (useDefault)
                {
                    var descriptor = source.GetComponent<VRCAvatarDescriptor>();
                    var slots = descriptor.baseAnimationLayers;
                    int slot = Array.FindIndex(slots, layer => layer.type == Layer.Additive);
                    if (slot < 0) throw new InvalidOperationException("Missing Additive playable in fixture.");
                    slots[slot].isDefault = true;
                    slots[slot].animatorController = null;
                    descriptor.baseAnimationLayers = slots;
                }
                var node = new GameObject(other.name);
                node.transform.SetParent(source.transform, false);
                var merge = node.AddComponent<ModularAvatarMergeAnimator>();
                merge.animator = other;
                merge.layerType = Layer.FX;
                merge.layerPriority = -10;
                merge.pathMode = MergeAnimatorPathMode.Absolute;
                testing = true;
                defaultAdditive = useDefault;
                var context = AvatarPreviewBuild.CompilePreview(source, scene, out var built);
                if (!context.Successful) throw new InvalidOperationException(string.Join("\n", context.ErrorReport.Errors.Select(e => e.TheError)
                    .Where(e => e.Severity >= ErrorSeverity.Error).Select(e => e.ToMessage())));
                var avatar = built.GetComponent<VRCAvatarDescriptor>();
                var fx = Controller(avatar, Layer.FX).layers;
                bool Other(AnimatorControllerLayer layer) => layer.stateMachine.defaultState?.name == Marker;
                int Hand(string name, bool added) => Array.FindIndex(fx, l => l.name == name && Other(l) == added);
                int left = Hand("Left Hand", false), right = Hand("Right Hand", false);
                int nativeLeft = Hand("Left Hand", true), mergedRight = Hand("Right Hand", true);
                var additive = Controller(avatar, Layer.Additive).layers;
                var cross = additive.Single(l => l.name == "Native cross-playable").stateMachine.defaultState
                    .behaviours.OfType<VRCAnimatorLayerControl>().Where(c => c.playable == Blendable.FX).Select(c => c.layer);
                if (left < 0 || nativeLeft < 0 || mergedRight < 0 || right <= mergedRight || !cross.SequenceEqual(new[] { left, nativeLeft }) ||
                    !fx.Any(l => l.name == "Independent purchased-controller edit" && Other(l)))
                    throw new InvalidOperationException(key + " lost an independent layer or the cross-playable hand target after a native controller edit.");
                if (useDefault)
                {
                    int idle = Array.FindIndex(additive, layer => layer.name == "Idle");
                    var target = fx[nativeLeft].stateMachine.defaultState.behaviours.OfType<VRCAnimatorLayerControl>().Single();
                    if (idle < 0 || target.playable != Blendable.Additive || target.layer != idle)
                        throw new InvalidOperationException("The native FX edit lost its cross-playable reference to the SDK default Idle.");
                }
                var weights = fx.Single(l => l.name == "DE-Expression Layer Control").stateMachine;
                foreach (string name in new[] { "Weight 0", "Weight 1" })
                {
                    var state = weights.states.Single(s => s.state.name == name).state;
                    var targets = state.behaviours.OfType<VRCAnimatorLayerControl>().Where(c => c.playable == Blendable.FX).Select(c => c.layer).OrderBy(i => i);
                    if (!targets.SequenceEqual(new[] { left, right }.OrderBy(i => i))) throw new InvalidOperationException(key + " " + name + " targets the wrong hands.");
                }
                Debug.Log("SELESTIA_NATIVE_CONTROLLER_EDIT_PASS " + key + (useDefault ? " with SDK default Additive" : ""));
            }
            finally
            {
                testing = false;
                defaultAdditive = false;
                EditorSceneManager.ClosePreviewScene(scene);
                Object.DestroyImmediate(other);
                Object.DestroyImmediate(machine);
                Object.DestroyImmediate(independent);
            }
        }
    }
}
