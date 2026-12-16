using OccludeSolver.Format;
using System.Text;
// ReSharper disable UnusedMember.Global

namespace OccludeSolver.Engine;

class State : IEquatable<State>
{
    // Benchmark optimisation toggles. Run-global config: set once
    // before the parallel seed loop and never mutated during it, so a plain static is
    // parallel-safe here (unlike per-call SolveStats — these are read-only shared config,
    // identical for every seed in a run). Default true = current (fully-optimised)
    // behaviour; a CLI flag flips one off to check whether it changes any result (an OFF
    // run compared with an all-on run of the same seeds).
    //   _emptyColumnDominated: skip the empty-column destination entirely when a
    //     compatible NON-empty target exists. This is a *dominance heuristic* (assumes the
    //     empty-column move is never needed if you can stack on a pile) — potentially
    //     LOSSY, so the one most worth checking. Off = also generate the empty-column move.
    //   _emptyColumnSymmetry: empty columns are interchangeable, so emit only one
    //     empty-column move per card. A *pure symmetry* reduction — provably sound. Off =
    //     a move for every empty column.
    //   _blockCompression: collapse a compatible top tableau run into one move. Off =
    //     move only the top card.
    //   _canonicalHash: collapse tableau column-permutation symmetry at the
    //     state-equality level — sort columns by top card before hashing, so two
    //     boards differing only by column order hash and compare equal. A *pure
    //     symmetry* reduction — provably sound (different from _emptyColumnSymmetry, which collapses
    //     the symmetry only at move-generation time per parent). Off = today's
    //     physical-byte SequenceEqual.
    private static bool _emptyColumnDominated = true;
    private static bool _emptyColumnSymmetry = true;
    private static bool _blockCompression = true;
    private static bool _canonicalHash = true;

    // Central registry — the ONLY place that enumerates toggleable optimisations. Adding
    // a future optimisation = one static above + one guard in MoveCard + one row here
    // (no new CLI flag, no Parameters field). `--disable-opt <key[,key...]>` validates
    // against Keys and calls SetEnabled(key,false) before the parallel run.
    private static readonly IReadOnlyDictionary<string, Action<bool>> Optimisations =
        new Dictionary<string, Action<bool>>(StringComparer.Ordinal)
        {
            ["empty-col-dominated"] = v => _emptyColumnDominated = v, // (lossy?)
            ["empty-col-symmetry"] = v => _emptyColumnSymmetry = v,   // (sound)
            ["block-compression"] = v => _blockCompression = v,
            ["canonical-hash"] = v => _canonicalHash = v,             // (sound)
            // Search-structure toggle (not a move-gen pruning): Solver.Search's closed set (check and solve).
            ["closed-set"] = v => Solver.UseClosedSet = v,
            // Heuristic toggle: Deal's heuristics count tableau breaks (fixed and dynamic targets).
            ["tableau-breaks"] = v => Deal.UseTableauBreaks = v,
        };

    internal readonly byte[] Data;            // The "main" array with the game state (layout described at SpecialLocationsEnum)
    internal readonly CardMove? LastCardMove; // Previous game state (if any)

    // Canonical 52-byte view: tableau columns renumbered to canonical order, all
    // other bytes copied through verbatim. Populated only when _canonicalHash is on;
    // stays null otherwise.
    private readonly byte[]? _canonical;

    private readonly int _hash;

    // This is immutable expansion of the Data array game state that is easier to work with
    // It is filled out in the object constructor, by the ValidateState method below
    // For the foundations/purgatories -1 represents absence of a card.
    // When the constructor is finished _low/_high will not have -1s any longer
    private readonly int[] _low = [-1, -1, -1, -1];
    private readonly int[] _high = [-1, -1, -1, -1];
    private readonly int[] _final = [-1, -1, -1, -1];
    private readonly int[][] _tableau = new int[8][];
    private int _purgatory1 = -1;
    private int _purgatory2 = -1;
    private int _cardsLeft;

    // We represent the game state as a 52-element byte array, one byte per card.
    // Foundation cards that are not visible (covered by the top card of the foundation)
    // are represented by zero.
    // In each byte, the three high bits indicate the tableau column, and the last five the row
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

    internal static string[] OptimisationKeys => [.. Optimisations.Keys];
    internal static void SetEnabled(string key, bool enabled) => Optimisations[key](enabled);

    // This enum represents the destination of a card moved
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
    // and records the card move that reaches the current game state. Compressed
    // tableau moves can contain multiple physical card moves in move order.
    internal class CardMove(State previousState, int movedCard, CardDestinationEnum cardDestination, int[]? movedCards = null)
    {
        internal readonly State PreviousState = previousState;
        internal readonly int MovedCard = movedCard;
        internal readonly int[] MovedCards = movedCards == null ? [movedCard] : (int[])movedCards.Clone();
        internal readonly CardDestinationEnum CardDestination = cardDestination;
    }

