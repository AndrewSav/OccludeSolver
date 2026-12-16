using OccludeSolver.Engine;
using System.Text.RegularExpressions;

namespace OccludeSolver.Format;

internal static partial class HumanReadable
{
    // This is parsing of our "human-readable" format into game state object
    // See an example of the format at the top of SaveReader.cs
    internal static (byte[] state, bool story, int[]? targets, DynamicRitualHistory history) ParseState(string state)
    {
        byte[] result = new byte[52];
        bool story = false;

        string cardRegex = "(?:a|2|3|4|5|6|7|8|9|10|j|q|k)(?:h|d|s|c)";
        Regex tableauRegex = new($@"^Column (?<column>\d): *(?:(?<c1>{cardRegex})(?:, *(?<c2>{cardRegex}))*)? *$");
        Regex foundationRegex = new($@"^Foundation \w+; High: (?<high>{cardRegex}), Low: (?<low>{cardRegex}), Final: *(?<final>{cardRegex})? *$");
        Regex purgatoryRegex = new($"^Purgatory: *(?<c1>{cardRegex})?(?<second>, *(?<c2>{cardRegex})?)? *$");
        Regex targetsRegex = new($"^Targets: *(?:(?<c1>{cardRegex})(?:, *(?<c2>{cardRegex})){{0,3}})? *$");


        string[] lines = SplitLinesRegex().Split(state);
        int[]? targets = null;
        DynamicRitualHistory history = default;
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.StartsWith("Ritual:", StringComparison.OrdinalIgnoreCase))
            {
                history = history with { Ritual = DynamicRitualHistory.ParseRitual(line["Ritual:".Length..]) };
                continue;
            }
            if (line.StartsWith("Next suit:", StringComparison.OrdinalIgnoreCase))
            {
                history = history with { NextSuit = DynamicRitualHistory.ParseSuit(line["Next suit:".Length..]) };
                continue;
            }
            if (line.StartsWith("Purgatory used:", StringComparison.OrdinalIgnoreCase))
            {
                bool used = line["Purgatory used:".Length..].Trim().ToLowerInvariant() switch
                {
                    "yes" or "true" => true,
                    "no" or "false" => false,
                    _ => throw new ArgumentException("Purgatory used must be yes or no."),
                };
                history = history with { PurgatoryUsed = used };
                continue;
            }

            Match tableauMatch = tableauRegex.Match(line);
            Match foundationMatch = foundationRegex.Match(line);
            Match purgatoryMatch = purgatoryRegex.Match(line);
            Match targetsMatch = targetsRegex.Match(line);
            
            if (!tableauMatch.Success && !foundationMatch.Success && !purgatoryMatch.Success && !targetsMatch.Success)
            {
                throw new ApplicationException($"Line '{line}' could not be parsed");
            }

            if (tableauMatch.Success)
            {
                int column = int.Parse(tableauMatch.Groups["column"].Value) - 1;
                if (tableauMatch.Groups["c1"].Success)
                {
                    int card = Formatting.CardStringToNum(tableauMatch.Groups["c1"].Value);
                    result[card] = (byte)((column << 5) | 1);
                }

                if (tableauMatch.Groups["c2"].Success)
                {
                    int row = 2;
                    foreach (Capture capture in tableauMatch.Groups["c2"].Captures)
                    {
                        int card = Formatting.CardStringToNum(capture.Value);
                        result[card] = (byte)((column << 5) | row);
                        row++;
                    }
                }
            }

            if (foundationMatch.Success)
            {
                int high = Formatting.CardStringToNum(foundationMatch.Groups["high"].Value);
                result[high] = (byte)State.SpecialLocationsEnum.FoundationHigh;
                int low = Formatting.CardStringToNum(foundationMatch.Groups["low"].Value);
                result[low] = (byte)State.SpecialLocationsEnum.FoundationLow;
                if (foundationMatch.Groups["final"].Success)
                {
                    int final = Formatting.CardStringToNum(foundationMatch.Groups["final"].Value);
                    result[final] = (byte)State.SpecialLocationsEnum.FoundationFinal;

                }
            }

            if (purgatoryMatch.Success)
            {
                if (purgatoryMatch.Groups["c1"].Success)
                {
                    int p1 = Formatting.CardStringToNum(purgatoryMatch.Groups["c1"].Value);
                    result[p1] = (byte)State.SpecialLocationsEnum.Purgatory1;
                }

                if (purgatoryMatch.Groups["c2"].Success)
                {
                    int p1 = Formatting.CardStringToNum(purgatoryMatch.Groups["c2"].Value);
                    result[p1] = (byte)State.SpecialLocationsEnum.Purgatory2;
                }

                if (purgatoryMatch.Groups["second"].Success)
                {
                    story = true;
                }
            }

            if (targetsMatch.Success)
            {
                targets = [-1,-1,-1,-1];
                
                if (targetsMatch.Groups["c1"].Success)
                {
                    int card = Formatting.CardStringToNum(targetsMatch.Groups["c1"].Value);
                    int suit = card / 13;
                    int rank = card % 13;
                    targets[suit] = rank;
                    if (rank == 0 || rank == 12)
                    {
                        throw new ApplicationException("Target cannot be Ace or King");
                    }
                }

                if (targetsMatch.Groups["c2"].Success)
                {
                    foreach (Capture capture in targetsMatch.Groups["c2"].Captures)
                    {
                        int card = Formatting.CardStringToNum(capture.Value);
                        int suit = card / 13;
                        int rank = card % 13;
                        if (targets[suit] != -1)
                        {
                            throw new ApplicationException("Duplicate suits in targets");
                        }
                        if (rank == 0 || rank == 12)
                        {
                            throw new ApplicationException("Target cannot be Ace or King");
                        }
                        targets[suit] = rank;
                    }
                }
            }
        }

        return (result, story, targets, history);
    }

    [GeneratedRegex(@"\r\n|\n|\r")]
    private static partial Regex SplitLinesRegex();
}
