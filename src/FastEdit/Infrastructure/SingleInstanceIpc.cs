using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FastEdit.Infrastructure;

public sealed class SingleInstanceIpc : IDisposable
{
    private readonly string _pipeName;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private bool _disposed;

    public SingleInstanceIpc(string profileScopePath)
    {
        _pipeName = CreatePipeName(profileScopePath);
    }

    internal string PipeName => _pipeName;

    public static string CreatePipeName(string profileScopePath)
    {
        var normalized = $"{Environment.UserName}|{Path.GetFullPath(profileScopePath)}".ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        return $"FastEdit-IPC-{hash[..32]}";
    }

    public bool TryForwardArguments(IReadOnlyList<string> arguments, int timeoutMs = 350)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.None);
            client.Connect(timeoutMs);

            var payload = JsonSerializer.Serialize(arguments);
            var bytes = Encoding.UTF8.GetBytes(payload);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void StartListening(Action<IReadOnlyList<string>> onArgumentsReceived)
    {
        ArgumentNullException.ThrowIfNull(onArgumentsReceived);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _listenTask = Task.Run(() => ListenLoopAsync(onArgumentsReceived, token), token);
    }

    private async Task ListenLoopAsync(Action<IReadOnlyList<string>> onArgumentsReceived, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                var payload = await reader.ReadToEndAsync(token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(payload))
                    continue;

                var args = JsonSerializer.Deserialize<string[]>(payload) ?? Array.Empty<string>();
                onArgumentsReceived(args);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("Single-instance IPC listener error: {0}", ex.Message);
                try { await Task.Delay(150, token).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _cts?.Cancel();
        }
        catch { }
        _cts?.Dispose();
    }
}