    internal State(byte[] data)
    {
        if (!ValidateState(data))
        {
            throw new ArgumentException("State is invalid", nameof(data));
        }
        Data = data;
        if (_canonicalHash)
        {
            _canonical = ComputeCanonical(data);
            _hash = CalculateHashCode(_canonical);
        }
        else
        {
            _hash = CalculateHashCode(data);
        }
    }

    internal State(byte[] data, CardMove move) : this(data)
    {
        LastCardMove = move;
    }

    // For subclasses that add search state to a board. Shares the board's contents,
    // which never change after construction, instead of parsing Data again.
    protected State(State board)
    {
        Data = board.Data;
        LastCardMove = board.LastCardMove;
        _canonical = board._canonical;
        _hash = board._hash;
        _low = board._low;
        _high = board._high;
        _final = board._final;
        _tableau = board._tableau;
        _purgatory1 = board._purgatory1;
        _purgatory2 = board._purgatory2;
        _cardsLeft = board._cardsLeft;
    }

    // -------------------------------------
    // This block implements comparability requirement for state
    // so it could be used as a dictionary key and also compared directly
    // A subclass adds its own search state to the comparison, so boards of different
    // types are never equal.
    public virtual bool Equals(State? other)
    {
        if (other is null || other.GetType() != GetType()) return false;
        return _canonical != null && other._canonical != null
            ? _canonical.SequenceEqual(other._canonical)
            : Data.SequenceEqual(other.Data);
    }
    public override bool Equals(object? obj) => Equals(obj as State);
    private static int CalculateHashCode(byte[] data)
    {
        var hc = new HashCode();
        foreach (var b in data) hc.Add(b);
        return hc.ToHashCode();
    }

    // Build the canonical column-renumbered view. _tableau must already be
    // populated by ValidateState. Within a valid state every card is at exactly one
    // position, so the top card of each non-empty column is globally unique → a
    // single int-compare per pair suffices as a total order. Empties sort last.
    // Tie-break by physical index (ties only between empties, which don't carry
    // column-bit-bearing cards) so perm is reproducible if anything inspects it.
    private byte[] ComputeCanonical(byte[] data)
    {
        int[] originalOrder = [0, 1, 2, 3, 4, 5, 6, 7];
        Array.Sort(originalOrder, (x, y) =>
        {
            int d = CompareColumns(_tableau[x], _tableau[y]);
            return d != 0 ? d : x.CompareTo(y);
        });

        int[] perm = new int[8];
        for (int pos = 0; pos < 8; pos++)
        {
            perm[originalOrder[pos]] = pos;
        }

        byte[] canonical = new byte[52];
        for (int card = 0; card < 52; card++)
        {
            byte b = data[card];
            int row = b & 0b00011111;
            if (row is >= 1 and < (int)SpecialLocationsEnum.Purgatory2)
            {
                int oldCol = (b & 0b11100000) >> 5;
                int newCol = perm[oldCol];
                canonical[card] = (byte)((newCol << 5) | row);
            }
            else
            {
                canonical[card] = b;
            }
        }
        return canonical;
    }

