using System.Diagnostics;

namespace OccludeSolver.Engine;

// The A* search engine. It knows nothing about targets or rituals: Deal supplies the
// goal, the moves and the heuristic for the rules in force.
internal static class Solver
{
    // Optimisation toggle (registered in State.Optimisations as "closed-set").
    // Applied to both solve (path-reconstructing) and check (decision-only) calls into
    // Search: the closed set dedupes re-expansions of already-popped states. Off ⇒ both
    // rely on gScore relaxation only. Run-global, set once before the parallel loop
    // (parallel-safe, like State toggles). Note: the heuristic is weighted/inadmissible
    // (CardsLeft*2, w≈2), so a closed set in solve mode can lock in a suboptimal
    // first-pop g and produce longer solution paths. Comparing the goalG distribution
    // of runs with it on and off measures that.
    internal static bool UseClosedSet = true;

    internal enum CheckStatusEnum
    {
        Solved,
        TimedOut,
        Exhausted,
        // Deterministic neighbour-budget cutoff. Unlike TimedOut
        // (wall-clock, machine-dependent) this stops at an exactly reproducible point:
        // the first loop boundary at which cumulative NeighborsGenerated >= the budget.
        // Empirically (proxy-evidence run) duration is ~linear in NeighborsGenerated
        // (CV ~3% across a 100x runtime span), so a neighbour budget bounds wall-time
        // to a tight constant factor while staying fully diffable.
        Budgeted,
    }

    // Per-call deterministic search instrumentation. Created fresh per Search invocation
    // and returned by value — never static/shared, so it is safe under the
    // parallel-per-seed check runner. All counter fields are machine-independent and
    // exactly reproducible per (seed, build); Result is the only field that also depends
    // on the wall-clock timeout.
    internal sealed class SolveStats
    {
        // Nodes popped off open.
        public long StatesDequeued;

        // Nodes whose neighbours were generated. Coincides with StatesDequeued when the
        // closed set is off and the search exhausts (or is budget-cut without ever hitting
        // the goal); on a Solved run it is StatesDequeued − 1 because the goal node is
        // dequeued and returned before the expansion increment. Diverges further with the
        // closed set on by the closed.Add duplicate-skip count.
        public long StatesExpanded;

        // Total successors yielded by GetNextStates — the dominant cost unit.
        public long NeighborsGenerated;

        // gScore.Count — cross-mode comparable space/memory proxy.
        public int DiscoveredStates;

        // closed.Count; null when the closed set is off.
        public int? ClosedSetSize;

        // High-water mark of open.Count (the A* thrash signature).
        public int MaxOpenSetSize;

        // Deepest g of any *dequeued* node — the longest partial path the search actually
        // committed to (not just the frontier). Pairs with MaxOpenSetSize as the
        // deep-vs-wide blowup signature: deep+narrow = DFS-thrash down wrong paths;
        // shallow+wide = uninformative heuristic fanning out. Populated for every row incl.
        // Budgeted/Exhausted (unlike GoalG, which is goal-only).
        public int MaxGReached;

        // Solved / Exhausted / Budgeted / TimedOut. Deterministic for the first three; only
        // TimedOut is machine-dependent — and the benchmark path passes a neighbour budget
        // with no timeout, so a budgeted run's CSV never contains TimedOut.
        public CheckStatusEnum Result;

        // Required Final already ruled out by the starting foundations.
        public int? BlockedTarget;
        public string? BlockedByDynamicRitual;

        // g of the goal node. Solve: solution length. Check: depth the goal/>= 4 shortcut
        // fired (a proxy — not comparable to a solve Solved). Null when no goal reached.
        public int? GoalG;

        // Duplicate pops whose relaxations all failed. With the closed set off, a lazy guard
        // could skip these stale pops; a count of zero would show the guard cannot change
        // the output. Tracked only when Search is called with trackStaleReExpansions: true
        // (production: solve mode with the closed set off). Null otherwise.
        public long? StaleReExpansions;

        // Total open.Enqueue calls; EnqueueCount / DiscoveredStates is the no-decrease-key
        // duplication factor: how much a decrease-key priority queue could save.
        public long EnqueueCount;
    }

