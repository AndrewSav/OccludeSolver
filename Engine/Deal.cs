using OccludeSolver.Format;

namespace OccludeSolver.Engine;

// One deal to solve: a board and the rules it is played under. The single entry point
// for solving, used by solve, hint and the benchmarks. It rules out hopeless deals, then
// gives Solver.Search the goal, the moves and the heuristic for those rules. Requested Finals
// are constant throughout the search. Two dynamic rituals need more than the board to
// tell positions apart, so they search subclasses of State that carry it:
// MagicianWestState (whose turn it is) and CoffinWestState (the targets locked so far).
internal sealed class Deal
{
    // Heuristic toggle (registered in State.Optimisations as "tableau-breaks"): count
    // covered cards that block their own suit in the heuristic. Run-global, set once before
    // any search.
    internal static bool UseTableauBreaks = true;

    internal readonly State Start;
    // The targets at the start, one rank per suit or -1 for none: the fixed or requested
    // Finals, or what a dynamic ritual has chosen so far.
    internal readonly int[] Targets;
    internal readonly bool Story;
    internal readonly DynamicRitualHistory History;
    private readonly int[]? _requested;

    internal Deal(State board, bool story, int[]? targets, DynamicRitualHistory history, int[]? requested)
    {
        Story = story;
        History = history;
        _requested = requested;
        if (history.Ritual == DynamicRitual.None) targets = requested ?? targets;
        int[] choices = targets == null ? [-1, -1, -1, -1] : [.. targets];
        if (history.Ritual == DynamicRitual.StubEast)
        {
            if (board.Purgatory1 != -1 || board.Purgatory2 != -1) History = history with { PurgatoryUsed = true };
            // The saved target list can be stale after undo. Stub recalculates it
            // from the Finals, provided the suit has never visited Purgatory.
            if (!History.PurgatoryUsed)
                for (int suit = 0; suit < 4; suit++) choices[suit] = board.FinalRank(suit);
        }
        if (history.Ritual == DynamicRitual.CoffinWest)
        {
            // A hand-written board may only have the current occupants.
            foreach (int card in new[] { board.Purgatory1, board.Purgatory2 })
            {
                if (card == -1 || choices[card / 13] != -1) continue;
                if (board.Purgatory1 != -1 && board.Purgatory2 != -1 && board.Purgatory1 / 13 == board.Purgatory2 / 13)
                    throw new ArgumentException("Both Purgatory cards have the same suit. Specify its first visit in Targets.");
                choices[card / 13] = card % 13;
            }
        }
        Targets = choices;
        Start = history.Ritual switch
        {
            DynamicRitual.MagicianWest => new MagicianWestState(board, history.NextSuit),
            DynamicRitual.CoffinWest => new CoffinWestState(board, choices),
            _ => board,
        };
    }

    // A deal with fixed targets and no dynamic ritual, as the benchmarks run it.
    internal static Deal Fixed(State board, bool story, int[]? targets) =>
        new(board, story, targets, new DynamicRitualHistory(DynamicRitual.None), requested: null);

    // The CLI restrictions are constant for a watcher. Column permutations are
    // equivalent for searching, but a hint names a particular physical column.
    internal bool SameRules(Deal other) => Story == other.Story && History.Ritual == other.History.Ritual &&
        History.PurgatoryUsed == other.History.PurgatoryUsed;

    internal bool Matches(State board)
    {
        return board == Start && board.Data.AsSpan().SequenceEqual(Start.Data);
    }

    // Finds a path to the goal. timeout stops the search by wall clock (solve and hint);
    // neighborBudget stops it at a reproducible point (the benchmarks).
    internal Solver.SolveStats Solve(TimeSpan? timeout, out List<State> path, long? neighborBudget = null)
    {
        path = [];
        if (FindBlock(reconstructPath: true) is { } blocked) return blocked;
        // A stale re-expansion can only happen with the closed set off, so count them only then.
        return Solver.Search(Start, IsGoal, Neighbors, GetHeuristic(), timeout, neighborBudget, out path,
            reconstructPath: true, trackStaleReExpansions: !Solver.UseClosedSet);
    }

    // Asks only whether the deal can be solved, for the check benchmarks. No path is kept,
    // and four empty columns count as solved. Fixed targets only.
    internal Solver.SolveStats Check(TimeSpan? timeout, long? neighborBudget)
    {
        if (History.Ritual != DynamicRitual.None)
            throw new InvalidOperationException("The solvability check supports fixed targets only.");
        if (FindBlock(reconstructPath: false) is { } blocked) return blocked;
        return Solver.Search(Start, board => IsGoal(board) || board.EmptyTableauColumnCount >= 4,
            Neighbors, GetHeuristic(), timeout, neighborBudget, out _);
    }

    // The rules this deal is under can rule it out before any search.
    private Solver.SolveStats? FindBlock(bool reconstructPath)
    {
        if (History is { Ritual: DynamicRitual.StubEast, PurgatoryUsed: true })
            return Blocked(reconstructPath, reason: "Purgatory was already used this round. Stub East counts even undone visits");
        // Even four empty columns cannot recover a card from a foundation.
        if ((Start.FindBlockedTarget(Targets) ?? Start.FindBlockedTarget(_requested)) is { } card)
            return Blocked(reconstructPath, card: card);
        if (History.Ritual != DynamicRitual.None && LostCoin() is { } lost)
            return Blocked(reconstructPath, reason: lost);
        return null;
    }

