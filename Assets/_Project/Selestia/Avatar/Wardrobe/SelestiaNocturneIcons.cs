using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>Real mesh/material previews made entirely from a disposable scene clone.</summary>
public static class SelestiaNocturneIcons
{
    public const string IconDirectory = SelestiaNocturneFit.Folder + "/Icons";
    private const int OutputSize = 512;
    private static readonly Color Background = new Color(0.19f, 0.17f, 0.24f, 1);

    private sealed class IconSpec
    {
        public readonly string FileName;
        public readonly string RendererName;
        public readonly Vector3 Direction;
        public IconSpec(string fileName, string rendererName, Vector3 direction)
        {
            FileName = fileName;
            RendererName = rendererName;
            Direction = direction.normalized;
        }
    }

    private static IconSpec[] Specs => new[] { new IconSpec("Whole", null, new Vector3(0.26f, 0.03f, 1)) }
        .Concat(SelestiaNocturneFit.Keys.Select((key,i) => new IconSpec(key, SelestiaNocturneFit.RendererNames[i],
            key == "Hat" ? new Vector3(0.3f,0.4f,1) : key == "Bag" ? new Vector3(0.3f,0.05f,1) : new Vector3(0.18f,0.06f,1))))
        .Concat(SelestiaNocturneFit.Colors.Select(color=>new IconSpec("Color_"+color,null,new Vector3(0.26f,0.03f,1)))).ToArray();

    private sealed class Snapshot
    {
        public string SourceName;
        public Mesh Mesh;
        public MeshRenderer Renderer;
        public bool WholeVisible;
    }

    [MenuItem("Selestia/Render Nocturne Icons")]
    public static void Generate()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Render wardrobe icons in edit mode.");
        using var source = new SelestiaPreviewSource();
        if (!source.Descriptor.transform.Find("NocturneClassmate"))
            throw new InvalidOperationException("The wardrobe source lacks NocturneClassmate.");

        var previewScene = EditorSceneManager.NewPreviewScene();
        var snapshots = new List<Snapshot>();
        GameObject stage = null;
        var writtenPaths = new List<string>();
        try
        {
            stage = new GameObject("Selestia Wardrobe Icon Stage") { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(stage, previewScene);
            var clone = Object.Instantiate(source.Descriptor.gameObject, stage.transform, false);
            clone.name = "Selestia_WardrobeIcons_Temporary";
            clone.transform.localPosition = Vector3.zero;
            clone.transform.localRotation = Quaternion.identity;
            // No Animator evaluation or NDMF pass: retain the scene's original rest pose.
            foreach (var behaviour in clone.GetComponentsInChildren<Behaviour>(true)) behaviour.enabled = false;
            clone.SetActive(true);
            PrepareOutfit(clone);
            BakeSnapshot(clone, snapshots);
            // The avatar's halo is made from ordinary MeshRenderers, and its effects use
            // ParticleSystemRenderers. Neither is disabled by turning off Behaviour or SMR.
            // Only our baked snapshots may contribute to an icon, including the full set.
            var iconRenderers = new HashSet<Renderer>(snapshots.Select(s => (Renderer)s.Renderer));
            foreach (var renderer in clone.GetComponentsInChildren<Renderer>(true))
                if (!iconRenderers.Contains(renderer)) renderer.enabled = false;
            foreach (var spec in Specs.Where(s => s.RendererName != null))
                if (!snapshots.Any(s => s.SourceName == spec.RendererName))
                    throw new InvalidOperationException("Missing icon mesh: " + spec.RendererName);

            var cameraObject = new GameObject("Wardrobe Icon Camera");
            cameraObject.transform.SetParent(stage.transform, false);
            var camera = cameraObject.AddComponent<Camera>();
            camera.scene = previewScene;
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Background;
            camera.orthographic = true;
            camera.aspect = 1;
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 40;
            camera.allowHDR = false;
            camera.allowMSAA = true;
            camera.renderingPath = RenderingPath.Forward;
            camera.useOcclusionCulling = false;

            AddLight(stage.transform, "Key", Quaternion.Euler(35, -30, 0), new Color(1, 0.94f, 0.91f), 1.1f);
            AddLight(stage.transform, "Fill", Quaternion.Euler(18, 155, 0), new Color(0.76f, 0.82f, 1), 0.65f);
            AddLight(stage.transform, "Rim", Quaternion.Euler(325, 25, 0), new Color(0.89f, 0.78f, 1), 0.45f);

            Directory.CreateDirectory(IconDirectory);
            foreach (var spec in Specs)
            {
                string color = spec.FileName.StartsWith("Color_") ? spec.FileName.Substring(6) : "Default";
                var materials = SelestiaNocturneFit.GetColorMaterials(color);
                foreach (var snapshot in snapshots) {
                    snapshot.Renderer.enabled = spec.RendererName == null ? snapshot.WholeVisible : snapshot.SourceName == spec.RendererName;
                    if (materials.TryGetValue(snapshot.SourceName, out var mats)) snapshot.Renderer.sharedMaterials = mats;
                }
                var visible = snapshots.Where(s => s.Renderer.enabled).ToArray();
                Frame(camera, visible, spec.Direction);
                string path = IconDirectory + "/" + spec.FileName + ".png";
                RenderIcon(camera, path, 2);
                writtenPaths.Add(path);
            }

        }
        finally
        {
            foreach (var snapshot in snapshots)
                if (snapshot.Mesh != null) Object.DestroyImmediate(snapshot.Mesh);
            if (stage != null) Object.DestroyImmediate(stage);
            if (previewScene.IsValid()) EditorSceneManager.ClosePreviewScene(previewScene);
        }

        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        foreach (string path in writtenPaths) AvatarPreviewCapture.ImportMenuIcon(path, transparent: true);
        SelestiaNocturneSetup.RefreshMenus();
        Debug.Log("SELESTIA_NOCTURNE_ICONS_COMPLETE: " + writtenPaths.Count +
            " real 3D previews (512px PNG, 256px imported texture) in " + IconDirectory);
    }

