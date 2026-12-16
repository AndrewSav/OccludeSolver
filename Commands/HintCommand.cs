using OccludeSolver.Engine;
using OccludeSolver.Format;
using OccludeSolver.Util;

namespace OccludeSolver.Commands;

internal static class HintCommand
{
    internal static void Run(CommandLine.Parameters commandLineParameters)
    {
        string path = Path.GetFullPath(commandLineParameters.Path);
        using FileSystemWatcher watcher = new(Path.GetDirectoryName(path)!, Path.GetFileName(path));
        object sync = new();
        List<State> pathToGoal = [];
        Deal? previous = null;
        TimeSpan lastSolveDuration = TimeSpan.Zero;
        // What verbose mode last printed. Kept when the round ends, unlike previous.
        int? shownSeed = null;
        int[]? shownTargets = null;

        watcher.Changed += OnChanged;
        watcher.Created += OnChanged;
        watcher.Renamed += OnChanged;
        watcher.EnableRaisingEvents = true;
        lock (sync) ShowHint();
        Console.ReadLine();

        void OnChanged(object sender, FileSystemEventArgs e)
        {
            lock (sync)
            {
                try
                {
                    ShowHint();
                }
                catch (IOException) { } // Another event follows while the file is being written.
                catch (Exception ex)
                {
                    previous = null;
                    Console.WriteLine($"Error reading watched deal: {ex.Message}");
                }
            }
        }

        // Prints the seed and the target cards at start-up and whenever either changes.
        // A new seed is a new deal, so its target cards are printed in full as well.
        void ShowDealInfo(int? seed, int[] targets)
        {
            bool newDeal = seed != null && seed != shownSeed;
            if (newDeal)
            {
                Console.WriteLine(shownSeed == null ? $"seed: {seed}" : $"seed changed: {seed}");
                shownSeed = seed;
            }

            bool none = targets.All(rank => rank == -1);
            string description = none ? "none" : Formatting.FormatTargets(targets);
            if (shownTargets == null || newDeal)
            {
                if (!none) Console.WriteLine($"target cards: {description}");
            }
            else if (!targets.AsSpan().SequenceEqual(shownTargets))
            {
                Console.WriteLine($"target cards changed: {description}");
            }
            shownTargets = targets;
        }

        void ShowHint()
        {
            Deal? deal = DealReader.ReadDeal(commandLineParameters, out int? savedSeed);
            if (deal == null)
            {
                previous = null;
                pathToGoal = [];
                return;
            }

            if (commandLineParameters.Verbose) ShowDealInfo(commandLineParameters.Seed ?? savedSeed, deal.Targets);

            // FileSystemWatcher can send several notifications for a single write.
            bool sameRules = previous != null && deal.SameRules(previous);
            if (sameRules && deal.Matches(previous!.Start)) return;

            bool sameTargets = previous != null && deal.Targets.AsSpan().SequenceEqual(previous.Targets);
            previous = deal;
            int index = sameRules ? pathToGoal.FindIndex(deal.Matches) : -1;
            if (index < 0)
            {
                // Same deal and targets, but the board is not on the advised path: the
                // player made a different move, or undid back past where the path starts.
                // New deals and target changes are reported by ShowDealInfo instead.
                if (commandLineParameters.Verbose && sameRules && sameTargets && pathToGoal.Count > 0)
                    Console.WriteLine("board is off the hinted path, searching again");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var stats = deal.Solve(commandLineParameters.Timeout, out pathToGoal);
                lastSolveDuration = sw.Elapsed;
                if (stats.Result != Solver.CheckStatusEnum.Solved)
                {
                    Console.WriteLine(SolveCommand.FormatSolveFailure(stats));
                    return;
                }
                pathToGoal = SplitBlockMoves(pathToGoal);
                index = 0;
            }

            if (index < pathToGoal.Count - 1)
            {
                var move = pathToGoal[index + 1].LastCardMove!;
                string message = Formatting.ShowCardMove(move.MovedCard, move.CardDestination);
                if (commandLineParameters.Verbose) message += $" ({FormatElapsedSeconds(lastSolveDuration)}s)";
                Console.WriteLine(message);
            }
        }
    }

    // The solver can move a run of cards between columns as one step (block compression),
    // but the game moves one card at a time. Hint compares the player's board with each
    // board on the path, so split every such step into one board per card moved.
    // Block moves only happen without a dynamic ritual, so the boards split from them
    // need no search state beyond a plain State.
    private static List<State> SplitBlockMoves(List<State> path)
    {
        if (path.Count == 0) return path;
        List<State> split = [path[0]];
        foreach (State board in path.Skip(1))
        {
            State.CardMove move = board.LastCardMove!;
            if (move.MovedCards.Length == 1)
            {
                split.Add(board);
                continue;
            }

            // Cards not yet moved stay where the previous board had them.
            byte[] data = (byte[])split[^1].Data.Clone();
            foreach (int card in move.MovedCards)
            {
                data[card] = board.Data[card];
                split.Add(new State((byte[])data.Clone(), new State.CardMove(split[^1], card, move.CardDestination)));
            }
        }
        return split;
    }

    private static int FormatElapsedSeconds(TimeSpan elapsed)
    {
        return (int)Math.Round(elapsed.TotalSeconds, MidpointRounding.AwayFromZero);
    }
}
