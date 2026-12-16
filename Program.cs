using OccludeSolver.Commands;
using OccludeSolver.Util;

namespace OccludeSolver;

internal static class Program
{
    static int Main(string[] args)
    {
        try
        {
            CommandLine.Parameters? commandLineParameters = CommandLine.Parse(args, out int exitCode);
            if (commandLineParameters == null) return exitCode;
            foreach (string defaultUsed in commandLineParameters.DefaultsUsed)
            {
                Console.WriteLine($">Default {defaultUsed}");
            }
            if (commandLineParameters.Timeout.HasValue && !WasDefault(commandLineParameters, "--timeout"))
            {
                Console.WriteLine($">Timeout: {commandLineParameters.Timeout.Value}");
            }

            if (commandLineParameters is { RunMode: CommandLine.RunModeEnum.Solve, Seed: not null })
            {
                Console.WriteLine($">Using seed: {commandLineParameters.Seed.Value}");
            }
            else if (commandLineParameters is { RunMode: CommandLine.RunModeEnum.CheckSequence, Seed: not null })
            {
                Console.WriteLine($">Using start: {commandLineParameters.Seed.Value}");
            }

            switch (commandLineParameters.RunMode)
            {
                case CommandLine.RunModeEnum.Solve:
                    SolveCommand.Run(commandLineParameters);
                    break;
                case CommandLine.RunModeEnum.Hint:
                    HintCommand.Run(commandLineParameters);
                    break;
                case CommandLine.RunModeEnum.CheckSequence:
                case CommandLine.RunModeEnum.CheckSeeds:
                    CheckCommand.Run(
                        commandLineParameters.Count,
                        commandLineParameters.OutputPath,
                        commandLineParameters.Seed,
                        commandLineParameters.Timeout,
                        commandLineParameters.MaxNeighbors,
                        commandLineParameters.SolvePathMode,
                        commandLineParameters.DisabledOptimisations,
                        commandLineParameters.Threads,
                        commandLineParameters.Path,
                        WasDefault(commandLineParameters, "--path"),
                        WasDefault(commandLineParameters, "--output"));
                    break;
                case CommandLine.RunModeEnum.SeedPrint:
                    SeedPrintCommand.Run(commandLineParameters.Seed!.Value, commandLineParameters.FullSeed);
                    break;
                case CommandLine.RunModeEnum.SeedExtract:
                    SeedExtractCommand.Run(commandLineParameters.Path, commandLineParameters.OutputPath, WasDefault(commandLineParameters, "--path"), WasDefault(commandLineParameters, "--output"));
                    break;
                case CommandLine.RunModeEnum.SeedBoards:
                    SeedBoardsCommand.Run(commandLineParameters.Path, commandLineParameters.OutputPath, commandLineParameters.Targets, WasDefault(commandLineParameters, "--path"), WasDefault(commandLineParameters, "--output"));
                    break;
                default:
                    throw new ApplicationException("Unknown command mode");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("Error:");
            Console.WriteLine(ex);
            return 1;
        }
    }

    private static bool WasDefault(CommandLine.Parameters commandLineParameters, string optionName)
    {
        return commandLineParameters.DefaultsUsed.Any(value => value.StartsWith(optionName + ":", StringComparison.Ordinal));
    }
}
