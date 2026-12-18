using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3.Dynamics.PhysBone.Components;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;

internal static class SelestiaChromiumAudit
{
    internal static void Verify(VRCAvatarDescriptor avatar, string skirtParameter, Action<string, float> set,
        Action tick, SelestiaGarmentDynamics.SdkDynamicsScope dynamics, StringBuilder report, string directory)
    {
        string parameter = SelestiaHipSize.Parameter;
        var settings = PageControls(avatar.expressionsMenu).Single(c => c.name == "Avatar Settings").subMenu;
        var control = PageControls(settings).Single(c => c.name == SelestiaHipSize.Label);
        var input = avatar.expressionParameters.FindParameter(parameter);
        Require(input != null && input.saved && input.networkSynced && input.defaultValue == 1f &&
            input.valueType == VRCExpressionParameters.ValueType.Float &&
            control.type == Control.ControlType.RadialPuppet && control.subParameters?.Length == 1 &&
            control.subParameters[0].name == parameter, "The compiled hip radial or saved network float is missing.");
        var skins = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var body = skins.Single(r => r.name == "Selestia_body");
        var suit = skins.Single(r => r.name == "Chromium_Bodysuit");
        var skirt = skins.Single(r => r.name == "Chromium_Skirt");
        var detailPieces = skins.Where(r => r == body || r == skirt || r == suit ||
            r.name == "Chromium_Top" || r.name == "Chromium_stocking").Cast<Renderer>().ToArray();
        var wornPieces = skins.Where(r => r == body || r.name.StartsWith("Chromium_", StringComparison.Ordinal))
            .Cast<Renderer>().ToArray();
        var clothing = avatar.transform.Find("Chromium");
        var chains = clothing.GetComponentsInChildren<VRCPhysBone>(true)
            .Where(pb => pb.name == "Skirt" || pb.name == "SkirtWithJacket").ToArray();
        var failures = new List<string>();
        Require(chains.Length == 2, "Both Chromium skirt simulation controllers are required.");
        var factory = new[] { "UpperLeg_L", "UpperLeg_R" };
        foreach (var pb in chains)
        {
            var expected = pb.name == "Skirt" ? factory : factory.Concat(new[] { "OuterBackForSK", "OuterLForSK", "OuterRForSK" });
            var actual = pb.colliders.Select(c => c ? c.name : "missing").OrderBy(n => n).ToArray();
            if (!actual.SequenceEqual(expected.OrderBy(n => n))) failures.Add($"{pb.name} colliders differ from vendor: {string.Join(", ", actual)}");
        }
        var jacket = FindToggle(avatar.expressionsMenu, "外套");
        set(skirtParameter, 1);
        foreach (float size in new[] { 0f, .5f, 1f })
        foreach (bool jacketOn in new[] { true, false })
        {
            set(parameter, size);
            set(jacket, jacketOn ? 1 : 0);
            tick();
            string expected = jacketOn ? "SkirtWithJacket" : "Skirt";
            string state = string.Join(", ", chains.Select(pb => $"{pb.name} object={pb.gameObject.activeInHierarchy} enabled={pb.enabled} active={pb.isActiveAndEnabled}"));
            report.AppendLine($"Chromium jacket={jacketOn} size={size:F1}: {state}");
            if (chains.Any(pb => pb.isActiveAndEnabled != (pb.name == expected))) failures.Add($"Jacket={jacketOn} size={size:F1}: {state}");
        }
        var bones = new[] { HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
            HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg }.Select(avatar.GetComponent<Animator>().GetBoneTransform).ToArray();
        set(skirtParameter, 1);
        set(parameter, 1);
        tick();
        var chain = chains.Single(pb => pb.name == "Skirt");
        // Cloth guidance can be inserted above the factory joints. Hold only the original
        // pleat chain when comparing SDK motion and retain the leg-guidance solution.
        var simulated = chain.rootTransform.GetComponentsInChildren<Transform>(true)
            .Where(t => t.name.StartsWith("Cr_Skirt", StringComparison.Ordinal)).ToArray();
        var authored = simulated.Select(t => (t.localPosition, t.localRotation)).ToArray();
        var rest = new[] { skirt, body, suit }.Select(skin => new Surface(avatar.transform, skin)).ToArray();
        int fitShape = skirt.sharedMesh.GetBlendShapeIndex(SelestiaChromiumFit.FitShape);
        float fitted = skirt.GetBlendShapeWeight(fitShape);
        skirt.SetBlendShapeWeight(fitShape, 0);
        rest[0].Bake();
        var drape = new SelestiaChromiumDrapeChecks(skirt, rest[0].Vertices, directory, report);
        var slit = new SelestiaChromiumSlitChecks(rest[0].Vertices,
            SelestiaChromiumSlitChecks.Cloth(rest[0].Vertices, skirt.sharedMesh.GetTriangles(0)));
        string export = File.Exists(Path.Combine(directory, "export-triangle-inputs.flag")) ? Path.Combine(directory, "geometry") : null;
        if (export != null)
        {
            Directory.CreateDirectory(export);
            WritePoints(Path.Combine(export, "skirt-stock.f32"), rest[0].Vertices);
            foreach (var part in new[] { ("skirt", skirt), ("body", body) })
            {
                using var indices = new BinaryWriter(File.Create(Path.Combine(export, part.Item1 + ".i32")));
                foreach (var index in part.Item2.sharedMesh.triangles) indices.Write(index);
            }
        }
        CaptureViews(avatar, directory, "stock-rest", wornPieces);
        skirt.SetBlendShapeWeight(fitShape, fitted);
        rest[0].Bake();
        var activeBones = avatar.GetComponentsInChildren<VRCPhysBone>(true)
            .Where(pb => pb.isActiveAndEnabled && (pb == chain || pb.name == "Butt_L" || pb.name == "Butt_R")).ToArray();
        dynamics.EnablePhysics(activeBones, activeBones.SelectMany(pb => pb.colliders));
        for (int frame = 0; frame < 45; frame++) dynamics.Step();
        var origin = avatar.transform.position;
        var beforeShake = simulated.Select(t => t.localRotation).ToArray();
        for (int frame = 0; frame < 30; frame++)
        {
            avatar.transform.position = origin + avatar.transform.right * (.035f * Mathf.Sin(frame * .4f));
            dynamics.Step();
        }
        float motion = simulated.Select((t, i) => Quaternion.Angle(t.localRotation, beforeShake[i])).Max();
        avatar.transform.position = origin;
        for (int frame = 0; frame < 120; frame++) dynamics.Step();
        report.AppendLine($"Chromium SDK skirt simulation: {chain.name}, {activeBones.Length} active chains, {chain.colliders.Count(c => c && c.isActiveAndEnabled)} skirt colliders, moving-root control {motion:F1} degrees");
        if (motion <= 1) failures.Add("The bare skirt simulation did not respond to motion of the root.");
        var restRotations = bones.Select(bone => bone.localRotation).ToArray();
        var pelvis = avatar.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips);
        var pelvisRest = pelvis.localRotation;
        var stand = simulated.Select(t => t.localRotation).ToArray();
        var standOffsets = simulated.Select(t => (t.localPosition, t.localRotation)).ToArray();
        void SetJoints((Vector3 localPosition, Quaternion localRotation)[] offsets)
        {
            for (int i = 0; i < simulated.Length; i++)
                simulated[i].SetLocalPositionAndRotation(offsets[i].localPosition, offsets[i].localRotation);
        }
        void LegPose(float left, float right, float spread = 0, float twist = 0)
        {
            pelvis.localRotation = pelvisRest;
            pelvis.Rotate(avatar.transform.up, twist, Space.World);
            for (int i = 0; i < bones.Length; i++) bones[i].localRotation = restRotations[i];
            var axis = avatar.transform.right;
            bones[0].Rotate(axis, -left, Space.World);
            bones[1].Rotate(axis, -right, Space.World);
            bones[2].Rotate(axis, left, Space.World);
            bones[3].Rotate(axis, right, Space.World);
            for (int i = 0; i < 2; i++)
            {
                float side = Mathf.Sign(avatar.transform.InverseTransformPoint(bones[i].position).x);
                bones[i].Rotate(avatar.transform.forward, side * spread, Space.World);
            }
            dynamics.Step();
        }
        // Hold the evaluated body pose constant between these two bakes. Only the skirt
        // PhysBone joints are reset, so neither the hip slider nor thigh supports can pass
        // this test on behalf of a visually rigid skirt.
        for (int frame = 1; frame <= 72; frame++)
        {
            float phase = 2 * Mathf.PI * frame / 36f;
            float stride = Mathf.Sin(phase);
            avatar.transform.position = origin + avatar.transform.right * (.022f * stride) +
                avatar.transform.up * (.009f * Mathf.Cos(2 * phase));
            LegPose(20 * stride, -20 * stride);
            if (frame % 6 != 0) continue;
            rest[0].Bake();
            var live = rest[0].Vertices;
            var active = simulated.Select(t => (t.localPosition, t.localRotation)).ToArray();
            if (frame == 42) CaptureViews(avatar, directory, "stride-live", wornPieces);
            SetJoints(standOffsets);
            rest[0].Bake();
            drape.MotionFrame(live, rest[0].Vertices, frame, report);
            if (frame == 42) CaptureViews(avatar, directory, "stride-fixed", wornPieces);
            SetJoints(active);
        }
        avatar.transform.position = origin;
        for (int i = 0; i < 120; i++) LegPose(0, 0);
        foreach (var surface in rest) surface.Bake();
        report.AppendLine("Compiled geometry at full hip size: " + string.Join(", ", rest.Select(s =>
            $"{s.Name} y={s.Vertices.Min(p => p.y):F3}..{s.Vertices.Max(p => p.y):F3}")));
        var hipVertices = Enumerable.Range(0, rest[1].Vertices.Length)
            .Where(i => rest[1].Vertices[i].y > .69f && rest[1].Vertices[i].y < .74f).ToArray();
        Require(hipVertices.Length > 10, "No reference hip band on the compiled body.");
        int[] SidePleat(int side) => Enumerable.Range(0, rest[0].Vertices.Length).Where(i =>
        {
            var p = rest[0].Vertices[i];
            return p.y > .69f && p.y < .74f && Mathf.Abs(p.z - .022f) < .035f && p.x * side > .08f && p.x * side < .19f;
        }).ToArray();
        var leftPleat = SidePleat(-1);
        var rightPleat = SidePleat(1);
        Require(leftPleat.Length > 5 && rightPleat.Length > 5, "Missing the skirt's side panels at hip height.");
        float lastWidth = 0;
        float lastSkirtWidth = 0;
        int breaches = 0;
        foreach (float size in new[] { 0f, .25f, .5f, .75f, 1f })
        {
            set(parameter, size);
            foreach (bool worn in new[] { false, true })
            {
                set(skirtParameter, worn ? 1 : 0);
                tick();
                CheckShape(body, SelestiaChromiumFit.SizeShape, 100 * (1 - size));
                CheckShape(suit, SelestiaChromiumFit.SizeShape, 100 * (1 - size));
                CheckShape(skirt, SelestiaChromiumFit.SizeShape, 100 * (1 - size));
                if (body.sharedMesh.GetBlendShapeIndex("Shrink_Hips") >= 0) CheckShape(body, "Shrink_Hips", 0);
                CheckShape(skirt, SelestiaChromiumFit.FitShape, worn ? 100 : 0);
                Require(skirt.gameObject.activeInHierarchy == worn, "The skirt toggle did not change the skirt mesh.");
            }
            foreach (var pose in new[] { ("standing", 0f, 0f, 0f, 0f), ("left raised", 45f, 0f, 0f, 0f),
                ("right raised", 0f, 45f, 0f, 0f), ("seated", 80f, 80f, 0f, 0f),
                ("wide stance", 0f, 0f, 25f, 0f), ("turned stride", 22f, 4f, 22f, 12f) })
            {
                for (int frame = 1; frame <= 60; frame++)
                {
                    float progress = Mathf.Min(frame / 30f, 1);
                    LegPose(pose.Item2 * progress, pose.Item3 * progress, pose.Item4 * progress, pose.Item5 * progress);
                }
                foreach (var surface in rest) surface.Bake();
                float rotation = simulated.Select((t, i) => Quaternion.Angle(t.localRotation, stand[i])).Max();
                report.AppendLine($"Chromium {pose.Item1} peak skirt joint change={rotation:F1} degrees");
                if (pose.Item1 == "standing")
                {
                    slit.Measure(rest[0].Vertices, $"no-coat-{size * 100:0}", report, failures, true);
                    float width = hipVertices.Max(i => rest[1].Vertices[i].x) - hipVertices.Min(i => rest[1].Vertices[i].x);
                    float skirtWidth = rightPleat.Average(i => rest[0].Vertices[i].x) - leftPleat.Average(i => rest[0].Vertices[i].x);
                    report.AppendLine($"Chromium hip size={size:F1} standing width={width * 1000:F1} mm, side pleat span={skirtWidth * 1000:F1} mm");
                    Require(width > lastWidth + .0005f, "Increasing the hip slider did not widen the baked hip band.");
                    Require(skirtWidth > lastSkirtWidth + .0005f, "Increasing the hip slider did not widen the baked skirt.");
                    lastWidth = width;
                    lastSkirtWidth = skirtWidth;
                }
                breaches += CheckClearance(rest, size, pose.Item1, report);
                string sample = $"{size * 100:0}-{pose.Item1}";
                if (export != null)
                {
                    WritePoints(Path.Combine(export, sample + "-body.f32"), rest[1].Vertices);
                    WritePoints(Path.Combine(export, sample + "-live-skirt.f32"), rest[0].Vertices);
                }
                drape.Measure(pose.Item1, size, rest[0].Vertices, report);
                if ((size == 0 || size == 1) && (pose.Item1 == "standing" || pose.Item1 == "wide stance" || pose.Item1 == "turned stride") || size == 1 && pose.Item1 == "seated")
                    CaptureViews(avatar, directory, $"{size * 100:0}-{pose.Item1}", wornPieces);
                if ((size == 0 || size == 1) && pose.Item1 == "standing" || size == 1 && pose.Item1 == "seated")
                {
                    foreach (var view in pose.Item1 == "seated" ? new[] { "side" } : new[] { "side", "rear" })
                    {
                        var direction = view == "side" ? Vector3.right : Vector3.back;
                        var png = SelestiaFaceTrackingPreview.CaptureOutfitDetail(avatar.gameObject,
                            new Vector3(0, .73f, .022f), direction, .225f, detailPieces);
                        File.WriteAllBytes(Path.Combine(directory, $"hip-{size * 100:0}-{pose.Item1}-{view}.png"), png);
                    }
                }
                // Re-bake the identical leg pose with the skirt joints held at their authored
                // offsets. This also covers clients that limit or disable dynamics.
                var resolved = simulated.Select(t => (t.localPosition, t.localRotation)).ToArray();
                for (int i = 0; i < simulated.Length; i++)
                    simulated[i].SetLocalPositionAndRotation(authored[i].localPosition, authored[i].localRotation);
                rest[0].Bake();
                if (export != null) WritePoints(Path.Combine(export, sample + "-fixed-skirt.f32"), rest[0].Vertices);
                int heldBreaches = CheckClearance(rest, size, pose.Item1 + " (skirt dynamics disabled)", report);
                breaches += heldBreaches;
                if (heldBreaches > 0 && (size == 0 || size == 1))
                    CaptureViews(avatar, directory, $"{size * 100:0}-{pose.Item1}-fixed-breach", wornPieces);
                for (int i = 0; i < simulated.Length; i++)
                    simulated[i].SetLocalPositionAndRotation(resolved[i].localPosition, resolved[i].localRotation);
                for (int frame = 29; frame >= -30; frame--)
                {
                    float progress = Mathf.Max(frame / 30f, 0);
                    LegPose(pose.Item2 * progress, pose.Item3 * progress, pose.Item4 * progress, pose.Item5 * progress);
                }
            }
        }
        set(skirtParameter, avatar.expressionParameters.FindParameter(skirtParameter).defaultValue);
        set(jacket, avatar.expressionParameters.FindParameter(jacket).defaultValue);
        tick();
        failures.AddRange(drape.Finish(report));
        slit.Write(Path.Combine(directory, "slit-pose-sweep.csv"));
        Require(breaches == 0, $"Chromium rear/side hip clearance failed at {breaches} projected samples. See validation.txt.");
        Require(failures.Count == 0, "Chromium skirt quality: " + string.Join(" | ", failures.Distinct()));
        report.AppendLine("PASS Chromium compiled hip radial, skirt toggle, graded hip widths and rear/side clearance across six poses and five sizes");
    }

    private static void WritePoints(string path, Vector3[] points)
    {
        using var output = new BinaryWriter(File.Create(path));
        foreach (var p in points) { output.Write(p.x); output.Write(p.y); output.Write(p.z); }
    }

    internal static string FindToggle(VRCExpressionsMenu root, string label)
    {
        var visited = new HashSet<VRCExpressionsMenu>();
        var menus = new Queue<VRCExpressionsMenu>();
        menus.Enqueue(root);
        while (menus.Count > 0)
        {
            var menu = menus.Dequeue();
            if (!visited.Add(menu)) continue;
            foreach (var c in menu.controls)
            {
                if (c.type == Control.ControlType.Toggle && c.name == label &&
                    c.parameter?.name?.StartsWith("SV_Chromium_Part", StringComparison.Ordinal) == true)
                    return c.parameter.name;
                if (c.subMenu) menus.Enqueue(c.subMenu);
            }
        }
        throw new InvalidDataException("Missing Chromium toggle " + label);
    }

    private static IEnumerable<Control> PageControls(VRCExpressionsMenu root)
    {
        var seen = new HashSet<VRCExpressionsMenu>();
        for (var menu = root; menu && seen.Add(menu);)
        {
            foreach (var c in menu.controls) yield return c;
            menu = menu.controls.LastOrDefault(c => c.type == Control.ControlType.SubMenu && c.name == "More")?.subMenu;
        }
    }

    internal static void CaptureViews(VRCAvatarDescriptor avatar, string directory, string tag, Renderer[] pieces)
    {
        foreach (var (label, direction) in new[] { ("front", Vector3.forward), ("front-oblique", new Vector3(.36f, .20f, 1)),
            ("left", Vector3.left), ("right", Vector3.right), ("rear", Vector3.back), ("rear-oblique", new Vector3(.6f, .14f, -1)) })
        {
            var png = SelestiaFaceTrackingPreview.CaptureOutfitDetail(avatar.gameObject, new Vector3(0, .68f, .022f),
                direction.normalized, .215f, pieces);
            File.WriteAllBytes(Path.Combine(directory, $"skirt-{tag}-{label}.png"), png);
        }
    }

    private static void CheckShape(SkinnedMeshRenderer skin, string shape, float expected)
    {
        int index = skin.sharedMesh.GetBlendShapeIndex(shape);
        Require(index >= 0 && Mathf.Abs(skin.GetBlendShapeWeight(index) - expected) < .1f,
            $"{skin.name}.{shape} expected {expected}, got {(index >= 0 ? skin.GetBlendShapeWeight(index).ToString() : "missing")}.");
    }

    // Orthographic depth samples in avatar metres. The skirt is open at its hem, so compare
    // the near panels of the hip region only. Opposite panels seen through an opening cannot
    // occlude the hip from this direction. Skin and bodysuit are checked independently.
    private const int Width = 192;
    private const int Height = 80;
    private const float PixelsPerMetre = 400f;

    private static int CheckClearance(Surface[] surfaces, float size, string pose, StringBuilder report)
    {
        int breaches = 0;
        float closest = float.PositiveInfinity;
        foreach (int angle in new[] { -90, -45, 0, 45, 90 })
        {
            float radians = Mathf.Deg2Rad * angle;
            var direction = new Vector3(Mathf.Sin(radians), 0, -Mathf.Cos(radians));
            var depths = surfaces.Select(s => s.Project(direction)).ToArray();
            for (int s = 1; s < surfaces.Length; s++)
            {
                int covered = 0, failed = 0, worst = -1;
                float min = float.PositiveInfinity;
                for (int i = 0; i < depths[0].Length; i++)
                {
                    if (float.IsNegativeInfinity(depths[0][i]) || float.IsNegativeInfinity(depths[s][i])) continue;
                    covered++;
                    float gap = depths[0][i] - depths[s][i];
                    if (gap < min) { min = gap; worst = i; }
                    if (gap < -.001f) failed++;
                }
                Require(covered > 300, $"Insufficient hip/skirt overlap in {pose} at {angle} degrees.");
                if (failed > 0)
                    report.AppendLine($"BREACH {pose} size={size:F1} view={angle} {surfaces[s].Name} {failed}/{covered} over 1 mm, worst={min * 1000:F1} mm at view x={(worst % Width - Width / 2) / PixelsPerMetre:F3}, y={.60f + worst / Width / PixelsPerMetre:F3}");
                closest = Mathf.Min(closest, min);
                breaches += failed;
            }
        }
        report.AppendLine($"Chromium {pose}, size={size:F1}: five rear/side views, minimum projected skirt gap={closest * 1000:F1} mm, samples penetrating over 1 mm={breaches}");
        return breaches;
    }

    internal sealed class Surface
    {
        private readonly Transform avatar;
        private readonly SkinnedMeshRenderer skin;
        private readonly int[] triangles;
        private readonly Vector3[] restCentres;
        private readonly bool isSkirt;
        public string Name => skin.name;
        public Vector3[] Vertices { get; private set; }

        internal Surface(Transform avatar, SkinnedMeshRenderer skin)
        {
            this.avatar = avatar;
            this.skin = skin;
            isSkirt = skin.name == "Chromium_Skirt";
            Bake();
            triangles = skin.sharedMesh.triangles;
            restCentres = new Vector3[triangles.Length / 3];
            for (int i = 0; i < triangles.Length; i += 3)
                restCentres[i / 3] = (Vertices[triangles[i]] + Vertices[triangles[i + 1]] + Vertices[triangles[i + 2]]) / 3;
        }

        internal void Bake()
        {
            var mesh = new Mesh();
            try
            {
                skin.BakeMesh(mesh, false);
                Vertices = mesh.vertices;
                var toAvatar = avatar.worldToLocalMatrix * skin.transform.localToWorldMatrix;
                for (int i = 0; i < Vertices.Length; i++) Vertices[i] = toAvatar.MultiplyPoint3x4(Vertices[i]);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        internal float[] Project(Vector3 direction)
        {
            var horizontal = new Vector3(-direction.z, 0, direction.x);
            var projected = Vertices.Select(v => new Vector3(
                Vector3.Dot(v, horizontal) * PixelsPerMetre + Width / 2,
                (v.y - .60f) * PixelsPerMetre, Vector3.Dot(v, direction))).ToArray();
            var depth = Enumerable.Repeat(float.NegativeInfinity, Width * Height).ToArray();
            for (int i = 0; i < triangles.Length; i += 3)
            {
                var rest = restCentres[i / 3];
                if (isSkirt)
                {
                    if (rest.y < .63f || rest.y > .79f || Vector3.Dot(rest - new Vector3(0, 0, .022f), direction) < .038f) continue;
                }
                else if (rest.y < .59f || rest.y > .82f) continue;
                Rasterize(projected[triangles[i]], projected[triangles[i + 1]], projected[triangles[i + 2]], depth);
            }
            return depth;
        }
    }

    private static void Rasterize(Vector3 a, Vector3 b, Vector3 c, float[] depth)
    {
        float det = (b.y - c.y) * (a.x - c.x) + (c.x - b.x) * (a.y - c.y);
        if (float.IsNaN(det) || float.IsInfinity(det) || Mathf.Abs(det) < .00001f) return;
        int x0 = Math.Max(0, Mathf.CeilToInt(Math.Min(a.x, Math.Min(b.x, c.x))));
        int x1 = Math.Min(Width - 1, Mathf.FloorToInt(Math.Max(a.x, Math.Max(b.x, c.x))));
        int y0 = Math.Max(0, Mathf.CeilToInt(Math.Min(a.y, Math.Min(b.y, c.y))));
        int y1 = Math.Min(Height - 1, Mathf.FloorToInt(Math.Max(a.y, Math.Max(b.y, c.y))));
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            float u = ((b.y - c.y) * (x - c.x) + (c.x - b.x) * (y - c.y)) / det;
            float v = ((c.y - a.y) * (x - c.x) + (a.x - c.x) * (y - c.y)) / det;
            float w = 1 - u - v;
            if (u < 0 || v < 0 || w < 0) continue;
            int pixel = y * Width + x;
            depth[pixel] = Mathf.Max(depth[pixel], u * a.z + v * b.z + w * c.z);
        }
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
