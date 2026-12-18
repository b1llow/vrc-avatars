using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

// Snapshot renders of an avatar's current, already evaluated state, and menu icon imports.
// Captures never sample an animator or change the caller's avatar. Rendering requires Unity graphics, not -nographics.
internal static class AvatarPreviewCapture
{
    // The renderer that frames full-body captures and keeps hair icons in proportion, when present.
    internal const string DefaultBody = "Body";

    // A close-up of the evaluated face.
    internal static byte[] CaptureFace(GameObject alreadyAnimated, int imageSize = 1024) => Capture(alreadyAnimated, imageSize, false);

    // A three-quarter view of the head and hair, as used for hairstyle and palette menu icons.
    internal static byte[] CaptureHairIcon(GameObject avatar, int imageSize = 256) => Capture(avatar, imageSize, true);

    // An 800x600 full-body cover framed around the body renderer, such as Body_base.
    internal static byte[] CaptureOutfitCover(GameObject avatar, string bodyRenderer) =>
        Capture(avatar, 600, false, 800, bodyRenderer);

    // A 640x512 view of the listed pieces from an avatar-local point and direction.
    internal static byte[] CaptureOutfitDetail(GameObject avatar, Vector3 localCenter, Vector3 localDirection,
        float halfHeight, Renderer[] pieces) => Capture(avatar, 512, false, 640, pieces: pieces,
            detail: (avatar.transform.TransformPoint(localCenter), avatar.transform.TransformDirection(localDirection).normalized,
                     halfHeight * avatar.transform.lossyScale.y));

    // Renders one icon per variant of a module, such as the palettes of a hairstyle, on a preview copy of the avatar that
    // shows only the module and the renderer named keepRenderer. Existing icon assets are kept. applyVariant receives the
    // copy's module and the variant index.
    internal static Texture2D[] RenderModuleIcons(GameObject avatar, string modulePath, IReadOnlyList<string> iconPaths,
        Action<Transform, int> applyVariant, string keepRenderer = DefaultBody)
    {
        var stage = EditorSceneManager.NewPreviewScene();
        try
        {
            var clone = Object.Instantiate(avatar, new InstantiateParameters { scene = stage });
            clone.SetActive(true);
            var module = clone.transform.Find(modulePath);
            if (!module) throw new InvalidOperationException("Missing preview module " + modulePath);
            module.gameObject.SetActive(true);
            foreach (var renderer in clone.GetComponentsInChildren<Renderer>(true))
                if (!renderer.transform.IsChildOf(module) && renderer.name != keepRenderer)
                    renderer.enabled = false;
            var icons = new Texture2D[iconPaths.Count];
            for (int i = 0; i < icons.Length; i++)
            {
                icons[i] = AssetDatabase.LoadAssetAtPath<Texture2D>(iconPaths[i]);
                if (icons[i]) continue;
                applyVariant(module, i);
                icons[i] = ImportMenuIcon(iconPaths[i], CaptureHairIcon(clone));
            }
            return icons;
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(stage);
        }
    }

