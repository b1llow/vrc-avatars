using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

internal static class AvatarReleaseBindings
{
    private const string Local = "UserSettings/AvatarReleaseBindings.json";

    private static bool IsId(string value, string prefix) =>
        value != null && value.StartsWith(prefix, StringComparison.Ordinal) &&
        Guid.TryParseExact(value.Substring(prefix.Length), "D", out var id) &&
        id != Guid.Empty && value == prefix + id.ToString("D");

    private static (string owner, string blueprint) Read(string key)
    {
        if (!File.Exists(Local))
            throw new FileNotFoundException("Run the local release binding check before opening a maintained scene.", Local);
        var data = JObject.Parse(File.ReadAllText(Local),
            new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        string owner = (string)data["authorId"];
        var ids = data["blueprints"] as JObject;
        var distinct = new HashSet<string>(StringComparer.Ordinal);
        if (data.Count != 3 || (int?)data["version"] != 1 || !IsId(owner, "usr_") || ids == null ||
            !ids.Properties().All(p => p.Value.Type == JTokenType.String && IsId((string)p.Value, "avtr_") &&
                distinct.Add((string)p.Value)) || ids[key] == null)
            throw new InvalidDataException("Missing or invalid local release bindings for " + key);
        return (owner, (string)ids[key]);
    }

    internal static string Blueprint(string key) => Read(key).blueprint;

    internal static string RequireOwner(string key, string blueprint, bool create)
    {
        var binding = Read(key);
        if (create || binding.blueprint != blueprint)
            throw new InvalidDataException("The maintained release target differs from its private binding for " + key);
        return binding.owner;
    }
}
