using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using nadena.dev.ndmf;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using static AvatarPreviewBuild;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3.Dynamics.PhysBone.Components;
using Object = UnityEngine.Object;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

internal static class SelestiaReleaseChecks
{
    internal static void ValidateAndCover(GameObject avatar, string key, string pngPath, bool saveFaceReceipt)
    {
        var report = new StringBuilder();
        string directory = Path.GetDirectoryName(Path.GetFullPath(pngPath));
        Directory.CreateDirectory(directory);
        var stage = EditorSceneManager.NewPreviewScene();
        var graph = default(PlayableGraph);
        SelestiaGarmentDynamics.SdkDynamicsScope dynamics = null;
        try
        {
            var rendererCopies = new Dictionary<Renderer, Renderer>();
            var context = CompilePreview(avatar, stage, out var clone, rendererCopies);
            if (!context.Successful)
                throw new InvalidDataException("NDMF failed for " + key + ": " + string.Join("\n", context.ErrorReport.Errors
                    .Select(entry => entry.TheError).Where(error => error.Severity >= ErrorSeverity.Error).Select(error => error.ToMessage())));
            IObjectRegistry registry = context.ObjectRegistry;
            var descriptor = clone.GetComponent<VRCAvatarDescriptor>();
            var source = avatar.GetComponent<VRCAvatarDescriptor>();
            Require(source.expressionParameters && source.expressionsMenu, $"Missing source expressions on {key}");
            var controls = ReadMenus(descriptor.expressionsMenu);
            var missing = controls
                .SelectMany(control => (control.subParameters ?? Array.Empty<Control.Parameter>()).Append(control.parameter))
                .Where(p => !string.IsNullOrEmpty(p?.name) && descriptor.expressionParameters.FindParameter(p.name) == null)
                .Select(p => p.name).Distinct().ToArray();
            Require(missing.Length == 0, "Undefined compiled menu parameters: " + string.Join(", ", missing));
            var definition = SelestiaAvatars.For(key);
            var garments = definition.Outfits.Select(fit => fit.Key).ToHashSet();
            if (definition.Wears(SelestiaAccessory.NostalgicRose))
            {
                if (avatar.transform.Find(SelestiaNostalgicRose.MeshRoot))
                    SelestiaNostalgicRose.Validate(avatar, definition.IncludesStock);
                Require(controls.Count(c => c.parameter?.name == SelestiaNostalgicRose.FabricParameter) ==
                        SelestiaNostalgicRose.FabricLabels.Length + 1 &&
                    controls.Count(c => c.parameter?.name == SelestiaNostalgicRose.FlowerParameter) ==
                        SelestiaNostalgicRose.FlowerLabels.Length, "Incomplete compiled Nostalgic Rose palettes on " + key);
            }
            foreach (string garment in garments) ValidateModule(source, descriptor, controls, garment, garments.Count > 1);
            var mipWarnings = context.ErrorReport.Errors.Select(issue => issue.TheError).OfType<SimpleError>()
                .Where(issue => issue.TitleKey == "Errors:MipStreamingMissingOnAsset" ||
                                issue.TitleKey == "Errors:MipStreamingMissingOnTempAsset").ToArray();
            Require(mipWarnings.Length == 0, key + " mip streaming: " + string.Join(", ",
                mipWarnings.SelectMany(issue => issue.References).Select(reference => reference.ToString())));
            report.AppendLine("PASS compiled menu parameter definitions and NDMF mip streaming checks");
            SelestiaVariantBundle.ValidateFace(avatar, key, descriptor, registry, saveFaceReceipt);
            var fx = (AnimatorController)descriptor.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
            var parameters = descriptor.expressionParameters;
            var roots = clone.transform;
            Require(clone.GetComponent<PipelineManager>().blueprintId == avatar.GetComponent<PipelineManager>().blueprintId, "Compiled avatar identity changed");
            var costs = parameters.CalcTotalCost();
            int bones = clone.GetComponentsInChildren<VRCPhysBone>(true).Length;
            int colliders = clone.GetComponentsInChildren<VRCPhysBoneCollider>(true).Length;
            report.AppendLine($"VARIANT {key}  UTC {DateTime.UtcNow:u}  parameterBits={costs}/256 physBones={bones}/256 colliders={colliders}/256");
            Require(costs <= VRCExpressionParameters.MAX_PARAMETER_COST && bones <= 256 && colliders <= 256, "Compiled parameter or physics budget exceeded");
            Require(roots.GetComponentsInChildren<Transform>(true).All(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject) == 0), "Missing script in merged avatar");
            SelestiaFaceAudit.RequireCompiledVariantFaces(clone, report, source);

            foreach (var pair in SelestiaOutfitVariants.VendorFolders)
            {
                Require((roots.Find(pair.Key) != null) == garments.Contains(pair.Key), "Unexpected wardrobe hierarchy: " + pair.Key);
            }
            if (!definition.IncludesStock)
                Require(roots.Cast<Transform>().All(t => !t.name.StartsWith("Selestia_costume_") && !t.name.StartsWith("Selestia_underwear_")), "Original wardrobe meshes remain in a derivative");
            var skins = clone.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            foreach (var skin in skins)
            {
                var mesh = skin.sharedMesh;
                Require(mesh && mesh.vertexCount > 0, "Missing mesh on " + skin.name);
                Require(skin.sharedMaterials.All(m => m && m.shader && m.shader.name != "Hidden/InternalErrorShader"), "Broken material on " + skin.name);
                var transforms = skin.bones;
                if (transforms.Length > 0)
                {
                    var weights = mesh.GetAllBoneWeights();
                    var checkedIndices = new HashSet<int>();
                    for (int i = 0; i < weights.Length; i++)
                    {
                        int index = weights[i].boneIndex;
                        if (weights[i].weight == 0f || !checkedIndices.Add(index)) continue;
                        Require(index < transforms.Length && transforms[index] && transforms[index].IsChildOf(roots), "Unbound weighted bone on " + skin.name + "[" + index + "]");
                    }
                }
            }
            var assets = new HashSet<Object>(skins.Select(s => (Object)s.sharedMesh));
            foreach (var r in clone.GetComponentsInChildren<Renderer>(true)) assets.UnionWith(r.sharedMaterials);
            foreach (var clip in fx.animationClips.Distinct())
                foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    foreach (var frame in AnimationUtility.GetObjectReferenceCurve(clip, binding))
                        if (frame.value) assets.Add(frame.value);
            foreach (var path in assets.Where(a => a).Select(a => AssetDatabase.GetAssetPath(SourceAsset(a, registry)))
                         .Where(s => !string.IsNullOrEmpty(s)).Distinct())
                foreach (var pair in SelestiaOutfitVariants.VendorFolders)
                    if (!garments.Contains(pair.Key)) Require(!path.StartsWith(pair.Value, StringComparison.OrdinalIgnoreCase), "Foreign outfit asset in merged FX or renderer: " + path);
            report.AppendLine($"PASS separate wardrobe assets, meshes and weighted bones ({skins.Length} skinned renderers)");

            Require(controls.Any(c => c.name == "衣服") && controls.Any(c => c.name == "头发") && controls.Any(c => c.name == "动态表情"), "Missing clothing, hair or expression menu");
            bool hasFancy = definition.Hairstyles.Contains(SelestiaHairstyle.Fancy);
            bool hasHush = definition.Hairstyles.Contains(SelestiaHairstyle.Hush);
            var required = new List<string> { SelestiaHairSetup.Lavender };
            if (hasFancy || hasHush) required.Add(SelestiaFancyHair.Color);
            if (definition.Has(AvatarModules.Skins)) required.Add(SelestiaSkins.Parameter);
            if (definition.Has(AvatarModules.Flight))
            {
                required.Add(ModularFlightModule.Mode);
                Require(controls.Any(c => c.name == "Ride Broom"), "Missing broom control");
            }
            foreach (string name in required)
                Require(parameters.FindParameter(name) != null, "Missing expression parameter " + name);
            var restGeometry = garments.Contains("NocturneClassmate") ? SelestiaGarmentDynamics.CaptureGeometry(clone) : null;
            dynamics = new SelestiaGarmentDynamics.SdkDynamicsScope(clone, false, report);
            var animator = clone.GetComponent<Animator>();
            // The authored kimono displays both long sleeve panels with the arms extended.
            // Retain the matching rest skeleton while the FX graph resolves materials, accessories and entrance effects.
            var displayPose = garments.Contains("GeneiWaso") || garments.Contains("Chromium") ? Enumerable.Range(0, (int)HumanBodyBones.LastBone)
                .Select(i => animator.GetBoneTransform((HumanBodyBones)i)).Where(t => t)
                .SelectMany(t => garments.Contains("Chromium") ? t.GetComponentsInParent<Transform>(true) : new[] { t })
                .Where(t => t != roots).Distinct()
                .ToDictionary(t => t, t => (position: t.localPosition, rotation: t.localRotation)) : null;
            void RestoreDisplayPose()
            {
                foreach (var bone in displayPose)
                {
                    bone.Key.localPosition = bone.Value.position;
                    bone.Key.localRotation = bone.Value.rotation;
                }
            }
            animator.runtimeAnimatorController = null;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            graph = PlayableGraph.Create("Selestia " + key + " variant checks");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var controller = AnimatorControllerPlayable.Create(graph, fx);
            AnimationPlayableOutput.Create(graph, "FX", animator).SetSourcePlayable(controller);
            graph.Play();
            var inputs = fx.parameters.ToDictionary(p => p.name);
            void SetInput(string name, float value) => AnimatorBuildUtility.SetInput(controller, inputs[name], value);
            AnimatorBuildUtility.ApplyDefaults(controller, parameters, inputs);
            controller.SetBool("IsLocal", true);
            // Evaluate SDK constraints after the animator just as the running avatar does.
            // Nocturne's skirt uses constrained bones which otherwise stay at the wrong height.
            var startupPoseFrames = 90;
            if (garments.Contains("GeneiWaso"))
            {
                var entrance = fx.animationClips.First(c => c.name == "Login_toOn");
                startupPoseFrames += Mathf.CeilToInt(entrance.length * 60);
            }
            for (int i = 0; i < startupPoseFrames; i++)
            {
                graph.Evaluate(1f / 60f);
                dynamics.Step();
            }
            if (definition.Has(AvatarModules.Skins))
            {
                SelestiaSkins.Check(descriptor, controller, graph);
                report.AppendLine("PASS all four face/body skin choices and original materials restored");
            }
            if (restGeometry != null)
            {
                dynamics.ReportState(report);
                Require(SelestiaGarmentDynamics.ReportStretch(clone, restGeometry, report, "cover") == 0,
                    "Nocturne skirt edges stretched more than 5 cm in the cover pose");
            }
            if (garments.Contains("GeneiWaso"))
            {
                RestoreDisplayPose();
                dynamics.Step();
                report.AppendLine("PASS kimono cover uses the authored sleeve display pose after the login effect");
            }
            var garmentMeshes = new Dictionary<string, string[]>
            {
                { "Original", new[] { "Selestia_costume_main" } },
                { "SuccubusSister", new[] { "SuccubusSisterUp", "SuccubusSisterDressMain" } },
                { "NocturneClassmate", new[] { "UV3_Top", "UV4_Skirt" } },
                { "DropDead", new[] { "Skirt", "Inner", "Bustier", "Lether Riders" } },
                { "ShadowLily", new[] { "Tops", "Skirt" } },
                { "LilithVice", new[] { "E#1_Succubus_Top", "E#1_Succubus_Bottoms" } },
                { "Chromium", new[] { "Chromium_Top", "Chromium_Skirt" } },
                { "GeneiWaso", new[] { "Top Outer", "Lower" } },
                { "VelvetCurse", new[] { "Dress" } },
                { "DanzaiSailor", new[] { "A_Sailor Tops", "A_Sailor Skirt" } }
            };
            var cover = SelestiaFaceTrackingPreview.CaptureOutfitCover(clone);
            Require(cover != null && cover.Length > 1024 && cover[16] == 0 && cover[17] == 0 && cover[18] == 3 && cover[19] == 32 &&
                cover[20] == 0 && cover[21] == 0 && cover[22] == 2 && cover[23] == 88, "Expected 800 by 600 PNG");
            try { CheckFraming(cover); }
            catch
            {
                File.WriteAllBytes(Path.Combine(directory, "cover-rejected.png"), cover);
                throw;
            }
            // Exercise each contributor separately and together. MA should return to the bare pose only
            // when the last part requesting the fit is removed, regardless of outfit order.
            foreach (var group in SelestiaWardrobeModules.BodyFits(avatar).GroupBy(fit => fit.Shape))
            {
                var parts = group.Select(fit => fit.Parameter).Distinct().ToArray();
                var body = roots.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
                int index = body.sharedMesh.GetBlendShapeIndex(group.Key);
                Require(index >= 0, "Missing body fit: " + group.Key);
                void CheckWeight(bool worn)
                {
                    Tick(graph);
                    Require(Mathf.Approximately(body.GetBlendShapeWeight(index), worn ? 100 : 0),
                        "Incorrect body fit for " + group.Key + " with " + string.Join(", ", parts));
                }
                foreach (string part in parts) SetInput(part, 0);
                CheckWeight(false);
                foreach (string part in parts)
                {
                    SetInput(part, 1);
                    CheckWeight(true);
                    SetInput(part, 0);
                    CheckWeight(false);
                }
                if (parts.Length > 1)
                {
                    foreach (string part in parts) SetInput(part, 1);
                    CheckWeight(true);
                    foreach (string part in parts.Reverse())
                    {
                        SetInput(part, 0);
                        CheckWeight(part != parts[0]);
                    }
                }
                foreach (string part in parts) SetInput(part, parameters.FindParameter(part).defaultValue);
                CheckWeight(parts.Any(part => parameters.FindParameter(part).defaultValue > 0.5f));
                report.AppendLine("PASS body fit " + group.Key + " for " + string.Join(", ", parts));
            }
            foreach (string garment in garments)
            {
                var clothing = garment == "Original" ? null : roots.Find(garment);
                var outfit = clothing == null ? skins.Where(r => r.name.StartsWith("Selestia_costume_")).Select(r => (Renderer)r).ToArray() : clothing.GetComponentsInChildren<Renderer>(true);
                Require(outfit.Any(r => r.enabled && r.gameObject.activeInHierarchy), "Default outfit is invisible: " + garment);
                foreach (string expected in garmentMeshes[garment])
                    Require(outfit.Any(r => r.enabled && r.gameObject.activeInHierarchy &&
                        (r.name == expected || r is SkinnedMeshRenderer skin && SourceAsset(skin.sharedMesh, registry)?.name == expected)),
                        "Default clothing piece is missing or hidden: " + expected + " in " + garment);
                report.AppendLine("PASS default worn pieces: " + string.Join(", ", garmentMeshes[garment]));
                var prefix = garment == "NocturneClassmate" ? "NC_P_" : garment == "SuccubusSister" ? "SS_P_" : "SV_" + garment + "_Part";
                var toggles = controls.Where(c => c.type == Control.ControlType.Toggle && !string.IsNullOrEmpty(c.parameter?.name) &&
                    (c.parameter.name.StartsWith(prefix, StringComparison.Ordinal) || garment == "Original" &&
                        c.parameter.name is "SELESTIA_costume" or "Stocking" or "Glove" or "Top" or "Shoes")).ToArray();
                Require(toggles.Length > 0, "No outfit part toggles found");
                var moduleMenu = avatar.transform.Find(garment + "/衣服");
                // Only the garment's own switches follow the worn bit. Rose rules can share the same
                // parameter, target a different module, and have the opposite polarity.
                var partRules = moduleMenu && clothing ? moduleMenu.GetComponentsInChildren<ModularAvatarObjectToggle>(true)
                    .Where(rule => rule.Objects.Any(o => o.Object.Get(rule).transform.IsChildOf(moduleMenu.parent)))
                    .ToDictionary(rule => rule.GetComponent<ModularAvatarMenuItem>().Control.parameter.name) : null;
                void CheckTargets(string parameter, bool worn)
                {
                    if (partRules == null || !partRules.TryGetValue(parameter, out var rule)) return;
                    foreach (var toggle in rule.Objects)
                    {
                        var sourcePart = toggle.Object.Get(rule);
                        var sourceSkin = sourcePart.GetComponent<SkinnedMeshRenderer>();
                        if (!sourceSkin)
                        {
                            Require(sourcePart.name == "Fold Umbrella", "Unrecognized clothing target without a renderer: " + sourcePart.name);
                            var umbrella = skins.Single(skin => skin.name == "Umbrella");
                            int fold = umbrella.sharedMesh.GetBlendShapeIndex("Fold_Umbrella");
                            Require(fold >= 0 && Mathf.Approximately(umbrella.GetBlendShapeWeight(fold), worn ? 100 : 0), "Umbrella did not follow the saved fold toggle");
                            continue;
                        }
                        var part = rendererCopies[sourceSkin];
                        Require(part, "Merged clothing renderer is missing: " + AnimationUtility.CalculateTransformPath(sourceSkin.transform, avatar.transform));
                        Require(part.gameObject.activeSelf == worn, "Part did not follow " + parameter + ": " + sourceSkin.name);
                    }
                }
                int tested = 0;
                foreach (var toggle in toggles)
                {
                    string param = toggle.parameter.name;
                    bool initial = parameters.FindParameter(param).defaultValue > 0.5f;
                    // The original Top is animated on the costume mesh even when the renderer stays visible.
                    var stockTop = garment == "Original" && param == "Top" ? skins.Single(r => r.name == "Selestia_costume_main") : null;
                    int topShape = stockTop ? stockTop.sharedMesh.GetBlendShapeIndex("Costume_top_x") : -1;
                    Require(!stockTop || topShape >= 0, "The animated original top shape is missing");
                    float[] PartState()
                    {
                        var visible = outfit.Select(r => r.enabled && r.gameObject.activeInHierarchy ? 1f : 0f);
                        return (stockTop ? visible.Append(stockTop.GetBlendShapeWeight(topShape)) : visible).ToArray();
                    }
                    var before = PartState();
                    SetInput(param, initial ? 0 : 1);
                    Tick(graph);
                    CheckTargets(param, !initial);
                    bool changes = !before.SequenceEqual(PartState());
                    SetInput(param, initial ? 1 : 0);
                    Tick(graph);
                    CheckTargets(param, initial);
                    if (garment == "Original") Require(changes, "Original clothing control has no effect: " + param);
                    if (!changes) continue; // Other modules can change shapes or accessories reparented by MA.
                    Require(before.SequenceEqual(PartState()), "Part did not restore: " + toggle.name);
                    tested++;
                }
                Require(tested > 0, "No part toggle changed a visible outfit renderer");
                report.AppendLine($"PASS clothing visibility in FX, {tested}/{toggles.Length} toggles changed renderer activity or garment shape");
                if (garment == "Chromium")
                {
                    var outer = toggles.Single(toggle => toggle.name == "外套");
                    CheckChromiumOuter(clothing, graph, worn => SetInput(outer.parameter.name, worn ? 1 : 0), parameters.FindParameter(outer.parameter.name).defaultValue > 0.5f);
                    report.AppendLine("PASS Chromium outerwear switches both skirt simulations, sailor collar and seven colliders");
                    var skirt = toggles.Single(toggle => toggle.name == "裙子");
                    SelestiaChromiumAudit.Verify(descriptor, skirt.parameter.name, SetInput,
                        () => { Tick(graph); RestoreDisplayPose(); dynamics.Step(); }, dynamics, report, directory);
                }
                if (garment == "VelvetCurse")
                {
                    var shoes = toggles.Single(toggle => toggle.name == "鞋子");
                    Require(SelestiaWardrobeModules.BodyFits(avatar).Contains(("Foot_hill", shoes.parameter.name)),
                        "Velvet Curse shoes must control the high-heel pose.");
                }
                string color = garment == "NocturneClassmate" ? "NC_Color" : "SV_" + garment + "_Color";
                if (parameters.FindParameter(color) != null)
                {
                    var palette = controls.Where(c => c.parameter?.name == color).Select(c => Mathf.RoundToInt(c.value)).Distinct().OrderBy(n => n).ToArray();
                    Require(palette.Length >= 2, "Missing palette controls on " + garment);
                    int original = Mathf.RoundToInt(parameters.FindParameter(color).defaultValue);
                    var mats = MaterialSources(outfit, registry);
                    foreach (int choice in palette.Where(i => i != original))
                    {
                        SetInput(color, choice);
                        Tick(graph);
                        Require(!mats.SequenceEqual(MaterialSources(outfit, registry)), "No material change for color " + choice);
                    }
                    SetInput(color, original);
                    Tick(graph);
                    Require(mats.SequenceEqual(MaterialSources(outfit, registry)), "Default palette did not restore");
                    report.AppendLine("PASS clothing palettes in FX: " + palette.Length);
                }
            }
            if (definition.Wears(SelestiaAccessory.NostalgicRose))
                CheckRoseCoverage(roots, key, graph, SetInput, parameters, controls);
            var fancy = roots.Find(SelestiaFancyHair.Root);
            var native = SelestiaHairSetup.GetHairRenderers(clone);
            var hush = roots.Find(SelestiaHushHair.Root);
            Require((hush != null) == hasHush && (fancy != null) == hasFancy, "Unexpected compiled hairstyles on " + key);
            Require((fancy && fancy.gameObject.activeSelf) == (definition.DefaultHair == SelestiaHairstyle.Fancy) &&
                (hush && hush.gameObject.activeSelf) == (definition.DefaultHair == SelestiaHairstyle.Hush) &&
                native.Any(r => r.enabled) == (definition.DefaultHair == SelestiaHairstyle.Stock), "Unexpected initial hairstyle");
            if (definition.Wears(SelestiaAccessory.Headwear)) SelestiaHairAudit.CheckAccessories(source, descriptor, controller, graph);
            else
            {
                Require(SelestiaMainMenus.HeadwearLayout(source, out _) == SelestiaMainMenus.Headwear.Removed &&
                    !roots.Find(SelestiaHairSetup.Headband) && !roots.GetComponentsInChildren<Transform>(true)
                        .Any(t => t.name == SelestiaHairAccessories.HaloObject), "Unexpected headwear on " + key);
                SelestiaMainMenus.Check(descriptor, source: source);
            }
            if (definition.DefaultHair != SelestiaHairstyle.Stock)
            {
                SetInput(SelestiaFancyHair.Color, 0);
                Tick(graph);
            }
            if (hasFancy)
            {
                Require(fancy, "Missing Fancy Hair");
                int hairChoices = controls.Where(c => c.parameter?.name == SelestiaHairSetup.Request && c.value >= 3).Select(c => c.value).Distinct().Count();
                Require(hairChoices == SelestiaFancyHair.Colors, "Missing Fancy Hair colors from menu");
                controller.SetBool(SelestiaHairSetup.Lavender, true);
                Tick(graph);
                var ribbon = roots.Find(SelestiaHairSetup.Headband)?.GetComponent<SkinnedMeshRenderer>();
                var ribbonPreference = parameters.FindParameter(SelestiaHairAccessories.Ribbon);
                Require(ribbonPreference == null || ribbon && ribbon.enabled &&
                    ribbon.gameObject.activeInHierarchy == (ribbonPreference.defaultValue != 0), "Gradient color changed the selected ribbon");
                SetInput(SelestiaFancyHair.Color, 1);
                Tick(graph);
                Require(fancy.gameObject.activeInHierarchy && (!ribbon || !ribbon.enabled) && native.All(r => !r.enabled), "Fancy and stock hair visibility conflict");
                var fancyRenderers = fancy.GetComponentsInChildren<Renderer>(true);
                var fancyMats = MaterialSources(fancyRenderers, registry);
                SetInput(SelestiaFancyHair.Color, hairChoices);
                Tick(graph);
                Require(!fancyMats.SequenceEqual(MaterialSources(fancyRenderers, registry)), "Fancy Hair final palette did not change");
                SetInput(SelestiaFancyHair.Color, 0);
                controller.SetBool(SelestiaHairSetup.Lavender, false);
                Tick(graph);
                Require(!fancy.gameObject.activeSelf && native.Any(r => r.enabled), "Original hairstyle did not return");
                report.AppendLine("PASS stock, gradient and Fancy Hair, 36 menu colors and endpoint palette changes");
            }
            if (definition.Has(AvatarModules.Flight))
            {
                SetInput(ModularFlightModule.Mode, 2);
                Tick(graph);
                var broom = ModularFlightModule.FindRig(roots)?.Find(ModularFlightModule.Broom);
                Require(broom && broom.gameObject.activeInHierarchy, "Broom did not deploy");
                SetInput(ModularFlightModule.Mode, 0);
                Tick(graph);
                Require(!broom.gameObject.activeInHierarchy, "Broom did not stow");
                report.AppendLine("PASS mounted/stowed broom");
            }
            if (hasHush)
            {
                Require(hush, "Missing Layered Hush Cut");
                SelestiaHairAudit.CheckHush(clone, descriptor, graph, controller, registry);
                report.AppendLine("PASS Layered Hush Cut 11 colors, switching, head binding and physics");
            }
            File.WriteAllBytes(pngPath, cover);
            report.AppendLine("PASS 800x600 default-outfit PNG " + Path.GetFileName(pngPath));
            Debug.Log("SELESTIA_VARIANT_CHECKS_PASS " + key);
        }
        catch (Exception ex)
        {
            report.AppendLine("FAIL " + ex);
            throw;
        }
        finally
        {
            if (graph.IsValid()) graph.Destroy();
            dynamics?.Dispose();
            if (stage.IsValid()) EditorSceneManager.ClosePreviewScene(stage);
            File.WriteAllText(Path.Combine(directory, "validation.txt"), report.ToString());
        }
    }

    private static void CheckRoseCoverage(Transform root, string key, PlayableGraph graph, Action<string, float> setInput,
        VRCExpressionParameters parameters, IReadOnlyList<Control> controls)
    {
        var rig = root.Find(SelestiaNostalgicRose.MeshRoot);
        Require(rig, "Missing compiled Nostalgic Rose rig on " + key);
        var parts = rig.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var upper = parts.Single(part => part.name == "bra");
        var lower = parts.Single(part => part.name == "shorts");
        void Check(bool top, bool bottom)
        {
            Tick(graph);
            Require(upper.gameObject.activeInHierarchy == top && lower.gameObject.activeInHierarchy == bottom,
                $"Incorrect Nostalgic Rose coverage on {key}: expected upper={top}, lower={bottom}");
        }

        Check(false, false);
        if (key == "Original")
        {
            setInput("SELESTIA_costume", 1);
            Check(true, true);
            setInput(SelestiaNostalgicRose.FabricParameter, SelestiaNostalgicRose.StockIndex);
            Check(false, false);
            setInput(SelestiaNostalgicRose.FabricParameter, 0);
            setInput("SELESTIA_costume", 0);
            setInput("Top", 0);
            Check(true, false);
            setInput("Top", 1);
            Check(false, false);
        }
        else if (key is "NocturneClassmate" or "GeneiWaso" or "DropDead")
        {
            string KimonoPart(string label) => controls.Single(c => c.name == label &&
                c.parameter?.name?.StartsWith("SV_GeneiWaso_Part", StringComparison.Ordinal) == true).parameter.name;
            var (first, second) = key switch
            {
                "NocturneClassmate" => ("NC_P_Top", "NC_P_Bra"),
                "DropDead" => ("IsBustier", "IsInner"),
                _ => (KimonoPart("Top Inner"), KimonoPart("Top Outer"))
            };
            setInput(first, 0);
            setInput(second, 1);
            Check(false, false);
            setInput(second, 0);
            Check(true, false);
            setInput(first, parameters.FindParameter(first).defaultValue);
            setInput(second, parameters.FindParameter(second).defaultValue);
            Check(false, false);
        }
    }

    private static void ValidateModule(VRCAvatarDescriptor source, VRCAvatarDescriptor built, IReadOnlyList<Control> controls,
        string key, bool grouped)
    {
        var baseFx = source.baseAnimationLayers.Single(slot => slot.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
        if (!SelestiaVariantFaceLayers.IsBaseController(baseFx)) return; // Historical standalone scenes can still be inspected.
        var module = source.transform.Find(key);
        Require(module && PrefabUtility.IsAnyPrefabInstanceRoot(module.gameObject), "Missing independent clothing prefab for " + key);
        var menu = module.Find("衣服");
        Require(menu && menu.GetComponent<ModularAvatarMenuItem>(), "Missing clothing menu: " + key);
        if (grouped)
        {
            var parent = source.transform.Find("衣服");
            var proxy = parent?.Find(key)?.GetComponent<ModularAvatarMenuItem>();
            Require(parent && parent.GetComponent<ModularAvatarMenuInstaller>() &&
                ModularMenuBuilder.IsProxyOf(proxy, menu.gameObject), "Missing clothing menu proxy: " + key);
            var wardrobe = ModularMenuBuilder.PageControls(built.expressionsMenu).Single(c => c.name == "衣服").subMenu;
            Require(wardrobe && ModularMenuBuilder.PageControls(wardrobe).Single(c => c.name == key).subMenu,
                "Missing compiled clothing submenu: " + key);
        }
        else Require(menu.GetComponent<ModularAvatarMenuInstaller>(), "Missing clothing menu installer: " + key);
        var configs = menu.GetComponent<ModularAvatarParameters>().parameters;
        foreach (var config in configs)
        {
            Require(source.expressionParameters.FindParameter(config.nameOrPrefix) == null, "Duplicated descriptor clothing parameter: " + config.nameOrPrefix);
            var actual = built.expressionParameters.FindParameter(config.nameOrPrefix);
            var expected = config.syncType == ParameterSyncType.Bool ? VRCExpressionParameters.ValueType.Bool : VRCExpressionParameters.ValueType.Int;
            Require(actual != null && actual.valueType == expected && actual.saved == config.saved && actual.networkSynced == !config.localOnly &&
                Mathf.Approximately(actual.defaultValue, config.defaultValue), "Changed published parameter contract: " + config.nameOrPrefix);
            Require(controls.Any(c => c.parameter?.name == config.nameOrPrefix), "Unreachable clothing parameter: " + config.nameOrPrefix);
        }
        if (key == "Original")
        {
            var skeleton = source.transform.Find("Armature");
            var merge = module.GetComponentInChildren<ModularAvatarMergeArmature>(true);
            Require(skeleton && merge && merge.mergeTarget.Get(merge) == skeleton.gameObject,
                "Original clothing prefab lost its avatar armature reference");
            var stockFx = (AnimatorController)module.GetComponent<ModularAvatarMergeAnimator>().animator;
            var path = AssetDatabase.GetAssetPath(stockFx);
            var machines = stockFx.layers.Select(layer => layer.stateMachine).ToArray();
            Require(machines.Length == 5 && machines.All(machine => machine && AssetDatabase.GetAssetPath(machine) == path),
                "Original clothing layers must own their editable state machines");
            Require(machines.SelectMany(machine => machine.states).All(child =>
                child.state && AssetDatabase.GetAssetPath(child.state) == path &&
                child.state.transitions.All(transition => transition && AssetDatabase.GetAssetPath(transition) == path)),
                "Original clothing states and transitions must belong to the module controller");
            return;
        }
        foreach (var item in menu.GetComponentsInChildren<ModularAvatarMenuItem>(true))
        {
            var worn = item.transform.Find("Worn shapes");
            var bare = item.transform.Find("Bare shapes");
            if (!worn && !bare) continue;
            var on = worn ? worn.GetComponent<ModularAvatarShapeChanger>() : null;
            Require(on && !on.Inverted && on.Shapes.Count > 0 && on.Shapes.All(s => s.Object.Get(on)),
                "Missing worn shape rule: " + item.name);
            var body = source.transform.Find("Selestia_body").gameObject;
            if (on.Shapes.Any(s => s.Object.Get(on) == body))
                Require(!bare && on.Shapes.All(s => s.Object.Get(on) == body && s.ChangeType == ShapeChangeType.Set && s.Value == 100),
                    "Shared body shapes must be driven only while worn: " + item.name);
            else
                Require(bare && bare.TryGetComponent(out ModularAvatarShapeChanger off) && off.Inverted &&
                    on.Shapes.Select(s => (s.Object.Get(on), s.ShapeName)).SequenceEqual(off.Shapes.Select(s => (s.Object.Get(off), s.ShapeName))),
                    "Unmatched garment shape rules: " + item.name);
        }
        if (key == "NocturneClassmate")
        {
            var body = source.transform.Find("Selestia_body").gameObject;
            foreach (var skin in module.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s => s.sharedMesh.GetBlendShapeIndex("Breast_big") >= 0))
                Require(skin.TryGetComponent(out ModularAvatarBlendshapeSync sync) && sync.Bindings.Any(b =>
                    b.LocalBlendshape == "Breast_big" && b.Blendshape == "Breast_big" && b.ReferenceMesh.Get(sync) == body),
                    "Nocturne garment must follow the avatar's Breast_big shape: " + skin.name);
        }
        foreach (var part in menu.GetComponentsInChildren<ModularAvatarObjectToggle>(true))
            Require(part.Objects.Count > 0 && part.Objects.All(o => o.Object.Get(part)), "Broken reactive part reference: " + part.name);
        var options = menu.GetComponentsInChildren<ModularAvatarMaterialSetter>(true);
        foreach (var palette in configs.Where(p => p.syncType == ParameterSyncType.Int))
        {
            string parameter = palette.nameOrPrefix;
            int count = options.Count(option => option.GetComponent<ModularAvatarMenuItem>()?.Control.parameter?.name == parameter);
            Require(count == controls.Count(c => c.parameter?.name == parameter),
                "Palette menu and Material Setter counts differ: " + parameter);
        }
        foreach (var option in options)
            Require(option.Objects.Count > 0 && option.Objects.All(s => s.Material && s.Object.Get(option)?.GetComponent<Renderer>() is Renderer r &&
                s.MaterialIndex >= 0 && s.MaterialIndex < r.sharedMaterials.Length), "Broken palette material or slot: " + option.name);
        var fx = (AnimatorController)menu.GetComponent<ModularAvatarMergeAnimator>().animator;
        var driver = fx.layers.Single(l => l.name == "Wear full outfit").stateMachine.states.SelectMany(s => s.state.behaviours)
            .OfType<VRCAvatarParameterDriver>().Single();
        Require(driver.localOnly, "The wardrobe reset must run on the owner");
        foreach (var option in configs.Where(p => p.saved))
        {
            var assignment = driver.parameters.SingleOrDefault(p => p.name == option.nameOrPrefix);
            if (key == "NocturneClassmate" && option.nameOrPrefix == "NC_Color")
                Require(assignment == null, "Nocturne full outfit changed the selected color");
            else Require(assignment != null && Mathf.Approximately(assignment.value, option.nameOrPrefix == "NC_P_Bag" ? 0 : option.defaultValue),
                "Wrong full outfit assignment: " + option.nameOrPrefix);
        }
    }

    private static Object[] MaterialSources(IEnumerable<Renderer> renderers, IObjectRegistry registry)
    {
        var materials = renderers.SelectMany(r => r.sharedMaterials).ToArray();
        Require(materials.All(m => m && m.shader && m.shader.name != "Hidden/InternalErrorShader"),
            "The selected palette contains a missing material or shader");
        return materials.Select(m => SourceAsset(m, registry)).ToArray();
    }

    private static void CheckChromiumOuter(Transform clothing, PlayableGraph graph, Action<bool> setWorn, bool initial)
    {
        var withCoat = new HashSet<string> {
            "SkirtWithJacket", "OuterBackForSK", "OuterLForSK", "OuterRForSK", "CollarL1", "CollarL2", "CollarR1", "CollarR2"
        };
        var withoutCoat = new HashSet<string> { "Skirt", "Cr_SailorBack_1_L", "Cr_SailorBack_1_R" };
        var components = clothing.GetComponentsInChildren<Behaviour>(true)
            .Where(component => (component is VRCPhysBone || component is VRCPhysBoneCollider)
                && (withCoat.Contains(component.name) || withoutCoat.Contains(component.name))).ToArray();
        Require(components.Select(component => component.name).Distinct().Count() == withCoat.Count + withoutCoat.Count,
            "Chromium outerwear simulation components are missing");
        foreach (bool worn in new[] { false, true, initial })
        {
            setWorn(worn);
            Tick(graph);
            foreach (var component in components)
                Require(component.enabled == (withCoat.Contains(component.name) == worn),
                    "Chromium outerwear physics did not switch: " + component.name);
        }
    }

    private static void CheckFraming(byte[] png)
    {
        var image = new Texture2D(2, 2, TextureFormat.RGB24, false);
        try
        {
            Require(ImageConversion.LoadImage(image, png), "Could not decode outfit cover");
            var pixels = image.GetPixels32();
            int width = image.width, height = image.height;
            var background = pixels[0];
            bool Foreground(Color32 pixel) => Math.Abs(pixel.r - background.r) + Math.Abs(pixel.g - background.g) +
                Math.Abs(pixel.b - background.b) > 40;
            int touched = 0;
            for (int x = 0; x < width; x++)
            {
                if (Foreground(pixels[width * 3 + x])) touched++;
                if (Foreground(pixels[width * (height - 4) + x])) touched++;
            }
            for (int y = 0; y < height; y++)
            {
                if (Foreground(pixels[width * y + 3])) touched++;
                if (Foreground(pixels[width * y + width - 4])) touched++;
            }
            Require(touched < (width + height) / 100, "Cover cuts off the outfit at the frame edges");
            Require(pixels.Count(Foreground) > width * height / 50, "Cover does not show enough visible outfit geometry");
        }
        finally { Object.DestroyImmediate(image); }
    }

    private static List<Control> ReadMenus(VRCExpressionsMenu root)
    {
        var seen = new HashSet<VRCExpressionsMenu>();
        var controls = new List<Control>();
        void Visit(VRCExpressionsMenu menu)
        {
            if (!menu || !seen.Add(menu)) return;
            Require(menu.controls.Count <= VRCExpressionsMenu.MAX_CONTROLS, "Too many controls in " + menu.name);
            foreach (var item in menu.controls)
            {
                controls.Add(item);
                if (item.type == Control.ControlType.SubMenu)
                {
                    Require(item.subMenu, "Empty submenu " + item.name + " in " + menu.name);
                    Visit(item.subMenu);
                }
            }
        }
        Visit(root);
        return controls;
    }

    private static void Tick(PlayableGraph graph)
    {
        for (int i = 0; i < 12; i++) graph.Evaluate(1f / 60f);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
