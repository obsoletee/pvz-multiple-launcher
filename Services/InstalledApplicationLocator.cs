using Microsoft.Win32;
using System.IO;

namespace PvzMultipleLauncher.Services;

public static class InstalledApplicationLocator
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string WowUninstallKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    public static string? FindSandboxieDirectory()
    {
        var candidates = new List<string>();
        foreach (var entry in ReadUninstallEntries())
        {
            if (!entry.DisplayName.Contains("Sandboxie", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.IsNullOrWhiteSpace(entry.InstallLocation))
                candidates.Add(entry.InstallLocation);

            string? iconPath = ExtractExecutablePath(entry.DisplayIcon);
            if (iconPath is not null)
                candidates.Add(Path.GetDirectoryName(iconPath)!);
        }

        candidates.AddRange(new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Sandboxie-Plus"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Sandboxie-Plus"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Sandboxie")
        });

        return candidates
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(path =>
                File.Exists(Path.Combine(path, "Start.exe")) &&
                File.Exists(Path.Combine(path, "SbieIni.exe")));
    }

    public static string? FindObsExecutable()
    {
        var candidates = new List<string>();
        foreach (var entry in ReadUninstallEntries())
        {
            if (!entry.DisplayName.Contains("OBS Studio", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.IsNullOrWhiteSpace(entry.InstallLocation))
                candidates.Add(Path.Combine(entry.InstallLocation, "bin", "64bit", "obs64.exe"));

            string? iconPath = ExtractExecutablePath(entry.DisplayIcon);
            if (iconPath is not null)
                candidates.Add(iconPath);
        }

        candidates.AddRange(new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "obs-studio", "bin", "64bit", "obs64.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "obs-studio", "bin", "64bit", "obs64.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "obs-studio", "bin", "64bit", "obs64.exe")
        });

        return candidates
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(File.Exists);
    }

    private static IEnumerable<UninstallEntry> ReadUninstallEntries()
    {
        foreach (RegistryKey hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (string keyPath in new[] { UninstallKey, WowUninstallKey })
            {
                using RegistryKey? uninstall = hive.OpenSubKey(keyPath);
                if (uninstall is null)
                    continue;

                foreach (string subKeyName in uninstall.GetSubKeyNames())
                {
                    using RegistryKey? subKey = uninstall.OpenSubKey(subKeyName);
                    if (subKey is null)
                        continue;

                    yield return new UninstallEntry(
                        subKey.GetValue("DisplayName") as string ?? string.Empty,
                        subKey.GetValue("InstallLocation") as string ?? string.Empty,
                        subKey.GetValue("DisplayIcon") as string ?? string.Empty);
                }
            }
        }
    }

    private static string? ExtractExecutablePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string path = value.Trim();
        if (path.StartsWith('"'))
        {
            int closingQuote = path.IndexOf('"', 1);
            if (closingQuote > 1)
                path = path[1..closingQuote];
        }
        else
        {
            int comma = path.LastIndexOf(',');
            if (comma > 0)
                path = path[..comma];
        }

        return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private sealed record UninstallEntry(string DisplayName, string InstallLocation, string DisplayIcon);
}
