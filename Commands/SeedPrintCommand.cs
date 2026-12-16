using OccludeSolver.Engine;

namespace OccludeSolver.Commands;

internal static class SeedPrintCommand
{
    private static readonly int[] EmptyTargets = [-1, -1, -1, -1];

    internal static void Run(int seed, bool full)
    {
        State state = new(DealGenerator.GenerateGameInitialState(seed));
        string humanReadableState = state.ToHumanReadable(story: false, full ? EmptyTargets : null);
        if (full)
        {
            Console.Write(humanReadableState);
            return;
        }

        foreach (string line in humanReadableState.Split('\n'))
        {
            string normalizedLine = line.TrimEnd('\r');
            if (normalizedLine.StartsWith("Column ", StringComparison.Ordinal))
            {
                Console.WriteLine(normalizedLine);
            }
        }
    }
}
