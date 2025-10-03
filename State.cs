using System.Text;
// ReSharper disable UnusedMember.Global

namespace OccludeSolver;

class State : IEquatable<State>
{
    // We represent the game state as 52 elements byte array, one byte per card.
    // Foundation cards that are not visible (covered by the top card of the foundation)
    // are represented by zero.
    // In each byte, the three high bits indicate the tableau column, abd the last five the row
    // For foundation and purgatory locations, the column part is written as 0
    // and the last 5 bits represent the non-tableau location like this:
    internal enum SpecialLocationsEnum
    {
        FoundationInvisible = 0,
        FoundationLow = 31,
        FoundationHigh = 30,
        FoundationFinal = 29,
        Purgatory1 = 28,
        Purgatory2 = 27,
    }

    // This move represent the destination of a card moved
    internal enum CardDestinationEnum
    {
        Column1 = 0,
        Column2 = 1,
        Column3 = 2,
        Column4 = 3,
        Column5 = 4,
        Column6 = 5,
        Column7 = 6,
        Column8 = 7,
        Foundation = 8,
        Purgatory1 = 9,
        Purgatory2 = 10,
    }

    // This inner class links the current game state to a previous game state
    // and also record which card moved from the previous game state to where
    // to reach the current game state
    internal class CardMove(State previousState, int movedCard, CardDestinationEnum cardDestination)
    {
        internal readonly State PreviousState = previousState;
        internal readonly int MovedCard = movedCard;
        internal readonly CardDestinationEnum CardDestination = cardDestination;
    }

    internal State(byte[] data)
    {
        if (!ValidateState(data))
        {
            throw new ArgumentException("State is invalid", nameof(data));
        }
        _hash = CalculateHashCode(data);
        Data = data;
    }

    internal State(byte[] data, CardMove move) : this(data)
    {
        LastCardMove = move;
    }

    internal readonly byte[] Data;            // The "main" array with the game state (as explained above)
    internal readonly CardMove? LastCardMove; // Previous game state (if any)
    
    // -------------------------------------
    // This block implements comparability requirement for state
    // so it could be used as a dictionary key and also compared directly
    public bool Equals(State? other)
    {
        if (other is null) return false;
        return Data.SequenceEqual(other.Data);
    }
    public override bool Equals(object? obj) => Equals(obj as State);
    private readonly int _hash;
    private static int CalculateHashCode(byte[] data)
    {
        var hc = new HashCode();
        foreach (var b in data) hc.Add(b);
        return hc.ToHashCode();
    }
    public override int GetHashCode()  {
        return _hash;
    }
    public static bool operator ==(State? state1, State? state2)
    {
        if (state1 is null)
        {
            return state2 is null;
        }
        return state1.Equals(state2);
    }
    public static bool operator !=(State? state1, State? state2)
    {
        if (state1 is null)
        {
            return state2 is not null;
        }
        return !state1.Equals(state2);
    }
    // -------------------------------------


    // This is immutable expansion of the Data array game state that is easier to work with
    // It is filled out in the object constructor, by the ValidateState method below
    // For the foundations/purgatories -1 represent absence of a hard.
    // When the constructor is finished _low/_high will not have -1s any longer
    private readonly int[] _low = [-1, -1, -1, -1];
    private readonly int[] _high = [-1, -1, -1, -1];
    private readonly int[] _final = [-1, -1, -1, -1];
    private readonly int[][] _tableau = new int[8][];
    private int _purgatory1 = -1;
    private int _purgatory2 = -1;
    private int _cardsLeft;

    public int CardsLeft => _cardsLeft;

