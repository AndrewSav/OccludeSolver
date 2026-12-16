using OccludeSolver.Util;

namespace OccludeSolver.Commands;

internal static class SeedExtractCommand
{
    internal static void Run(string path, string outputPath, bool inputReportedAsDefault, bool outputReportedAsDefault)
    {
        List<SeedAssetsExtractor.ApprovedSeed> seeds = SeedAssetsExtractor.ExtractApprovedSeeds(path);
        string fullOutputPath = Path.GetFullPath(outputPath);
        string? outputDirectory = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrEmpty(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        File.WriteAllLines(fullOutputPath, seeds.Select(seed => $"{seed.Seed},{seed.Kind}"));
        int normalCount = seeds.Count(seed => seed.Kind == "normal");
        int easyCount = seeds.Count(seed => seed.Kind == "easy");
        int tutorialCount = seeds.Count(seed => seed.Kind == "tutorial");
        if (!inputReportedAsDefault)
        {
            Console.WriteLine($">Input: {path}");
        }
        if (!outputReportedAsDefault)
        {
            Console.WriteLine($">Output: {fullOutputPath}");
        }
        Console.WriteLine($"normal: {normalCount}");
        Console.WriteLine($"easy: {easyCount}");
        Console.WriteLine($"tutorial: {tutorialCount}");
    }
}
