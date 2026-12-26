internal static partial class SelestiaAvatars
{
    private static SelestiaAvatar Chromium => new SelestiaAvatar(
        key: nameof(Chromium),
        outfits: new[] { new SelestiaOutfit("Chromium") },
        hair: StandardHair,
        defaultHair: SelestiaHairstyle.Stock,
        accessories: new[] { SelestiaAccessory.Headwear, SelestiaAccessory.NostalgicRose },
        modules: WithNade);
}