    // If the data in the byte array cannot been interpreted as a valid game state
    // this will return false. Now, for debugging purposes it may be inconvenient,
    // since reasons why it may not be valid are many. However in practice, with the
    // game generated save file it never fails, and if I muck up a manual input test
    // case, I just put a break point in and see where it fails, which is not often
    private bool ValidateState(byte[] data)
    {
        for (int i = 0; i < _tableau.Length; i++)
        {
            // Just temporary to reserve enough space for the cards. We will trim that, to the actual size later
            _tableau[i] = [-1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1];
        }

        for (int card = 0; card < data.Length; card++)
        {
            byte c = data[card];
            if (c == 0) continue;
            int suit = card / 13;
            int rank = card % 13;
            int column = (0b11100000 & c) >> 5;
            int row = 0b00011111 & c;

            if (row != (int)SpecialLocationsEnum.FoundationFinal &&
                row != (int)SpecialLocationsEnum.FoundationHigh &&
                row != (int)SpecialLocationsEnum.FoundationLow
                )
                _cardsLeft++;

            if (row == (int)SpecialLocationsEnum.FoundationFinal)
            {
                if (_final[suit] != -1) // Cannot have two different cards as the final card
                {
                    return false;
                }
                _final[suit] = rank;
            }

            if (row == (int)SpecialLocationsEnum.FoundationHigh)
            {
                if (_high[suit] != -1) // Cannot have two different cards as the high card
                {
                    return false;
                }
                _high[suit] = rank;
            }

            if (row == (int)SpecialLocationsEnum.FoundationLow)
            {
                if (_low[suit] != -1) // Cannot have two different cards as the low card
                {
                    return false;
                }
                _low[suit] = rank;
            }

            if (row == (int)SpecialLocationsEnum.Purgatory1)
            {
                if (_purgatory1 != -1) // Cannot have two different cards in a single purgatory slot
                {
                    return false;
                }
                _purgatory1 = card;
            }

            if (row == (int)SpecialLocationsEnum.Purgatory2)
            {
                if (_purgatory2 != -1) // Cannot have two different cards in a single purgatory slot
                {
                    return false;
                }
                _purgatory2 = card;
            }

            if (row < (int)SpecialLocationsEnum.Purgatory2) // this card belongs to the tableau then
            {
                _tableau[column][row - 1] = card;
            }
        }

        if (_low.Any(x => x == -1)) // there should always be a low card on a foundation
        {
            return false;
        }

        if (_high.Any(x => x == -1)) // there should always be a high card on a foundation
        {
            return false;
        }

        // Checking for gaps in the tableau
        for (int i = 0; i < _tableau.Length; i++)
        {
            int columnEnd = -1; // marks when we found the end of tableau column
            for (int j = 0; j < _tableau[i].Length; j++)
            {
                int k = _tableau[i][j];
                if (k == -1 && columnEnd == -1)
                {
                    columnEnd = j;
                }

                if (columnEnd != -1 && k != -1) // cannot have more cards after the end of the column
                {
                    return false;
                }
            }

            // Trim the array to the actual column size
            int[] a = new int[columnEnd];
            Array.Copy(_tableau[i], a, columnEnd);
            _tableau[i] = a;
        }

        // One more pass over all the cards to check that the zeros are indeed covered by the top foundation cards
        for (int card = 0; card < data.Length; card++)
        {
            byte b = data[card];
            int suit = card / 13;
            int rank = card % 13;
            if (b == 0 && _final[suit] != rank && rank >= _low[suit] && rank <= _high[suit])
            {
                return false;
            }
        }

        return true;
    }

    // Determine if this state is the "solved" state
    // Takes into account the target final cards if specified
    internal bool IsFinalState(int[]? target = null)
    {
        for (int i = 0; i < 4; i++)
        {
            int? targetValue = null;
            if (target != null && target[i] != -1)
            {
                targetValue = target[i];
            }

            if (targetValue.HasValue && _final[i] != targetValue || _final[i] == -1)
            {
                return false;
            }
        }
        return true;
    }

    // Find all possible card moves from the current state
    internal List<State> GetNextStates(bool story, int[]? target = null)
    {
        List<State> result = [];
        foreach (int[] i in _tableau) // Each of the column end tableau card can be potentially moved
        {
            if (i.Length == 0) continue; // but not if there is no cards in the column
            int card = i[^1]; 
            result.AddRange(MoveCard(story, card, i, target));
        }
        if (_purgatory1 != -1) // We also can potentially move a card from purgatories
        {
            result.AddRange(MoveCard(story, _purgatory1, null, target));
        }

        if (_purgatory2 != -1 && story)
        {
            result.AddRange(MoveCard(story, _purgatory2, null, target));
        }

        // It seems that we get faster / better results if we put the foundation moves on the top
        result.Sort((x, y) =>
        {
            CardDestinationEnum xDest = x.LastCardMove!.CardDestination;
            CardDestinationEnum yDest = y.LastCardMove!.CardDestination;

            if (xDest == CardDestinationEnum.Foundation && yDest == CardDestinationEnum.Foundation) return 0;
            if (xDest != CardDestinationEnum.Foundation && yDest != CardDestinationEnum.Foundation) return 0;
            if (xDest == CardDestinationEnum.Foundation && yDest != CardDestinationEnum.Foundation) return -1;
            if (xDest != CardDestinationEnum.Foundation && yDest == CardDestinationEnum.Foundation) return 1;
            throw new ApplicationException("Impossible!!!");
        });
        return result;
    }

