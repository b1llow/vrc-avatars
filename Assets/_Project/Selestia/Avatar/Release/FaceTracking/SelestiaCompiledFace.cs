using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

internal sealed partial class SelestiaFaceAudit
{
    internal static void RequireCompiledVariantFaces(GameObject compiled, StringBuilder buildReport, VRCAvatarDescriptor source)
    {
        var audit = new SelestiaFaceAudit(buildReport);
        audit.RunFacePhase("Compiled face", () => audit.CheckVariantFace(compiled, "Compiled face", true, source));
        buildReport.AppendLine($"Compiled facial expressions: {audit.Checks} checks, {audit.Failures} failures");
        if (audit.Failures != 0)
            throw new InvalidOperationException($"Compiled facial expressions failed {audit.Failures} checks. See the variant validation report.");
    }

    // Report invalid layer indices once per phase and still measure the other layers.
    internal void RunFacePhase(string phase, Action test)
    {
        invalidVariantTargets = new HashSet<string>();
        try { test(); }
        catch (Exception ex) { Check(false, phase + " " + ex); }
        finally { invalidVariantTargets = null; }
    }

    internal static readonly string[] TrackingShapes = { "EyeClosedLeft", "EyeClosedRight", "JawOpen", "TongueOutStep1" };

    internal void CheckVariantFace(GameObject avatar, string phase, bool compiled, VRCAvatarDescriptor source = null)
    {
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        bool tracking = SelestiaFaceTracking.HasTriturboAddon(source ? source.gameObject : avatar);
        var mesh = descriptor.VisemeSkinnedMesh?.sharedMesh;
        Require(mesh && descriptor.VisemeSkinnedMesh.transform == avatar.transform.Find("Body"),
            phase + " uses the visible Body mesh for speech");
        if (!compiled && !tracking)
            Require(AssetDatabase.GetAssetPath(mesh) == SelestiaFixedStockOutfit.StockModel,
                phase + " uses the original Selestia face mesh");
        bool native = compiled && tracking;
        var lips = native ? VRC.SDKBase.VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShapeFaceTracking :
            VRC.SDKBase.VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShape;
        Require(descriptor.lipSync == lips &&
            descriptor.VisemeBlendShapes?.Length == 15 &&
            descriptor.VisemeBlendShapes.All(shape => !string.IsNullOrEmpty(shape) && mesh.GetBlendShapeIndex(shape) >= 0),
            phase + " has fifteen working VRChat speech visemes");
        var eyes = descriptor.customEyeLookSettings;
        Require(descriptor.enableEyeLook && eyes.leftEye && eyes.rightEye &&
            eyes.eyelidType == (native ? VRCAvatarDescriptor.EyelidType.FaceTracking : VRCAvatarDescriptor.EyelidType.Blendshapes) &&
            eyes.eyelidsSkinnedMesh &&
            eyes.eyelidsBlendshapes?.Length == 3 && eyes.eyelidsBlendshapes.All(index =>
                index >= 0 && index < eyes.eyelidsSkinnedMesh.sharedMesh.blendShapeCount),
            phase + " has eye bones and valid blink, up and down blendshapes");
        if (tracking)
        {
            if (compiled) CheckTriturboTracking(descriptor, phase);
        }
        else CheckStockTracking(descriptor, phase);
        if (compiled)
        {
            if (source) SelestiaMainMenus.Check(descriptor, source: source);
            // Report the detailed expression failures as a single face phase failure, as in the saved reports.
            var expressions = new SelestiaFaceAudit { invalidVariantTargets = this.invalidVariantTargets };
            expressions.VerifyStandaloneExpressions(descriptor);
        }
        else Require(HasResceryModule(descriptor), phase + " retains the expression merge animators");
    }

    private void CheckStockTracking(VRCAvatarDescriptor descriptor, string phase)
    {
        Require(!descriptor.enableFaceTracking && (descriptor.faceTrackingParameterBehaviors?.Count ?? 0) == 0,
            phase + " has no old face-tracking input or forwarding rules");
        Require(descriptor.expressionParameters && !descriptor.expressionParameters.parameters.Any(p => LegacyFaceParameter(p?.name)),
            phase + " no longer declares retired face parameters");
        var controls = AllExpressionControls(descriptor.expressionsMenu, new HashSet<VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu>());
        Require(controls.All(c => c.name != "Face Tracking" && c.name != "双眼同步" && !LegacyFaceParameter(c.parameter?.name) &&
            (c.subParameters == null || c.subParameters.All(p => !LegacyFaceParameter(p?.name)))),
            phase + " has no retired face controls");

        foreach (var playable in descriptor.baseAnimationLayers.Concat(descriptor.specialAnimationLayers))
        {
            if (playable.animatorController is not AnimatorController controller) continue;
            Require(!controller.parameters.Any(p => LegacyFaceParameter(p.name)) &&
                controller.layers.All(l => !l.name.StartsWith("FT ", StringComparison.Ordinal)),
                phase + " " + playable.type + " has no retired face layers or Animator parameters");
        }
    }

