internal static partial class SelestiaAvatars
{
    private static SelestiaAvatar DropDead => new SelestiaAvatar(
        key: nameof(DropDead),
        outfits: new[] { new SelestiaOutfit("DropDead") },
        hair: StandardHair,
        defaultHair: SelestiaHairstyle.Stock,
        accessories: new[] { SelestiaAccessory.Headwear, SelestiaAccessory.NostalgicRose },
        modules: Tracked);
}
