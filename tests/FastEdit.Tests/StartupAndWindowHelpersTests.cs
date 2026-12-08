using System.IO;
using FastEdit.Infrastructure;

namespace FastEdit.Tests;

public class StartupAndWindowHelpersTests
{
    [Fact]
    public void StartupArgumentsParser_ClassifiesFilesDirectoriesNewFilesAndNewWindowFlag()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"fastedit-args-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var existingFile = Path.Combine(tempDir, "existing.txt");
        File.WriteAllText(existingFile, "hi");
        var newFile = Path.Combine(tempDir, "brandnew.txt");

        try
        {
            var parsed = StartupArgumentsParser.Parse([
                "--new-window",
                existingFile,
                tempDir,
                newFile,
                "--unknown-flag"
            ]);

            Assert.True(parsed.ForceNewWindow);
            Assert.Equal([existingFile], parsed.ExistingFiles);
            Assert.Equal([tempDir], parsed.Directories);
            Assert.Equal([newFile], parsed.NewFiles);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void WindowBoundsClamper_ClampsDisconnectedMonitorCoordinatesIntoVirtualScreen()
    {
        // Window saved on a disconnected secondary monitor at x=3000, y=50
        var clamped = WindowBoundsClamper.Clamp(
            left: 3000, top: 50, width: 1100, height: 700,
            virtualLeft: 0, virtualTop: 0, virtualWidth: 1920, virtualHeight: 1080);

        Assert.True(clamped.Left >= 0 && clamped.Left + 160 <= 1920);
        Assert.True(clamped.Top >= 0 && clamped.Top + 80 <= 1080);
        Assert.Equal(1100, clamped.Width);
        Assert.Equal(700, clamped.Height);
    }

    [Fact]
    public void WindowBoundsClamper_PreservesVisibleBounds()
    {
        var clamped = WindowBoundsClamper.Clamp(
            left: 100, top: 80, width: 1000, height: 700,
            virtualLeft: 0, virtualTop: 0, virtualWidth: 1920, virtualHeight: 1080);

        Assert.Equal(100, clamped.Left);
        Assert.Equal(80, clamped.Top);
        Assert.Equal(1000, clamped.Width);
        Assert.Equal(700, clamped.Height);
    }

    [Fact]
    public async Task SingleInstanceIpc_ForwardsArgumentsOverNamedPipe()
    {
        var scope = Path.Combine(Path.GetTempPath(), $"fastedit-ipc-{Guid.NewGuid():N}");
        var received = new TaskCompletionSource<IReadOnlyList<string>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        using var server = new SingleInstanceIpc(scope);
        server.StartListening(args => received.TrySetResult(args));

        // Give server loop a brief moment to bind pipe
        await Task.Delay(50);

        using var client = new SingleInstanceIpc(scope);
        var forwarded = client.TryForwardArguments([@"C:\a.txt", @"C:\b.txt"], timeoutMs: 2000);

        Assert.True(forwarded);
        var payload = await received.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal([@"C:\a.txt", @"C:\b.txt"], payload);
    }
}
