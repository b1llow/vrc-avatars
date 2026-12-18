using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;

// Four lilToon skin styles for the face and body atlases, chosen from a saved selector in an avatar's settings menu.
// The menu is authored in the scene. At build time ModularSkinPlugin gives each preset item an MA Material Setter
// that puts a styled copy of the atlas material in slot zero of the face and body renderers.
internal static class ModularSkinModule
{
    internal const string Parameter = "SA_Skin";
    internal const string MenuName = "Skins";
    internal const int BitWidth = 2;
    // Slot zero holds the skin atlas. Transparent face and expression slots stay unchanged.
    internal const int Slot = 0;
    internal const string FacePath = "Body";
    // Body renderer names of the supported base avatars. The first one present is the body.
    internal static readonly IReadOnlyList<string> BodyPaths = new[] { "Selestia_body", "Body_base" };
    private const string Oishii = "Assets/iNoRi/oishii_hada/liltoon_preset/";
    private const string ReaSkin = "Assets/!!!!Miu/ReaSkin/Preset/";
    private const string SexyH = "Assets/Miu/SexyH_skin/";
    private const int OishiiStyle = 1;
    private const int SexyHStyle = 3;

    // The index is the published SA_Skin value. The original style has no presets.
    private static readonly (string Name, string Face, string Body)[] Styles =
    {
        ("原装", null, null),
        ("おいしい肌", Oishii + "omake/Skin-oishii hada face.asset", Oishii + "Skin-oishii hada body.asset"),
        ("ReaSkin", ReaSkin + "Other-ReaSkin_Face.asset", ReaSkin + "Other-ReaSkin_Body.asset"),
        ("SexyH", SexyH + "Presets/Other-SexyH_Face.asset", SexyH + "Presets/Other-SexyH_Body.asset")
    };

    internal static readonly IReadOnlyList<string> StyleNames = Array.ConvertAll(Styles, style => style.Name);

    // This assembly does not reference lilToon.Editor, which is not auto-referenced. Resolve the preset API on first
    // use so that the menu and the checks work without it.
    private static Type presetType;
    private static MethodInfo applyPreset;

    private static Type PresetType => presetType ??= Type.GetType("lilToonPreset, lilToon.Editor", true);

    // The saved selector, installed into the settings menu. The original style is a Button so it can't be toggled
    // off; the presets are Toggles. No item is marked default: the declared default 0 selects the original style.
    internal static ModularAvatarMenuItem InstallMenu(Transform parent, VRCExpressionsMenu settings)
    {
        var menu = ModularMenuBuilder.InstalledSubmenu(parent, MenuName, settings, null,
            ModularMenuBuilder.SavedInt(Parameter, BitWidth));
        ModularMenuBuilder.SelectorItems(menu.transform, Parameter, StyleNames, markDefault: false);
        return menu;
    }

    // Checks an authored selector: its target menu, its saved declaration and one item per style in value order.
    internal static void ValidateMenu(Transform menu, VRCExpressionsMenu settings)
    {
        var installer = menu ? menu.GetComponent<ModularAvatarMenuInstaller>() : null;
        if (!installer || installer.installTargetMenu != settings)
            throw new InvalidOperationException("Missing the " + MenuName + " menu in the avatar settings.");
        ModularMenuBuilder.RequireParameter(menu.GetComponent<ModularAvatarParameters>(), Parameter, ParameterSyncType.Int,
            BitWidth, true, false, 0);
        var items = menu.Cast<Transform>().Select(child => child.GetComponent<ModularAvatarMenuItem>()).ToArray();
        if (items.Length != Styles.Length || Enumerable.Range(0, Styles.Length).Any(i => !items[i] ||
                items[i].automaticValue || items[i].Control.name != Styles[i].Name ||
                items[i].Control.parameter?.name != Parameter || items[i].Control.value != i ||
                items[i].Control.type != (i == 0 ? Control.ControlType.Button : Control.ControlType.Toggle)))
            throw new InvalidOperationException("Unexpected " + MenuName + " menu items.");
    }

    internal static SkinnedMeshRenderer FaceRenderer(Transform avatar) => SkinRenderer(avatar, FacePath);

    internal static SkinnedMeshRenderer BodyRenderer(Transform avatar) =>
        SkinRenderer(avatar, BodyPaths.FirstOrDefault(path => avatar.Find(path)) ?? BodyPaths[BodyPaths.Count - 1]);

