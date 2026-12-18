using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3.Dynamics.Constraint.Components;
using AType = UnityEngine.AnimatorControllerParameterType;
using Cond = UnityEditor.Animations.AnimatorConditionMode;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using LayerType = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.AnimLayerType;
using TrackingType = VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType;

// The flight and broom module shared by every avatar family.
internal static class ModularFlightModule
{
    internal const string RigName = "Flight Rig";
    // Scenes and prefabs authored before the module became shared name the rig after Selestia.
    internal const string LegacyRigName = "Selestia Flight";
    internal static readonly string[] ControlNames = { "Free Flight", "Ride Broom", "Cruise", "Ascend", "Descend", "Speed" };
    internal const string MenuName = "Fly";

    // The controllers, clips, broom mesh and material were generated once and every avatar references them by GUID.
    internal const string SharedAssetFolder = ProjectPaths.Common + "/Flight";
    internal const string MotorController = "Flight FX", PoseController = "Broom legs";

    // SF_Mode is 0 on foot, 1 in free flight and 2 on the broom. The animators treat any other value as unavailable.
    internal const string Mode = "SF_Mode", Speed = "SF_Speed", Height = "SF_Height", Cruise = "SF_Cruise";
    internal const int ModeBits = 2;
    internal const float InitialSpeed = .35f;

    // Paths below the rig. The shared clips bind them, because the controllers merge relative to the rig.
    internal const string Altitude = "Altitude", Support = "Support", Floor = Altitude + "/" + Support;
    internal const string Lift = "Lift", Push = "Propulsion";
    internal const string SaddleAnchor = ModularFlightBroom.AnchorName;
    internal const string Broom = ModularFlightBroom.AnchorName + "/" + ModularFlightBroom.BroomName;

    // Base layer that holds the riding legs, and its empty handoff states.
    internal const string PostureLayer = "Broom riding posture";
    internal const string LocomotionLegs = "Locomotion legs", ReturnFeet = "Return feet to tracking";
    internal const string CommandResetLayer = "Flight command reset";

    internal static Transform FindRig(Transform avatarRoot, bool requireDeclaration = false)
    {
        var rigs = avatarRoot.Cast<Transform>().Where(child => child.name == RigName || child.name == LegacyRigName)
            .Where(child => !requireDeclaration || child.TryGetComponent(out ModularAvatarParameters module) &&
                module.parameters.Any(p => p.nameOrPrefix == Mode)).Take(2).ToArray();
        return rigs.Length == 1 ? rigs[0] : rigs.Length == 0 ? null : throw new System.InvalidOperationException(
            "Expected one flight rig on " + avatarRoot.name);
    }

    internal static Transform RequireRig(Transform avatarRoot)
    {
        var rig = FindRig(avatarRoot);
        if (!rig) throw new InvalidOperationException("Missing the flight rig on " + avatarRoot.name);
        return rig;
    }

    // The objects that optimizers must keep: the rig, the saddle anchor and the broom. Empty without a rig.
    internal static GameObject[] RigObjects(Transform avatarRoot)
    {
        var rig = FindRig(avatarRoot);
        if (!rig) return Array.Empty<GameObject>();
        var objects = new[] { rig, rig.Find(SaddleAnchor), rig.Find(Broom) };
        if (objects.Any(part => !part)) throw new InvalidOperationException("Incomplete flight rig on " + avatarRoot.name);
        return objects.Select(part => part.gameObject).ToArray();
    }

    // Keep the rig object (including AAO exclusions and constraints) and upgrade both legacy declarations.
    // On other avatars leave unrelated objects named "Flight Rig" alone.
    internal static bool UpgradeRig(Transform avatarRoot, bool record)
    {
        var rig = FindRig(avatarRoot, requireDeclaration: !record);
        if (!rig) return false;
        bool changed = FitModeWidth(rig);
        if (rig.name == RigName) return changed;
        rig.name = RigName;
        if (record)
        {
            ModularRigUtility.RecordPrefabModification(rig.gameObject);
            ModularRigUtility.NormalizeObjectReferences(avatarRoot.gameObject, resolvePaths: true);
        }
        return true;
    }

