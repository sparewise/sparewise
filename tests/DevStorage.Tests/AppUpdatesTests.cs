using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>winget's table, written here in its own layout; winget itself is never run.</summary>
public sealed class AppUpdatesTests
{
    private const string Table =
        "   - \r   \\ \r\r\n" +
        "Name                                   Id                            Version         Available\r\n" +
        "--------------------------------------------------------------------------------------------------\r\n" +
        "Notepad++ (64-bit x64)                 Notepad++.Notepad++           8.7.9           8.9.8.1\r\n" +
        "Microsoft Visual C++ v14 Redist (x64)  Microsoft.VCRedist.2015+.x64  14.50.35719.0   14.51.36247.0\r\n" +
        "Zoom Workplace                         Zoom.Zoom.EXE                 7.1.9 (48550)   7.2.1 (48556)\r\n" +
        "3 upgrades available.\r\n" +
        "\r\n" +
        "The following packages have an upgrade available, but require explicit targeting for upgrade:\r\n" +
        "Name      Id          Version  Available\r\n" +
        "-----------------------------------------\r\n" +
        "Pinned    Some.Pinned 1.0      2.0\r\n";

    [Fact]
    public void The_table_is_read_by_its_header_columns_and_stops_at_the_count()
    {
        var updates = AppUpdates.Parse(Table);

        Assert.Equal(["Notepad++ (64-bit x64)", "Microsoft Visual C++ v14 Redist (x64)", "Zoom Workplace"], updates.Select(u => u.Name));
        Assert.Equal(("Notepad++.Notepad++", "8.7.9", "8.9.8.1"), (updates[0].Id, updates[0].Version, updates[0].Available));
        Assert.Equal(("Microsoft.VCRedist.2015+.x64", "14.50.35719.0", "14.51.36247.0"), (updates[1].Id, updates[1].Version, updates[1].Available));
        Assert.Equal(("Zoom.Zoom.EXE", "7.1.9 (48550)", "7.2.1 (48556)"), (updates[2].Id, updates[2].Version, updates[2].Available));
        Assert.DoesNotContain(updates, u => u.Id == "Some.Pinned");
    }

    [Fact]
    public void A_table_in_another_display_language_is_read_by_its_layout()
    {
        // winget writes its titles in the Windows display language; here German, with a two-word title.
        const string german =
            "Name                     ID                      Version   Verfügbar   Quelle\r\n" +
            "----------------------------------------------------------------------------\r\n" +
            "Notepad++ (64-bit x64)   Notepad++.Notepad++     8.7.9     8.9.8.1     winget\r\n" +
            "Zoom Workplace           Zoom.Zoom.EXE           7.1.9     7.2.1       winget\r\n" +
            "2 Aktualisierungen verfügbar.\r\n";
        const string twoWordTitle =
            "Nombre           Id                  Versión  Versión nueva\r\n" +
            "--------------------------------------------------------\r\n" +
            "Notepad++        Notepad++.Notepad++ 8.7.9    8.9.8.1\r\n";

        var de = AppUpdates.Parse(german);
        Assert.Equal(["Notepad++.Notepad++", "Zoom.Zoom.EXE"], de.Select(u => u.Id));
        Assert.Equal(("8.7.9", "8.9.8.1"), (de[0].Version, de[0].Available));

        var es = Assert.Single(AppUpdates.Parse(twoWordTitle));
        Assert.Equal(("Notepad++.Notepad++", "8.7.9", "8.9.8.1"), (es.Id, es.Version, es.Available));
    }

    [Fact]
    public void Nothing_to_update_or_unreadable_output_gives_an_empty_list() =>
        Assert.Empty(AppUpdates.Parse("No installed package found matching input criteria.\r\n"));

    [Theory]
    [InlineData("Notepad++.Notepad++", true)]
    [InlineData("Microsoft.VCRedist.2015+.x64", true)]
    [InlineData("Evil.App --override \"x\"", false)]
    [InlineData("a;calc", false)]
    [InlineData("", false)]
    public void Only_plain_winget_ids_are_ever_passed_on(string id, bool safe) => Assert.Equal(safe, AppUpdates.IsSafeId(id));

    [Fact]
    public async Task Listing_and_updating_use_only_the_community_source_and_the_exact_id()
    {
        var calls = new List<IReadOnlyList<string>>();
        AppUpdates.Runner fake = (args, _, _) => { calls.Add(args); return Task.FromResult<WingetResult?>(new WingetResult(0, Table)); };

        var listed = await AppUpdates.ListAsync(fake);
        await AppUpdates.UpdateAsync("Zoom.Zoom.EXE", acceptLicense: false, fake);
        await AppUpdates.UpdateAsync("Zoom.Zoom.EXE", acceptLicense: true, fake);
        var refused = await AppUpdates.UpdateAsync("x & del", acceptLicense: true, fake);

        Assert.Equal(3, listed!.Count);
        Assert.Null(refused);
        Assert.Equal(3, calls.Count);
        Assert.Equal(["upgrade", "--source", "winget", "--disable-interactivity"], calls[0]);
        Assert.Equal(["upgrade", "--id", "Zoom.Zoom.EXE", "--exact", "--source", "winget", "--silent", "--disable-interactivity"], calls[1]);
        Assert.Equal("--accept-package-agreements", calls[2][^1]);
        Assert.DoesNotContain(calls, c => c.Contains("--accept-source-agreements"));
    }

    [Fact]
    public async Task A_failed_listing_is_null_not_an_empty_list() =>
        Assert.Null(await AppUpdates.ListAsync((_, _, _) => Task.FromResult<WingetResult?>(new WingetResult(-1978335212, "agreements"))));
}
