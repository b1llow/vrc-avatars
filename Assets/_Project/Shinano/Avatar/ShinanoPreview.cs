using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

// Renders a built Shinano bundle in its default standing pose: built-preview.png, hair-preview.png and a log.
internal static class ShinanoPreview
{
    private const string Body = ShinanoBasePlugins.BodyRenderer;

    internal static string Render(string bundlePath, string directory)
    {
        Directory.CreateDirectory(directory);
        var log = new StringBuilder();
        var scene = EditorSceneManager.NewPreviewScene();
        var graph = PlayableGraph.Create("Shinano default standing preview");
        var bundle = AssetBundle.LoadFromFile(bundlePath);
        AvatarMask defaultMask = null;
        try
        {
            if (!bundle) throw new IOException("Could not open " + bundlePath);
            var prefab = bundle.LoadAsset<GameObject>(bundle.GetAllAssetNames().Single(path =>
                path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)));
            var stage = new GameObject("Compiled avatar preview");
            SceneManager.MoveGameObjectToScene(stage, scene);
            var avatar = UnityEngine.Object.Instantiate(prefab, stage.transform, false);
            var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
            var animator = avatar.GetComponent<Animator>();
            animator.runtimeAnimatorController = null;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            var fxLayer = descriptor.baseAnimationLayers.Single(layer => layer.type == VRCAvatarDescriptor.AnimLayerType.FX);
            var baseLayer = descriptor.baseAnimationLayers.Single(layer => layer.type == VRCAvatarDescriptor.AnimLayerType.Base);
            var fx = AnimatorControllerPlayable.Create(graph, fxLayer.animatorController);
            var locomotion = AnimatorControllerPlayable.Create(graph, baseLayer.animatorController);
            var mixer = AnimationLayerMixerPlayable.Create(graph, 2);
            graph.Connect(locomotion, 0, mixer, 0);
            graph.Connect(fx, 0, mixer, 1);
            mixer.SetInputWeight(0, 1);
            mixer.SetInputWeight(1, 1);
            var mask = fxLayer.mask;
            if (!mask)
            {
                defaultMask = mask = new AvatarMask();
                for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
                    mask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, false);
                mask.AddTransformPath(avatar.transform, true);
            }
            mixer.SetLayerMaskFromAvatarMask(1, mask);
            var output = AnimationPlayableOutput.Create(graph, "Avatar", animator);
            output.SetSourcePlayable(mixer);
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            graph.Play();
            graph.Evaluate(0);
            SetDefaults(locomotion, descriptor.expressionParameters);
            SetDefaults(fx, descriptor.expressionParameters);
            for (int i = 0; i < 4; i++) graph.Evaluate(1f / 60f);

            foreach (var root in new[] { avatar.transform.Find(ModularNadeModule.ModuleName), ModularFlightModule.FindRig(avatar.transform) })
            {
                if (root)
                    foreach (var renderer in root.GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
            }
            var image = AvatarPreviewCapture.CaptureOutfitCover(avatar, Body);
            var imagePath = Path.Combine(directory, "built-preview.png");
            File.WriteAllBytes(imagePath, image);
            var hairImage = AvatarPreviewCapture.CaptureHairIcon(avatar, 640);
            File.WriteAllBytes(Path.Combine(directory, "hair-preview.png"), hairImage);
            log.AppendLine("Bundle: " + Path.GetFileName(bundlePath));
            log.AppendLine("Preview images captured: " + imagePath);
            log.AppendLine("PASS");
            return imagePath;
        }
        catch (Exception error)
        {
            log.AppendLine("FAIL: " + error.Message);
            throw;
        }
        finally
        {
            graph.Destroy();
            if (defaultMask) UnityEngine.Object.DestroyImmediate(defaultMask);
            EditorSceneManager.ClosePreviewScene(scene);
            if (bundle) bundle.Unload(true);
            File.WriteAllText(Path.Combine(directory, "built-preview.txt"), log.ToString());
        }
    }

    internal static void SetDefaults(AnimatorControllerPlayable playable, VRCExpressionParameters expressions)
    {
        for (var i = 0; i < playable.GetParameterCount(); i++)
        {
            var parameter = playable.GetParameter(i);
            float? value = expressions.FindParameter(parameter.name)?.defaultValue;
            switch (parameter.name)
            {
                case "Grounded": case "IsLocal": case "IsAnimatorEnabled": case "Upright":
                case "ScaleFactor": case "ScaleFactorInverse": value = 1; break;
                case "TrackingType": case "AvatarVersion": value = 3; break;
                case "GestureLeft": case "GestureRight": case "Seated": case "AFK": value = 0; break;
            }
            if (!value.HasValue) continue;
            switch (parameter.type)
            {
                case AnimatorControllerParameterType.Float: playable.SetFloat(parameter.nameHash, value.Value); break;
                case AnimatorControllerParameterType.Int: playable.SetInteger(parameter.nameHash, Mathf.RoundToInt(value.Value)); break;
                case AnimatorControllerParameterType.Bool: playable.SetBool(parameter.nameHash, value.Value > 0.5f); break;
            }
        }
    }
}
