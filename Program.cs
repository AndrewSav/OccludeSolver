namespace OccludeSolver;

internal class Program
{

    static void Main(string[] args)
    {
        try
        {
            CommandLine.Parameters? result = CommandLine.Parse(args);
            if (result == null) return;
            Console.WriteLine($">Using path: {result.Path}");
            Console.WriteLine($">Timeout: {result.Timeout}");
            if (result.Solve)
            {
                Solve(result.Path, result.Timeout, result.Targets);
            }
            else
            {
                Hint(result.Path, result.Timeout, result.Targets);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("Error:");
            Console.WriteLine(ex);
        }
    }

    private static void Hint(string path, TimeSpan? timeout, int[]? targets)
    {
        string folder = Path.GetDirectoryName(path)!;
        string file = Path.GetFileName(path);
        FileSystemWatcher fsw = new(folder, file);

        List<State>? states = null;
        string previousMessage = "";

        FswOnChanged(null, null);

        fsw.Changed += FswOnChanged;
        fsw.EnableRaisingEvents = true;
        Console.ReadLine();


        void FswOnChanged(object? sender, FileSystemEventArgs? e)
        {
            string? humanReadableState;
            
            try
            {
                humanReadableState = SaveReader.ReadSave(path);
                if (humanReadableState == null)
                {
                    states = null;
                    return;
                }
            }
            catch (IOException) 
            {
                return;
            }

            var parsingResult = HumanReadableFormat.ParseState(humanReadableState);

            State start = new(parsingResult.state);

            if (states == null || !states.Contains(start))
            {
                int[]? targetCards = targets ?? parsingResult.targets;
                List<State> result = Solver.Solve(start, parsingResult.story, targetCards, timeout);
                if (result.Count == 0)
                {
                    Console.WriteLine("Solution not found");
                    return;
                }

                states = result;
            }

            int stateIndex = states.FindIndex(x => x == start);
            if (stateIndex < states.Count - 1)
            {
                var move = states[stateIndex + 1].LastCardMove!;
                Print(Formatting.ShowCardMove(move.MovedCard, move.CardDestination));
            }
        }

        void Print(string message)
        {
            if (message != previousMessage)
            {
                Console.WriteLine(message);
                previousMessage = message;
            }
        }
    }

    private static void Solve(string path, TimeSpan? timeout, int[]? targets)
    {
        string? humanReadableState;
        bool isSave = SaveReader.SniffSaveFile(path);
        if (isSave)
        {
            humanReadableState = SaveReader.ReadSave(path);
            if (humanReadableState == null)
            {
                Console.WriteLine("The save file does not have a deal");
                return;
            }
        }
        else
        {
            humanReadableState = File.ReadAllText(path);
        }

        var parsingResult = HumanReadableFormat.ParseState(humanReadableState);

        Console.WriteLine(">Game state:");
        string separator = new('-', humanReadableState.Split('\n', '\r').Max(x => x.Length));
        Console.WriteLine(separator);
        Console.Write(humanReadableState);
        Console.WriteLine(separator);

        State start = new(parsingResult.state);
        int[]? targetCards = targets ?? parsingResult.targets; 
        List<State> result = Solver.Solve(start, parsingResult.story, targetCards, timeout);

        if (result.Count == 0)
        {
            Console.WriteLine("Solution not found");
            return;
        }

        Console.WriteLine(">Solution:");
        foreach (State s in result.Skip(1))
        {
            State.CardMove move = s.LastCardMove!;
            Console.WriteLine(Formatting.ShowCardMove(move.MovedCard, move.CardDestination));
        }
        Console.WriteLine($">Total: {result.Count-1}");
    }
}