    // Installs the rig and its Fly submenu into settings. With createAssets, generates the controllers, clips and
    // broom into folder, which the caller owns. Otherwise attaches the shared assets already in folder.
    internal static Transform InstallRig(VRCAvatarDescriptor avatar, VRCExpressionsMenu settings, string folder,
        bool createAssets = false)
    {
        if (FindRig(avatar.transform)) throw new InvalidOperationException(avatar.name + " already has a flight rig.");
        var rig = ModularMenuBuilder.Child(avatar.transform, RigName).transform;
        // The shared animation clips express collider offsets in metres.
        if (!createAssets)
        {
            var scale = rig.lossyScale;
            rig.localScale = new Vector3(1f / scale.x, 1f / scale.y, 1f / scale.z);
        }
        var floorAnchor = ModularMenuBuilder.Child(rig, Altitude).transform;
        var altitude = floorAnchor.gameObject.AddComponent<VRCPositionConstraint>();
        altitude.Sources.Add(new VRCConstraintSource(rig, 1, Vector3.zero, Vector3.zero));
        altitude.AffectsPositionX = altitude.AffectsPositionZ = false;
        altitude.AffectsPositionY = true;
        altitude.IsActive = altitude.Locked = true;
        altitude.FreezeToWorld = false;
        // Collider dimensions are in metres at Selestia's authored size. The
        // support freezes only world Y. Its parent continues to follow X and Z.
        var size = new Vector3(1.14f, .06f, 1.14f);
        Box(floorAnchor, Support, new Vector3(0, -.037f, 0), size);
        // The lift's top starts 19 mm above the soles.
        Box(rig, Lift, new Vector3(0, -.011f, 0), size);
        Box(rig, Push, new Vector3(0, .45f, -.218f), new Vector3(.72f, .66f, .08f));
        ModularFlightBroom.Build(rig, avatar.GetComponent<Animator>(), folder, createAssets);
        rig.gameObject.AddComponent<ModularAvatarParameters>().parameters = new List<ParameterConfig>
        {
            Config(Mode, ParameterSyncType.Int, false, 0, ModeBits), Config(Cruise, ParameterSyncType.Bool, true, 0),
            Config(Height, ParameterSyncType.Int, true, 0), Config(Speed, ParameterSyncType.Float, true, InitialSpeed)
        };
        var menu = ModularMenuBuilder.Submenu(rig, MenuName);
        menu.gameObject.AddComponent<ModularAvatarMenuInstaller>().installTargetMenu = settings;
        var toggles = new[]
        {
            ModularMenuBuilder.Choice(ControlNames[0], Mode, 1), ModularMenuBuilder.Choice(ControlNames[1], Mode, 2),
            ModularMenuBuilder.Choice(ControlNames[2], Cruise, 1), ModularMenuBuilder.Choice(ControlNames[3], Height, 1),
            ModularMenuBuilder.Choice(ControlNames[4], Height, 2)
        };
        foreach (var control in toggles) ModularMenuBuilder.Item(menu.transform, control);
        ModularMenuBuilder.Item(menu.transform, new Control
        {
            name = ControlNames[5], type = Control.ControlType.RadialPuppet,
            subParameters = new[] { new Control.Parameter { name = Speed } }
        });
        if (createAssets)
        {
            var generator = new Generator(rig, folder);
            generator.BuildMotor();
            generator.BuildPose();
        }
        else
        {
            foreach (var (name, type) in new[] { (MotorController, LayerType.FX), (PoseController, LayerType.Base) })
            {
                var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(folder + "/" + name + ".controller");
                if (!controller) throw new InvalidOperationException("Missing shared flight controller " + name);
                AttachController(rig, controller, type);
            }
        }
        return rig;
    }

    // Narrows SF_Mode on a rig declared before the module set its width. Returns whether the declaration changed.
    internal static bool FitModeWidth(Transform rig)
    {
        var module = rig.GetComponent<ModularAvatarParameters>();
        var modes = module ? module.parameters.Where(p => p.nameOrPrefix == Mode).ToArray() : Array.Empty<ParameterConfig>();
        if (modes.Length != 1 || modes[0].localOnly)
            throw new InvalidOperationException("Expected one synchronized " + Mode + " declaration on " + rig.name);
        return ModularMenuBuilder.SetParameterWidth(module, Mode, ParameterSyncType.Int, ModeBits);
    }

