using OccludeSolver.Engine;
using OccludeSolver.Util;

namespace OccludeSolver.Commands;

// check sequence and check seeds: classify or solve a batch of deals.
internal static class CheckCommand
{
    private const string AnySolutionLabel = "Any solution";
    private const string TwosSolutionLabel = "2s solution";
    private const string QueensSolutionLabel = "Qs solution";
    private const string SolvableFinalCategory = "Solvable (final)";
    private const string SolvableAnyCategory = "Solvable (any)";
    private const string UnsolvableAnyCategory = "Unsolvable (any)";
    private const string SolveLabel = "Solve";
    private const string SolvedCategory = "Solved";
    private const string UnsolvedCategory = "Unsolved";

    private static readonly int[] TwosTargets = [1, 1, 1, 1];
    private static readonly int[] QueensTargets = [11, 11, 11, 11];
    private static readonly TimeSpan CheckProgressInterval = TimeSpan.FromSeconds(10);

    internal static void Run(
        int count,
        string outputPath,
        int? seed,
        TimeSpan? timeout,
        long? maxNeighbors,
        bool solveMode,
        string[] disabledOptimisations,
        int threads,
        string seedPath,
        bool inputReportedAsDefault,
        bool outputReportedAsDefault)
    {
        // Run-global search config: apply once here, before the parallel seed loop, and
        // never mutate during it (read-only shared state — parallel-safe, unlike per-call
        // SolveStats). Default leaves all optimisations on; turning one off checks whether
        // it changes any result.
        foreach (string opt in disabledOptimisations)
        {
            State.SetEnabled(opt, false);
        }
        if (disabledOptimisations.Length > 0)
        {
            Console.WriteLine($">Disabled optimisations: {string.Join(", ", disabledOptimisations)}");
        }

        bool generatedMode = string.IsNullOrEmpty(seedPath);
        if (generatedMode && count <= 0)
        {
            throw new ArgumentException("Check count must be greater than zero", nameof(count));
        }

        if (!generatedMode && seed.HasValue)
        {
            throw new ArgumentException("--start cannot be combined with --path", nameof(seed));
        }
        if (threads <= 0)
        {
            throw new ArgumentException("Check thread count must be greater than zero", nameof(threads));
        }

        Random randomSeedSource = new();
        int[] dealSeeds = generatedMode
            ? [.. Enumerable.Range(0, count).Select(i => seed.HasValue ? unchecked(seed.Value + i) : randomSeedSource.Next())]
            : SeedList.LoadDealSeeds(seedPath, count);
        count = dealSeeds.Length;
        string reportPath = Path.GetFullPath(outputPath);
        string? reportDirectory = Path.GetDirectoryName(reportPath);
        if (!string.IsNullOrEmpty(reportDirectory))
        {
            Directory.CreateDirectory(reportDirectory);
        }

        // Category dimension differs by mode; everything downstream (CSV rows, run-count
        // aggregation, failure breakdown) is generic over SeedCheckResult.Runs. Solve mode
        // has no 2s/qs/any gating - just solved vs not (Budgeted/Exhausted fold into
        // Unsolved for the category, exactly as check folds them into Unsolvable; the
        // run-level breakdown still distinguishes them).
        string[] categoryOrder = solveMode
            ? [SolvedCategory, UnsolvedCategory]
            : [SolvableFinalCategory, SolvableAnyCategory, UnsolvableAnyCategory];
        Dictionary<string, int> stats = categoryOrder.ToDictionary(c => c, _ => 0);
        int totalRuns = 0;
        int successfulRuns = 0;
        int exhaustedRuns = 0;
        int budgetedRuns = 0;
        int timedOutRuns = 0;
        TimeSpan successfulRunDurationTotal = TimeSpan.Zero;
        TimeSpan failedRunDurationTotal = TimeSpan.Zero;
        TimeSpan longestSuccessfulRunDuration = TimeSpan.Zero;
        TimeSpan longestExhaustedRunDuration = TimeSpan.Zero;
        TimeSpan longestBudgetedRunDuration = TimeSpan.Zero;
        int? longestSuccessfulRunSeed = null;
        int? longestExhaustedRunSeed = null;
        int? longestBudgetedRunSeed = null;

        int completedSeeds = 0;
        int activeSeeds = 0;
        object aggregationLock = new();
        System.Diagnostics.Stopwatch progressStopwatch = System.Diagnostics.Stopwatch.StartNew();
        using CancellationTokenSource progressCancellation = new();
        // No token for Task.Run itself: cancellation only ends the loop below, and the
        // task must still run so the finally block's Wait() never sees a cancelled task.
        Task progressTask = Task.Run(() =>
        {
            // ReSharper disable once AccessToDisposedClosure - the finally block below waits
            // for this task before the using declaration disposes the token source.
            while (!progressCancellation.Token.WaitHandle.WaitOne(CheckProgressInterval))
            {
                lock (aggregationLock)
                {
                    if (completedSeeds < count)
                    {
                        PrintCheckProgress(completedSeeds, count, activeSeeds, stats, categoryOrder, progressStopwatch.Elapsed);
                    }
                }
            }
        }, CancellationToken.None);

        try
        {
            using StreamWriter reportWriter = new(reportPath, append: false);
            reportWriter.AutoFlush = true;
            reportWriter.WriteLine(
                "seed,targets,result," +
                "statesDequeued,statesExpanded,neighborsGenerated,discoveredStates," +
                "closedSetSize,maxOpenSetSize,maxGReached,goalG,staleReExpansions,enqueueCount," +
                "duration");

            Parallel.ForEach(
                dealSeeds,
                new ParallelOptions { MaxDegreeOfParallelism = threads },
                dealSeed =>
            {
                lock (aggregationLock)
                {
                    activeSeeds++;
                }

                State state = new(DealGenerator.GenerateGameInitialState(dealSeed));
                SeedCheckResult result = solveMode
                    ? SolveSeedState(state, timeout, maxNeighbors)
                    : ClassifySeedState(state, timeout, maxNeighbors);

                lock (aggregationLock)
                {
                    activeSeeds--;
                    stats[result.Category]++;

                    foreach (NamedSolverRunRecord run in result.Runs)
                    {
                        totalRuns++;
                        if (run.Record.Result)
                        {
                            successfulRuns++;
                            successfulRunDurationTotal += run.Record.Duration;
                            if (run.Record.Duration > longestSuccessfulRunDuration)
                            {
                                longestSuccessfulRunDuration = run.Record.Duration;
                                longestSuccessfulRunSeed = dealSeed;
                            }
                        }
                        else if (run.Record.Timeout)
                        {
                            timedOutRuns++;
                            failedRunDurationTotal += run.Record.Duration;
                        }
                        else if (run.Record.Stats.Result == Solver.CheckStatusEnum.Budgeted)
                        {
                            // Deterministic budget cutoff, not a true exhaustion - keep it
                            // out of the Exhausted bucket and the longest-exhausted tracker
                            // so the summary is honest for benchmark runs.
                            budgetedRuns++;
                            failedRunDurationTotal += run.Record.Duration;
                            if (run.Record.Duration > longestBudgetedRunDuration)
                            {
                                longestBudgetedRunDuration = run.Record.Duration;
                                longestBudgetedRunSeed = dealSeed;
                            }
                        }
                        else
                        {
                            exhaustedRuns++;
                            failedRunDurationTotal += run.Record.Duration;
                            if (run.Record.Duration > longestExhaustedRunDuration)
                            {
                                longestExhaustedRunDuration = run.Record.Duration;
                                longestExhaustedRunSeed = dealSeed;
                            }
                        }

                        Solver.SolveStats runStats = run.Record.Stats;
                        // ReSharper disable once AccessToDisposedClosure - Parallel.ForEach
                        // returns before the using declaration disposes the writer.
                        reportWriter.WriteLine(
                            $"{dealSeed},{GetReportTarget(run.Label)},{runStats.Result}," +
                            $"{runStats.StatesDequeued},{runStats.StatesExpanded},{runStats.NeighborsGenerated},{runStats.DiscoveredStates}," +
                            $"{FormatNullable(runStats.ClosedSetSize)},{runStats.MaxOpenSetSize},{runStats.MaxGReached},{FormatNullable(runStats.GoalG)}," +
                            $"{FormatNullable(runStats.StaleReExpansions)},{runStats.EnqueueCount}," +
                            $"{FormatElapsedSecondsPrecise(run.Record.Duration)}");
                    }

                    completedSeeds++;
                }
            });
        }
        finally
        {
            progressCancellation.Cancel();
            progressTask.Wait(CancellationToken.None);
        }

        if (!string.IsNullOrEmpty(seedPath) && !inputReportedAsDefault)
        {
            Console.WriteLine($">Input: {seedPath}");
        }
        if (!outputReportedAsDefault)
        {
            Console.WriteLine($">Output: {reportPath}");
        }
        foreach (string category in categoryOrder)
        {
            Console.WriteLine($"{category}: {stats[category]} ({FormatPercent(stats[category], count)}%)");
        }
        Console.WriteLine($"Total Runs: {totalRuns}");
        int failedRuns = totalRuns - successfulRuns;
        Console.WriteLine($"Successful runs: {successfulRuns} ({FormatPercent(successfulRuns, totalRuns)}%)");
        // Budget mode (--max-neighbors, which auto-nulls --timeout) can never produce
        // TimedOut; timeout mode can never produce Budgeted. They are mutually exclusive
        // for the whole run, so show only the reason that applies.
        string failureBreakdown = maxNeighbors.HasValue
            ? $"{exhaustedRuns} Exhausted ({FormatPercent(exhaustedRuns, totalRuns)}%), " +
              $"{budgetedRuns} Budgeted ({FormatPercent(budgetedRuns, totalRuns)}%)"
            : $"{exhaustedRuns} Exhausted ({FormatPercent(exhaustedRuns, totalRuns)}%), " +
              $"{timedOutRuns} Timed out ({FormatPercent(timedOutRuns, totalRuns)}%)";
        Console.WriteLine(
            $"Failed runs: {failedRuns} ({FormatPercent(failedRuns, totalRuns)}%, {failureBreakdown})");
        Console.WriteLine($"Average success solve time: {FormatAverageSolveDuration(successfulRunDurationTotal, successfulRuns)}");
        Console.WriteLine($"Average fail solve time: {FormatAverageSolveDuration(failedRunDurationTotal, failedRuns)}");
        Console.WriteLine($"Longest success solve time: {FormatSolveDuration(longestSuccessfulRunDuration)}{FormatSeedSuffix(longestSuccessfulRunSeed)}");
        // Exhausted happens in BOTH modes and can be non-trivial in budget mode (e.g. a
        // dead-end search that exhausts at >1.5M neighbours), so always show it. Budgeted
        // is impossible in timeout mode (--max-neighbors auto-nulls --timeout), so its
        // line is shown only when budgeting — mirroring the failed-runs breakdown, which
        // lists Exhausted+Budgeted (budget) / Exhausted+Timed out (timeout).
        Console.WriteLine($"Longest exhausted fail solve time: {FormatSolveDuration(longestExhaustedRunDuration)}{FormatSeedSuffix(longestExhaustedRunSeed)}");
        if (maxNeighbors.HasValue)
        {
            Console.WriteLine($"Longest budgeted solve time: {FormatSolveDuration(longestBudgetedRunDuration)}{FormatSeedSuffix(longestBudgetedRunSeed)}");
        }
        Console.WriteLine($"Elapsed: {FormatClockDuration(progressStopwatch.Elapsed)}");
    }

