using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;
using TrackingType = VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType;

// One audit per avatar. A nested check or a subsequent run gets its own report and counters.
internal sealed partial class SelestiaFaceAudit
{
    private readonly StringBuilder report;
    private HashSet<string> invalidVariantTargets;

    internal int Checks { get; private set; }
    internal int Failures { get; private set; }

    internal SelestiaFaceAudit(StringBuilder report = null, bool collectInvalidTargets = false)
    {
        this.report = report ?? new StringBuilder();
        if (collectInvalidTargets) invalidVariantTargets = new HashSet<string>();
    }

    internal void ThrowIfFailed()
    {
        if (Failures != 0)
            throw new InvalidOperationException(string.Join("\n", report.ToString().Split('\n')
                .Where(line => line.StartsWith("FAIL", StringComparison.Ordinal))));
    }

    internal void Check(bool pass, string message)
    {
        Checks++;
        if (!pass) Failures++;
        report.AppendLine((pass ? "PASS " : "FAIL ") + message);
    }

    internal void Require(bool pass, string message)
    {
        Check(pass, message);
        if (!pass) throw new InvalidOperationException(message);
    }

    private void Preview(Rig rig, string sample)
    {
        var previewType = typeof(SelestiaFaceAudit).Assembly.GetType("SelestiaFaceTrackingPreview");
        if (previewType == null) { report.AppendLine("INFO Preview helper absent; skipped " + sample); return; }
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) { report.AppendLine("INFO Graphics disabled; skipped preview " + sample); return; }
        previewType.GetMethod("Render", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Invoke(null, new object[] { rig.Root, "FT_" + sample + ".png" });
        report.AppendLine("PREVIEW FaceTrackingPreview/FT_" + sample + ".png");
    }