    private static SkinnedMeshRenderer SkinRenderer(Transform avatar, string path)
    {
        var node = avatar.Find(path);
        var renderer = node ? node.GetComponent<SkinnedMeshRenderer>() : null;
        if (!renderer || renderer.sharedMaterials.Length <= Slot || !renderer.sharedMaterials[Slot] ||
            !renderer.sharedMaterials[Slot].HasProperty("_UseMatCap"))
            throw new InvalidOperationException("Missing lilToon skin slot on " + path);
        return renderer;
    }

    // Build step on the avatar copy, before Modular Avatar resolves reactive components. Every preset item of every
    // selector gets a Material Setter for the styled face and body atlases. The original style needs no rule: while
    // no rule is active, MA keeps the scene materials, which are the original atlases (or an outfit's replacement).
    internal static void AddMaterialSetters(BuildContext context)
    {
        var avatar = context.AvatarRootTransform;
        var items = avatar.GetComponentsInChildren<ModularAvatarMenuItem>(true)
            .Where(item => item.Control?.parameter?.name == Parameter && IsReachable(item.transform, avatar)).ToArray();
        if (items.Length == 0) return;
        var renderers = new[] { FaceRenderer(avatar), BodyRenderer(avatar) };
        var styled = new Material[renderers.Length, Styles.Length];
        Material Styled(int renderer, int style)
        {
            if (styled[renderer, style]) return styled[renderer, style];
            var material = CreateStyledMaterial(renderers[renderer], style, renderer == 0);
            context.AssetSaver.SaveAsset(material);
            return styled[renderer, style] = material;
        }
        foreach (var item in items)
        {
            int style = StyleOf(item);
            if (style == 0) continue;
            ModularPaletteBuilder.SetMaterials(item.gameObject,
                Enumerable.Range(0, renderers.Length).Select(r => ((Renderer)renderers[r], Slot, Styled(r, style))));
        }
    }

    // NDMF may still have EditorOnly objects. MA also ignores inactive items and submenus below the root.
    private static bool IsReachable(Transform node, Transform avatar)
    {
        for (; node && node != avatar; node = node.parent)
            if (!node.gameObject.activeSelf || node.CompareTag("EditorOnly")) return false;
        return true;
    }

    private static int StyleOf(ModularAvatarMenuItem item)
    {
        var control = item.Control;
        int style = Mathf.RoundToInt(control.value);
        if (item.automaticValue || Mathf.Abs(control.value - style) > 0.001f || style < 0 || style >= Styles.Length ||
            control.type != Control.ControlType.Button && control.type != Control.ControlType.Toggle)
            throw new InvalidOperationException("Unexpected " + Parameter + " menu item: " + item.name);
        return style;
    }

    private static Material CreateStyledMaterial(SkinnedMeshRenderer renderer, int style, bool face)
    {
        var source = renderer.sharedMaterials[Slot];
        string presetPath = face ? Styles[style].Face : Styles[style].Body;
        var preset = AssetDatabase.LoadAssetAtPath(presetPath, PresetType);
        if (!preset) throw new InvalidOperationException("Missing lilToon skin preset: " + presetPath);
        var styled = new Material(source) { name = source.name + " - " + Styles[style].Name };
        ApplyPreset(styled, preset);
        if (face && style == SexyHStyle)
        {
            // The vendor's face preset points to an absent normal map in both slots.
            // Use its supplied skin normal with the UV scales and strengths from the face preset.
            var normal = AssetDatabase.LoadAssetAtPath<Texture2D>(SexyH + "Texures/skin_N.png");
            if (!normal) throw new InvalidOperationException("Missing SexyH skin normal.");
            foreach (string property in new[] { "_BumpMap", "_MatCapBumpMap" })
                if (!styled.GetTexture(property)) styled.SetTexture(property, normal);
        }
        var atlas = source.GetTexture("_MainTex");
        if (!atlas || styled.GetTexture("_MainTex") != atlas)
            throw new InvalidOperationException("Skin preset did not preserve the atlas on " + renderer.name);
        return styled;
    }

    private static void ApplyPreset(Material material, Object preset)
    {
        // The generated copy is owned by NDMF. Leave Undo on the authoring scene untouched.
        applyPreset ??= PresetType.GetMethod("ApplyPreset", new[] { typeof(Material), PresetType, typeof(bool), typeof(bool) })
            ?? throw new InvalidOperationException("Restore the lilToon build material patch with python -m Tools.VpmPackages.restore.");
        applyPreset.Invoke(null, new object[] { material, preset, false, false });
    }