    // A* search where the goal is a predicate. Returns the SolveStats for this call (always
    // populated, including Result). If reconstructPath is true and the search reaches a
    // goal, path contains the reconstructed start→goal sequence (inclusive); otherwise it
    // is empty.
    //
    // Step cost is hardcoded to 1, since every move costs the same. A future variable-cost
    // need can add it back as a Func<T,T,double> parameter.
    //
    // T: node type (usable as a dictionary key; override Equals/GetHashCode if custom).
    // start: start node.
    // isGoal: returns true when a node is a goal.
    // getNeighbors: returns the neighbours of a node.
    // heuristic: estimated cost from a node to *some* goal (admissible/consistent if
    //   optimality matters). If unsure, use 0 to get Dijkstra.
    // timeout: wall-clock stop (machine-dependent → TimedOut). Interactive use only; the
    //   benchmark path passes null and uses neighborBudget instead.
    // neighborBudget: optional deterministic stop. Once cumulative neighbours generated
    //   reaches this, the search halts at the next loop boundary with Result=Budgeted.
    //   Independent of timeout; whichever trips first wins.
    // path: the path from start to the found goal (inclusive). Empty if the search didn't
    //   solve, or if reconstructPath was false.
    // reconstructPath: when true, parent pointers are captured during the search and a
    //   path is reconstructed on a Solved outcome. When false, no parent dict is allocated
    //   and the search is cheaper.
    // trackStaleReExpansions: when true, allocate a popped set and count duplicate pops
    //   whose relaxations all fail (SolveStats.StaleReExpansions). Used to measure solve
    //   mode with the closed set off. Pointless when the closed set is on (those pops are
    //   skipped before any neighbour generation), so the caller is expected to gate it.
    // comparer: optional equality comparer for T.
    public static SolveStats Search<T>(
        T start,
        Func<T, bool> isGoal,
        Func<T, IEnumerable<T>> getNeighbors,
        Func<T, double> heuristic,
        TimeSpan? timeout,
        long? neighborBudget,
        out List<T> path,
        bool reconstructPath = false,
        bool trackStaleReExpansions = false,
        IEqualityComparer<T>? comparer = null) where T : notnull
    {
        comparer ??= EqualityComparer<T>.Default;
        var stats = new SolveStats { StaleReExpansions = trackStaleReExpansions ? 0 : null };
        Stopwatch sw = Stopwatch.StartNew();

        var open = new PriorityQueue<T, double>();
        var gScore = new Dictionary<T, double>(comparer) { [start] = 0.0 };
        var inOpen = new HashSet<T>(comparer);
        // closed is consulted only when UseClosedSet is true; always allocated for branch
        // simplicity (one empty HashSet/search is negligible vs the per-node dict work).
        var closed = new HashSet<T>(comparer);
        // Optional bookkeeping dicts — null when the caller didn't ask, so we skip the
        // per-step writes entirely (the cheap-search-mode path).
        var cameFrom = reconstructPath ? new Dictionary<T, T>(comparer) : null;
        var popped = trackStaleReExpansions ? new HashSet<T>(comparer) : null;

        open.Enqueue(start, heuristic(start));
        inOpen.Add(start);
        stats.EnqueueCount++;
        stats.MaxOpenSetSize = open.Count;

        path = [];
        while (open.Count > 0)
        {
            if (timeout != null && sw.Elapsed > timeout)
            {
                stats.Result = CheckStatusEnum.TimedOut;
                stats.DiscoveredStates = gScore.Count;
                stats.ClosedSetSize = UseClosedSet ? closed.Count : null;
                return stats;
            }
            // Deterministic budget cutoff at a clean loop boundary (whole nodes only) so
            // the stop point is byte-identical on every machine. Per-node fan-out is small,
            // so overshoot past the budget is negligible and itself deterministic.
            if (neighborBudget != null && stats.NeighborsGenerated >= neighborBudget)
            {
                stats.Result = CheckStatusEnum.Budgeted;
                stats.DiscoveredStates = gScore.Count;
                stats.ClosedSetSize = UseClosedSet ? closed.Count : null;
                return stats;
            }

            var current = open.Dequeue();
            inOpen.Remove(current);
            stats.StatesDequeued++;
            int gCurrent = (int)gScore[current];
            if (gCurrent > stats.MaxGReached) { stats.MaxGReached = gCurrent; }
            if (UseClosedSet && !closed.Add(current))
            {
                continue;
            }
            bool duplicatePop = popped != null && !popped.Add(current);

            if (isGoal(current))
            {
                stats.Result = CheckStatusEnum.Solved;
                stats.GoalG = (int)gScore[current];
                stats.DiscoveredStates = gScore.Count;
                stats.ClosedSetSize = UseClosedSet ? closed.Count : null;
                if (cameFrom != null) { path = ReconstructPath(cameFrom, current); }
                return stats;
            }

            stats.StatesExpanded++;
            bool anyRelaxation = false;
            foreach (var neighbor in getNeighbors(current))
            {
                stats.NeighborsGenerated++;
                if (UseClosedSet && closed.Contains(neighbor))
                {
                    continue;
                }
                var tentative = gScore[current] + 1;

                if (!gScore.TryGetValue(neighbor, out var best) || tentative < best)
                {
                    anyRelaxation = true;
                    cameFrom?[neighbor] = current;
                    gScore[neighbor] = tentative;
                    var f = tentative + heuristic(neighbor);

                    // PriorityQueue has no decrease-key; re-enqueue works.
                    if (!inOpen.Contains(neighbor))
                    {
                        open.Enqueue(neighbor, f);
                        inOpen.Add(neighbor);
                    }
                    else
                    {
                        open.Enqueue(neighbor, f);
                    }
                    stats.EnqueueCount++;
                }
            }

            if (popped != null && duplicatePop && !anyRelaxation)
            {
                stats.StaleReExpansions++;
            }
            if (open.Count > stats.MaxOpenSetSize)
            {
                stats.MaxOpenSetSize = open.Count;
            }
        }

        stats.Result = CheckStatusEnum.Exhausted;
        stats.DiscoveredStates = gScore.Count;
        stats.ClosedSetSize = UseClosedSet ? closed.Count : null;
        return stats;
    }

    private static List<T> ReconstructPath<T>(Dictionary<T, T> cameFrom, T current) where T : notnull
    {
        var path = new List<T> { current };
        while (cameFrom.TryGetValue(current, out var prev))
        {
            current = prev;
            path.Add(current);
        }
        path.Reverse();
        return path;
    }
}