    // Source checks shared by every avatar family. With settings, the rig's only menu installer must target it.
    internal static Transform ValidateRig(GameObject avatar, VRCExpressionsMenu settings = null)
    {
        var rig = RequireRig(avatar.transform);
        var animator = avatar.GetComponent<Animator>();
        var saddle = rig.Find(SaddleAnchor)?.GetComponent<VRCPositionConstraint>();
        var broom = rig.Find(Broom)?.GetComponent<MeshFilter>();
        if (!animator || !saddle || saddle.Sources.Count == 0 ||
            saddle.Sources[0].SourceTransform != animator.GetBoneTransform(HumanBodyBones.Hips) ||
            !broom || !broom.sharedMesh || rig.GetComponents<ModularAvatarMergeAnimator>().Count(merge => merge.animator) != 2)
            throw new InvalidOperationException(avatar.name + "'s broom is missing its mesh, controllers or hip binding.");
        if (settings && rig.GetComponentsInChildren<ModularAvatarMenuInstaller>(true).Single().installTargetMenu != settings)
            throw new InvalidOperationException(rig.name + " has an incorrect menu destination.");
        return rig;
    }

    // The Fly submenu of a settings menu, source or compiled, with the six controls in order.
    internal static VRCExpressionsMenu RequireFlightMenu(VRCExpressionsMenu settings)
    {
        var fly = ModularMenuBuilder.FindSubmenu(settings, MenuName);
        if (!fly || !ModularMenuBuilder.PageControls(fly).Select(c => c.name).SequenceEqual(ControlNames))
            throw new InvalidOperationException((settings ? settings.name : "Settings") + "/" + MenuName +
                                                " must contain the six flight controls.");
        return fly;
    }

