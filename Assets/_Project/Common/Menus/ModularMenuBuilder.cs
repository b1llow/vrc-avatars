using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;

// Modular Avatar menu authoring primitives shared by every avatar family.
internal static class ModularMenuBuilder
{
    internal const string MoreIcon = "Packages/nadena.dev.modular-avatar/Runtime/Icons/Icon_More_A.png";

    internal static GameObject Child(Transform parent, string name)
    {
        var child = new GameObject(name);
        child.transform.SetParent(parent, false);
        return child;
    }

    internal static Transform EnsureChild(Transform parent, string name)
    {
        var existing = parent.Find(name);
        return existing ? existing : Child(parent, name).transform;
    }

    // Published selectors use fixed values, including zero. MA must not allocate new values.
    internal static ModularAvatarMenuItem Item(Transform parent, Control control)
    {
        var item = Child(parent, string.IsNullOrEmpty(control.name) ? " " : control.name).AddComponent<ModularAvatarMenuItem>();
        item.Control = new Control
        {
            name = control.name, type = control.type, icon = control.icon, value = control.value, style = control.style,
            subMenu = control.subMenu, parameter = new Control.Parameter { name = control.parameter?.name },
            subParameters = control.subParameters?.Select(p => new Control.Parameter { name = p?.name }).ToArray()
                ?? Array.Empty<Control.Parameter>(), labels = control.labels?.ToArray() ?? Array.Empty<Control.Label>()
        };
        item.MenuSource = SubmenuSource.MenuAsset;
        item.automaticValue = false;
        return item;
    }

    internal static Control Choice(string label, string parameter, int value, Texture2D icon = null,
        Control.ControlType type = Control.ControlType.Toggle) => new Control
    {
        name = label, type = type, icon = icon, value = value, parameter = new Control.Parameter { name = parameter }
    };

    internal static ModularAvatarMenuItem Submenu(Transform parent, string label, Texture2D icon = null)
    {
        var item = Item(parent, new Control { name = label, type = Control.ControlType.SubMenu, icon = icon });
        item.MenuSource = SubmenuSource.Children;
        return item;
    }

    // A submenu whose content is a VRCExpressionsMenu asset, such as an empty anchor for other installers.
    internal static ModularAvatarMenuItem AssetSubmenu(Transform parent, string label, VRCExpressionsMenu asset, Texture2D icon = null) =>
        Item(parent, new Control { name = label, type = Control.ControlType.SubMenu, icon = icon, subMenu = asset });

    // A submenu installed into a fixed menu, which owns the module's MA parameter declarations.
    internal static ModularAvatarMenuItem InstalledSubmenu(Transform parent, string label, VRCExpressionsMenu target,
        Texture2D icon = null, params ParameterConfig[] parameters)
    {
        var item = Submenu(parent, label, icon);
        item.gameObject.AddComponent<ModularAvatarMenuInstaller>().installTargetMenu = target;
        item.gameObject.AddComponent<ModularAvatarParameters>().parameters = parameters.ToList();
        return item;
    }

    // A submenu at another menu position that lists the direct children of a module elsewhere in the avatar.
    // The module keeps its parameters and reactive rules at its own scope. Its children must stay active.
    internal static ModularAvatarMenuItem ProxySubmenu(Transform parent, string label, GameObject childrenSource, Texture2D icon = null)
    {
        var entry = parent.Find(label);
        var item = entry ? entry.GetComponent<ModularAvatarMenuItem>() : Submenu(parent, label, icon);
        if (!item || item.MenuSource != SubmenuSource.Children || item.Control.type != Control.ControlType.SubMenu)
            throw new InvalidOperationException("Unexpected control at " + AnimationUtility.CalculateTransformPath(parent, null) + "/" + label);
        item.menuSource_otherObjectChildren = childrenSource;
        var installer = childrenSource.GetComponent<ModularAvatarMenuInstaller>();
        if (installer) Object.DestroyImmediate(installer);
        return item;
    }

    internal static bool IsProxyOf(ModularAvatarMenuItem item, GameObject childrenSource) =>
        item && item.MenuSource == SubmenuSource.Children && item.Control.type == Control.ControlType.SubMenu &&
        item.menuSource_otherObjectChildren == childrenSource && !childrenSource.GetComponent<ModularAvatarMenuInstaller>();

    // One control per value on one Int parameter. Value zero is usually a Button so it can't be toggled off.
    internal static ModularAvatarMenuItem[] SelectorItems(Transform parent, string parameter, IReadOnlyList<string> labels,
        bool firstIsButton = true, Func<int, Texture2D> icon = null, bool markDefault = true)
    {
        var items = new ModularAvatarMenuItem[labels.Count];
        for (int i = 0; i < labels.Count; i++)
        {
            var type = i == 0 && firstIsButton ? Control.ControlType.Button : Control.ControlType.Toggle;
            items[i] = Item(parent, Choice(labels[i], parameter, i, icon?.Invoke(i), type));
            if (markDefault) items[i].isDefault = i == 0;
        }
        return items;
    }

