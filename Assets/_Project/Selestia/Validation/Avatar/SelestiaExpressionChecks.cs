using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using static SelestiaFlightChecks;
using C = SelestiaExpressionControls;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;
using Tracking = VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType;

internal static class SelestiaExpressionChecks
{
    internal static void Verify(VRCAvatarDescriptor avatar, AnimatorController fx)
    {
        Control Entry(string menu, string item) => SelestiaModularMenu.PageControls(avatar.expressionsMenu.controls.Single(c => c.name == menu).subMenu)
            .Single(c => c.name == item);
        var toggle = Entry("Animes", "AFK");
        var radial = Entry("Avatar Settings", "Brightness");
        Check(toggle.type == Control.ControlType.Toggle && toggle.parameter.name == C.ManualAfk && toggle.value == 1,
            "Animes/AFK toggles the manual animation");
        Check(radial.type == Control.ControlType.RadialPuppet && radial.subParameters.Single().name == C.Brightness
            && string.IsNullOrEmpty(radial.parameter?.name), "Avatar Settings/Brightness drives one continuous radial");
        var afk = avatar.expressionParameters.FindParameter(C.ManualAfk);
        var light = avatar.expressionParameters.FindParameter(C.Brightness);
        Check(afk.valueType == VRCExpressionParameters.ValueType.Bool && afk.networkSynced && !afk.saved
            && afk.defaultValue == 0, "Manual AFK is synced and starts off on load");
        Check(light.valueType == VRCExpressionParameters.ValueType.Float && light.networkSynced && light.saved
            && light.defaultValue == .5f, "Brightness is a saved synced float with a neutral midpoint");
        VerifyAfk(avatar);
        VerifyBrightness(avatar, fx, false, Check);
    }

    internal static void VerifyBrightness(VRCAvatarDescriptor avatar, AnimatorController fx, bool combinedWardrobe,
        Action<bool, string> check)
    {
        VerifyMaterialBindings(avatar, fx, combinedWardrobe, check);
        VerifyRenderedBrightness(avatar, fx, combinedWardrobe, check);
    }

