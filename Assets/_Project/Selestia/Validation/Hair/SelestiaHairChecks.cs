using System;
using System.Linq;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using VRC.Core;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;
using Setup = SelestiaHairSetup;
using static SelestiaHairAudit;

public static class SelestiaHairChecks
{
    [MenuItem("Selestia/Hair/Verify Local Build")]
    public static void Run()
    {
        Verify(Setup.OpenAvatar());
    }

    public static void VerifyVariant(string key)
    {
        var sourceScene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.ScenePath(key));
        try
        {
            Verify(SelestiaOutfitVariants.Avatar(sourceScene).GetComponent<VRCAvatarDescriptor>(), SelestiaAvatars.For(key).DefaultHairColor);
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(sourceScene);
        }
    }

    [MenuItem("Selestia/Hair/Verify Optional Styles")]
    public static void VerifyOptionalStyles()
    {
        foreach (var (removeFancy, removeHush) in new[] { (true, true), (true, false), (false, true) })
        {
            var scene = EditorSceneManager.OpenPreviewScene(SelestiaOutfitVariants.ScenePath("Original"));
            try
            {
                var source = SelestiaOutfitVariants.Avatar(scene);
                var avatar = UnityEngine.Object.Instantiate(source, new InstantiateParameters { scene = scene });
                // Exercise all optional combinations on the preview copy, regardless of template generation.
                if (!avatar.transform.Find(SelestiaNostalgicRose.MeshRoot))
                    SelestiaNostalgicRose.Install(avatar, "Original", true);
                if (!avatar.transform.Find(SelestiaHushHair.Root)) SelestiaHushHair.Install(avatar, preview: true);
                // Match the authoring workflow of excluding otherwise installed modules from a build.
                if (removeFancy) avatar.transform.Find(SelestiaFancyHair.Root).gameObject.tag = "EditorOnly";
                if (removeHush) avatar.transform.Find(SelestiaHushHair.Root).gameObject.tag = "EditorOnly";
                Verify(avatar.GetComponent<VRCAvatarDescriptor>());
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
    }

    private static void Verify(VRCAvatarDescriptor source, int defaultHairColor = 0)
    {
        var original = Setup.GetHairRenderers(source.gameObject).Select(renderer => renderer.sharedMaterial).ToArray();
        var color = AssetDatabase.LoadAssetAtPath<Material>(Setup.AssetPath(Setup.ColorName + ".mat"));
        var mask = AssetDatabase.LoadAssetAtPath<Texture2D>(Setup.AssetPath(Setup.StreakMask));
        Require(color != null && mask != null && color.GetTexture("_MainGradationTex") != null &&
                color.GetTexture("_MainTex") == original[0].GetTexture("_MainTex") &&
                color.GetFloat("_UseMain2ndTex") == 1 && color.GetFloat("_Main2ndTexAlphaMode") == 0 &&
                color.GetTexture("_Main2ndBlendMask") == mask,
            "The pink base and periwinkle gradient retain the original hair opacity.");
        var recolor = Enumerable.Repeat(color, original.Length).ToArray();

        var stage = EditorSceneManager.NewPreviewScene();
        var graph = default(PlayableGraph);
        try
        {
            var context = AvatarPreviewBuild.CompilePreview(source.gameObject, stage, out var clone);
            Require(context.Successful, "NDMF completed the hairstyle build.");
            var registry = context.ObjectRegistry;
            var avatar = clone.GetComponent<VRCAvatarDescriptor>();
            var sync = avatar.expressionParameters.FindParameter(SelestiaFancyHair.Color);
            bool externalColor = sync != null;
            if (externalColor)
                Require(sync.valueType == VRCExpressionParameters.ValueType.Int && sync.saved && sync.networkSynced &&
                    sync.defaultValue == defaultHairColor, "The saved hair palette must match the avatar's default style.");
            Require(externalColor == (clone.transform.Find(SelestiaFancyHair.Root) || clone.transform.Find(SelestiaHushHair.Root)),
                "The shared saved palette belongs to the installed styles.");
            Require(clone.GetComponent<PipelineManager>().blueprintId == source.GetComponent<PipelineManager>().blueprintId,
                "The compiled blueprint ID matches the scene.");
            if (SelestiaMainMenus.IsVariantMenu(source.expressionsMenu)) SelestiaMainMenus.Check(avatar, source: source);
            CheckMenu(avatar);
            var hair = Setup.GetHairRenderers(clone);
            var fx = (AnimatorController)avatar.baseAnimationLayers.Single(layer => layer.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
            var clips = fx.layers.Single(layer => layer.name == Setup.Feature).stateMachine.states;
            CheckClip((AnimationClip)clips.Single(child => child.state.name == "Original").state.motion, clone.transform, hair, original, registry);
            CheckClip((AnimationClip)clips.Single(child => child.state.name == Setup.ColorName).state.motion, clone.transform, hair, recolor, registry);

            var selection = Array.FindIndex(fx.layers, layer => layer.name == Setup.SelectionLayer);
            Require(selection >= 0, "The merged FX includes the selection layer.");
            var originalDriver = GetDriver(fx.layers[selection], Setup.SelectOriginal, false, externalColor);
            var lavenderDriver = GetDriver(fx.layers[selection], Setup.SelectLavender, true, externalColor);

            var animator = clone.GetComponent<Animator>();
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            graph = PlayableGraph.Create("Selestia Hair checks");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var playable = AnimatorControllerPlayable.Create(graph, fx);
            AnimationPlayableOutput.Create(graph, "Avatar", animator).SetSourcePlayable(playable);
            graph.Play();
            Tick(graph);
            CheckMaterials(hair, original, "Default", registry);
            CheckAccessories(source, avatar, playable, graph);

            var headband = clone.transform.Find(Setup.Headband)?.gameObject;
            var ribbon = avatar.expressionParameters.FindParameter(SelestiaHairAccessories.Ribbon);
            void CheckRibbon(bool expected, string message)
            {
                if (ribbon != null) Require(headband && headband.activeSelf == expected, message);
            }
            CheckRibbon(ribbon?.defaultValue != 0, "The original headband matches its saved default.");
            playable.SetBool("IsLocal", true);
            for (int outfit = 0; outfit < 3; outfit++)
            {
                playable.SetInteger("SS_Outfit", outfit);
                foreach (bool showAccessory in ribbon == null ? new[] { headband && headband.activeSelf } : new[] { false, true })
                {
                    if (ribbon != null) playable.SetBool(ribbon.name, showAccessory);
                    Tick(graph);
                    CheckRibbon(showAccessory, "Original hair follows the ribbon toggle.");
                    Select(graph, playable, selection, Setup.SelectLavender, lavenderDriver, 2);
                    CheckMaterials(hair, recolor, $"Outfit {outfit}, lavender", registry);
                    CheckRibbon(showAccessory, "Gradient hair follows the ribbon toggle.");
                    Select(graph, playable, selection, Setup.SelectLavender, lavenderDriver, 2);
                    CheckMaterials(hair, recolor, $"Outfit {outfit}, repeated lavender", registry);
                    CheckRibbon(showAccessory, "Repeated color selection preserves the ribbon.");
                    Select(graph, playable, selection, Setup.SelectOriginal, originalDriver, 1);
                    CheckMaterials(hair, original, $"Outfit {outfit}, restored original", registry);
                    CheckRibbon(showAccessory, "Returning to original color preserves the ribbon.");
                }
            }

            playable.SetBool("IsLocal", false);
            playable.SetInteger(Setup.Request, 2);
            Tick(graph);
            Require(playable.GetCurrentAnimatorStateInfo(selection).shortNameHash == Animator.StringToHash("Wait for selection"),
                "Remote playback ignores local requests.");
            playable.SetBool(Setup.Lavender, true);
            Tick(graph);
            CheckMaterials(hair, recolor, "Synced lavender", registry);
            for (int outfit = 0; outfit < 3; outfit++)
            {
                playable.SetInteger("SS_Outfit", outfit);
                if (ribbon != null) playable.SetBool(ribbon.name, true);
                Tick(graph);
                CheckRibbon(true, "Changing outfits leaves the synced ribbon visible.");
            }
            playable.SetBool(Setup.Lavender, false);
            Tick(graph);
            CheckMaterials(hair, original, "Reset to original", registry);
            CheckRibbon(true, "Reset restores the original headband.");
            if (clone.transform.Find(SelestiaFancyHair.Root)) CheckFancy(clone, avatar, fx, graph, playable, selection, originalDriver, lavenderDriver, registry);
            if (clone.transform.Find(SelestiaFancyHair.Root) && !clone.transform.Find(SelestiaHushHair.Root))
            {
                playable.SetInteger(SelestiaFancyHair.Color, 1);
                Tick(graph);
                playable.SetInteger(SelestiaFancyHair.Color, SelestiaHushHair.FirstColor);
                Tick(graph);
                Require(!clone.transform.Find(SelestiaFancyHair.Root).gameObject.activeSelf && hair.Any(r => r.enabled),
                    "A saved palette for removed Hush hair restores the stock style.");
            }
            if (clone.transform.Find(SelestiaHushHair.Root)) CheckHush(clone, avatar, graph, playable, registry);
            Debug.Log("SELESTIA_HAIR_CHECKS_PASS");
        }
        finally
        {
            if (graph.IsValid()) graph.Destroy();
            EditorSceneManager.ClosePreviewScene(stage);
        }
    }

    private static void CheckMenu(VRCAvatarDescriptor avatar)
    {
        var root = avatar.expressionsMenu.controls;
        Require(root.Count <= VRCExpressionsMenu.MAX_CONTROLS, "The root menu fits on one page.");
        var expected = new[] { Setup.MenuName, "衣服", SelestiaMainMenus.Extra, "Avatar Settings", "Animes" };
        var actual = root.Select(control => control.name).ToArray();
        Require(actual.Where(expected.Contains).SequenceEqual(expected), "Unexpected root menu order " + string.Join(" > ", actual));
        Debug.Log("SELESTIA_ROOT_MENU_ORDER " + string.Join(" > ", actual));
        var wardrobe = root.Single(control => control.name == "衣服").subMenu;
        var stockOutfit = wardrobe.controls.FirstOrDefault(control => control.name == "原装")?.subMenu;
        Require(stockOutfit == null || stockOutfit.controls.All(control => control.parameter?.name != "Hair acc"),
            "The original clothing menu has no competing headband toggle.");
        var entry = root.Single(control => control.name == Setup.MenuName);
        Require(entry.type == VRCExpressionsMenu.Control.ControlType.SubMenu && entry.subMenu != null, "Hair opens a submenu.");
        var styles = entry.subMenu.controls;
        bool fancy = avatar.transform.Find(SelestiaFancyHair.Root);
        bool hush = avatar.transform.Find(SelestiaHushHair.Root);
        Require(styles.Count == 1 + (fancy ? 1 : 0) + (hush ? 1 : 0) && styles[0].name == SelestiaHairAccessories.StockStyle,
            "Each hairstyle has one menu entry.");
        var choices = styles[0].subMenu.controls;
        Require(choices.Count == 2 && choices[0].icon != choices[1].icon, "The stock and gradient previews are present.");
        for (int i = 0; i < 2; i++)
        {
            var choice = choices[i];
            Require(choice.name == (i == 0 ? "原色" : "挑染") && choice.icon != null && choice.icon.width == 256 && choice.icon.height == 256,
                "Each color has a label and a 256-pixel preview.");
            Require(choice.type == VRCExpressionsMenu.Control.ControlType.Button && choice.parameter.name == Setup.Request && choice.value == i + 1,
                "Each preview sends its own selection request.");
        }
        var parameters = avatar.expressionParameters;
        var saved = parameters.FindParameter(Setup.Lavender);
        Require(saved != null && saved.valueType == VRCExpressionParameters.ValueType.Bool && saved.saved && saved.networkSynced && saved.defaultValue == 0,
            "Hair color saves and syncs, and defaults to original.");
        var request = parameters.FindParameter(Setup.Request);
        Require(request != null && request.valueType == VRCExpressionParameters.ValueType.Int && !request.saved && !request.networkSynced && request.defaultValue == 0,
            "Selection requests are transient and local.");
        Require(parameters.CalcTotalCost() <= VRCExpressionParameters.MAX_PARAMETER_COST, "The synced parameter budget fits.");
    }

    private static void CheckClip(AnimationClip clip, Transform root, SkinnedMeshRenderer[] hair, Material[] expected, IObjectRegistry registry)
    {
        var bindings = AnimationUtility.GetObjectReferenceCurveBindings(clip);
        var visibility = AnimationUtility.GetCurveBindings(clip);
        Require(bindings.Length == hair.Length && visibility.Length == 0, clip.name + " writes only the six hair materials.");
        for (int i = 0; i < hair.Length; i++)
        {
            string path = AnimationUtility.CalculateTransformPath(hair[i].transform, root);
            var binding = bindings.Single(item => item.path == path && item.type == typeof(SkinnedMeshRenderer) && item.propertyName == Setup.MaterialSlot);
            var keys = AnimationUtility.GetObjectReferenceCurve(clip, binding);
            Require(keys.Length != 0 && keys.All(key => AvatarPreviewBuild.SourceAsset(key.value, registry) == expected[i]),
                clip.name + " assigns the expected material on " + path);
        }
    }

    private static VRCAvatarParameterDriver GetDriver(AnimatorControllerLayer layer, string name, bool lavender, bool fancy)
    {
        var state = layer.stateMachine.states.Single(child => child.state.name == name).state;
        var driver = state.behaviours.OfType<VRCAvatarParameterDriver>().Single();
        Require(driver.localOnly && driver.parameters.Count == (fancy ? 3 : 2) && driver.parameters.All(parameter => parameter.type == VRC_AvatarParameterDriver.ChangeType.Set),
            name + " has the correct local assignments.");
        if (fancy) Require(driver.parameters.Single(p => p.name == SelestiaFancyHair.Color).value == 0, name + " exits Fancy Hair.");
        Require(driver.parameters.Single(parameter => parameter.name == Setup.Lavender).value == (lavender ? 1 : 0) &&
                driver.parameters.Single(parameter => parameter.name == Setup.Request).value == 0,
            name + " sets the saved color and clears the request.");
        return driver;
    }

    private static void Select(PlayableGraph graph, AnimatorControllerPlayable playable, int layer, string state, VRCAvatarParameterDriver driver, int choice)
    {
        playable.SetInteger(Setup.Request, choice);
        Tick(graph);
        Require(playable.GetCurrentAnimatorStateInfo(layer).shortNameHash == Animator.StringToHash(state), state + " is reached.");
        // Edit Mode does not run the VRChat client parameter-driver hook.
        foreach (var assignment in driver.parameters)
        {
            if (assignment.name == Setup.Lavender) playable.SetBool(assignment.name, assignment.value != 0);
            else playable.SetInteger(assignment.name, Mathf.RoundToInt(assignment.value));
        }
        Tick(graph);
        Require(playable.GetCurrentAnimatorStateInfo(layer).shortNameHash == Animator.StringToHash("Wait for selection"), state + " returns to idle.");
    }

    private static void CheckFancy(GameObject clone, VRCAvatarDescriptor avatar, AnimatorController fx,
        PlayableGraph graph, AnimatorControllerPlayable playable, int selection, VRCAvatarParameterDriver stock, VRCAvatarParameterDriver rose,
        IObjectRegistry registry)
    {
        const string parameter = SelestiaFancyHair.Color;
        var menu = avatar.expressionsMenu.controls.Single(c => c.name == Setup.MenuName).subMenu.controls.Single(c => c.name == SelestiaFancyHair.Root);
        var pages = menu.subMenu.controls;
        var colors = pages.SelectMany(c => c.subMenu.controls).ToArray();
        Require(menu.name == SelestiaFancyHair.Root && pages.Count <= 8 && pages.All(c => c.subMenu.controls.Count <= 8) &&
                colors.Length == SelestiaFancyHair.Colors && colors.Select(c => c.icon).Distinct().Count() == colors.Length,
            "Fancy Hair has 36 individually illustrated choices on legal pages.");
        var fancy = clone.transform.Find(SelestiaFancyHair.Root);
        var native = Setup.GetHairRenderers(clone);
        var headband = clone.transform.Find(Setup.Headband)?.GetComponent<SkinnedMeshRenderer>();
        bool hasRibbon = avatar.expressionParameters.FindParameter(SelestiaHairAccessories.Ribbon) != null;
        var rendered = fancy.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        string Relative(SkinnedMeshRenderer r, Transform root) => AnimationUtility.CalculateTransformPath(r.transform, root);
        playable.SetBool("IsLocal", true);
        for (int i = 0; i < colors.Length; i++)
        {
            var button = colors[i];
            Require(button.icon && button.icon.width == 256 && button.icon.height == 256 && button.value == i + 3 &&
                button.type == VRCExpressionsMenu.Control.ControlType.Button && button.parameter.name == Setup.Request,
                "Fancy Hair action " + button.name);
            string stateName = "Choose " + button.name;
            var state = fx.layers[selection].stateMachine.states.Single(s => s.state.name == stateName).state;
            var driver = state.behaviours.OfType<VRCAvatarParameterDriver>().Single();
            Require(driver.localOnly && driver.parameters.Single(p => p.name == parameter).value == i + 1, stateName + " drives its synced color.");
            Select(graph, playable, selection, stateName, driver, i + 3);
            Require(fancy.gameObject.activeInHierarchy && (!headband || !headband.enabled) && native.All(r => !r.enabled), "Only Fancy Hair is visible in " + button.name);
            var palette = AssetDatabase.LoadAssetAtPath<GameObject>(SelestiaFancyHair.Source + "Fancy_Hair_Selestia" +
                (i == 0 ? "" : " " + i) + ".prefab");
            foreach (var r in rendered)
            {
                var author = palette.transform.Find(Relative(r, fancy)).GetComponent<SkinnedMeshRenderer>();
                Require(r.sharedMaterials.Select(m => AvatarPreviewBuild.SourceAsset(m, registry)).SequenceEqual(author.sharedMaterials),
                    button.name + " matches author material slots on " + r.name);
            }
        }
        Select(graph, playable, selection, Setup.SelectLavender, rose, 2);
        Require(!fancy.gameObject.activeSelf && (!hasRibbon || headband && headband.gameObject.activeSelf && headband.enabled) && native.Any(r => r.enabled), "Gradient restores the chosen ribbon.");
        playable.SetBool("IsLocal", false);
        playable.SetInteger(parameter, 1);
        Tick(graph);
        Require(fancy.gameObject.activeInHierarchy && native.All(r => !r.enabled), "Remote color value equips Fancy Hair.");
        playable.SetBool("IsLocal", true);
        Select(graph, playable, selection, Setup.SelectOriginal, stock, 1);
        Require(!fancy.gameObject.activeSelf && (!hasRibbon || headband && headband.gameObject.activeSelf && headband.enabled), "Stock choice restores the headband.");
    }

    private static void CheckMaterials(SkinnedMeshRenderer[] hair, Material[] expected, string context, IObjectRegistry registry)
    {
        for (int i = 0; i < hair.Length; i++)
            Require(AvatarPreviewBuild.SourceAsset(hair[i].sharedMaterial, registry) == expected[i],
                context + " assigns " + expected[i].name + " on " + hair[i].name);
    }
}