    // MA Int parameters hold 2 to 8 bits. Values run from zero to count - 1.
    internal static int RequiredIntBits(int count)
    {
        if (count < 1 || count > 256) throw new ArgumentOutOfRangeException(nameof(count));
        int bits = 1;
        while ((1 << bits) < count) bits++;
        return Math.Max(2, bits);
    }

    internal static ParameterConfig SavedInt(string name, int bitWidth, int defaultValue = 0) => new ParameterConfig
    {
        nameOrPrefix = name, syncType = ParameterSyncType.Int, bitWidth = bitWidth, saved = true,
        defaultValue = defaultValue, hasExplicitDefaultValue = true
    };

    internal static ParameterConfig SavedBool(string name, bool defaultValue) => new ParameterConfig
    {
        nameOrPrefix = name, syncType = ParameterSyncType.Bool, saved = true,
        defaultValue = defaultValue ? 1 : 0, hasExplicitDefaultValue = true
    };

    // A synchronized-type parameter that only this client reads, such as a transient menu request.
    internal static ParameterConfig LocalInt(string name, int bitWidth) => new ParameterConfig
    {
        nameOrPrefix = name, syncType = ParameterSyncType.Int, bitWidth = bitWidth, localOnly = true, saved = false,
        defaultValue = 0, hasExplicitDefaultValue = true
    };

    internal static ParameterConfig FromExpressionParameter(VRCExpressionParameters.Parameter parameter, ParameterSyncType type) => new ParameterConfig
    {
        nameOrPrefix = parameter.name, syncType = type, saved = parameter.saved, localOnly = !parameter.networkSynced,
        defaultValue = parameter.defaultValue, hasExplicitDefaultValue = true, bitWidth = parameter.bitWidth,
        useCustomLerpDuration = parameter.useCustomLerpDuration, customLerpDuration = parameter.customLerpDuration,
        representation = parameter.flippedRepresentation && type == ParameterSyncType.Float
            ? ParameterRepresentation.Unsigned : ParameterRepresentation.Default
    };

    // Adds or replaces the declaration with the same name. Returns whether the component changed.
    internal static bool SetParameter(ModularAvatarParameters owner, ParameterConfig config)
    {
        int index = owner.parameters.FindIndex(p => p.nameOrPrefix == config.nameOrPrefix);
        if (index >= 0 && owner.parameters[index].Equals(config)) return false;
        if (index >= 0) owner.parameters[index] = config;
        else owner.parameters.Add(config);
        EditorUtility.SetDirty(owner);
        return true;
    }

    // Narrows the network width or representation of an existing declaration, as fitted to its value range.
    internal static bool SetParameterWidth(ModularAvatarParameters module, string name, ParameterSyncType expected, int bitWidth,
        ParameterRepresentation? representation = null)
    {
        int index = module.parameters.FindIndex(p => p.nameOrPrefix == name);
        if (index < 0) return false;
        var parameter = module.parameters[index];
        if (parameter.syncType != expected)
            throw new InvalidOperationException("Unexpected " + name + " parameter type: " + parameter.syncType);
        if (parameter.bitWidth == bitWidth && (representation == null || parameter.representation == representation)) return false;
        parameter.bitWidth = bitWidth;
        if (representation != null) parameter.representation = representation.Value;
        module.parameters[index] = parameter;
        ModularRigUtility.RecordPrefabModification(module);
        return true;
    }

    internal static ParameterConfig RequireParameter(ModularAvatarParameters owner, string name, ParameterSyncType type,
        int bitWidth, bool saved, bool localOnly, float defaultValue)
    {
        var matches = owner ? owner.parameters.Where(p => p.nameOrPrefix == name).Take(2).ToArray() : Array.Empty<ParameterConfig>();
        var parameter = matches.Length == 1 ? matches[0] : default;
        if (matches.Length != 1 || parameter.syncType != type || parameter.saved != saved || parameter.localOnly != localOnly ||
            !parameter.hasExplicitDefaultValue || Math.Abs(parameter.defaultValue - defaultValue) > 1e-6f ||
            type != ParameterSyncType.Bool && parameter.bitWidth != bitWidth)
            throw new InvalidOperationException("Invalid MA parameter declaration for " + name);
        return parameter;
    }

