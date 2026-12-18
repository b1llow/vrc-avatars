using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using TrackingType = VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType;

internal sealed partial class SelestiaFaceAudit
{
    private const string GroupTwo = "DE-Group 2";
    internal const string Chew = "DE-chew on";
    internal const string MouthContact = "DE-Bite-Chew_Float";
    private const string ChewIndicator = "DE-Local Chew UI 咀嚼";
    private const string OldFixedFace = "DE-Off exp";
    private const string OldPause = "DE-Pause";
    internal const string LocalExpressionUi = "SA_LocalExpressionUI";
    internal const string ExpressionUiAim = "Dynamic expression/表情UI/Aim";
    internal const string OpenHandFace = "2 Smile睁眼笑";
    private const string EyeTrackingSwitch = "FT/EyeTrackingEnabled";
    private const string MouthTrackingSwitch = "FT/MouthTrackingEnabled";

    internal static bool UsesOpenHandFace(Rig rig)
    {
        return rig.LayerState("FX", SelestiaDynamicExpressionSetup.ExpressionLayer) == OpenHandFace &&
            rig.LayerState("FX", "DE-ECA") == "ECA-2 Smile";
    }

    internal static IEnumerable<VRCExpressionsMenu.Control> AllExpressionControls(VRCExpressionsMenu menu, HashSet<VRCExpressionsMenu> visited)
    {
        if (menu == null || !visited.Add(menu)) yield break;
        foreach (var control in menu.controls)
        {
            yield return control;
            foreach (var child in AllExpressionControls(control.subMenu, visited)) yield return child;
        }
    }

    internal void VerifyStandaloneExpressions(VRCAvatarDescriptor avatar)
    {
        var fx = (AnimatorController)avatar.baseAnimationLayers.Single(slot => slot.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
        AuditDynamicAssembly(avatar, fx, "Compiled avatar");
        AuditRescery(avatar, fx, "Compiled avatar");
        using (var rig = new Rig(this, avatar.gameObject, fx, avatar.expressionParameters, "Standalone rescery"))
        {
            TestDynamicExpressions(rig, "Compiled avatar");
            TestExpressionSuspension(avatar, fx, rig);
        }
        ThrowIfFailed();
    }

    internal static bool HasResceryModule(VRCAvatarDescriptor avatar) => SelestiaDynamicExpressionSetup.HasResceryModule(avatar);

    internal static bool HasRescery(AnimatorController fx)
    {
        return fx.layers.Any(layer => layer.name == SelestiaDynamicExpressionSetup.ExpressionLayer && HasFaceLayerSignature(layer));
    }

    // Independently merged layers can share a name. Identify the expected layer by its authored states.
    private static bool HasFaceLayerSignature(AnimatorControllerLayer layer)
    {
        var machine = layer.stateMachine;
        if (!machine) return false;
        bool HasState(string name) => machine.states.Any(child => child.state.name == name);
        if (layer.name == "FT Control") return HasState("FT Off") && HasState("FT On");
        if (layer.name == "Facial_cheek") return HasState("Cheek_ON") && HasState("Cheek_OFF");
        if (layer.name == "FT Jaw") return HasState("Synced Eyelids");
        if (layer.name == "FT Eye Muscles") return machine.defaultState?.motion is BlendTree tree &&
            tree.children.Any(child => child.directBlendParameter == "FT_GazeBlend");
        if (layer.name == "Left Hand" || layer.name == "Right Hand") return HasState("Fist") && HasState("Idle");
        if (layer.name == SelestiaDynamicExpressionSetup.MouthTimingLayer) return HasState("Released") && HasState("Deep contact");
        if (layer.name.StartsWith(SelestiaDynamicExpressionSetup.GestureLayerPrefix, StringComparison.Ordinal))
            return HasState("Wait") && HasState("Accept gesture");
        var authored = (layer.name == SelestiaDynamicExpressionSetup.EyeLayer
            ? SelestiaDynamicExpressionSetup.VendorAdditive() : SelestiaDynamicExpressionSetup.VendorFx()).layers
            .SingleOrDefault(source => source.name == layer.name);
        return authored != null && authored.stateMachine.states.All(child => HasState(child.state.name));
    }

    internal static AnimatorControllerLayer FaceLayer(AnimatorControllerLayer[] layers, string name)
    {
        var matches = layers.Where(layer => layer.name == name && HasFaceLayerSignature(layer)).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException(
            $"Expected one layer '{name}' with its authored face states, found {matches.Length}.");
        return matches[0];
    }

    internal void AuditDynamicAssembly(VRCAvatarDescriptor avatar, AnimatorController fx, string phase)
    {
        var vendor = SelestiaDynamicExpressionSetup.VendorFx().layers;
        var layers = fx.layers;
        var purchased = vendor.Select(source => FaceLayer(layers, source.name)).ToArray();
        int first = Array.IndexOf(layers, purchased[0]);
        int cosmetics = Array.IndexOf(layers, FaceLayer(layers, "Facial_cheek"));
        Check(first >= 0 && cosmetics == first + vendor.Length &&
            layers.Skip(first).Take(vendor.Length).SequenceEqual(purchased),
            phase + " purchased FX order is preserved immediately below cosmetic overrides");
        foreach (var layer in purchased)
            Check(layer.stateMachine.defaultState.transitions.Any(t => t.destinationState && t.destinationState.writeDefaultValues),
                phase + " the purchased entry state retains its Write Defaults convention: " + layer.name);
        var additive = (AnimatorController)avatar.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.Additive).animatorController;
        var eye = FaceLayer(additive.layers, SelestiaDynamicExpressionSetup.EyeLayer);
        Check(Mathf.Approximately(eye.defaultWeight, SelestiaDynamicExpressionSetup.VendorAdditive().layers.Single(l => l.name == eye.name).defaultWeight),
            phase + " the Additive eye layer retains its authored weight");
        var weights = FaceLayer(layers, "DE-Expression Layer Control").stateMachine;
        var hands = new[] { "Left Hand", "Right Hand" }.Select(hand => Array.IndexOf(layers, FaceLayer(layers, hand))).ToArray();
        foreach (string name in new[] { "Weight 0", "Weight 1" })
        {
            var controls = weights.states.Single(s => s.state.name == name).state.behaviours.OfType<VRCAnimatorLayerControl>().ToArray();
            Check(controls.Length == 2 && hands.All(index => controls.Any(c =>
                c.playable == VRC.SDKBase.VRC_AnimatorLayerControl.BlendableLayer.FX && c.layer == index &&
                Mathf.Approximately(c.goalWeight, name == "Weight 1" ? 1 : 0))), phase + " " + name + " targets both stock hands");
        }
    }

