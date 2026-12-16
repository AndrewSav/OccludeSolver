using OccludeSolver.Engine;
using OccludeSolver.Util;

namespace OccludeSolver.Commands;

internal static class SeedBoardsCommand
{
    private static readonly int[] EmptyTargets = [-1, -1, -1, -1];

    internal static void Run(string path, string outputPath, int[]? targets, bool inputReportedAsDefault, bool outputReportedAsDefault)
    {
        int[] seeds = [.. SeedList.LoadDealSeeds(path, countLimit: 0).Distinct()];
        string fullOutputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(fullOutputPath);

        int[] outputTargets = targets ?? EmptyTargets;
        foreach (int seed in seeds)
        {
            State state = new(DealGenerator.GenerateGameInitialState(seed));
            string board = state.ToHumanReadable(story: false, outputTargets);
            File.WriteAllText(Path.Join(fullOutputPath, $"{seed}.txt"), board);
        }

        if (!inputReportedAsDefault)
        {
            Console.WriteLine($">Input: {path}");
        }
        if (!outputReportedAsDefault)
        {
            Console.WriteLine($">Output: {fullOutputPath}");
        }
        Console.WriteLine($"Boards: {seeds.Length}");
    }
}
