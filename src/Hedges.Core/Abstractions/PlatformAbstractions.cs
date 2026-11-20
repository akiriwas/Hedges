using Hedges.Core.Domain;

namespace Hedges.Core.Abstractions;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public interface IShellAdapter
{
    IReadOnlyList<DesktopItemRef> EnumerateVisibleDesktopItems();
    ExplorerDesktopFlags ReadExplorerDesktopFlags();
    IReadOnlyList<NativeIconCoord> CaptureNativeDesktopIconCoords();
    bool RestoreNativeDesktopIconCoords(IReadOnlyList<NativeIconCoord> coords, ExplorerDesktopFlags originalFlags);
    bool IsCloudPlaceholder(string path);
}

public interface IDisplayAdapter
{
    IReadOnlyList<MonitorWorkArea> GetActiveMonitors();
    string ComputeTopologyHash();
    bool IsFullScreenGameOrPresentationActive();
    bool IsBatterySaverActive();
    bool IsHighContrastActive();
    bool IsReducedMotionEnabled();
}

public interface IFileWatcherAdapter : IDisposable
{
    void WatchDirectory(Guid ownerId, string directoryPath, bool isNetworkPath);
    void Unwatch(Guid ownerId);
}

public interface IRenderBridge
{
    void CommitWorkspaceDiff(Workspace workspace);
    void ApplyLiveStylePreview(StyleProfile previewProfile);
}
