using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Hedges.Ipc.Contracts;

namespace Hedges.Settings.Host.Ipc;

/// <summary>
/// Persistent duplex Named Pipe client for hedges-host.exe --settings (Arch 04 §3.2).
/// Keeps one session open so uncommitted live-preview edits auto-revert on close or crash.
/// </summary>
public sealed class SettingsIpcClient : IAsyncDisposable
{
    private const int ConnectTimeoutMs = 2500;
    private const int MaxResponseBytes = 4 * 1024 * 1024;

    private readonly string _pipeName;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NamedPipeClientStream? _pipe;

    public SettingsIpcClient()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? "S-1-5-18";
        _pipeName = $"Hedges.IPC.{sid}";
    }

    public async Task<JsonRpcResponse> SendRawJsonRequestAsync(string requestJson, CancellationToken ct = default)
    {
        JsonRpcRequest? req;
        try
        {
            req = JsonSerializer.Deserialize(requestJson, IpcJsonContext.Default.JsonRpcRequest);
        }
        catch (Exception ex)
        {
            return JsonRpcResponse.Fail("0", -32700, $"Malformed JSON request: {ex.Message}", CliExitCodes.InvalidArguments);
        }

        if (req is null || string.IsNullOrWhiteSpace(req.Method))
            return JsonRpcResponse.Fail("0", -32600, "Invalid JSON-RPC request.", CliExitCodes.InvalidArguments);

        return await SendAsync(req, ct).ConfigureAwait(false);
    }

    public async Task<JsonRpcResponse> SendAsync(JsonRpcRequest request, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedAsync(ct).ConfigureAwait(false))
            {
                return JsonRpcResponse.Fail(
                    request.Id,
                    -32003,
                    "Hedges desktop host is not running. Start Hedges first to use Control Center.",
                    CliExitCodes.HostNotRunning);
            }

            var pipe = _pipe!;
            var reqBytes = JsonSerializer.SerializeToUtf8Bytes(request, IpcJsonContext.Default.JsonRpcRequest);
            var lenBuf = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(lenBuf, reqBytes.Length);

            await pipe.WriteAsync(lenBuf, ct).ConfigureAwait(false);
            await pipe.WriteAsync(reqBytes, ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);

            if (!await ReadExactAsync(pipe, lenBuf, ct).ConfigureAwait(false))
            {
                ResetPipe();
                return JsonRpcResponse.Fail(request.Id, -32000, "Connection to Hedges host closed.", CliExitCodes.RuntimeError);
            }

            int respLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
            if (respLen <= 0 || respLen > MaxResponseBytes)
            {
                ResetPipe();
                return JsonRpcResponse.Fail(request.Id, -32000, "Invalid IPC frame length.", CliExitCodes.RuntimeError);
            }

            var respBytes = new byte[respLen];
            if (!await ReadExactAsync(pipe, respBytes, ct).ConfigureAwait(false))
            {
                ResetPipe();
                return JsonRpcResponse.Fail(request.Id, -32000, "Truncated IPC response.", CliExitCodes.RuntimeError);
            }

            return JsonSerializer.Deserialize(respBytes, IpcJsonContext.Default.JsonRpcResponse)
                   ?? JsonRpcResponse.Fail(request.Id, -32000, "Failed to parse IPC response.", CliExitCodes.RuntimeError);
        }
        catch (Exception ex)
        {
            ResetPipe();
            return JsonRpcResponse.Fail(request.Id, -32000, ex.Message, CliExitCodes.RuntimeError);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> EnsureConnectedAsync(CancellationToken ct)
    {
        if (_pipe is { IsConnected: true })
            return true;

        ResetPipe();
        var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await client.ConnectAsync(ConnectTimeoutMs, ct).ConfigureAwait(false);
            _pipe = client;
            return true;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            return false;
        }
    }

    private void ResetPipe()
    {
        if (_pipe is not null)
        {
            try { _pipe.Dispose(); } catch { }
            _pipe = null;
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    public ValueTask DisposeAsync()
    {
        ResetPipe();
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
