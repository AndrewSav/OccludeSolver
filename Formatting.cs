namespace OccludeSolver;

internal static class Formatting
{
    internal static readonly string[] SuitNames = ["Clubs", "Diamonds", "Hearts", "Spades"];
    internal static readonly string[] SuitAbbreviations = ["c","d","h","s"];
    internal static readonly string[] RankNames = ["Ace","2","3","4","5","6","7","8","9","10","Jack","Queen","King"];
    internal static readonly string[] RankAbbreviations = ["a", "2", "3", "4", "5", "6", "7", "8", "9", "10", "j", "q", "k"];

    // 0=>AC ... 51=>KS
    internal static string CardNumToString(int card)
    {
        int suit = card / 13;
        int rank = card % 13;
        return $"{RankAbbreviations[rank]}{SuitAbbreviations[suit]}";
    }

    // AC=>0 ... KS=>51
    internal static int CardStringToNum(string card)
    {
        if (!(card.Length == 2 || (card.Length == 3 && card.StartsWith("10"))))
        {
            throw new ArgumentException($"Bad card length: '{card}'");
        }

        string rank;
        string suit;

        if (card.StartsWith("10"))
        {
            rank = "10";
            suit = card[2..];
        }
        else
        {
            rank = card[..1];
            suit = card[1..];
        }

        int numSuit = Array.FindIndex(SuitAbbreviations, x => x == suit);
        if (numSuit < 0)
        {
            throw new ApplicationException($"Unknown suit {suit}");
        }

        int numRank = Array.FindIndex(RankAbbreviations, x => x == rank);
        if (numRank < 0)
        {
            throw new ApplicationException($"Unknown rank {rank}");
        }

        return numSuit * 13 + numRank;
    }
    
    internal static string ShowCardMove(int card, State.CardDestinationEnum dest)
    {
        int suit = card / 13;
        int rank = card % 13;

        string d = "";

        if (dest < State.CardDestinationEnum.Foundation)
        {
            d = $"column {(int)dest + 1}";
        }

        if (dest == State.CardDestinationEnum.Foundation)
        {
            d = "foundation";
        }

        if (dest == State.CardDestinationEnum.Purgatory1)
        {
            d = "purgatory 1";
        }

        if (dest == State.CardDestinationEnum.Purgatory2)
        {
            d = "purgatory 2";
        }

        return $"{Formatting.RankNames[rank]} of {Formatting.SuitNames[suit]} to {d}";
    }
}
