using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3.Dynamics.Contact.Components;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

// RedNightWorks NadeSystem V4.4 with an avatar-specific Fuka hand gesture module.
// Scenes hold unmodified vendor prefab instances with recorded overrides; ModularNadeBuildPlugin adjusts the
// build copy. The avatar supplies its gesture prefab and the menu that both modules install into.
internal static class ModularNadeModule
{
    internal const string ModuleName = "NadeSystem";
    internal const string NadeSystemPrefab = "Assets/RedNightWorks/NadeSystem/Prefab/NadeSystem.prefab";
    internal const string NadeShadowPrefab = "Assets/RedNightWorks/NadeSystem/Prefab/NadeShadow.prefab";
    internal const string NadeShadowMenuPrefab = "Assets/RedNightWorks/NadeSystem/Prefab/NadeShadowMenu.prefab";
    internal const string DepthDummyLightPrefab = "Assets/RedNightWorks/NadeSystem/Prefab/DepthDummyLight.prefab";
    internal const string PrefabGuid = "491c3f399da5d064d9966982ddf0d191";
    internal const string ControllerGuid = "e285f7b13023d4744948a36807877425";
    internal const string AudioScalingLayer = "RNW/Nade/AudioScaling";
    internal const string AudioScalingState = "AudioScaling";
    internal const string SettingsType = "RedNightWorks.NadeSystem.NadeSystemSettings, RedNightWorks.NadeSystem";
    internal const string HandsVolume = "RNW/Nade/HandsVolume";
    internal const string HandsSound = "RNW/Nade/HandsSound";
    // The Fuka toggle's internal Bool, which MA renames to F_NadeHand_select$<hash>.
    internal const string GestureParameter = "F_NadeHand_select";
    internal const string SettingsLabel = "Avatar Settings";
    internal const float ContactRadius = 0.14f;
    internal const float HeadOffsetY = 0.035f;
    // The build syncs the hand volume as an unsigned Float of this width.
    internal const int VolumeBits = 3;
    // HandsSound indexes the sixteen audio slots.
    internal const int SoundBits = 4;
    private const int AudioClipCount = 16;
    private const int BundledSoundCount = 4;

    // Installs NadeSystem and the gesture module under the avatar root and installs both menus into settings.
    // The hand systems follow their bone proxies and the head contact is fitted to this avatar's head.
    internal static void InstallModules(VRCAvatarDescriptor avatar, string gesturePrefab, VRCExpressionsMenu settings)
    {
        var nadeSystem = Instantiate(NadeSystemPrefab, avatar.transform);
        nadeSystem.name = ModuleName;
        ResetRootTransform(nadeSystem.transform);

        var rxHeadMain = RequireChild(nadeSystem.transform, "RxHeadMain");
        var headSystem = RequireChild(nadeSystem.transform, "HeadSystem");
        var rightHandSystem = RequireChild(nadeSystem.transform, "RightHandSystem");
        var leftHandSystem = RequireChild(nadeSystem.transform, "LeftHandSystem");
        var exMenu = RequireChild(nadeSystem.transform, "ExMenu");
        StabilizeBoneProxies(nadeSystem);
        MatchTransform(rightHandSystem, RequireChild(nadeSystem.transform, "Proxies/RightHandProxy"));
        MatchTransform(leftHandSystem, RequireChild(nadeSystem.transform, "Proxies/LeftHandProxy"));
        var receiver = AlignHeadContact(avatar, nadeSystem.transform);

        Instantiate(NadeShadowPrefab, rightHandSystem);
        Instantiate(NadeShadowPrefab, leftHandSystem);
        Instantiate(DepthDummyLightPrefab, nadeSystem.transform);
        Instantiate(NadeShadowMenuPrefab, exMenu);
        headSystem.gameObject.SetActive(false);

        var gesture = Instantiate(gesturePrefab, avatar.transform);
        ResetRootTransform(gesture.transform);
        foreach (var module in new[] { nadeSystem, gesture })
        {
            var installer = module.GetComponentsInChildren<ModularAvatarMenuInstaller>(true).Single();
            installer.installTargetMenu = settings;
            ModularRigUtility.RecordPrefabModification(installer);
        }
        StabilizeBoneProxies(gesture);
        ModularRigUtility.EvaluateVrcConstraintsInEditMode(avatar.gameObject);
        ModularRigUtility.RecordPrefabModification(rightHandSystem);
        ModularRigUtility.RecordPrefabModification(leftHandSystem);
        ModularRigUtility.RecordPrefabModification(rxHeadMain);
        ModularRigUtility.RecordPrefabModification(headSystem);
        ModularRigUtility.RecordPrefabModification(headSystem.gameObject);
        ModularRigUtility.RecordPrefabModification(receiver);
        EditorUtility.SetDirty(nadeSystem);
        EditorUtility.SetDirty(gesture);
    }

