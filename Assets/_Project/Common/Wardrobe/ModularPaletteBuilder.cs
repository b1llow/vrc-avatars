using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

// Menu-driven material palettes as MA Material Setter rules: each selector item sets its own materials.
// The selector parameter's value range, not an animator, decides which palette is shown.
internal static class ModularPaletteBuilder
{
    // A removed palette asset leaves a missing reference on older scenes. Preserve other controllers,
    // including custom FX merges added to the same object after migration.
    internal static IEnumerable<ModularAvatarMergeAnimator> LegacyMerges(Transform owner, string guid) =>
        owner.GetComponents<ModularAvatarMergeAnimator>().Where(merge => !merge.animator ||
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(merge.animator, out string id, out long _) && id == guid);

    // One renderer material slot and the material that each palette entry assigns to it.
    internal sealed class PaletteSlot
    {
        internal readonly Renderer Renderer;
        internal readonly int Slot;
        internal readonly Material[] Materials;

        internal PaletteSlot(Renderer renderer, int slot, Material[] materials)
        {
            Renderer = renderer;
            Slot = slot;
            Materials = materials;
        }
    }

    internal static bool IsUsable(Material material) =>
        material && material.shader && material.shader.name != "Hidden/InternalErrorShader";

    // Some shops use stable renderer names, others reuse meshes while renaming the objects.
    internal static Dictionary<Renderer, Material[]> MapBy<TKey>(IReadOnlyDictionary<TKey, SkinnedMeshRenderer> worn,
        GameObject source, Func<SkinnedMeshRenderer, TKey> key,
        Func<SkinnedMeshRenderer, SkinnedMeshRenderer, Material[]> readMaterials = null)
    {
        var result = new Dictionary<Renderer, Material[]>();
        foreach (var renderer in source.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var id = key(renderer);
            if (id is null || !worn.TryGetValue(id, out var target))
                throw new InvalidDataException("Unmatched palette renderer " + source.name + "/" + renderer.name);
            result.Add(target, readMaterials == null ? renderer.sharedMaterials : readMaterials(renderer, target));
        }
        if (result.Count != worn.Count) throw new InvalidDataException("Incomplete palette " + source.name);
        return result;
    }

    internal static Dictionary<Renderer, Material[]> MapByPath(Transform instance, GameObject source,
        IEnumerable<Renderer> targets = null)
    {
        var result = new Dictionary<Renderer, Material[]>();
        foreach (var renderer in targets ?? instance.GetComponentsInChildren<Renderer>(true))
        {
            string path = AnimationUtility.CalculateTransformPath(renderer.transform, instance);
            var node = path.Length == 0 ? source.transform : source.transform.Find(path);
            var part = node ? (Renderer)node.GetComponent(renderer.GetType()) : null;
            if (!part) throw new InvalidDataException("Missing palette renderer " + source.name + "/" + path);
            result.Add(renderer, part.sharedMaterials);
        }
        return result;
    }

    internal static List<PaletteSlot> ChangingSlots(IReadOnlyList<Dictionary<Renderer, Material[]>> palettes, string label,
        Func<Material, bool> include = null, bool requireDefault = false)
    {
        var slots = new List<PaletteSlot>();
        if (palettes.Count < 2 || palettes.Any(p => p.Count != palettes[0].Count))
            throw new InvalidDataException("Incomplete palettes for " + label);
        foreach (var target in palettes[0].Keys)
        {
            var original = target.sharedMaterials;
            if (palettes.Any(p => !p.TryGetValue(target, out var materials) || materials.Length != original.Length))
                throw new InvalidDataException("Mismatched palette slots on " + label + "/" + target.name);
            for (int slot = 0; slot < original.Length; slot++)
            {
                var first = palettes[0][target][slot];
                if (include != null && (!first || !include(first))) continue;
                if (requireDefault && original[slot] != first)
                    throw new InvalidDataException("Wrong default palette on " + label + "/" + target.name + " slot " + slot);
                // Preserve authored particle/FX bindings and skip constant slots even on a multicolour renderer.
                if (palettes.All(p => p[target][slot] == original[slot])) continue;
                var materials = palettes.Select(p => p[target][slot]).ToArray();
                if (!materials.All(IsUsable))
                    throw new InvalidDataException("Incomplete materials on " + label + "/" + target.name + " slot " + slot);
                slots.Add(new PaletteSlot(target, slot, materials));
            }
        }
        if (slots.Count == 0) throw new InvalidDataException("No changing material slots for " + label);
        return slots;
    }

