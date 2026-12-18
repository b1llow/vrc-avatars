using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;
using static SelestiaGarmentDynamics;

// Disposable-clone integration checks. This tool never uploads or changes the source avatar.
public static class SelestiaNocturneValidation
{
    const string Prefabs = "Assets/BoutiqueSerina/B21_Nocturene_Classmate/Prefab/Selestia/";
    static readonly string[] Keys = { "Hat", "Earring", "Outer", "Top", "Skirt", "Stocking", "Shoes", "Bag", "Bra", "Panty" };
    static readonly string[] Colors = { "Default", "Black", "White", "Ivory", "Beige", "Brown", "WarmGray", "CoolGray", "Pink", "Blue" };
    static readonly string[] SSKeys = { "Hat", "Horn", "Up", "Bikini", "InnerStrip", "DressMain", "DressAcc", "Glove", "Shoes", "Wing", "Tail" };
    static readonly string[] SSNames = { "SuccubusSisterHat", "SuccubusHorn", "SuccubusSisterUp", "SuccubusSisterBikini", "SuccubusSisterInnerStrip", "SuccubusSisterDressMain", "SuccubusSisterDressAcc", "SuccubusSisterGlove", "SuccubusSisterShoes", "SuccubusWing", "SuccubusTail" };
    static readonly string[] OldNames = { "Selestia_costume_main", "Selestia_costume_glove", "Selestia_costume_stocking", "Selestia_costume_shoes", "Selestia_underwear_bra", "Selestia_underwear_panty" };
    static readonly string[] OldSwitches = { "Glove", "Stocking", "Shoes", "Top" };
    static readonly string[] FitShapes = { "Shrink_Elbow", "Shrink_Knee", "Stocking", "Foot_hill", "Shrink_Foot", "Shrink_Toe" };
    static bool DefaultPart(string key) => key != "Bra";
    static bool NocturneFullSetPart(string key) => key != "Bag" && DefaultPart(key);
    static SdkDynamicsScope validationDynamics;