    // Places the head receiver at the avatar's head collider, raised slightly, and HeadSystem at the view point.
    // The caller records the moved transforms once the avatar's constraints are evaluated.
    internal static VRCContactReceiver AlignHeadContact(VRCAvatarDescriptor avatar, Transform nadeSystem)
    {
        var rxHeadMain = RequireChild(nadeSystem, "RxHeadMain");
        var headSystem = RequireChild(nadeSystem, "HeadSystem");
        var animator = avatar.GetComponent<Animator>();
        var headBone = animator ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
        if (!headBone) throw new InvalidOperationException(avatar.name + " has no humanoid head bone.");

        var receiver = rxHeadMain.GetComponent<VRCContactReceiver>();
        if (!receiver)
            throw new InvalidOperationException(avatar.name + " NadeSystem is missing RxHeadMain receiver.");
        receiver.radius = ContactRadius;
        rxHeadMain.position = avatar.collider_head.position + headBone.position + new Vector3(0f, HeadOffsetY, 0f);
        headSystem.position = avatar.ViewPosition + avatar.transform.position;
        return receiver;
    }

    // Edit Mode does not apply bone proxies. Snap each proxy to its bone as its attachment mode will at build time
    // and record the pose, so that children placed relative to a proxy land where they will be at runtime.
    internal static void StabilizeBoneProxies(GameObject root)
    {
        foreach (var proxy in root.GetComponentsInChildren<ModularAvatarBoneProxy>(true))
        {
            var target = proxy.target;
            if (!target)
                throw new InvalidOperationException(root.name + " has an unresolved bone proxy on " + proxy.name);
            switch (proxy.attachmentMode)
            {
                case BoneProxyAttachmentMode.AsChildAtRoot:
                    proxy.transform.SetPositionAndRotation(target.position, target.rotation);
                    break;
                case BoneProxyAttachmentMode.AsChildKeepPosition:
                    proxy.transform.rotation = target.rotation;
                    break;
                case BoneProxyAttachmentMode.AsChildKeepRotation:
                    proxy.transform.position = target.position;
                    break;
            }
            ModularRigUtility.RecordPrefabModification(proxy.transform);
        }
    }

    // Records the proxy and hand poses as overrides after the avatar's constraints were evaluated in Edit Mode.
    internal static void RecordProxyPoses(Transform nadeSystem, Transform gesture)
    {
        foreach (var proxy in nadeSystem.GetComponentsInChildren<ModularAvatarBoneProxy>(true))
            ModularRigUtility.RecordPrefabModification(proxy.transform);
        foreach (var proxy in gesture.GetComponentsInChildren<ModularAvatarBoneProxy>(true))
            ModularRigUtility.RecordPrefabModification(proxy.transform);
        ModularRigUtility.RecordPrefabModification(RequireChild(nadeSystem, "RightHandSystem"));
        ModularRigUtility.RecordPrefabModification(RequireChild(nadeSystem, "LeftHandSystem"));
    }

    internal static Transform RequireChild(Transform parent, string path)
    {
        var child = parent.Find(path);
        if (!child) throw new InvalidOperationException(parent.name + " is missing " + path);
        return child;
    }

    // The single menu installer of each module present under the avatar root: NadeSystem first, then the gesture.
    internal static IEnumerable<ModularAvatarMenuInstaller> MenuInstallers(Transform avatarRoot, string gestureObject)
    {
        foreach (string name in new[] { ModuleName, gestureObject })
        {
            var module = avatarRoot.Find(name);
            if (module)
                yield return module.GetComponentsInChildren<ModularAvatarMenuInstaller>(true).Single();
        }
    }

