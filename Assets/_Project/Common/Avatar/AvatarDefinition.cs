using System;
using System.Collections.Generic;
using System.Linq;

// A scene path and root name identify a saved avatar. Two profiles can share a scene or reuse a garment.
internal class AvatarDefinition<TOutfit, THair, TAccessory>
{
    internal string Key { get; }
    internal string BaseModel { get; }
    internal string ScenePath { get; }
    internal string RootName { get; }
    internal string OutputDirectory { get; }
    internal IReadOnlyList<TOutfit> Outfits { get; }
    internal IReadOnlyList<THair> Hairstyles { get; }
    internal THair DefaultHair { get; }
    internal IReadOnlyList<TAccessory> Accessories { get; }
    internal AvatarModules Modules { get; }

    internal AvatarDefinition(string key, string baseModel, string scenePath, string rootName, string outputDirectory,
        IEnumerable<TOutfit> outfits, IEnumerable<THair> hairstyles, THair defaultHair,
        IEnumerable<TAccessory> accessories, AvatarModules modules)
    {
        Key = key;
        BaseModel = baseModel;
        ScenePath = scenePath;
        RootName = rootName;
        OutputDirectory = outputDirectory;
        Outfits = Freeze(outfits, nameof(outfits));
        Hairstyles = Freeze(hairstyles, nameof(hairstyles));
        Accessories = Freeze(accessories, nameof(accessories));
        if (!Hairstyles.Contains(defaultHair))
            throw new ArgumentException("The default hairstyle must be fitted to " + key, nameof(defaultHair));
        DefaultHair = defaultHair;
        Modules = modules;
    }

    internal bool Has(AvatarModules module) => (Modules & module) == module;
    internal bool Wears(TAccessory accessory) => Accessories.Contains(accessory);

    private static IReadOnlyList<T> Freeze<T>(IEnumerable<T> entries, string name)
    {
        var items = entries.ToArray();
        if (items.Any(item => item is null) || items.Distinct().Count() != items.Length)
            throw new ArgumentException("Missing or duplicate avatar component", name);
        return Array.AsReadOnly(items);
    }
}