    private static void PrepareOutfit(GameObject clone)
    {
        foreach (var name in new[] { "SuccubusSister", "Selestia_costume_main", "Selestia_costume_glove", "Selestia_costume_stocking",
            "Selestia_costume_shoes", "Selestia_hair_acc", "Selestia_underwear_bra", "Selestia_underwear_panty" }) {
            var old = clone.transform.Find(name); if (old != null) old.gameObject.SetActive(false);
        }
        var outfit = clone.transform.Find("NocturneClassmate"); outfit.gameObject.SetActive(true);
        var body = clone.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
        SetShape(body,"Foot_hill",100);
        foreach (var shape in new[] { "Stocking", "Shrink_Foot", "Shrink_Toe", "Shrink_Elbow", "Shrink_Knee" }) SetShape(body,shape,0);
        foreach (var renderer in outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true)) {
            renderer.gameObject.SetActive(true); renderer.enabled=true;
            int sourceIndex=body.sharedMesh.GetBlendShapeIndex("Breast_big");
            if(sourceIndex>=0) SetShape(renderer,"Breast_big",body.GetBlendShapeWeight(sourceIndex));
        }
    }

    // Reproduce the author's default MA Delete selectors only in the temporary icon mesh.
    // Runtime masking remains the original reactive MA configuration in the scene.
    private static void ApplyAuthorBodyMask(Mesh original, Mesh baked)
    {
        var mask=new bool[original.vertexCount]; var deltas=new Vector3[original.vertexCount];
        foreach(var name in new[] { "Shrink_Elbow", "Shrink_UpperArm", "Shrink_Chest 2", "Shrink_Toe", "Shrink_Foot", "Shrink_Ankle", "Shrink_LowerLeg", "Shrink_Knee" }) {
            int shape=original.GetBlendShapeIndex(name); if(shape<0) throw new Exception("Missing author body mask "+name);
            for(int frame=0; frame<original.GetBlendShapeFrameCount(shape);frame++) {
                original.GetBlendShapeFrameVertices(shape,frame,deltas,null,null);
                for(int v=0;v<mask.Length;v++) if(deltas[v].sqrMagnitude>0.01f*0.01f)mask[v]=true;
            }
        }
        for(int sub=0;sub<baked.subMeshCount;sub++) {
            var tris=baked.GetTriangles(sub);var keep=new List<int>();
            for(int i=0;i<tris.Length;i+=3) if(!mask[tris[i]]&&!mask[tris[i+1]]&&!mask[tris[i+2]]) {
                keep.Add(tris[i]);keep.Add(tris[i+1]);keep.Add(tris[i+2]);
            }
            baked.SetTriangles(keep,sub,false);
        }
    }

    private static void SetShape(SkinnedMeshRenderer renderer, string name, float value)
    {
        int index = renderer.sharedMesh.GetBlendShapeIndex(name);
        if (index >= 0) renderer.SetBlendShapeWeight(index, value);
    }

    private static void BakeSnapshot(GameObject clone, List<Snapshot> snapshots)
    {
        // Bake on the CPU to avoid stale GPU skinning buffers in one-shot editor rendering.
        foreach (var skinned in clone.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!skinned.enabled || !skinned.gameObject.activeInHierarchy || skinned.sharedMesh == null) continue;
            var baked = new Mesh { name = "Icon_" + skinned.name, hideFlags = HideFlags.HideAndDontSave };
            var snapshot = new Snapshot { SourceName = skinned.name, Mesh = baked, WholeVisible = skinned.name != "UV2_Bra" };
            snapshots.Add(snapshot);
            skinned.BakeMesh(baked, false);
            if (skinned.name == "Selestia_body") ApplyAuthorBodyMask(skinned.sharedMesh,baked);
            baked.RecalculateBounds();
            snapshot.Renderer = AvatarPreviewCapture.CreateSnapshotRenderer(skinned, baked, "IconSnapshot_" + skinned.name, skinned.transform);
            skinned.enabled = false;
        }
        if (snapshots.Count == 0) throw new InvalidOperationException("No visible meshes available for wardrobe icons.");
    }

    private static void AddLight(Transform stage, string name, Quaternion rotation, Color color, float intensity)
    {
        var obj = new GameObject("Wardrobe Icon " + name);
        obj.transform.SetParent(stage, false);
        obj.transform.rotation = rotation;
        var light = obj.AddComponent<Light>();
        light.type = LightType.Directional;
        light.color = color;
        light.intensity = intensity;
        light.shadows = LightShadows.None;
    }

    private static void Frame(Camera camera, Snapshot[] snapshots, Vector3 direction)
    {
        if (snapshots.Length == 0) throw new InvalidOperationException("Empty wardrobe icon selection.");
        var rotation = Quaternion.LookRotation(-direction, Vector3.up);
        var right = rotation * Vector3.right;
        var up = rotation * Vector3.up;
        var min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        // Frame actual skinned vertices, avoiding the overly broad bounds of paired accessories.
        foreach (var snapshot in snapshots)
        {
            var vertices = snapshot.Mesh.vertices;
            var indices = Enumerable.Range(0, snapshot.Mesh.subMeshCount)
                .SelectMany(submesh => snapshot.Mesh.GetIndices(submesh)).Distinct();
            foreach (int index in indices)
            {
                var world = snapshot.Renderer.transform.TransformPoint(vertices[index]);
                var projected = new Vector3(Vector3.Dot(world, right), Vector3.Dot(world, up), Vector3.Dot(world, direction));
                min = Vector3.Min(min, projected);
                max = Vector3.Max(max, projected);
            }
        }
        var middle = (min + max) * 0.5f;
        var center = right * middle.x + up * middle.y + direction * middle.z;
        camera.transform.SetPositionAndRotation(center + direction * 8, rotation);
        camera.orthographicSize = Mathf.Max(0.02f, Mathf.Max(max.x - min.x, max.y - min.y) * 0.5f / 0.8f);
    }

    private static Mesh SingleGlove(Snapshot snapshot, Transform avatar)
    {
        var mesh = Object.Instantiate(snapshot.Mesh);
        mesh.name = "WardrobeIcon_OneGlove_Temporary";
        mesh.hideFlags = HideFlags.HideAndDontSave;
        var vertices = mesh.vertices;
        var toAvatar = avatar.worldToLocalMatrix * snapshot.Renderer.transform.localToWorldMatrix;
        int kept = 0;
        for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
        {
            var source = mesh.GetTriangles(submesh);
            var triangles = new List<int>();
            for (int i = 0; i < source.Length; i += 3)
            {
                var center = (vertices[source[i]] + vertices[source[i + 1]] + vertices[source[i + 2]]) / 3;
                if (toAvatar.MultiplyPoint3x4(center).x <= 0) continue;
                triangles.Add(source[i]);
                triangles.Add(source[i + 1]);
                triangles.Add(source[i + 2]);
            }
            kept += triangles.Count;
            mesh.SetTriangles(triangles, submesh, false);
        }
        if (kept == 0)
        {
            Object.DestroyImmediate(mesh);
            throw new InvalidOperationException("Could not isolate a glove for its preview.");
        }
        mesh.RecalculateBounds();
        return mesh;
    }

    private static void RenderIcon(Camera camera, string path, int supersampling)
    {
        var previous = RenderTexture.active;
        RenderTexture target = null;
        Texture2D readback = null;
        Texture2D icon = null;
        try
        {
            int renderSize = OutputSize * supersampling;
            target = new RenderTexture(renderSize, renderSize, 24, RenderTextureFormat.ARGB32) {
                // Supersampling below handles edges without an MSAA readback/resolve dependency.
                antiAliasing = 1, hideFlags = HideFlags.HideAndDontSave
            };
            target.Create();
            camera.targetTexture = target;
            camera.Render();
            RenderTexture.active = target;
            readback = new Texture2D(renderSize, renderSize, TextureFormat.RGBA32, false);
            readback.ReadPixels(new Rect(0, 0, renderSize, renderSize), 0, 0);
            readback.Apply(false, false);
            var pixels = readback.GetPixels32();
            var reduced = new Color32[OutputSize * OutputSize];
            const float radius = 52;
            for (int y = 0; y < OutputSize; y++)
            for (int x = 0; x < OutputSize; x++)
            {
                int r = 0, g = 0, b = 0;
                for (int sy = 0; sy < supersampling; sy++)
                for (int sx = 0; sx < supersampling; sx++)
                {
                    var sample = pixels[(y * supersampling + sy) * renderSize + x * supersampling + sx];
                    r += sample.r; g += sample.g; b += sample.b;
                }
                int samples = supersampling * supersampling;
                float cornerX = Mathf.Max(radius - (x + 0.5f), (x + 0.5f) - (OutputSize - radius));
                float cornerY = Mathf.Max(radius - (y + 0.5f), (y + 0.5f) - (OutputSize - radius));
                float distance = new Vector2(Mathf.Max(0, cornerX), Mathf.Max(0, cornerY)).magnitude;
                byte alpha = (byte)Mathf.RoundToInt(255 * Mathf.Clamp01(radius + 0.5f - distance));
                reduced[y * OutputSize + x] = new Color32(
                    (byte)(r / samples), (byte)(g / samples), (byte)(b / samples), alpha);
            }
            icon = new Texture2D(OutputSize, OutputSize, TextureFormat.RGBA32, false);
            icon.SetPixels32(reduced);
            icon.Apply(false, false);
            File.WriteAllBytes(path, icon.EncodeToPNG());
        }
        finally
        {
            camera.targetTexture = null;
            RenderTexture.active = previous;
            if (readback != null) Object.DestroyImmediate(readback);
            if (icon != null) Object.DestroyImmediate(icon);
            if (target != null) { target.Release(); Object.DestroyImmediate(target); }
        }
    }
}
