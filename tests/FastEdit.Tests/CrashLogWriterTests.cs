using System.IO;
using FastEdit.Infrastructure;

namespace FastEdit.Tests;

public class CrashLogWriterTests
{
    [Fact]
    public void Write_CreatesLogFileAndPrunesOldestLogs()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"fastedit-logs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            for (var i = 1; i <= 12; i++)
                File.WriteAllText(Path.Combine(dir, $"crash-202501{i:D2}.log"), "old");

            var logPath = CrashLogWriter.Write(new InvalidOperationException("boom"), "UnitTest", dir);

            Assert.NotNull(logPath);
            Assert.True(File.Exists(logPath));
            var content = File.ReadAllText(logPath!);
            Assert.Contains("InvalidOperationException", content);
            Assert.Contains("boom", content);
            Assert.True(Directory.GetFiles(dir, "crash-*.log").Length <= 10);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void IsFatal_IdentifiesUnrecoverableExceptions()
    {
        Assert.True(CrashLogWriter.IsFatal(new OutOfMemoryException()));
        Assert.False(CrashLogWriter.IsFatal(new InvalidOperationException()));
    }
}
