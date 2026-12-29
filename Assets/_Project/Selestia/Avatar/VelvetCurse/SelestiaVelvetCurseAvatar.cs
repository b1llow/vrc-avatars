internal static partial class SelestiaAvatars
{
    private static SelestiaAvatar VelvetCurse => new SelestiaAvatar(
        key: nameof(VelvetCurse),
        outfits: new[] { new SelestiaOutfit("VelvetCurse") },
        hair: StandardHair,
        defaultHair: SelestiaHairstyle.Stock,
        accessories: new[] { SelestiaAccessory.Headwear, SelestiaAccessory.NostalgicRose },
        modules: Standard);
}
