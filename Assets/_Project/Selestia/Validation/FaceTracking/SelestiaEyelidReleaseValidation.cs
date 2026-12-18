using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;
using static SelestiaFaceAudit;

public static partial class SelestiaFaceTrackingValidation
{
    [MenuItem("Selestia/Validate Twenty Eyelid Releases")]
    public static void RunTwentyEyelidReleases()
    {
        Debug.Log(ProbeEyelidRelease("Original", true));
    }

    // The regular face suite covers selector handoffs. Run the longer geometric check on a specific variant.
    public static string ProbeEyelidRelease(string key, bool compiled, int rounds = 20)
    {
        if (rounds < 1 || rounds > 20) throw new ArgumentOutOfRangeException(nameof(rounds));
        var report = new StringBuilder();
        var audit = new SelestiaFaceAudit(report, collectInvalidTargets: true);
        var scene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.ScenePath(key));
        try
        {
            var avatar = SelestiaOutfitVariants.Avatar(scene);
            if (compiled)
            {
                avatar = Object.Instantiate(avatar, new InstantiateParameters { scene = scene });
                AvatarPreviewBuild.RequireCompiled(avatar);
            }
            var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
            var fx = (AnimatorController)descriptor.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
            if (compiled) AuditEyelidDefaults(audit, fx);
            using (var rig = new Rig(audit, avatar, fx, descriptor.expressionParameters, "Eyelid release regression"))
            {
                audit.TestDeselectedHand(rig, key);
                TestRepeatedEyelidRelease(audit, rig, compiled, rounds);
            }
            report.AppendLine($"{key} {(compiled ? "NDMF" : "source")}: {audit.Checks} checks, {audit.Failures} failures");
            if (audit.Failures != 0) throw new InvalidOperationException(report.ToString());
            return report.ToString();
        }
        catch (Exception ex)
        {
            if (ex.Message == report.ToString()) throw;
            throw new InvalidOperationException(report + ex.Message, ex);
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    private static void AuditEyelidDefaults(SelestiaFaceAudit audit, AnimatorController fx)
    {
        var fxLayers = fx.layers;
        var face = FaceLayer(fxLayers, SelestiaDynamicExpressionSetup.ExpressionLayer);
        var fist = FaceLayer(fxLayers, "DE-Fist Motion");
        audit.Check(face.stateMachine.defaultState.transitions.Any(t => t.destinationState?.name == OpenHandFace) &&
            fist.stateMachine.defaultState.transitions.Any(t => t.destinationState?.name == "Empty空"),
            "Enabling dynamic expressions enters the resting smile with the fist overlay released");
        foreach (var name in new[] { SelestiaHairSetup.SelectionLayer, "Flight command reset", "Wear full outfit", "Outfit pose priority" })
        {
            var layers = fx.layers.Where(l => l.name == name).ToArray();
            int remaining = layers.Sum(l => States(l.stateMachine).Count(s => !s.writeDefaultValues && !s.motion));
            audit.Check(remaining == 0, $"{name}: {layers.Length} installed layers, {remaining} Write Defaults Off null motions");
        }
    }

    private static void TestRepeatedEyelidRelease(SelestiaFaceAudit audit, Rig rig, bool compiled, int rounds)
    {
        rig.Reset();
        rig.Int("TrackingType", 3);
        rig.Float("GestureLeftWeight", 1f);
        rig.Int("GestureLeft", 1);
        SelectFaceHand(rig, "DE-L C");
        rig.Tick(60);
        using (var lids = new EyelidAperture(rig.Root))
        {
            Vector2 fist = lids.Sample();
            // Reference the working release of the gesture while keeping its selector on.
            rig.Int("GestureLeft", 0);
            var baseline = MeasureSmileCycle(audit, rig, lids);
            audit.Require(baseline.peak.x - fist.x > .25f && baseline.peak.y - fist.y > .25f,
                $"Reference smile visibly opens both lids from fist L/R={fist.ToString("F3")} to sampled maximum {baseline.peak.ToString("F3")}");
            var ui = rig.Root.transform.Find(ExpressionUiAim);
            for (int i = 0; i < rounds; i++)
            {
                SelectFaceHand(rig, "DE-L C");
                rig.Int("GestureLeft", 1);
                rig.Tick(60);
                audit.Require(rig.FistClosure().min > 80f, $"Round {i + 1} starts with a closed fist");
                bool show = i % 2 == 0;
                if (compiled) TestFlightCommandDuringFist(audit, rig);
                else rig.Bool(LocalExpressionUi, show);
                SelectFaceHand(rig, null);
                var sample = MeasureSmileCycle(audit, rig, lids);
                if (!compiled) audit.Check(ui && ui.gameObject.activeInHierarchy == show, $"Round {i + 1} observed expression indicator active={show}");
                float shapeError = sample.weights.Zip(baseline.weights, (a, b) => Mathf.Abs(a - b)).Max();
                Vector2 phaseError = sample.atPhase - baseline.atPhase;
                Vector2 peakError = sample.peak - baseline.peak;
                audit.Check(Mathf.Abs(phaseError.x) <= .035f && Mathf.Abs(phaseError.y) <= .035f &&
                    Mathf.Abs(peakError.x) <= .035f && Mathf.Abs(peakError.y) <= .035f && shapeError <= 2f,
                    $"Round {i + 1}: fixed-phase aperture L/R={sample.atPhase.ToString("F3")}, " +
                    $"sampled maximum L/R={sample.peak.ToString("F3")}, max eyelid weight difference={shapeError:F2}");
            }
        }
    }

    private static void TestFlightCommandDuringFist(SelestiaFaceAudit audit, Rig rig)
    {
        const string layer = "Flight command reset";
        rig.Int(ModularFlightModule.Mode, 0);
        rig.Bool(ModularFlightModule.Cruise, true);
        rig.Int(ModularFlightModule.Height, 1);
        bool entered = false;
        for (int frame = 0; frame < 12; frame++)
        {
            rig.Tick(1);
            entered |= rig.LayerState("FX", layer) == "Clear commands";
        }
        audit.Check(entered && rig.LayerState("FX", layer) == "Await input" &&
            !rig.FxBool(ModularFlightModule.Cruise) && rig.FxInt(ModularFlightModule.Height) == 0 &&
            rig.FistClosure().min > 80f, "Grounded flight cleared cruise and height while the selected fist stayed closed");
    }

    private static (Vector2 atPhase, Vector2 peak, float[] weights) MeasureSmileCycle(SelestiaFaceAudit audit, Rig rig, EyelidAperture lids)
    {
        const string face = SelestiaDynamicExpressionSetup.ExpressionLayer;
        for (int frame = 0; frame < 120 && !ReleasedBothFistLayers(rig); frame++) rig.Tick(1);
        audit.Require(ReleasedBothFistLayers(rig), "The smile and both released fist layers became active within two seconds");
        float start = Mathf.Floor(rig.LayerTime("FX", face)) + .125f;
        if (rig.LayerTime("FX", face) > start) start += 1f;
        Vector2 atPhase = default;
        Vector2 peak = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        float[] weights = null;
        int frames = 0;
        for (int sample = 0; sample < 32; sample++)
        {
            float phase = start + sample / 32f;
            while (rig.LayerTime("FX", face) < phase && frames++ < 1100) rig.Tick(1);
            if (frames >= 1100 || !ReleasedBothFistLayers(rig))
                throw new InvalidOperationException($"Smile interrupted before sample {sample} at normalized time {phase:F3}");
            Vector2 aperture = lids.Sample();
            peak = Vector2.Max(peak, aperture);
            if (sample != 0) continue;
            atPhase = aperture;
            weights = lids.Weights();
        }
        return (atPhase, peak, weights);
    }

    private sealed class EyelidAperture : IDisposable
    {
        private readonly SkinnedMeshRenderer body;
        private readonly Transform head;
        private readonly Matrix4x4 referenceHeadToAvatar;
        private readonly Mesh baked = new Mesh();
        private readonly List<Vector3> vertices = new List<Vector3>();
        private readonly int[] shapes;
        private readonly (int upper, int lower, Vector3 closed, Vector3 travel)[] eyes;

        public EyelidAperture(GameObject avatar)
        {
            body = avatar.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
            head = avatar.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            referenceHeadToAvatar = avatar.transform.worldToLocalMatrix * head.localToWorldMatrix;
            var eyeLook = avatar.GetComponent<VRCAvatarDescriptor>().customEyeLookSettings;
            float left = avatar.transform.InverseTransformPoint(eyeLook.leftEye.position).x;
            float right = avatar.transform.InverseTransformPoint(eyeLook.rightEye.position).x;
            float middle = (left + right) * .5f;
            float leftSign = Mathf.Sign(left - right);
            var mesh = body.sharedMesh;
            var eyelidPrefixes = new[] { "eye_close", "eye_open", "eye_joy", "eye_jito", "eye_doya", "eye_happy", "eye_under_up", "EyeClosed", "EyeSquint" };
            shapes = Enumerable.Range(0, mesh.blendShapeCount).Where(i =>
            {
                string name = mesh.GetBlendShapeName(i);
                return eyelidPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)) || name == "vrc.blink (3.0)";
            }).ToArray();
            var close = FistShapeIndices(mesh);
            var saved = Enumerable.Range(0, mesh.blendShapeCount).Select(body.GetBlendShapeWeight).ToArray();
            try
            {
                for (int i = 0; i < saved.Length; i++) if (saved[i] != 0) body.SetBlendShapeWeight(i, 0f);
                var open = BakeInHeadSpace();
                foreach (int index in close) body.SetBlendShapeWeight(index, 100f);
                var shut = BakeInHeadSpace();
                eyes = new[] { FindLidPair(open, shut, middle, leftSign), FindLidPair(open, shut, middle, -leftSign) };
            }
            catch
            {
                Object.DestroyImmediate(baked);
                throw;
            }
            finally
            {
                for (int i = 0; i < saved.Length; i++) if (saved[i] != 0 || close.Contains(i)) body.SetBlendShapeWeight(i, saved[i]);
            }
        }