    // MA keeps seven controls on each overflow page and links the next page with its More submenu.
    // Follow only page links, preserving the distinction between a nested feature and its siblings.
    internal static IEnumerable<Control> PageControls(VRCExpressionsMenu menu)
    {
        var visited = new HashSet<VRCExpressionsMenu>();
        while (menu)
        {
            if (!visited.Add(menu) || menu.controls.Count > VRCExpressionsMenu.MAX_CONTROLS)
                throw new InvalidOperationException("Invalid expression menu page: " + menu.name);
            var more = menu.controls.LastOrDefault();
            bool continued = menu.controls.Count == VRCExpressionsMenu.MAX_CONTROLS && more.name == "More" &&
                more.type == Control.ControlType.SubMenu && more.subMenu && more.icon &&
                AssetDatabase.GetAssetPath(more.icon) == MoreIcon;
            foreach (var control in menu.controls.Take(continued ? menu.controls.Count - 1 : menu.controls.Count))
                yield return control;
            menu = continued ? more.subMenu : null;
        }
    }

    // Every control below a menu, depth first, with its slash-separated label path. Shared submenus appear once.
    internal static IEnumerable<(Control Control, string Path)> AllControls(VRCExpressionsMenu root)
    {
        var visited = new HashSet<VRCExpressionsMenu>();
        var pending = new Stack<(VRCExpressionsMenu Menu, string Path)>();
        pending.Push((root, ""));
        while (pending.Count > 0)
        {
            var (menu, path) = pending.Pop();
            if (!menu || !visited.Add(menu)) continue;
            foreach (var control in menu.controls)
            {
                string label = path.Length == 0 ? control.name : path + "/" + control.name;
                yield return (control, label);
                if (control.type == Control.ControlType.SubMenu && control.subMenu) pending.Push((control.subMenu, label));
            }
        }
    }

    internal static VRCExpressionsMenu FindSubmenu(VRCExpressionsMenu root, string label) =>
        root ? PageControls(root).SingleOrDefault(c => c.name == label && c.type == Control.ControlType.SubMenu)?.subMenu : null;

    // Multiple controls can intentionally share a parameter. Keep their original layout and declaration.
    internal static Control UniqueControl(VRCExpressionsMenu menu, Func<Control, bool> matches)
    {
        var candidates = menu.controls.Where(matches).Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    internal static Control ParameterControl(VRCExpressionsMenu menu, string name) => UniqueControl(menu, c =>
        c.parameter?.name == name || c.subParameters?.Any(p => p?.name == name) == true);

    // A build-only menu copy with the source name, owned by the NDMF build.
    internal static VRCExpressionsMenu BuildCopy(BuildContext context, VRCExpressionsMenu source)
    {
        var copy = Object.Instantiate(source);
        copy.name = source.name;
        context.AssetSaver.SaveAsset(copy);
        return copy;
    }

    // After cloning menu assets, point submenus, MA menu items and installers at the clones.
    internal static void RetargetMenus(GameObject avatar, IReadOnlyDictionary<VRCExpressionsMenu, VRCExpressionsMenu> replacements)
    {
        foreach (var menu in replacements.Values)
            foreach (var control in menu.controls)
                if (control.subMenu && replacements.TryGetValue(control.subMenu, out var copy)) control.subMenu = copy;
        foreach (var item in avatar.GetComponentsInChildren<ModularAvatarMenuItem>(true))
            if (item.Control != null && item.Control.subMenu && replacements.TryGetValue(item.Control.subMenu, out var copy))
                item.Control.subMenu = copy;
        foreach (var installer in avatar.GetComponentsInChildren<ModularAvatarMenuInstaller>(true))
            if (installer.installTargetMenu && replacements.TryGetValue(installer.installTargetMenu, out var copy))
                installer.installTargetMenu = copy;
    }

    // Drops compiled root entries with the given label whose submenu ended up empty, for example Actions after
    // every feature moved to Avatar Settings. Only temporary build pages are edited.
    internal static int RemoveEmptySubmenu(BuildContext context, VRCExpressionsMenu root, string label)
    {
        int removed = 0;
        foreach (var entry in PageControls(root).Where(c => c.name == label && c.subMenu && !PageControls(c.subMenu).Any()).ToArray())
        {
            var page = root;
            while (!page.controls.Contains(entry)) page = page.controls.Last().subMenu;
            if (!context.IsTemporaryAsset(page)) throw new InvalidOperationException("Expected a compiled root menu page.");
            page.controls.Remove(entry);
            removed++;
        }
        return removed;
    }

    internal static VRCExpressionsMenu LoadOrCreateMenu(string assetPath, bool clear)
    {
        var menu = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(assetPath);
        if (!menu)
        {
            menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            AssetDatabase.CreateAsset(menu, assetPath);
        }
        if (clear) menu.controls = new List<Control>();
        EditorUtility.SetDirty(menu);
        return menu;
    }
}