    // Installs both modules' menus into settings. Returns whether an installer changed.
    internal static bool RouteMenus(Transform avatarRoot, string gestureObject, VRCExpressionsMenu settings,
        bool recordOverrides = false)
    {
        bool changed = false;
        foreach (var installer in MenuInstallers(avatarRoot, gestureObject))
        {
            if (installer.installTargetMenu == settings) continue;
            installer.installTargetMenu = settings;
            if (recordOverrides) ModularRigUtility.RecordPrefabModification(installer);
            changed = true;
        }
        return changed;
    }

    // Checks the modules as authored on a source avatar: exactly one NadeSystem and one gesture module under the root,
    // the head contact radius, both hand shadows, the dummy light and the shadow menu, none of the optional head
    // shadow, foot or camera sphere systems, the bundled sounds, a hand volume the build accepts, the gesture's
    // controller merge and selector, and both installers targeting settings. With gesturePrefab, the gesture module
    // must be an instance of that asset. Messages start with owner.
    internal static void ValidateSource(Transform avatarRoot, string gestureObject, VRCExpressionsMenu settings, string owner,
        string gesturePrefab = null)
    {
        var nadeSystems = avatarRoot.Cast<Transform>().Where(child => child.name == ModuleName).ToArray();
        var gestures = avatarRoot.Cast<Transform>().Where(child => child.name == gestureObject).ToArray();
        Require(nadeSystems.Length == 1, owner + " must contain exactly one NadeSystem.");
        Require(gestures.Length == 1, owner + " must contain exactly one " + gestureObject + " gesture module.");

        var nadeSystem = nadeSystems[0];
        var rxHeadMain = RequireChild(nadeSystem, "RxHeadMain");
        var headSystem = RequireChild(nadeSystem, "HeadSystem");
        var rightHandSystem = RequireChild(nadeSystem, "RightHandSystem");
        var leftHandSystem = RequireChild(nadeSystem, "LeftHandSystem");
        var exMenu = RequireChild(nadeSystem, "ExMenu");
        var receiver = rxHeadMain.GetComponent<VRCContactReceiver>();
        Require(receiver && Mathf.Approximately(receiver.radius, ContactRadius),
            owner + " has an unexpected head contact radius.");
        Require(!headSystem.gameObject.activeSelf, owner + " HeadSystem must be authored inactive.");
        Require(rightHandSystem.Find("NadeShadow") && leftHandSystem.Find("NadeShadow"),
            owner + " must contain both hand shadow modules.");
        Require(!headSystem.Find("NadeShadow"), owner + " must not contain the optional head shadow.");
        Require(!nadeSystem.Find("FootSystem"), owner + " must not contain the optional foot system.");
        Require(!nadeSystem.Find("NadeSphereSystem"), owner + " must not contain the optional camera sphere.");
        Require(nadeSystem.Find("DepthDummyLight"), owner + " is missing the hand-shadow dummy light.");
        Require(exMenu.Find("NadeShadowMenu"), owner + " is missing the hand-shadow menu.");

        var audioClips = AudioClips(nadeSystem);
        Require(audioClips != null && audioClips.Length == AudioClipCount, owner + " has invalid NadeSystem audio settings.");
        Require(audioClips.Take(BundledSoundCount).All(clip => clip),
            owner + " is missing one of the four bundled NadeSystem sounds.");
        var nadeParameters = nadeSystem.GetComponent<ModularAvatarParameters>();
        var volumeParameters = nadeParameters
            ? nadeParameters.parameters.Where(parameter => parameter.nameOrPrefix == HandsVolume).ToArray()
            : Array.Empty<ParameterConfig>();
        Require(volumeParameters.Length == 1, owner + " must contain exactly one " + HandsVolume + " parameter.");
        Require(ModularNadeBuildPlugin.IsExpectedVolume(volumeParameters[0]), owner + " has an invalid hand-volume parameter.");

        var gesture = gestures[0];
        if (gesturePrefab != null)
            Require(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(gesture.gameObject) == gesturePrefab,
                owner + " gesture module is not an instance of " + gesturePrefab);
        Require(gesture.GetComponent<ModularAvatarMergeAnimator>(),
            owner + " gesture module is missing its Gesture controller merge.");
        var parameters = gesture.GetComponent<ModularAvatarParameters>();
        Require(parameters && parameters.parameters.Any(parameter => parameter.nameOrPrefix == GestureParameter),
            owner + " gesture module is missing " + GestureParameter + ".");
        Require(settings && MenuInstallers(avatarRoot, gestureObject).All(installer =>
                installer.GetComponent<ModularAvatarMenuItem>() && installer.installTargetMenu == settings),
            owner + " Fuka and NadeSystem must both install under " + (settings ? settings.name : "the settings menu") + ".");
    }