    // Every early failure reports the stats of a search that explored nothing, the same
    // ones a real search would fill, so benchmark rows have the same columns either way.
    private static Solver.SolveStats Blocked(bool reconstructPath, int? card = null, string? reason = null) => new()
    {
        Result = Solver.CheckStatusEnum.Exhausted,
        BlockedTarget = card,
        BlockedByDynamicRitual = reason,
        ClosedSetSize = Solver.UseClosedSet ? 0 : null,
        StaleReExpansions = reconstructPath && !Solver.UseClosedSet ? 0 : null,
    };

    private string? LostCoin()
    {
        for (int suit = 0; suit < 4; suit++)
        {
            int final = Start.FinalRank(suit);
            int chosen = Targets[suit];
            if (final != -1 && chosen != final)
                return $"{Formatting.SuitNames[suit]} already finished without earning its coin";
            if (History.Ritual == DynamicRitual.MagicianWest && chosen != final)
                return $"the Magician target for {Formatting.SuitNames[suit]} is outside Final";
            if (chosen != -1 && _requested != null && _requested[suit] != -1 && _requested[suit] != chosen)
                return $"{Formatting.SuitNames[suit]} already has a different ritual target";
        }
        return null;
    }

    private bool IsGoal(State board)
    {
        switch (History.Ritual)
        {
            case DynamicRitual.None:
                return board.IsFinalState(Targets);
            case DynamicRitual.CoffinWest:
                // Every suit must have locked a card and finished with it.
                int[] locked = ((CoffinWestState)board).Targets;
                return board.IsFinalState(_requested) && Array.IndexOf(locked, -1) < 0 && board.IsFinalState(locked);
            default:
                // Magician West and Stub East: the moves allowed make every Final placed
                // earn its coin, so the goal is all four placed, with any requested Finals.
                return board.IsFinalState(_requested);
        }
    }

    private IEnumerable<State> Neighbors(State board) => History.Ritual switch
    {
        DynamicRitual.None => board.GetNextStates(Story, Targets),
        DynamicRitual.MagicianWest => MagicianWestNeighbors((MagicianWestState)board),
        DynamicRitual.CoffinWest => CoffinWestNeighbors((CoffinWestState)board),
        // Stub East: passing StubEast makes GetNextStates leave out every move into Purgatory.
        _ => board.GetNextStates(Story, _requested, History.Ritual),
    };

    private IEnumerable<State> MagicianWestNeighbors(MagicianWestState current)
    {
        int nextSuit = (current.NextSuit + 1) % 4;
        foreach (State board in current.GetNextStates(Story, _requested, DynamicRitual.MagicianWest))
        {
            State.CardMove move = board.LastCardMove!;
            int suit = move.MovedCard / 13;
            if (move.CardDestination == State.CardDestinationEnum.Foundation)
            {
                bool final = board.FinalRank(suit) == move.MovedCard % 13;
                // On its turn a suit's foundation card becomes its target, so it has to be
                // the Final. Off its turn a Final would leave no card to become the target.
                if (current.NextSuit == suit != final) continue;
            }
            yield return new MagicianWestState(board, nextSuit);
        }
    }

    private IEnumerable<State> CoffinWestNeighbors(CoffinWestState current)
    {
        foreach (State board in current.GetNextStates(Story, _requested, DynamicRitual.CoffinWest))
        {
            State.CardMove move = board.LastCardMove!;
            int suit = move.MovedCard / 13;
            int rank = move.MovedCard % 13;
            int[] targets = current.Targets;
            if (move.CardDestination == State.CardDestinationEnum.Foundation)
            {
                bool final = board.FinalRank(suit) == rank;
                // A locked card must go to Final. A Final before its suit locks a card
                // leaves no card to lock.
                if (targets[suit] == rank != final) continue;
            }
            else if (targets[suit] == -1 &&
                     move.CardDestination is State.CardDestinationEnum.Purgatory1 or State.CardDestinationEnum.Purgatory2)
            {
                if (_requested != null && _requested[suit] != -1 && _requested[suit] != rank) continue;
                // Copy only when locking a new suit. A state's targets never change.
                targets = [.. targets];
                targets[suit] = rank;
            }
            yield return new CoffinWestState(board, targets);
        }
    }

    // Fixed targets and the dynamic rituals estimate the same thing, the moves left from a
    // board, but weigh it differently. These weights only affect expansion order.
    private Func<State, double> GetHeuristic()
    {
        if (History.Ritual != DynamicRitual.None) return DynamicHeuristic;
        // Reserving specific finals can require many moves between foundation
        // plays. Reward uncovering cards during those stretches. Keep the
        // shorter paths of the original weighted heuristic for free choice.
        if (UseTableauBreaks && Targets.Any(rank => rank != -1))
            return static board => board.CardsLeft * 2 + board.CountTableauBreaks();
        return static board => board.CardsLeft * 2;
    }

    private static double DynamicHeuristic(State board)
    {
        // A free column gives room to adjust the Magician cycle, move a Coffin
        // target out of Purgatory, or play without Purgatory at all. Also reward
        // each first visit in Coffin.
        int visitsLeft = board is CoffinWestState coffin ? coffin.Targets.AsSpan().Count(-1) : 0;
        int breaks = UseTableauBreaks ? board.CountTableauBreaks() : 0;
        return 3 * (board.CardsLeft + breaks)
             + 2 * (visitsLeft - board.EmptyTableauColumnCount);
    }
}