    private static SeedCheckResult ClassifySeedState(State state, TimeSpan? timeout, long? maxNeighbors)
    {
        List<NamedSolverRunRecord> runs = [];

        SolverRunRecord twosSolution = RunSolverCheck(state, story: false, TwosTargets, timeout, maxNeighbors);
        runs.Add(new(TwosSolutionLabel, twosSolution));
        if (twosSolution.Result)
        {
            SolverRunRecord queensSolution = RunSolverCheck(state, story: false, QueensTargets, timeout, maxNeighbors);
            runs.Add(new(QueensSolutionLabel, queensSolution));
            if (queensSolution.Result)
            {
                return new(SolvableFinalCategory, runs);
            }
        }

        SolverRunRecord anySolution = RunSolverCheck(state, story: false, target: null, timeout, maxNeighbors);
        runs.Add(new(AnySolutionLabel, anySolution));
        // Budgeted folds into Unsolvable (any) exactly like Exhausted and TimedOut: for
        // classification the only question is "did we reach a solution" - running out of
        // budget is the same answer as running out of time. The run-level summary still
        // breaks Budgeted out as its own reason (parallel to Exhausted/Timed out).
        return new(anySolution.Result ? SolvableAnyCategory : UnsolvableAnyCategory, runs);
    }

    private static SolverRunRecord RunSolverCheck(State start, bool story, int[]? target, TimeSpan? timeout, long? maxNeighbors)
    {
        System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        Solver.SolveStats stats = Deal.Fixed(start, story, target).Check(timeout, maxNeighbors);
        Solver.CheckStatusEnum status = stats.Result;
        sw.Stop();
        return new(sw.Elapsed, status == Solver.CheckStatusEnum.Solved, status == Solver.CheckStatusEnum.TimedOut, stats);
    }

