using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using nadena.dev.ndmf;
using UnityEditor.SceneManagement;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using TrackingType = VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType;
using static SelestiaFaceAudit;

public static partial class SelestiaFaceTrackingValidation
{
    public static void VerifyStandaloneExpressions(VRCAvatarDescriptor avatar) =>
        new SelestiaFaceAudit().VerifyStandaloneExpressions(avatar);

    [MenuItem("Selestia/Validate Dynamic Expressions")]
    public static void RunResceryIntegrationChecks()
    {
        ValidateAvatar();
        ValidateFreshResceryBuild();
        SelestiaNativeControllerEditChecks.Verify();
        SelestiaNocturneValidation.Validate();
        SelestiaFlightChecks.Verify();
        Debug.Log("SELESTIA_RESCERY_INTEGRATION_PASS");
    }

    // Start with the tracked controllers and menu from before rescery was installed. Existing
    // release scenes also exercise the independent migration path when the variant suite runs.
    [MenuItem("Selestia/Validate Fresh Dynamic Expression Module")]
    public static void ValidateFreshResceryBuild()
    {
        var audit = new SelestiaFaceAudit();
        var scene = default(UnityEngine.SceneManagement.Scene);
        try
        {
            scene = EditorSceneManager.OpenPreviewScene(SelestiaWardrobe.ScenePath);
            var avatar = SelestiaOutfitVariants.Avatar(scene).GetComponent<VRCAvatarDescriptor>();
            var slots = avatar.baseAnimationLayers;
            int fxIndex = Array.FindIndex(slots, layer => layer.type == VRCAvatarDescriptor.AnimLayerType.FX);
            slots[fxIndex].animatorController = AssetDatabase.LoadAssetAtPath<AnimatorController>(SelestiaWardrobe.Folder + "/SELESTIA_Wardrobe_FX.controller");
            audit.Require(slots[fxIndex].animatorController != null, "Fresh fixture has the wardrobe FX controller");
            int additiveIndex = Array.FindIndex(slots, layer => layer.type == VRCAvatarDescriptor.AnimLayerType.Additive);
            slots[additiveIndex].isDefault = true;
            slots[additiveIndex].animatorController = null;
            avatar.baseAnimationLayers = slots;
            avatar.expressionsMenu = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(SelestiaWardrobe.Folder + "/Selestia_Wardrobe_Menu.asset");
            avatar.expressionParameters = AssetDatabase.LoadAssetAtPath<VRCExpressionParameters>(SelestiaWardrobe.Folder + "/Selestia_Wardrobe_Parameters.asset");
            var existing = avatar.transform.Find(SelestiaDynamicExpressionSetup.EffectsName);
            if (existing) UnityEngine.Object.DestroyImmediate(existing.gameObject);
            var fxSource = SelestiaDynamicExpressionSetup.VendorFx();
            var eyeSource = SelestiaDynamicExpressionSetup.VendorAdditive();
            SelestiaDynamicExpressionSetup.AttachTo(avatar, recordUndo: false);
            SelestiaDynamicExpressionSetup.AttachTo(avatar, recordUndo: false);
            var effects = avatar.transform.Find(SelestiaDynamicExpressionSetup.EffectsName);
            audit.Require(HasResceryModule(avatar) && effects.GetComponents<nadena.dev.modular_avatar.core.ModularAvatarMergeAnimator>().Length == 2,
                "Repeating the installer keeps one purchased FX and one Additive merge");
            foreach (string anchor in new[] { "Head", "Breast_L.001", "Breast_R.001" })
            {
                var constraint = effects.Find($"Constraint({anchor})").GetComponent<ParentConstraint>();
                audit.Require(constraint.GetSource(0).sourceTransform.name == anchor, "Fresh installation reconnects " + anchor);
            }
            audit.Require(!HasRescery((AnimatorController)slots.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController) &&
                SelestiaMainMenus.FindDynamic(avatar.expressionsMenu) == null &&
                avatar.expressionParameters.FindParameter(SelestiaDynamicExpressionSetup.LeftGesture) == null,
                "Fresh fixture has no preinstalled rescery layers, menu or gesture parameters");
            var sources = new UnityEngine.Object[] { fxSource, eyeSource, avatar.expressionsMenu, avatar.expressionParameters }
                .Concat(slots.Where(l => l.animatorController).Select(l => (UnityEngine.Object)l.animatorController)).Distinct().ToArray();
            var hashes = sources.ToDictionary(asset => asset, asset => AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(asset)));
            var dirtyCounts = sources.SelectMany(asset => AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(asset)))
                .Where(asset => asset).Distinct().ToDictionary(asset => asset, EditorUtility.GetDirtyCount);
            var built = UnityEngine.Object.Instantiate(avatar.gameObject, new InstantiateParameters { scene = scene });
            try
            {
                AvatarPreviewBuild.RequireCompiled(built);
                var descriptor = built.GetComponent<VRCAvatarDescriptor>();
                var fx = (AnimatorController)descriptor.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
                audit.AuditDynamicAssembly(descriptor, fx, "Fresh build");
                audit.Require(AllExpressionControls(descriptor.expressionsMenu, new HashSet<VRCExpressionsMenu>()).Any(c => c.parameter?.name == LocalExpressionUi),
                    "Fresh build installs the local UI control");
                audit.Require(descriptor.expressionParameters.FindParameter(SelestiaDynamicExpressionSetup.LeftGesture)?.GetBitWidthByType() == 3,
                    "Fresh build installs the three-bit gesture parameter");
                using (var rig = new Rig(audit, built, fx, descriptor.expressionParameters, "Fresh rescery module")) audit.TestDynamicExpressions(rig, "Fresh build");
                TestRemoteHandoff(audit, descriptor, fx);
            }
            finally { UnityEngine.Object.DestroyImmediate(built); }
            ValidateMergedLayerOrigins(audit, avatar, scene);
            ValidateMissingLayerTargets(audit);
            foreach (var asset in sources)
                audit.Check(hashes[asset] == AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(asset)),
                    "Fresh build leaves source asset intact: " + asset.name);
            var dirtyAssets = dirtyCounts.Where(pair => EditorUtility.GetDirtyCount(pair.Key) != pair.Value).Select(pair => pair.Key.name).ToArray();
            audit.Check(dirtyAssets.Length == 0, "Fresh build leaves authored controller states and behaviours intact: " + string.Join(", ", dirtyAssets));
            audit.ThrowIfFailed();
            Debug.Log("SELESTIA_FRESH_RESCERY_PASS checks=" + audit.Checks);
        }
        finally
        {
            if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    [MenuItem("Selestia/Validate Original With Independent Face Layers")]
    public static void ValidateIndependentVariantLayers()
    {
        var scene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.ScenePath("Original"));
        try
        {
            var source = SelestiaOutfitVariants.Avatar(scene).GetComponent<VRCAvatarDescriptor>();
            ValidateMergedLayerOrigins(new SelestiaFaceAudit(), source, scene, validateCover: true);
        }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }

    private static void ValidateMergedLayerOrigins(SelestiaFaceAudit audit, VRCAvatarDescriptor source,
        UnityEngine.SceneManagement.Scene scene, bool validateCover = false)
    {
        const string marker = "Independent MA state";
        // ValidateAndCover also checks prefab provenance. Its caller owns a private preview scene.
        var instance = validateCover ? source.gameObject : UnityEngine.Object.Instantiate(source.gameObject, new InstantiateParameters { scene = scene });
        var inputs = new List<UnityEngine.Object>();
        try
        {
            var avatar = instance.GetComponent<VRCAvatarDescriptor>();
            AnimatorController Playable(VRCAvatarDescriptor.AnimLayerType type) =>
                (AnimatorController)avatar.baseAnimationLayers.Single(slot => slot.type == type).animatorController;
            void AddMerge(VRCAvatarDescriptor.AnimLayerType type, string[] names, int target)
            {
                var node = new GameObject("Independent " + type);
                node.transform.SetParent(avatar.transform, false);
                var controller = new AnimatorController { name = node.name };
                inputs.Add(controller);
                var layers = names.Select(name =>
                {
                    var machine = new AnimatorStateMachine { name = name };
                    var state = machine.AddState(marker);
                    inputs.Add(machine);
                    inputs.Add(state);
                    state.writeDefaultValues = true;
                    state.motion = AssetDatabase.LoadAssetAtPath<AnimationClip>(SelestiaDynamicExpressionSetup.VendorPath + "/Animation/Empty空.anim");
                    if (name == "Left Hand")
                    {
                        var tracking = state.AddStateMachineBehaviour<VRCAnimatorTrackingControl>();
                        inputs.Add(tracking);
                        tracking.trackingEyes = TrackingType.Animation;
                    }
                    return new AnimatorControllerLayer { name = name, stateMachine = machine, defaultWeight = 1f };
                }).ToArray();
                var weight = layers[0].stateMachine.defaultState.AddStateMachineBehaviour<VRCAnimatorLayerControl>();
                inputs.Add(weight);
                weight.playable = VRC.SDKBase.VRC_AnimatorLayerControl.BlendableLayer.FX;
                weight.layer = target;
                controller.layers = layers;
                var merge = node.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeAnimator>();
                merge.animator = controller;
                merge.layerType = type;
                merge.layerPriority = -10;
                merge.pathMode = nadena.dev.modular_avatar.core.MergeAnimatorPathMode.Absolute;
            }
            var fxType = VRCAvatarDescriptor.AnimLayerType.FX;
            var additiveType = VRCAvatarDescriptor.AnimLayerType.Additive;
            string[] collisions = { "Left Hand", "Right Hand", "Facial_cheek", "DE-Fist Motion", "FT Control", "FT Jaw", "FT Tracking Source",
                "Mouth Contact Timing", SelestiaDynamicExpressionSetup.ExpressionLayer, "DE-Expression Layer Control" };
            int originalHand = Array.FindIndex(Playable(fxType).layers, l => l.name == "Left Hand");
            if (originalHand < 0) throw new InvalidOperationException("Cross-playable fixture needs an authored FX hand");
            AddMerge(fxType, collisions, 1); // same-playable reference to its own second layer
            AddMerge(additiveType, new[] { SelestiaDynamicExpressionSetup.EyeLayer, "FT Eye Muscles" }, originalHand);
            if (validateCover)
            {
                SelestiaVariantChecks.ValidateAndCover(instance, "Original",
                    Path.Combine(SelestiaPaths.Output("Analysis"), "Independent Face Layers", "cover.png"));
                return;
            }
            AvatarPreviewBuild.RequireCompiled(instance);
            var fx = Playable(fxType).layers;
            var additive = Playable(additiveType).layers;
            bool Independent(AnimatorControllerLayer layer) => layer.stateMachine.defaultState?.name == marker;
            int Index(AnimatorControllerLayer[] layers, string name, bool independent) =>
                Array.FindIndex(layers, l => l.name == name && Independent(l) == independent);
            foreach (string name in collisions)
                audit.Require(Index(fx, name, true) >= 0, "Independent FX layer survives with its state: " + name);
            int left = Index(fx, "Left Hand", false), right = Index(fx, "Right Hand", false);
            int otherLeft = Index(fx, "Left Hand", true), otherRight = Index(fx, "Right Hand", true);
            audit.Require(left > otherLeft && right > otherRight, "Negative-priority same-name hands precede the descriptor hands");
            var independent = fx[otherLeft].stateMachine.defaultState;
            audit.Check(independent.behaviours.OfType<VRCAnimatorLayerControl>().Single().layer == otherRight &&
                independent.behaviours.OfType<VRCAnimatorTrackingControl>().Single().trackingEyes == TrackingType.Animation,
                "Independent same-playable weight and eye tracking still address their authored hand");
            var otherEye = additive[Index(additive, SelestiaDynamicExpressionSetup.EyeLayer, true)].stateMachine.defaultState;
            audit.Check(otherEye.behaviours.OfType<VRCAnimatorLayerControl>().Single().layer == left,
                "Independent Additive control still addresses the original cross-playable descriptor FX index");
            var weights = FaceLayer(fx, "DE-Expression Layer Control").stateMachine;
            foreach (var state in weights.states.Select(s => s.state).Where(s => s.name == "Weight 0" || s.name == "Weight 1"))
                audit.Check(state.behaviours.OfType<VRCAnimatorLayerControl>().Select(c => c.layer).OrderBy(i => i).SequenceEqual(new[] { left, right }.OrderBy(i => i)),
                    "Purchased " + state.name + " controls both descriptor hands");
            audit.AuditDynamicAssembly(avatar, Playable(fxType), "Independent merges");
            audit.AuditRescery(avatar, Playable(fxType), "Independent merges");
            // Keep the namesake and point a real purchased control at it. The normal build audit
            // must reject the incorrect behaviour even though both target layers have the same name.
            var damaged = weights.states.Single(s => s.state.name == "Weight 1").state.behaviours
                .OfType<VRCAnimatorLayerControl>().Single(c => c.layer == left);
            var damagedReport = new StringBuilder();
            var damagedAudit = new SelestiaFaceAudit(damagedReport);
            try
            {
                damaged.layer = otherLeft;
                damagedAudit.AuditDynamicAssembly(avatar, Playable(fxType), "Damaged control");
                if (damagedAudit.Failures != 1 || !damagedReport.ToString().Contains("FAIL Damaged control Weight 1 targets both stock hands"))
                    throw new InvalidOperationException("Face audit accepted or misdiagnosed the wrong hand target.\n" + damagedReport);
            }
            finally { damaged.layer = left; }
        }
        finally
        {
            if (!validateCover) UnityEngine.Object.DestroyImmediate(instance);
            foreach (var input in inputs.Where(input => input)) UnityEngine.Object.DestroyImmediate(input);
        }
    }

    private static void ValidateMissingLayerTargets(SelestiaFaceAudit audit)
    {
        var fx = new AnimatorController { name = "Missing target fixture" };
        var additive = new AnimatorController { name = fx.name };
        try
        {
            foreach (string missing in new[] { "Left Hand", "NadeNade_Head", SelestiaDynamicExpressionSetup.EyeLayer })
            {
                var fxType = VRCAvatarDescriptor.AnimLayerType.FX;
                var eyeType = VRCAvatarDescriptor.AnimLayerType.Additive;
                string eyeName = SelestiaDynamicExpressionSetup.EyeLayer;
                var names = new[] { "Left Hand", "Right Hand", "NadeNade_Head", "NadeNade_UpperArm_L", "NadeNade_UpperArm_R", "Cheek_L_Stretch", "Cheek_R_Stretch", "Facial_cheek" };
                var baseLayers = names.Select(name => new AnimatorControllerLayer { name = name == missing ? "Renamed " + name : name }).ToArray();
                // A third-party layer still has the requested name on each playable.
                var fxLayers = baseLayers.Append(new AnimatorControllerLayer { name = missing }).ToArray();
                var eyes = new[] { new AnimatorControllerLayer { name = missing == eyeName ? "Renamed eyes" : eyeName }, new AnimatorControllerLayer { name = eyeName } };
                var order = new SelestiaResceryModule.LayerOrder(fx, fxLayers, Array.Empty<AnimatorControllerLayer>(),
                    Enumerable.Range(0, baseLayers.Length).ToArray(), Array.Empty<int>(), fxType);
                var eyeOrder = new SelestiaResceryModule.LayerOrder(additive, eyes, new[] { eyes[0] }, Array.Empty<int>(), new[] { 0 }, eyeType);
                string error = null;
                try { SelestiaDynamicExpressionSetup.ConfigureMergedControllers(order, eyeOrder); }
                catch (InvalidOperationException ex) { error = ex.Message; }
                string expected = missing == eyeName ? "purchased Additive" : "descriptor FX";
                audit.Check(error != null && error.Contains(expected) && error.Contains("'" + missing + "'"),
                    "Missing target reports " + expected + " and '" + missing + "': " + error);
            }
            const string vendorName = "DE-Fist Motion";
            var authored = new[] { new AnimatorControllerLayer { name = vendorName } };
            var merged = new[] { new AnimatorControllerLayer { name = "Renamed purchased layer" }, new AnimatorControllerLayer { name = vendorName } };
            foreach (int slot in new[] { -1, 0 })
            {
                string error = null;
                try { _ = new SelestiaResceryModule.LayerOrder(fx, merged, authored, Array.Empty<int>(), new[] { slot }, VRCAvatarDescriptor.AnimLayerType.FX); }
                catch (InvalidOperationException ex) { error = ex.Message; }
                audit.Check(error != null && error.Contains("purchased FX") && error.Contains(vendorName),
                    "Missing or renamed purchased FX layer reports its authored name despite an independent namesake: " + error);
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(fx);
            UnityEngine.Object.DestroyImmediate(additive);
        }
    }

    private static void TestRemoteHandoff(SelestiaFaceAudit audit, VRCAvatarDescriptor descriptor, AnimatorController fx)
    {
        using (var owner = new Rig(audit, descriptor.gameObject, fx, descriptor.expressionParameters, "Gesture owner"))
        using (var viewer = new Rig(audit, descriptor.gameObject, fx, descriptor.expressionParameters, "Gesture viewer", local: false))
        {
            owner.Bool("DE-R C", true);
            owner.Int("GestureRight", 2);
            owner.Tick();
            owner.Int("GestureRight", 5);
            owner.Tick(2);
            owner.CopyFaceParametersTo(viewer);
            viewer.Int("GestureRight", 5);
            owner.Int("GestureRight", 2);
            viewer.Tick();
            audit.Check(viewer.LayerState("FX", SelestiaDynamicExpressionSetup.ExpressionLayer) == "2 Smile睁眼笑" &&
                viewer.Shape("mouth_ω") > 10f && viewer.Shape("eye_close_L") < 1f,
                "The viewer receives the owner's accepted smile despite conflicting raw gestures");
            owner.Bool("DE-L R C", true);
            owner.Int("GestureLeft", 5);
            owner.Int("GestureRight", 5);
            owner.Tick();
            owner.CopyFaceParametersTo(viewer);
            viewer.Tick();
            audit.Check(viewer.LayerState("FX", SelestiaDynamicExpressionSetup.ExpressionLayer) == "5 Heart爱心眼",
                "A remote viewer reproduces the owner's matching two-hand pose");
            owner.Int("GestureRight", 0);
            owner.Tick();
            owner.CopyFaceParametersTo(viewer);
            viewer.Tick();
            audit.Check(UsesOpenHandFace(viewer),
                "Releasing one hand restores Shift+F3 on a remote viewer with conflicting raw gestures");
            owner.Bool(Chew, true);
            viewer.Float(MouthContact, 0f);
            owner.Float(MouthContact, 0.95f);
            owner.Tick();
            owner.Float(MouthContact, 0.65f);
            owner.Tick();
            owner.CopyFaceParametersTo(viewer);
            viewer.Tick(210);
            audit.Check(viewer.LayerState("FX", "DE-Chew Override") == "Chewing Loop  咀嚼循环",
                "A viewer receiving its first sample after the deep contact eases still sees the owner's chew");
            owner.Float(MouthContact, 0.45f);
            owner.Tick();
            owner.CopyFaceParametersTo(viewer);
            viewer.Tick();
            audit.Check(viewer.LayerState("FX", "DE-Chew Override") == "Open Mouth Motion 张嘴" && owner.Shape("mouth_□") > 5f &&
                Mathf.Abs(viewer.Shape("mouth_□") - owner.Shape("mouth_□")) < 1f,
                "The viewer sees the owner's shallow mouth opening within network precision");
            viewer.Float(MouthContact, 0.95f);
            owner.Float(MouthContact, 0f);
            owner.Tick();
            owner.CopyFaceParametersTo(viewer);
            viewer.Tick();
            audit.Check(viewer.LayerState("FX", "DE-Chew Override") == "Reset", "A viewer's own raw contact cannot override release by the wearer");
            owner.Int("GestureLeft", 0);
            owner.Int("GestureRight", 0);
            owner.Bool("InStation", true);
            viewer.Bool("InStation", true);
            owner.Bool(LocalExpressionUi, true);
            owner.Tick(90);
            owner.CopyFaceParametersTo(viewer);
            viewer.Tick(90);
            audit.Check(UsesOpenHandFace(owner) && UsesOpenHandFace(viewer) &&
                viewer.LayerState("FX", "DE-Fist Motion") == "Empty空", "A viewer sees Shift+F3 on the seated wearer with relaxed hands");
            var ownerUi = owner.Root.transform.Find(ExpressionUiAim);
            var viewerUi = viewer.Root.transform.Find(ExpressionUiAim);
            audit.Check(ownerUi.gameObject.activeInHierarchy && !viewerUi.gameObject.activeInHierarchy,
                "Showing the expression UI on the wearer leaves the viewer's copy hidden");
            viewer.Bool(LocalExpressionUi, true);
            viewer.Tick();
            audit.Check(!viewerUi.gameObject.activeInHierarchy, "Remote avatars never display their expression UI even with a stale local switch");
        }
    }
}
