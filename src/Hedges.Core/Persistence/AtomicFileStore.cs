using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Hedges.Core.Domain;

namespace Hedges.Core.Persistence;

public sealed record LoadWorkspaceResult(
    Workspace Workspace,
    bool RecoveredFromBackup,
    string? CorruptFileArchivePath);

public sealed record PortableImportInspection(
    PortableBundleManifest Manifest,
    Workspace Workspace,
    List<string> MissingPortalPaths);

/// <summary>
/// Implements Defender-resilient atomic JSON persistence (NFR-010), rolling Snapshot retention (FR-103),
/// and portable .hedges.zip export/import with custom asset bundling (FR-116).
/// </summary>
public sealed class AtomicFileStore
{
    private static readonly int[] RetryDelaysMs = [15, 30, 60, 120, 250];

    public string RootDirectory { get; }
    public string LayoutsDirectory => Path.Combine(RootDirectory, "layouts");
    public string ProfilesDirectory => Path.Combine(RootDirectory, "profiles");
    public string SnapshotsDirectory => Path.Combine(RootDirectory, "snapshots");
    public string AssetsDirectory => Path.Combine(RootDirectory, "assets");
    public string WorkspacePath => Path.Combine(RootDirectory, "workspace.json");
    public string WorkspaceBackupPath => Path.Combine(RootDirectory, "workspace.json.bak");

    public AtomicFileStore(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        RootDirectory = rootDirectory;
    }

    public void EnsureDirectoriesAndSweepTempFiles()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(LayoutsDirectory);
        Directory.CreateDirectory(ProfilesDirectory);
        Directory.CreateDirectory(SnapshotsDirectory);
        Directory.CreateDirectory(AssetsDirectory);