    private static void VerifyAfk(VRCAvatarDescriptor avatar)
    {
        var action = (AnimatorController)avatar.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.Action).animatorController;
        int index = Array.FindIndex(action.layers, l => l.stateMachine.states.Any(s => s.state.name == "Afk Init"));
        var states = action.layers[index].stateMachine.states.ToDictionary(s => s.state.name, s => s.state);
        var clip = states["AFK"].motion as AnimationClip;
        Check(clip && clip.name == "SELESTIA_AFK" && clip.isHumanMotion && clip.isLooping, "AFK plays the avatar's original looping humanoid clip");
        var restore = states["BlendOut"].behaviours;
        Check(restore.OfType<VRCAnimatorTrackingControl>().Single().trackingHead == Tracking.Tracking
            && restore.OfType<VRCPlayableLayerControl>().Single().goalWeight == 0, "AFK exit returns tracking and fades the Action layer to zero");
        using (var runner = new Runner(avatar.gameObject, action))
        {
            foreach (bool seated in new[] { false, true })
            {
                string idle = seated ? "Sit" : "WaitForActionOrAFK";
                runner.Bool("Seated", seated);
                runner.Step();
                Check(runner.IsState(index, idle), "AFK starts idle in " + idle);
                runner.Bool(C.ManualAfk, true);
                runner.Step(120);
                Check(runner.IsState(index, "AFK"), "Manual AFK plays from " + idle);
                runner.Bool(C.ManualAfk, false);
                runner.Step(120);
                Check(runner.IsState(index, idle), "Toggling AFK off restores " + idle);
            }
            runner.Bool("AFK", true);
            runner.Step(120);
            Check(runner.IsState(index, "AFK"), "Native AFK still starts the animation");
            runner.Bool(C.ManualAfk, true);
            runner.Bool("AFK", false);
            runner.Step(120);
            Check(runner.IsState(index, "AFK"), "Manual AFK takes over from native AFK");
            runner.Bool("AFK", true);
            runner.Bool(C.ManualAfk, false);
            runner.Step(120);
            Check(runner.IsState(index, "AFK"), "Native AFK stays active when the menu toggle is released");
            runner.Bool("AFK", false);
            runner.Step(120);
            Check(runner.IsState(index, "Sit"), "Clearing both AFK inputs restores seated idle");
        }
    }

    private static void VerifyMaterialBindings(VRCAvatarDescriptor avatar, AnimatorController fx,
        bool combinedWardrobe, Action<bool, string> check)
    {
        var state = fx.layers.Single(l => l.name == "Avatar brightness").stateMachine.defaultState;
        var clip = (AnimationClip)state.motion;
        check(state.timeParameterActive && state.timeParameter == C.Brightness && clip.length == 1
            && fx.parameters.Single(p => p.name == C.Brightness).defaultFloat == .5f,
            "Compiled brightness clip samples the slider from 0 to 1 and starts at 50%");
        var curves = AnimationUtility.GetCurveBindings(clip).ToLookup(b => b.path);
        var slots = new List<(string path, Material material)>();
        var particlePaths = new HashSet<string>();
        foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
        {
            string path = AnimationUtility.CalculateTransformPath(renderer.transform, avatar.transform);
            slots.AddRange(renderer.sharedMaterials.Where(m => m).Select(m => (path, m)));
            if (renderer is ParticleSystemRenderer) particlePaths.Add(path);
        }
        // MA emits material swaps in its own generated clips, even for a single-outfit avatar.
        // Only the combined wardrobe has the legacy NC Color layer and outfit selector.
        if (combinedWardrobe)
        {
            var colors = fx.layers.Single(l => l.name == "NC Color").stateMachine.states;
            check(colors.Length == SelestiaNocturneFit.Colors.Length, "All Nocturne palettes participate in brightness verification");
        }
        foreach (var animation in fx.animationClips.Distinct())
        foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(animation))
        {
            if (!binding.propertyName.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal)) continue;
            slots.AddRange(AnimationUtility.GetObjectReferenceCurve(animation, binding).Select(k => k.value).OfType<Material>()
                .Distinct().Select(m => (binding.path, m)));
        }

        int checkedSlots = 0;
        foreach (var slot in slots.Distinct())
        {
            bool toon = slot.material.HasProperty("_LightMinLimit");
            var bindings = curves[slot.path].ToArray();
            if (particlePaths.Contains(slot.path) && !toon && !slot.material.HasProperty("_Color"))
            {
                if (bindings.Length != 0)
                    throw new InvalidOperationException("Brightness targets an unsupported particle material on " + slot.path);
                continue;
            }
            if (toon ? !bindings.Any(b => b.propertyName == "material._LightMinLimit") : bindings.Length != 4)
                throw new InvalidOperationException("Missing brightness bindings on " + slot.path);
            foreach (var binding in bindings)
            {
                string property = binding.propertyName.Substring("material.".Length);
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                float original = property.StartsWith("_Color.", StringComparison.Ordinal)
                    ? slot.material.GetColor("_Color")["rgba".IndexOf(property.Last())] : slot.material.GetFloat(property);
                if (!Mathf.Approximately(curve.Evaluate(.5f), original))
                    throw new InvalidOperationException("Neutral brightness changed " + slot.path + " / " + slot.material.name + " / " + property);
            }
            checkedSlots++;
        }
        check(curves.Count > 0, $"Neutral curves match the authored values on {curves.Count} renderers and {checkedSlots} renderer/material combinations, including swapped palettes");
    }

    private static void VerifyRenderedBrightness(VRCAvatarDescriptor avatar, AnimatorController fx,
        bool combinedWardrobe, Action<bool, string> check)
    {
        var model = avatar.gameObject;
        var originalScene = model.scene;
        var scene = EditorSceneManager.NewPreviewScene();
        var previousTarget = RenderTexture.active;
        var target = new RenderTexture(256, 256, 24);
        var pixels = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
        var baseline = Object.Instantiate(fx);
        try
        {
            SceneManager.MoveGameObjectToScene(model, scene);
            var reference = Object.Instantiate(model);
            SceneManager.MoveGameObjectToScene(reference, scene);
            var separation = model.transform.right * 20;
            reference.transform.position += separation;
            baseline.layers = baseline.layers.Where(l => l.name != "Avatar brightness").ToArray();
            foreach (var renderer in reference.GetComponentsInChildren<Renderer>(true))
                renderer.SetPropertyBlock(null);
            var view = new GameObject("Brightness camera", typeof(Camera));
            SceneManager.MoveGameObjectToScene(view, scene);
            var camera = view.GetComponent<Camera>();
            camera.scene = scene;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.orthographic = true;
            camera.allowHDR = false;
            camera.targetTexture = target;
            var animator = model.GetComponent<Animator>();
            var head = animator.GetBoneTransform(HumanBodyBones.Head).position;
            var foot = animator.GetBoneTransform(HumanBodyBones.LeftFoot).position;
            camera.orthographicSize = Vector3.Distance(head, foot) * .68f;
            var center = Vector3.Lerp(foot, head, .55f);
            view.transform.position = center + model.transform.forward * 3;
            view.transform.LookAt(center);
            var lamp = new GameObject("Brightness key", typeof(Light));
            SceneManager.MoveGameObjectToScene(lamp, scene);
            lamp.transform.forward = -model.transform.forward - model.transform.up * .4f;
            var key = lamp.GetComponent<Light>();
            key.type = LightType.Directional;
            key.intensity = .55f;
            double Luminance()
            {
                camera.Render();
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                return pixels.GetPixels32().Average(c => .2126 * c.r + .7152 * c.g + .0722 * c.b);
            }
            using (var authored = new Runner(reference, baseline))
            using (var runner = new Runner(model, fx))
            {
                double Sample(float brightness)
                {
                    runner.Float(C.Brightness, brightness);
                    runner.Step();
                    return Luminance();
                }
                for (int outfit = 0; outfit < (combinedWardrobe ? 3 : 1); outfit++)
                {
                    if (combinedWardrobe) runner.Int("SS_Outfit", outfit);
                    runner.Step();
                    if (outfit == 2)
                    {
                        runner.Int("NC_Color", 9);
                        runner.Step();
                        var top = model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(r => r.name == "UV3_Top");
                        check(top.gameObject.activeInHierarchy && top.sharedMaterials.SequenceEqual(SelestiaNocturneFit.GetColorMaterials("Blue")[top.name]),
                            "Nocturne's blue materials are active while changing brightness");
                    }
                    double low = Sample(0), lower = Sample(.25f), neutral = Sample(.5f);
                    double upper = Sample(.75f), high = Sample(1), reset = Sample(.5f);
                    check(low < lower && lower < neutral * .97 && upper > neutral * 1.03 && upper < high
                        && low < neutral * .85 && high > neutral * 1.12 && Math.Abs(reset - neutral) < 1,
                        $"Rendered outfit {outfit} at 0/25/50/75/100/50% mean luminance (0-255): {low:F2}, {lower:F2}, {neutral:F2}, {upper:F2}, {high:F2}, {reset:F2}");
                    if (combinedWardrobe)
                    {
                        authored.Int("SS_Outfit", outfit);
                        authored.Int("NC_Color", outfit == 2 ? 9 : 0);
                    }
                    authored.Step();
                    view.transform.position += separation;
                    double original = Luminance();
                    view.transform.position -= separation;
                    check(Math.Abs(original - neutral) < .5, $"Outfit {outfit} at 50% matches the render without the brightness layer ({original:F2} vs {neutral:F2})");
                }
            }
        }
        finally
        {
            RenderTexture.active = previousTarget;
            SceneManager.MoveGameObjectToScene(model, originalScene);
            EditorSceneManager.ClosePreviewScene(scene);
            Object.DestroyImmediate(baseline);
            Object.DestroyImmediate(pixels);
            target.Release();
            Object.DestroyImmediate(target);
        }
    }
}
