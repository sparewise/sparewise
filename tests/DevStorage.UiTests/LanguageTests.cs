using FlaUI.Core;
using FlaUI.UIA3;

namespace DevStorage.UiTests;

/// <summary>The real window, opened in Spanish, shows its fixed text translated.</summary>
public sealed class LanguageTests
{
    [Fact]
    public void The_window_opens_in_the_chosen_language()
    {
        var data = Path.Combine(Path.GetTempPath(), "ds-lang-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);

        var start = new System.Diagnostics.ProcessStartInfo(AppFixture.ResolveExecutable()) { UseShellExecute = false };
        start.Environment["DEVSTORAGE_DATA_DIR"] = data;
        Directory.CreateDirectory(data); File.WriteAllText(Path.Combine(data, "first-check-started"), "");   // no first-launch scan in tests
        start.Environment["DEVSTORAGE_LANG"] = "es";
        using var automation = new UIA3Automation();
        using var app = Application.Launch(start);

        try
        {
            var window = AppFixture.Retry(
                () => app.GetAllTopLevelWindows(automation)
                    .FirstOrDefault(w => w.FindFirstDescendant(cf => cf.ByAutomationId("SectionNavigation")) is not null),
                TimeSpan.FromSeconds(90))!;

            var scan = window.FindFirstDescendant(cf => cf.ByAutomationId("SmartScanButton"))
                       ?? throw new InvalidOperationException("Smart Scan button not found.");
            Assert.True(AppFixture.WaitUntil(() => scan.Name.Contains("Análisis inteligente", StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
                $"Smart Scan button reads \"{scan.Name}\"");
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Configuración")));
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Mapa del disco")));
        }
        finally
        {
            app.Close();
            Thread.Sleep(500);
            try { Directory.Delete(data, recursive: true); } catch (IOException) { }
        }
    }
}
