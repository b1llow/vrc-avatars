using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.Constraint.Components;

// Generate a single original mesh. Each tube samples one cell of a small palette
// texture, so the wood, brass, cord and bristles share a single draw call.
internal static class ModularFlightBroom
{
    internal const string AnchorName = "Saddle Anchor", BroomName = "Broom";
    internal const string MeshAsset = "Willow broom.asset", PaletteAsset = "Broom palette.asset", MaterialAsset = "Willow and brass.mat";

    private static readonly Color32[] Palette =
    {
        new Color32(85, 49, 42, 255), new Color32(131, 78, 54, 255),
        new Color32(190, 143, 73, 255), new Color32(239, 196, 108, 255),
        new Color32(84, 55, 110, 255), new Color32(137, 97, 172, 255),
        new Color32(107, 63, 42, 255), new Color32(163, 101, 59, 255),
        new Color32(196, 138, 78, 255), new Color32(232, 177, 103, 255),
        new Color32(122, 194, 194, 255), new Color32(207, 234, 211, 255)
    };

    // Places the broom from the humanoid bones, so it fits any avatar. With createAssets, writes the mesh, palette
    // and material into folder. Otherwise uses the ones already there.
    internal static GameObject Build(Transform rig, Animator animator, string folder, bool createAssets)
    {
        var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        var head = animator.GetBoneTransform(HumanBodyBones.Head);
        float height = Vector3.Distance(head.position, animator.transform.position);
        var mount = new GameObject(AnchorName);
        mount.transform.SetParent(rig, false);
        mount.transform.position = hips.position;
        var follow = mount.AddComponent<VRCPositionConstraint>();
        follow.Sources.Add(new VRCConstraintSource(hips, 1, Vector3.zero, Vector3.zero));
        follow.IsActive = follow.Locked = true;
        var broom = new GameObject(BroomName);
        broom.transform.SetParent(mount.transform, false);
        // Align the shaft with the upper legs; head and hand tracking remain free.
        var thigh = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        var sit = rig.InverseTransformPoint(thigh.position);
        var hip = rig.InverseTransformPoint(hips.position);
        broom.transform.localPosition = new Vector3(0, sit.y - hip.y - height * .027f / rig.lossyScale.y, 0);
        broom.transform.localScale = Vector3.one * (height / (1.45f * rig.lossyScale.y));
        if (!createAssets)
        {
            var meshAsset = AssetDatabase.LoadAssetAtPath<Mesh>(folder + "/" + MeshAsset);
            var materialAsset = AssetDatabase.LoadAssetAtPath<Material>(folder + "/" + MaterialAsset);
            if (!meshAsset || !materialAsset)
                throw new System.InvalidOperationException("Missing the shared flight broom mesh or material in " + folder);
            broom.AddComponent<MeshFilter>().sharedMesh = meshAsset;
            broom.AddComponent<MeshRenderer>().sharedMaterial = materialAsset;
            broom.SetActive(false);
            return broom;
        }

        var shape = new TubeMesh();
        Vector3[] shaft =
        {
            V(0, -.055f, -.82f), V(.01f, -.04f, -.55f), V(0, 0, -.1f),
            V(-.015f, .035f, .3f), V(.003f, .085f, .53f), V(.025f, .145f, .72f), V(.034f, .135f, .8f)
        };
        shape.Tube(shaft, new[] { .022f, .026f, .025f, .021f, .018f, .017f, .013f }, 10, 0);
        // Narrow winding around the front grip.
        for (int i = 0; i < 8; i++)
        {
            float z = .42f + i * .018f;
            var a = Vector3.Lerp(shaft[3], shaft[4], (z - .3f) / .23f);
            var b = a + V(0, .0017f, .007f);
            shape.Tube(new[] { a, b }, new[] { .0215f, .0215f }, 10, i % 4 == 0 ? 2 : 4);
        }
        // Tapered bristles have distinct tips and overlap a solid inner sheaf.
        shape.Tube(new[] { V(0, -.043f, -.54f), V(0, -.068f, -.72f), V(.007f, -.10f, -.91f),
            V(.016f, -.12f, -1.08f), V(.026f, -.12f, -1.19f) }, new[] { .034f, .076f, .104f, .077f, .008f }, 12, 6);
        for (int i = 0; i < 28; i++)
        {
            float angle = i * 2.399963f;
            var radial = V(Mathf.Cos(angle), Mathf.Sin(angle), 0);
            float end = .99f + .20f * Mathf.Repeat(i * .37f, 1);
            shape.Tube(new[]
                {
                    V(0, -.045f, -.54f) + radial * .026f,
                    V(0, -.073f, -.77f) + radial * .072f,
                    V(.008f, -.102f, -.94f) + radial * (.089f + .017f * Mathf.Sin(i)),
                    V(.022f, -.12f, -end) + radial * (.071f + .038f * Mathf.Cos(i * 2f))
                },
                new[] { .011f, .025f, .019f, .0018f }, 5, 6 + i % 4);
        }
        for (int i = 0; i < 4; i++)
        {
            var a = V(0, -.048f - i * .0018f, -.567f - i * .013f);
            shape.Tube(new[] { a, a + V(0, -.0015f, -.012f) }, new[] { .046f + i * .0025f, .047f + i * .0025f }, 14,
                i == 0 || i == 3 ? 2 : 4);
        }
        // A little faceted turquoise finial in a brass collar.
        shape.Tube(new[] { shaft[6] - V(0, 0, .01f), shaft[6] + V(0, 0, .009f) }, new[] { .022f, .024f }, 10, 2);
        shape.Tube(new[] { shaft[6] + V(0, 0, .009f), shaft[6] + V(0, 0, .032f), shaft[6] + V(0, 0, .066f) },
            new[] { .014f, .025f, .001f }, 6, 10);
        var mesh = shape.Finish();
        AssetDatabase.CreateAsset(mesh, folder + "/" + MeshAsset);
        var palette = new Texture2D(Palette.Length, 1, TextureFormat.RGBA32, false)
        {
            name = "Broom palette", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        palette.SetPixels32(Palette);
        palette.Apply(false, false);
        AssetDatabase.CreateAsset(palette, folder + "/" + PaletteAsset);
        var material = new Material(Shader.Find("Standard")) { name = "Willow and brass", mainTexture = palette };
        material.SetFloat("_Glossiness", .32f);
        AssetDatabase.CreateAsset(material, folder + "/" + MaterialAsset);
        broom.AddComponent<MeshFilter>().sharedMesh = mesh;
        broom.AddComponent<MeshRenderer>().sharedMaterial = material;
        broom.SetActive(false);
        return broom;
    }

    private static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);

