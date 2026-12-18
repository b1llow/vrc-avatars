using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3.Dynamics.Contact.Components;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

internal static class ShinanoSpsChecks
{
    private static IEnumerable<Control> ControlsBelow(VRCExpressionsMenu root)
    {
        var visited = new HashSet<VRCExpressionsMenu>();
        var pending = new Stack<VRCExpressionsMenu>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var menu = pending.Pop();
            if (!visited.Add(menu)) continue;
            foreach (var control in menu.controls)
            {
                yield return control;
                if (control.subMenu) pending.Push(control.subMenu);
            }
        }
    }

    private static Dictionary<string, string> SocketBindings(VRCAvatarDescriptor avatar)
    {
        var sps = ControlsBelow(avatar.expressionsMenu).Single(control => control.name == "SPS" && control.subMenu).subMenu;
        var toggles = ControlsBelow(sps).Where(control => control.type == Control.ControlType.Toggle).ToArray();
        var bindings = new Dictionary<string, string>();
        foreach (var label in Wholesome.Names.All)
        {
            var control = toggles.SingleOrDefault(toggle => toggle.name == label);
            var parameter = avatar.expressionParameters.FindParameter(control?.parameter?.name);
            if (parameter == null || parameter.valueType != VRCExpressionParameters.ValueType.Bool ||
                !parameter.networkSynced || parameter.defaultValue != 0 || control.value != 1)
                throw new InvalidDataException("Missing or invalid compiled SPS toggle for " + label);
            bindings.Add(label, parameter.name);
        }
        if (bindings.Values.Distinct().Count() != bindings.Count)
            throw new InvalidDataException("Compiled SPS socket toggles share a parameter.");
        var sound = toggles.SingleOrDefault(toggle => toggle.name == "Sound FX");
        var audio = avatar.expressionParameters.FindParameter(sound?.parameter?.name);
        if (audio?.name != "WH_SFX_On" || !audio.saved || audio.defaultValue != 1 ||
            audio.valueType != VRCExpressionParameters.ValueType.Bool)
            throw new InvalidDataException("Missing compiled SPS Sound FX toggle or saved default.");
        return bindings;
    }

    private static VRCContactSender[] SocketSenders(VRCAvatarDescriptor avatar)
    {
        return avatar.GetComponentsInChildren<VRCContactSender>(true)
            .Where(sender => sender.collisionTags.Contains("SPS/Socket/_public")).ToArray();
    }

    internal static void CheckAbsent(VRCAvatarDescriptor avatar, StringBuilder log)
    {
        bool IsSpsTag(string tag) => tag != null && (tag.StartsWith("SPS/", StringComparison.Ordinal) ||
            tag.StartsWith("SPSLL_", StringComparison.Ordinal));
        var senders = avatar.GetComponentsInChildren<VRCContactSender>(true);
        var receivers = avatar.GetComponentsInChildren<VRCContactReceiver>(true);
        var socketNames = Wholesome.Names.All.ToHashSet();
        if (ControlsBelow(avatar.expressionsMenu).Any(control => control.name == "SPS" || socketNames.Contains(control.name)) ||
            avatar.expressionParameters.parameters.Any(parameter => parameter.name == "WH_SFX_On" ||
                parameter.name?.StartsWith("OGB/Socket/", StringComparison.Ordinal) == true) ||
            senders.Any(sender => sender.collisionTags.Any(IsSpsTag)) ||
            receivers.Any(receiver => receiver.collisionTags.Any(IsSpsTag)))
            throw new InvalidDataException("The ordinary Shinano build contains SPS menus, parameters or contacts.");
        log.AppendLine("Ordinary Shinano verified without SPS controls or contacts.");
    }

    internal static void CheckBundle(VRCAvatarDescriptor avatar, StringBuilder log)
    {
        var bindings = SocketBindings(avatar);
        var senders = SocketSenders(avatar);
        if (senders.Length != bindings.Count)
            throw new InvalidDataException($"Expected {bindings.Count} baked SPS socket senders, found {senders.Length}.");
        log.AppendLine($"SPS: {bindings.Count} synced socket toggles, {senders.Length} public socket senders, saved Sound FX.");
    }
}