    private void CheckTriturboTracking(VRCAvatarDescriptor descriptor, string phase)
    {
        var mesh = descriptor.VisemeSkinnedMesh.sharedMesh;
        var fx = (AnimatorController)descriptor.baseAnimationLayers.Single(l =>
            l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
        var facePath = AnimationUtility.CalculateTransformPath(descriptor.VisemeSkinnedMesh.transform, descriptor.transform);
        Require(descriptor.enableFaceTracking && descriptor.useAllTrackingKeys &&
            descriptor.faceTrackingMeshes.Contains(descriptor.VisemeSkinnedMesh) &&
            descriptor.customEyeLookSettings.eyeGazeMode == VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode.FaceTracking,
            phase + " routes native face and gaze input to the visible face");
        var sets = descriptor.faceTrackingBlendshapesSetList.ToDictionary(s => s.setName);
        foreach (var input in new[] { VRCAvatarDescriptor.FaceTrackingKey.EyeClosedLeft, VRCAvatarDescriptor.FaceTrackingKey.EyeClosedRight,
            VRCAvatarDescriptor.FaceTrackingKey.JawOpen })
        {
            int index = (int)input;
            string shape = input.ToString();
            var set = sets[input == VRCAvatarDescriptor.FaceTrackingKey.JawOpen ? "Mouth Tracking" : "Eye Tracking"];
            Require(mesh.GetBlendShapeIndex(shape) >= 0 && set.faceTrackingBlendshapeNames[index] == shape &&
                set.faceTrackingBlendshapeMultipliers[index] > 0, phase + " maps native " + input + " to its visible shape");
        }
        Require(sets["Visemes"].visemeBlendshapeNames.SequenceEqual(descriptor.VisemeBlendShapes),
            phase + " preserves all fifteen speech visemes in the native viseme set");
        Require(descriptor.faceTrackingParameterBehaviors.Any(b => b.targetMode == VRCAvatarDescriptor.ParameterBehaviorTargetMode.ForwardToAnimator &&
            b.inputTrackingKeyNames?.Contains("TongueOut") == true && fx.parameters.Any(p => p.name == b.outputParameterName)) &&
            mesh.GetBlendShapeIndex("TongueOutStep1") >= 0 && fx.animationClips.Distinct().SelectMany(AnimationUtility.GetCurveBindings)
                .Any(b => b.type == typeof(SkinnedMeshRenderer) && b.path == facePath && b.propertyName == "blendShape.TongueOutStep1"),
            phase + " forwards tongue extension to a tongue animation on the visible face");
        var controls = AllExpressionControls(descriptor.expressionsMenu, new HashSet<VRCExpressionsMenu>());
        var menu = controls.SingleOrDefault(c => c.name == "Face Tracking" && c.type == VRCExpressionsMenu.Control.ControlType.SubMenu);
        Require(menu?.subMenu, phase + " exposes the Face Tracking menu");
        var options = AllExpressionControls(menu.subMenu, new HashSet<VRCExpressionsMenu>()).ToArray();
        foreach (var entry in new[] { ("Eye Tracking", "FT/EyeTrackingEnabled"), ("Mouth Tracking", "FT/MouthTrackingEnabled"),
            ("Visemes", "FT/VisemesEnabled") })
        {
            var parameter = descriptor.expressionParameters.FindParameter(entry.Item2);
            Require(options.Any(c => c.name == entry.Item1 && c.type == VRCExpressionsMenu.Control.ControlType.Toggle &&
                c.parameter?.name == entry.Item2) && parameter?.valueType == VRCExpressionParameters.ValueType.Bool,
                phase + " exposes the " + entry.Item1 + " toggle and parameter");
        }
        Require(options.Where(c => c.parameter?.name == "FT/ExpressionMode").Select(c => c.value).Distinct().Count() == 4 &&
            descriptor.expressionParameters.FindParameter("FT/ExpressionMode")?.GetBitWidthByType() == 2,
            phase + " exposes the four expression priority modes");
    }

    private static bool LegacyFaceParameter(string name) => !string.IsNullOrEmpty(name) &&
        (name.StartsWith("FT_", StringComparison.Ordinal) || name.StartsWith("v2/", StringComparison.Ordinal));
}
