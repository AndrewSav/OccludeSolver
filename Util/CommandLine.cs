using OccludeSolver.Engine;
using OccludeSolver.Format;
using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OccludeSolver.Util;

internal static class CommandLine
{
    private const string DefaultApprovedSeedsFile = "approved-seeds.txt";
    // FOLDERID_LocalAppDataLow: Windows' fixed ID for the %USERPROFILE%\AppData\LocalLow
    // folder, defined by Microsoft in KnownFolders.h. .NET has no Environment.SpecialFolder
    // for LocalLow, so GetLocalLowPath passes this ID toSHGetKnownFolderPath.
    // The game keeps its saves there.
    private static readonly Guid LocalAppDataLowId = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");

    internal enum RunModeEnum
    {
        Solve,
        Hint,
        CheckSequence,
        CheckSeeds,
        SeedPrint,
        SeedExtract,
        SeedBoards,
    }

    internal class Parameters
    {
        internal RunModeEnum RunMode;
        internal bool Verbose;
        internal required string Path;
        internal TimeSpan? Timeout;
        internal long? MaxNeighbors;
        // Benchmark mode for check sequence|seeds: false = feasibility (Deal.Check,
        // the 2s/qs/any gating); true = solve-path (Deal.Solve,
        // one full solve per seed).
        internal bool SolvePathMode;
        // Optimisations to disable, to check whether turning one off changes any result
        // (keys from State.OptimisationKeys); empty = all on = current behaviour.
        internal string[] DisabledOptimisations = [];
        internal int[]? Targets;
        internal DynamicRitual? DynamicRitual;
        // --ritual with no name: keep the dynamic ritual the input supplies, even with --targets.
        internal bool KeepDynamicRitual;
        internal int? NextSuit;
        internal int Count;
        internal required string OutputPath;
        internal int? Seed;
        internal int Threads;
        internal bool FullSeed;
        internal List<string> DefaultsUsed = [];

        internal bool Solve => RunMode == RunModeEnum.Solve;
    }