    private static string TargetPlayable(SerializedObject data)
    {
        var target = data.FindProperty("playable");
        if (target == null || target.propertyType != SerializedPropertyType.Enum) throw new InvalidOperationException("SDK layer control is missing the playable enum");
        return target.enumNames[target.enumValueIndex];
    }
    private static string Describe(EditorCurveBinding b)
    {
        return b.path + " | " + b.type.Name + " | " + b.propertyName;
    }
    private static bool Resolves(GameObject root, EditorCurveBinding b)
    {
        var transform = string.IsNullOrEmpty(b.path) ? root.transform : root.transform.Find(b.path);
        if (transform == null) return false;
        if (b.type == typeof(SkinnedMeshRenderer) && b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
        {
            var renderer = transform.GetComponent<SkinnedMeshRenderer>();
            return renderer != null && renderer.sharedMesh != null && renderer.sharedMesh.GetBlendShapeIndex(b.propertyName.Substring(11)) >= 0;
        }
        float value;
        return AnimationUtility.GetFloatValue(root, b, out value);
    }

    internal static IEnumerable<AnimatorState> States(AnimatorStateMachine machine)
    {
        foreach (var s in machine.states) yield return s.state;
        foreach (var m in machine.stateMachines)
        foreach (var s in States(m.stateMachine)) yield return s;
    }

    private static IEnumerable<AnimationClip> Clips(AnimatorStateMachine machine)
    {
        return States(machine).SelectMany(s => Clips(s.motion)).Distinct();
    }

    private static IEnumerable<AnimationClip> Clips(Motion motion)
    {
        if (motion is AnimationClip clip) yield return clip;
        if (motion is BlendTree tree)
        foreach (var child in tree.children)
        foreach (var c in Clips(child.motion)) yield return c;
    }

    private sealed class BindingComparer : IEqualityComparer<EditorCurveBinding>
    {
        public bool Equals(EditorCurveBinding a, EditorCurveBinding b)
        {
            return a.path == b.path && a.type == b.type && a.propertyName == b.propertyName;
        }
        public int GetHashCode(EditorCurveBinding b)
        {
            return Describe(b).GetHashCode();
        }
    }

    internal sealed class Rig : IDisposable
    {
        private readonly SelestiaFaceAudit audit;
        public readonly GameObject Root;
        public TrackingType EyeTracking { get; private set; } = TrackingType.Tracking;
        public TrackingType MouthTracking { get; private set; } = TrackingType.Tracking;
        private readonly VRCExpressionParameters expressions;
        private readonly bool localByDefault;
        private readonly Dictionary<string, AnimatorControllerParameter> parameters;
        private readonly Dictionary<string, ControllerRig> controllers = new Dictionary<string, ControllerRig>();
        private readonly Dictionary<string, float> nativeSetWeights = new();
        private bool isLocal;
        private PlayableGraph graph;
        private AvatarMask implicitFxMask;
        private sealed class WeightBlend
        {
            public float Start, Target, Duration, Elapsed;
        }
        private sealed class ControllerRig
        {
            public AnimatorControllerPlayable Playable;
            public int Count;
            public string[] Names;
            public AnimatorControllerLayer[] Layers;
            public int[] CallbackLayers;
            public Dictionary<string, AnimatorControllerParameter> Parameters;
            public readonly Dictionary<(int, int), AnimatorState> States = new();
            public readonly Dictionary<int, int> ActiveStates = new Dictionary<int, int>();
            public readonly Dictionary<int, WeightBlend> Blends = new Dictionary<int, WeightBlend>();
        }

        internal Rig(SelestiaFaceAudit audit, GameObject source, AnimatorController fx, VRCExpressionParameters parameterAsset, string label,
            bool local = true)
        {
            this.audit = audit;
            Root = Object.Instantiate(source); Root.name = label;
            Root.hideFlags = HideFlags.HideAndDontSave;
            Root.transform.position = new Vector3(100, 0, 0);
            expressions = parameterAsset;
            localByDefault = local;
            var animator = Root.GetComponent<Animator>();
            animator.runtimeAnimatorController = null;
            animator.applyRootMotion = false; animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            graph = PlayableGraph.Create(label); graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var primary = AddController("FX", fx);
            var descriptor = source.GetComponent<VRCAvatarDescriptor>();
            if (descriptor.enableFaceTracking)
                foreach (var set in descriptor.faceTrackingBlendshapesSetList) nativeSetWeights[set.setName] = set.setWeight;
            var additiveLayer = descriptor.baseAnimationLayers.FirstOrDefault(l => l.type == VRCAvatarDescriptor.AnimLayerType.Additive);
            var additive = additiveLayer.animatorController as AnimatorController;
            var output = AnimationPlayableOutput.Create(graph, "Avatar FX and Additive", animator);
            if (additive == null) output.SetSourcePlayable(primary.Playable);
            else
            {
                var additional = AddController("Additive", additive);
                var mixer = AnimationLayerMixerPlayable.Create(graph, 2);
                graph.Connect(additional.Playable, 0, mixer, 0);
                graph.Connect(primary.Playable, 0, mixer, 1);
                mixer.SetInputWeight(0, 1f);
                mixer.SetInputWeight(1, 1f);
                mixer.SetLayerAdditive(0, true);
                if (additiveLayer.mask != null) mixer.SetLayerMaskFromAvatarMask(0, additiveLayer.mask);

                // VRChat applies FX after Additive. Its implicit FX mask leaves
                // humanoid muscles to the preceding playables.
                var fxMask = fx.layers[0].avatarMask;
                if (fxMask == null)
                {
                    implicitFxMask = new AvatarMask();
                    for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
                        implicitFxMask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, false);
                    implicitFxMask.AddTransformPath(Root.transform, true);
                    fxMask = implicitFxMask;
                }
                mixer.SetLayerMaskFromAvatarMask(1, fxMask);
                output.SetSourcePlayable(mixer);
            }
            parameters = controllers.Values.SelectMany(c => c.Parameters.Values).GroupBy(p => p.name).ToDictionary(g => g.Key, g => g.First());
            graph.Play(); Reset(); Tick();
        }

        private ControllerRig AddController(string name, AnimatorController controller)
        {
            var layers = controller.layers;
            var rig = new ControllerRig {
                Playable = AnimatorControllerPlayable.Create(graph, controller),
                Count = layers.Length,
                Names = layers.Select(l => l.name).ToArray(),
                Layers = layers,
                CallbackLayers = layers.Select((l, i) => new { Layer = l, Index = i })
                    .Where(x => SelestiaFaceAudit.States(x.Layer.stateMachine).Any(s => s.behaviours.Any(b =>
                        b is VRCAnimatorLayerControl || b is VRCAnimatorTrackingControl || b is VRCAnimatorFaceTrackingBlendshapesSet ||
                        (b is VRCAvatarParameterDriver driver && SimulatedDriver(x.Layer.name, driver)))))
                    .Select(x => x.Index).ToArray(),
                Parameters = controller.parameters.ToDictionary(p => p.name)
            };
            for (int i = 0; i < layers.Length; i++) IndexStates(rig, i, layers[i].stateMachine, layers[i].name);
            controllers[name] = rig;
            return rig;
        }

        private void IndexStates(ControllerRig rig, int layer, AnimatorStateMachine machine, string path)
        {
            foreach (var s in machine.states) rig.States[(layer, Animator.StringToHash(path + "." + s.state.name))] = s.state;
            foreach (var m in machine.stateMachines) IndexStates(rig, layer, m.stateMachine, path + "." + m.stateMachine.name);
        }

        private static int ProbeIndex(ControllerRig rig, string name)
        {
            int first = Array.IndexOf(rig.Names, name);
            if (first < 0) throw new InvalidOperationException("Missing sampled layer " + name);
            return Array.LastIndexOf(rig.Names, name) == first ? first : Array.IndexOf(rig.Layers, FaceLayer(rig.Layers, name));
        }

        private static bool SimulatedDriver(string layer, VRCAvatarParameterDriver driver) =>
            layer == "Face Tracking Logic" || layer == "Tracking State Router" || driver.parameters.Any(p =>
                p.name?.StartsWith("__FTInternal/Router/", StringComparison.Ordinal) == true ||
                p.name == "FT/EyeTrackingBlend" || p.name == "FT/MouthTrackingBlend") ||
            layer == "Flight command reset" ||
            layer == SelestiaDynamicExpressionSetup.MouthTimingLayer ||
            layer.StartsWith(SelestiaDynamicExpressionSetup.GestureLayerPrefix, StringComparison.Ordinal) ||
            layer.StartsWith("DE-", StringComparison.Ordinal);

        public void Reset()
        {
            foreach (var rig in controllers.Values)
            {
                foreach (var input in rig.Parameters.Values)
                {
                    if (rig.Playable.IsParameterControlledByCurve(input.name)) continue;
                    switch (input.type)
                    {
                        case AnimatorControllerParameterType.Bool: rig.Playable.SetBool(input.name, input.defaultBool); break;
                        case AnimatorControllerParameterType.Int: rig.Playable.SetInteger(input.name, input.defaultInt); break;
                        case AnimatorControllerParameterType.Float: rig.Playable.SetFloat(input.name, input.defaultFloat); break;
                        case AnimatorControllerParameterType.Trigger: rig.Playable.ResetTrigger(input.name); break;
                    }
                }
                AnimatorBuildUtility.ApplyDefaults(rig.Playable, expressions, rig.Parameters);
            }
            Bool("IsLocal", localByDefault);
            // These regressions exercise the gesture and contact expressions with both tracking toggles off.
            Bool("FT/EyeTrackingEnabled", false);
            Bool("FT/MouthTrackingEnabled", false);
            Tick();
        }

        private void SetInput(string name, float value)
        {
            foreach (var rig in controllers.Values)
                if (rig.Parameters.TryGetValue(name, out var parameter))
                    AnimatorBuildUtility.SetInput(rig.Playable, parameter, value);
        }

        public void Bool(string name, bool value)
        {
            if (name == "IsLocal") isLocal = value;
            SetInput(name, value ? 1f : 0f);
        }

        public void Int(string name, int value) => SetInput(name, value);
        public void Float(string name, float value) => SetInput(name, value);

        public int FxInt(string name) => controllers["FX"].Playable.GetInteger(name);
        public bool FxBool(string name) => controllers["FX"].Playable.GetBool(name);
        public float FxFloat(string name) => controllers["FX"].Playable.GetFloat(name);
        public float NativeSetWeight(string name) => nativeSetWeights[name];

        // Pass only values the expression asset actually exposes for synchronization.
        public void CopyFaceParametersTo(Rig viewer)
        {
            var fx = controllers["FX"].Playable;
            foreach (var p in expressions.parameters.Where(p => p != null && p.networkSynced))
            {
                if (p.name.StartsWith("DE-", StringComparison.Ordinal) || p.name == SelestiaResceryModule.DynamicEnabled ||
                    p.name == EyeTrackingSwitch || p.name == MouthTrackingSwitch || p.name == "FT/VisemesEnabled")
                    viewer.Bool(p.name, fx.GetBool(p.name));
                else if (p.name == SelestiaDynamicExpressionSetup.LeftGesture || p.name == SelestiaDynamicExpressionSetup.RightGesture ||
                    p.name == "FT/ExpressionMode")
                    viewer.Int(p.name, fx.GetInteger(p.name));
                else if (p.name == SelestiaDynamicExpressionSetup.AcceptedMouth)
                    viewer.Float(p.name, Mathf.Round(Mathf.Clamp01(fx.GetFloat(p.name)) * 255f) / 255f);
            }
        }
        public float LayerWeight(string playable, string layer)
        {
            var controller = controllers[playable];
            return controller.Playable.GetLayerWeight(ProbeIndex(controller, layer));
        }

        public string LayerState(string playable, string layer)
        {
            var controller = controllers[playable];
            int index = ProbeIndex(controller, layer);
            int hash = controller.Playable.GetCurrentAnimatorStateInfo(index).fullPathHash;
            return controller.States.TryGetValue((index, hash), out var state) ? state.name : $"Unknown state {hash}";
        }

        public float LayerTime(string playable, string layer)
        {
            var controller = controllers[playable];
            return controller.Playable.GetCurrentAnimatorStateInfo(ProbeIndex(controller, layer)).normalizedTime;
        }

        public float Shape(string name)
        {
            var renderer = Root.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
            int index = renderer.sharedMesh.GetBlendShapeIndex(name);
            if (index < 0) throw new InvalidOperationException("Missing validation morph " + name);
            return renderer.GetBlendShapeWeight(index);
        }

        public (float min, float max) FistClosure()
        {
            var renderer = Root.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
            var indices = FistShapeIndices(renderer.sharedMesh);
            return (indices.Min(renderer.GetBlendShapeWeight), indices.Max(i => Mathf.Abs(renderer.GetBlendShapeWeight(i))));
        }
        public void Tick(int frames = 36)
        {
            for (int frame = 0; frame < frames; frame++)
            {
                graph.Evaluate(1f / 60f);
                foreach (var rig in controllers.Values)
                foreach (int layer in rig.CallbackLayers)
                {
                    int hash = rig.Playable.IsInTransition(layer) ? rig.Playable.GetNextAnimatorStateInfo(layer).fullPathHash : rig.Playable.GetCurrentAnimatorStateInfo(layer).fullPathHash;
                    if (hash == 0 || rig.ActiveStates.TryGetValue(layer, out int previous) && previous == hash) continue;
                    rig.ActiveStates[layer] = hash;
                    if (rig.States.TryGetValue((layer, hash), out var state))
                    {
                        foreach (var control in state.behaviours.OfType<VRCAnimatorFaceTrackingBlendshapesSet>())
                        foreach (var set in control.blendSets)
                            if (set.type == VRC.SDKBase.VRC_AnimatorFaceTrackingBlendshapesSet.SourceType.Value)
                                nativeSetWeights[set.blendshapesSetName] = set.weight;
                        foreach (var control in state.behaviours.OfType<VRCAnimatorTrackingControl>())
                        {
                            if (control.trackingEyes != TrackingType.NoChange) EyeTracking = control.trackingEyes;
                            if (control.trackingMouth != TrackingType.NoChange) MouthTracking = control.trackingMouth;
                        }
                        SimulateLayerControls(state);
                        SimulateDrivers(state, rig.Names[layer]);
                    }
                }
                foreach (var rig in controllers.Values)
                foreach (var item in rig.Blends)
                {
                    item.Value.Elapsed += 1f / 60f;
                    float t = item.Value.Duration <= 0 ? 1 : Mathf.Clamp01(item.Value.Elapsed / item.Value.Duration);
                    rig.Playable.SetLayerWeight(item.Key, Mathf.Lerp(item.Value.Start, item.Value.Target, t));
                }
            }
        }

        private void SimulateLayerControls(AnimatorState state)
        {
            foreach (var b in state.behaviours.Where(b => b != null && b.GetType().Name == "VRCAnimatorLayerControl"))
            {
                var data = new SerializedObject(b);
                string playableName = TargetPlayable(data);
                if (!controllers.TryGetValue(playableName, out var target)) throw new InvalidOperationException("Unsimulated layer-control target playable " + playableName);
                int layer = data.FindProperty("layer").intValue;
                if (layer <= 0 || layer >= target.Count)
                {
                    string message = state.name + ": invalid " + playableName + " layer-control target " + layer;
                    if (audit.invalidVariantTargets == null) throw new InvalidOperationException(message);
                    if (audit.invalidVariantTargets.Add(message)) audit.Check(false, message);
                    continue;
                }
                target.Blends[layer] = new WeightBlend { Start = target.Playable.GetLayerWeight(layer), Target = data.FindProperty("goalWeight").floatValue, Duration = data.FindProperty("blendDuration").floatValue, Elapsed = 0 };
            }
        }

        private void SimulateDrivers(AnimatorState state, string layer)
        {
            foreach (var driver in state.behaviours.OfType<VRCAvatarParameterDriver>())
            {
                if (!SimulatedDriver(layer, driver) || driver.localOnly && !isLocal) continue;
                foreach (var operation in driver.parameters)
                {
                    if (operation.type == VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType.Copy && !operation.convertRange &&
                        parameters[operation.source].type == parameters[operation.name].type)
                    {
                        var input = controllers["FX"].Playable;
                        if (parameters[operation.name].type == AnimatorControllerParameterType.Int) Int(operation.name, input.GetInteger(operation.source));
                        else if (parameters[operation.name].type == AnimatorControllerParameterType.Float) Float(operation.name, input.GetFloat(operation.source));
                        else if (parameters[operation.name].type == AnimatorControllerParameterType.Bool) Bool(operation.name, input.GetBool(operation.source));
                        else throw new InvalidOperationException("Unsupported rescery parameter copy in " + state.name);
                        continue;
                    }
                    if (operation.type != VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType.Set)
                        throw new InvalidOperationException("Unsupported rescery driver operation in " + state.name);
                    if (!parameters.TryGetValue(operation.name, out var parameter)) continue;
                    switch (parameter.type)
                    {
                        case AnimatorControllerParameterType.Bool: Bool(operation.name, operation.value != 0f); break;
                        case AnimatorControllerParameterType.Int: Int(operation.name, (int)operation.value); break;
                        case AnimatorControllerParameterType.Float: Float(operation.name, operation.value); break;
                    }
                }
            }
        }

        public void Dispose()
        {
            if (graph.IsValid()) graph.Destroy();
            if (implicitFxMask != null) Object.DestroyImmediate(implicitFxMask);
            if (Root != null) Object.DestroyImmediate(Root);
        }
    }
}
