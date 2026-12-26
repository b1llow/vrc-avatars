internal static partial class SelestiaAvatars
{
    private static SelestiaAvatar ShadowLily => new SelestiaAvatar(
        key: nameof(ShadowLily),
        outfits: new[] { new SelestiaOutfit("ShadowLily") },
        hair: StandardHair,
        defaultHair: SelestiaHairstyle.Stock,
        accessories: new[] { SelestiaAccessory.Headwear, SelestiaAccessory.NostalgicRose },
        modules: WithNade);
}
