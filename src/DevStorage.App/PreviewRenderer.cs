using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DevStorage.App.ViewModels;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace DevStorage.App;

/// <summary>
/// Design review without taking over the screen: with DEVSTORAGE_PREVIEW_DIR set,
/// the window opens off-screen and unfocused, optionally scans
/// (DEVSTORAGE_PREVIEW_SCAN=1), saves a picture of each section to that folder,
/// and closes. Used for reviewing the look; never on in normal use.
/// </summary>
public static class PreviewRenderer
{
    public static string? Folder => Environment.GetEnvironmentVariable("DEVSTORAGE_PREVIEW_DIR") is { Length: > 0 } d ? d : null;

    public static void Prepare(Window window)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -30000;
        window.Top = -30000;
        // DEVSTORAGE_PREVIEW_SIZE=WIDTHxHEIGHT renders other sizes, to check layouts that wrap.
        var size = Environment.GetEnvironmentVariable("DEVSTORAGE_PREVIEW_SIZE")?.Split('x');
        window.Width = size is [var w, _] && double.TryParse(w, out var pw) ? pw : 1280;
        window.Height = size is [_, var h] && double.TryParse(h, out var ph) ? ph : 860;
        window.Loaded += async (_, _) => await RunAsync(window);
    }

    private static async Task RunAsync(Window window)
    {
        var folder = Folder!;
        Directory.CreateDirectory(folder);
        var vm = (MainViewModel)window.DataContext;

        await Task.Delay(1500);
        if (Environment.GetEnvironmentVariable("DEVSTORAGE_PREVIEW_SCAN") == "1")
        {
            await vm.SmartScanCommand.ExecuteAsync(null);
            await vm.CheckComebackCommand.ExecuteAsync(null);
            await vm.PlanFreeTargetCommand.ExecuteAsync(null);   // plans only: nothing is cleared
        }

        // DEVSTORAGE_PREVIEW_RESULT=1 shows a sample result card, as after a clean-up, without clearing anything.
        if (Environment.GetEnvironmentVariable("DEVSTORAGE_PREVIEW_RESULT") == "1")
            vm.ShowSampleResultForPreview();

        // DEVSTORAGE_PREVIEW_DETAILED=1 shows the developer buttons too.
        if (Environment.GetEnvironmentVariable("DEVSTORAGE_PREVIEW_DETAILED") == "1") vm.IsDetailed = true;

        // DEVSTORAGE_PREVIEW_MAP=<folder> maps that folder (use a generated one), opens its largest
        // subfolder and lists its largest files, so the map's trail, Up button and filters are pictured.
        if (Environment.GetEnvironmentVariable("DEVSTORAGE_PREVIEW_MAP") is { Length: > 0 } mapFolder && Directory.Exists(mapFolder))
        {
            vm.Navigate(AppSection.DriveMap);
            if (!vm.MapDrives.Contains(mapFolder)) vm.MapDrives.Add(mapFolder);
            vm.SelectedMapDrive = mapFolder;
            await vm.MapDriveCommand.ExecuteAsync(null);
            if (vm.DriveRows.FirstOrDefault()?.Folder is { } biggest) vm.OpenMapFolderCommand.Execute(biggest);
            await Task.Delay(500);
            Save(window, Path.Combine(folder, "8-DriveMap-mapped.png"));
            await vm.FindLargeFilesHereCommand.ExecuteAsync(null);
            await Task.Delay(500);
            Save(window, Path.Combine(folder, "9-DriveMap-largest-files.png"));

            // File types and a search over the whole mapped folder, both read only.
            vm.OpenMapFolderCommand.Execute(vm.DriveTrail.First());
            await vm.ShowFileTypesCommand.ExecuteAsync(null);
            vm.FileSearchText = ">100MB old:3mo";
            await vm.SearchFilesCommand.ExecuteAsync(null);
            await Task.Delay(500);
            Save(window, Path.Combine(folder, "10-DriveMap-types-and-search.png"));
        }

        foreach (var section in Enum.GetValues<AppSection>())
        {
            vm.Navigate(section);
            await Task.Delay(900);   // fades and layout settle
            // A page that loads itself (Windows extras checks on opening) is pictured once it has finished.
            for (var waited = 0; waited < 20_000 && (vm.IsCheckingSystem || vm.IsScanning || vm.IsListingApps); waited += 250) await Task.Delay(250);
            await Task.Delay(300);
            Save(window, Path.Combine(folder, $"{(int)section}-{section}.png"));

            // DEVSTORAGE_PREVIEW_SCROLL=1 also pictures the rest of the page, one screenful at a time.
            if (Environment.GetEnvironmentVariable("DEVSTORAGE_PREVIEW_SCROLL") == "1" && PageScroller(window) is { } page)
                for (var part = 2; part <= 8 && page.VerticalOffset < page.ScrollableHeight; part++)
                {
                    page.ScrollToVerticalOffset(page.VerticalOffset + page.ViewportHeight * 0.9);
                    await Task.Delay(400);
                    Save(window, Path.Combine(folder, $"{(int)section}-{section}-{part}.png"));
                }
        }

        window.Close();
    }

    /// <summary>The visible page's own scroll area: the tallest scroll viewer on screen that can scroll.</summary>
    private static System.Windows.Controls.ScrollViewer? PageScroller(DependencyObject root)
    {
        System.Windows.Controls.ScrollViewer? best = null;
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is UIElement { IsVisible: false }) continue;
            if (node is System.Windows.Controls.ScrollViewer s && s.ScrollableHeight > 0 && s.ActualHeight > 150 && (best is null || s.ActualHeight > best.ActualHeight))
                best = s;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) pending.Push(VisualTreeHelper.GetChild(node, i));
        }
        return best;
    }

    private static void Save(Window window, string path)
    {
        var content = (FrameworkElement)window.Content;
        var width = (int)Math.Max(1, content.ActualWidth);
        var height = (int)Math.Max(1, content.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);

        // The window's own backdrop (Mica) is drawn by Windows, not WPF; paint the
        // theme's background underneath so the picture matches what people see.
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            // A right-to-left window is mirrored by the window itself; drawn on its own, its content
            // comes out reversed, so it is flipped back to what a person sees.
            if (window.FlowDirection == System.Windows.FlowDirection.RightToLeft)
                dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, width, 0));
            var background = window.TryFindResource("ApplicationBackgroundBrush") as Brush ?? Brushes.Black;
            dc.DrawRectangle(background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, width, height));
        }
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
