using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Compression;
using DevStorage.Core.Engine;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.Tests;

/// <summary>
/// The window's "Free space now" flow through the engine. Folders are in a
/// sandbox, and compression itself is faked (real compression is covered by
/// the compressor tests), so nothing outside the sandbox is touched.
/// </summary>
public sealed class CompressionPanelTests
{
    private sealed class FakeScanner(params ScanResult[] results) : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>(results);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class FakeConfirmation(bool answer) : IConfirmation
    {
        public int Calls { get; private set; }
        public bool Confirm(string title, string message) { Calls++; return answer; }
    }

    private static ScanResult Cold(string id, string path) => new()
    {
        LocationId = id,
        DisplayName = id,
        Category = ArtifactCategory.IdeCache,
        ResolvedPath = path,
        Exists = true,
        SizeBytes = 10_000,
        FileCount = 10,
        LastWriteUtc = DateTime.UtcNow.AddDays(-120)     // unused for four months
    };

    private sealed class Rig : IDisposable
    {
        public SandboxDirectory Sandbox { get; } = new();
        public List<string> Compressed { get; } = [];
        public List<string> Decompressed { get; } = [];

        public MainViewModel Vm(bool confirm, string folder) => new(
            new FakeScanner(Cold("vscode-extensions", folder)),
            new SqliteSnapshotStore(Path.Combine(Sandbox.Root, "h.db")),
            new FakeClipboard(), null, null, null, new FakeConfirmation(confirm))
        {
            CompressionEstimator = _ => 0.5,
            ExecutorFactory = verdict => new Executor(
                new UndoWindow(Path.Combine(Sandbox.Root, "undo")),
                verdict,
                Path.Combine(Sandbox.Root, "audit.jsonl"),
                compressor: p => { Compressed.Add(p); return new CompressionResult(true, 10_000, 5_000, null); },
                decompressor: p => { Decompressed.Add(p); return new CompressionResult(true, 5_000, 10_000, null); })
        };

        public void Dispose() => Sandbox.Dispose();
    }

    [Fact]
    public async Task Finding_compressible_folders_proposes_cold_ones_and_changes_nothing()
    {
        using var rig = new Rig();
        var folder = rig.Sandbox.CreateDirectory("extensions");
        var vm = rig.Vm(confirm: true, folder);

        await vm.ScanCommand.ExecuteAsync(null);
        await vm.FindCompressibleCommand.ExecuteAsync(null);

        Assert.True(vm.HasCompressPlan);
        Assert.Single(vm.CompressSteps);
        Assert.Contains("Nothing is deleted", vm.CompressSummary);
        Assert.Empty(rig.Compressed);
    }

    [Fact]
    public async Task Compress_after_confirmation_then_undo_decompresses()
    {
        using var rig = new Rig();
        var folder = rig.Sandbox.CreateDirectory("extensions");
        var vm = rig.Vm(confirm: true, folder);

        await vm.ScanCommand.ExecuteAsync(null);
        await vm.FindCompressibleCommand.ExecuteAsync(null);
        await vm.CompressFoldersCommand.ExecuteAsync(null);

        Assert.Equal([folder], rig.Compressed);
        Assert.True(vm.CanUndoCompression);
        Assert.True(Directory.Exists(folder));
        Assert.True(vm.IsFreeSpaceSection);
        Assert.StartsWith("Shrank 1 folder(s)", vm.ResultMessage);
        Assert.DoesNotContain("To undo", vm.ResultMessage);

        await vm.UndoCompressionCommand.ExecuteAsync(null);

        Assert.Equal([folder], rig.Decompressed);
        Assert.False(vm.CanUndoCompression);
    }

    [Fact]
    public async Task Declining_the_confirmation_compresses_nothing()
    {
        using var rig = new Rig();
        var folder = rig.Sandbox.CreateDirectory("extensions");
        var vm = rig.Vm(confirm: false, folder);

        await vm.ScanCommand.ExecuteAsync(null);
        await vm.FindCompressibleCommand.ExecuteAsync(null);
        await vm.CompressFoldersCommand.ExecuteAsync(null);

        Assert.Empty(rig.Compressed);
        Assert.False(vm.CanUndoCompression);
        Assert.False(vm.HasResultMessage);
    }
}
