// Vendor hair palettes installed on more than one avatar family.
internal static class HairPalettes
{
    // Chocolate rice "Layered Hush Cut" (BOOTH 5213334). Saved palette parameters store indices into Colors,
    // so never reorder or remove an entry.
    internal static class LayeredHushCut
    {
        internal const string Source = "Assets/Chocolate rice/Layered_hush_cut_Hair";

        internal static readonly string[] Colors = { "Indiepink", "Babypink", "Beige", "Brown_yellow", "PlatinumBlonde", "PaleYellow",
            "White", "PaleLavender", "PastelBlue", "Black", "Black_red" };

        internal static string MaterialPath(string color) => Source + "/Material/" + color + ".mat";
    }
}
