using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Hedges.Ipc.Contracts;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.Storage.FileSystem;

namespace Hedges.Platform.Win32.Ipc;

/// <summary>
/// Security-hardened local Named Pipe server enforcing:
/// - PIPE_REJECT_REMOTE_CLIENTS (blocks SMB remote access),
/// - Explicit SDDL DACL for CurrentUserSID + Medium-IL Mandatory Label SACL S:(ML;;NW;;;ME) (blocks Low-IL/AppContainer escapes),
/// - maxNumberOfServerInstances = 8 (CLI never blocks while --settings holds a live-preview duplex pipe),
/// - 4 MB frame limit validated BEFORE buffer allocation (Arch 04 §3.1, NFR-017).
/// </summary>
public sealed class HardenedNamedPipeServer : IAsyncDisposable
{
    public const int MaxServerInstances = 8;
    public const int MaxPayloadBytes = 4 * 1024 * 1024;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeReadModeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const uint PipeRejectRemoteClients = 0x00000008;
    private const uint SddlRevision1 = 1;

    private readonly string _pipePath;
    private readonly string _sddl;
    private readonly Func<JsonRpcRequest, CancellationToken, Task<JsonRpcResponse>> _handler;
    private readonly Action<string>? _onSessionDisconnected;
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;

    public static string GetCurrentUserSid() =>
        WindowsIdentity.GetCurrent().User?.Value ?? "S-1-5-18";

    public static string GetPipeNameForCurrentUser() =>
        $"Hedges.IPC.{GetCurrentUserSid()}";

    public static string GetHostMutexName() => $"Local\\Hedges.Host.{GetCurrentUserSid()}";
    public static string GetSettingsMutexName() => $"Local\\Hedges.Settings.{GetCurrentUserSid()}";
    public static string GetHostReadyEventName() => $"Local\\Hedges.Host.Ready.{GetCurrentUserSid()}";

    public HardenedNamedPipeServer(
        Func<JsonRpcRequest, CancellationToken, Task<JsonRpcResponse>> handler,
        Action<string>? onSessionDisconnected = null)
    {
        var sid = GetCurrentUserSid();
        _pipePath = $@"\\.\pipe\Hedges.IPC.{sid}";
        // DACL: Full control strictly to CurrentUserSID; SACL: Medium Integrity Mandatory Label (blocks Low-IL/AppContainer).
        _sddl = $"D:(A;;GA;;;{sid})S:(ML;;NW;;;ME)";
        _handler = handler;
        _onSessionDisconnected = onSessionDisconnected;
    }

    public void Start()
    {
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            SafePipeHandle? handle = CreateHardenedPipeInstance();
            if (handle is null || handle.IsInvalid)
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                continue;
            }

            NamedPipeServerStream? stream = null;
            try
            {
                stream = new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
                await stream.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var connectedStream = stream;
                stream = null;
                _ = Task.Run(() => HandleClientSessionAsync(connectedStream, ct), ct);
            }
            catch (OperationCanceledException)
            {
                stream?.Dispose();
                handle.Dispose();
                break;
            }
            catch
            {
                stream?.Dispose();
                handle.Dispose();
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientSessionAsync(NamedPipeServerStream stream, CancellationToken ct)
    {
        var sessionId = Guid.NewGuid().ToString("N");
        await using (stream.ConfigureAwait(false))
        {
            var lenBuf = new byte[4];
            try
            {
                while (!ct.IsCancellationRequested && stream.IsConnected)
                {
                    if (!await ReadExactAsync(stream, lenBuf, ct).ConfigureAwait(false))
                        break;

                    int payloadLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
                    if (payloadLen <= 0 || payloadLen > MaxPayloadBytes)
                        break;

                    var payload = new byte[payloadLen];
                    if (!await ReadExactAsync(stream, payload, ct).ConfigureAwait(false))
                        break;

                    JsonRpcResponse response;
                    try
                    {
                        var request = JsonSerializer.Deserialize(payload, IpcJsonContext.Default.JsonRpcRequest);
                        response = request is not null
                            ? await _handler(request, ct).ConfigureAwait(false)
                            : JsonRpcResponse.Fail("0", -32600, "Invalid JSON-RPC request.", CliExitCodes.InvalidArguments);
                    }
                    catch (Exception ex)
                    {
                        response = JsonRpcResponse.Fail("0", -32603, ex.Message, CliExitCodes.RuntimeError);
                    }

                    var respBytes = JsonSerializer.SerializeToUtf8Bytes(response, IpcJsonContext.Default.JsonRpcResponse);
                    BinaryPrimitives.WriteInt32LittleEndian(lenBuf, respBytes.Length);
                    await stream.WriteAsync(lenBuf, ct).ConfigureAwait(false);
                    await stream.WriteAsync(respBytes, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                }
            }
            catch
            {
                // Pipe disconnect / EOF handled cleanly below (auto-reverts uncommitted live preview per Arch 04 §3.2).
            }
            finally
            {
                _onSessionDisconnected?.Invoke(sessionId);
            }
        }
    }

    private unsafe SafePipeHandle? CreateHardenedPipeInstance()
    {
        PSECURITY_DESCRIPTOR pSd = default;
        fixed (char* sddlPtr = _sddl)
        {
            if (!PInvoke.ConvertStringSecurityDescriptorToSecurityDescriptor(
                    sddlPtr, SddlRevision1, &pSd, null))
            {
                return null;
            }
        }

        try
        {
            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = (uint)sizeof(SECURITY_ATTRIBUTES),
                lpSecurityDescriptor = pSd.Value,
                bInheritHandle = false
            };

            HANDLE hPipe;
            fixed (char* namePtr = _pipePath)
            {
                hPipe = PInvoke.CreateNamedPipe(
                    namePtr,
                    FILE_FLAGS_AND_ATTRIBUTES.PIPE_ACCESS_DUPLEX | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED,
                    (Windows.Win32.System.Pipes.NAMED_PIPE_MODE)(PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients),
                    MaxServerInstances,
                    65536,
                    65536,
                    5000,
                    &sa);
            }

            if (hPipe.Value == (void*)-1)
                return null;

            return new SafePipeHandle((nint)hPipe.Value, ownsHandle: true);
        }
        finally
        {
            if (pSd.Value is not null)
                PInvoke.LocalFree(new HLOCAL(pSd.Value));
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

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); } catch { }
        }
        _cts.Dispose();
    }
}
