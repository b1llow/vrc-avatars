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
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

/// <summary>Editor smoke test on a disposable, NDMF-processed clone. Never uploads or edits the source avatar.</summary>
public static class SelestiaWardrobeValidation
{
    private static readonly string[] OldClothes = {
        "Selestia_costume_main", "Selestia_costume_glove", "Selestia_costume_stocking",
        "Selestia_costume_shoes", "Selestia_underwear_bra", "Selestia_underwear_panty"
    };
    private static readonly string[] NewClothes = {
        "SuccubusSisterHat", "SuccubusSisterInnerStrip", "SuccubusSisterBikini", "SuccubusTail",
        "SuccubusSisterUp", "SuccubusSisterDressMain", "SuccubusSisterDressAcc", "SuccubusSisterShoes",
        "SuccubusHorn", "SuccubusSisterGlove", "SuccubusWing"
    };
    private static readonly string[] OldSwitches = { "Glove", "Stocking", "Shoes", "Hair acc", "Top" };
    private static readonly string[] FitShapes = { "Shrink_Elbow", "Shrink_Knee", "Stocking", "Foot_hill", "Shrink_Foot", "Shrink_Toe" };
    private static readonly Dictionary<string, string> PartRenderers = new Dictionary<string, string> {
        { "SS_P_Hat", "SuccubusSisterHat" }, { "SS_P_Horn", "SuccubusHorn" },
        { "SS_P_Up", "SuccubusSisterUp" }, { "SS_P_Bikini", "SuccubusSisterBikini" },
        { "SS_P_InnerStrip", "SuccubusSisterInnerStrip" }, { "SS_P_DressMain", "SuccubusSisterDressMain" },
        { "SS_P_DressAcc", "SuccubusSisterDressAcc" }, { "SS_P_Glove", "SuccubusSisterGlove" },
        { "SS_P_Shoes", "SuccubusSisterShoes" }, { "SS_P_Wing", "SuccubusWing" }, { "SS_P_Tail", "SuccubusTail" }
    };

