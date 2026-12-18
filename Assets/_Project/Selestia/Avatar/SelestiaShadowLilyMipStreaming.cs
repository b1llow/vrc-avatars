using UnityEditor;
using UnityEngine;

// Selects the builds that ModularMipStreamingPlugin fixes. That plugin keeps this class's former NDMF plugin name.
public static class SelestiaShadowLilyMipStreaming
{
    [InitializeOnLoadMethod]
    private static void RegisterScopes()
    {
        // Selestia outfit variants, identified by their pinned blueprints.
        SelestiaBuildMenus.ResolveAvatar = avatar => SelestiaAvatars.TryGetKey(avatar, out var key) ? key : null;
        ModularMipStreamingPlugin.RegisterScope(SelestiaBuildMenus.GetBuildKey);
    }

    internal static string ValidateBundle(GameObject avatar) => ValidateBundle(avatar, "ShadowLily");

    internal static string ValidateBundle(GameObject avatar, string key) => ModularMipStreamingPlugin.ValidateBundle(avatar, key);
}
