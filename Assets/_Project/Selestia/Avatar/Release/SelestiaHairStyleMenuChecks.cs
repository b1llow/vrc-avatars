using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

internal static class SelestiaHairStyleMenuChecks
{
    // Exercise the controls and state behaviours loaded from the exported runtime bundle.
    // Edit Mode has no VRChat client, so service its SDK parameter-driver callback on this clone.
    internal static void Check(GameObject prefab)
    {
        var stage = EditorSceneManager.NewPreviewScene();
        try
        {
            var clone = UnityEngine.Object.Instantiate(prefab, new InstantiateParameters { scene = stage });
            var avatar = clone.GetComponent<VRCAvatarDescriptor>();
            var hair = SelestiaModularMenu.PageControls(avatar.expressionsMenu)
                .Single(c => c.name == SelestiaHairSetup.MenuName).subMenu;
            var styles = SelestiaModularMenu.PageControls(hair).ToArray();
            var external = styles.Skip(1).ToArray();
            var parameters = avatar.expressionParameters;
            var request = parameters.FindParameter(SelestiaHairStyleMenu.Open);
            Require(request != null && !request.saved && !request.networkSynced && request.defaultValue == 0,
                "The hairstyle menu request must be local and transient.");
            foreach (var style in styles)
            {
                int index = Array.IndexOf(SelestiaHairStyleMenu.Styles, style.name);
                Require(index >= 0 && style.type == Control.ControlType.SubMenu && style.subMenu &&
                    style.parameter?.name == request.name && style.value == index + 1,
                    "Incorrect palette entry for " + style.name);
            }
            Require(styles[0].name == SelestiaHairAccessories.StockStyle && styles.Select(s => s.name).Distinct().Count() == styles.Length,
                "Wrong stock hairstyle or duplicate style entries.");
            if (external.Length == 0) return;

            var animator = clone.GetComponent<Animator>();
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.applyRootMotion = false;
            animator.runtimeAnimatorController = avatar.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
            var inputs = animator.parameters.ToDictionary(p => p.name);
            float Read(string name) => inputs[name].type switch {
                AnimatorControllerParameterType.Int => animator.GetInteger(name),
                AnimatorControllerParameterType.Float => animator.GetFloat(name),
                AnimatorControllerParameterType.Bool => animator.GetBool(name) ? 1 : 0,
                _ => throw new InvalidDataException("Unsupported hair input " + name)
            };
            void Set(string name, float value)
            {
                switch (inputs[name].type)
                {
                    case AnimatorControllerParameterType.Int: animator.SetInteger(name, Mathf.RoundToInt(value)); break;
                    case AnimatorControllerParameterType.Float: animator.SetFloat(name, value); break;
                    case AnimatorControllerParameterType.Bool: animator.SetBool(name, value != 0); break;
                    default: throw new InvalidDataException("Unsupported hair input " + name);
                }
            }
            void Tick()
            {
                for (int i = 0; i < 10; i++) animator.Update(1f / 60f);
            }
            var names = new HashSet<string> { SelestiaFancyHair.Color, SelestiaHairSetup.Lavender, SelestiaHairSetup.Request,
                SelestiaHairStyleMenu.FancyMemory, SelestiaHairStyleMenu.HushMemory };
            void Apply(VRC_AvatarParameterDriver driver, Animator owner)
            {
                if (owner != animator || (driver.localOnly && Read("IsLocal") == 0)) return;
                foreach (var item in driver.parameters.Where(p => names.Contains(p.name)))
                {
                    if (item.type == VRC_AvatarParameterDriver.ChangeType.Copy && !item.convertRange) Set(item.name, Read(item.source));
                    else if (item.type == VRC_AvatarParameterDriver.ChangeType.Set) Set(item.name, item.value);
                    else throw new InvalidDataException("Unexpected hair parameter driver on " + item.name);
                }
            }
            void Open(Control style)
            {
                Set(style.parameter.name, style.value);
                Tick();
            }
            void Back()
            {
                Set(request.name, 0);
                Tick();
            }
            void Expect(int value, string action) => Require(Read(SelestiaFancyHair.Color) == value,
                action + " produced palette " + Read(SelestiaFancyHair.Color) + ", expected " + value);
            VRC_AvatarParameterDriver.OnApplySettings += Apply;
            try
            {
                animator.Rebind();
                Set("IsLocal", 1);
                Set(SelestiaHairSetup.Lavender, 1);
                var expected = new Dictionary<string, int>();
                foreach (var style in external)
                {
                    bool fancy = style.name == SelestiaFancyHair.Root;
                    var memory = parameters.FindParameter(fancy ? SelestiaHairStyleMenu.FancyMemory : SelestiaHairStyleMenu.HushMemory);
                    int first = fancy ? 1 : SelestiaHushHair.FirstColor;
                    Require(memory != null && memory.saved && !memory.networkSynced && memory.defaultValue == first,
                        "Incorrect stored color definition for " + style.name);
                    Set(memory.name, first);
                    expected.Add(style.name, first);
                }
                // Existing owners can arrive with a non-default legacy color and no separate palette memories.
                var firstStyle = external[0];
                int previous = expected[firstStyle.name] + 2;
                Set(SelestiaFancyHair.Color, previous);
                expected[firstStyle.name] = previous;
                Tick();
                foreach (var style in external)
                {
                    Open(style);
                    Expect(expected[style.name], "Opening " + style.name);
                    var last = SelestiaModularMenu.PageControls(style.subMenu).SelectMany(page =>
                        SelestiaModularMenu.PageControls(page.subMenu)).Last();
                    Set(last.parameter.name, last.value);
                    Tick();
                    if (last.type == Control.ControlType.Button) { Set(last.parameter.name, 0); Tick(); }
                    int chosen = style.name == SelestiaFancyHair.Root ? SelestiaFancyHair.Colors :
                        SelestiaHushHair.FirstColor + SelestiaHushHair.Colors.Length - 1;
                    expected[style.name] = chosen;
                    Expect(chosen, "Selecting " + last.name);
                    Back();
                    Expect(chosen, "Leaving " + style.name);
                }
                Open(styles[0]);
                Back();
                Expect(0, "Returning to stock");
                Require(Read(SelestiaHairSetup.Lavender) == 1, "Opening the stock palette reset its saved highlight.");
                foreach (var style in external)
                {
                    Open(style);
                    Back();
                    Expect(expected[style.name], "Recalling " + style.name);
                }
                Set("IsLocal", 0);
                Open(styles[0]);
                Expect(expected[external.Last().name], "A remote menu request");
            }
            finally { VRC_AvatarParameterDriver.OnApplySettings -= Apply; }
        }
        finally { EditorSceneManager.ClosePreviewScene(stage); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
