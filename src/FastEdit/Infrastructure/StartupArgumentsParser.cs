using System.IO;

namespace FastEdit.Infrastructure;

public sealed record StartupArguments(
    bool ForceNewWindow,
    IReadOnlyList<string> ExistingFiles,
    IReadOnlyList<string> Directories,
    IReadOnlyList<string> NewFiles)
{
    public static StartupArguments Empty { get; } =
        new(false, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());

    public bool HasTargets => ExistingFiles.Count > 0 || Directories.Count > 0 || NewFiles.Count > 0;
}

public static class StartupArgumentsParser
{
    public static StartupArguments Parse(
        IEnumerable<string>? args,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null)
    {
        if (args == null)
            return StartupArguments.Empty;

        fileExists ??= File.Exists;
        directoryExists ??= Directory.Exists;

        var forceNewWindow = false;
        var existingFiles = new List<string>();
        var directories = new List<string>();
        var newFiles = new List<string>();

        foreach (var rawArg in args)
        {
            if (string.IsNullOrWhiteSpace(rawArg))
                continue;

            var trimmed = rawArg.Trim();
            if (string.Equals(trimmed, "--new-window", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "-n", StringComparison.OrdinalIgnoreCase))
            {
                forceNewWindow = true;
                continue;
            }

            if (trimmed.StartsWith('-') || trimmed.StartsWith('/'))
                continue;

            try
            {
                var fullPath = Path.GetFullPath(trimmed);
                if (fileExists(fullPath))
                {
                    existingFiles.Add(fullPath);
                }
                else if (directoryExists(fullPath))
                {
                    directories.Add(fullPath);
                }
                else
                {
                    var parentDir = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(parentDir) && directoryExists(parentDir))
                        newFiles.Add(fullPath);
                }
            }
            catch
            {
                // Ignore malformed paths
            }
        }

        return new StartupArguments(forceNewWindow, existingFiles, directories, newFiles);
    }
}
