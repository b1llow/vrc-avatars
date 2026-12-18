using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;
using Wholesome;

// Wholesome SPS sockets placed by the vendor's configurator, plus the single VRCFury Fix Write Defaults that
// mixed-state avatars need. The avatar family passes its body renderer in.
internal static class ModularSpsModule
{
    internal const string ModuleName = "SPS";
    private const BindingFlags WindowMember = BindingFlags.Instance | BindingFlags.NonPublic;

    // VRCFury's detector and feature classes are internal. Use its own build trigger and
    // mixed-state analysis so disabled objects and EditorOnly content match the build.
    private static readonly Type FuryComponent = Type.GetType("VF.Model.VRCFury, VRCFury", true);
    private static readonly Type Fix = Type.GetType("VF.Model.Feature.FixWriteDefaults, VRCFury", true);
    private static readonly Type FuryObject = Type.GetType("VF.Utils.VFGameObject, VRCFury-Editor-Common", true);
    private static readonly MethodInfo Wrap = FuryObject.GetMethod("op_Implicit", new[] { typeof(GameObject) });
    private static readonly MethodInfo ShouldRun = Type.GetType("VF.Builder.VRCFuryBuilder, VRCFury-Editor-Avatars", true)
        .GetMethod("ShouldRun", BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly MethodInfo IsEditorOnly = Type.GetType("VF.Utils.EditorOnlyUtils, VRCFury-Editor-Common", true)
        .GetMethod("IsInsideEditorOnly");
    private static readonly MethodInfo Detect = Type.GetType("VF.Service.FixWriteDefaultsService, VRCFury-Editor-Avatars", true)
        .GetMethod("DetectExistingWriteDefaults");

    private static IEnumerable<Component> BuildFeatures(GameObject avatar)
    {
        var root = Wrap.Invoke(null, new object[] { avatar });
        foreach (var component in avatar.GetComponentsInChildren(FuryComponent, true))
        {
            var owner = Wrap.Invoke(null, new object[] { component.gameObject });
            if (!(bool)IsEditorOnly.Invoke(null, new[] { owner, root })) yield return component;
        }
    }

    // Legacy VRCFury components store multiple managed references in config.features.
    private static IEnumerable<SerializedProperty> FixProperties(SerializedObject component)
    {
        var content = component.FindProperty("content");
        if (Fix.IsInstanceOfType(content.managedReferenceValue)) yield return content;
        var legacy = component.FindProperty("config.features");
        for (int i = legacy.arraySize - 1; i >= 0; i--)
        {
            var feature = legacy.GetArrayElementAtIndex(i);
            if (Fix.IsInstanceOfType(feature.managedReferenceValue)) yield return feature;
        }
    }

    internal static (bool VrcFuryRuns, bool Mixed, int FixCount, int RootAutoCount) InspectWriteDefaults(GameObject avatar)
    {
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        if (!descriptor) throw new InvalidDataException("Expected an avatar descriptor on " + avatar.name);
        var root = Wrap.Invoke(null, new object[] { avatar });
        bool runs = (bool)ShouldRun.Invoke(null, new[] { root });
        var analysis = Detect.Invoke(null, new object[] { descriptor });
        bool mixed = (bool)analysis.GetType().GetField("isBroken").GetValue(analysis);
        int count = 0, rootAuto = 0;
        foreach (var component in BuildFeatures(avatar))
        using (var serialized = new SerializedObject(component))
        foreach (var fix in FixProperties(serialized))
        {
            count++;
            var mode = fix.FindPropertyRelative("mode");
            if (component.gameObject == avatar && mode.enumNames[mode.enumValueIndex] == "Auto") rootAuto++;
        }
        return (runs, mixed, count, rootAuto);
    }

    internal static bool EnsureAutoWriteDefaults(GameObject avatar)
    {
        var state = InspectWriteDefaults(avatar);
        // MA can introduce mixed states after source inspection. The SPS builds always
        // persist the user's Auto choice when VRCFury participates.
        if (!state.VrcFuryRuns || (state.FixCount == 1 && state.RootAutoCount == 1)) return false;

        bool keptRoot = false;
        foreach (var component in BuildFeatures(avatar).ToArray())
        using (var serialized = new SerializedObject(component))
        {
            var content = serialized.FindProperty("content");
            var legacy = serialized.FindProperty("config.features");
            bool changed = false;
            void Normalize(SerializedProperty feature, int legacyIndex)
            {
                if (!Fix.IsInstanceOfType(feature.managedReferenceValue)) return;
                changed = true;
                if (component.gameObject == avatar && !keptRoot)
                {
                    var mode = feature.FindPropertyRelative("mode");
                    mode.enumValueIndex = Array.IndexOf(mode.enumNames, "Auto");
                    keptRoot = true;
                }
                else if (legacyIndex >= 0) legacy.DeleteArrayElementAtIndex(legacyIndex);
                else feature.managedReferenceValue = null;
            }
            Normalize(content, -1);
            for (int i = legacy.arraySize - 1; i >= 0; i--) Normalize(legacy.GetArrayElementAtIndex(i), i);
            if (!changed) continue;
            if (content.managedReferenceValue == null && legacy.arraySize == 0)
                UnityEngine.Object.DestroyImmediate(component);
            else serialized.ApplyModifiedPropertiesWithoutUndo();
        }
        if (!keptRoot)
        {
            var component = avatar.AddComponent(FuryComponent);
            using (var serialized = new SerializedObject(component))
            {
                serialized.FindProperty("content").managedReferenceValue = Activator.CreateInstance(Fix);
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }
        ValidateWriteDefaults(avatar);
        return true;
    }

    internal static void ValidateWriteDefaults(GameObject avatar)
    {
        var state = InspectWriteDefaults(avatar);
        if (state.VrcFuryRuns && (state.FixCount != 1 || state.RootAutoCount != 1))
            throw new InvalidDataException("Expected exactly one VRCFury Fix Write Defaults in Auto mode on the avatar root.");
    }

    // bodyPath is the avatar-relative path of the body renderer that carries the sockets, such as Body_base.
    internal static bool Install(GameObject avatar, string bodyPath)
    {
        if (avatar.transform.Find(ModuleName))
        {
            Validate(avatar);
            return false;
        }

        var body = avatar.transform.Find(bodyPath)?.GetComponent<SkinnedMeshRenderer>();
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        var face = descriptor.VisemeSkinnedMesh;
        string viseme = descriptor.VisemeBlendShapes[(int)VRC_AvatarDescriptor.Viseme.oh];
        if (!body || !body.sharedMesh || !face || !face.sharedMesh || face.sharedMesh.GetBlendShapeIndex(viseme) < 0)
            throw new InvalidDataException("The body mesh " + bodyPath + " and the face's OH viseme are required for SPS placement.");

        // The vendor exposes Add Sockets only through its window. Use the same inputs and
        // Apply method as its GUI so positions, armature links and SFX follow the package.
        var window = ScriptableObject.CreateInstance<SPSConfigurator>();
        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        try
        {
            Field("bodyRenderer").SetValue(window, body);
            Field("headRenderer").SetValue(window, face);
            ((StringBuilder)Field("blowjobBlendshape").GetValue(window)).Append(viseme);
            var apply = typeof(SPSConfigurator).GetMethod("Apply", WindowMember)
                ?? throw new MissingMethodException(typeof(SPSConfigurator).FullName, "Apply");
            apply.Invoke(window, null);
            foreach (string warning in (List<string>)Field("placementWarnings").GetValue(window))
                Debug.LogWarning("SPS placement on " + avatar.name + ": " + warning, avatar);
            Validate(avatar);
            Undo.CollapseUndoOperations(group);
            return true;
        }
        catch
        {
            Undo.FlushUndoRecordObjects();
            Undo.RevertAllDownToGroup(group);
            throw;
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(window);
        }
    }

    private static FieldInfo Field(string name)
    {
        return typeof(SPSConfigurator).GetField(name, WindowMember)
            ?? throw new MissingFieldException(typeof(SPSConfigurator).FullName, name);
    }

    internal static void Validate(GameObject avatar)
    {
        var module = avatar.transform.Cast<Transform>().SingleOrDefault(child => child.name == ModuleName);
        if (!module || !module.gameObject.activeInHierarchy)
            throw new InvalidDataException("Missing active Wholesome SPS setup on " + avatar.name);

        var socketType = Type.GetType("VF.Component.VRCFuryHapticSocket, VRCFury", true);
        var sockets = module.GetComponentsInChildren(socketType, true);
        var labels = new HashSet<string>(StringComparer.Ordinal);
        foreach (var socket in sockets)
        {
            var settings = new SerializedObject(socket);
            var path = settings.FindProperty("name").stringValue;
            if (!socket.gameObject.activeInHierarchy || !settings.FindProperty("addMenuItem").boolValue ||
                string.IsNullOrEmpty(path) || !labels.Add(path.Split('/').Last()))
                throw new InvalidDataException("Invalid or duplicated SPS socket menu entry: " + path);
        }
        if (!labels.SetEquals(Names.All))
            throw new InvalidDataException("Expected all Wholesome SPS sockets. Found: " + string.Join(", ", labels));

        foreach (string name in new[] { Names.PussyName, Names.AnalName })
        {
            var source = module.Find(name + "/SFX");
            var audio = source ? source.GetComponentsInChildren<AudioSource>(true) : Array.Empty<AudioSource>();
            if (audio.Length == 0 || audio.Any(player => !player.clip))
                throw new InvalidDataException("Missing Wholesome sound effects on " + name);
        }
    }
}
