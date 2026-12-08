using System.Diagnostics;
using System.IO;
using System.Text;

namespace FastEdit.Infrastructure;

public static class CrashLogWriter
{
    private const int MaxRetainedLogs = 10;

    public static string GetDefaultLogsDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "FastEdit",
            "Logs");

    public static string? Write(Exception exception, string context, string? logsDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var dir = logsDirectory ?? GetDefaultLogsDirectory();
        try
        {
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, $"crash-{DateTime.UtcNow:yyyyMMdd}.log");

            var sb = new StringBuilder();
            sb.AppendLine($"=== FastEdit Crash Report ({DateTime.UtcNow:O}) [{context}] ===");
            sb.AppendLine(exception.ToString());
            sb.AppendLine();

            File.AppendAllText(logPath, sb.ToString(), Encoding.UTF8);
            PruneOldLogs(dir);
            return logPath;
        }
        catch (Exception logEx)
        {
            Trace.TraceError("Failed to write crash log: {0}", logEx);
            return null;
        }
    }

    public static bool IsFatal(Exception exception) =>
        exception is OutOfMemoryException or StackOverflowException or AccessViolationException;

    private static void PruneOldLogs(string directory)
    {
        try
        {
            var files = Directory.GetFiles(directory, "crash-*.log")
                .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .Skip(MaxRetainedLogs);

            foreach (var oldFile in files)
            {
                try { File.Delete(oldFile); } catch { }
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }
}