    private static int CompareColumns(int[] a, int[] b)
    {
        if (a.Length == 0) return b.Length == 0 ? 0 : 1;   // empties last
        if (b.Length == 0) return -1;
        return a[^1].CompareTo(b[^1]);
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


    public int CardsLeft => _cardsLeft;
    internal int FinalRank(int suit) => _final[suit];
    internal int Purgatory1 => _purgatory1;
    internal int Purgatory2 => _purgatory2;
    internal int EmptyTableauColumnCount => _tableau.Count(x => x.Length == 0);

    // A pair that cannot stack came from the deal. Once separated, legal
    // tableau moves can never recreate it, even when moving a whole run.
    internal int CountTableauBreaks()
    {
        int breaks = 0;
        foreach (int[] column in _tableau)
        {
            for (int i = 1; i < column.Length; i++)
            {
                if (!CanStackOn(column[i], column[i - 1])) breaks++;
            }
        }
        return breaks;
    }

    // If the data in the byte array cannot be interpreted as a valid game state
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

    // Foundation moves are irreversible. The Low and High ranks include all
    // covered cards, so this also catches a target that is no longer visible.
    internal int? FindBlockedTarget(int[]? targets)
    {
        if (targets == null) return null;
        for (int suit = 0; suit < 4; suit++)
        {
            int rank = targets[suit];
            if (rank == -1 || _final[suit] == rank) continue;
            if (_final[suit] != -1 || rank <= _low[suit] || rank >= _high[suit])
            {
                return suit * 13 + rank;
            }
        }
        return null;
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
    internal List<State> GetNextStates(bool story, int[]? target = null, DynamicRitual dynamicRitual = DynamicRitual.None)
    {
        List<State> result = [];
        foreach (int[] i in _tableau) // Each column-end tableau card can potentially be moved
        {
            if (i.Length == 0) continue; // but not if there are no cards in the column
            int card = i[^1]; 
            result.AddRange(MoveCard(story, card, i, target, dynamicRitual));
        }
        if (_purgatory1 != -1) // We also can potentially move a card from purgatories
        {
            result.AddRange(MoveCard(story, _purgatory1, null, target, dynamicRitual));
        }

        if (_purgatory2 != -1 && story)
        {
            result.AddRange(MoveCard(story, _purgatory2, null, target, dynamicRitual));
        }

        // Foundation moves first gives faster searches. The rest of the key makes the
        // order total, so it depends only on the moves and not on how they were generated.
        result.Sort(CompareMoves);
        return result;
    }

    private static int CompareMoves(State x, State y)
    {
        CardMove a = x.LastCardMove!;
        CardMove b = y.LastCardMove!;
        int byFoundation = (b.CardDestination == CardDestinationEnum.Foundation).CompareTo(a.CardDestination == CardDestinationEnum.Foundation);
        if (byFoundation != 0) return byFoundation;
        int byDestination = a.CardDestination.CompareTo(b.CardDestination);
        if (byDestination != 0) return byDestination;
        int byCard = a.MovedCard.CompareTo(b.MovedCard);
        if (byCard != 0) return byCard;
        int byBlock = a.MovedCards.AsSpan().SequenceCompareTo(b.MovedCards);
        if (byBlock != 0) return byBlock;
        // Distinct moves give distinct boards, so this settles anything the move key does not.
        return x.Data.AsSpan().SequenceCompareTo(y.Data);
    }

    private List<State> MoveCard(bool story, int card, int[]? sourceColumn, int[]? finalTargets, DynamicRitual dynamicRitual)
    {
        List<State> result = [];
        int suit = card / 13;
        int rank = card % 13;
        int tableauMoveCard = card;
        bool triedEmptyColumnTarget = false;

        // FoundationStack.PlaceCard puts a card matching both piles in Final only.
        // Putting it on Low or High instead leaves no card to finish this suit.
        bool fitsLow = rank == _low[suit] + 1;
        bool fitsHigh = rank == _high[suit] - 1;
        bool reservedForFinal = finalTargets?[suit] == rank;
        if (fitsLow && fitsHigh)
        {
            byte[] n = (byte[])Data.Clone();
            n[card] = (byte)SpecialLocationsEnum.FoundationFinal;
            result.Add(new State(n, new(this, card, CardDestinationEnum.Foundation)));
        }
        else if (fitsHigh && !reservedForFinal)
        {
            byte[] n = (byte[])Data.Clone();
            n[card] = (byte)SpecialLocationsEnum.FoundationHigh;
            n[card + 1] = 0; // previous top card becomes hidden
            result.Add(new State(n, new(this, card, CardDestinationEnum.Foundation)));
        }
        else if (fitsLow && !reservedForFinal)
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
                CanStackOn(tableauMoveCard, targetColumn[^1])
            )
            {
                if (targetColumn.Length == 0)
                {
                    // Optimisation (dominance heuristic — potentially lossy): if this
                    // card can move to a compatible non-empty column, skip the empty-column
                    // destination entirely. Gated independently by _emptyColumnDominated.
                    if (dynamicRitual == DynamicRitual.None && _emptyColumnDominated && _tableau.Any(nonEmptyTargetColumn =>
                            sourceColumn != nonEmptyTargetColumn &&
                            nonEmptyTargetColumn.Length > 0 &&
                            CanStackOn(tableauMoveCard, nonEmptyTargetColumn[^1])))
                    {
                        continue;
                    }

                    // Optimisation (pure symmetry — sound): empty columns are
                    // equivalent destinations, so one empty-column move per card is enough.
                    // Gated independently by _emptyColumnSymmetry.
                    if (_emptyColumnSymmetry)
                    {
                        if (triedEmptyColumnTarget) continue;
                        triedEmptyColumnTarget = true;
                    }
                }
                int[] tableauMoveBlock = [card];
                // Dynamic rituals need every intermediate choice and transfer.
                if (dynamicRitual == DynamicRitual.None && sourceColumn != null && _blockCompression)
                {
                    // Optimisation: compress a compatible top tableau run into one
                    // generated move. The block is returned in the same order the game
                    // would move those cards one by one: top to bottom. (Gated by the
                    // _blockCompression toggle.)
                    tableauMoveBlock = GetTableauMoveBlock(card, sourceColumn, targetColumn, story);
                }
                byte[] n = (byte[])Data.Clone();
                for (int i = 0; i < tableauMoveBlock.Length; i++)
                {
                    n[tableauMoveBlock[i]] = (byte)((column << 5) | (targetColumn.Length + i + 1));
                }
                result.Add(new State(n, new(this, tableauMoveCard, (CardDestinationEnum)column, tableauMoveBlock)));
            }
        }

        if (dynamicRitual == DynamicRitual.StubEast) return result;
        if (_purgatory1 == -1)
        {
            byte[] n = (byte[])Data.Clone();
            n[card] = (byte)SpecialLocationsEnum.Purgatory1;
            result.Add(new State(n, new(this, card, CardDestinationEnum.Purgatory1)));
        }
        // Optimisation: Purgatory1/Purgatory2 are interchangeable holding slots,
        // so when both are empty a move to either is the same position by
        // symmetry. Emit the Purgatory2 move only when Purgatory1 is occupied.
        else if (_purgatory2 == -1 && story)
        {
            byte[] n = (byte[])Data.Clone();
            n[card] = (byte)SpecialLocationsEnum.Purgatory2;
            result.Add(new State(n, new(this, card, CardDestinationEnum.Purgatory2)));
        }

        return result;
    }

