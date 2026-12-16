using OccludeSolver.Engine;
using OccludeSolver.Format;
using System.Text;

namespace OccludeSolver.Util;

internal static class DealReader
{
    internal static Deal? ReadDeal(CommandLine.Parameters options, out int? savedSeed)
    {
        savedSeed = null;
        if (options.Seed is { } seed)
        {
            var history = new DynamicRitualHistory(options.DynamicRitual ?? DynamicRitual.None, options.NextSuit ?? 0);
            return new Deal(new State(DealGenerator.GenerateGameInitialState(seed)), false, null, history, options.Targets);
        }

        // null: no override, so the dynamic ritual (or none) comes from the save or the text board.
        DynamicRitual? dynamicRitualOverride = GetDynamicRitualOverride(options);

        // Sniff and parse a single snapshot, even when the game is updating the file.
        byte[] data = ReadSnapshot(options.Path);
        string? text;
        if (IsSave(data))
        {
            text = SaveReader.ReadSave(data, dynamicRitualOverride, out savedSeed);
        }
        else
        {
            using var reader = new StreamReader(new MemoryStream(data));
            text = reader.ReadToEnd();
        }
        if (text == null) return null;
        var input = HumanReadable.ParseState(text);
        var effective = input.history with
        {
            Ritual = dynamicRitualOverride ?? input.history.Ritual,
            NextSuit = options.NextSuit ?? input.history.NextSuit,
        };
        return new Deal(new State(input.state), input.story, input.targets, effective, options.Targets);
    }

    // The dynamic ritual to use in place of the input's, or null to keep the input's own.
    // DynamicRitual.None turns the dynamic rules off, so the targets are fixed.
    private static DynamicRitual? GetDynamicRitualOverride(CommandLine.Parameters options)
    {
        // --ritual <name> picks the dynamic ritual outright.
        if (options.DynamicRitual is { } named) return named;
        // A bare --ritual keeps the input's dynamic ritual, so --targets adds to its rules.
        if (options.KeepDynamicRitual) return null;
        // --targets on its own replaces whatever the ritual wants, the dynamic rules included.
        if (options.Targets != null) return DynamicRitual.None;
        return null;
    }

    // The game must always be able to write its save while hint watches it. A failed
    // write throws inside the game and can skip its end-of-round check, so read with
    // full sharing. The game truncates the file and then rewrites it, so a read can
    // catch it empty or half-written. Retry briefly, then leave it to the next change.
    private static byte[] ReadSnapshot(string path)
    {
        const int attempts = 20;
        for (int attempt = 1; ; attempt++)
        {
            byte[] data;
            using (FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (MemoryStream copy = new())
            {
                stream.CopyTo(copy);
                data = copy.ToArray();
            }

            // An empty file can be either kind, caught between truncation and the write.
            // A save also has to wait until its JSON is complete. A text board has no end
            // marker to wait for.
            bool empty = ContentStart(data) == data.Length;
            if (!empty && (!IsSave(data) || IsCompleteSave(data))) return data;
            if (attempt == attempts) throw new IOException($"'{path}' is empty or still being written");
            Thread.Sleep(25);
        }
    }

    // Where the content starts, after any UTF-8 byte order mark and leading whitespace.
    private static int ContentStart(byte[] data)
    {
        int start = data.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        while (start < data.Length && char.IsWhiteSpace((char)data[start])) start++;
        return start;
    }

    // A save is a JSON object. A text board starts with one of its lines, never with '{'.
    private static bool IsSave(byte[] data)
    {
        int start = ContentStart(data);
        return start < data.Length && data[start] == '{';
    }

    // A save is one JSON object, complete once its outer braces close.
    private static bool IsCompleteSave(byte[] data)
    {
        int depth = 0;
        bool inString = false;
        bool escaped = false;
        for (int i = ContentStart(data); i < data.Length; i++)
        {
            byte b = data[i];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (b == '\\') escaped = true;
                else if (b == '"') inString = false;
            }
            else if (b == '"') inString = true;
            else if (b == '{') depth++;
            else if (b == '}' && --depth == 0) return true;
        }
        return false;
    }
}
