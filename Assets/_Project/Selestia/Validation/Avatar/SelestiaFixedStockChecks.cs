using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase.Validation.Performance;
using VRC.SDKBase.Validation.Performance.Stats;
using Object = UnityEngine.Object;

public static class SelestiaFixedStockChecks
{
    [MenuItem("Selestia/Outfit Variants/Verify fixed OriginalPoor clothing")]
    public static void Verify()
    {
        // Animator edits inside NDMF can set every loaded scene dirty through Unity Undo.
        // Capture only scenes that start clean; an authoring callback may legitimately modify one during the build.
        var cleanScenes = new Dictionary<Scene, byte[]>();
        var candidates = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
            .Where(s => s.isLoaded && !s.isDirty && !AuthoringScenes.IsEditorPreview(s)).ToArray();
        foreach (var candidate in candidates)
        {
            if (candidate.isDirty) continue;
            var contents = SceneCopy(candidate);
            if (contents != null && !candidate.isDirty) cleanScenes.Add(candidate, contents);
        }
        try { SelestiaVariantChecks.WithTemporaryScene(_ => VerifyInPreview()); }
        finally { RestoreSceneMarkers(cleanScenes); }
    }

    // Unity 6 exposes these editor operations internally. Never clear the marker if save callbacks
    // modified the scene while its final copy was being serialized.
    private static readonly PropertyInfo DirtyId = typeof(Scene).GetProperty("dirtyID", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo ClearSceneDirtiness = typeof(EditorSceneManager).GetMethod("ClearSceneDirtiness", BindingFlags.Static | BindingFlags.NonPublic);

    private static void RestoreSceneMarkers(Dictionary<Scene, byte[]> cleanScenes)
    {
        foreach (var pair in cleanScenes)
        {
            var scene = pair.Key;
            if (!scene.IsValid() || !scene.isLoaded || !scene.isDirty) continue;
            int beforeCopy = (int)DirtyId.GetValue(scene);
            var contents = SceneCopy(scene);
            if (contents != null && pair.Value.SequenceEqual(contents) && scene.IsValid() && scene.isLoaded &&
                beforeCopy == (int)DirtyId.GetValue(scene))
                ClearSceneDirtiness.Invoke(null, new object[] { scene });
        }
    }

    private static byte[] SceneCopy(Scene scene)
    {
        string path = "Temp/FixedStockScene-" + Guid.NewGuid().ToString("N") + ".unity";
        try
        {
            return EditorSceneManager.SaveScene(scene, path, true) ? File.ReadAllBytes(path) : null;
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".meta");
        }
    }

