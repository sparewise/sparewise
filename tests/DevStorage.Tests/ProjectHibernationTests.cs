using System.IO.Compression;
using DevStorage.Core.Analysis;
using DevStorage.Core.Engine;
using Xunit;

namespace DevStorage.Tests;

public sealed class ProjectHibernationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hibernate-" + Guid.NewGuid().ToString("N"));
    private string Project => Path.Combine(_root, "shop");
    private string Archives => Path.Combine(_root, "archives");

    public ProjectHibernationTests()
    {
        Write("package.json", "{\"name\":\"shop\"}");
        Write("package-lock.json", "{}");
        Write("src/index.js", "console.log('hi')");
        Write(".git/HEAD", "ref: refs/heads/main");
        Write("node_modules/lodash/index.js", new string('x', 5000));
        Write("src/__pycache__/a.pyc", "cached");
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(Project, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void Packs_the_project_without_what_rebuilds_and_verifies_it()
    {
        var result = ProjectHibernation.Hibernate(Project, Archives);

        Assert.Null(result.Error);
        Assert.Equal(4, result.Files);
        Assert.Contains(result.LeftOut, l => l.EndsWith("node_modules"));
        Assert.Contains(result.LeftOut, l => l.EndsWith("__pycache__"));
        using (var zip = ZipFile.OpenRead(result.Archive))
        {
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Assert.Contains("src/index.js", names);
            Assert.Contains(".git/HEAD", names);
            Assert.DoesNotContain(names, n => n.StartsWith("node_modules"));
        }
        Assert.Null(ProjectHibernation.Verify(result.Archive, Project));
        Assert.Equal("Yes", Verdict(result.Archive));
    }

    [Fact]
    public void A_change_after_packing_keeps_the_project()
    {
        var result = ProjectHibernation.Hibernate(Project, Archives);
        Write("src/index.js", "console.log('changed')");
        Assert.NotNull(ProjectHibernation.Verify(result.Archive, Project));
        Assert.Equal("No", Verdict(result.Archive));
        Write("src/index.js", "console.log('hi')");
        Write("src/new.js", "new file");
        Assert.Contains("not in the archive", ProjectHibernation.Verify(result.Archive, Project));
    }

    [Fact]
    public void Restores_where_asked_and_never_over_an_existing_folder()
    {
        var result = ProjectHibernation.Hibernate(Project, Archives);
        var target = Path.Combine(_root, "restored");

        var (folder, rebuild, error) = ProjectHibernation.Restore(result.Archive, target);

        Assert.Null(error);
        Assert.Equal("console.log('hi')", File.ReadAllText(Path.Combine(folder!, "src", "index.js")));
        Assert.Equal(["npm install"], rebuild);
        Assert.False(File.Exists(Path.Combine(folder!, ProjectHibernation.ManifestName)));
        Assert.NotNull(ProjectHibernation.Restore(result.Archive, Project).Error);   // the original is still there
    }

    [Fact]
    public void The_archive_is_never_kept_inside_the_project() =>
        Assert.NotNull(ProjectHibernation.Hibernate(Project, Path.Combine(Project, "backup")).Error);

    [Fact]
    public void Crc_matches_what_zip_stores()
    {
        var result = ProjectHibernation.Hibernate(Project, Archives);
        using var zip = ZipFile.OpenRead(result.Archive);
        Assert.Equal(zip.GetEntry("src/index.js")!.Crc32, ProjectHibernation.Crc(Path.Combine(Project, "src", "index.js")));
    }

    private string Verdict(string archive) =>
        RemovalRules.Default.Check(Removals.HibernatedOriginalAt(Project, archive, 1), DateTime.UtcNow)!.CanDelete ? "Yes" : "No";
}
