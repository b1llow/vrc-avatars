using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

// Selestia's entry points to the shared skin module. ModularSkinPlugin applies the styles at build time.
internal static class SelestiaSkins
{
    internal const string Parameter = ModularSkinModule.Parameter;

    internal static void InstallMenu(Transform avatar, VRCExpressionsMenu settings) =>
        ModularSkinModule.InstallMenu(avatar, settings);

    internal static void Check(VRCAvatarDescriptor avatar, AnimatorControllerPlayable controller, PlayableGraph graph,
        Func<Texture, Texture, bool> matchesAtlas = null)
    {
        var settings = ModularMenuBuilder.PageControls(avatar.expressionsMenu).Single(c => c.name == "Avatar Settings").subMenu;
        ModularSkinModule.CheckCompiled(avatar, settings, controller, graph, matchesAtlas);
        Debug.Log("SELESTIA_SKINS_PASS default, Oishii, ReaSkin, SexyH, original face/body restore");
    }
}
