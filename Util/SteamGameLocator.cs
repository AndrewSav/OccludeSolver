using Microsoft.Win32;
using System.Text.RegularExpressions;

namespace OccludeSolver.Util;

internal static partial class SteamGameLocator
{
    private const string OccludeSteamAppId = "3547010";
    private const string OccludeDefaultInstallDir = "Occlude";

    internal static string GetOccludeResourcesAssetsPath()
    {
        string gamePath = GetOccludeGamePath();
        return Path.Join(gamePath, "Occlude_Data", "resources.assets");
    }

    private static string GetOccludeGamePath()
    {
        foreach (string libraryPath in GetSteamLibraryPaths())
        {
            string manifestPath = Path.Join(libraryPath, "steamapps", $"appmanifest_{OccludeSteamAppId}.acf");
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            string installDir = TryReadInstallDir(manifestPath) ?? OccludeDefaultInstallDir;
            string gamePath = Path.Join(libraryPath, "steamapps", "common", installDir);
            if (Directory.Exists(gamePath))
            {
                return gamePath;
            }
        }

        throw new ApplicationException("Could not find Occlude in the configured Steam libraries. Specify --path explicitly.");
    }

    private static IEnumerable<string> GetSteamLibraryPaths()
    {
        HashSet<string> yieldedPaths = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string steamPath in GetSteamPaths())
        {
            if (yieldedPaths.Add(steamPath))
            {
                yield return steamPath;
            }

            string libraryFoldersPath = Path.Join(steamPath, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(libraryFoldersPath))
            {
                continue;
            }

            foreach (Match match in SteamLibraryPathRegex().Matches(File.ReadAllText(libraryFoldersPath)))
            {
                string path = match.Groups["path"].Value.Replace(@"\\", @"\");
                if (Directory.Exists(path) && yieldedPaths.Add(path))
                {
                    yield return path;
                }
            }
        }
    }

    private static IEnumerable<string> GetSteamPaths()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new ApplicationException("Automatic Steam install discovery is only supported on Windows. Specify --path explicitly.");
        }

        foreach (string registryValueName in new[] { "SteamPath", "InstallPath" })
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", registryValueName, null) is string steamPath)
            {
                steamPath = steamPath.Replace('/', Path.DirectorySeparatorChar);
                if (Directory.Exists(steamPath))
                {
                    yield return steamPath;
                }
            }
        }

        foreach (string steamPath in GetCommonSteamPaths())
        {
            if (Directory.Exists(steamPath))
            {
                yield return steamPath;
            }
        }
    }

    private static IEnumerable<string> GetCommonSteamPaths()
    {
        yield return @"C:\Program Files (x86)\Steam";
        yield return @"C:\Program Files\Steam";
        yield return @"D:\Steam";
        yield return @"D:\steam";
    }

    private static string? TryReadInstallDir(string manifestPath)
    {
        Match match = SteamInstallDirRegex().Match(File.ReadAllText(manifestPath));
        return match.Success ? match.Groups["installDir"].Value : null;
    }

    [GeneratedRegex("\"path\"\\s+\"(?<path>[^\"]+)\"")]
    private static partial Regex SteamLibraryPathRegex();

    [GeneratedRegex("\"installdir\"\\s+\"(?<installDir>[^\"]+)\"")]
    private static partial Regex SteamInstallDirRegex();
}
