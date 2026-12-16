using OccludeSolver.Engine;
using OccludeSolver.Format;
using OccludeSolver.Util;

namespace OccludeSolver.Commands;

internal static class SolveCommand
{
    internal static void Run(CommandLine.Parameters options)
    {
        Deal deal = DealReader.ReadDeal(options, out int? savedSeed) ?? throw new ApplicationException("The save file does not have a deal");
        // A --seed deal already reported its seed at startup.
        if (options.Seed == null && savedSeed != null)
        {
            Console.WriteLine($">Seed: {savedSeed}");
        }
        string humanReadableState = deal.Start.ToHumanReadable(deal.Story, deal.Targets) + deal.History;
        Console.WriteLine(">Game state:");
        string separator = new('-', humanReadableState.Split('\n', '\r').Max(x => x.Length));
        Console.WriteLine(separator);
        Console.Write(humanReadableState);
        Console.WriteLine(separator);

        var stats = deal.Solve(options.Timeout, out var result);
        if (stats.Result != Solver.CheckStatusEnum.Solved)
        {
            Console.WriteLine(FormatSolveFailure(stats));
            return;
        }

        if (deal.History.Ritual != DynamicRitual.None)
        {
            // A dynamic ritual's targets are the Finals the solution ends with.
            int[] finals = [.. Enumerable.Range(0, 4).Select(result[^1].FinalRank)];
            Console.WriteLine($">Finals: {Formatting.FormatTargets(finals)}");
        }
        Console.WriteLine(">Solution:");
        foreach (State board in result.Skip(1))
        {
            State.CardMove move = board.LastCardMove!;
            foreach (int movedCard in move.MovedCards)
            {
                Console.WriteLine(Formatting.ShowCardMove(movedCard, move.CardDestination));
            }
        }
        Console.WriteLine($">Total: {result.Skip(1).Sum(x => x.LastCardMove!.MovedCards.Length)}");
    }

    internal static string FormatSolveFailure(Solver.SolveStats stats)
    {
        if (stats.BlockedTarget is { } card)
        {
            return $"Solution not found ({Formatting.CardNumToString(card)} is already on a foundation outside the Final slot)";
        }
        if (stats.BlockedByDynamicRitual != null) return $"Solution not found ({stats.BlockedByDynamicRitual})";
        return stats.Result switch
        {
            Solver.CheckStatusEnum.TimedOut => "Solution not found (search timed out)",
            Solver.CheckStatusEnum.Exhausted => "Solution not found (search exhausted)",
            Solver.CheckStatusEnum.Budgeted => "Solution not found (neighbour budget reached)",
            _ => throw new ArgumentOutOfRangeException(nameof(stats), stats.Result, "Expected a failed search"),
        };
    }
}
