using System.Collections.Concurrent;
using Hedges.Core.Abstractions;

namespace Hedges.Platform.Win32.Watchers;

/// <summary>
/// Hardened asynchronous directory watcher implementing IFileWatcherAdapter (Arch 02 §3.2, FR-025, NFR-011):
/// - Caps UNC/SMB network share buffers at 32 KB (avoids ReadDirectoryChangesW ERROR_INVALID_PARAMETER on 64 KB SMB).
/// - Uses 64 KB buffers on local NTFS volumes.
/// - Recovers automatically from buffer overflows (Error event) via debounced full-directory rescan.
/// - Coalesces burst file-system events over a 100 ms trailing debounce window before notifying the UI thread.
/// </summary>
public sealed class DirectoryWatcherService : IFileWatcherAdapter
{
    public const int LocalBufferBytes = 65_536;
    public const int NetworkSmbBufferBytes = 32_768;

    private sealed class WatchEntry : IDisposable
    {
        public required FileSystemWatcher Watcher { get; init; }
        public required Timer DebounceTimer { get; init; }
        public void Dispose()
        {
            DebounceTimer.Dispose();
            Watcher.Dispose();
        }
    }

    private readonly ConcurrentDictionary<Guid, WatchEntry> _watchers = new();
    private readonly Action<Guid, string>? _onDirectoryChanged;
    private readonly Action<Guid, string>? _onDirectoryError;
    private readonly int _debounceMs;
    private bool _disposed;

    public DirectoryWatcherService(
        Action<Guid, string>? onDirectoryChanged,
        Action<Guid, string>? onDirectoryError = null,
        int debounceMs = 100)
    {
        _onDirectoryChanged = onDirectoryChanged;
        _onDirectoryError = onDirectoryError;
        _debounceMs = Math.Max(25, debounceMs);
    }

    public static bool IsUncOrNetworkPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal);

    public void WatchDirectory(Guid ownerId, string directoryPath, bool isNetworkPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(directoryPath)) return;
        Unwatch(ownerId);

        if (!Directory.Exists(directoryPath))
        {
            _onDirectoryError?.Invoke(ownerId, directoryPath);
            return;
        }

        try
        {
            bool network = isNetworkPath || IsUncOrNetworkPath(directoryPath);
            var fsw = new FileSystemWatcher(directoryPath)
            {
                IncludeSubdirectories = false,
                InternalBufferSize = network ? NetworkSmbBufferBytes : LocalBufferBytes,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
            };

            var timer = new Timer(_ => _onDirectoryChanged?.Invoke(ownerId, directoryPath), null, Timeout.Infinite, Timeout.Infinite);
            void ScheduleDebounce()
            {
                try { timer.Change(_debounceMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
            }

            fsw.Created += (_, _) => ScheduleDebounce();
            fsw.Deleted += (_, _) => ScheduleDebounce();
            fsw.Renamed += (_, _) => ScheduleDebounce();
            fsw.Changed += (_, _) => ScheduleDebounce();
            fsw.Error += (_, _) =>
            {
                // Buffer overflow (ERROR_NOTIFY_ENUM_DIR) or transient share disconnect -> trigger debounced rescan.
                ScheduleDebounce();
                _onDirectoryError?.Invoke(ownerId, directoryPath);
            };

            fsw.EnableRaisingEvents = true;
            _watchers[ownerId] = new WatchEntry { Watcher = fsw, DebounceTimer = timer };
        }
        catch
        {
            _onDirectoryError?.Invoke(ownerId, directoryPath);
        }
    }

    public void Unwatch(Guid ownerId)
    {
        if (_watchers.TryRemove(ownerId, out var entry))
        {
            entry.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var id in _watchers.Keys.ToArray())
        {
            Unwatch(id);
        }
    }
}