    internal static bool IsStyledMaterial(Material material) =>
        material && Styles.Skip(1).Any(style => material.name.EndsWith(" - " + style.Name, StringComparison.Ordinal));

    // Whether any clip of a compiled controller assigns a styled atlas, for example MA's Material Setter effects.
    internal static bool AnimatesStyledMaterial(AnimatorController controller) =>
        controller.animationClips.Distinct().Any(clip => AnimationUtility.GetObjectReferenceCurveBindings(clip)
            .SelectMany(binding => AnimationUtility.GetObjectReferenceCurve(clip, binding))
            .Any(key => key.value is Material material && IsStyledMaterial(material)));

    // Drives the compiled FX through every style and back to the original. Checks the published preference, the
    // Skins entry of the compiled settings menu and the evaluated face and body slots. Start at the default state.
    internal static void CheckCompiled(VRCAvatarDescriptor avatar, VRCExpressionsMenu settings, AnimatorControllerPlayable controller,
        PlayableGraph graph, Func<Texture, Texture, bool> matchesAtlas = null)
    {
        matchesAtlas ??= (expected, actual) => expected == actual;
        var choices = ModularMenuBuilder.PageControls(settings).Single(c => c.name == MenuName).subMenu.controls;
        var preference = avatar.expressionParameters.FindParameter(Parameter);
        if (preference == null || !preference.saved || !preference.networkSynced ||
            preference.valueType != VRCExpressionParameters.ValueType.Int || preference.bitWidth != BitWidth ||
            preference.defaultValue != 0 || choices.Count != Styles.Length)
            throw new InvalidOperationException("Invalid saved skin preference or Skins menu.");
        var renderers = new[] { FaceRenderer(avatar.transform), BodyRenderer(avatar.transform) };
        var stock = renderers.Select(r => r.sharedMaterials).ToArray();
        foreach (int index in Enumerable.Range(1, Styles.Length - 1).Append(0))
        {
            var style = Styles[index];
            var item = choices[index];
            if (item.name != style.Name || item.parameter?.name != Parameter || item.value != index ||
                item.type != (index == 0 ? Control.ControlType.Button : Control.ControlType.Toggle))
                throw new InvalidOperationException("Skin menu mapping failed for " + style.Name);
            SetSelector(controller, index);
            for (int tick = 0; tick < 8; tick++) graph.Evaluate(1f / 60f);
            for (int r = 0; r < renderers.Length; r++)
            {
                var materials = renderers[r].sharedMaterials;
                var actual = materials[Slot];
                if (!materials.Where((_, slot) => slot != Slot).SequenceEqual(stock[r].Where((_, slot) => slot != Slot)) ||
                    !ModularPaletteBuilder.IsUsable(actual) ||
                    !matchesAtlas(stock[r][Slot].GetTexture("_MainTex"), actual.GetTexture("_MainTex")))
                    throw new InvalidOperationException("Skin lost the atlas or changed another slot on " + renderers[r].name);
                if (index == 0 ? actual != stock[r][Slot] : actual == stock[r][Slot] || !actual.name.Contains(style.Name))
                    throw new InvalidOperationException("Skin material did not switch to " + style.Name + " on " + renderers[r].name);
                if (index > 0)
                {
                    string property = index == OishiiStyle ? "_MatCap2ndTex" : "_MatCapTex";
                    if (!actual.GetTexture(property) || (index == SexyHStyle && !actual.GetTexture("_BumpMap")))
                        throw new InvalidOperationException("Missing preset texture on " + actual.name);
                }
            }
        }
    }

    // MA2BT can turn the selector into a Float animator parameter while the expression parameter stays an Int.
    private static void SetSelector(AnimatorControllerPlayable controller, int value)
    {
        for (int i = 0; i < controller.GetParameterCount(); i++)
        {
            var parameter = controller.GetParameter(i);
            if (parameter.name != Parameter) continue;
            switch (parameter.type)
            {
                case AnimatorControllerParameterType.Int: controller.SetInteger(Parameter, value); return;
                case AnimatorControllerParameterType.Float: controller.SetFloat(Parameter, value); return;
                default: throw new InvalidOperationException("Unexpected animator type for " + Parameter + ": " + parameter.type);
            }
        }
        throw new InvalidOperationException("The compiled FX does not read " + Parameter);
    }
}