        foreach (var dir in new[] { RootDirectory, LayoutsDirectory, ProfilesDirectory, SnapshotsDirectory })
        {
            foreach (var orphan in Directory.EnumerateFiles(dir, "*.tmp.*"))
            {
                try { File.Delete(orphan); } catch { /* Best-effort cleanup on startup */ }
            }
        }
    }

    /// <summary>Writes child profiles/layouts BEFORE workspace.json using atomic temp-flush-replace (Arch 04 §1.3).</summary>
    public void SaveWorkspace(Workspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        EnsureDirectoriesAndSweepTempFiles();

        foreach (var profile in workspace.StyleProfiles)
        {
            var path = Path.Combine(ProfilesDirectory, $"{profile.Id:N}.json");
            WriteJsonAtomic(path, profile, HedgesJsonContext.Default.StyleProfile);
        }

        foreach (var layout in workspace.Layouts)
        {
            var path = Path.Combine(LayoutsDirectory, $"{layout.Id:N}.json");
            WriteJsonAtomic(path, layout, HedgesJsonContext.Default.Layout);
        }

        WriteJsonAtomic(WorkspacePath, workspace, HedgesJsonContext.Default.Workspace);
    }

    public LoadWorkspaceResult LoadWorkspaceOrDefault()
    {
        EnsureDirectoriesAndSweepTempFiles();

        if (!File.Exists(WorkspacePath))
            return new(Workspace.CreateDefault(), false, null);

        if (TryReadJson(WorkspacePath, HedgesJsonContext.Default.Workspace, out var primary) && primary is not null)
            return new(primary, false, null);

        // Preserve damaged primary file for inspection and recover cleanly from .bak (Arch 04 §1.3).
        var corruptArchive = Path.Combine(RootDirectory, $"workspace.json.corrupt.{DateTimeOffset.UtcNow:yyyyMMddHHmmss}");
        try { File.Copy(WorkspacePath, corruptArchive, overwrite: true); } catch { corruptArchive = null; }

        if (File.Exists(WorkspaceBackupPath) &&
            TryReadJson(WorkspaceBackupPath, HedgesJsonContext.Default.Workspace, out var backup) &&
            backup is not null)
        {
            return new(backup, true, corruptArchive);
        }

        return new(Workspace.CreateDefault(), false, corruptArchive);
    }

    public string SaveSnapshot(LayoutSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureDirectoriesAndSweepTempFiles();

        string fileName = snapshot.Source switch
        {
            SnapshotSource.PreInstallNative => "pre-install-native.json",
            SnapshotSource.Manual => $"manual-{snapshot.CapturedAtUtc:yyyyMMdd-HHmmss}-{snapshot.Id:N}.json",
            _ => $"auto-{snapshot.CapturedAtUtc:yyyyMMdd-HHmmss}-{snapshot.Id:N}.json"
        };

        var fullPath = Path.Combine(SnapshotsDirectory, fileName);
        WriteJsonAtomic(fullPath, snapshot, HedgesJsonContext.Default.LayoutSnapshot);
        return fullPath;
    }

    /// <summary>FR-103: Prunes automatic snapshots exceeding maxCount or maxAgeDays; manual & pre-install are never pruned.</summary>
    public int PruneAutomaticSnapshots(int maxCount, int maxAgeDays, DateTimeOffset nowUtc)
    {
        if (!Directory.Exists(SnapshotsDirectory)) return 0;

        var autoFiles = Directory.EnumerateFiles(SnapshotsDirectory, "auto-*.json")
            .Select(path =>
            {
                DateTimeOffset ts = File.GetLastWriteTimeUtc(path);
                if (TryReadJson(path, HedgesJsonContext.Default.LayoutSnapshot, out var snap) && snap is not null)
                    ts = snap.CapturedAtUtc;
                return (Path: path, CapturedAtUtc: ts);
            })
            .OrderByDescending(x => x.CapturedAtUtc)
            .ToList();

        var cutoff = nowUtc.AddDays(-Math.Max(1, maxAgeDays));
        int deleted = 0;

        for (int i = 0; i < autoFiles.Count; i++)
        {
            bool exceedsCount = i >= Math.Max(1, maxCount);
            bool exceedsAge = autoFiles[i].CapturedAtUtc < cutoff;
            if (exceedsCount || exceedsAge)
            {
                File.Delete(autoFiles[i].Path);
                deleted++;
            }
        }

        return deleted;
    }

    /// <summary>FR-116: Exports workspace + referenced custom background assets into a single .hedges.zip bundle.</summary>
    public void ExportPortableBundle(Workspace workspace, string bundleZipPath, string hedgesVersion, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(bundleZipPath);

        var portalPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assetFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var layout in workspace.Layouts)
        {
            foreach (var container in layout.EnumerateAllContainers())
            {
                CollectReferences(container, portalPaths, assetFiles);
            }
        }

        foreach (var profile in workspace.StyleProfiles)
        {
            if (profile.BackgroundImage is { AssetHashOrPath.Length: > 0 } bg)
                assetFiles.Add(Path.GetFileName(bg.AssetHashOrPath));
        }

        var manifest = new PortableBundleManifest(
            Workspace.CurrentSchemaVersion,
            nowUtc,
            hedgesVersion,
            portalPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(),
            assetFiles.OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList());

        var tempZip = bundleZipPath + $".tmp.{Environment.ProcessId}.{Guid.NewGuid():N}";
        using (var fs = new FileStream(tempZip, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
        {
            WriteZipJson(zip, "manifest.json", manifest, HedgesJsonContext.Default.PortableBundleManifest);
            WriteZipJson(zip, "workspace.json", workspace, HedgesJsonContext.Default.Workspace);

            foreach (var assetFile in manifest.BundledAssetFiles)
            {
                var fullAssetPath = Path.Combine(AssetsDirectory, assetFile);
                if (File.Exists(fullAssetPath))
                {
                    zip.CreateEntryFromFile(fullAssetPath, $"assets/{assetFile}", CompressionLevel.Fastest);
                }
            }
        }

        CommitTempFile(tempZip, bundleZipPath, backupPath: null);
    }

    public static PortableImportInspection InspectPortableBundle(string bundleZipPath, Func<string, bool> directoryExistsCheck)
    {
        using var zip = ZipFile.OpenRead(bundleZipPath);

        var manifestEntry = zip.GetEntry("manifest.json")
            ?? throw new InvalidDataException("Portable bundle is missing manifest.json.");
        var workspaceEntry = zip.GetEntry("workspace.json")
            ?? throw new InvalidDataException("Portable bundle is missing workspace.json.");

        PortableBundleManifest manifest;
        using (var ms = manifestEntry.Open())
        {
            manifest = JsonSerializer.Deserialize(ms, HedgesJsonContext.Default.PortableBundleManifest)
                ?? throw new InvalidDataException("Failed to deserialize manifest.json.");
        }

        Workspace workspace;
        using (var ws = workspaceEntry.Open())
        {
            workspace = JsonSerializer.Deserialize(ws, HedgesJsonContext.Default.Workspace)
                ?? throw new InvalidDataException("Failed to deserialize workspace.json.");
        }

        var missingPortals = manifest.ReferencedPortalPaths
            .Where(p => !directoryExistsCheck(p))
            .ToList();

        return new PortableImportInspection(manifest, workspace, missingPortals);
    }

    public Workspace ImportPortableBundle(
        string bundleZipPath,
        IReadOnlyDictionary<string, string>? portalPathRemappings = null)
    {
        EnsureDirectoriesAndSweepTempFiles();
        var inspection = InspectPortableBundle(bundleZipPath, _ => true);

        if (portalPathRemappings is { Count: > 0 })
        {
            foreach (var layout in inspection.Workspace.Layouts)
            {
                foreach (var container in layout.EnumerateAllContainers())
                {
                    ApplyPortalRemapping(container, portalPathRemappings);
                }
            }
        }

        using (var zip = ZipFile.OpenRead(bundleZipPath))
        {
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(entry.Name))
                    continue;
                // Prevent Zip Slip path traversal.
                var safeName = Path.GetFileName(entry.Name);
                var destPath = Path.Combine(AssetsDirectory, safeName);
                entry.ExtractToFile(destPath, overwrite: true);
            }
        }

        SaveWorkspace(inspection.Workspace);
        return inspection.Workspace;
    }

    private static void CollectReferences(Container container, HashSet<string> portals, HashSet<string> assets)
    {
        if (container.StyleOverride?.BackgroundImage is { AssetHashOrPath.Length: > 0 } bg)
            assets.Add(Path.GetFileName(bg.AssetHashOrPath));

        switch (container)
        {
            case FolderPortal portal:
                if (!string.IsNullOrWhiteSpace(portal.RootPath))
                    portals.Add(portal.RootPath);
                break;
            case TabStack stack:
                foreach (var tab in stack.Tabs)
                    CollectReferences(tab.Content, portals, assets);
                break;
        }
    }

    private static void ApplyPortalRemapping(Container container, IReadOnlyDictionary<string, string> remappings)
    {
        switch (container)
        {
            case FolderPortal portal:
                if (remappings.TryGetValue(portal.RootPath, out var mapped))
                {
                    portal.RootPath = mapped;
                    portal.CurrentPath = mapped;
                }
                break;
            case TabStack stack:
                foreach (var tab in stack.Tabs)
                    ApplyPortalRemapping(tab.Content, remappings);
                break;
        }
    }

    private static void WriteZipJson<T>(ZipArchive zip, string entryName, T value, JsonTypeInfo<T> typeInfo)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        JsonSerializer.Serialize(stream, value, typeInfo);
    }

    private static void WriteJsonAtomic<T>(string targetPath, T value, JsonTypeInfo<T> typeInfo)
    {
        var dir = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(dir);
        var tempPath = $"{targetPath}.tmp.{Environment.ProcessId}.{Guid.NewGuid():N}";

        using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(fs, value, typeInfo);
            fs.Flush(flushToDisk: true);
        }

        CommitTempFile(tempPath, targetPath, targetPath + ".bak");
    }

    private static void CommitTempFile(string tempPath, string targetPath, string? backupPath)
    {
        for (int attempt = 0; attempt <= RetryDelaysMs.Length; attempt++)
        {
            try
            {
                if (!File.Exists(targetPath))
                {
                    File.Move(tempPath, targetPath);
                }
                else if (backupPath is not null)
                {
                    File.Replace(tempPath, targetPath, backupPath, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, targetPath, overwrite: true);
                }
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < RetryDelaysMs.Length)
            {
                Thread.Sleep(RetryDelaysMs[attempt]);
            }
        }
    }

    private static bool TryReadJson<T>(string path, JsonTypeInfo<T> typeInfo, out T? result)
    {
        try
        {
            using var fs = File.OpenRead(path);
            result = JsonSerializer.Deserialize(fs, typeInfo);
            return result is not null;
        }
        catch
        {
            result = default;
            return false;
        }
    }
}
