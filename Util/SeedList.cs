namespace OccludeSolver.Util;

internal static class SeedList
{
    internal static int[] LoadDealSeeds(string path, int countLimit)
    {
        IEnumerable<int> seeds = File.ReadLines(path)
            .Select(TryParseDealSeedLine)
            .Where(seed => seed.HasValue)
            .Select(seed => seed!.Value);
        if (countLimit > 0)
        {
            seeds = seeds.Take(countLimit);
        }

        int[] result = [.. seeds];
        if (result.Length == 0)
        {
            throw new ApplicationException($"No deal seeds found in '{path}'");
        }

        return result;
    }

    private static int? TryParseDealSeedLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
        {
            return null;
        }

        string seedField = line.Split(',', 2)[0].Trim();
        if (int.TryParse(seedField, out int seed))
        {
            return seed;
        }

        throw new ApplicationException($"Could not parse deal seed from line '{line}'");
    }
}
