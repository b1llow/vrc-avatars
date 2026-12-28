using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

public sealed class SelestiaVariantClothes
{
    internal string Folder { get; }
    internal readonly ModularAvatarMenuItem Menu;
    internal readonly AnimatorController Fx;
    private readonly ModularWardrobeBuilder wardrobe;

    internal SelestiaVariantClothes(GameObject outfit, string folder, Texture2D icon = null)
    {
        Folder = folder;
        Menu = ModularMenuBuilder.Submenu(outfit.transform, "衣服", icon);
        Menu.gameObject.AddComponent<ModularAvatarMenuInstaller>();
        var parameters = Menu.gameObject.AddComponent<ModularAvatarParameters>();
        parameters.parameters = new List<ParameterConfig>();
        Fx = AnimatorController.CreateAnimatorControllerAtPath(Folder + "/Clothing.controller");
        var merge = Menu.gameObject.AddComponent<ModularAvatarMergeAnimator>();
        merge.animator = Fx;
        merge.pathMode = MergeAnimatorPathMode.Absolute;
        merge.matchAvatarWriteDefaults = true;
        wardrobe = new ModularWardrobeBuilder(Menu.transform, parameters, Fx);
    }

    public static SelestiaVariantClothes Add(GameObject outfit, string key, string folder,
        Dictionary<string, GameObject[]> parts, Dictionary<string, Dictionary<Renderer, Material[]>> palettes,
        Func<string, ModularAvatarObjectToggle> authoredToggle = null)
    {
        var module = new SelestiaVariantClothes(outfit, folder);
        string prefix = "SV_" + key + "_";
        string reset = prefix + "Wear";
        module.AddResetButton(reset, "穿全套");
        int index = 0;
        foreach (var part in parts)
        {
            if (part.Value.Length == 0 || part.Value.Any(obj => !obj || !obj.transform.IsChildOf(outfit.transform)))
                throw new InvalidOperationException("Invalid clothing part: " + part.Key);
            module.AddPart(part.Key, prefix + "Part" + index++, part.Value, part.Value[0].activeSelf,
                authorToggle: authoredToggle?.Invoke(part.Key));
        }
        if (palettes.Count > 1)
        {
            var current = palettes.FirstOrDefault(p => p.Value.Count > 0 &&
                p.Value.All(r => r.Key.sharedMaterials.SequenceEqual(r.Value))).Key ?? palettes.Keys.First();
            module.AddColors(prefix + "Color", palettes.OrderByDescending(p => p.Key == current), true);
        }
        module.FinishReset(reset);
        return module;
    }

    internal void AddResetButton(string name, string label, Texture2D icon = null) => wardrobe.AddResetButton(name, label, icon);

    internal void AddPart(string label, string parameter, GameObject[] targets, bool initial,
        Texture2D icon = null, bool? reset = null, ModularAvatarObjectToggle authorToggle = null)
    {
        if (!authorToggle)
        {
            wardrobe.AddPart(label, parameter, targets, initial, icon: icon, reset: reset);
            return;
        }
        // Keep the author's hide rule and icon. The existing saved bool means the part is worn.
        if (!initial || authorToggle.Objects.Any(o => o.Active) ||
            !new HashSet<GameObject>(authorToggle.Objects.Select(o => o.Object.Get(authorToggle))).SetEquals(targets))
            throw new InvalidOperationException("The clothing group differs from its authored Object Toggle: " + label);
        wardrobe.Declare(parameter, ParameterSyncType.Bool, 1);
        wardrobe.AddResetValue(parameter, (reset ?? initial) ? 1 : 0);
        var item = authorToggle.GetComponent<ModularAvatarMenuItem>();
        var choice = ModularMenuBuilder.Choice(label, parameter, 1, item.Control.icon);
        item.Control = choice;
        item.label = label;
        authorToggle.Inverted = true;
        var installer = item.GetComponent<ModularAvatarMenuInstaller>();
        if (installer) UnityEngine.Object.DestroyImmediate(installer);
        item.transform.SetParent(Menu.transform, false);
        item.automaticValue = false;
        item.isDefault = initial;
        wardrobe.Register(label, item);
    }

    internal void AddColors(string parameter, IEnumerable<KeyValuePair<string, Dictionary<Renderer, Material[]>>> palettes,
        bool resetColor, Texture2D icon = null, Func<int, Texture2D> colorIcon = null) =>
        // Zero selects the SDK default width used by the published SV_* and NC_Color selectors.
        wardrobe.AddColors(parameter, palettes, resetColor, icon, colorIcon, bitWidth: 0);

    internal void AddRolePalette(Transform parent, string label, string parameter, string[] labels,
        IReadOnlyList<ModularPaletteBuilder.PaletteSlot> slots)
    {
        wardrobe.Declare(parameter, ParameterSyncType.Int, 0, bitWidth: ModularMenuBuilder.RequiredIntBits(labels.Length));
        wardrobe.AddResetValue(parameter, 0);
        var submenu = ModularMenuBuilder.Submenu(parent, label).transform;
        ModularPaletteBuilder.AddPalette(submenu, parameter, labels, slots, firstIsButton: false);
    }

    internal void AddShape(string label, SkinnedMeshRenderer renderer, string shape, float off, float on) =>
        wardrobe.AddShape(label, renderer, shape, off, on);

    internal void FitBody(string label, SkinnedMeshRenderer body, string shape) =>
        ModularWardrobeBuilder.AddShapeRule(wardrobe[label], body, shape, 100);

    internal void AddPhysicsSwitch(string label, IReadOnlyDictionary<EditorCurveBinding, (bool off, bool on)> bindings) =>
        wardrobe.AddPhysicsSwitch(label, bindings);

    internal void FinishReset(string reset)
    {
        wardrobe.FinishReset(reset);
        SelestiaLogicMotions.Repair(Fx);
        EditorUtility.SetDirty(Fx);
    }
}
