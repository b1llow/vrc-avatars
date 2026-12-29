internal static partial class SelestiaAvatars
{
    private static SelestiaAvatar Original => new SelestiaAvatar(
        key: nameof(Original),
        outfits: new[] { new SelestiaOutfit("Original") },
        hair: StandardHair,
        defaultHair: SelestiaHairstyle.Stock,
        accessories: new[] { SelestiaAccessory.Headwear, SelestiaAccessory.NostalgicRose },
        modules: WithNade);
}