    // The sixteen audio slots of the NadeSystem settings component, or null when it is missing.
    internal static AudioClip[] AudioClips(Transform nadeSystem)
    {
        var settingsType = Type.GetType(SettingsType, true);
        var settings = nadeSystem.GetComponent(settingsType);
        return settings ? settingsType.GetField("audioClips")?.GetValue(settings) as AudioClip[] : null;
    }

    // Checks a compiled avatar against its source. Each module that builds from the source must appear once in the
    // compiled settings submenu, with its original control type and icon, and not in the root menu. The NadeSystem
    // submenu must have content and the Fuka toggle must drive its renamed Bool. While NadeSystem builds, the hand
    // volume must be compressed.
    internal static void ValidateCompiledMenus(VRCAvatarDescriptor source, VRCAvatarDescriptor compiled, string gestureObject,
        string settingsLabel = SettingsLabel)
    {
        var nadeSystem = source.transform.Find(ModuleName);
        if (nadeSystem && nadeSystem.gameObject.activeSelf && !nadeSystem.CompareTag(ModularRigUtility.EditorOnlyTag))
            RequireCompiled(compiled.expressionParameters, source.name);
        foreach (var installer in MenuInstallers(source.transform, gestureObject))
        {
            if (!installer.isActiveAndEnabled || installer.CompareTag(ModularRigUtility.EditorOnlyTag)) continue;
            var item = installer.GetComponent<ModularAvatarMenuItem>();
            string label = string.IsNullOrEmpty(item.label) ? item.name : item.label;
            var root = ModularMenuBuilder.PageControls(compiled.expressionsMenu).ToArray();
            var entry = ModularMenuBuilder.PageControls(Submenu(root, settingsLabel)).Single(c => c.name == label);
            Require(root.All(c => c.name != label) && entry.type == item.Control.type && entry.icon,
                "Expected " + label + " in " + settingsLabel + " with its original control and icon.");
            if (entry.type == Control.ControlType.SubMenu) RequireSubmenu(entry);
            else RequireGestureToggle(entry, compiled.expressionParameters);
        }
    }

    // Checks a compiled avatar without its source: the settings submenu holds the NadeSystem submenu, with content,
    // and the Fuka toggle on its renamed Bool, and the hand volume is compressed.
    internal static void ValidateCompiled(VRCAvatarDescriptor compiled, string settingsLabel = SettingsLabel)
    {
        var settings = Submenu(ModularMenuBuilder.PageControls(compiled.expressionsMenu), settingsLabel);
        var entries = ModularMenuBuilder.PageControls(settings).ToArray();
        RequireSubmenu(entries.Single(c => c.name.Contains(ModuleName)));
        RequireGestureToggle(entries.Single(c => c.parameter?.name?.StartsWith(GestureParameter, StringComparison.Ordinal) == true),
            compiled.expressionParameters);
        RequireCompiled(compiled.expressionParameters, compiled.name);
    }

    // The compiled parameters must sync the hand volume once, as a VolumeBits-bit unsigned Float.
    internal static void RequireCompiled(VRCExpressionParameters parameters, string owner)
    {
        var volume = parameters
            ? parameters.parameters.Where(parameter => parameter.name == HandsVolume).ToArray()
            : Array.Empty<VRCExpressionParameters.Parameter>();
        if (volume.Length != 1 || volume[0].valueType != VRCExpressionParameters.ValueType.Float ||
            !volume[0].networkSynced || EffectiveBits(volume[0]) != VolumeBits || !volume[0].flippedRepresentation)
            throw new InvalidOperationException(owner + " must compile " + HandsVolume +
                                                " as one synced " + VolumeBits + "-bit unsigned Float.");
    }

