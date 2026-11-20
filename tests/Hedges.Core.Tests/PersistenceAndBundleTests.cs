using System.Text.Json;
using Hedges.Core.Domain;
using Hedges.Core.Persistence;
using Xunit;

namespace Hedges.Core.Tests;

public sealed class PersistenceAndBundleTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"hedges-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void AotJson_RoundTripsPolymorphicContainersAndPreservesUnknownFutureWidgetType()
    {
        // Out-of-order "$type" AND an unknown v2 "$type": "widget" (NFR-030, Arch 04 §1.2).
        const string futureJson = """
        {
          "id": "11111111-1111-1111-1111-111111111111",
          "title": "Sticky Note Widget",
          "widgetPayload": { "markdown": "Remember milk" },
          "$type": "widget"
        }
        """;

        var deserialized = JsonSerializer.Deserialize(futureJson, HedgesJsonContext.Default.Container);
        var placeholder = Assert.IsType<UnknownContainerPlaceholder>(deserialized);
        Assert.Equal("widget", placeholder.TypeDiscriminator);
        Assert.Equal("Sticky Note Widget", placeholder.Title);

        // Re-serializing preserves raw future payload intact!
        var reserialized = JsonSerializer.Serialize<Container>(placeholder, HedgesJsonContext.Default.Container);
        Assert.Contains("Remember milk", reserialized);
        Assert.Contains("\"widget\"", reserialized);
    }

    [Fact]
    public void AtomicFileStore_RecoversFromCorruptPrimaryUsingBackupAndPrunesAutoSnapshots()
    {
        var store = new AtomicFileStore(_tempRoot);
        var ws1 = Workspace.CreateDefault();
        ws1.Layouts[0].Name = "Known Good Layout";
        store.SaveWorkspace(ws1);

        // Second save creates workspace.json.bak containing ws1.
        ws1.Layouts[0].Name = "Second Layout";
        store.SaveWorkspace(ws1);

        // Corrupt primary workspace.json.
        File.WriteAllText(store.WorkspacePath, "{ NOT VALID JSON");

        var loaded = store.LoadWorkspaceOrDefault();
        Assert.True(loaded.RecoveredFromBackup);
        Assert.NotNull(loaded.CorruptFileArchivePath);
        Assert.Equal("Known Good Layout", loaded.Workspace.Layouts[0].Name);

        // Verify FR-103 snapshot pruning: 25 auto snapshots + 1 manual + 1 pre-install -> keeps 20 auto + 2 protected.
        var now = new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
        store.SaveSnapshot(new LayoutSnapshot { Label = "PreInstall", Source = SnapshotSource.PreInstallNative, CapturedAtUtc = now.AddDays(-90), LayoutCopy = ws1.Layouts[0] });
        store.SaveSnapshot(new LayoutSnapshot { Label = "Manual", Source = SnapshotSource.Manual, CapturedAtUtc = now.AddDays(-90), LayoutCopy = ws1.Layouts[0] });

        for (int i = 0; i < 25; i++)
        {
            store.SaveSnapshot(new LayoutSnapshot
            {
                Label = $"Auto {i}",
                Source = SnapshotSource.AutoScheduled,
                CapturedAtUtc = now.AddHours(-i),
                LayoutCopy = ws1.Layouts[0]
            });
        }

        int pruned = store.PruneAutomaticSnapshots(maxCount: 20, maxAgeDays: 30, nowUtc: now);
        Assert.Equal(5, pruned);
        Assert.True(File.Exists(Path.Combine(store.SnapshotsDirectory, "pre-install-native.json")));
        Assert.Single(Directory.GetFiles(store.SnapshotsDirectory, "manual-*.json"));
        Assert.Equal(20, Directory.GetFiles(store.SnapshotsDirectory, "auto-*.json").Length);
    }

    [Fact]
    public void PortableBundle_ExportsAssetsAndRemapsMissingPortalPathsOnImport()
    {
        var sourceStore = new AtomicFileStore(Path.Combine(_tempRoot, "pc1"));
        sourceStore.EnsureDirectoriesAndSweepTempFiles();

        // Seed a custom container background image asset (FR-069).
        var assetPath = Path.Combine(sourceStore.AssetsDirectory, "bg-custom.png");
        File.WriteAllBytes(assetPath, [0x89, 0x50, 0x4E, 0x47]);

        var ws = Workspace.CreateDefault();
        var portal = new FolderPortal
        {
            Title = "Projects",
            RootPath = @"D:\OldPC\Projects",
            StyleOverride = new StyleOverride
            {
                CornerRadiusPx = 16,
                BackgroundImage = new BackgroundImageConfig("bg-custom.png", BackgroundFillMode.Fill, 0.4f)
            }
        };
        ws.Layouts[0].Pages[0].Containers.Add(portal);

        var bundlePath = Path.Combine(_tempRoot, "migration.hedges.zip");
        sourceStore.ExportPortableBundle(ws, bundlePath, "0.1.0", DateTimeOffset.UtcNow);

        var targetStore = new AtomicFileStore(Path.Combine(_tempRoot, "pc2"));
        var inspection = AtomicFileStore.InspectPortableBundle(bundlePath, dir => false);
        Assert.Single(inspection.MissingPortalPaths);
        Assert.Equal(@"D:\OldPC\Projects", inspection.MissingPortalPaths[0]);
        Assert.Single(inspection.Manifest.BundledAssetFiles);

        var imported = targetStore.ImportPortableBundle(bundlePath, new Dictionary<string, string>
        {
            [@"D:\OldPC\Projects"] = @"C:\NewPC\Projects"
        });

        var importedPortal = Assert.IsType<FolderPortal>(imported.Layouts[0].Pages[0].Containers[0]);
        Assert.Equal(@"C:\NewPC\Projects", importedPortal.RootPath);
        Assert.Equal(16, importedPortal.StyleOverride!.CornerRadiusPx);
        Assert.True(File.Exists(Path.Combine(targetStore.AssetsDirectory, "bg-custom.png")));
    }

    [Fact]
    public void TabStack_DetachingToOneTabUnwrapsToStandaloneLeaf()
    {
        var hedge = new HedgeGroup { Title = "Apps" };
        var portal = new FolderPortal { Title = "Downloads", RootPath = @"C:\Users\Test\Downloads" };
        var stack = new TabStack { Title = "Workspace" };
        stack.MergeLeaf(hedge);
        stack.MergeLeaf(portal);

        var tabToDetach = stack.Tabs[1].TabId;
        var remaining = stack.DetachTab(tabToDetach, out var detached);

        Assert.Same(portal, detached);
        Assert.Same(hedge, remaining);
    }
}