    // exitCode is the process exit code Main should use: 0 for a usable result OR a clean
    // help/usage display; 1 for parse/validation errors. Pessimistic default (1) — every
    // error `return null` keeps it; only the help/usage and final-success paths clear it.
    internal static Parameters? Parse(string[] args, out int exitCode)
    {
        exitCode = 1;
        var solvePathOption = new Option<string>("--path", "-f")
        {
            Description = "Save file or custom text state to solve. If omitted, solve tries input.txt in the current directory, then the standard Steam save file. Run OccludeSolver help for the custom text format.",
        };
        var hintPathOption = new Option<string>("--path", "-f")
        {
            Description = "Save file or custom text state to watch. If omitted, hint uses the standard Steam save file. Run OccludeSolver help for the custom text format.",
        };
        var solveTimeoutOption = new Option<TimeSpan>("--timeout", "-t")
        {
            // ReSharper disable once StringLiteralTypo
            Description = "Timeout for the attempt to find a complete solution path, in [d.]hh:mm:ss[.fffffff] format.",
            DefaultValueFactory = _ => new TimeSpan(0, 0, 5)
        };
        var hintTimeoutOption = new Option<TimeSpan>("--timeout", "-t")
        {
            // ReSharper disable once StringLiteralTypo
            Description = "Timeout for each attempt to find a complete solution path after the watched state changes, in [d.]hh:mm:ss[.fffffff] format.",
            DefaultValueFactory = _ => new TimeSpan(0, 0, 5)
        };
        var checkTimeoutOption = new Option<TimeSpan>("--timeout", "-t")
        {
            // ReSharper disable once StringLiteralTypo
            Description = "Timeout for each target-solvability attempt for a seed, in [d.]hh:mm:ss[.fffffff] format.",
            DefaultValueFactory = _ => new TimeSpan(0, 0, 5)
        };
        var maxNeighborsOption = new Option<long?>("--max-neighbors", "-N")
        {
            Description = "Deterministic per-attempt neighbour budget for benchmarking. When set, the "
                + "search stops at the first loop boundary at or after cumulative neighbours "
                + "generated reaches this value (result 'Budgeted'; the final count is >= the "
                + "budget, overshooting by at most one node's fan-out - small and deterministic) "
                + "and the wall-clock --timeout is disabled, so the CSV counters are "
                + "machine-independent and diffable. Omit for normal (timeout-bounded) classification.",
        };
        var modeOption = new Option<string>("--mode")
        {
            Description = "Benchmark mode: 'check' (default) = target-solvability feasibility "
                + "(2s/qs/any gating); 'solve' = one full solve per seed, "
                + "recording path length (goalG) + SolveStats. Both honour --max-neighbors.",
            DefaultValueFactory = _ => "check",
        };
        var disableOptOption = new Option<string>("--disable-opt")
        {
            Description = "Comma-separated search optimisations to DISABLE, to check whether "
                + "turning one off changes any result (run with one off, then compare the CSV "
                + "with an all-on run of the same seeds). Keys: "
                + string.Join(", ", State.OptimisationKeys)
                + ". Omitted = all on (current behaviour). Unknown keys are rejected.",
        };
        var targetsOption = new Option<string>("--targets", "-x")
        {
            Description = "Require Finals such as qc,jd,6h,9s, or omit the value to accept any Finals. Replaces whatever the ritual wants, including the rules of magician-west, coffin-west and stub-east, unless --ritual is also given.",
            Arity = ArgumentArity.ZeroOrOne
        };
        var ritualOption = new Option<string>("--ritual", "-r")
        {
            Description = "Override the ritual from the input. Choose magician-west, coffin-west, stub-east or fixed. Omit the value to keep the input's ritual; with --targets, the ritual's rules then still apply and the Finals are added to them.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var nextSuitOption = new Option<string>("--next-suit")
        {
            Description = "Magician West: the suit whose turn it is, as clubs, diamonds, hearts or spades. Defaults to the input's, or clubs.",
        };
        var seedBoardsTargetsOption = new Option<string>("--targets", "-x")
        {
            Description = "Targets to write to each generated board file. Use comma-separated cards such as qc,jd,6h,9s.",
        };
        var hintVerboseOption = new Option<bool>("--verbose", "-v")
        {
            Description = "Prints solver timing and target card changes",
        };
        var sequenceCountOption = new Option<int?>("--count", "-n")
        {
            Description = "Number of generated seeds to check. Defaults to 1.",
        };
        var seedListCountOption = new Option<int?>("--count", "-n")
        {
            Description = "Number of seeds to read from --path. If omitted, all seeds are read.",
        };
        var outputOption = new Option<string>("--output", "-o")
        {
            Description = "CSV report path. Existing file is overwritten. Columns: seed, targets, result, "
                + "statesDequeued, statesExpanded, neighborsGenerated, discoveredStates, closedSetSize, "
                + "maxOpenSetSize, maxGReached, goalG, staleReExpansions, enqueueCount, duration.",
            DefaultValueFactory = _ => "checks.csv",
        };
        var threadsOption = new Option<int>("--threads", "-x")
        {
            Description = "Maximum parallel seed checks. Defaults to half the logical processors, minimum 1.",
            DefaultValueFactory = _ => GetDefaultThreadCount(),
        };
        var startOption = new Option<int?>("--start")
        {
            Description = "First seed in a consecutive sequence. With --count N, checks start through start+N-1.",
        };
        var randomOption = new Option<bool>("--random")
        {
            Description = "Generate random deal seeds. This is the default when --start is omitted.",
        };
        var inputSeedOption = new Option<int?>("--seed")
        {
            Description = "Optional Occlude deal seed to solve instead of reading --path.",
        };
        var checkPathOption = new Option<string>("--path", "-f")
        {
            Description = "File path to an Occlude deal seed list. Supports seed extract CSV files and one-seed-per-line files.",
            DefaultValueFactory = _ => DefaultApprovedSeedsFile,
        };
        var seedPrintArgument = new Argument<int>("seed")
        {
            Description = "Occlude deal seed to print.",
        };
        var fullSeedOption = new Option<bool>("--full")
        {
            Description = "Also print Purgatory, Foundation, and Targets lines so the output can be edited as solver input.",
        };
        var seedExtractPathOption = new Option<string?>("--path", "-f")
        {
            Description = "Path to Occlude_Data/resources.assets. Defaults to the discovered Steam install.",
        };
        var seedExtractOutputOption = new Option<string>("--output", "-o")
        {
            Description = "CSV output path. Existing file is overwritten. Columns: seed, type. Type is normal, easy, or tutorial.",
            DefaultValueFactory = _ => "approved-seeds.txt",
        };
        var seedBoardsPathOption = new Option<string>("--path", "-f")
        {
            Description = "Input file containing seed extract CSV rows or one seed per line.",
            DefaultValueFactory = _ => "approved-seeds.txt",
        };
        var seedBoardsOutputOption = new Option<string>("--output", "-o")
        {
            Description = "Directory where seed board files are written.",
            DefaultValueFactory = _ => "seeds",
        };

        var rootCommand = new RootCommand("Solves Occlude states, watches saves for hints, classifies deal seeds, and generates seed board files.");

        Command solveCommand = new("solve", "solves a save/custom state or generated deal seed and prints the move list if found")
        {
            solvePathOption,
            solveTimeoutOption,
            targetsOption,
            ritualOption,
            nextSuitOption,
            inputSeedOption,
        };
        solveCommand.Aliases.Add("s");

        Command hintCommand = new("hint", "watches a save/custom state file and prints the next move whenever the state changes")
        {
            hintPathOption,
            hintTimeoutOption,
            targetsOption,
            ritualOption,
            nextSuitOption,
            hintVerboseOption,
        };
        hintCommand.Aliases.Add("hi");

        Command checkCommand = new("check", "classifies Occlude deal seeds by target solvability, prints summary stats, and writes a CSV report");
        Command checkSequenceCommand = new("sequence", "checks generated deal seeds; use --start for consecutive seeds or --random for random seeds")
        {
            sequenceCountOption,
            outputOption,
            threadsOption,
            checkTimeoutOption,
            maxNeighborsOption,
            modeOption,
            disableOptOption,
            startOption,
            randomOption,
        };
        Command checkSeedsCommand = new("seeds", "checks deal seeds read from a seed-list file")
        {
            seedListCountOption,
            outputOption,
            threadsOption,
            modeOption,
            disableOptOption,
            checkTimeoutOption,
            maxNeighborsOption,
            checkPathOption,
        };
        checkCommand.Subcommands.Add(checkSequenceCommand);
        checkCommand.Subcommands.Add(checkSeedsCommand);
        checkCommand.Aliases.Add("c");

        Command seedCommand = new("seed", "prints, extracts, and expands Occlude deal seeds");
        Command seedPrintCommand = new("print", "prints the initial board for an Occlude deal seed")
        {
            seedPrintArgument,
            fullSeedOption,
        };
        Command seedExtractCommand = new("extract", "extracts approved normal, easy, and tutorial seeds from resources.assets")
        {
            seedExtractPathOption,
            seedExtractOutputOption,
        };
        Command seedBoardsCommand = new("boards", "writes one full board input file per seed")
        {
            seedBoardsPathOption,
            seedBoardsOutputOption,
            seedBoardsTargetsOption,
        };
        seedCommand.Subcommands.Add(seedPrintCommand);
        seedCommand.Subcommands.Add(seedExtractCommand);
        seedCommand.Subcommands.Add(seedBoardsCommand);

        Command helpCommand = new("help", "shows custom input format and card/target syntax");
        helpCommand.Aliases.Add("h");

        rootCommand.Subcommands.Add(solveCommand);
        rootCommand.Subcommands.Add(hintCommand);
        rootCommand.Subcommands.Add(checkCommand);
        rootCommand.Subcommands.Add(seedCommand);
        rootCommand.Subcommands.Add(helpCommand);

        ParseResult parseResult = rootCommand.Parse(args);
        
        if (parseResult.Errors.Count > 0 || parseResult.CommandResult.Command == rootCommand || parseResult.Action is HelpAction)
        {
            if (parseResult.Action is ParseErrorAction pea)
            {
                pea.ShowTypoCorrections = false;
            }
            // No parse errors ⇒ this is a clean help/usage display (HelpAction, or the
            // bare root command) — that is success, exit 0. Real parse errors keep 1.
            if (parseResult.Errors.Count == 0) { exitCode = 0; }
            parseResult.Invoke();
            return null;
        }

        if (parseResult.CommandResult.Command == helpCommand)
        {
            exitCode = 0;
            PrintHelp();
            return null;
        }
        if (parseResult.CommandResult.Command == checkCommand)
        {
            exitCode = 0;
            rootCommand.Parse(["check", "--help"]).Invoke();
            return null;
        }

        RunModeEnum runMode = parseResult.CommandResult.Command switch
        {
            var command when command == solveCommand => RunModeEnum.Solve,
            var command when command == hintCommand => RunModeEnum.Hint,
            var command when command == checkSequenceCommand => RunModeEnum.CheckSequence,
            var command when command == checkSeedsCommand => RunModeEnum.CheckSeeds,
            var command when command == seedPrintCommand => RunModeEnum.SeedPrint,
            var command when command == seedExtractCommand => RunModeEnum.SeedExtract,
            var command when command == seedBoardsCommand => RunModeEnum.SeedBoards,
            _ => throw new ApplicationException("Unknown command"),
        };
        Option<int?>? checkCountOption = runMode switch
        {
            RunModeEnum.CheckSequence => sequenceCountOption,
            RunModeEnum.CheckSeeds => seedListCountOption,
            _ => null,
        };
        bool checkCountSpecified = checkCountOption != null && parseResult.GetResult(checkCountOption) != null;
        int? requestedCheckCount = checkCountOption == null ? null : parseResult.GetValue(checkCountOption);
        if (checkCountSpecified && requestedCheckCount <= 0)
        {
            Console.WriteLine("Option '--count' must be greater than zero.");
            return null;
        }
        if (runMode == RunModeEnum.CheckSequence &&
            parseResult.GetResult(startOption) != null &&
            parseResult.GetValue(randomOption))
        {
            Console.WriteLine("Options '--start' and '--random' cannot be used together for check sequence.");
            return null;
        }

        int threads = runMode is RunModeEnum.CheckSequence or RunModeEnum.CheckSeeds
            ? parseResult.GetValue(threadsOption)
            : 0;
        if (runMode is RunModeEnum.CheckSequence or RunModeEnum.CheckSeeds &&
            parseResult.GetResult(threadsOption) != null &&
            threads <= 0)
        {
            Console.WriteLine("Option '--threads' must be greater than zero.");
            return null;
        }

        if (runMode == RunModeEnum.Solve &&
            parseResult.GetResult(solvePathOption) != null &&
            parseResult.GetResult(inputSeedOption) != null)
        {
            Console.WriteLine("Options '--path' and '--seed' cannot be used together for solve.");
            return null;
        }

        string path = runMode switch
        {
            RunModeEnum.CheckSequence => "",
            RunModeEnum.CheckSeeds => parseResult.GetValue(checkPathOption)!,
            RunModeEnum.SeedPrint => "",
            RunModeEnum.SeedExtract => GetSeedExtractPath(parseResult.GetValue(seedExtractPathOption)),
            RunModeEnum.SeedBoards => parseResult.GetValue(seedBoardsPathOption)!,
            RunModeEnum.Solve => parseResult.GetResult(inputSeedOption) != null ? "" :
                GetPath(parseResult.GetValue(solvePathOption), isSolve: true),
            RunModeEnum.Hint => GetPath(parseResult.GetValue(hintPathOption), isSolve: false),
            _ => throw new ArgumentOutOfRangeException(nameof(runMode), runMode, null),
        };
        long? maxNeighbors = runMode is RunModeEnum.CheckSequence or RunModeEnum.CheckSeeds
            ? parseResult.GetValue(maxNeighborsOption)
            : null;
        if (maxNeighbors is <= 0)
        {
            Console.WriteLine("Option '--max-neighbors' must be greater than zero.");
            return null;
        }
        string benchMode = runMode is RunModeEnum.CheckSequence or RunModeEnum.CheckSeeds
            ? parseResult.GetValue(modeOption)!
            : "check";
        if (benchMode is not ("check" or "solve"))
        {
            Console.WriteLine("Option '--mode' must be 'check' or 'solve'.");
            return null;
        }
        string[] disabledOptimisations = [];
        if (runMode is RunModeEnum.CheckSequence or RunModeEnum.CheckSeeds)
        {
            string raw = parseResult.GetValue(disableOptOption) ?? "";
            disabledOptimisations = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string[] unknown = [.. disabledOptimisations.Where(k => !State.OptimisationKeys.Contains(k))];
            if (unknown.Length > 0)
            {
                Console.WriteLine($"Option '--disable-opt': unknown optimisation(s) '{string.Join(", ", unknown)}'. "
                    + $"Valid keys: {string.Join(", ", State.OptimisationKeys)}.");
                return null;
            }
        }
        TimeSpan? timeout = runMode switch
        {
            RunModeEnum.Solve => parseResult.GetValue(solveTimeoutOption),
            RunModeEnum.Hint => parseResult.GetValue(hintTimeoutOption),
            RunModeEnum.CheckSequence or RunModeEnum.CheckSeeds => parseResult.GetValue(checkTimeoutOption),
            _ => null,
        };
        // A neighbour budget makes the run deterministic; the wall-clock timeout would
        // reintroduce machine-dependent TimedOut rows, so it is disabled when budgeting.
        if (maxNeighbors.HasValue)
        {
            timeout = null;
        }
        string outputPath = runMode switch
        {
            RunModeEnum.CheckSequence or RunModeEnum.CheckSeeds => parseResult.GetValue(outputOption)!,
            RunModeEnum.SeedExtract => parseResult.GetValue(seedExtractOutputOption)!,
            RunModeEnum.SeedBoards => parseResult.GetValue(seedBoardsOutputOption)!,
            _ => "",
        };
        int count = runMode switch
        {
            RunModeEnum.CheckSequence => requestedCheckCount ?? 1,
            RunModeEnum.CheckSeeds => requestedCheckCount ?? 0,
            _ => 0,
        };
        List<string> defaultsUsed = GetDefaultsUsed(args, runMode, path, timeout, outputPath, count, threads);

        string? ritualName = parseResult.GetValue(ritualOption);
        string? nextSuitName = parseResult.GetValue(nextSuitOption);
        Parameters result = new()
        {
            DynamicRitual = ritualName == null ? null : DynamicRitualHistory.ParseRitual(ritualName),
            KeepDynamicRitual = ritualName == null && parseResult.GetResult(ritualOption) != null,
            NextSuit = nextSuitName == null ? null : DynamicRitualHistory.ParseSuit(nextSuitName),
            Path = path,
            RunMode = runMode,
            Verbose = runMode switch
            {
                RunModeEnum.Hint => parseResult.GetValue(hintVerboseOption),
                _ => false,
            },
            Targets = GetTargets(runMode == RunModeEnum.SeedBoards
                ? parseResult.GetResult(seedBoardsTargetsOption)
                : parseResult.GetResult(targetsOption)),
            Timeout = timeout,
            MaxNeighbors = maxNeighbors,
            SolvePathMode = benchMode == "solve",
            DisabledOptimisations = disabledOptimisations,
            Count = count,
            OutputPath = outputPath,
            Seed = runMode switch
            {
                RunModeEnum.Solve => parseResult.GetValue(inputSeedOption),
                RunModeEnum.CheckSequence => parseResult.GetValue(startOption),
                RunModeEnum.SeedPrint => parseResult.GetValue(seedPrintArgument),
                _ => null,
            },
            Threads = threads,
            FullSeed = runMode == RunModeEnum.SeedPrint && parseResult.GetValue(fullSeedOption),
            DefaultsUsed = defaultsUsed,
        };

        exitCode = 0;
        return result;
    }

    private static void PrintHelp()
    {
        string help1 = """
                      Custom text states can be used with solve --path and hint --path. The same format is produced by seed print --full and
                      seed boards. Cards are written as rank plus suit, for example ac, 2s, 10h, qc. Suits are c, d, h and s.
                      Here is an example custom state:
                      """;
        string example = """
                         -----------------------------------------------
                         Column 1: 7d, 9s
                         Column 2: 9h, 6c, 7c
                         Column 3: 2h, qd, 8c, jh
                         Column 4: 10h, 6d, 8h, 5s, 3d
                         Column 5: 2d, 6h, qh, qs, 4c, 5c
                         Column 6: 6s, 10s, 5d, 4h, 10c, 9d, 4s
                         Column 7: 2s, js, 3c, 7s, 3s, 3h, qc, 9c
                         Column 8: 8d, jd, 8s, 5h, 2c, 7h, jc, 4d, 10d
                         Purgatory:
                         Foundation Clubs; High: kc, Low: ac, Final:
                         Foundation Diamonds; High: kd, Low: ad, Final:
                         Foundation Hearts; High: kh, Low: ah, Final:
                         Foundation Spades; High: ks, Low: as, Final:
                         Targets: qc, jd, 6h, 9s
                         Ritual: stub-east
                         Next suit: diamonds
                         Purgatory used: yes
                         -----------------------------------------------

                         """;

        string help2 = """
                       Targets are final cards. The Targets line may be omitted; an empty Targets line means no fixed targets. If fewer than four
                       targets are specified, missing suits are unrestricted. Target cards cannot be aces or kings, and each suit can appear only once.
                       """;
        string help3 = """
                       Non-story mode has one Purgatory slot. Story mode has two equivalent Purgatory slots and is indicated by a comma in the
                       Purgatory line. Include the comma even when the story-mode Purgatory currently has zero or one card.
                       """;
        string help4 = """
                       Without a Ritual line the targets are fixed. Three rituals instead decide their targets during play: magician-west,
                       coffin-west and stub-east. The magician-west ritual needs to know whose turn it is: the suit whose coin moves forward while
                       you hold any card. It is given on the Next suit line as clubs, diamonds, hearts or spades, which other rituals ignore. The
                       stub-east ritual fails the search if
                       Purgatory has been used this round, even by a move that was undone. This is indicated on the Purgatory used line, which
                       other rituals ignore.
                       """;
        string help5 = """
                       The --targets (-x) option replaces whatever the ritual wants, including these rules, and with no cards accepts any Finals.
                       Add --ritual (-r) to keep the ritual and add the Finals to its rules.
                       """;

        Console.WriteLine(help1.ReplaceLineEndings(" "));
        Console.WriteLine(example);
        foreach (string paragraph in new[] { help2, help3, help4 })
        {
            Console.WriteLine(paragraph.ReplaceLineEndings(" "));
            Console.WriteLine();
        }
        Console.WriteLine(help5.ReplaceLineEndings(" "));
    }

    private static int[]? GetTargets(OptionResult? targetsResult)
    {
        if (targetsResult == null) return null;
        string? s = targetsResult.GetValue((Option<string>)targetsResult.Option);
        int[] targets = [-1, -1, -1, -1];
        if (s == null) return targets;
        string[] cards = [.. s.Split(',').Select(x => x.Trim())];
        foreach (string cardName in cards)
        {
            int card = Formatting.CardStringToNum(cardName);
            int suit = card / 13;
            int rank = card % 13;
            if (targets[suit] != -1)
            {
                throw new ApplicationException("Duplicate suits in targets, when parsing command line");
            }
            if (rank == 0 || rank == 12)
            {
                throw new ApplicationException("Target cannot be Ace or King, when parsing command line");
            }

            targets[suit] = rank;
        }
        return targets;
    }

    private static string GetPath(string? pathOption, bool isSolve)
    {
        if (pathOption != null) return pathOption;

        FileInfo ff = new("input.txt");
        if (File.Exists(ff.FullName) && isSolve)
        {
            return ff.FullName;
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new ApplicationException("The game's save file can only be found automatically on Windows. Specify --path explicitly.");
        }

        // ReSharper disable once StringLiteralTypo
        return Path.Join(GetLocalLowPath(), @"Tributary Games\Occlude\Saves\SAVEFILE.save");
    }

    private static string GetSeedExtractPath(string? pathOption)
    {
        return pathOption ?? SteamGameLocator.GetOccludeResourcesAssetsPath();
    }

    private static List<string> GetDefaultsUsed(string[] args, RunModeEnum runMode, string path, TimeSpan? timeout, string outputPath, int count, int threads)
    {
        List<string> result = [];
        if (UsesPathDefault(args, runMode) && !string.IsNullOrEmpty(path))
        {
            result.Add($"--path: {path}");
        }

        if (UsesTimeoutDefault(args, runMode) && timeout.HasValue)
        {
            result.Add($"--timeout: {timeout.Value}");
        }

        if (UsesOutputDefault(args, runMode) && !string.IsNullOrEmpty(outputPath))
        {
            result.Add($"--output: {outputPath}");
        }

        if (UsesCountDefault(args, runMode))
        {
            result.Add($"--count: {count}");
        }

        if (UsesThreadsDefault(args, runMode))
        {
            result.Add($"--threads: {threads}");
        }

        return result;
    }

    private static bool UsesPathDefault(string[] args, RunModeEnum runMode)
    {
        return runMode switch
        {
            RunModeEnum.Solve => !HasOption(args, "--path", "-f") && !HasOption(args, "--seed"),
            RunModeEnum.Hint => !HasOption(args, "--path", "-f"),
            RunModeEnum.CheckSeeds => !HasOption(args, "--path", "-f"),
            RunModeEnum.SeedExtract or RunModeEnum.SeedBoards => !HasOption(args, "--path", "-f"),
            _ => false,
        };
    }

    private static bool UsesTimeoutDefault(string[] args, RunModeEnum runMode)
    {
        return runMode is RunModeEnum.Solve or RunModeEnum.Hint or RunModeEnum.CheckSequence or RunModeEnum.CheckSeeds &&
               !HasOption(args, "--timeout", "-t");
    }

    private static bool UsesOutputDefault(string[] args, RunModeEnum runMode)
    {
        return runMode is RunModeEnum.CheckSequence or RunModeEnum.CheckSeeds or RunModeEnum.SeedExtract or RunModeEnum.SeedBoards &&
               !HasOption(args, "--output", "-o");
    }

    private static bool UsesCountDefault(string[] args, RunModeEnum runMode)
    {
        return runMode == RunModeEnum.CheckSequence && !HasOption(args, "--count", "-n");
    }

    private static bool UsesThreadsDefault(string[] args, RunModeEnum runMode)
    {
        return runMode is RunModeEnum.CheckSequence or RunModeEnum.CheckSeeds &&
               !HasOption(args, "--threads", "-x");
    }

    private static bool HasOption(string[] args, params string[] names)
    {
        foreach (string arg in args)
        {
            foreach (string name in names)
            {
                if (arg == name || arg.StartsWith(name + "=", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static int GetDefaultThreadCount()
    {
        return Math.Max(Environment.ProcessorCount / 2, 1);
    }


#pragma warning disable SYSLIB1054
    [DllImport("shell32.dll")]
    [SupportedOSPlatform("windows")]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr pPath);

    [SupportedOSPlatform("windows")]
    private static string GetLocalLowPath()
    {
        int hr = SHGetKnownFolderPath(LocalAppDataLowId, 0, IntPtr.Zero, out nint pPath);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        try
        {
            return Marshal.PtrToStringUni(pPath)!;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pPath);
        }
    }
}

