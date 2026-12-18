using System;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;

public static class SelestiaModularMenuChecks
{
    [MenuItem("Selestia/Validate Customized Legacy Menus")]
    public static void VerifyCustomMigration()
    {
        // An isolated fixture exercises the authoring conversion, including the rewritten private menu assets.
        string guid = AssetDatabase.CreateFolder("Assets", "SelestiaMenuCheck-" + Guid.NewGuid().ToString("N"));
        string folder = AssetDatabase.GUIDToAssetPath(guid);
        var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            void Check(string label, int brightness, int afk, int halos, bool renameAnimes)
            {
                var root = new GameObject(label);
                SceneManager.MoveGameObjectToScene(root, scene);
                var avatar = root.AddComponent<VRCAvatarDescriptor>();
                new GameObject(SelestiaHairSetup.Feature).transform.SetParent(root.transform, false);
                // This fixture uses a stock outfit so the legacy and modular halo share the same parameter.
                new GameObject("Selestia_costume_main").transform.SetParent(root.transform, false);
                VRCExpressionsMenu Menu(string name)
                {
                    var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
                    AssetDatabase.CreateAsset(menu, folder + "/" + label + name + ".asset");
                    return menu;
                }
                var menu = avatar.expressionsMenu = Menu("Root");
                var settings = Menu("Settings");
                var actions = Menu("Actions");
                menu.controls.Add(new Control { name = "Avatar Settings", type = Control.ControlType.SubMenu, subMenu = settings });
                menu.controls.Add(new Control { name = renameAnimes ? "My animations" : "Animes", type = Control.ControlType.SubMenu, subMenu = actions });
                var parameters = avatar.expressionParameters = ScriptableObject.CreateInstance<VRCExpressionParameters>();
                const string light = SelestiaExpressionControls.Brightness;
                const string manual = SelestiaExpressionControls.ManualAfk;
                const string ribbon = SelestiaHairAccessories.Ribbon;
                parameters.parameters = new[] { light, manual, "Halo", ribbon }.Select(name => new VRCExpressionParameters.Parameter
                {
                    name = name, saved = true, networkSynced = false, defaultValue = name == light ? 0.25f : 1,
                    valueType = name == light ? VRCExpressionParameters.ValueType.Float : VRCExpressionParameters.ValueType.Bool
                }).ToArray();
                AssetDatabase.CreateAsset(parameters, folder + "/" + label + "Params.asset");
                for (int i = 0; i < brightness; i++) settings.controls.Add(new Control { name = "Custom light " + i,
                    type = Control.ControlType.RadialPuppet, subParameters = new[] { new Control.Parameter { name = light } } });
                void Toggles(VRCExpressionsMenu target, string parameter, int count)
                {
                    for (int i = 0; i < count; i++) target.controls.Add(new Control { name = "Custom " + parameter + " " + i,
                        type = Control.ControlType.Toggle, parameter = new Control.Parameter { name = parameter }, value = 1 });
                }
                Toggles(settings, "Halo", halos);
                Toggles(actions, manual, afk);
                if (halos == 0)
                {
                    var declared = parameters.parameters;
                    parameters.parameters = declared.Where(p => p.name != "Halo" && p.name != ribbon).ToArray();
                    if (SelestiaMainMenus.HeadwearLayout(avatar, out _) != SelestiaMainMenus.Headwear.Removed)
                        throw new InvalidOperationException("A source without any headwear control or declaration requires a headwear module.");
                    parameters.parameters = declared;
                }
                var originalSettings = settings.controls.ToArray();
                var originalActions = actions.controls.ToArray();
                SelestiaModularMenu.ExtractAuthoring(avatar, folder);
                var moved = root.GetComponentsInChildren<ModularAvatarParameters>(true).SelectMany(m => m.parameters).ToArray();
                void Parameter(string name, bool converted)
                {
                    if ((parameters.FindParameter(name) != null) == converted || moved.Count(p => p.nameOrPrefix == name) != (converted ? 1 : 0))
                        throw new InvalidOperationException(label + " lost or duplicated expression parameter " + name);
                }
                Parameter(light, brightness == 1);
                Parameter(manual, afk == 1 && !renameAnimes);
                Parameter("Halo", halos == 1);
                Parameter(ribbon, halos == 1);
                var expectedSettings = originalSettings.Where(c => c.type == Control.ControlType.RadialPuppet ? brightness != 1 : halos != 1);
                var expectedActions = originalActions.Where(c => afk != 1 || renameAnimes);
                if (!settings.controls.SequenceEqual(expectedSettings) || !actions.controls.SequenceEqual(expectedActions))
                    throw new InvalidOperationException(label + " discarded a customized control or changed its order");
                if (brightness == 1 && !moved.Any(p => p.nameOrPrefix == light && p.localOnly && p.saved && p.defaultValue == 0.25f))
                    throw new InvalidOperationException("The migrated radial lost its saved default or sync policy");
            }
            Check("Renamed", 2, 1, 1, true);
            Check("Missing", 1, 0, 0, false);
            Check("Duplicate", 0, 2, 2, false);
            Check("Single", 1, 1, 1, false);
            Debug.Log("SELESTIA_CUSTOM_MENU_MIGRATION_PASS renamed, missing, duplicated and unique controls");
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
            AssetDatabase.DeleteAsset(folder);
        }
    }

    [MenuItem("Selestia/Validate Modular Menu Pagination and Removal")]
    public static void Verify()
    {
        var scene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.ScenePath("Original"));
        try
        {
            var avatar = SelestiaOutfitVariants.Avatar(scene).GetComponent<VRCAvatarDescriptor>();
            SelestiaModularMenu.Install(avatar);
            foreach (string name in new[] { SelestiaSkins.Parameter, SelestiaExpressionControls.Brightness })
            {
                var owner = avatar.GetComponentsInChildren<ModularAvatarParameters>(true)
                    .Single(p => p.parameters.Any(c => c.nameOrPrefix == name));
                Object.DestroyImmediate(owner.gameObject);
            }

            var actions = avatar.expressionsMenu.controls.Single(c => c.name == "Actions").subMenu;
            var sourceCount = actions.controls.Count;
            var overflow = new GameObject("Extra actions");
            overflow.transform.SetParent(avatar.transform, false);
            overflow.transform.SetAsFirstSibling();
            overflow.AddComponent<ModularAvatarMenuInstaller>().installTargetMenu = actions;
            overflow.AddComponent<ModularAvatarMenuGroup>();
            var labels = Enumerable.Range(1, VRCExpressionsMenu.MAX_CONTROLS * 2).Select(i => "Extra action " + i).ToArray();
            foreach (var label in labels)
                SelestiaModularMenu.Item(overflow.transform, new Control { name = label, type = Control.ControlType.Button,
                    parameter = new Control.Parameter { name = SelestiaHairSetup.Request }, value = 1 });

            // A generated variant is a base prefab plus an outfit prefab. Process the detached build clone.
            var source = avatar;
            var build = AvatarPreviewBuild.CompilePreview(avatar.gameObject, scene, out var compiled);
            if (!build.Successful) throw new InvalidOperationException("NDMF reported an error during the menu removal and pagination check.");
            avatar = compiled.GetComponent<VRCAvatarDescriptor>();
            var root = avatar.expressionsMenu;
            var settings = root.controls.Single(c => c.name == "Avatar Settings").subMenu;
            var resultActions = root.controls.Single(c => c.name == "Actions").subMenu;
            var entries = SelestiaModularMenu.PageControls(resultActions).ToArray();
            var fly = SelestiaModularMenu.PageControls(settings).Single(c => c.name == "Fly");
            var fx = (AnimatorController)avatar.baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
            // Skin styles reach the FX as MA Material Setter effects, so look for their materials as well as the legacy layer.
            if (avatar.expressionParameters.FindParameter(SelestiaSkins.Parameter) != null ||
                avatar.expressionParameters.FindParameter(SelestiaExpressionControls.Brightness) != null ||
                SelestiaModularMenu.PageControls(settings).Any(c => c.name == "Skins" || c.name == "Brightness") ||
                fx.layers.Any(l => l.name == "Selestia Skins" || l.name == "Avatar brightness") ||
                ModularSkinModule.AnimatesStyledMaterial(fx))
                throw new InvalidOperationException("Removing the skins and brightness modules left a menu, parameter, animator layer or skin material.");
            if (entries.Any(c => c.name == "Fly") || fly.subMenu.controls.Count != 6 ||
                !entries.Where(c => labels.Contains(c.name)).Select(c => c.name).SequenceEqual(labels) || actions.controls.Count != sourceCount)
                throw new InvalidOperationException("Moving Fly to Settings lost a flight control or an independent Actions entry.");
            var extra = SelestiaMainMenus.ExtraMenu(root);
            var controls = extra.controls;
            SelestiaMainMenus.Check(avatar, source: source);
            try
            {
                extra.controls = controls.Where(c => c.name != SelestiaHairAccessories.Accessories).ToList();
                ExpectInvalid(() => SelestiaMainMenus.Check(avatar, source: source), "Missing compiled headwear on a migrated avatar");
            }
            finally { extra.controls = controls; }
            VerifyPendingDynamicMenu(avatar);
            VerifyRemovedHeadwear(source, scene);
            Debug.Log("SELESTIA_MODULAR_MENU_PASS removed skin and brightness, retained paginated Actions and verified Settings/Fly");
        }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }

    private static void VerifyRemovedHeadwear(VRCAvatarDescriptor source, Scene scene)
    {
        var owner = source.GetComponentsInChildren<ModularAvatarParameters>(true)
            .Single(p => p.parameters.Any(d => d.nameOrPrefix == SelestiaHairAccessories.Ribbon));
        Object.DestroyImmediate(owner.gameObject);
        var build = AvatarPreviewBuild.CompilePreview(source.gameObject, scene, out var clone);
        if (!build.Successful) throw new InvalidOperationException("NDMF could not build the avatar without its headwear module.");
        var avatar = clone.GetComponent<VRCAvatarDescriptor>();
        SelestiaMainMenus.Check(avatar, source: source);
        var parameters = avatar.expressionParameters;
        var original = parameters.parameters;
        try
        {
            parameters.parameters = original.Append(new VRCExpressionParameters.Parameter { name = SelestiaHairAccessories.Ribbon }).ToArray();
            ExpectInvalid(() => SelestiaMainMenus.Check(avatar, source: source), "Removing headwear left its expression parameter");
        }
        finally { parameters.parameters = original; }
    }

    private static void VerifyPendingDynamicMenu(VRCAvatarDescriptor avatar)
    {
        // Start with a valid built layout so removing the dynamic entry isolates the authoring/build distinction.
        SelestiaMainMenus.Check(avatar);
        var original = avatar.expressionsMenu;
        var root = Object.Instantiate(original);
        var extraHeader = root.controls.Single(c => c.name == SelestiaMainMenus.Extra);
        var extra = Object.Instantiate(extraHeader.subMenu);
        extraHeader.subMenu = extra;
        var header = extra.controls.Single(c => c.name == "SELESTIA_facial");
        var facial = Object.Instantiate(header.subMenu);
        try
        {
            header.subMenu = facial;
            avatar.expressionsMenu = root;
            facial.controls.Remove(SelestiaMainMenus.FindDynamic(root));
            var effects = avatar.transform.Find(SelestiaDynamicExpressionSetup.EffectsName);
            if (!effects)
            {
                effects = new GameObject(SelestiaDynamicExpressionSetup.EffectsName).transform;
                effects.SetParent(avatar.transform, false);
            }
            SelestiaDynamicExpressionSetup.VendorMerge(effects.gameObject, VRCAvatarDescriptor.AnimLayerType.FX, SelestiaDynamicExpressionSetup.VendorFx());
            SelestiaDynamicExpressionSetup.VendorMerge(effects.gameObject, VRCAvatarDescriptor.AnimLayerType.Additive, SelestiaDynamicExpressionSetup.VendorAdditive());
            SelestiaMainMenus.Check(avatar, compiled: false);
            ExpectInvalid(() => SelestiaMainMenus.Check(avatar), "Missing compiled dynamic facial menu");
        }
        finally
        {
            avatar.expressionsMenu = original;
            Object.DestroyImmediate(facial);
            Object.DestroyImmediate(extra);
            Object.DestroyImmediate(root);
        }
    }

    private static void ExpectInvalid(Action validate, string scenario)
    {
        try { validate(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Validation accepted: " + scenario);
    }
}
