internal static partial class SelestiaAvatars
{
    private static SelestiaAvatar NocturneClassmate => new SelestiaAvatar(
        key: nameof(NocturneClassmate),
        outfits: new[] { new SelestiaOutfit("NocturneClassmate") },
        hair: StandardHair,
        defaultHair: SelestiaHairstyle.Stock,
        accessories: new[] { SelestiaAccessory.Headwear, SelestiaAccessory.NostalgicRose },
        modules: Standard);
}
