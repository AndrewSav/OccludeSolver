using OccludeSolver.Format;

namespace OccludeSolver.DynamicRituals;

// NextSuit is the suit whose turn it is under Magician West, 0 (Clubs) to 3 (Spades).
// PurgatoryUsed records whether a card has entered Purgatory this round under Stub East.
internal readonly record struct DynamicRitualHistory(DynamicRitual Ritual, int NextSuit = 0, bool PurgatoryUsed = false)
{
    internal static DynamicRitual ParseRitual(string name) =>
        name.Trim().ToLowerInvariant().Replace(" ", "-") switch
        {
            "fixed" => DynamicRitual.None,
            "magician-west" => DynamicRitual.MagicianWest,
            "coffin-west" => DynamicRitual.CoffinWest,
            "stub-east" => DynamicRitual.StubEast,
            _ => throw new ArgumentException($"Unknown ritual '{name}'. Choose magician-west, coffin-west, stub-east or fixed."),
        };

    // Accepts a suit name, singular or plural, or its first letter, in any case.
    internal static int ParseSuit(string name)
    {
        string value = name.Trim().ToLowerInvariant();
        for (int suit = 0; suit < 4; suit++)
        {
            string plural = Formatting.SuitNames[suit].ToLowerInvariant();
            if (value == plural || value == plural[..^1] || value == plural[..1]) return suit;
        }
        throw new ArgumentException($"Unknown suit '{name}'. Choose clubs, diamonds, hearts or spades.");
    }

    public override string ToString() => Ritual switch
    {
        DynamicRitual.None => "",
        DynamicRitual.MagicianWest => $"Ritual: magician-west{Environment.NewLine}Next suit: {Formatting.SuitNames[NextSuit].ToLowerInvariant()}{Environment.NewLine}",
        DynamicRitual.CoffinWest => $"Ritual: coffin-west{Environment.NewLine}",
        DynamicRitual.StubEast => $"Ritual: stub-east{Environment.NewLine}Purgatory used: {(PurgatoryUsed ? "yes" : "no")}{Environment.NewLine}",
        _ => throw new ArgumentOutOfRangeException(),
    };
}