    private static void VerifyInPreview()
    {
        var scene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.ScenePath("Original"));
        try
        {
            var source = SelestiaOutfitVariants.Avatar(scene);
            CheckReplacedCover(source);
            var baseline = Compile(source, scene);
            var marked = Object.Instantiate(source, new InstantiateParameters { scene = scene });
            var marker = ObjectFactory.CreateGameObject(scene, HideFlags.None, SelestiaFixedStockOutfit.ProfileMarker);
            marker.transform.SetParent(marked.transform, false);
            var fixedAvatar = Compile(marked, scene);
            var before = baseline.GetComponent<VRCAvatarDescriptor>();
            var after = fixedAvatar.GetComponent<VRCAvatarDescriptor>();
            var controls = SelestiaFixedStockOutfit.Controls.ToHashSet();
            // MA gives the local petal effect controls internal names during the build.
            var rose = ModularMenuBuilder.AllControls(before.expressionsMenu).Select(entry => entry.Control)
                .Single(control => control.name == SelestiaNostalgicRose.Menu).subMenu;
            controls.UnionWith(ModularMenuBuilder.AllControls(rose).Select(entry => entry.Control.parameter?.name)
                .Where(name => !string.IsNullOrEmpty(name)));
            if (!before.expressionsMenu.controls.Any(c => c.name == "衣服") || after.expressionsMenu.controls.Any(c => c.name == "衣服") ||
                controls.Any(n => before.expressionParameters.FindParameter(n) == null || after.expressionParameters.FindParameter(n) != null))
                throw new InvalidOperationException("Only the performance profile should replace the stock clothing controls with a fixed outfit.");
            foreach (var parameter in before.expressionParameters.parameters.Where(p => !controls.Contains(p.name)))
            {
                var copy = after.expressionParameters.FindParameter(parameter.name);
                if (copy == null || copy.defaultValue != parameter.defaultValue || copy.valueType != parameter.valueType ||
                    copy.saved != parameter.saved || copy.networkSynced != parameter.networkSynced || copy.bitWidth != parameter.bitWidth)
                    throw new InvalidOperationException("Changed unrelated expression parameter: " + parameter.name);
            }
            if (!MenuEntries(before.expressionsMenu).SequenceEqual(MenuEntries(after.expressionsMenu)))
                throw new InvalidOperationException("Fixed clothing changed an unrelated menu control.");
            var fx = (AnimatorController)after.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
            if (fx.layers.Any(l => controls.Contains(l.name)) || fx.parameters.Any(p => controls.Contains(p.name)))
                throw new InvalidOperationException("Stock clothing FX switches survived the performance build.");
            // The normal build's Rose switch hides stock underwear. Fixed clothing preserves the authored outfit.
            var stock = SelestiaStock.StockGarments(source.transform).ToDictionary(t => t.name, t => t.gameObject.activeSelf);
            var garments = SelestiaStock.StockGarments(fixedAvatar.transform);
            if (stock.Count != 6 || garments.Length != stock.Count || garments.Any(t => !stock.TryGetValue(t.name, out var active) ||
                t.gameObject.activeSelf != active || !t.GetComponent<SkinnedMeshRenderer>().enabled))
                throw new InvalidOperationException("The fixed outfit differs from the prepared Original garment visibility.");
            foreach (var clip in fx.animationClips)
                foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                {
                    if (!stock.TryGetValue(binding.path, out var active) || binding.propertyName != "m_IsActive" && binding.propertyName != "m_Enabled") continue;
                    bool expected = binding.propertyName == "m_Enabled" || active;
                    if (AnimationUtility.GetEditorCurve(clip, binding).keys.Any(key => (key.value >= .5f) != expected))
                        throw new InvalidOperationException("A surviving FX clip can change fixed clothing: " + clip.name + "/" + binding.path);
                }
            int Triangles(GameObject root) => root.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>().sharedMesh.triangles.Length / 3;
            int full = Triangles(baseline), reduced = Triangles(fixedAvatar);
            if (reduced >= full) throw new InvalidOperationException($"No covered body triangles were deleted ({full} -> {reduced}).");
            var stats = new AvatarPerformanceStats(false);
            AvatarPerformance.CalculatePerformanceStats(fixedAvatar.name, fixedAvatar, stats, false);
            var rank = stats.GetPerformanceRatingForCategory(AvatarPerformanceCategory.Overall);
            Debug.Log($"SELESTIA_FIXED_STOCK_WINDOWS total triangles={stats.polyCount}, overall rank={rank}");
            CompareCoverage(scene, baseline, fixedAvatar);
            Debug.Log($"SELESTIA_FIXED_STOCK_PASS body {full} -> {reduced} triangles ({full - reduced} removed), fixed garments and unrelated parameters verified");
        }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }

    private static void CheckReplacedCover(GameObject original)
    {
        var root = original.transform;
        var body = root.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
        var garments = SelestiaStock.StockGarments(root);
        var stocking = garments.Single(t => t.name == "Selestia_costume_stocking").GetComponent<SkinnedMeshRenderer>();
        var shoes = garments.Single(t => t.name == "Selestia_costume_shoes").GetComponent<SkinnedMeshRenderer>();
        if (!SelestiaFixedStockOutfit.CanCut(body, stocking, shoes) || SelestiaFixedStockOutfit.CanCut(null, stocking, shoes) ||
            SelestiaFixedStockOutfit.CanCut(body, null, shoes)) throw new InvalidOperationException("Unexpected fixed footwear coverage guard.");
        var fixture = ObjectFactory.CreateGameObject(original.scene, HideFlags.None, shoes.name, typeof(SkinnedMeshRenderer));
        Material transparent = null;
        try
        {
            var copy = fixture.GetComponent<SkinnedMeshRenderer>();
            transparent = new Material(Shader.Find("Unlit/Transparent"));
            copy.sharedMesh = shoes.sharedMesh;
            copy.sharedMaterials = new Material[] { null };
            if (SelestiaFixedStockOutfit.CanCut(body, stocking, copy)) throw new InvalidOperationException("Cut allowed with a missing shoe material.");
            copy.sharedMaterial = transparent;
            if (SelestiaFixedStockOutfit.CanCut(body, stocking, copy)) throw new InvalidOperationException("Cut allowed with transparent shoes.");
        }
        finally
        {
            Object.DestroyImmediate(fixture);
            Object.DestroyImmediate(transparent);
        }
    }

    private static IEnumerable<string> MenuEntries(VRCExpressionsMenu menu, string parent = "")
    {
        foreach (var control in SelestiaModularMenu.PageControls(menu))
        {
            if (parent.Length == 0 && control.name == "衣服") continue;
            var path = parent + "/" + control.name;
            yield return string.Join("|", path, control.type, control.parameter?.name, control.value,
                string.Join(",", control.subParameters?.Select(p => p?.name) ?? Enumerable.Empty<string>()));
            if (control.subMenu)
                foreach (var child in MenuEntries(control.subMenu, path)) yield return child;
        }
    }

    private static GameObject Compile(GameObject avatar, Scene scene)
    {
        var result = AvatarPreviewBuild.CompilePreview(avatar, scene, out var compiled);
        if (!result.Successful) throw new InvalidOperationException("NDMF reported an error building the fixed outfit fixture.");
        return compiled;
    }

    private static void CompareCoverage(Scene scene, GameObject full, GameObject cut)
    {
        const int size = 384;
        var previous = RenderTexture.active;
        RenderTexture target = null;
        Texture2D image = null;
        Material bodyColor = null;
        Material coverColor = null;
        var meshes = new List<Mesh>();
        Camera camera = null;
        try
        {
            target = new RenderTexture(size, size, 24);
            image = new Texture2D(size, size, TextureFormat.RGB24, false);
            bodyColor = new Material(Shader.Find("Unlit/Color")) { color = Color.magenta };
            coverColor = new Material(bodyColor) { color = Color.blue };
            // Bake the compiled skinning for each pose. Flat body/cover IDs expose even a one-pixel skin hole
            // without mistaking lighting, toon outlines or the material's printed details for missing geometry.
            var drawables = new List<(SkinnedMeshRenderer skin, Mesh mesh, MeshRenderer draw, bool cover)>();
            void CopyGeometry(GameObject root, int layer)
            {
                foreach (string path in new[] { "Selestia_body", "Selestia_costume_shoes", "Selestia_costume_stocking" })
                {
                    var skin = root.transform.Find(path).GetComponent<SkinnedMeshRenderer>();
                    bool cover = path != "Selestia_body";
                    var go = ObjectFactory.CreateGameObject(scene, HideFlags.None, path + " coverage");
                    go.layer = layer;
                    go.transform.SetParent(skin.transform, false);
                    var mesh = new Mesh();
                    meshes.Add(mesh);
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var draw = go.AddComponent<MeshRenderer>();
                    draw.sharedMaterial = cover ? coverColor : bodyColor;
                    drawables.Add((skin, mesh, draw, cover));
                }
            }
            CopyGeometry(full, 28);
            CopyGeometry(cut, 29);
            var view = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Foot coverage", typeof(Camera));
            camera = view.GetComponent<Camera>();
            camera.scene = scene;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.orthographic = true;
            camera.orthographicSize = 0.115f;
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 2;
            camera.allowHDR = false;
            camera.allowMSAA = false;
            camera.targetTexture = target;
            Color32[] Capture(int layer)
            {
                camera.cullingMask = 1 << layer;
                camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                return image.GetPixels32();
            }
            var directions = new[] { Vector3.forward, Vector3.back, Vector3.left, Vector3.right,
                new Vector3(0, 1, .15f), new Vector3(0, -1, .15f), new Vector3(1, .4f, 1), new Vector3(-1, .4f, 1),
                new Vector3(1, -.4f, -1), new Vector3(-1, -.4f, -1) };
            Transform Joint(GameObject root, string name) => root.transform.Find("Armature").GetComponentsInChildren<Transform>(true).Single(t => t.name == name);
            int views = 0, exposedDifference = 0;
            foreach (bool flexed in new[] { false, true })
            {
                if (flexed)
                    foreach (var root in new[] { full, cut })
                    {
                        foreach (var bone in new[] { "Foot_L", "Foot_R" })
                            Joint(root, bone).Rotate(Vector3.right, 30, Space.World);
                        foreach (var bone in new[] { "Toe_L", "Toe_R" })
                            Joint(root, bone).Rotate(Vector3.right, -18, Space.World);
                    }
                foreach (var part in drawables)
                {
                    part.skin.BakeMesh(part.mesh, false);
                    part.mesh.RecalculateBounds();
                }
                foreach (var bone in new[] { "Toe_L", "Toe_R" })
                {
                    var center = Joint(full, bone).position;
                    foreach (var direction in directions)
                    {
                        view.transform.position = center + direction.normalized;
                        view.transform.LookAt(center);
                        foreach (var part in drawables.Where(p => p.cover)) part.draw.enabled = true;
                        var fullImage = Capture(28);
                        var cutImage = Capture(29);
                        if (!fullImage.Any(c => c.b > 200 && c.r < 10)) throw new InvalidOperationException("The coverage camera did not see the fixed outfit.");
                        int difference = fullImage.Where((pixel, i) => !pixel.Equals(cutImage[i])).Count();
                        if (difference != 0) throw new InvalidOperationException($"Cut visible in {difference} pixels of {bone}, direction {direction}, flexed={flexed}.");
                        views++;
                        foreach (var part in drawables.Where(p => p.cover)) part.draw.enabled = false;
                        fullImage = Capture(28);
                        cutImage = Capture(29);
                        exposedDifference += fullImage.Where((pixel, i) => !pixel.Equals(cutImage[i])).Count();
                    }
                }
            }
            if (exposedDifference == 0) throw new InvalidOperationException("The uncovered positive control could not see the removed body geometry.");
            Debug.Log($"SELESTIA_FIXED_STOCK_COVERAGE {views} views, zero altered pixels when worn, {exposedDifference} different pixels with covers removed");
        }
        finally
        {
            if (camera) camera.targetTexture = null;
            RenderTexture.active = previous;
            foreach (var mesh in meshes) Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(bodyColor);
            Object.DestroyImmediate(coverColor);
            Object.DestroyImmediate(image);
            Object.DestroyImmediate(target);
        }
    }
}
