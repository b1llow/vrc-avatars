internal static partial class SelestiaAvatars
{
    private static SelestiaAvatar LilithVice => new SelestiaAvatar(
        key: nameof(LilithVice),
        outfits: new[] { new SelestiaOutfit("LilithVice") },
        hair: StandardHair,
        defaultHair: SelestiaHairstyle.Stock,
        accessories: new[] { SelestiaAccessory.Headwear, SelestiaAccessory.NostalgicRose },
        modules: WithNade);
}