    private List<State> MoveCard(bool story, int card, int[]? sourceColumn, int[]? finalTargets)
    {
        List<State> result = [];
        int suit = card / 13;
        int rank = card % 13;
        // Can this card be the final card?
        if (_low[suit] + 1 == _high[suit] - 1 && _high[suit] - 1 == rank) 
        {
            byte[] n = (byte[])Data.Clone();
            n[card] = (byte)SpecialLocationsEnum.FoundationFinal;
            result.Add(new State(n, new(this, card, CardDestinationEnum.Foundation)));
        }
        // Can this card be a foundation high card? If this is a target final card, this is prohibited
        if (_high[suit] - 1 == rank && (finalTargets == null || finalTargets[suit] == -1 || rank != finalTargets[suit]))
        {
            byte[] n = (byte[])Data.Clone();
            n[card] = (byte)SpecialLocationsEnum.FoundationHigh;
            n[card + 1] = 0; // previous top card becomes hidden
            result.Add(new State(n, new(this, card, CardDestinationEnum.Foundation)));
        }
        // Can this card be a foundation low card? If this is a target final card, this is prohibited
        if (_low[suit] + 1 == rank && (finalTargets == null || finalTargets[suit] == -1 || rank != finalTargets[suit]))
        {
            byte[] n = (byte[])Data.Clone();
            n[card] = (byte)SpecialLocationsEnum.FoundationLow;
            n[card - 1] = 0; // previous top card becomes hidden
            result.Add(new State(n, new (this, card, CardDestinationEnum.Foundation)));
        }

        for (int column = 0; column < _tableau.Length; column++)
        {
            int[] targetColumn = _tableau[column];
            if (sourceColumn == targetColumn) continue; // if source and target columns are the same this is not a move
            if (
                targetColumn.Length == 0 ||
                // Check that target column end card is compatible with the card being moved
                (targetColumn[^1] / 13 == suit && Math.Abs(targetColumn[^1] % 13 - rank) == 1)
            )
            {
                //if (targetColumn.Length == 0) triedEmpty = true;
                byte[] n = (byte[])Data.Clone();
                n[card] = (byte)((column << 5) | (targetColumn.Length + 1));
                result.Add(new State(n, new(this, card, (CardDestinationEnum)column)));
            }
        }

        if (_purgatory1 == -1)
        {
            byte[] n = (byte[])Data.Clone();
            n[card] = (byte)SpecialLocationsEnum.Purgatory1;
            result.Add(new State(n, new(this, card, CardDestinationEnum.Purgatory1)));
        }

        if (_purgatory2 == -1 && story)
        {
            byte[] n = (byte[])Data.Clone();
            n[card] = (byte)SpecialLocationsEnum.Purgatory2;
            result.Add(new State(n, new(this, card, CardDestinationEnum.Purgatory2)));
        }

        return result;
    }

    // Convert this states to our custom "human-readable" format
    // See an example of the format at the top of SaveReader.cs
    internal string ToHumanReadable(bool story, int[]? target = null)
    {
        StringBuilder sb = new();
        for (int index = 0; index < _tableau.Length; index++)
        {
            int[] i = _tableau[index];
            sb.Append($"Column {index + 1}: ");
            StringBuilder sbColumn = new();
            foreach (int card in i)
            {
                string cardString = Formatting.CardNumToString(card);
                sbColumn.Append($"{cardString}, ");
            }

            string column = sbColumn.ToString();
            if (column.Length > 0)
            {
                column = column[..^2];
            }
            sb.AppendLine(column);
        }
        
        sb.Append("Purgatory: ");
        if (_purgatory1 != -1)
        {
            sb.Append(Formatting.CardNumToString(_purgatory1));
        }

        if (story)
        {
            sb.Append(", ");
            if (_purgatory2 != -1)
            {
                sb.Append(Formatting.CardNumToString(_purgatory2));
            }
        }

        sb.AppendLine();

        for (int i = 0; i < 4; i++)
        {
            string suit = Formatting.SuitNames[i];
            string high = Formatting.CardNumToString(13 * i + _high[i]);
            string low = Formatting.CardNumToString(13 * i + _low[i]);
            string final = "";
            if (_final[i] != -1)
            {
                final = Formatting.CardNumToString(13 * i + _final[i]);
            }
            sb.AppendLine($"Foundation {suit}; High: {high}; Low: {low}; Final: {final}");
        }

        if (target != null)
        {
            sb.Append("Targets: ");
            for (int i = 0; i < target.Length; i++)
            {
                int t = target[i];
                if (t != -1)
                {
                    sb.Append($"{Formatting.RankAbbreviations[t]}{Formatting.SuitAbbreviations[i]}");
                    if (i < target.Length -1)
                    {
                        sb.Append(", ");
                    }
                }
            }
        }
        return sb.ToString();
    }
}