    // Start from the prefab's renderers, not extra accessories added to the instance.
    internal static List<PaletteSlot> SlotsFromVariants(Transform instance, IReadOnlyList<GameObject> variants,
        Func<Material, bool> include = null, bool includeParticles = false)
    {
        var targets = variants[0].GetComponentsInChildren<Renderer>(true)
            .Where(r => includeParticles || r is MeshRenderer || r is SkinnedMeshRenderer)
            .Where(r => include == null || r.sharedMaterials.Any(m => m && include(m)))
            .Select(r =>
            {
                string path = AnimationUtility.CalculateTransformPath(r.transform, variants[0].transform);
                var node = path.Length == 0 ? instance : instance.Find(path);
                var target = node ? (Renderer)node.GetComponent(r.GetType()) : null;
                if (!target) throw new InvalidDataException("Missing worn renderer " + instance.name + "/" + path);
                return target;
            }).ToArray();
        return ChangingSlots(variants.Select(v => MapByPath(instance, v, targets)).ToArray(), instance.name, include, true);
    }

    // Recolours by material role. Every slot that holds a role material of the default palette takes the
    // same role of each other palette, for example a front and a back hair material.
    internal static List<PaletteSlot> SlotsFromRoles(IEnumerable<Renderer> renderers, IReadOnlyList<Material[]> palettes, string label)
    {
        var slots = new List<PaletteSlot>();
        if (palettes.Count < 2 || palettes.Any(p => p.Length != palettes[0].Length || !p.All(IsUsable)))
            throw new InvalidDataException("Incomplete palette materials for " + label);
        var roles = new HashSet<int>();
        foreach (var renderer in renderers)
        {
            var materials = renderer.sharedMaterials;
            int found = 0;
            for (int slot = 0; slot < materials.Length; slot++)
            {
                int role = Array.IndexOf(palettes[0], materials[slot]);
                if (role < 0) continue;
                found++;
                roles.Add(role);
                if (palettes.Any(p => p[role] != materials[slot]))
                    slots.Add(new PaletteSlot(renderer, slot, palettes.Select(p => p[role]).ToArray()));
            }
            if (found == 0) throw new InvalidDataException("No default palette material to recolour on " + renderer.name + " for " + label);
        }
        if (roles.Count != palettes[0].Length) throw new InvalidDataException("Missing palette material slot on " + label);
        if (slots.Count == 0) throw new InvalidDataException("No changing material roles for " + label);
        return slots;
    }

    internal static ModularAvatarMaterialSetter SetMaterials(GameObject owner, IEnumerable<(Renderer Renderer, int Slot, Material Material)> entries)
    {
        if (!owner.TryGetComponent(out ModularAvatarMaterialSetter setter))
            setter = owner.AddComponent<ModularAvatarMaterialSetter>();
        setter.Inverted = false;
        setter.Objects = entries.Select(entry => new MaterialSwitchObject
        {
            Object = new AvatarObjectReference(entry.Renderer.gameObject), MaterialIndex = entry.Slot, Material = entry.Material
        }).ToList();
        EditorUtility.SetDirty(setter);
        return setter;
    }