        private Matrix4x4 HeadSpace => referenceHeadToAvatar * head.worldToLocalMatrix * body.localToWorldMatrix;

        private Vector3[] BakeInHeadSpace()
        {
            body.BakeMesh(baked);
            var points = baked.vertices;
            var transform = HeadSpace;
            for (int i = 0; i < points.Length; i++) points[i] = transform.MultiplyPoint3x4(points[i]);
            return points;
        }

        // Select a moving upper lid and its opposing lower lid on each side of the face.
        // The largest vertical closing travel identifies the upper lid, even after mesh reindexing.
        private static (int upper, int lower, Vector3 closed, Vector3 travel) FindLidPair(Vector3[] open, Vector3[] shut, float middle, float side)
        {
            int upper = -1, lower = -1;
            float travel = 0f;
            for (int i = 0; i < open.Length; i++)
            {
                float down = open[i].y - shut[i].y;
                if ((open[i].x - middle) * side <= 0f || down <= travel) continue;
                upper = i;
                travel = down;
            }
            if (upper < 0) throw new InvalidOperationException("Could not identify a moving upper lid on side " + side);
            float closest = float.PositiveInfinity;
            for (int i = 0; i < open.Length; i++)
            {
                if ((open[i].x - middle) * side <= 0f || open[upper].y - open[i].y < travel * .65f) continue;
                float distance = (shut[upper] - shut[i]).sqrMagnitude;
                if (distance >= closest) continue;
                lower = i;
                closest = distance;
            }
            if (lower < 0 || closest > travel * travel * .36f)
                throw new InvalidOperationException("Could not calibrate the opposing lid vertices on side " + side);
            var gap = shut[upper] - shut[lower];
            return (upper, lower, gap, open[upper] - open[lower] - gap);
        }

        public Vector2 Sample()
        {
            body.BakeMesh(baked);
            baked.GetVertices(vertices);
            Matrix4x4 transform = HeadSpace;
            float Opening(int side)
            {
                var eye = eyes[side];
                Vector3 gap = transform.MultiplyVector(vertices[eye.upper] - vertices[eye.lower]);
                return Vector3.Dot(gap - eye.closed, eye.travel) / eye.travel.sqrMagnitude;
            }
            return new Vector2(Opening(0), Opening(1));
        }

        public float[] Weights() => shapes.Select(body.GetBlendShapeWeight).ToArray();
        public void Dispose() => Object.DestroyImmediate(baked);
    }
}
