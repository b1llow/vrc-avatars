using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3.Dynamics.PhysBone.Components;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;
using static SelestiaChromiumAudit;

internal static class SelestiaChromiumHipChecks
{
    // Runs the identical garment checks directly on a formal Windows bundle, including an
    // older release. It does not mutate the source scene or install a local test avatar.
    internal static void VerifyBundle(string filename, string directory)
    {
        var errors = new List<string>();
        try { RunBundle(filename, directory, null); } catch (Exception ex) { errors.Add(ex.Message); }
        try { VerifySlitBundle(filename, directory); } catch (Exception ex) { errors.Add(ex.Message); }
        if (errors.Count != 0) throw new InvalidDataException(string.Join(" | ", errors));
    }

    internal static void VerifySlitBundle(string filename, string directory)
    {
        var errors = new List<string>();
        foreach (bool coat in new[] { false, true })
            try { RunBundle(filename, directory, coat); }
            catch (Exception ex) { errors.Add(ex.Message); }
        if (errors.Count != 0) throw new InvalidDataException(string.Join(" | ", errors));
    }

    private static void RunBundle(string filename, string directory, bool? jacket)
    {
        Directory.CreateDirectory(directory);
        var report = new StringBuilder();
        var stage = EditorSceneManager.NewPreviewScene();
        var graph = default(PlayableGraph);
        AssetBundle bundle = null;
        try
        {
            bundle = AssetBundle.LoadFromFile(Path.GetFullPath(filename));
            Require(bundle, "Could not load Chromium SDK bundle " + filename);
            string entry = bundle.GetAllAssetNames().Single(p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase));
            var clone = Object.Instantiate(bundle.LoadAsset<GameObject>(entry), new InstantiateParameters { scene = stage });
            var avatar = clone.GetComponent<VRCAvatarDescriptor>();
            var animator = clone.GetComponent<Animator>();
            var skeleton = Enumerable.Range(0, (int)HumanBodyBones.LastBone).Select(i => animator.GetBoneTransform((HumanBodyBones)i))
                .Where(b => b).SelectMany(b => b.GetComponentsInParent<Transform>(true)).Where(t => t != clone.transform).Distinct()
                .Select(t => (t, t.localPosition, t.localRotation)).ToArray();
            animator.runtimeAnimatorController = null;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            graph = PlayableGraph.Create("Chromium skirt drape");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var controller = avatar.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
            var fx = AnimatorControllerPlayable.Create(graph, controller);
            AnimationPlayableOutput.Create(graph, "FX", animator).SetSourcePlayable(fx);
            var inputs = Enumerable.Range(0, fx.GetParameterCount()).Select(fx.GetParameter).ToDictionary(p => p.name, p => p.type);
            void Set(string key, float value)
            {
                switch (inputs[key])
                {
                    case AnimatorControllerParameterType.Float: fx.SetFloat(key, value); break;
                    case AnimatorControllerParameterType.Int: fx.SetInteger(key, Mathf.RoundToInt(value)); break;
                    case AnimatorControllerParameterType.Bool: fx.SetBool(key, value > .5f); break;
                    default: throw new InvalidDataException("Unexpected FX input " + key);
                }
            }
            foreach (var input in avatar.expressionParameters.parameters.Where(p => p != null && inputs.ContainsKey(p.name))) Set(input.name, input.defaultValue);
            if (inputs.ContainsKey("IsLocal")) Set("IsLocal", 1);
            graph.Play();
            using var dynamics = new SelestiaGarmentDynamics.SdkDynamicsScope(clone, false, report);
            void Tick()
            {
                for (int i = 0; i < 30; i++) graph.Evaluate(1f / 60);
                foreach (var (t, p, q) in skeleton) t.SetLocalPositionAndRotation(p, q);
                dynamics.Step();
            }
            for (int i = 0; i < 3; i++) Tick();
            if (jacket.HasValue) StandingSlit(avatar, jacket.Value, Set, Tick, dynamics, report, directory);
            else Verify(avatar, FindToggle(avatar.expressionsMenu, "裙子"), Set, Tick, dynamics, report, directory);
        }
        catch (Exception error) { report.AppendLine("FAIL " + error); throw; }
        finally
        {
            string filenameReport = jacket.HasValue ? $"slit-{(jacket.Value ? "coat" : "no-coat")}-validation.txt" : "skirt-drape-validation.txt";
            File.WriteAllText(Path.Combine(directory, filenameReport), report.ToString());
            if (graph.IsValid()) graph.Destroy();
            EditorSceneManager.ClosePreviewScene(stage);
            if (bundle) bundle.Unload(true);
        }
    }

    private static void StandingSlit(VRCAvatarDescriptor avatar, bool coat, Action<string, float> set, Action tick,
        SelestiaGarmentDynamics.SdkDynamicsScope dynamics, StringBuilder report, string directory)
    {
        string mode = coat ? "coat" : "no-coat";
        set(FindToggle(avatar.expressionsMenu, "外套"), coat ? 1 : 0);
        set(FindToggle(avatar.expressionsMenu, "裙子"), 1);
        set(SelestiaHipSize.Parameter, 1); tick();
        var skins = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var skirt = skins.Single(r => r.name == "Chromium_Skirt");
        var pieces = skins.Where(r => r.name == "Selestia_body" || r.name.StartsWith("Chromium_", StringComparison.Ordinal)).Cast<Renderer>().ToArray();
        var bones = avatar.GetComponentsInChildren<VRCPhysBone>(true);
        var chain = bones.Single(b => b.name == (coat ? "SkirtWithJacket" : "Skirt"));
        Require(chain.isActiveAndEnabled && skirt.gameObject.activeInHierarchy, "Missing worn skirt simulation: " + mode);
        var surface = new Surface(avatar.transform, skirt);
        int fit = skirt.sharedMesh.GetBlendShapeIndex(SelestiaChromiumFit.FitShape);
        skirt.SetBlendShapeWeight(fit, 0); surface.Bake();
        var check = new SelestiaChromiumSlitChecks(surface.Vertices,
            SelestiaChromiumSlitChecks.Cloth(surface.Vertices, skirt.sharedMesh.GetTriangles(0)));
        var errors = new List<string>();
        check.Measure(surface.Vertices, "stock-rest", report, errors, false);
        CaptureViews(avatar, directory, $"slit-{mode}-stock-rest", pieces);
        skirt.SetBlendShapeWeight(fit, 100);
        var active = bones.Where(b => b.isActiveAndEnabled && (b == chain || b.name == "Butt_L" || b.name == "Butt_R")).ToArray();
        dynamics.EnablePhysics(active, active.SelectMany(b => b.colliders));
        for (int f = 0; f < 180; f++) dynamics.Step();
        try
        {
            foreach (var size in new[] { 0f, .25f, .5f, .75f, 1f })
            {
                set(SelestiaHipSize.Parameter, size); tick();
                for (int f = 0; f < 60; f++) dynamics.Step();
                surface.Bake();
                check.Measure(surface.Vertices, $"{mode}-{size * 100:0}", report, errors, true);
                if (size == 0 || size == 1) CaptureViews(avatar, directory, $"slit-{mode}-{size * 100:0}", pieces);
            }
        }
        finally { check.Write(Path.Combine(directory, $"slit-{mode}.csv")); }
        Require(errors.Count == 0, string.Join(" | ", errors));
        report.AppendLine("PASS standing factory slit and front fall at five hip sizes, " + mode);
    }
}