    private static bool IsTrackingLayer(AnimatorControllerLayer layer)
    {
        return layer.name.StartsWith("FT ", StringComparison.Ordinal);
    }

    internal void AuditRescery(VRCAvatarDescriptor descriptor, AnimatorController fx, string phase)
    {
        var root = descriptor.transform;
        var effects = root.Find(SelestiaDynamicExpressionSetup.EffectsName);
        Require(effects != null, phase + " rescery prefab is attached to avatar root");
        Require(effects.Find("Contact/Head Contact") != null && effects.Find("Contact/Eye Contact") != null,
            phase + " rescery touch objects resolve");
        foreach (var material in effects.GetComponentsInChildren<Renderer>(true)
            .SelectMany(renderer => renderer.sharedMaterials).Distinct())
        {
            Check(material != null && material.shader != null && !ShaderUtil.ShaderHasError(material.shader) &&
                material.shader.name != "Hidden/InternalErrorShader",
                phase + " rescery effect shader resolves: " + (material != null ? material.name : "<missing>"));
        }
        if (phase == "Scene")
        {
            var vendorFx = AssetDatabase.LoadAssetAtPath<AnimatorController>(SelestiaDynamicExpressionSetup.VendorPath + "/FX Add.controller");
            foreach (var entry in new[] { (SelestiaDynamicExpressionSetup.ExpressionLayer, OpenHandFace), ("DE-ECA", "ECA-2 Smile") })
            {
                var installed = States(FaceLayer(fx.layers, entry.Item1).stateMachine).Single(s => s.name == entry.Item2);
                var source = States(vendorFx.layers.Single(l => l.name == entry.Item1).stateMachine).Single(s => s.name == entry.Item2);
                Check(installed.motion != null && installed.motion == source.motion, phase + " Shift+F3 uses its original clip on " + entry.Item1);
            }
            foreach (var anchor in new[] { "Head", "Breast_L.001", "Breast_R.001" })
            {
                var constraint = effects.Find($"Constraint({anchor})")?.GetComponent<ParentConstraint>();
                Check(constraint != null && constraint.sourceCount == 1 && constraint.GetSource(0).sourceTransform != null &&
                    constraint.GetSource(0).sourceTransform.name == anchor, phase + " rescery anchor is connected: " + anchor);
            }
        }
        var menu = SelestiaMainMenus.FindDynamic(descriptor.expressionsMenu);
        Require(menu?.subMenu != null, phase + " rescery menu is reachable");
        Check(SelestiaModularMenu.PageControls(SelestiaMainMenus.FacialMenu(descriptor.expressionsMenu)).Contains(menu),
            phase + " the facial menu contains the dynamic expression controls");
        var parameters = descriptor.expressionParameters.parameters;
        var controls = AllExpressionControls(descriptor.expressionsMenu, new HashSet<VRCExpressionsMenu>()).ToArray();
        var master = parameters.SingleOrDefault(p => p.name == SelestiaResceryModule.DynamicEnabled);
        var toggles = controls.Where(c => c.parameter?.name == SelestiaResceryModule.DynamicEnabled).ToArray();
        Check(master != null && master.valueType == VRCExpressionParameters.ValueType.Bool && master.GetBitWidthByType() == 1 &&
            master.defaultValue == 1f && master.saved && master.networkSynced &&
            toggles.Length == 1 && SelestiaModularMenu.PageControls(menu.subMenu).Contains(toggles[0]) &&
            toggles[0].type == VRCExpressionsMenu.Control.ControlType.Toggle && toggles[0].name == "启用动态表情" && toggles[0].value == 1f &&
            controls.All(c => c.parameter?.name != SelestiaDynamicExpressionSetup.VendorEnabled),
            phase + " the dynamic-expression menu has one saved, synchronized, default-on master switch");
        var additiveController = (AnimatorController)descriptor.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.Additive).animatorController;
        Check(new[] { fx, additiveController }.SelectMany(controller => controller.layers).SelectMany(l => States(l.stateMachine))
            .SelectMany(s => s.behaviours.OfType<VRCAvatarParameterDriver>()).SelectMany(d => d.parameters)
            .All(p => p.name != SelestiaResceryModule.DynamicEnabled),
            phase + " controllers never overwrite the saved master preference");
        Check(controls.All(c => c.parameter?.name != OldFixedFace && c.parameter?.name != OldPause && c.parameter?.name != "DE-UI off" &&
            c.name != "固定自然表情" && c.name != "暂停表情循环"), phase + " fixed face and pause are absent at every menu depth");
        var retired = new[] { OldFixedFace, OldPause, "DE-UI off" };
        Check(parameters.All(p => !retired.Contains(p.name)) &&
            fx.parameters.Where(p => p.name == OldFixedFace || p.name == OldPause).All(p => !p.defaultBool),
            phase + " retired preferences cannot be restored by saved avatar parameters and gestures start unlocked");
        var ui = descriptor.expressionParameters.FindParameter(LocalExpressionUi);
        Check(fx.parameters.Single(p => p.name == "DE-Local UI").defaultInt == 2 &&
            fx.layers.Where(l => l.name != SelestiaDynamicExpressionSetup.ExpressionLayer)
            .SelectMany(l => States(l.stateMachine).Where(s => l.name != SelestiaDynamicExpressionSetup.OwnershipLayer ||
                s != l.stateMachine.defaultState)).SelectMany(s => s.behaviours.OfType<VRCAvatarParameterDriver>())
            .SelectMany(driver => driver.parameters).All(p => p.name != "DE-Local UI"),
            phase + " expression-layer startup cannot overwrite the active face indicator");
        Check(ui != null && ui.valueType == VRCExpressionParameters.ValueType.Bool && ui.defaultValue == 0f && ui.saved && !ui.networkSynced &&
            !fx.parameters.Single(p => p.name == LocalExpressionUi).defaultBool &&
            controls.Any(c => c.name == "本地表情UI" && c.parameter?.name == LocalExpressionUi &&
                c.type == VRCExpressionsMenu.Control.ControlType.Toggle && c.value == 1f),
            phase + " local expression UI is an opt-in saved menu switch visible only to its wearer");
        foreach (string name in new[] { SelestiaDynamicExpressionSetup.LeftGesture, SelestiaDynamicExpressionSetup.RightGesture })
        {
            var p = descriptor.expressionParameters.FindParameter(name);
            Check(p != null && p.valueType == VRCExpressionParameters.ValueType.Int && !p.saved && p.networkSynced &&
                p.GetBitWidthByType() == 3, phase + " three bits carry the wearer's accepted gesture: " + name);
        }
        var opening = descriptor.expressionParameters.FindParameter(SelestiaDynamicExpressionSetup.AcceptedMouth);
        Check(opening != null && opening.valueType == VRCExpressionParameters.ValueType.Float && opening.networkSynced &&
            !opening.saved && opening.flippedRepresentation && opening.GetBitWidthByType() == 8 &&
            opening.useCustomLerpDuration && opening.customLerpDuration == 0f,
            phase + " viewers receive the wearer's unsigned eight-bit mouth sample without interpolating across gestures");
        var syncedSwitches = new[] { GroupTwo, Chew, "DE-L C", "DE-R C", "DE-L R C", "DE-Emoticon particle off",
            "DE-Pat Contact On", "DE-Eye Contact On", "DE-Breast Contact On" };
        Check(syncedSwitches.All(name => parameters.Any(p => p.name == name && p.networkSynced &&
                p.valueType == VRCExpressionParameters.ValueType.Bool)) &&
            parameters.All(parameter => parameter.name != SelestiaDynamicExpressionSetup.VendorEnabled),
            phase + " the gesture, particle, and contact controls stay synced and the rescery master remains Animator-only");
        var additive = (AnimatorController)descriptor.baseAnimationLayers.Single(layer => layer.type == VRCAvatarDescriptor.AnimLayerType.Additive).animatorController;
        var builtFx = fx.layers;
        var purchasedFx = SelestiaDynamicExpressionSetup.VendorFx().layers.Select(l => FaceLayer(builtFx, l.name)).ToArray();
        var purchasedEye = FaceLayer(additive.layers, SelestiaDynamicExpressionSetup.EyeLayer);
        Check(purchasedFx.Length == 29, phase + " retains rescery FX and additive eye layers");
        var eyeLook = descriptor.customEyeLookSettings;
        var eyeMesh = root.Find("Body").GetComponent<SkinnedMeshRenderer>().sharedMesh;
        Check(descriptor.enableEyeLook && eyeLook.leftEye != null && eyeLook.rightEye != null &&
            eyeMesh.GetBlendShapeIndex("vrc.blink (3.0)") >= 0,
            phase + " the avatar retains eye bones and its stock blink morph");
        foreach (var hand in new[] { FaceLayer(builtFx, "Left Hand"), FaceLayer(builtFx, "Right Hand") })
        {
            var states = States(hand.stateMachine);
            Check(states.SelectMany(s => s.behaviours.OfType<VRCAnimatorTrackingControl>()).All(c => c.trackingEyes == TrackingType.NoChange),
                phase + " raw gestures leave eyelid ownership to the selected expression: " + hand.name);
        }