    // Solve-path benchmark: one full solve per seed via Deal.Solve, no
    // 2s/qs/any gating. target=null = solve the deal completely (the `solve` command's
    // default semantics). goalG in the row = solution path length; staleReExpansions is
    // populated only with the closed set off, closedSetSize only with it on.
    private static SeedCheckResult SolveSeedState(State state, TimeSpan? timeout, long? maxNeighbors)
    {
        SolverRunRecord run = RunSolverSolve(state, timeout, maxNeighbors);
        return new(run.Result ? SolvedCategory : UnsolvedCategory, [new(SolveLabel, run)]);
    }

    private static SolverRunRecord RunSolverSolve(State start, TimeSpan? timeout, long? maxNeighbors)
    {
        System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        Solver.SolveStats stats = Deal.Fixed(start, story: false, targets: null).Solve(timeout, out _, maxNeighbors);
        Solver.CheckStatusEnum status = stats.Result;
        sw.Stop();
        return new(sw.Elapsed, status == Solver.CheckStatusEnum.Solved, status == Solver.CheckStatusEnum.TimedOut, stats);
    }

    private static void PrintCheckProgress(int completed, int count, int active, Dictionary<string, int> stats, string[] categoryOrder, TimeSpan elapsed)
    {
        string remaining = completed == 0
            ? "unknown"
            : FormatClockDuration(EstimateRemaining(elapsed, completed, count));
        string categories = string.Join(", ",
            categoryOrder.Select(c => $"{c}: {FormatPercent(stats[c], completed)}%"));
        Console.WriteLine(
            $"[{completed}/{count}({FormatPercent(completed, count)}%), active: {active}] {categories}. " +
            $"Elapsed: {FormatClockDuration(elapsed)}, Remaining: {remaining}.");
    }

