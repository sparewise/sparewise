using System.Windows.Media.Imaging;
using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class ResultCardTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class SaveTo(string? path) : IFileSaver
    {
        public string? Suggested;
        public string? PickSavePath(string suggestedName) { Suggested = suggestedName; return path; }
    }

    /// <summary>WPF drawing needs a single-threaded apartment, like the window's own thread.</summary>
    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }

    [Fact]
    public void The_picture_is_a_real_png_of_the_sharing_size()
    {
        OnSta(() =>
        {
            var png = ResultCardImage.RenderPng("Moved 12.4 GB from 3 locations to the Recycle Bin.", "Everything stayed on my PC.");

            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
            var decoded = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Assert.Equal(ResultCardImage.Width, decoded.PixelWidth);
            Assert.Equal(ResultCardImage.Height, decoded.PixelHeight);
            if (Environment.GetEnvironmentVariable("DEVSTORAGE_CARD_PREVIEW") is { Length: > 0 } preview) File.WriteAllBytes(preview, png);
        });
    }

    [Fact]
    public void The_picture_can_carry_the_drive_bar()
    {
        OnSta(() =>
        {
            const long GB = 1024L * 1024 * 1024;
            var png = ResultCardImage.RenderPng("You freed 25.7 GB, about 6,400 photos or 72 minutes of 4K video.", "Cleaned safely. Everything stayed on my PC.",
                new ResultCardImage.DriveBar(932 * GB, 389 * GB, 26 * GB, "Before: 58% full  ·  after emptying the Recycle Bin: 55% full"));
            var decoded = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Assert.Equal(ResultCardImage.Width, decoded.PixelWidth);
            if (Environment.GetEnvironmentVariable("DEVSTORAGE_CARD_PREVIEW") is { Length: > 0 } preview) File.WriteAllBytes(preview, png);
        });
    }

    [Fact]
    public void Saving_writes_the_picture_where_the_person_chose_and_nowhere_else()
    {
        using var s = new SandboxDirectory();
        var target = Path.Combine(s.Root, "result.png");

        OnSta(() =>
        {
            var saver = new SaveTo(target);
            var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), fileSaver: saver);
            vm.GetType().GetProperty("ResultMessage")!.SetValue(vm, "Shrank 4 folder(s).");

            vm.SaveResultCardCommand.Execute(null);

            Assert.Equal("freed-space.png", saver.Suggested);
        });

        Assert.True(File.Exists(target));
        Assert.Equal([target], Directory.GetFiles(s.Root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Cancelling_the_save_writes_nothing()
    {
        using var s = new SandboxDirectory();
        OnSta(() =>
        {
            var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), fileSaver: new SaveTo(null));
            vm.GetType().GetProperty("ResultMessage")!.SetValue(vm, "Shrank 4 folder(s).");
            vm.SaveResultCardCommand.Execute(null);
        });

        Assert.Empty(Directory.GetFiles(s.Root, "*", SearchOption.AllDirectories));
    }
}