    // Item i assigns entry i of every slot. The default item's rule matches the scene materials, which keeps
    // the selection explicit while the parameter holds its default.
    internal static void ApplyToItems(IReadOnlyList<ModularAvatarMenuItem> items, IReadOnlyList<PaletteSlot> slots)
    {
        if (slots.Any(slot => slot.Materials.Length != items.Count))
            throw new InvalidOperationException("Palette entries don't match the selector items.");
        for (int i = 0; i < items.Count; i++)
            SetMaterials(items[i].gameObject, slots.Select(slot => (slot.Renderer, slot.Slot, slot.Materials[i])));
    }

    internal static ModularAvatarMenuItem[] AddPalette(Transform parent, string parameter, IReadOnlyList<string> labels,
        IReadOnlyList<PaletteSlot> slots, bool firstIsButton = true, Func<int, Texture2D> icon = null)
    {
        var items = ModularMenuBuilder.SelectorItems(parent, parameter, labels, firstIsButton, icon);
        ApplyToItems(items, slots);
        return items;
    }

    // Whether each item's single Material Setter assigns exactly its palette entry to every slot.
    internal static bool Matches(IReadOnlyList<ModularAvatarMenuItem> items, IReadOnlyList<PaletteSlot> slots)
    {
        for (int i = 0; i < items.Count; i++)
        {
            var setters = items[i] ? items[i].GetComponents<ModularAvatarMaterialSetter>() : Array.Empty<ModularAvatarMaterialSetter>();
            if (setters.Length != 1 || setters[0].Inverted) return false;
            var actual = setters[0].Objects.Select(o => (o.Object.Get(setters[0]), o.MaterialIndex, o.Material));
            var expected = slots.Select(slot => (slot.Renderer.gameObject, slot.Slot, slot.Materials[i]));
            if (!actual.SequenceEqual(expected)) return false;
        }
        return true;
    }

    // The first count children of a palette submenu, which are its selector items in value order.
    internal static ModularAvatarMenuItem[] PaletteItems(Transform page, int count)
    {
        if (!page || page.childCount < count) throw new InvalidDataException("Incomplete palette menu " + (page ? page.name : "(missing)"));
        return Enumerable.Range(0, count).Select(i => page.GetChild(i).GetComponent<ModularAvatarMenuItem>() ??
            throw new InvalidDataException("Missing palette entry " + page.GetChild(i).name)).ToArray();
    }

    // Converts an existing selector to Material Setter rules: item i assigns palette entry i of every slot, and
    // item zero is the default. Returns whether anything changed.
    internal static bool ApplyPalette(IReadOnlyList<ModularAvatarMenuItem> items, IReadOnlyList<PaletteSlot> slots)
    {
        bool changed = false;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].isDefault == (i == 0)) continue;
            items[i].isDefault = i == 0;
            ModularRigUtility.RecordPrefabModification(items[i]);
            changed = true;
        }
        if (Matches(items, slots)) return changed;
        ApplyToItems(items, slots);
        foreach (var item in items) ModularRigUtility.RecordPrefabModification(item.GetComponent<ModularAvatarMaterialSetter>());
        return true;
    }

    // A selector on one saved Int: control i has value i, the first a default Button and the rest Toggles, and
    // each has exactly the Material Setter rule of its palette entry.
    internal static void ValidatePalette(IReadOnlyList<ModularAvatarMenuItem> items, string parameter, IReadOnlyList<string> labels,
        IReadOnlyList<PaletteSlot> slots, string label)
    {
        if (items.Count != labels.Count || slots.Count == 0) throw new InvalidDataException("Incomplete " + label);
        for (int i = 0; i < items.Count; i++)
        {
            var control = items[i].Control;
            var type = i == 0 ? Control.ControlType.Button : Control.ControlType.Toggle;
            if (control.name != labels[i] || control.type != type || control.parameter?.name != parameter || control.value != i ||
                items[i].automaticValue || items[i].isDefault != (i == 0))
                throw new InvalidDataException("Invalid entry " + i + " of " + label);
        }
        if (!Matches(items, slots))
            throw new InvalidDataException("The Material Setter rules of " + label + " don't match its palette. " +
                "Saved avatars made before the palettes used Material Setters need a scene upgrade.");
    }
}
