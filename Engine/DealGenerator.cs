using OccludeSolver.Format;

namespace OccludeSolver.Engine;

// Recreates the game's deal for a seed.
internal static class DealGenerator
{
    private static readonly int[] GameOrderedDeck =
    [
        .. Enumerable.Range(0, 52).OrderBy(GameAssetName, StringComparer.Ordinal),
    ];

    internal static byte[] GenerateGameInitialState(int seed)
    {
        byte[] data = new byte[52];

        for (int suit = 0; suit < 4; suit++)
        {
            data[suit * 13] = (byte)State.SpecialLocationsEnum.FoundationLow;
            data[suit * 13 + 12] = (byte)State.SpecialLocationsEnum.FoundationHigh;
        }

        int[] deck = (int[])GameOrderedDeck.Clone();
        ShuffleLikeGame(deck, new Random(seed));

        int tableauPosition = 0;
        int[] rowsByColumn = new int[8];
        foreach (int card in deck)
        {
            int rank = card % 13;
            if (rank is 0 or 12)
            {
                continue;
            }

            int column = DeckPositionToStack(tableauPosition++);
            int row = ++rowsByColumn[column];
            data[card] = (byte)((column << 5) | row);
        }

        return data;
    }

    private static void ShuffleLikeGame<T>(T[] deck, Random random)
    {
        // Matches Utils.Math.Random.Shuffle from the game: forward pass, swapping
        // each position with a random index from the whole deck.
        for (int i = 0; i < deck.Length; i++)
        {
            int index = random.Next(deck.Length);
            (deck[index], deck[i]) = (deck[i], deck[index]);
        }
    }

    private static int DeckPositionToStack(int deckPosition)
    {
        if (deckPosition >= 44)
        {
            throw new ApplicationException("Tried to shuffle out more cards than board positions");
        }

        return deckPosition < 16 ? deckPosition % 8 : DeckPositionToStackRecursive(deckPosition - 16, 7);
    }

    private static int DeckPositionToStackRecursive(int deckPosition, int n)
    {
        return deckPosition < n ? deckPosition + (8 - n) : DeckPositionToStackRecursive(deckPosition - n, n - 1);
    }

    private static string GameAssetName(int card)
    {
        int suit = card / 13;
        int rank = card % 13;
        return $"{GameRankToken(rank)}Of{Formatting.SuitNames[suit]}";
    }

    private static string GameRankToken(int rank)
    {
        return rank switch
        {
            0 => "Ace",
            10 => "Jack",
            11 => "Queen",
            12 => "King",
            _ => (rank + 1).ToString(),
        };
    }
}