    private sealed class TubeMesh
    {
        private readonly List<Vector3> vertices = new List<Vector3>();
        private readonly List<Vector2> uv = new List<Vector2>();
        private readonly List<int> triangles = new List<int>();

        internal void Tube(Vector3[] points, float[] radii, int sides, int color)
        {
            int first = vertices.Count;
            for (int ring = 0; ring < points.Length; ring++)
            {
                var axis = (points[Mathf.Min(ring + 1, points.Length - 1)] - points[Mathf.Max(0, ring - 1)]).normalized;
                var right = Vector3.Cross(Vector3.up, axis).normalized;
                var up = Vector3.Cross(axis, right);
                for (int side = 0; side < sides; side++)
                {
                    float t = 2 * Mathf.PI * side / sides;
                    vertices.Add(points[ring] + (right * Mathf.Cos(t) + up * Mathf.Sin(t)) * radii[ring]);
                    uv.Add(new Vector2((color + .5f) / Palette.Length, .5f));
                    if (ring == 0) continue;
                    int a = first + (ring - 1) * sides + side, b = first + (ring - 1) * sides + (side + 1) % sides;
                    triangles.Add(a);
                    triangles.Add(b);
                    triangles.Add(a + sides);
                    triangles.Add(b);
                    triangles.Add(b + sides);
                    triangles.Add(a + sides);
                }
            }
            int last = first + (points.Length - 1) * sides;
            for (int i = 1; i < sides - 1; i++)
            {
                triangles.Add(first);
                triangles.Add(first + i + 1);
                triangles.Add(first + i);
                triangles.Add(last);
                triangles.Add(last + i);
                triangles.Add(last + i + 1);
            }
        }

        internal Mesh Finish()
        {
            var mesh = new Mesh { name = "Willow broom" };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