    // Writes the PNG, when given, and imports it as a VRChat menu icon: at most 256 px, compressed, without mipmaps and
    // clamped. A transparent icon, such as one with rounded corners, also treats alpha as transparency and keeps its size.
    internal static Texture2D ImportMenuIcon(string assetPath, byte[] png = null, bool transparent = false)
    {
        if (png != null) File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(Application.dataPath), assetPath), png);
        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
        if (!(AssetImporter.GetAtPath(assetPath) is TextureImporter importer))
            throw new InvalidOperationException("Could not import menu icon: " + assetPath);
        importer.textureType = TextureImporterType.Default;
        importer.sRGBTexture = true;
        importer.alphaSource = TextureImporterAlphaSource.FromInput;
        importer.mipmapEnabled = false;
        importer.maxTextureSize = 256;
        // VRChat menu validation requires compressed icon imports.
        importer.textureCompression = TextureImporterCompression.Compressed;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Bilinear;
        importer.isReadable = false;
        if (transparent)
        {
            importer.alphaIsTransparency = true;
            importer.npotScale = TextureImporterNPOTScale.None;
        }
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
    }

    // A static stand-in for a renderer under parent, at the parent's pose: the given mesh, for example a CPU-baked
    // skinned mesh, with the source's materials and property blocks.
    internal static MeshRenderer CreateSnapshotRenderer(Renderer source, Mesh mesh, string name, Transform parent)
    {
        var snapshot = new GameObject(name);
        snapshot.transform.SetParent(parent, false);
        return AddSnapshotRenderer(snapshot, source, mesh);
    }

    // A static stand-in for a renderer at its world pose in another scene, such as a preview scene.
    internal static MeshRenderer CreateSnapshotRenderer(Renderer source, Mesh mesh, string name, Scene scene)
    {
        var snapshot = new GameObject(name);
        SceneManager.MoveGameObjectToScene(snapshot, scene);
        snapshot.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
        snapshot.transform.localScale = source.transform.lossyScale;
        return AddSnapshotRenderer(snapshot, source, mesh);
    }

    private static MeshRenderer AddSnapshotRenderer(GameObject snapshot, Renderer source, Mesh mesh)
    {
        snapshot.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = snapshot.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = source.sharedMaterials;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        renderer.sortingLayerID = source.sortingLayerID;
        renderer.sortingOrder = source.sortingOrder;
        var block = new MaterialPropertyBlock();
        source.GetPropertyBlock(block);
        renderer.SetPropertyBlock(block);
        for (int i = 0; i < source.sharedMaterials.Length; i++)
        {
            block.Clear();
            source.GetPropertyBlock(block, i);
            if (!block.isEmpty) renderer.SetPropertyBlock(block, i);
        }
        return renderer;
    }

    // MA hides body triangles by scaling generated bones to NaN. Unity's CPU baker tries to
    // build bounds from those vertices. Bake a finite copy and discard the same primitives as the GPU.
    internal static int BakeVisibleMesh(SkinnedMeshRenderer skin, Mesh target)
    {
        var bones = skin.bones;
        // An optimizer may rename the mask or remove its direct weights while retaining its children.
        bool[] hiddenBones = null;
        for (int i = 0; i < bones.Length; i++)
        {
            for (var ancestor = bones[i]; ancestor; ancestor = ancestor.parent)
            {
                var scale = ancestor.localScale;
                if (Finite(scale)) continue;
                if (float.IsInfinity(scale.x) || float.IsInfinity(scale.y) || float.IsInfinity(scale.z))
                    throw new InvalidDataException("Infinite bone scale on " + skin.name + "/" + ancestor.name);
                hiddenBones ??= new bool[bones.Length];
                hiddenBones[i] = true;
                bones[i] = skin.transform;
                break;
            }
        }
        if (hiddenBones == null)
        {
            skin.BakeMesh(target, false);
            return 0;
        }
        BakeWithBones(skin, bones, target);
        return RemoveMaskedTriangles(skin.sharedMesh, target, hiddenBones);
    }

    private static void BakeWithBones(SkinnedMeshRenderer skin, Transform[] bones, Mesh target)
    {
        var source = skin.sharedMesh;
        // ObjectFactory records Undo on the open authoring scene even for a preview-only object.
        var host = new GameObject("Preview bake") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            SceneManager.MoveGameObjectToScene(host, skin.gameObject.scene);
            host.transform.SetParent(skin.transform, false);
            var copy = host.AddComponent<SkinnedMeshRenderer>();
            copy.enabled = false;
            copy.sharedMesh = source;
            copy.rootBone = skin.rootBone;
            copy.bones = bones;
            copy.quality = skin.quality;
            for (int i = 0; i < source.blendShapeCount; i++)
                copy.SetBlendShapeWeight(i, skin.GetBlendShapeWeight(i));
            copy.BakeMesh(target, false);
        }
        finally { Object.DestroyImmediate(host); }
    }

    private static int RemoveMaskedTriangles(Mesh source, Mesh target, bool[] hiddenBones)
    {
        var hidden = new bool[source.vertexCount];
        var counts = source.GetBonesPerVertex();
        var weights = source.GetAllBoneWeights();
        int offset = 0;
        for (int vertex = 0; vertex < counts.Length; vertex++)
        {
            for (int j = 0; j < counts[vertex]; j++)
            {
                var weight = weights[offset++];
                if (weight.weight > 0 && hiddenBones[weight.boneIndex]) hidden[vertex] = true;
            }
        }
        for (int part = 0; part < target.subMeshCount; part++)
        {
            if (target.GetTopology(part) != MeshTopology.Triangles)
                throw new InvalidDataException("Expected triangles on masked mesh " + source.name);
            var indices = target.GetIndices(part);
            int kept = 0;
            for (int i = 0; i < indices.Length; i += 3)
            {
                if (hidden[indices[i]] || hidden[indices[i + 1]] || hidden[indices[i + 2]]) continue;
                indices[kept++] = indices[i];
                indices[kept++] = indices[i + 1];
                indices[kept++] = indices[i + 2];
            }
            if (kept != indices.Length) target.SetIndices(indices, 0, kept, MeshTopology.Triangles, part, false);
        }
        // Unreferenced vertices still contribute to bounds and cover framing.
        var vertices = target.vertices;
        int visible = Array.IndexOf(hidden, false);
        var anchor = visible < 0 ? Vector3.zero : vertices[visible];
        for (int i = 0; i < vertices.Length; i++)
            if (hidden[i]) vertices[i] = anchor;
        target.vertices = vertices;
        target.RecalculateBounds();
        return hidden.Count(value => value);
    }

    private static byte[] Capture(GameObject alreadyAnimated, int imageSize, bool frameHair, int width = 0, string bodyRenderer = null,
        Renderer[] pieces = null, (Vector3 center, Vector3 direction, float halfHeight)? detail = null)
    {
        bool fullBody = width != 0;
        if (!fullBody) width = imageSize;
        if (alreadyAnimated == null) throw new ArgumentNullException(nameof(alreadyAnimated));
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            throw new InvalidOperationException("Avatar previews require Unity graphics. Remove -nographics.");

        var skins = alreadyAnimated.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(x => x.enabled && x.gameObject.activeInHierarchy && x.sharedMesh != null && (pieces == null || pieces.Contains(x))).ToArray();
        var statics = alreadyAnimated.GetComponentsInChildren<MeshRenderer>(true)
            .Where(x => x.enabled && x.gameObject.activeInHierarchy && x.GetComponent<MeshFilter>() != null &&
                        x.GetComponent<MeshFilter>().sharedMesh != null && (pieces == null || pieces.Contains(x))).ToArray();
        if (skins.Length == 0) throw new InvalidOperationException("No visible skinned meshes in preview avatar.");
        var body = skins.FirstOrDefault(x => x.name == DefaultBody) ??
                   skins.OrderByDescending(x => x.sharedMesh.blendShapeCount).First();
        var head = FindHead(alreadyAnimated, body);
        var scene = EditorSceneManager.NewPreviewScene();
        var meshes = new List<Mesh>();
        var previousTarget = RenderTexture.active;
        RenderTexture target = null;
        Texture2D pixels = null;
        try
        {
            Mesh bakedBody = null;
            foreach (var skin in skins)
            {
                var baked = new Mesh { name = "Preview_" + skin.name, indexFormat = skin.sharedMesh.indexFormat };
                meshes.Add(baked);
                // BakeMesh reads the evaluated CPU bone/BlendShape state, avoiding same-frame
                // GPU skinning caches. It does not sample an animation or replace the current pose.
                BakeVisibleMesh(skin, baked);
                if (skin == body) bakedBody = baked;
                CreateSnapshotRenderer(skin, baked, "Preview_" + skin.name, scene);
            }
            foreach (var renderer in statics)
                CreateSnapshotRenderer(renderer, renderer.GetComponent<MeshFilter>().sharedMesh, "Preview_" + renderer.name, scene);
            if (bakedBody == null) throw new InvalidOperationException("Could not capture the face mesh.");

            var forward = alreadyAnimated.transform.forward.normalized;
            var up = alreadyAnimated.transform.up.normalized;
            var right = alreadyAnimated.transform.right.normalized;
            var direction = forward;
            Vector3 center;
            float halfHeight;
            if (detail.HasValue)
            {
                (center, direction, halfHeight) = detail.Value;
                forward = direction;
                right = Vector3.Cross(up, direction).normalized;
            }
            else if (fullBody)
            {
                direction = (forward + right * .18f).normalized;
                var horizontal = Vector3.Cross(up, direction).normalized;
                var min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                var max = -min;
                void Include(int i)
                {
                    foreach (var local in meshes[i].vertices)
                    {
                        Vector3 world = skins[i].transform.TransformPoint(local);
                        var p = new Vector3(Vector3.Dot(world, horizontal), Vector3.Dot(world, up), Vector3.Dot(world, direction));
                        if (float.IsNaN(p.sqrMagnitude) || float.IsInfinity(p.sqrMagnitude)) continue;
                        min = Vector3.Min(min, p);
                        max = Vector3.Max(max, p);
                    }
                }
                for (int i = 0; i < skins.Length; i++)
                    if (skins[i].name == DefaultBody || skins[i].name == bodyRenderer) Include(i);
                Vector3 bodyMin = min, bodyMax = max;
                float height = bodyMax.y - bodyMin.y;
                if (!(height > .1f)) throw new InvalidOperationException("Could not frame actual body geometry");
                for (int i = 0; i < skins.Length; i++) Include(i);
                // Detached special effects can be parked far away. Frame clothing around the actual body.
                min = Vector3.Max(min, bodyMin - Vector3.one * height * .35f);
                max = Vector3.Min(max, bodyMax + Vector3.one * height * .35f);
                var middle = (min + max) * .5f;
                center = horizontal * middle.x + up * middle.y + direction * middle.z;
                halfHeight = Mathf.Max(max.y - min.y, (max.x - min.x) * imageSize / width) * .55f;
            }
            else CalculateFaceFrame(alreadyAnimated, body, bakedBody, head, out center, out halfHeight);
            if (frameHair)
            {
                center -= up * (halfHeight * 0.15f);
                halfHeight *= 1.6f;
                direction = (forward + right * 0.48f).normalized;
            }
            AddLight(scene, "Preview Key", center + forward * 1.5f + up * 1.2f - right * 0.6f, center, 1.05f);
            AddLight(scene, "Preview Fill", center + forward * 1.1f + up * 0.4f + right * 0.9f, center, 0.4f);

            var cameraObject = new GameObject("Preview Camera");
            SceneManager.MoveGameObjectToScene(cameraObject, scene);
            var camera = cameraObject.AddComponent<Camera>();
            camera.scene = scene;
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.13f, 0.15f, 0.19f, 1);
            camera.orthographic = true;
            camera.orthographicSize = halfHeight;
            camera.aspect = (float)width / imageSize;
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 20;
            camera.allowHDR = false;
            camera.allowMSAA = true;
            camera.renderingPath = RenderingPath.Forward;
            camera.transform.position = center + direction * (fullBody ? Mathf.Max(3f, halfHeight * 3) : 2f);
            camera.transform.rotation = Quaternion.LookRotation(-direction, up);
            target = new RenderTexture(width, imageSize, 24, RenderTextureFormat.ARGB32)
            {
                name = "Preview Target",
                antiAliasing = 4
            };
            target.Create();
            camera.targetTexture = target;
            camera.Render();
            RenderTexture.active = target;
            pixels = new Texture2D(width, imageSize, TextureFormat.RGB24, false);
            pixels.ReadPixels(new Rect(0, 0, width, imageSize), 0, 0);
            pixels.Apply();
            return pixels.EncodeToPNG();
        }
        finally
        {
            RenderTexture.active = previousTarget;
            // The preview scene owns all snapshot objects, camera and lights. The caller's avatar,
            // renderer enable flags, scene, bones, BlendShapes and materials are never modified.
            if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
            if (pixels != null) Object.DestroyImmediate(pixels);
            if (target != null)
            {
                target.Release();
                Object.DestroyImmediate(target);
            }
            foreach (var mesh in meshes) if (mesh != null) Object.DestroyImmediate(mesh);
        }
    }

    private static Transform FindHead(GameObject root, SkinnedMeshRenderer body)
    {
        var animator = root.GetComponent<Animator>();
        if (animator != null && animator.isHuman)
        {
            var head = animator.GetBoneTransform(HumanBodyBones.Head);
            if (head != null) return head;
        }
        return body.bones.FirstOrDefault(x => x != null && x.name.Equals("Head", StringComparison.OrdinalIgnoreCase));
    }

    private static void CalculateFaceFrame(GameObject root, SkinnedMeshRenderer body, Mesh baked,
        Transform head, out Vector3 center, out float halfHeight)
    {
        // Bound head-weighted body vertices, not the entire avatar or hair. Includes the current
        // eye and jaw deformation, so this is a face close-up of the actual evaluated result.
        var vertices = baked.vertices;
        var weights = body.sharedMesh.boneWeights;
        var headBones = body.bones.Select(x => x != null && head != null &&
            (x == head || x.IsChildOf(head))).ToArray();
        var bounds = new Bounds();
        int count = 0;
        if (head != null && weights.Length == vertices.Length)
        {
            for (int i = 0; i < vertices.Length; i++)
            {
                var weight = weights[i];
                float influence = HeadWeight(headBones, weight.boneIndex0, weight.weight0) +
                                  HeadWeight(headBones, weight.boneIndex1, weight.weight1) +
                                  HeadWeight(headBones, weight.boneIndex2, weight.weight2) +
                                  HeadWeight(headBones, weight.boneIndex3, weight.weight3);
                if (influence < 0.5f) continue;
                var point = root.transform.InverseTransformPoint(body.transform.TransformPoint(vertices[i]));
                if (!Finite(point)) throw new InvalidOperationException("Non-finite deformed face vertex.");
                if (count++ == 0) bounds = new Bounds(point, Vector3.zero);
                else bounds.Encapsulate(point);
            }
        }
        if (count > 10 && bounds.size.y > 0.03f)
        {
            center = root.transform.TransformPoint(bounds.center);
            float height = root.transform.TransformVector(Vector3.up * bounds.size.y).magnitude;
            float width = root.transform.TransformVector(Vector3.right * bounds.size.x).magnitude;
            halfHeight = Mathf.Max(height * 0.62f, width * 0.59f);
        }
        else
        {
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            var eyePosition = descriptor != null ? root.transform.TransformPoint(descriptor.ViewPosition) :
                head != null ? head.position : root.transform.TransformPoint(new Vector3(0, 1.165f, 0.06f));
            center = eyePosition - root.transform.up * 0.035f;
            halfHeight = 0.19f * root.transform.lossyScale.y;
            Debug.LogWarning("Avatar preview used descriptor-based face framing; no readable head vertex weights.");
        }
        if (!Finite(center) || float.IsNaN(halfHeight) || float.IsInfinity(halfHeight) || halfHeight <= 0)
            throw new InvalidOperationException("Invalid face preview frame.");
    }

    private static float HeadWeight(bool[] headBones, int bone, float value)
    {
        return bone >= 0 && bone < headBones.Length && headBones[bone] ? value : 0;
    }

    private static bool Finite(Vector3 value)
    {
        return !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
               !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
               !float.IsNaN(value.z) && !float.IsInfinity(value.z);
    }

    private static void AddLight(Scene scene, string name, Vector3 position, Vector3 target, float intensity)
    {
        var obj = new GameObject(name);
        SceneManager.MoveGameObjectToScene(obj, scene);
        obj.transform.position = position;
        obj.transform.LookAt(target);
        var light = obj.AddComponent<Light>();
        light.type = LightType.Directional;
        light.color = Color.white;
        light.intensity = intensity;
        light.shadows = LightShadows.None;
    }
}