    private static string GetReportTarget(string label)
    {
        return label switch
        {
            AnySolutionLabel => "any",
            TwosSolutionLabel => "2s",
            QueensSolutionLabel => "qs",
            SolveLabel => "solve",
            _ => throw new ApplicationException($"Unknown solver run label '{label}'"),
        };
    }

    // null => empty cell = "not applicable to this run" (closed-set-dependent / no-goal columns).
    // Distinct from 0, so anything comparing these CSVs must not read empty as 0.
    private static string FormatNullable<T>(T? value) where T : struct, IFormattable
    {
        return value?.ToString(null, System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private static string FormatElapsedSecondsPrecise(TimeSpan elapsed)
    {
        return elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string FormatAverageSolveDuration(TimeSpan durationTotal, int count)
    {
        if (count == 0) return FormatSolveDuration(TimeSpan.Zero);
        return FormatSolveDuration(TimeSpan.FromTicks(durationTotal.Ticks / count));
    }

    private static string FormatSolveDuration(TimeSpan duration)
    {
        return FormatElapsedSecondsPrecise(duration) + "s";
    }

    private static string FormatSeedSuffix(int? seed)
    {
        return seed.HasValue ? $" (seed {seed.Value})" : "";
    }

    private static TimeSpan EstimateRemaining(TimeSpan elapsed, int completed, int count)
    {
        if (completed <= 0 || completed >= count)
        {
            return TimeSpan.Zero;
        }

        double remainingTicks = elapsed.Ticks * (count - completed) / (double)completed;
        return TimeSpan.FromTicks((long)Math.Max(0, remainingTicks));
    }

    private static string FormatClockDuration(TimeSpan duration)
    {
        return duration.TotalDays >= 1
            ? duration.ToString(@"d\.hh\:mm\:ss")
            : duration.ToString(@"hh\:mm\:ss");
    }

    private static string FormatPercent(int value, int total)
    {
        if (total == 0) return "0";
        return Math.Round(value * 100.0 / total, MidpointRounding.AwayFromZero).ToString("0");
    }

    private readonly record struct SolverRunRecord(TimeSpan Duration, bool Result, bool Timeout, Solver.SolveStats Stats);

    private readonly record struct NamedSolverRunRecord(string Label, SolverRunRecord Record);

    private readonly record struct SeedCheckResult(string Category, List<NamedSolverRunRecord> Runs);
}