    [MenuItem("Selestia/Diagnose Nocturne Dynamics")]
    public static void DiagnoseDynamics()
    {
        var report = new StringBuilder("Nocturne geometry/dynamics diagnostic " + DateTime.UtcNow.ToString("u") + "\n");
        report.AppendLine("Scope: actual local SDK constraint jobs in edit mode on disposable clones; PhysBone/contact simulation is disabled in this two-mode diagnostic. Not a VRChat in-game test. FX-only previews are a negative control, not an acceptance test.");
        try
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Use edit mode.");
            using var preview = new SelestiaPreviewSource();
            var source = preview.Descriptor;
            for (int mode = 0; mode < 2; mode++)
            {
                string label = new[] { "fx-only", "constraints", "full-sdk" }[mode];
                GameObject clone = null;
                PlayableGraph graph = default;
                SdkDynamicsScope dynamics = null;
                try
                {
                    clone = Object.Instantiate(source.gameObject);
                    clone.name = "Nocturne_Diagnostic_Temporary_" + label;
                    clone.transform.position = new Vector3(100, 0, 0);
                    var before = CaptureGeometry(clone);
                    AvatarPreviewBuild.RequireCompiled(clone);
                    var rest = CaptureGeometry(clone);
                    foreach (var name in Names)
                    {
                        var a = before[name]; var b = rest[name];
                        float max = a.Length == b.Length ? a.Zip(b, (x, y) => (x - y).magnitude).Max() : float.PositiveInfinity;
                        report.AppendLine("NDMF_REST " + label + "/" + name + ": vertices=" + a.Length + "->" + b.Length + "; maxPositionDeltaMeters=" + max.ToString("G9"));
                        if (max > 0.0002f) report.AppendLine("ATTENTION rest geometry changed by more than 0.2 mm: " + name);
                    }
                    SetDiagnosticVisibility(clone);
                    if (mode == 0) RenderPreview(clone, "Nocturne-diagnostic-rest.png", Vector3.forward);
                    if (mode > 0) dynamics = new SdkDynamicsScope(clone, mode == 2, report);
                    var descriptor = clone.GetComponent<VRCAvatarDescriptor>();
                    var fx = descriptor.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
                    var animator = clone.GetComponent<Animator>();
                    animator.runtimeAnimatorController = null; animator.applyRootMotion = false; animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    graph = PlayableGraph.Create("Nocturne diagnostic " + label); graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    var playable = AnimatorControllerPlayable.Create(graph, fx);
                    AnimationPlayableOutput.Create(graph, "FX", animator).SetSourcePlayable(playable); graph.Play();
                    AnimatorBuildUtility.ApplyDefaults(playable, descriptor.expressionParameters);
                    ResetParts(playable); playable.SetInteger("SS_Outfit", 2); playable.SetInteger("NC_Color", 0); playable.SetFloat("Breast size", 0.5f);
                    for (int frame = 0; frame < 180; frame++) { graph.Evaluate(1f / 60f); dynamics?.Step(); }
                    dynamics?.ReportState(report);
                    ReportStretch(clone, rest, report, label);
                    RenderPreview(clone, "Nocturne-diagnostic-" + label + "-front.png", Vector3.forward);
                    RenderPreview(clone, "Nocturne-diagnostic-" + label + "-side.png", Vector3.right);
                    playable.SetBool("NC_P_Skirt", false);
                    for (int frame = 0; frame < 30; frame++) { graph.Evaluate(1f / 60f); dynamics?.Step(); }
                    RenderPreview(clone, "Nocturne-diagnostic-" + label + "-skirt-off.png", Vector3.forward);
                    report.AppendLine("COMPLETED " + label);
                }
                finally
                {
                    if (graph.IsValid()) graph.Destroy();
                    if (dynamics != null) dynamics.Dispose(); // destroys its clone while its isolated SDK manager is still installed
                    else if (clone != null) Object.DestroyImmediate(clone);
                }
            }
            report.AppendLine("NOCTURNE_DYNAMICS_DIAGNOSTIC_COMPLETE; inspect images and geometry metrics before accepting animated fit.");
        }
        catch (Exception ex) { report.AppendLine("EXCEPTION " + ex); Debug.LogException(ex); }
        finally { File.WriteAllText("Nocturne-dynamics-diagnostic.txt", report.ToString(), Encoding.UTF8); Debug.Log("Nocturne dynamics diagnostic written: Nocturne-dynamics-diagnostic.txt"); }
    }

    static void SetDiagnosticVisibility(GameObject root)
    {
        foreach (var name in OldNames.Concat(SSNames)) Renderer(root, name).gameObject.SetActive(false);
        for (int i = 0; i < Names.Length; i++)
        {
            var r = Renderer(root, Names[i]);
            for (var parent = r.transform.parent; parent != null && parent != root.transform; parent = parent.parent) parent.gameObject.SetActive(true);
            r.gameObject.SetActive(DefaultPart(Keys[i]));
        }
    }

    [MenuItem("Selestia/Validate Nocturne Wardrobe")]
    public static void Validate()
    {
        var report = new StringBuilder("Nocturne wardrobe integration validation " + DateTime.UtcNow.ToString("u") + "\n");
        report.AppendLine("Scope: NDMF preprocessing, manual Unity Animator Playables and actual SDK constraint jobs on a disposable clone; not an in-game VRChat test. PhysBone motion/contact jobs are not simulated. ParameterDriver effects are explicitly simulated from audited SDK driver data.");
        int failures = 0;
        Action<bool, string> check = (ok, text) => { report.AppendLine((ok ? "PASS " : "FAIL ") + text); if (!ok) failures++; };
        GameObject clone = null;
        PlayableGraph graph = default;
        SelestiaPreviewSource preview = null;
        try
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Use edit mode.");
            preview = new SelestiaPreviewSource();
            var source = preview.Descriptor;
            var originalFit = ReadFit(source.gameObject);
            long sourceBodyTriangles = TriangleCount(Renderer(source.gameObject, "Selestia_body").sharedMesh);
            var sourceBones = CaptureBones(source.gameObject);
            clone = Object.Instantiate(source.gameObject);
            clone.name = "Nocturne_Validation_Temporary";
            clone.transform.position = new Vector3(100, 0, 0);
            AvatarPreviewBuild.RequireCompiled(clone);
            var restGeometry = CaptureGeometry(clone);
            var descriptor = clone.GetComponent<VRCAvatarDescriptor>();
            var renderers = clone.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            check(clone.GetComponentsInChildren<Transform>(true).Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject)) == 0, "No missing scripts after NDMF");
            foreach (var renderer in renderers)
            {
                check(renderer.sharedMesh != null, "Mesh present: " + renderer.name);
                check(renderer.sharedMaterials.All(m => m != null && m.shader != null && m.shader.name != "Hidden/InternalErrorShader"), "Materials/shaders resolve: " + renderer.name);
                AuditBones(renderer, clone.transform, sourceBones, report, check);
            }
            report.AppendLine("Included triangles=" + renderers.Sum(r => TriangleCount(r.sharedMesh)) + "; skinned renderers=" + renderers.Length);
            var components = clone.GetComponentsInChildren<Component>(true).Where(c => c != null).ToArray();
            report.AppendLine("PhysBones=" + components.Count(c => c.GetType().Name == "VRCPhysBone") + "; Colliders=" + components.Count(c => c.GetType().Name == "VRCPhysBoneCollider") + "; VRCParentConstraints=" + components.Count(c => c.GetType().Name == "VRCParentConstraint"));
            CheckParameters(descriptor.expressionParameters, check, report);
            CheckMenus(descriptor.expressionsMenu, check, report);
            var fx = descriptor.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController as AnimatorController;
            if (fx == null) throw new InvalidOperationException("Expected processed FX AnimatorController.");
            var brightness = Object.Instantiate(descriptor);
            try { SelestiaExpressionChecks.VerifyBrightness(brightness, fx, true, check); }
            finally { Object.DestroyImmediate(brightness.gameObject); }
            var ncDriver = AuditDriver(fx, "NC_WearAll", 2, Keys.ToDictionary(k => "NC_P_" + k, k => NocturneFullSetPart(k) ? 1f : 0f), check);
            var ssDriver = AuditDriver(fx, "SS_WearAll", 1, SSKeys.ToDictionary(k => "SS_P_" + k, k => 1f), check);
            var originalParts = OldSwitches.ToDictionary(k => k, k => 1f);
            originalParts.Add("SELESTIA_costume", 0);
            var originalDriver = AuditDriver(fx, SelestiaExpressionControls.OriginalWearAll, 0, originalParts, check);
            validationDynamics = new SdkDynamicsScope(clone, false, report);
            var animator = clone.GetComponent<Animator>();
            animator.runtimeAnimatorController = null;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.applyRootMotion = false;
            graph = PlayableGraph.Create("Nocturne Integration Validation");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var playable = AnimatorControllerPlayable.Create(graph, fx);
            AnimationPlayableOutput.Create(graph, "FX", animator).SetSourcePlayable(playable);
            graph.Play();
            AnimatorBuildUtility.ApplyDefaults(playable, descriptor.expressionParameters);
            ResetParts(playable);
            foreach (var key in OldSwitches) playable.SetBool(key, true);
            playable.SetInteger("SELESTIA_costume", 0);
            playable.SetFloat("Breast size", 0.5f);
            playable.SetInteger("SS_Outfit", 0);
            Tick(graph);
            var body = Renderer(clone, "Selestia_body");
            check(TriangleCount(body.sharedMesh) == sourceBodyTriangles, "Dynamic deletion preserves all source body triangles in compiled mesh");
            long fullBody = BodyGeometry(body, report, "original baseline");
            check(fullBody == sourceBodyTriangles, "Original outfit retains complete body geometry");
            // All six directed transitions across original, SuccubusSister and Nocturne.
            foreach (var pair in new[] { (0, 1), (1, 0), (0, 2), (2, 0), (1, 2), (2, 1) })
            {
                ResetParts(playable);
                playable.SetInteger("SS_Outfit", pair.Item1); Tick(graph);
                playable.SetInteger("SS_Outfit", pair.Item2); Tick(graph);
                string label = "Outfit " + pair.Item1 + " -> " + pair.Item2;
                CheckOutfit(clone, playable, pair.Item2, label, check);
                CheckFit(clone, pair.Item2 == 0 ? originalFit : ExpectedFit(pair.Item2, true), label, check);
                long geometry = BodyGeometry(body, report, label);
                check(pair.Item2 == 2 ? geometry > 0 && geometry < fullBody : geometry == fullBody, label + ": correct body geometry restoration/hiding");
            }
            playable.SetInteger("SS_Outfit", 2); ResetParts(playable); Tick(graph);
            long dressedBody = BodyGeometry(body, report, "NC default");
            for (int i = 0; i < Keys.Length; i++)
            {
                string key = Keys[i];
                bool changed = !DefaultPart(key);
                playable.SetBool("NC_P_" + key, changed); Tick(graph);
                CheckOutfit(clone, playable, 2, "NC individual " + key + "=" + changed, check);
                CheckFit(clone, ExpectedFit(2, playable.GetBool("NC_P_Shoes")), "NC individual fit " + key, check);
                long geometry = BodyGeometry(body, report, "NC individual " + key);
                bool removesMask = key == "Outer" || key == "Top" || key == "Stocking";
                check(removesMask ? geometry > dressedBody : geometry == dressedBody, "Only the intended body-mask region changes with " + key);
                playable.SetBool("NC_P_" + key, DefaultPart(key)); Tick(graph);
                CheckOutfit(clone, playable, 2, "NC restore " + key, check);
                check(BodyGeometry(body, report, "NC restored " + key) == dressedBody, "Body geometry restored after part " + key);
            }
            foreach (string key in new[] { "Outer", "Top", "Stocking" }) playable.SetBool("NC_P_" + key, false);
            Tick(graph);
            check(BodyGeometry(body, report, "NC all body-masking parts off") == fullBody, "Turning off all masking parts restores full body geometry");
            foreach (int outfit in new[] { 1, 0 })
            {
                playable.SetInteger("SS_Outfit", outfit); Tick(graph);
                check(BodyGeometry(body, report, "NC masks-off to outfit " + outfit) == fullBody, "NC masks cannot leak into outfit " + outfit);
            }
            ResetParts(playable); playable.SetInteger("SS_Outfit", 2); Tick(graph);
            CheckColors(clone, playable, graph, check, report);
            CheckBreastSync(clone, playable, graph, check);
            playable.SetFloat("Breast size", 0.5f); playable.SetInteger("NC_Color", 0); Tick(graph);
            validationDynamics.ReportState(report);
            check(ReportStretch(clone, restGeometry, report, "validated-sdk") == 0, "Evaluated Nocturne skirt has no mesh edges lengthened by more than 5 cm from its rest shape");
            RenderPreview(clone, "Nocturne-preview-front.png", Vector3.forward);
            RenderPreview(clone, "Nocturne-preview-side.png", Vector3.right);
            RenderPreview(clone, "Nocturne-preview-back.png", Vector3.back);
            playable.SetBool("NC_P_Outer", false); Tick(graph);
            RenderPreview(clone, "Nocturne-preview-outer-off.png", Vector3.forward);
            playable.SetBool("NC_P_Outer", true); playable.SetBool("NC_P_Stocking", false); playable.SetBool("NC_P_Shoes", false); Tick(graph);
            CheckFit(clone, ExpectedFit(2, false), "NC barefoot", check);
            RenderPreview(clone, "Nocturne-preview-barefeet.png", Vector3.forward);
            ResetParts(playable);
            // Existing SuccubusSister parts and shoe logic must remain independent of NC.
            playable.SetInteger("SS_Outfit", 1); Tick(graph);
            for (int i = 0; i < SSKeys.Length; i++)
            {
                playable.SetBool("SS_P_" + SSKeys[i], false); Tick(graph);
                CheckOutfit(clone, playable, 1, "SS regression OFF " + SSKeys[i], check);
                CheckFit(clone, ExpectedFit(1, playable.GetBool("SS_P_Shoes")), "SS regression fit " + SSKeys[i], check);
                check(BodyGeometry(body, report, "SS part " + SSKeys[i]) == fullBody, "NC masking absent during SS part " + SSKeys[i]);
                playable.SetBool("SS_P_" + SSKeys[i], true); Tick(graph);
            }
            foreach (var key in OldSwitches) playable.SetBool(key, false);
            playable.SetInteger("SELESTIA_costume", 1);
            foreach (int outfit in new[] { 2, 1, 0 })
            {
                playable.SetInteger("SS_Outfit", outfit); Tick(graph);
                CheckOutfit(clone, playable, outfit, "Old switches OFF, outfit=" + outfit, check);
                CheckFit(clone, outfit == 0 ? FitShapes.ToDictionary(s => s, s => 0f) : ExpectedFit(outfit, true), "Old switches isolated " + outfit, check);
            }
            foreach (var key in OldSwitches) playable.SetBool(key, true);
            playable.SetInteger("SELESTIA_costume", 0);
            foreach (var info in new[] { ssDriver, ncDriver })
                if (info != null) TestDriver(info, clone, playable, graph, check, report);
            if (originalDriver != null)
                foreach (int startingOutfit in new[] { 0, 1, 2 })
                    TestOriginalFullSet(originalDriver, startingOutfit, clone, playable, graph, originalFit, check);
            // Remember independent part choices and color through a round trip.
            ResetParts(playable); playable.SetInteger("SS_Outfit", 2);
            playable.SetBool("NC_P_Bag", false); playable.SetBool("NC_P_Bra", true); playable.SetInteger("NC_Color", 9); Tick(graph);
            playable.SetInteger("SS_Outfit", 0); Tick(graph);
            playable.SetInteger("SS_Outfit", 2); Tick(graph);
            CheckOutfit(clone, playable, 2, "NC remembered choices after original round trip", check);
            check(!Visible(clone, "UV7_Bag") && Visible(clone, "UV2_Bra") && playable.GetInteger("NC_Color") == 9, "Bag/Bra/color choices survive outfit round trip");
            ResetParts(playable); playable.SetInteger("NC_Color", 0); Tick(graph);
            RenderPreview(clone, "Nocturne-preview-default.png", Vector3.forward);
            report.AppendLine("Preview meshes exclude triangles weighted to active MA deletion masks and retain the evaluated SDK constraint pose. The clone-only Locked flag reproduces the SDK's implicit runtime lock. Source constraints are untouched.");
        }
        catch (Exception ex) { failures++; report.AppendLine("EXCEPTION " + ex); Debug.LogException(ex); }
        finally
        {
            if (graph.IsValid()) graph.Destroy();
            if (validationDynamics != null) { validationDynamics.Dispose(); validationDynamics = null; }
            else if (clone != null) Object.DestroyImmediate(clone);
            preview?.Dispose();
            report.AppendLine("Failures=" + failures);
            report.AppendLine(failures == 0 ? "NOCTURNE_VALIDATION_PASS" : "NOCTURNE_VALIDATION_FAIL");
            File.WriteAllText("Selestia-nocturne-validation.txt", report.ToString(), Encoding.UTF8);
            if (failures == 0) Debug.Log("NOCTURNE_VALIDATION_PASS: Selestia-nocturne-validation.txt");
            else Debug.LogError("NOCTURNE_VALIDATION_FAIL (" + failures + "): Selestia-nocturne-validation.txt");
        }
    }

    static void Tick(PlayableGraph graph)
    {
        for (int i = 0; i < 90; i++) { graph.Evaluate(1f / 60); validationDynamics?.Step(); }
    }
    static bool Visible(GameObject root, string name)
    {
        var r = Renderer(root, name);
        return r.enabled && r.gameObject.activeInHierarchy;
    }
    static void ResetParts(AnimatorControllerPlayable p)
    {
        foreach (var key in Keys) p.SetBool("NC_P_" + key, DefaultPart(key));
        foreach (var key in SSKeys) p.SetBool("SS_P_" + key, true);
    }
    static Dictionary<string, float> ReadFit(GameObject root)
    {
        var body = Renderer(root, "Selestia_body");
        return FitShapes.ToDictionary(s => s, s => {
            int index = body.sharedMesh.GetBlendShapeIndex(s);
            if (index < 0) throw new InvalidOperationException("Body shape missing: " + s);
            return body.GetBlendShapeWeight(index);
        });
    }
    static Dictionary<string, float> ExpectedFit(int outfit, bool shoes)
    {
        return FitShapes.ToDictionary(s => s, s => outfit == 1 && shoes && new[] { "Stocking", "Foot_hill", "Shrink_Foot", "Shrink_Toe" }.Contains(s)
            ? 100f : outfit == 2 && shoes && s == "Foot_hill" ? 100f : 0f);
    }
    static void CheckFit(GameObject root, Dictionary<string, float> expected, string label, Action<bool, string> check)
    {
        var actual = ReadFit(root);
        foreach (var pair in expected) check(Mathf.Abs(actual[pair.Key] - pair.Value) < 0.1f, label + ": " + pair.Key + "=" + actual[pair.Key] + " expected=" + pair.Value);
    }
    static void CheckOutfit(GameObject root, AnimatorControllerPlayable p, int outfit, string label, Action<bool, string> check)
    {
        var old = new[] { p.GetInteger("SELESTIA_costume") == 0, p.GetBool("Glove"), p.GetBool("Stocking"), p.GetBool("Shoes"), p.GetInteger("SELESTIA_costume") == 1, true };
        for (int i = 0; i < OldNames.Length; i++) check(Visible(root, OldNames[i]) == (outfit == 0 && old[i]), label + ": old visibility " + OldNames[i]);
        for (int i = 0; i < SSNames.Length; i++) check(Visible(root, SSNames[i]) == (outfit == 1 && p.GetBool("SS_P_" + SSKeys[i])), label + ": SS visibility " + SSNames[i]);
        for (int i = 0; i < Names.Length; i++) check(Visible(root, Names[i]) == (outfit == 2 && p.GetBool("NC_P_" + Keys[i])), label + ": NC visibility " + Names[i]);
    }

    static void CheckParameters(VRCExpressionParameters parameters, Action<bool, string> check, StringBuilder report)
    {
        if (parameters == null) throw new InvalidOperationException("Missing expression parameters.");
        int cost = parameters.CalcTotalCost();
        check(cost <= VRCExpressionParameters.MAX_PARAMETER_COST, "Synced parameter cost=" + cost + "/" + VRCExpressionParameters.MAX_PARAMETER_COST);
        foreach (var key in Keys)
        {
            var p = parameters.FindParameter("NC_P_" + key);
            check(p != null && p.valueType == VRCExpressionParameters.ValueType.Bool && p.saved && p.networkSynced
                && (p.defaultValue > 0.5f) == DefaultPart(key), "NC saved/synced Bool and author default: " + key);
        }
        foreach (var name in new[] { "NC_WearAll", "SS_WearAll", SelestiaExpressionControls.OriginalWearAll })
        {
            var p = parameters.FindParameter(name);
            check(p != null && p.valueType == VRCExpressionParameters.ValueType.Bool && !p.saved && !p.networkSynced && p.defaultValue == 0, "Local unsaved action Bool: " + name);
        }
        var color = parameters.FindParameter("NC_Color");
        check(color != null && color.valueType == VRCExpressionParameters.ValueType.Int && color.saved && color.networkSynced && color.defaultValue == 0, "NC_Color is default-0 saved/synced Int");
        var outfit = parameters.FindParameter("SS_Outfit");
        check(outfit != null && outfit.valueType == VRCExpressionParameters.ValueType.Int && outfit.saved && outfit.networkSynced, "Shared outfit selection remains saved/synced Int");
    }
    static List<VRCExpressionsMenu.Control> WalkMenu(VRCExpressionsMenu menu, string path, HashSet<VRCExpressionsMenu> ancestors, Action<bool, string> check, StringBuilder report)
    {
        var result = new List<VRCExpressionsMenu.Control>();
        if (menu == null || !ancestors.Add(menu)) { check(false, "Missing/cyclic menu: " + path); return result; }
        check(menu.controls.Count <= 8, "Menu count " + path + "=" + menu.controls.Count);
        foreach (var control in menu.controls)
        {
            report.AppendLine("MENU " + path + "/" + control.name + ": " + control.parameter?.name + "=" + control.value);
            result.Add(control);
            if (control.type == VRCExpressionsMenu.Control.ControlType.SubMenu)
                result.AddRange(WalkMenu(control.subMenu, path + "/" + control.name, ancestors, check, report));
        }
        ancestors.Remove(menu);
        return result;
    }
    static void CheckMenus(VRCExpressionsMenu root, Action<bool, string> check, StringBuilder report)
    {
        WalkMenu(root, "模型功能", new HashSet<VRCExpressionsMenu>(), check, report);
        var clothes = root?.controls.SingleOrDefault(c => c.name == "衣服")?.subMenu;
        var original = clothes?.controls.SingleOrDefault(c => c.name == "原装" && c.type == VRCExpressionsMenu.Control.ControlType.SubMenu)?.subMenu;
        var fullSet = original?.controls.FirstOrDefault();
        check(fullSet != null && fullSet.name == "全套" && fullSet.type == VRCExpressionsMenu.Control.ControlType.Button
            && fullSet.parameter?.name == SelestiaExpressionControls.OriginalWearAll && fullSet.value == 1,
            "衣服/原装/全套 is the first button in the original outfit menu");
        check(clothes != null && clothes.controls.All(c => c.name != "切回原装" && c.name != "原装部件"),
            "Legacy original outfit entries were removed from 衣服");
        check(original != null && original.controls.Skip(1).All(c => c.type == VRCExpressionsMenu.Control.ControlType.Toggle && c.value == 1)
            && original.controls.Skip(1).Select(c => c.parameter?.name).OrderBy(n => n)
                .SequenceEqual(OldSwitches.Append("SELESTIA_costume").OrderBy(n => n)),
            "原装 contains all five individual clothing controls");
        var menu = clothes?.controls.SingleOrDefault(c => c.name == "NocturneClassmate")?.subMenu;
        check(menu != null, "Menu 模型功能/衣服/NocturneClassmate exists");
        check(clothes?.controls.Any(c => c.name == "SuccubusSister" && c.subMenu != null) == true, "SuccubusSister menu retained");
        if (menu == null) return;
        var ncControls = WalkMenu(menu, "NC", new HashSet<VRCExpressionsMenu>(), check, report);
        var actions = ncControls.Where(c => c.parameter != null && (c.parameter.name == "NC_WearAll" || c.parameter.name == "NC_Color" || c.parameter.name.StartsWith("NC_P_"))).ToArray();
        check(actions.Length == 21, "NC contains exactly 21 outfit/part/color actions");
        var all = actions.SingleOrDefault(c => c.parameter.name == "NC_WearAll");
        check(all != null && all.name == "全套" && all.type == VRCExpressionsMenu.Control.ControlType.Button && all.value == 1, "NC 全套 is the WearAll action button");
        foreach (var key in Keys)
        {
            var entries = actions.Where(c => c.parameter.name == "NC_P_" + key).ToArray();
            check(entries.Length == 1 && entries[0].type == VRCExpressionsMenu.Control.ControlType.Toggle && entries[0].value == 1, "One independent part Toggle: " + key);
        }
        var colors = actions.Where(c => c.parameter.name == "NC_Color").ToArray();
        check(colors.Length == 10 && colors.Select(c => (int)c.value).OrderBy(i => i).SequenceEqual(Enumerable.Range(0, 10))
            && colors.All(c => c.type == VRCExpressionsMenu.Control.ControlType.Toggle), "Ten persistent color toggles cover integer values 0..9");
        foreach (var control in actions)
        {
            var icon = control.icon;
            string path = icon == null ? "" : AssetDatabase.GetAssetPath(icon);
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            check(icon != null && icon.width > 0 && icon.height > 0 && icon.width <= 256 && icon.height <= 256, "Action icon dimensions <=256: " + control.name);
            check(importer != null && !importer.isReadable && !importer.mipmapEnabled
                && importer.textureCompression != TextureImporterCompression.Uncompressed, "Action icon uses compressed non-readable/no-mipmap import: " + control.name);
        }
    }
    sealed class DriverInfo
    {
        public string Trigger; public int Outfit; public int Layer;
        public AnimatorState Apply; public AnimatorState Idle;
        public VRCAvatarParameterDriver Driver;
    }
    static IEnumerable<AnimatorStateMachine> Machines(AnimatorStateMachine sm)
    {
        yield return sm;
        foreach (var child in sm.stateMachines) foreach (var nested in Machines(child.stateMachine)) yield return nested;
    }
    static DriverInfo AuditDriver(AnimatorController fx, string trigger, int outfit, Dictionary<string, float> expected, Action<bool, string> check)
    {
        expected = new Dictionary<string, float>(expected) { ["SS_Outfit"] = outfit };
        var matches = new List<DriverInfo>();
        for (int i = 0; i < fx.layers.Length; i++)
            foreach (var sm in Machines(fx.layers[i].stateMachine))
                foreach (var state in sm.states)
                    foreach (var driver in state.state.behaviours.OfType<VRCAvatarParameterDriver>())
                        if (driver.parameters.Any(p => p.name == "SS_Outfit" && Mathf.Approximately(p.value, outfit)))
                            matches.Add(new DriverInfo { Driver = driver, Apply = state.state, Layer = i, Trigger = trigger, Outfit = outfit });
        check(matches.Count == 1, "One standard full-set driver for " + trigger);
        if (matches.Count != 1) return null;
        var info = matches[0];
        check(info.Driver.localOnly, trigger + " driver is local-only");
        foreach (var pair in expected)
        {
            var assignments = info.Driver.parameters.Where(p => p.name == pair.Key).ToArray();
            check(assignments.Length == 1 && assignments[0].type == VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType.Set
                && Mathf.Approximately(assignments[0].value, pair.Value), trigger + " driver Set " + pair.Key + "=" + pair.Value);
        }
        check(info.Driver.parameters.All(p => expected.ContainsKey(p.name) || (trigger == "NC_WearAll" && p.name == "NC_Color" && p.value == 0)), trigger + " driver has no unexpected parameter writes");
        var incoming = Machines(fx.layers[info.Layer].stateMachine).SelectMany(sm => sm.anyStateTransitions.Concat(sm.states.SelectMany(s => s.state.transitions)));
        check(incoming.Any(t => t.destinationState == info.Apply && !t.hasExitTime && t.conditions.Any(c => c.parameter == trigger && c.mode == AnimatorConditionMode.If)), trigger + " true enters Apply without exit-time wait");
        info.Idle = info.Apply.transitions.FirstOrDefault(t => !t.hasExitTime && t.conditions.Any(c => c.parameter == trigger && c.mode == AnimatorConditionMode.IfNot))?.destinationState;
        check(info.Idle != null, trigger + " false returns to Idle");
        return info;
    }
    static void TestDriver(DriverInfo info, GameObject clone, AnimatorControllerPlayable p, PlayableGraph graph, Action<bool, string> check, StringBuilder report)
    {
        ResetParts(p);
        foreach (var key in Keys) p.SetBool("NC_P_" + key, !NocturneFullSetPart(key));
        foreach (var key in SSKeys) p.SetBool("SS_P_" + key, false);
        p.SetInteger("SS_Outfit", 0); p.SetBool(info.Trigger, true); Tick(graph);
        check(p.GetCurrentAnimatorStateInfo(info.Layer).shortNameHash == Animator.StringToHash(info.Apply.name), info.Trigger + " reaches Apply state");
        SimulateDriver(info, p);
        Tick(graph);
        CheckOutfit(clone, p, info.Outfit, "Simulated " + info.Trigger + " effects", check);
        var keys = info.Outfit == 1 ? SSKeys : Keys;
        foreach (var key in keys) check(p.GetBool((info.Outfit == 1 ? "SS_P_" : "NC_P_") + key) == (info.Outfit == 1 || NocturneFullSetPart(key)), info.Trigger + " applies its full-set choice for " + key);
        p.SetBool(info.Trigger, false); Tick(graph);
        check(info.Idle != null && p.GetCurrentAnimatorStateInfo(info.Layer).shortNameHash == Animator.StringToHash(info.Idle.name), info.Trigger + " releases back to Idle");
        if (info.Outfit == 2)
        {
            p.SetBool("NC_P_Bag", true);
            Tick(graph);
            check(Visible(clone, "UV7_Bag"), "The Nocturne bag can still be enabled after applying the full set");
        }
        report.AppendLine("LIMITATION " + info.Trigger + ": SDK driver configuration/state transitions checked; parameter writes explicitly simulated, not VRChat callback execution.");
    }

    static void TestOriginalFullSet(DriverInfo info, int startingOutfit, GameObject clone, AnimatorControllerPlayable p,
        PlayableGraph graph, Dictionary<string, float> originalFit, Action<bool, string> check)
    {
        foreach (var key in OldSwitches) p.SetBool(key, false);
        bool ribbon = startingOutfit == 1;
        p.SetBool(SelestiaHairAccessories.Ribbon, ribbon);
        p.SetInteger("SELESTIA_costume", 1);
        p.SetInteger("SS_Outfit", startingOutfit);
        Tick(graph);

        string label = "Original full set from outfit " + startingOutfit;
        p.SetBool(info.Trigger, true);
        Tick(graph);
        check(p.GetCurrentAnimatorStateInfo(info.Layer).shortNameHash == Animator.StringToHash(info.Apply.name), label + " reaches Apply");
        SimulateDriver(info, p);
        Tick(graph);
        check(p.GetBool(SelestiaHairAccessories.Ribbon) == ribbon, label + " preserves the independent ribbon setting");
        check(p.GetInteger("SS_Outfit") == 0 && p.GetInteger("SELESTIA_costume") == 0 && OldSwitches.All(p.GetBool),
            label + " restores original outfit and all parts");
        CheckOutfit(clone, p, 0, label, check);
        CheckFit(clone, originalFit, label, check);

        p.SetBool(info.Trigger, false);
        Tick(graph);
        check(info.Idle != null && p.GetCurrentAnimatorStateInfo(info.Layer).shortNameHash == Animator.StringToHash(info.Idle.name), label + " releases back to Idle");
    }

    static void SimulateDriver(DriverInfo info, AnimatorControllerPlayable p)
    {
        foreach (var assignment in info.Driver.parameters)
        {
            if (assignment.type != VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType.Set) continue;
            if (assignment.name == "SS_Outfit" || assignment.name == "NC_Color" || assignment.name == "SELESTIA_costume")
                p.SetInteger(assignment.name, Mathf.RoundToInt(assignment.value));
            else p.SetBool(assignment.name, assignment.value > 0.5f);
        }
    }

    static void CheckColors(GameObject root, AnimatorControllerPlayable p, PlayableGraph graph, Action<bool, string> check, StringBuilder report)
    {
        var repairedNames = new HashSet<string> { "UV7_Black", "UV7_CoolGray", "UV7_White" };
        var whiteBagTexture = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/BoutiqueSerina/B21_Nocturene_Classmate/Texture/BaseColor/UV7/UV7_White.png");
        for (int color = 0; color < Colors.Length; color++)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Prefabs + "Selestia_" + Colors[color] + ".prefab");
            if (prefab == null) throw new InvalidOperationException("Missing original color prefab: " + Colors[color]);
            p.SetInteger("NC_Color", color); Tick(graph);
            for (int i = 0; i < Names.Length; i++)
            {
                var expected = Renderer(prefab, Names[i]).sharedMaterials.Select(m => {
                    if (!repairedNames.Contains(m.name)) return m;
                    var repaired = AssetDatabase.LoadAssetAtPath<Material>(SelestiaNocturneFit.Folder + "/Materials/" + m.name + ".mat");
                    check(repaired != null && repaired.GetTexture("_MainTex") == whiteBagTexture, "Repaired bag material uses bundled white base texture: " + m.name);
                    return repaired;
                }).ToArray();
                var actual = Renderer(root, Names[i]).sharedMaterials;
                check(actual.SequenceEqual(expected), "Author material palette " + Colors[color] + "/" + Names[i] + " = " + string.Join(",", actual.Select(m => m == null ? "NULL" : m.name)));
                foreach (var mat in actual)
                    check(mat != null && mat.HasProperty("_MainTex") && mat.GetTexture("_MainTex") != null, "Active main texture resolves " + Colors[color] + "/" + Names[i]);
            }
        }
        p.SetInteger("NC_Color", 0); Tick(graph);
        report.AppendLine("All 10 color palettes compared against the purchased original prefabs, with only the three explicit repaired bag-material copies allowed. Material assets were read without invoking the repair writer.");
    }
    static void CheckBreastSync(GameObject root, AnimatorControllerPlayable p, PlayableGraph graph, Action<bool, string> check)
    {
        var body = Renderer(root, "Selestia_body");
        foreach (float size in new[] { 0f, 0.5f, 1f })
        {
            p.SetFloat("Breast size", size); Tick(graph);
            float expected = body.GetBlendShapeWeight(body.sharedMesh.GetBlendShapeIndex("Breast_big"));
            foreach (var name in new[] { "UV2_Bra", "UV3_Outer", "UV3_Top" })
            {
                var renderer = Renderer(root, name);
                int index = renderer.sharedMesh.GetBlendShapeIndex("Breast_big");
                check(index >= 0 && Mathf.Abs(renderer.GetBlendShapeWeight(index) - expected) < 0.1f, "NC Breast_big sync " + name + " at slider " + size);
            }
        }
    }
    sealed class BoneSnapshot
    {
        public string[] Paths;
        public int BindPoses;
        public HashSet<int> Used;
    }
    static HashSet<int> UsedBones(Mesh mesh)
    {
        var result = new HashSet<int>();
        if (mesh == null) return result;
        var weights = mesh.GetAllBoneWeights();
        for (int i = 0; i < weights.Length; i++) if (weights[i].weight > 0) result.Add(weights[i].boneIndex);
        return result;
    }
    static Dictionary<string, BoneSnapshot> CaptureBones(GameObject root)
    {
        return root.GetComponentsInChildren<SkinnedMeshRenderer>(true).ToDictionary(r => r.name, r => new BoneSnapshot {
            Paths = r.bones.Select(b => b == null ? "<null>" : AnimationUtility.CalculateTransformPath(b, root.transform)).ToArray(),
            BindPoses = r.sharedMesh == null ? 0 : r.sharedMesh.bindposes.Length, Used = UsedBones(r.sharedMesh)
        });
    }
    static void AuditBones(SkinnedMeshRenderer renderer, Transform root, Dictionary<string, BoneSnapshot> source, StringBuilder report, Action<bool, string> check)
    {
        if (renderer.sharedMesh == null) return;
        var used = UsedBones(renderer.sharedMesh);
        var bones = renderer.bones;
        int poses = renderer.sharedMesh.bindposes.Length;
        source.TryGetValue(renderer.name, out var original);
        int invalidUsed = used.Count(i => i < 0 || i >= bones.Length || i >= poses || bones[i] == null || !(bones[i] == root || bones[i].IsChildOf(root)));
        int unexplained = 0;
        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i] != null && (bones[i] == root || bones[i].IsChildOf(root))) continue;
            string old = original != null && i < original.Paths.Length ? original.Paths[i] : "<no source slot>";
            bool expectedUnused = bones[i] == null && !used.Contains(i) && original != null && !original.Used.Contains(i)
                && (old == "<null>" || (i >= poses && i >= original.BindPoses));
            report.AppendLine("BONE_AUDIT " + renderer.name + " index=" + i + "; used=" + used.Contains(i) + "; source=" + old + "; provenUnused=" + expectedUnused);
            if (!expectedUnused) unexplained++;
        }
        check(invalidUsed == 0, "All positively weighted bone slots resolve: " + renderer.name);
        check(unexplained == 0, "No unexplained invalid bone slots: " + renderer.name);
        check(renderer.rootBone != null && (renderer.rootBone == root || renderer.rootBone.IsChildOf(root)), "Root bone resolves: " + renderer.name);
    }
    static long TriangleCount(Mesh mesh)
    {
        if (mesh == null) return 0;
        long count = 0;
        for (int i = 0; i < mesh.subMeshCount; i++) if (mesh.GetTopology(i) == MeshTopology.Triangles) count += mesh.GetIndexCount(i) / 3;
        return count;
    }
    static long BodyGeometry(SkinnedMeshRenderer body, StringBuilder report, string label)
    {
        var mesh = new Mesh { indexFormat = body.sharedMesh.indexFormat };
        try
        {
            int hidden = AvatarPreviewCapture.BakeVisibleMesh(body, mesh);
            long visible = TriangleCount(mesh);
            if (mesh.vertices.Any(vertex => !Finite(vertex)))
                throw new InvalidDataException("Non-finite vertex in visible body geometry: " + label);
            int nanBones = body.bones.Count(b => b != null && !Finite(b.localScale));
            report.AppendLine("BODY_GEOMETRY " + label + ": finiteTriangles=" + visible + "/" + TriangleCount(body.sharedMesh) +
                "; maskedVertices=" + hidden + "; nonFiniteBoneScales=" + nanBones);
            return visible;
        }
        finally { Object.DestroyImmediate(mesh); }
    }
    static void RenderPreview(GameObject root, string path, Vector3 direction)
    {
        var skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
        var objects = new List<GameObject>(); var meshes = new List<Mesh>(); var renderers = new List<MeshRenderer>();
        GameObject cameraObject = null; RenderTexture target = null; Texture2D image = null;
        var previous = RenderTexture.active;
        try
        {
            foreach (var skin in skins)
            {
                var mesh = new Mesh { name = "Preview_" + skin.name, indexFormat = skin.sharedMesh.indexFormat }; meshes.Add(mesh);
                AvatarPreviewCapture.BakeVisibleMesh(skin, mesh);
                var obj = new GameObject("Preview_" + skin.name); objects.Add(obj);
                obj.layer = skin.gameObject.layer;
                obj.transform.SetParent(skin.transform, false);
                obj.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = obj.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = skin.sharedMaterials; renderer.shadowCastingMode = skin.shadowCastingMode;
                renderer.receiveShadows = skin.receiveShadows; renderer.lightProbeUsage = skin.lightProbeUsage;
                renderer.reflectionProbeUsage = skin.reflectionProbeUsage; renderer.probeAnchor = skin.probeAnchor;
                var block = new MaterialPropertyBlock(); skin.GetPropertyBlock(block); renderer.SetPropertyBlock(block);
                renderers.Add(renderer); skin.enabled = false;
            }
            if (renderers.Count == 0) throw new InvalidOperationException("No visible preview meshes.");
            var bounds = renderers[0].bounds; foreach (var renderer in renderers.Skip(1)) bounds.Encapsulate(renderer.bounds);
            cameraObject = new GameObject("Nocturne Preview Camera"); var camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(0.22f, 0.24f, 0.29f);
            camera.orthographic = true; camera.orthographicSize = Mathf.Max(bounds.size.y * 0.56f, Mathf.Max(bounds.size.x, bounds.size.z) * 0.56f);
            camera.nearClipPlane = 0.01f; camera.farClipPlane = 30;
            camera.transform.position = bounds.center + direction.normalized * 8; camera.transform.LookAt(bounds.center);
            target = new RenderTexture(1200, 1400, 24, RenderTextureFormat.ARGB32); target.Create(); camera.targetTexture = target;
            camera.Render(); RenderTexture.active = target;
            image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); image.Apply(); File.WriteAllBytes(path, image.EncodeToPNG());
        }
        finally
        {
            RenderTexture.active = previous;
            if (cameraObject != null) Object.DestroyImmediate(cameraObject);
            if (image != null) Object.DestroyImmediate(image);
            if (target != null) { target.Release(); Object.DestroyImmediate(target); }
            foreach (var obj in objects) if (obj != null) Object.DestroyImmediate(obj);
            foreach (var mesh in meshes) if (mesh != null) Object.DestroyImmediate(mesh);
            foreach (var skin in skins) if (skin != null) skin.enabled = true;
        }
    }
}