    // The build pass owns both NadeSystem adjustments, so the imported vendor files must keep their own settings.
    internal static void ValidateVendorFiles()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(PrefabGuid));
        var volume = prefab.GetComponent<ModularAvatarParameters>().parameters
            .Single(parameter => parameter.nameOrPrefix == HandsVolume);
        if (volume.bitWidth != 0 || volume.representation != ParameterRepresentation.Default)
            throw new InvalidOperationException("NadeSystem.prefab was edited: " + HandsVolume + " is " +
                                                volume.bitWidth + "/" + volume.representation);
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AssetDatabase.GUIDToAssetPath(ControllerGuid));
        var writeDefaultsOff = StatePaths(controller)
            .Where(entry => !entry.Value.writeDefaultValues)
            .Select(entry => entry.Key)
            .ToArray();
        string expected = AudioScalingLayer + "/" + AudioScalingState;
        if (writeDefaultsOff.Length != 1 || writeDefaultsOff[0] != expected)
            throw new InvalidOperationException("NadeSystemFX.controller was edited: Write Defaults Off states are [" +
                                                string.Join(", ", writeDefaultsOff) + "]");
    }

    // Every state of the controller, keyed by its layer and state machine path such as "Layer/Machine/State".
    internal static IEnumerable<KeyValuePair<string, AnimatorState>> StatePaths(AnimatorController controller) =>
        controller.layers.SelectMany(layer => StatePaths(layer.stateMachine, layer.name));

    private static IEnumerable<KeyValuePair<string, AnimatorState>> StatePaths(AnimatorStateMachine machine, string prefix)
    {
        foreach (var child in machine.states)
            yield return new KeyValuePair<string, AnimatorState>(prefix + "/" + child.state.name, child.state);
        foreach (var child in machine.stateMachines)
            foreach (var entry in StatePaths(child.stateMachine, prefix + "/" + child.stateMachine.name))
                yield return entry;
    }

    private static VRCExpressionsMenu Submenu(IEnumerable<Control> controls, string label) =>
        controls.Single(c => c.name == label).subMenu;

    private static void RequireSubmenu(Control entry)
    {
        Require(entry.type == Control.ControlType.SubMenu && entry.subMenu &&
                ModularMenuBuilder.PageControls(entry.subMenu).Any(),
            "The NadeSystem settings submenu is empty.");
    }

    private static void RequireGestureToggle(Control entry, VRCExpressionParameters parameters)
    {
        Require((entry.parameter?.name?.StartsWith(GestureParameter + "$", StringComparison.Ordinal) ?? false) &&
                parameters.FindParameter(entry.parameter.name)?.valueType == VRCExpressionParameters.ValueType.Bool,
            "The Fuka hand gesture toggle lost its expression parameter.");
    }

    private static int EffectiveBits(VRCExpressionParameters.Parameter parameter)
    {
        if (parameter.bitWidth != 0) return parameter.bitWidth;
        return parameter.valueType == VRCExpressionParameters.ValueType.Bool ? 1 : 8;
    }

    private static GameObject Instantiate(string assetPath, Transform parent)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
        if (!prefab) throw new InvalidOperationException("Missing prefab " + assetPath);
        var instance = PrefabUtility.InstantiatePrefab(prefab, parent) as GameObject;
        if (!instance) throw new InvalidOperationException("Could not instantiate " + assetPath);
        return instance;
    }

    private static void ResetRootTransform(Transform transform)
    {
        transform.localPosition = Vector3.zero;
        transform.localRotation = Quaternion.identity;
        transform.localScale = Vector3.one;
    }

    private static void MatchTransform(Transform transform, Transform target)
    {
        transform.SetPositionAndRotation(target.position, target.rotation);
        ModularRigUtility.RecordPrefabModification(transform);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
