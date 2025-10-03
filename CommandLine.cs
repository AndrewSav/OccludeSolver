using System.Runtime.InteropServices;
using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace OccludeSolver;

internal class CommandLine
{
    internal class Parameters
    {
        internal bool Solve;
        internal required string Path;
        internal TimeSpan? Timeout;
        internal int[]? Targets;
    }

    internal static Parameters? Parse(string[] args)
    {
        var pathOptionSolve = new Option<string>("--path", "-f")
        {
            Description = "File path either to occlude save file, or to custom human readable game state format file. If not specified input.txt in current directory is tried, if it's the solve command, and then standard steam save file location is tried. Use help command to see an example of input.txt",
        };
        var timeoutOption = new Option<TimeSpan>("--timeout", "-t")
        {
            // ReSharper disable once StringLiteralTypo
            Description = "Solver timeout in the following format: [d.]hh:mm:ss[.fffffff]. It is likely (but not certain) that if a solution is not found in the first few seconds there is no valid solution",
            DefaultValueFactory = _ => new TimeSpan(0, 0, 5)
        };
        var targetsOption = new Option<string>("--targets", "-r")
        {
            Description = "Overrides final card targets from the save file or input file. Comma separated if more than one final card. Specify this switch without the argument to prevent using targets for the input/save file. Use help command to see an example of cards format",
            Arity = ArgumentArity.ZeroOrOne
        };

        var rootCommand = new RootCommand("Occlude Solver");

        Command solveCommand = new("solve", "searches for a solution from the game state specified in the --path parameter, and prints it out if found")
        {
            pathOptionSolve,
            timeoutOption,
            targetsOption,
        };
        solveCommand.Aliases.Add("s");

        Command hintCommand = new("hint", "monitors changes in the game state specified in the --path parameter and prints out the next move towards a solution if found")
        {
            pathOptionSolve,
            timeoutOption,
            targetsOption,
        };
        hintCommand.Aliases.Add("hi");

        Command helpCommand = new("help");
        helpCommand.Aliases.Add("h");

        rootCommand.Subcommands.Add(solveCommand);
        rootCommand.Subcommands.Add(hintCommand);
        rootCommand.Subcommands.Add(helpCommand);

        ParseResult parseResult = rootCommand.Parse(args);
        
        if (parseResult.Errors.Count > 0 || parseResult.CommandResult.Command == rootCommand || parseResult.Action is HelpAction)
        {
            if (parseResult.Action is ParseErrorAction pea)
            {
                pea.ShowTypoCorrections = false;
            }
            parseResult.Invoke();
            return null;
        }

        if (parseResult.CommandResult.Command == helpCommand)
        {
            PrintHelp();
            return null;
        }

        bool isSolve = parseResult.CommandResult.Command == solveCommand;

        Parameters result = new()
        {
            Path = GetPath(parseResult.GetValue(pathOptionSolve),isSolve),
            Solve = isSolve,
            Targets = GetTargets(parseResult.GetResult(targetsOption)),
            Timeout = parseResult.GetValue(timeoutOption),
        };
        
        return result;
    }

    private static void PrintHelp()
    {
        string help1 = """
                      This program finds a solution for the game of Occlude solitaire. It can use the game save file as the input, or you can specify
                      your own input. The program can run in two modes: the solve mode, which reads the input (the game save, or your own input),
                      and prints out steps required for solution, and the hint mode, where it constantly monitors the game save file and re-calculates
                      the solution if the game state changes and print out the next move to the solution, if found. As the game updates save after
                      every move, this mode works reasonably well for the "next viable step". Here is an example of a custom input file:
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
                         -----------------------------------------------
                         
                        """;

        string help2 = """
                       Targets (that is final cards) are optional, and less than 4 can be specified. If any or all are missing, a solution with any final
                       card(s) will be found. For the save file, the targets are read from the save file. Use the --targets switch to override this 
                       behaviour. The story mode is indicated by a comma in the Purgatory line, that normally separate the two purgatory cards. Include
                       it in the line even if there are currently zero or one card in the Purgatory, to indicate story mode.
                       """;
        
        Console.WriteLine(help1.ReplaceLineEndings(" "));
        Console.WriteLine(example);
        Console.WriteLine(help2.ReplaceLineEndings(" "));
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

        // ReSharper disable once StringLiteralTypo
        return Path.Join(GetLocalLowPath(), @"Tributary Games\Occlude\Saves\SAVEFILE.save");
    }

    private static readonly Guid LocalAppDataLowId = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");


#pragma warning disable SYSLIB1054
    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr pPath);

    public static string GetLocalLowPath()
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



