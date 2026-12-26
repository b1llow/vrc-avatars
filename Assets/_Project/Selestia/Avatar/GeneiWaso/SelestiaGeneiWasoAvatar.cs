internal static partial class SelestiaAvatars
{
    private static SelestiaAvatar GeneiWaso => new SelestiaAvatar(
        key: nameof(GeneiWaso),
        outfits: new[] { new SelestiaOutfit("GeneiWaso") },
        hair: StandardHair,
        defaultHair: SelestiaHairstyle.Stock,
        accessories: new[] { SelestiaAccessory.Headwear, SelestiaAccessory.NostalgicRose },
        modules: Standard);
}