    [MenuItem("Selestia/Validate Wardrobe")]
    public static void Validate()
    {
        var report = new StringBuilder();
        int failures = 0;
        GameObject clone = null;
        PlayableGraph graph = default;
        SelestiaPreviewSource preview = null;
        Action<bool, string> check = (ok, message) => {
            report.AppendLine((ok ? "PASS " : "FAIL ") + message);
            if (!ok) failures++;
        };
        report.AppendLine("Selestia wardrobe validation " + DateTime.UtcNow.ToString("u"));
        report.AppendLine("Scope: NDMF build preprocessing and manual AnimatorControllerPlayable smoke tests in Unity Editor; not an in-game VRChat test.");
        try
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run this validator in edit mode.");
            preview = new SelestiaPreviewSource();
            var source = preview.Descriptor;
            var originalFit = ReadFit(source.gameObject);
            var sourceBones = CaptureBones(source.gameObject);
            var clothingPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/YaokiSubWork/SuccubusSister/Selestia/SuccubusSister Selestia.prefab");
            var prefabBones = clothingPrefab != null ? CaptureBones(clothingPrefab) : new Dictionary<string, BoneSnapshot>();
            check(source.transform.Find("SuccubusSister") != null, "Source contains SuccubusSister outfit root");
            clone = Object.Instantiate(source.gameObject);
            clone.name = "Selestia_WardrobeValidation_Temporary";
            clone.transform.position = new Vector3(100, 0, 0);
            // Null temporary output keeps the validation's generated build assets in memory.
            AvatarPreviewBuild.RequireCompiled(clone);
            report.AppendLine("NDMF preprocessing completed.");
            var avatar = clone.GetComponent<VRCAvatarDescriptor>();
            var transforms = clone.GetComponentsInChildren<Transform>(true);
            var restTransforms = transforms.ToDictionary(t => t, t => new LocalPose {
                Position = t.localPosition, Rotation = t.localRotation, Scale = t.localScale
            });
            check(transforms.Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject)) == 0,
                "No missing scripts after NDMF preprocessing");
            var renderers = clone.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            long triangles = 0;
            foreach (var renderer in renderers)
            {
                check(renderer.sharedMesh != null, "Mesh present: " + renderer.name);
                check(renderer.sharedMaterials.All(m => m != null && m.shader != null && m.shader.name != "Hidden/InternalErrorShader"),
                    "Materials and shaders present: " + renderer.name);
                CheckBones(renderer, clone.transform, sourceBones, prefabBones, report, check);
                check(renderer.rootBone != null && renderer.rootBone.IsChildOf(clone.transform), "Root bone resolves: " + renderer.name);
                if (renderer.sharedMesh == null) continue;
                for (int s = 0; s < renderer.sharedMesh.subMeshCount; s++)
                    if (renderer.sharedMesh.GetTopology(s) == MeshTopology.Triangles)
                        triangles += renderer.sharedMesh.GetIndexCount(s) / 3;
            }
            report.AppendLine("Skinned renderers=" + renderers.Length + "; total included triangles=" + triangles);
            var components = clone.GetComponentsInChildren<Component>(true).Where(c => c != null).ToArray();
            report.AppendLine("PhysBones=" + components.Count(c => c.GetType().Name == "VRCPhysBone")
                              + "; PhysBoneColliders=" + components.Count(c => c.GetType().Name == "VRCPhysBoneCollider"));
            check(avatar.expressionParameters != null, "Expression parameters present");
            if (avatar.expressionParameters != null)
            {
                int cost = avatar.expressionParameters.CalcTotalCost();
                check(cost <= VRCExpressionParameters.MAX_PARAMETER_COST, "Synced parameter cost=" + cost + "/" + VRCExpressionParameters.MAX_PARAMETER_COST);
                var outfit = avatar.expressionParameters.FindParameter("SS_Outfit");
                check(outfit != null && outfit.valueType == VRCExpressionParameters.ValueType.Int, "SS_Outfit is an expression integer");
                foreach (var name in PartRenderers.Keys)
                {
                    var part = avatar.expressionParameters.FindParameter(name);
                    check(part != null && part.valueType == VRCExpressionParameters.ValueType.Bool
                        && part.defaultValue > 0.5f && part.saved && part.networkSynced,
                        "Part parameter is default-ON, saved and synced Bool: " + name);
                }
                var wearAll = avatar.expressionParameters.FindParameter("SS_WearAll");
                check(wearAll != null && wearAll.valueType == VRCExpressionParameters.ValueType.Bool
                    && wearAll.defaultValue < 0.5f && !wearAll.saved && !wearAll.networkSynced,
                    "SS_WearAll is default-OFF, unsaved, local Bool");
            }
            var paths = new HashSet<string>();
            VisitMenu(avatar.expressionsMenu, "", new HashSet<VRCExpressionsMenu>(), paths, check);
            check(paths.Contains("衣服/SuccubusSister/全套"), "Menu path 衣服/SuccubusSister/全套 exists");
            CheckPartMenus(avatar.expressionsMenu, check);
            report.AppendLine("Menu entries:\n" + string.Join("\n", paths.OrderBy(p => p)));

            var fx = avatar.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
            if (fx == null) throw new InvalidOperationException("Avatar has no custom FX controller.");
            var fullSetDriver = CheckFullSetDriver(fx as AnimatorController, check);
            var animator = clone.GetComponent<Animator>();
            if (animator == null) animator = clone.AddComponent<Animator>();
            animator.runtimeAnimatorController = null;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            graph = PlayableGraph.Create("Selestia Wardrobe Validation");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var playable = AnimatorControllerPlayable.Create(graph, fx);
            var output = AnimationPlayableOutput.Create(graph, "FX validation", animator);
            output.SetSourcePlayable(playable);
            graph.Play();
            AnimatorBuildUtility.ApplyDefaults(playable, avatar.expressionParameters);
            foreach (var key in OldSwitches) playable.SetBool(key, true);
            playable.SetInteger("SELESTIA_costume", 0);
            playable.SetFloat("Breast size", 0.5f);
            playable.SetInteger("SS_Outfit", 0);
            Tick(graph);
            CheckOriginal(clone, check, "Initial original outfit");
            CheckFit(clone, originalFit, check, "Initial original body fit");

            playable.SetInteger("SS_Outfit", 1);
            Tick(graph);
            CheckNew(clone, check, "SuccubusSister selected");
            var newFit = ReadFit(clone);
            report.AppendLine("SuccubusSister body fit: " + string.Join(", ", newFit.Select(p => p.Key + "=" + p.Value)));
            CheckFit(clone, new Dictionary<string, float> {
                { "Shrink_Elbow", 0 }, { "Shrink_Knee", 0 }, { "Stocking", 100 },
                { "Foot_hill", 100 }, { "Shrink_Foot", 100 }, { "Shrink_Toe", 100 }
            }, check, "Boots ON use the confirmed body fit and foot mask");
            foreach (var part in PartRenderers)
            {
                playable.SetBool(part.Key, false);
                Tick(graph);
                CheckNewExcept(clone, part.Value, check, "Individual OFF " + part.Key);
                var expectedFit = new Dictionary<string, float>(newFit);
                if (part.Key == "SS_P_Shoes")
                    foreach (var shape in new[] { "Stocking", "Foot_hill", "Shrink_Foot", "Shrink_Toe" }) expectedFit[shape] = 0;
                CheckFit(clone, expectedFit, check, "Individual OFF body fit " + part.Key);
                playable.SetBool(part.Key, true);
                Tick(graph);
                CheckNew(clone, check, "Individual ON " + part.Key);
                CheckFit(clone, newFit, check, "Individual ON restores body fit " + part.Key);
            }
            // Outfit selection must not erase the user's remembered individual selections.
            playable.SetBool("SS_P_Tail", false);
            playable.SetInteger("SS_Outfit", 0);
            Tick(graph);
            CheckOriginal(clone, check, "Original selection with one new part disabled");
            playable.SetInteger("SS_Outfit", 1);
            Tick(graph);
            CheckNewExcept(clone, PartRenderers["SS_P_Tail"], check, "New part selection retained across original outfit");
            playable.SetBool("SS_P_Tail", true);
            Tick(graph);

            if (fullSetDriver != null)
            {
                foreach (var name in PartRenderers.Keys) playable.SetBool(name, false);
                playable.SetInteger("SS_Outfit", 0);
                playable.SetBool("SS_WearAll", true);
                Tick(graph);
                check(playable.GetCurrentAnimatorStateInfo(fullSetDriver.LayerIndex).shortNameHash == Animator.StringToHash(fullSetDriver.ApplyState.name),
                    "SS_WearAll=true reaches the standard driver Apply state");
                // SDK driver callbacks are provided by VRChat. Editor Playables do not reproduce
                // that environment, so explicitly simulate only the already-inspected Set actions.
                SimulateFullSetDriver(fullSetDriver, playable);
                Tick(graph);
                CheckNew(clone, check, "Simulated standard full-set driver assignments");
                CheckFit(clone, newFit, check, "Simulated full-set action restores shoe/body fit");
                foreach (var name in PartRenderers.Keys) check(playable.GetBool(name), "Simulated full-set action sets " + name);
                playable.SetBool("SS_WearAll", false);
                Tick(graph);
                check(fullSetDriver.IdleState != null
                    && playable.GetCurrentAnimatorStateInfo(fullSetDriver.LayerIndex).shortNameHash == Animator.StringToHash(fullSetDriver.IdleState.name),
                    "SS_WearAll=false releases Apply state back to Idle");
                report.AppendLine("LIMITATION Full-set ParameterDriver data and state transitions verified; its Set effects were explicitly simulated. Actual VRChat SDK driver callback execution is not claimed by this editor test.");
            }
            foreach (var key in OldSwitches) playable.SetBool(key, false);
            playable.SetInteger("SELESTIA_costume", 1);
            Tick(graph);
            CheckNew(clone, check, "Old clothing toggles changed while SuccubusSister is selected");
            CheckFit(clone, newFit, check, "Old clothing switches do not change new outfit body fit");

            var body = FindRenderer(clone, "Selestia_body");
            if (body == null) throw new InvalidOperationException("Body renderer is missing.");
            foreach (float size in new[] { 0f, 0.5f, 1f })
            {
                playable.SetFloat("Breast size", size);
                Tick(graph);
                foreach (var shape in new[] { "Breast_big", "Breast_small" })
                {
                    int sourceIndex = body.sharedMesh.GetBlendShapeIndex(shape);
                    if (sourceIndex < 0) throw new InvalidOperationException("Body blendshape is missing: " + shape);
                    float sourceWeight = body.GetBlendShapeWeight(sourceIndex);
                    float expected = shape == "Breast_big" ? Mathf.Max(0, size * 2 - 1) * 100 : Mathf.Max(0, 1 - size * 2) * 100;
                    check(Mathf.Abs(sourceWeight - expected) < 0.1f, "Breast slider " + size + " drives body " + shape + "=" + sourceWeight);
                    foreach (var name in new[] { "SuccubusSisterUp", "SuccubusSisterBikini", "SuccubusSisterInnerStrip" })
                    {
                        var target = FindRenderer(clone, name);
                        if (target == null) continue;
                        int targetIndex = target.sharedMesh.GetBlendShapeIndex(shape);
                        if (targetIndex < 0) continue;
                        float weight = target.GetBlendShapeWeight(targetIndex);
                        check(Mathf.Abs(weight - sourceWeight) < 0.1f, "Breast slider " + size + " syncs " + name + "/" + shape + "=" + weight);
                    }
                }
            }
            playable.SetFloat("Breast size", 0.5f);
            Tick(graph);
            RenderPreview(clone, "Wardrobe-preview-front.png", new Vector3(0, 0, 1));
            RenderPreview(clone, "Wardrobe-preview-back.png", new Vector3(0, 0, -1));
            RenderPreview(clone, "Wardrobe-preview-side.png", new Vector3(1, 0, 0));
            report.AppendLine("Wrote front, back and side previews at Breast size=0.5; pose comes from the evaluated FX controller, not a forced T-pose.");
            playable.SetInteger("SS_Outfit", 0);
            Tick(graph);
            foreach (var name in new[] { "Selestia_costume_main", "Selestia_costume_glove", "Selestia_costume_stocking", "Selestia_costume_shoes" })
                check(!Visible(clone, name), "Returning to original respects previous OFF/underwear state: " + name);
            check(Visible(clone, "Selestia_underwear_bra"), "Returning to original restores underwear selection");
            check(Visible(clone, "Selestia_underwear_panty"), "Returning to original restores original underwear bottom");
            CheckFit(clone, FitShapes.ToDictionary(s => s, s => 0f), check, "Original OFF switches restore uncompressed body fit");
            foreach (var name in NewClothes) check(!Visible(clone, name), "Returning to original hides new piece: " + name);
            foreach (var key in OldSwitches) playable.SetBool(key, true);
            playable.SetInteger("SELESTIA_costume", 0);
            Tick(graph);
            CheckOriginal(clone, check, "Original toggles switched back ON");
            CheckFit(clone, originalFit, check, "Original ON switches restore original body fit");
            RenderPreview(clone, "Wardrobe-preview-original.png", new Vector3(0, 0, 1));

            // Run the new outfit state first, then release the graph and restore only transforms.
            // This leaves visibility and blendshapes selected by the tested controller intact,
            // without changing the defaults captured during graph initialization.
            playable.SetInteger("SS_Outfit", 1);
            playable.SetFloat("Breast size", 0.5f);
            Tick(graph);
            graph.Destroy();
            animator.enabled = false;
            foreach (var pair in restTransforms)
            {
                if (pair.Key == null) continue;
                pair.Key.localPosition = pair.Value.Position;
                pair.Key.localRotation = pair.Value.Rotation;
                pair.Key.localScale = pair.Value.Scale;
            }
            RenderPreview(clone, "Wardrobe-preview-rest-front.png", new Vector3(0, 0, 1));
            RenderPreview(clone, "Wardrobe-preview-rest-side.png", new Vector3(1, 0, 0));
            report.AppendLine("Wrote rest-front/rest-side previews using post-NDMF pre-graph local transforms; outfit visibility and blendshapes retained from SS_Outfit=1.");
        }
        catch (Exception ex)
        {
            failures++;
            report.AppendLine("EXCEPTION " + ex);
            Debug.LogException(ex);
        }
        finally
        {
            if (graph.IsValid()) graph.Destroy();
            if (clone != null) Object.DestroyImmediate(clone);
            preview?.Dispose();
            report.AppendLine("Failures=" + failures);
            report.AppendLine(failures == 0 ? "WARDROBE_VALIDATION_PASS" : "WARDROBE_VALIDATION_FAIL");
            File.WriteAllText("Selestia-wardrobe-validation.txt", report.ToString(), Encoding.UTF8);
            if (failures == 0) Debug.Log("WARDROBE_VALIDATION_PASS: Selestia-wardrobe-validation.txt");
            else Debug.LogError("WARDROBE_VALIDATION_FAIL (" + failures + "): Selestia-wardrobe-validation.txt");
        }
    }

    private static void Tick(PlayableGraph graph)
    {
        // Several evaluation frames cover zero-duration and ordinary transitions, plus MA's delayed reactions.
        for (int i = 0; i < 90; i++) graph.Evaluate(1f / 60f);
    }

    private static SkinnedMeshRenderer FindRenderer(GameObject root, string name)
    {
        return root.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(r => r.name == name);
    }

    private sealed class BoneSnapshot
    {
        public string[] Paths;
        public int BindPoseCount;
        public Dictionary<int, int> PositiveInfluences;
    }

    private struct LocalPose
    {
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Scale;
    }

    private static Dictionary<int, int> ReadPositiveInfluences(Mesh mesh)
    {
        var counts = new Dictionary<int, int>();
        if (mesh == null) return counts;
        // Inspect the full variable-count skinning data, not only legacy four-weight BoneWeight entries.
        var weights = mesh.GetAllBoneWeights();
        for (int i = 0; i < weights.Length; i++)
        {
            var weight = weights[i];
            if (weight.weight <= 0) continue;
            counts.TryGetValue(weight.boneIndex, out int count);
            counts[weight.boneIndex] = count + 1;
        }
        return counts;
    }

    private static Dictionary<string, BoneSnapshot> CaptureBones(GameObject root)
    {
        return root.GetComponentsInChildren<SkinnedMeshRenderer>(true).ToDictionary(r => r.name, r => new BoneSnapshot {
            Paths = r.bones.Select(b => b == null ? "<null>" : AnimationUtility.CalculateTransformPath(b, root.transform)).ToArray(),
            BindPoseCount = r.sharedMesh == null ? 0 : r.sharedMesh.bindposes.Length,
            PositiveInfluences = ReadPositiveInfluences(r.sharedMesh)
        });
    }

    private static void CheckBones(SkinnedMeshRenderer renderer, Transform root,
        Dictionary<string, BoneSnapshot> source, Dictionary<string, BoneSnapshot> prefab,
        StringBuilder report, Action<bool, string> check)
    {
        if (renderer.sharedMesh == null) { check(false, "Cannot inspect bone weights without mesh: " + renderer.name); return; }
        var bones = renderer.bones;
        var weights = ReadPositiveInfluences(renderer.sharedMesh);
        int bindPoseCount = renderer.sharedMesh.bindposes.Length;
        source.TryGetValue(renderer.name, out var before);
        prefab.TryGetValue(renderer.name, out var originalPrefab);
        int invalidUsed = 0;
        int invalidUnexplained = 0;
        int knownUnusedNull = 0;
        foreach (var index in weights.Keys)
        {
            if (index >= 0 && index < bones.Length && index < bindPoseCount) continue;
            invalidUsed++;
            report.AppendLine("BONE_AUDIT " + renderer.name + " weighted index=" + index + " outside bone/bind-pose array; influences=" + weights[index]);
        }
        for (int index = 0; index < bones.Length; index++)
        {
            var bone = bones[index];
            if (bone != null && (bone == root || bone.IsChildOf(root))) continue;
            weights.TryGetValue(index, out int influenceCount);
            string sourcePath = before != null && index < before.Paths.Length ? before.Paths[index] : "<no source slot>";
            string prefabPath = originalPrefab != null && index < originalPrefab.Paths.Length ? originalPrefab.Paths[index] : "<no prefab slot>";
            int sourceInfluences = before != null && before.PositiveInfluences.TryGetValue(index, out int n) ? n : 0;
            int prefabInfluences = originalPrefab != null && originalPrefab.PositiveInfluences.TryGetValue(index, out int p) ? p : 0;
            string actualPath = bone == null ? "<null>" : AnimationUtility.CalculateTransformPath(bone, null);
            report.AppendLine("BONE_AUDIT " + renderer.name + " index=" + index + " actual=" + actualPath
                + "; positiveInfluences=" + influenceCount + "; bindPoseExists=" + (index < bindPoseCount)
                + "; source=" + sourcePath + "; sourceInfluences=" + sourceInfluences
                + "; prefab=" + prefabPath + "; prefabInfluences=" + prefabInfluences);
            if (influenceCount > 0) { invalidUsed++; continue; }
            // MA retargets only min(bones.Length, bindposes.Length), then destroys merged bones.
            // A source bone slot beyond the bind-pose palette is not retargeted. Such a slot can
            // become null when its duplicate transform is removed, but must have zero influences
            // before and after preprocessing. Source-null unused slots are preserved package data.
            bool provenUnusedNull = bone == null && before != null && sourceInfluences == 0 &&
                (sourcePath == "<null>" || (index >= bindPoseCount && index >= before.BindPoseCount));
            if (provenUnusedNull) knownUnusedNull++;
            else invalidUnexplained++;
        }
        report.AppendLine("BONE_SUMMARY " + renderer.name + ": slots=" + bones.Length + "; bindPoses=" + bindPoseCount
            + "; weightedIndices=" + weights.Count + "; sourceSlots=" + (before == null ? -1 : before.Paths.Length)
            + "; prefabNullSlots=" + (originalPrefab == null ? -1 : originalPrefab.Paths.Count(p => p == "<null>"))
            + "; provenUnusedNull=" + knownUnusedNull + "; invalidUsed=" + invalidUsed + "; unexplainedInvalid=" + invalidUnexplained);
        check(invalidUsed == 0, "All positively weighted bone indices resolve inside avatar and bind-pose palette: " + renderer.name);
        check(invalidUnexplained == 0, "No unexplained invalid bone slots: " + renderer.name);
        if (knownUnusedNull > 0)
            report.AppendLine("INFO " + renderer.name + ": unused null slots individually audited above. Local MA MeshRetargeter.cs RetargetBones uses Math.Min(originalBones.Length, originalBindPoses.Length); RetargetMeshes subsequently destroys merged duplicate transforms.");
    }

    private static Dictionary<string, float> ReadFit(GameObject root)
    {
        var body = FindRenderer(root, "Selestia_body");
        if (body == null || body.sharedMesh == null) throw new InvalidOperationException("Body mesh missing for fit validation.");
        return FitShapes.ToDictionary(shape => shape, shape => {
            int index = body.sharedMesh.GetBlendShapeIndex(shape);
            if (index < 0) throw new InvalidOperationException("Body fit shape missing: " + shape);
            return body.GetBlendShapeWeight(index);
        });
    }

    private static void CheckFit(GameObject root, Dictionary<string, float> expected, Action<bool, string> check, string scenario)
    {
        var actual = ReadFit(root);
        foreach (var pair in expected)
            check(Mathf.Abs(actual[pair.Key] - pair.Value) < 0.1f,
                scenario + ": " + pair.Key + "=" + actual[pair.Key] + " (expected " + pair.Value + ")");
    }

    private static bool Visible(GameObject root, string name)
    {
        var renderer = FindRenderer(root, name);
        if (renderer == null) throw new InvalidOperationException("Expected renderer missing: " + name);
        return renderer.enabled && renderer.gameObject.activeInHierarchy;
    }

    private static void CheckNew(GameObject root, Action<bool, string> check, string scenario)
    {
        foreach (var name in OldClothes) check(!Visible(root, name), scenario + ": hides " + name);
        foreach (var name in NewClothes) check(Visible(root, name), scenario + ": shows " + name);
    }

    private static void CheckNewExcept(GameObject root, string hiddenRenderer, Action<bool, string> check, string scenario)
    {
        foreach (var name in OldClothes) check(!Visible(root, name), scenario + ": original remains hidden " + name);
        foreach (var name in NewClothes)
            check(Visible(root, name) == (name != hiddenRenderer), scenario + ": isolated part state " + name);
    }

    private static void CheckPartMenus(VRCExpressionsMenu root, Action<bool, string> check)
    {
        var clothing = root?.controls.FirstOrDefault(c => c.name == "衣服")?.subMenu;
        var first = clothing?.controls.FirstOrDefault(c => c.name == "SuccubusSister")?.subMenu;
        check(first != null, "SuccubusSister first menu page exists");
        if (first == null) return;
        var next = first.controls.FirstOrDefault(c => c.name == "下一页");
        check(next != null && next.type == VRCExpressionsMenu.Control.ControlType.SubMenu && next.subMenu != null,
            "SuccubusSister next-page link exists");
        var second = next?.subMenu;
        if (second == null) return;
        check(first.controls.Count == 8 && second.controls.Count == 5, "SuccubusSister menu pages contain 8 and 5 entries");
        var expectedFirst = new[] { "SS_WearAll", "SS_P_Hat", "SS_P_Horn", "SS_P_Up", "SS_P_Bikini", "SS_P_InnerStrip", "SS_P_DressMain" };
        var expectedSecond = new[] { "SS_P_DressAcc", "SS_P_Glove", "SS_P_Shoes", "SS_P_Wing", "SS_P_Tail" };
        var firstActions = first.controls.Where(c => c.type != VRCExpressionsMenu.Control.ControlType.SubMenu).ToArray();
        var secondActions = second.controls.Where(c => c.type != VRCExpressionsMenu.Control.ControlType.SubMenu).ToArray();
        check(firstActions.Select(c => c.parameter?.name).SequenceEqual(expectedFirst), "First page has full-set action and the requested six parts in order");
        check(secondActions.Select(c => c.parameter?.name).SequenceEqual(expectedSecond), "Second page has the requested five parts in order");
        var actions = firstActions.Concat(secondActions).ToArray();
        check(actions.Length == 12, "Exactly 12 full-set/individual actions are present");
        foreach (var control in actions)
        {
            check(control.icon != null && control.icon.width > 0 && control.icon.height > 0,
                "Action has an actual icon texture: " + control.name);
            if (control.parameter?.name == "SS_WearAll")
                check(control.name == "全套" && control.type == VRCExpressionsMenu.Control.ControlType.Button && Mathf.Approximately(control.value, 1),
                    "全套 is a button that sets SS_WearAll=true");
            else
                check(control.parameter != null && PartRenderers.ContainsKey(control.parameter.name)
                    && control.type == VRCExpressionsMenu.Control.ControlType.Toggle && Mathf.Approximately(control.value, 1),
                    "Individual action is a Bool toggle: " + control.name);
        }
    }

    private sealed class FullSetDriverInfo
    {
        public VRCAvatarParameterDriver Driver;
        public AnimatorState ApplyState;
        public AnimatorState IdleState;
        public int LayerIndex;
    }

    private static IEnumerable<AnimatorStateMachine> StateMachines(AnimatorStateMachine machine)
    {
        yield return machine;
        foreach (var child in machine.stateMachines)
            foreach (var descendant in StateMachines(child.stateMachine)) yield return descendant;
    }

    private static FullSetDriverInfo CheckFullSetDriver(AnimatorController controller, Action<bool, string> check)
    {
        check(controller != null, "Processed FX is an inspectable AnimatorController");
        if (controller == null) return null;
        foreach (var name in PartRenderers.Keys.Concat(new[] { "SS_WearAll" }))
        {
            var parameter = controller.parameters.FirstOrDefault(p => p.name == name);
            check(parameter != null && parameter.type == AnimatorControllerParameterType.Bool
                && parameter.defaultBool == (name != "SS_WearAll"), "FX Bool and default agree with expression parameter: " + name);
        }
        var matches = new List<FullSetDriverInfo>();
        for (int i = 0; i < controller.layers.Length; i++)
            foreach (var machine in StateMachines(controller.layers[i].stateMachine))
                foreach (var child in machine.states)
                    foreach (var driver in child.state.behaviours.OfType<VRCAvatarParameterDriver>())
                        if (driver.parameters.Any(p => p.name == "SS_Outfit" && Mathf.Approximately(p.value, 1)))
                            matches.Add(new FullSetDriverInfo { Driver = driver, ApplyState = child.state, LayerIndex = i });
        check(matches.Count == 1, "Exactly one standard full-set VRCAvatarParameterDriver found");
        if (matches.Count != 1) return null;
        var result = matches[0];
        var required = new[] { "SS_Outfit" }.Concat(PartRenderers.Keys).ToArray();
        check(result.Driver.localOnly, "Full-set standard driver is local-only");
        check(result.Driver.parameters.Count == required.Length, "Full-set driver has exactly 12 assignments");
        foreach (var name in required)
        {
            var assignments = result.Driver.parameters.Where(p => p.name == name).ToArray();
            check(assignments.Length == 1 && assignments[0].type == VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType.Set
                && Mathf.Approximately(assignments[0].value, 1), "Full-set driver has one Set-to-1 assignment: " + name);
        }
        var machines = StateMachines(controller.layers[result.LayerIndex].stateMachine).ToArray();
        var incoming = machines.SelectMany(m => m.anyStateTransitions.Concat(m.states.SelectMany(s => s.state.transitions)))
            .Where(t => t.destinationState == result.ApplyState).ToArray();
        check(incoming.Any(t => !t.hasExitTime && t.conditions.Any(c => c.parameter == "SS_WearAll" && c.mode == AnimatorConditionMode.If)),
            "Full-set driver state is entered by SS_WearAll=true without exit-time delay");
        var release = result.ApplyState.transitions.FirstOrDefault(t => !t.hasExitTime
            && t.conditions.Any(c => c.parameter == "SS_WearAll" && c.mode == AnimatorConditionMode.IfNot));
        result.IdleState = release?.destinationState;
        check(result.IdleState != null && result.IdleState != result.ApplyState,
            "Full-set driver state exits to another state on SS_WearAll=false");
        return result;
    }

    private static void SimulateFullSetDriver(FullSetDriverInfo info, AnimatorControllerPlayable playable)
    {
        foreach (var assignment in info.Driver.parameters)
        {
            if (assignment.type != VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType.Set) continue;
            if (assignment.name == "SS_Outfit") playable.SetInteger(assignment.name, Mathf.RoundToInt(assignment.value));
            else if (PartRenderers.ContainsKey(assignment.name)) playable.SetBool(assignment.name, assignment.value > 0.5f);
        }
    }

    private static void CheckOriginal(GameObject root, Action<bool, string> check, string scenario)
    {
        foreach (var name in OldClothes)
            check(Visible(root, name) == (name != "Selestia_underwear_bra"), scenario + ": original state " + name);
        foreach (var name in NewClothes) check(!Visible(root, name), scenario + ": hides " + name);
    }

    private static void VisitMenu(VRCExpressionsMenu menu, string prefix, HashSet<VRCExpressionsMenu> ancestors,
        HashSet<string> paths, Action<bool, string> check)
    {
        if (menu == null) { check(false, "Missing menu: " + prefix); return; }
        if (!ancestors.Add(menu)) { check(false, "Recursive menu cycle: " + prefix); return; }
        check(menu.controls.Count <= 8, "Menu entry limit: " + (prefix == "" ? "root" : prefix) + "=" + menu.controls.Count);
        foreach (var control in menu.controls)
        {
            string path = prefix == "" ? control.name : prefix + "/" + control.name;
            paths.Add(path);
            if (control.type == VRCExpressionsMenu.Control.ControlType.SubMenu)
                VisitMenu(control.subMenu, path, ancestors, paths, check);
        }
        ancestors.Remove(menu);
    }

    private static void RenderPreview(GameObject root, string path, Vector3 direction)
    {
        var skinnedRenderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
        if (skinnedRenderers.Length == 0) throw new InvalidOperationException("No visible renderers for preview.");
        var bakedObjects = new List<GameObject>();
        var bakedMeshes = new List<Mesh>();
        var bakedRenderers = new List<MeshRenderer>();
        GameObject cameraObject = null;
        RenderTexture texture = null;
        Texture2D image = null;
        var previous = RenderTexture.active;
        try
        {
            // BakeMesh skins on the CPU using the current bones and blendshapes. A child with
            // identity local transform renders those renderer-local vertices in exactly the
            // source renderer's coordinate system. useScale=false avoids applying its scale
            // once during baking and a second time through the child transform.
            foreach (var skinned in skinnedRenderers)
            {
                var bakedMesh = new Mesh { name = "WardrobePreview_" + skinned.name };
                bakedMeshes.Add(bakedMesh);
                AvatarPreviewCapture.BakeVisibleMesh(skinned, bakedMesh);
                bakedMesh.RecalculateBounds();
                var bakedObject = new GameObject("WardrobePreview_" + skinned.name);
                bakedObjects.Add(bakedObject);
                bakedObject.layer = skinned.gameObject.layer;
                bakedObject.transform.SetParent(skinned.transform, false);
                bakedObject.transform.localPosition = Vector3.zero;
                bakedObject.transform.localRotation = Quaternion.identity;
                bakedObject.transform.localScale = Vector3.one;
                bakedObject.AddComponent<MeshFilter>().sharedMesh = bakedMesh;
                var bakedRenderer = bakedObject.AddComponent<MeshRenderer>();
                bakedRenderer.sharedMaterials = skinned.sharedMaterials;
                bakedRenderer.shadowCastingMode = skinned.shadowCastingMode;
                bakedRenderer.receiveShadows = skinned.receiveShadows;
                bakedRenderer.lightProbeUsage = skinned.lightProbeUsage;
                bakedRenderer.reflectionProbeUsage = skinned.reflectionProbeUsage;
                bakedRenderer.probeAnchor = skinned.probeAnchor;
                var properties = new MaterialPropertyBlock();
                skinned.GetPropertyBlock(properties);
                bakedRenderer.SetPropertyBlock(properties);
                bakedRenderers.Add(bakedRenderer);
                skinned.enabled = false;
            }
            var bounds = bakedRenderers[0].bounds;
            foreach (var renderer in bakedRenderers.Skip(1)) bounds.Encapsulate(renderer.bounds);
            cameraObject = new GameObject("Wardrobe Validation Camera");
            var camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.22f, 0.24f, 0.29f);
            camera.orthographic = true;
            camera.orthographicSize = Mathf.Max(bounds.size.y * 0.56f, Mathf.Max(bounds.size.x, bounds.size.z) * 0.56f);
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 30;
            camera.transform.position = bounds.center + direction.normalized * 8;
            camera.transform.LookAt(bounds.center);
            texture = new RenderTexture(1200, 1400, 24, RenderTextureFormat.ARGB32);
            texture.Create();
            camera.targetTexture = texture;
            camera.Render();
            RenderTexture.active = texture;
            image = new Texture2D(texture.width, texture.height, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
            image.Apply();
            File.WriteAllBytes(path, image.EncodeToPNG());
        }
        finally
        {
            RenderTexture.active = previous;
            if (cameraObject != null) Object.DestroyImmediate(cameraObject);
            if (image != null) Object.DestroyImmediate(image);
            if (texture != null) { texture.Release(); Object.DestroyImmediate(texture); }
            foreach (var bakedObject in bakedObjects) if (bakedObject != null) Object.DestroyImmediate(bakedObject);
            foreach (var bakedMesh in bakedMeshes) if (bakedMesh != null) Object.DestroyImmediate(bakedMesh);
            foreach (var skinned in skinnedRenderers) if (skinned != null) skinned.enabled = true;
        }
    }
}
