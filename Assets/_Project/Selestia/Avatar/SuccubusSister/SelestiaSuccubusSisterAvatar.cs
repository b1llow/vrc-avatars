internal static partial class SelestiaAvatars
{
    private static SelestiaAvatar SuccubusSister => new SelestiaAvatar(
        key: nameof(SuccubusSister),
        outfits: new[] { new SelestiaOutfit("SuccubusSister") },
        hair: StandardHair,
        defaultHair: SelestiaHairstyle.Stock,
        accessories: new[] { SelestiaAccessory.Headwear, SelestiaAccessory.NostalgicRose },
        modules: Tracked);
}
