using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Hedges.Ipc.Contracts;

namespace Hedges.Cli;

/// <summary>
/// Thin Console NativeAOT CLI client (ADR-002, FR-117..FR-119).
/// Depends ONLY on Hedges.Ipc.Contracts to stay ~2-3 MB on disk and exit with standardized codes 0..4.
/// </summary>
internal static class Program
{
    private const int ConnectTimeoutMs = 2000;
    private const int LaunchReadyTimeoutMs = 3000;
    private const int MaxResponseBytes = 4 * 1024 * 1024;

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && (args[0].Equals("--version", StringComparison.OrdinalIgnoreCase) || args[0].Equals("-v", StringComparison.OrdinalIgnoreCase)))
        {
            var v = typeof(Program).Assembly.GetName().Version;
            var ver = v is not null ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";
            await Console.Out.WriteLineAsync($"Hedges CLI v{ver}").ConfigureAwait(false);
            return CliExitCodes.Success;
        }

        var parse = CliCommandParser.Parse(args);
        if (!parse.IsSuccess || parse.Command is null)
        {
            await Console.Error.WriteLineAsync(parse.ErrorMessage ?? "Invalid arguments.").ConfigureAwait(false);
            return parse.ExitCode;
        }

        var cmd = parse.Command;
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? "S-1-5-18";
        var pipeName = $"Hedges.IPC.{sid}";

        var request = BuildJsonRpcRequest(cmd);

        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        if (!await TryConnectAsync(client, ConnectTimeoutMs).ConfigureAwait(false))
        {
            if (!cmd.LaunchHostIfStopped || !TryLaunchHostAndWait(sid))
            {
                await Console.Error.WriteLineAsync("Hedges host is not running. Start Hedges or pass --launch.").ConfigureAwait(false);
                return CliExitCodes.HostNotRunning;
            }

            if (!await TryConnectAsync(client, ConnectTimeoutMs).ConfigureAwait(false))
            {
                await Console.Error.WriteLineAsync("Timed out connecting to Hedges host after launch.").ConfigureAwait(false);
                return CliExitCodes.HostNotRunning;
            }
        }

        try
        {
            var reqBytes = JsonSerializer.SerializeToUtf8Bytes(request, IpcJsonContext.Default.JsonRpcRequest);
            var lenBuf = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(lenBuf, reqBytes.Length);
            await client.WriteAsync(lenBuf).ConfigureAwait(false);
            await client.WriteAsync(reqBytes).ConfigureAwait(false);
            await client.FlushAsync().ConfigureAwait(false);

            if (!await ReadExactAsync(client, lenBuf).ConfigureAwait(false))
            {
                await Console.Error.WriteLineAsync("IPC connection closed unexpectedly.").ConfigureAwait(false);
                return CliExitCodes.RuntimeError;
            }

            int respLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
            if (respLen <= 0 || respLen > MaxResponseBytes)
            {
                await Console.Error.WriteLineAsync("Invalid IPC response frame size.").ConfigureAwait(false);
                return CliExitCodes.RuntimeError;
            }

            var respBytes = new byte[respLen];
            if (!await ReadExactAsync(client, respBytes).ConfigureAwait(false))
            {
                await Console.Error.WriteLineAsync("Incomplete IPC response.").ConfigureAwait(false);
                return CliExitCodes.RuntimeError;
            }

            var resp = JsonSerializer.Deserialize(respBytes, IpcJsonContext.Default.JsonRpcResponse);
            if (resp is null)
            {
                await Console.Error.WriteLineAsync("Malformed JSON-RPC response.").ConfigureAwait(false);
                return CliExitCodes.RuntimeError;
            }

            if (resp.Error is not null)
            {
                await Console.Error.WriteLineAsync(resp.Error.Message).ConfigureAwait(false);
                return resp.Error.ExitCode;
            }

            if (resp.Result is { } result)
            {
                await Console.Out.WriteLineAsync(result.GetRawText()).ConfigureAwait(false);
            }

            return CliExitCodes.Success;
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return CliExitCodes.RuntimeError;
        }
    }

    private static JsonRpcRequest BuildJsonRpcRequest(ParsedCliCommand cmd)
    {
        JsonElement? payload = cmd.IpcMethod switch
        {
            IpcMethods.PortalCreate when cmd.PortalCreate is not null =>
                JsonSerializer.SerializeToElement(cmd.PortalCreate, IpcJsonContext.Default.PortalCreateParams),
            IpcMethods.PortalClose when cmd.PortalClose is not null =>
                JsonSerializer.SerializeToElement(cmd.PortalClose, IpcJsonContext.Default.PortalCloseParams),
            IpcMethods.LayoutApply or IpcMethods.ProfileApply when cmd.NamedTarget is not null =>
                JsonSerializer.SerializeToElement(cmd.NamedTarget, IpcJsonContext.Default.NamedTargetParams),
            IpcMethods.StatePrivacy or IpcMethods.StateQuickHide when cmd.StateToggle is not null =>
                JsonSerializer.SerializeToElement(cmd.StateToggle, IpcJsonContext.Default.StateToggleParams),
            IpcMethods.RulesRun when cmd.RulesRun is not null =>
                JsonSerializer.SerializeToElement(cmd.RulesRun, IpcJsonContext.Default.RulesRunParams),
            _ => null
        };

        return JsonRpcRequest.Create(Guid.NewGuid().ToString("N"), cmd.IpcMethod, payload);
    }

    private static async Task<bool> TryConnectAsync(NamedPipeClientStream client, int timeoutMs)
    {
        try
        {
            await client.ConnectAsync(timeoutMs).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryLaunchHostAndWait(string sid)
    {
        try
        {
            var hostExe = Path.Combine(AppContext.BaseDirectory, "hedges-host.exe");
            if (!File.Exists(hostExe)) return false;

            using var readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, $"Local\\Hedges.Host.Ready.{sid}");
            Process.Start(new ProcessStartInfo(hostExe) { UseShellExecute = false });
            return readyEvent.WaitOne(LaunchReadyTimeoutMs);
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset)).ConfigureAwait(false);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }
}
