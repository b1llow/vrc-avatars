internal static partial class SelestiaAvatars
{
    private static SelestiaAvatar DanzaiSailor => new SelestiaAvatar(
        key: nameof(DanzaiSailor),
        outfits: new[] { new SelestiaOutfit("DanzaiSailor") },
        hair: StandardHair,
        defaultHair: SelestiaHairstyle.Stock,
        accessories: new[] { SelestiaAccessory.Headwear, SelestiaAccessory.NostalgicRose },
        modules: Standard);
}