    private static bool CanStackOn(int movingCard, int targetCard)
    {
        return targetCard / 13 == movingCard / 13 && Math.Abs(targetCard % 13 - movingCard % 13) == 1;
    }

    private int[] GetTableauMoveBlock(int topCard, int[] sourceColumn, int[] targetColumn, bool story)
    {
        int blockStart = sourceColumn.Length - 1;
        if (sourceColumn[blockStart] != topCard)
        {
            throw new ApplicationException("Only the top card can start a tableau move block");
        }

        while (blockStart > 0)
        {
            int cardBelowBlock = sourceColumn[blockStart - 1];
            if (!CanStackOn(sourceColumn[blockStart], cardBelowBlock))
            {
                break;
            }

            if (ShouldStopBeforeAddingBlockCard(blockStart - 1, sourceColumn, targetColumn, story))
            {
                break;
            }

            blockStart--;
        }

        return [.. sourceColumn[blockStart..].Reverse()];
    }

    private bool ShouldStopBeforeAddingBlockCard(int candidateIndex, int[] sourceColumn, int[] targetColumn, bool story)
    {
        int candidate = sourceColumn[candidateIndex];

        // Rule A: keep this card as a scaffold if an exposed adjacent card outside
        // the source/target column pair can immediately move onto it.
        if (HasExternalCompatibleTopCard(candidate, sourceColumn, targetColumn, story))
        {
            return true;
        }

        // Rule B: with a free purgatory slot, stop early if this card can be parked
        // there and expose a scaffold for an outside adjacent card.
        if (!HasFreePurgatorySlot(story) || candidateIndex == 0)
        {
            return false;
        }

        int nextSourceTopCard = sourceColumn[candidateIndex - 1];
        return HasExternalCompatibleTopCard(nextSourceTopCard, sourceColumn, targetColumn, story);
    }

    private bool HasExternalCompatibleTopCard(int scaffoldCard, int[] sourceColumn, int[] targetColumn, bool story)
    {
        foreach (int[] column in _tableau)
        {
            if (column == sourceColumn || column == targetColumn || column.Length == 0)
            {
                continue;
            }

            if (CanStackOn(column[^1], scaffoldCard))
            {
                return true;
            }
        }

        return IsUsablePurgatoryCardCompatible(_purgatory1, scaffoldCard) ||
               story && IsUsablePurgatoryCardCompatible(_purgatory2, scaffoldCard);
    }

    private bool HasFreePurgatorySlot(bool story)
    {
        return _purgatory1 == -1 || story && _purgatory2 == -1;
    }

    private static bool IsUsablePurgatoryCardCompatible(int purgatoryCard, int scaffoldCard)
    {
        return purgatoryCard != -1 && CanStackOn(purgatoryCard, scaffoldCard);
    }

    // Convert this state to our custom "human-readable" format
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
            sb.AppendLine($"Foundation {suit}; High: {high}, Low: {low}, Final: {final}");
        }

        if (target != null)
        {
            sb.Append("Targets: ");
            sb.AppendLine(Formatting.FormatTargets(target));
        }
        return sb.ToString();
    }
}