        var vendorLayers = purchasedFx.Append(purchasedEye);
        var authored = new[] { "FX Add.controller", "Selestia Additive eye.controller" }
            .SelectMany(file => AssetDatabase.LoadAssetAtPath<AnimatorController>(SelestiaDynamicExpressionSetup.VendorPath + "/" + file).layers)
            .ToDictionary(layer => layer.name, layer => layer.defaultWeight);
        foreach (var layer in vendorLayers)
        {
            var inactive = layer.stateMachine.defaultState;
            Check(inactive.name == SelestiaDynamicExpressionSetup.InactiveState && inactive.transitions.Length == 1 &&
                inactive.transitions[0].destinationState && Mathf.Approximately(layer.defaultWeight, authored[layer.name]),
                phase + " rescery starts suspended and can resume its authored entry state: " + layer.name);
        }
        foreach (var binding in vendorLayers.SelectMany(layer => Clips(layer.stateMachine)).Distinct()
            .SelectMany(clip => AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)))
            .Distinct(new BindingComparer()))
        {
            bool resolves = binding.isPPtrCurve
                ? AnimationUtility.GetObjectReferenceValue(descriptor.gameObject, binding, out _)
                : Resolves(descriptor.gameObject, binding) ||
                    (binding.type == typeof(Animator) && string.IsNullOrEmpty(binding.path) &&
                        fx.parameters.Concat(additive.parameters).Any(parameter => parameter.name == binding.propertyName));
            Check(resolves, phase + " rescery curve resolves: " + Describe(binding));
        }
    }

    internal void TestDynamicExpressions(Rig rig, string phase)
    {
        if (phase != "Scene") TestDeselectedHand(rig, phase);
        TestNaturalRest(rig, phase);
        rig.Reset();
        rig.Bool("IsLocal", true);
        rig.Int("TrackingType", 3);
        rig.Tick();
        var effects = rig.Root.transform.Find(SelestiaDynamicExpressionSetup.EffectsName).gameObject;
        Check(effects.activeSelf && rig.LayerWeight("FX", SelestiaDynamicExpressionSetup.ExpressionLayer) > 0.99f &&
            rig.LayerWeight("Additive", SelestiaDynamicExpressionSetup.EyeLayer) > 0.99f,
            phase + " rescery FX, eyes and contacts start active");
        rig.Int("GestureLeft", 2);
        rig.Float("GestureLeftWeight", 1f);
        rig.Tick();
        Check(rig.LayerState("FX", SelestiaDynamicExpressionSetup.ExpressionLayer) == "2 Smile睁眼笑" && rig.Shape("mouth_ω") > 10f,
            phase + " Group 1 plays the authored open-eye smile");
        rig.Bool(GroupTwo, true);
        rig.Tick();
        Check(rig.LayerState("FX", SelestiaDynamicExpressionSetup.ExpressionLayer) == "2 ？问号", phase + " Group 2 changes the same gesture to a question");
        TestGestureStability(rig, phase);

        rig.Bool(Chew, true);
        rig.Float(MouthContact, 0.5f);
        rig.Tick();
        Check(rig.LayerState("FX", "DE-Chew Override") == "Open Mouth Motion 张嘴", phase + " an injected mouth contact drives the open-mouth state");
        rig.Float(MouthContact, 0.95f);
        rig.Tick(72);
        Check(rig.LayerState("FX", "DE-Chew Override").StartsWith("Chewing", StringComparison.Ordinal), phase + " a stronger mouth contact starts chewing");

        rig.Reset();
        rig.Bool("IsLocal", true);
        rig.Int("GestureRight", 2);
        rig.Bool("DE-R C", true);
        rig.Tick();
        Check(rig.LayerState("FX", "DE-L R C") == "R" && rig.Shape("mouth_ω") > 10f,
            phase + " selecting the right hand alone drives the smile");
        TestTwoHandRelease(rig, phase);
        TestChewRelease(rig, phase);
    }

    private void TestNaturalRest(Rig rig, string phase)
    {
        const string face = SelestiaDynamicExpressionSetup.ExpressionLayer;
        const string fist = "DE-Fist Motion";
        rig.Reset();
        rig.Int("TrackingType", 3);
        rig.Tick();
        Check(UsesOpenHandFace(rig) && rig.FxInt("DE-Local UI") == 2 && rig.FxInt("GestureLeft") == 0 && rig.FxInt("GestureRight") == 0 &&
            rig.FxInt(SelestiaDynamicExpressionSetup.LeftGesture) == 0 && rig.Shape("mouth_ω") > 10f,
            phase + " a new wearer enters the real Shift+F3 face without forcing either hand");

        var ui = rig.Root.transform.Find(ExpressionUiAim);
        Require(ui != null, phase + " expression UI anchor exists");
        Check(!ui.gameObject.activeInHierarchy, phase + " the local expression UI starts hidden");
        rig.Bool(LocalExpressionUi, true);
        rig.Tick();
        Check(ui.gameObject.activeInHierarchy, phase + " the wearer can show the local expression UI");
        rig.Bool(LocalExpressionUi, false);
        rig.Tick();
        Check(!ui.gameObject.activeInHierarchy, phase + " the wearer can hide the expression UI again");

        // Restore an old saved value only if the current avatar still declares it.
        var parameterAsset = rig.Root.GetComponent<VRCAvatarDescriptor>().expressionParameters;
        foreach (string old in new[] { OldFixedFace, OldPause })
            if (parameterAsset.FindParameter(old)?.saved == true) rig.Bool(old, true);
        rig.Int("GestureLeft", 1);
        rig.Float("GestureLeftWeight", 1f);
        rig.Tick(90);
        Check(rig.LayerState("FX", face) == "1 Fist握拳嘴型" && rig.LayerState("FX", fist) == "闭眼MotionL" &&
            rig.FistClosure().min > 80f && rig.FxInt(SelestiaDynamicExpressionSetup.LeftGesture) == 1,
            phase + " intentional Shift+F2 still closes the eyes when upgrading from both former options enabled");
        rig.Int("GestureLeft", 0);
        rig.Bool(GroupTwo, true);
        rig.Bool("InStation", true);
        rig.Bool("Seated", true);
        rig.Tick();
        Check(UsesOpenHandFace(rig) && rig.LayerState("FX", fist) == "Empty空" && rig.FistClosure().max < 1f,
            phase + " releasing Shift+F2 while seated returns to the original first-group Shift+F3");
        if (phase == "Scene") Preview(rig, "SeatedRest");
        CheckOpenHandLoop(rig, phase + " the default expression");
        rig.Bool("DE-Eye_Exclude", false);
        rig.Bool("DE-Eye_Inside", true);
        rig.Float("DE-Eye_Middle", 1f);
        rig.Float("DE-Eye_Up", 1f);
        rig.Tick(90);
        string eyeState = rig.LayerState("Additive", SelestiaDynamicExpressionSetup.EyeLayer);
        Check((eyeState == "眼睛移动 Blend" || eyeState == "Tracking Overrides") && rig.EyeTracking == TrackingType.Animation,
            phase + " an actual eye contact takes over eye movement while seated");
        rig.Bool("DE-Eye_Inside", false);
        rig.Float("DE-Eye_Middle", 0f);
        rig.Float("DE-Eye_Up", 0f);
        rig.Tick(120);
        Check(UsesOpenHandFace(rig) && rig.EyeTracking == TrackingType.Tracking &&
            rig.LayerState("Additive", SelestiaDynamicExpressionSetup.EyeLayer) == "Empty",
            phase + " leaving an eye contact restores Shift+F3 and ordinary gaze");
        rig.Bool("AFK", true);
        rig.Tick(90);
        Check(rig.LayerState("FX", face) == "AFK空", phase + " actual AFK still owns the face while seated");
        rig.Bool("AFK", false);
        rig.Tick(120);
        Check(UsesOpenHandFace(rig), phase + " returning from AFK while seated restores the Shift+F3 face");
        rig.Bool(GroupTwo, false);
        rig.Int("GestureLeft", 5);
        rig.Tick();
        Check(rig.LayerState("FX", face) == "5 Heart爱心眼", phase + " a seated wearer can still choose the heart gesture");
        rig.Int("GestureLeft", 2);
        rig.Tick();
        CheckOpenHandLoop(rig, phase + " manually selected Shift+F3");
        rig.Int("GestureLeft", 0);
        rig.Tick();
        Check(UsesOpenHandFace(rig), phase + " relaxed hands restore the open-hand expression");
        if (phase == "Scene") Preview(rig, "NaturalRest");
        rig.Int("Viseme", 10);
        rig.Tick();
        Check(UsesOpenHandFace(rig) && rig.LayerState("FX", "DE-Mouth Override") == "Mouth Overlay 口型覆盖",
            phase + " the default Shift+F3 face allows speech");
    }

    private void CheckOpenHandLoop(Rig rig, string label)
    {
        bool stayedInOpenHand = true;
        bool sawSmile = false;
        bool sawTongue = false;
        float extraBlink = 0f;
        for (int i = 0; i < 120; i++)
        {
            rig.Tick(6);
            stayedInOpenHand &= UsesOpenHandFace(rig);
            sawSmile |= rig.Shape("mouth_ω") > 45f;
            sawTongue |= rig.Shape("mouth_tehe") > 60f;
            extraBlink = Mathf.Max(extraBlink, rig.Shape("vrc.blink (3.0)"));
        }
        Check(stayedInOpenHand && sawSmile && sawTongue && extraBlink < 1f,
            label + " plays the original smile and tongue-out cycle with its own eyelid animation");
    }

    private void TestTwoHandRelease(Rig rig, string phase)
    {
        const string main = SelestiaDynamicExpressionSetup.ExpressionLayer;
        const string fist = "DE-Fist Motion";
        rig.Reset();
        rig.Bool("DE-L R C", true);
        rig.Int("GestureLeft", 5);
        rig.Int("GestureRight", 5);
        rig.Tick();
        Check(rig.LayerState("FX", main) == "5 Heart爱心眼", phase + " matching hands select the two-hand heart");
        rig.Int("GestureLeft", 2);
        rig.Tick(3);
        rig.Int("GestureLeft", 5);
        rig.Tick();
        Check(rig.LayerState("FX", main) == "5 Heart爱心眼", phase + " a momentary mismatch leaves the two-hand pose steady");
        rig.Int("GestureLeft", 2);
        rig.Tick();
        Check(UsesOpenHandFace(rig), phase + " two different held gestures release the previous face to Shift+F3");
        rig.Int("GestureRight", 2);
        rig.Tick();
        Check(rig.LayerState("FX", main) == "2 Smile睁眼笑" && rig.Shape("mouth_ω") > 10f,
            phase + " the next matching pair takes over from neutral");
        rig.Int("GestureRight", 0);
        rig.Tick();
        Check(UsesOpenHandFace(rig) && rig.FxInt(SelestiaDynamicExpressionSetup.RightGesture) == 0,
            phase + " releasing just the right hand returns to Shift+F3 without modifying the accepted right gesture");
        rig.Int("GestureLeft", 1);
        rig.Int("GestureRight", 1);
        rig.Float("GestureLeftWeight", 1f);
        rig.Float("GestureRightWeight", 1f);
        rig.Tick();
        Check(rig.LayerState("FX", fist) == "闭眼Motion LR", phase + " a matching fist pair enters the eyelid overlay");
        rig.Int("GestureLeft", 0);
        rig.Tick();
        Check(UsesOpenHandFace(rig) && rig.LayerState("FX", fist) == "Empty空",
            phase + " releasing just the left fist restores Shift+F3 and clears the fist eyelid overlay");
    }

    private void TestChewRelease(Rig rig, string phase)
    {
        const string layer = "DE-Chew Override";
        const string open = "Open Mouth Motion 张嘴";
        const string loop = "Chewing Loop  咀嚼循环";
        rig.Reset();
        rig.Bool(Chew, true);
        rig.Float(MouthContact, 0.95f);
        rig.Tick(30);
        Check(rig.LayerState("FX", layer) == "Chewing starts to override 咀嚼开始覆盖" && rig.FxInt(ChewIndicator) == 2,
            phase + " first-frame deep contact starts the authored bite directly");
        // The four-second intro hands off to the loop at 70 percent of its duration.
        rig.Tick(180);
        Check(rig.LayerState("FX", layer) == loop, phase + " sustained deep mouth contact reaches the chew loop");
        rig.Float(MouthContact, 0f);
        rig.Tick(3);
        rig.Float(MouthContact, 0.95f);
        rig.Tick();
        Check(rig.LayerState("FX", layer) == loop, phase + " a three-frame contact dropout does not restart the chew");
        rig.Float(MouthContact, 0.65f);
        rig.Tick(60);
        Check(rig.LayerState("FX", layer) == loop, phase + " small depth fluctuations keep an active chew");
        rig.Float(MouthContact, 0.45f);
        rig.Tick();
        Check(rig.LayerState("FX", layer) == open && rig.FxInt(ChewIndicator) == 1,
            phase + " easing a deep contact to shallow opens the mouth");
        float heldOpening = rig.Shape("mouth_□");
        bool stable = heldOpening > 5f;
        rig.Float(MouthContact, 0f);
        for (int i = 0; i < 3; i++)
        {
            rig.Tick(1);
            stable &= Mathf.Abs(rig.Shape("mouth_□") - heldOpening) < 1f;
        }
        rig.Float(MouthContact, 0.45f);
        rig.Tick();
        Check(stable, phase + " a three-frame shallow dropout preserves the visible mouth opening on every frame");
        rig.Float(MouthContact, 0.18f);
        rig.Tick();
        Check(rig.LayerState("FX", layer) == open, phase + " a small fluctuation near the open threshold keeps the mouth steady");
        rig.Float(MouthContact, 0f);
        rig.Tick();
        Check(rig.LayerState("FX", layer) == "Reset" && rig.FxInt(ChewIndicator) == 0,
            phase + " withdrawing a shallow contact releases the mouth and clears its indicator");
        rig.Float(MouthContact, 0.18f);
        rig.Tick();
        Check(rig.LayerState("FX", layer) == "Reset", phase + " a sub-threshold contact does not reopen the mouth");
        rig.Float(MouthContact, 0.95f);
        rig.Tick(210);
        rig.Float(MouthContact, 0.15f);
        rig.Tick();
        Check(rig.LayerState("FX", layer) == open, phase + " returning to the exact release boundary stops a deep chew");
        rig.Float(MouthContact, 0.95f);
        rig.Tick(210);
        rig.Float(MouthContact, 0f);
        rig.Tick();
        Check(rig.LayerState("FX", layer) == "Reset", phase + " withdrawing directly from a full chew releases the mouth");
        rig.Float(MouthContact, 0.95f);
        rig.Tick(150);
        rig.Bool(Chew, false);
        rig.Tick();
        Check(rig.LayerState("FX", layer) == "Reset", phase + " switching off chewing releases even a held deep contact");
    }

    private void TestGestureStability(Rig rig, string phase)
    {
        const string main = SelestiaDynamicExpressionSetup.ExpressionLayer;
        rig.Bool(GroupTwo, false);
        rig.Tick();
        rig.Int("GestureLeft", 5);
        rig.Tick(2);
        rig.Int("GestureLeft", 2);
        bool held = true;
        for (int i = 0; i < 40; i++)
        {
            rig.Tick(1);
            held &= UsesOpenHandFace(rig);
        }
        Check(held, phase + " a two-frame heart gesture never interrupts the held smile");
        rig.Int("GestureLeft", 5);
        rig.Tick();
        Check(rig.LayerState("FX", main) == "5 Heart爱心眼", phase + " a deliberate heart gesture still changes the face");
        rig.Int("GestureLeft", 0);
        rig.Tick();
        Check(UsesOpenHandFace(rig), phase + " releasing a heart gesture returns to Shift+F3");
        rig.Int("GestureLeft", 2);
        rig.Tick();
        rig.Int("Viseme", 10);
        rig.Tick();
        Check(rig.LayerState("FX", "DE-Mouth Override") == "Mouth Overlay 口型覆盖" && rig.LayerState("FX", main) == "2 Smile睁眼笑",
            phase + " speech can animate the mouth while a gesture pose is held");
        rig.Int("Viseme", 0);
        rig.Int("GestureLeft", 0);
        rig.Tick();
        rig.Int("GestureLeft", 2);
        rig.Tick();
    }

    private void TestExpressionSuspension(VRCAvatarDescriptor descriptor, AnimatorController fx, Rig owner)
    {
        const string master = SelestiaResceryModule.DynamicEnabled;
        const string timing = SelestiaDynamicExpressionSetup.MouthTimingLayer;
        const string gesture = SelestiaDynamicExpressionSetup.GestureLayerPrefix;
        var owned = SelestiaDynamicExpressionSetup.VendorFx().layers.Select(l => l.name)
            .Concat(new[] { "Left Hand", "Right Hand", gesture + "Left", gesture + "Right", timing })
            .Select(name => (playable: "FX", name))
            .Concat(SelestiaDynamicExpressionSetup.VendorAdditive().layers.Select(l => (playable: "Additive", name: l.name))).ToArray();
        using var observer = new Rig(this, descriptor.gameObject, fx, descriptor.expressionParameters, "Expression switch observer", local: false);
        using var neutral = new Rig(this, descriptor.gameObject, fx, descriptor.expressionParameters, "Reference with gestures and contacts at rest");
        owner.Reset();
        neutral.Bool(master, false);
        owner.Int("GestureLeft", 1);
        owner.Float("GestureLeftWeight", 1f);
        observer.Int("GestureLeft", 5);
        observer.Float("GestureLeftWeight", 1f);
        SelectFaceHand(owner, "DE-L C");
        owner.Bool(LocalExpressionUi, true);
        void Settle()
        {
            owner.Tick(45);
            owner.CopyFaceParametersTo(observer);
            observer.Tick(45);
            neutral.Tick(45);
        }
        void Contact(bool active)
        {
            owner.Bool(Chew, true);
            owner.Float(MouthContact, active ? .95f : 0f);
            owner.Bool("DE-Eye_Inside", active);
            owner.Float("DE-Eye_Middle", active ? 1f : 0f);
            owner.Float("DE-Eye_Up", active ? 1f : 0f);
        }
        void Suspended(Rig rig, string label, bool preference)
        {
            var active = owned.Where(l => rig.LayerState(l.playable, l.name) != SelestiaDynamicExpressionSetup.InactiveState)
                .Select(l => l.name + "=" + rig.LayerState(l.playable, l.name)).ToArray();
            Check(active.Length == 0, label + " suspended FX, gesture, contact and Additive states; active: " + string.Join(", ", active));
            Check(!rig.Root.transform.Find(SelestiaDynamicExpressionSetup.EffectsName).gameObject.activeInHierarchy &&
                rig.FxBool(master) == preference, label + " turns off contacts and effects while retaining the saved choice");
            string[] shapes = { "mouth_ω", "mouth_tehe", "mouth_□", "eye_close_L", "eye_close_R" };
            var drifting = shapes.Where(s => Mathf.Abs(rig.Shape(s) - neutral.Shape(s)) > 1f).ToArray();
            Check(drifting.Length == 0, label + " releases the visible mouth and eyelids to their resting weights: " + string.Join(", ", drifting));
            var eyes = rig.Root.GetComponent<VRCAvatarDescriptor>().customEyeLookSettings;
            var rest = neutral.Root.GetComponent<VRCAvatarDescriptor>().customEyeLookSettings;
            Check(Quaternion.Angle(eyes.leftEye.localRotation, rest.leftEye.localRotation) < 1f &&
                Quaternion.Angle(eyes.rightEye.localRotation, rest.rightEye.localRotation) < 1f,
                label + " releases additive eye-contact rotations");
        }
        Settle();
        Check(owner.FistClosure().min > 80f && observer.FistClosure().min > 80f,
            "The saved expression switch starts enabled for the owner and observer");
        Contact(true);
        Settle();
        owner.Bool(master, false);
        Settle();
        Suspended(owner, "Owner with manual switch off", false);
        Suspended(observer, "Observer with manual switch off", false);
        if (descriptor.enableFaceTracking)
        {
            owner.Bool(master, true);
            for (int mode = 0; mode < 4; mode++)
            {
                owner.Int("FT/ExpressionMode", mode);
                neutral.Int("FT/ExpressionMode", mode);
                foreach (var switches in new[] { (eye: true, mouth: false), (eye: false, mouth: true), (eye: true, mouth: true) })
                {
                    owner.Bool(EyeTrackingSwitch, switches.eye);
                    owner.Bool(MouthTrackingSwitch, switches.mouth);
                    neutral.Bool(EyeTrackingSwitch, switches.eye);
                    neutral.Bool(MouthTrackingSwitch, switches.mouth);
                    bool visemes = mode % 2 == 0;
                    owner.Bool("FT/VisemesEnabled", visemes);
                    neutral.Bool("FT/VisemesEnabled", visemes);
                    Settle();
                    string label = $"FT mode {mode} eye={switches.eye} mouth={switches.mouth}";
                    Suspended(owner, label + " owner", true);
                    Suspended(observer, label + " observer", true);
                    Check(owner.FxBool(EyeTrackingSwitch) == switches.eye && owner.FxBool(MouthTrackingSwitch) == switches.mouth &&
                        owner.FxInt("FT/ExpressionMode") == mode && observer.FxBool(EyeTrackingSwitch) == switches.eye &&
                        observer.FxBool(MouthTrackingSwitch) == switches.mouth && observer.FxInt("FT/ExpressionMode") == mode,
                        label + " preserves the vendor switches and priority on both clients");
                    foreach (var rig in new[] { owner, observer })
                        Check(rig.NativeSetWeight("Eye Tracking") == (switches.eye ? 1f : 0f) &&
                            rig.NativeSetWeight("Mouth Tracking") == (switches.mouth ? 1f : 0f) &&
                            rig.NativeSetWeight("Visemes") == (visemes ? 1f : 0f) &&
                            rig.EyeTracking == neutral.EyeTracking && rig.MouthTracking == neutral.MouthTracking,
                            label + " " + rig.Root.name + " honors native eye, mouth and viseme weights and releases tracking ownership");
                }
            }
            owner.Bool(master, false);
            Settle();
            owner.Bool(EyeTrackingSwitch, false);
            owner.Bool(MouthTrackingSwitch, false);
            neutral.Bool(EyeTrackingSwitch, false);
            neutral.Bool(MouthTrackingSwitch, false);
            Settle();
            Suspended(owner, "Owner after tracking ends with switch off", false);
            Suspended(observer, "Observer after tracking ends with switch off", false);
        }
        Contact(false);
        owner.Bool(master, true);
        Settle();
        Check(owner.FistClosure().min > 80f && observer.FistClosure().min > 80f &&
            owner.Root.transform.Find(ExpressionUiAim).gameObject.activeInHierarchy &&
            !observer.Root.transform.Find(ExpressionUiAim).gameObject.activeInHierarchy,
            "The saved active hand and wearer-only UI resume after enabling dynamic expressions");
        if (descriptor.enableFaceTracking)
        {
            owner.Bool(EyeTrackingSwitch, true);
            Settle();
            owner.Bool(EyeTrackingSwitch, false);
            Settle();
            Check(owner.FistClosure().min > 80f && observer.FistClosure().min > 80f,
                "Turning tracking off automatically resumes the saved-on preference on both clients");
        }
        SelectFaceHand(owner, null);
        Settle();
        Check(ReleasedBothFistLayers(owner) && ReleasedBothFistLayers(observer) &&
            owner.FistClosure().max < 1f && observer.FistClosure().max < 1f,
            "Deselecting the held fist releases both owner and observer after the switch handoff");
        owner.Int("GestureRight", 5);
        SelectFaceHand(owner, "DE-R C");
        Settle();
        Check(owner.LayerState("FX", SelestiaDynamicExpressionSetup.ExpressionLayer) == "5 Heart爱心眼" &&
            observer.LayerState("FX", SelestiaDynamicExpressionSetup.ExpressionLayer) == "5 Heart爱心眼",
            "Reselecting the opposite hand restores its authored heart expression on both clients");
    }
}