    // Checks of a compiled avatar whose settings menu holds Fly. Each check assumes that the previous ones
    // passed, so stop at the first failure.
    internal static IEnumerable<(bool Passed, string Label)> CompiledChecks(GameObject compiled, VRCExpressionsMenu settings)
    {
        var flight = ModularMenuBuilder.FindSubmenu(settings, MenuName);
        yield return (flight != null, "Avatar Settings/Fly is the flight entry");
        yield return (flight.controls.Select(c => c.name).SequenceEqual(ControlNames), "All six controls present in order");
        yield return (flight.controls[0].parameter.name == Mode && flight.controls[1].parameter.name == Mode &&
                      flight.controls[1].value == 2, "Flight modes share one selector");
        var expressionParameters = compiled.GetComponent<VRCAvatarDescriptor>().expressionParameters;
        var parameters = expressionParameters.parameters;
        var mode = parameters.Single(p => p.name == Mode);
        yield return (mode.valueType == VRCExpressionParameters.ValueType.Int && mode.bitWidth == ModeBits &&
                      mode.networkSynced && !mode.saved && mode.defaultValue == 0,
            "Flight mode syncs in two bits and starts off");
        foreach (var name in new[] { Cruise, Height, Speed })
            yield return (!parameters.Single(p => p.name == name).networkSynced, "Local control " + name);
        yield return (Mathf.Approximately(parameters.Single(p => p.name == Speed).defaultValue, InitialSpeed),
            "Speed defaults to 35 percent");
        int cost = expressionParameters.CalcTotalCost();
        yield return (cost <= 256, "Synced budget " + cost + "/256 bits");
        var rig = RequireRig(compiled.transform);
        var mesh = rig.Find(Broom).GetComponent<MeshFilter>().sharedMesh;
        yield return (mesh && mesh.triangles.Length > 0 && mesh.subMeshCount == 1,
            "Original broom mesh " + mesh.triangles.Length / 3 + " triangles, one material");
        var saddle = rig.Find(SaddleAnchor).GetComponent<VRCPositionConstraint>();
        yield return (saddle.Sources[0].SourceTransform == compiled.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips),
            "Broom follows compiled avatar hips");
        var altitude = rig.Find(Altitude).GetComponent<VRCPositionConstraint>();
        yield return (altitude.Sources[0].SourceTransform == rig && !altitude.AffectsPositionX && altitude.AffectsPositionY &&
                      !altitude.AffectsPositionZ, "Support captures world height and follows horizontal motion");
        yield return (rig.GetComponentsInChildren<BoxCollider>(true).All(c => !c.isTrigger && !c.gameObject.activeSelf),
            "All flight colliders start disabled");
    }

    internal static void ValidateCompiled(GameObject compiled, VRCExpressionsMenu settings)
    {
        foreach (var (passed, label) in CompiledChecks(compiled, settings))
            if (!passed) throw new InvalidOperationException(compiled.name + " failed the flight check: " + label);
    }

    private static void Box(Transform parent, string name, Vector3 center, Vector3 size)
    {
        var child = ModularMenuBuilder.Child(parent, name);
        var collider = child.AddComponent<BoxCollider>();
        collider.center = center / child.transform.lossyScale.y;
        collider.size = size / child.transform.lossyScale.y;
        child.SetActive(false);
    }

    private static ParameterConfig Config(string parameter, ParameterSyncType type, bool local, float defaultValue,
        int bitWidth = 0) => new ParameterConfig
    {
        nameOrPrefix = parameter, syncType = type, localOnly = local, saved = false, bitWidth = bitWidth,
        defaultValue = defaultValue, hasExplicitDefaultValue = true
    };

    private static void AttachController(Transform rig, AnimatorController controller, LayerType type)
    {
        var merge = rig.gameObject.AddComponent<ModularAvatarMergeAnimator>();
        merge.animator = controller;
        merge.layerType = type;
        merge.pathMode = MergeAnimatorPathMode.Relative;
        merge.matchAvatarWriteDefaults = true;
        merge.deleteAttachedAnimator = false;
    }

    // Writes the motor and pose controllers and their clips. Every state is Write Defaults On, so there are no
    // empty WD Off logic states to fill here; builds repair the merged controllers instead.
    private sealed class Generator
    {
        private readonly Transform rig;
        private readonly string folder;

        internal Generator(Transform rig, string folder)
        {
            this.rig = rig;
            this.folder = folder;
        }

        internal void BuildMotor()
        {
            var fx = NewController(MotorController, LayerType.FX);
            foreach (var parameter in new[] { Mode, Height }) fx.AddParameter(parameter, AType.Int);
            foreach (var parameter in new[] { Cruise, "IsLocal", "InStation", "AFK" }) fx.AddParameter(parameter, AType.Bool);
            fx.AddParameter(new AnimatorControllerParameter { name = Speed, type = AType.Float, defaultFloat = InitialSpeed });
            var altitude = NewLayer(fx, "Flight altitude", true);
            var idle = State(altitude, "Flight Idle", AltitudeClip("Flight off", false, false, false));
            var enter = State(altitude, "Capture height", AltitudeClip("Capture height", false, false, false));
            var hover = State(altitude, "Level", AltitudeClip("Level", true, false, true));
            var climbSlow = AltitudeClip("Climb slow", false, true, false);
            var climbFast = AltitudeClip("Climb fast", false, true, false);
            float scale = rig.lossyScale.y;
            Curve(climbSlow, Lift, typeof(BoxCollider), "m_Center.y", (-.03f + .018f) / scale);
            Curve(climbFast, Lift, typeof(BoxCollider), "m_Center.y", (-.03f + .095f) / scale);
            var climb = State(altitude, "Climbing", Throttle(fx, "Climb rate", climbSlow, climbFast));
            var descend = State(altitude, "Descending", AltitudeClip("Descend", false, false, false));
            // The capture state gives constraints at least one update to resample
            // the player's present height before locking Y when entering level flight.
            Change(idle, enter, Live());
            foreach (var state in new[] { enter, hover, climb, descend }) StopWhenUnavailable(state, idle);
            Change(enter, climb, (Cond.Equals, Height, 1));
            Change(enter, descend, (Cond.Equals, Height, 2));
            var lockHeight = Change(enter, hover, (Cond.Equals, Height, 0));
            lockHeight.hasExitTime = true;
            lockHeight.exitTime = 1;
            Change(hover, climb, (Cond.Equals, Height, 1));
            Change(hover, descend, (Cond.Equals, Height, 2));
            Change(climb, descend, (Cond.Equals, Height, 2));
            Change(descend, climb, (Cond.Equals, Height, 1));
            Change(climb, enter, (Cond.Equals, Height, 0));
            Change(descend, enter, (Cond.Equals, Height, 0));

            var propulsion = NewLayer(fx, "Flight propulsion");
            var parked = State(propulsion, "Cruise off", ActiveClip("Cruise off", Push, false));
            var slow = ActiveClip("Cruise slow", Push, true);
            var fast = ActiveClip("Cruise fast", Push, true);
            // Overlap of the rear plate with the player's capsule determines thrust.
            // A world's capsule and physics cadence determine the actual travel speed.
            Curve(slow, Push, typeof(BoxCollider), "m_Center.z", -.22f / scale);
            Curve(fast, Push, typeof(BoxCollider), "m_Center.z", -.12f / scale);
            var powered = State(propulsion, "Cruising", Throttle(fx, "Cruise strength", slow, fast));
            Change(parked, powered, Live().Concat(new[] { (Cond.If, Cruise, 0f) }).ToArray());
            StopWhenUnavailable(powered, parked);
            Change(powered, parked, (Cond.IfNot, Cruise, 0));

            var visual = NewLayer(fx, "Broom visibility");
            var hidden = State(visual, "Stowed", ActiveClip("Broom stowed", Broom, false));
            var riding = State(visual, "Mounted", ActiveClip("Broom mounted", Broom, true));
            Change(hidden, riding, (Cond.Equals, Mode, 2), (Cond.IfNot, "InStation", 0), (Cond.IfNot, "AFK", 0));
            Change(riding, hidden, (Cond.NotEqual, Mode, 2));
            Change(riding, hidden, (Cond.If, "InStation", 0));
            Change(riding, hidden, (Cond.If, "AFK", 0));

            // Forget cruise and altitude commands when landing, including when the
            // player changes them in the menu before selecting either flight mode.
            var reset = NewLayer(fx, CommandResetLayer);
            var ready = State(reset, "Await input", null);
            var clear = State(reset, "Clear commands", null);
            var driver = clear.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            foreach (var parameter in new[] { Cruise, Height }) driver.parameters.Add(AnimatorBuildUtility.Set(parameter, 0));
            foreach (var unavailable in new[] { (Cond.Equals, Mode, 0f), (Cond.If, "InStation", 0f), (Cond.If, "AFK", 0f) })
            {
                Change(ready, clear, (Cond.If, "IsLocal", 0), unavailable, (Cond.If, Cruise, 0));
                Change(ready, clear, (Cond.If, "IsLocal", 0), unavailable, (Cond.Greater, Height, 0));
            }
            Change(clear, ready, (Cond.IfNot, Cruise, 0), (Cond.Equals, Height, 0));
            EditorUtility.SetDirty(fx);
        }

        internal void BuildPose()
        {
            var pose = NewController(PoseController, LayerType.Base);
            pose.AddParameter(Mode, AType.Int);
            pose.AddParameter("TrackingType", AType.Int);
            pose.AddParameter("InStation", AType.Bool);
            pose.AddParameter("AFK", AType.Bool);
            NewLayer(pose, "Broom pose base", true);
            var layer = NewLayer(pose, PostureLayer);
            var mask = new AvatarMask { name = "Legs only" };
            for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++) mask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, false);
            mask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.LeftLeg, true);
            mask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.RightLeg, true);
            AssetDatabase.CreateAsset(mask, folder + "/Legs only.mask");
            var layers = pose.layers;
            layers[layers.Length - 1].avatarMask = mask;
            pose.layers = layers;
            var normal = State(layer, LocomotionLegs, null);
            // An empty WD-on state hands unanimated muscles back to the underlying
            // locomotion. WD off here latches the mounted pose after a dismount.
            normal.writeDefaultValues = true;
            var clip = Clip("Sidesaddle straddle");
            foreach (var side in new[] { "Left", "Right" })
            {
                Curve(clip, "", typeof(Animator), side + " Upper Leg Front-Back", -.39f);
                Curve(clip, "", typeof(Animator), side + " Upper Leg In-Out", -.24f);
                Curve(clip, "", typeof(Animator), side + " Upper Leg Twist In-Out", 0);
                Curve(clip, "", typeof(Animator), side + " Lower Leg Stretch", -.61f);
                Curve(clip, "", typeof(Animator), side + " Lower Leg Twist In-Out", 0);
                Curve(clip, "", typeof(Animator), side + " Foot Up-Down", -.10f);
                Curve(clip, "", typeof(Animator), side + " Foot Twist In-Out", 0);
            }
            var ride = State(layer, "Riding legs", clip);
            var animated = ride.AddStateMachineBehaviour<VRCAnimatorTrackingControl>();
            animated.trackingLeftFoot = animated.trackingRightFoot = TrackingType.Animation;
            // An explicit one-shot restores IK only after this layer owned the feet.
            var release = State(layer, ReturnFeet, null);
            release.writeDefaultValues = true;
            var tracking = release.AddStateMachineBehaviour<VRCAnimatorTrackingControl>();
            tracking.trackingLeftFoot = tracking.trackingRightFoot = TrackingType.Tracking;
            Change(normal, ride, (Cond.Equals, Mode, 2), (Cond.Less, "TrackingType", 5), (Cond.Greater, "TrackingType", 1),
                (Cond.IfNot, "InStation", 0), (Cond.IfNot, "AFK", 0));
            Change(ride, release, (Cond.NotEqual, Mode, 2));
            Change(ride, release, (Cond.Greater, "TrackingType", 4));
            Change(ride, release, (Cond.Less, "TrackingType", 2));
            Change(ride, release, (Cond.If, "InStation", 0));
            Change(ride, release, (Cond.If, "AFK", 0));
            Change(release, normal);
            EditorUtility.SetDirty(pose);
        }

        private static (Cond, string, float)[] Live() => new[]
        {
            (Cond.Greater, Mode, 0f), (Cond.Less, Mode, 3f), (Cond.If, "IsLocal", 0f), (Cond.IfNot, "InStation", 0f),
            (Cond.IfNot, "AFK", 0f)
        };

        private static void StopWhenUnavailable(AnimatorState source, AnimatorState idle)
        {
            var unavailable = new[]
            {
                (Cond.Less, Mode, 1f), (Cond.Greater, Mode, 2f), (Cond.IfNot, "IsLocal", 0f), (Cond.If, "InStation", 0f),
                (Cond.If, "AFK", 0f)
            };
            foreach (var condition in unavailable) Change(source, idle, condition);
        }

        private AnimatorController NewController(string name, LayerType type)
        {
            var controller = AnimatorController.CreateAnimatorControllerAtPath(folder + "/" + name + ".controller");
            AttachController(rig, controller, type);
            return controller;
        }

        private static AnimatorStateMachine NewLayer(AnimatorController controller, string name, bool first = false)
        {
            if (!first) controller.AddLayer(name);
            var layers = controller.layers;
            int i = first ? 0 : layers.Length - 1;
            layers[i].name = name;
            layers[i].defaultWeight = 1;
            layers[i].stateMachine.name = name;
            controller.layers = layers;
            return layers[i].stateMachine;
        }

        private static AnimatorState State(AnimatorStateMachine machine, string name, Motion motion)
        {
            var state = machine.AddState(name);
            state.motion = motion;
            state.writeDefaultValues = true;
            return state;
        }

        private static AnimatorStateTransition Change(AnimatorState from, AnimatorState to,
            params (Cond Type, string Parameter, float Value)[] checks)
        {
            var transition = from.AddTransition(to);
            transition.hasExitTime = checks.Length == 0;
            transition.exitTime = 0;
            transition.duration = 0;
            transition.hasFixedDuration = true;
            foreach (var check in checks) transition.AddCondition(check.Type, check.Value, check.Parameter);
            return transition;
        }

        private AnimationClip Clip(string name)
        {
            var clip = new AnimationClip { name = name, frameRate = 60 };
            AssetDatabase.CreateAsset(clip, folder + "/" + name + ".anim");
            return clip;
        }

        private static void Curve(AnimationClip clip, string path, Type type, string property, float value)
        {
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, type, property),
                AnimationCurve.Constant(0, .10f, value));
        }

        private static void ObjectCurve(AnimationClip clip, string path, bool active) =>
            Curve(clip, path, typeof(GameObject), "m_IsActive", active ? 1 : 0);

        private AnimationClip ActiveClip(string name, string path, bool active)
        {
            var clip = Clip(name);
            ObjectCurve(clip, path, active);
            return clip;
        }

        private AnimationClip AltitudeClip(string name, bool floor, bool lift, bool freeze)
        {
            var clip = ActiveClip(name, Floor, floor);
            ObjectCurve(clip, Lift, lift);
            Curve(clip, Altitude, typeof(VRCPositionConstraint), "FreezeToWorld", freeze ? 1 : 0);
            return clip;
        }

        private static BlendTree Throttle(AnimatorController controller, string name, Motion slow, Motion fast)
        {
            var tree = new BlendTree
            {
                name = name, blendType = BlendTreeType.Simple1D, blendParameter = Speed, useAutomaticThresholds = false
            };
            AssetDatabase.AddObjectToAsset(tree, controller);
            tree.AddChild(slow, 0);
            tree.AddChild(fast, 1);
            return tree;
        }
    }
}
