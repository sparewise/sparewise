using System.Xml.Linq;

namespace DevStorage.Tests;

/// <summary>
/// The Microsoft Store package must write to the real %LocalAppData%\DevStorage, like the installer build: with
/// Windows' file-system virtualization, set-aside items, scan history and the policy would live in a private package
/// folder, and the window and the command line could disagree about what is set aside. Store certification (23 Oct 2026)
/// refused virtualization turned off package-wide, so the manifest excludes exactly that folder and Windows' own
/// StartupApproved key, nothing else, and declares the capability that lets the exclusions apply.
/// </summary>
public sealed class StoreManifestTests
{
    private static readonly XNamespace Foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
    private static readonly XNamespace Desktop6 = "http://schemas.microsoft.com/appx/manifest/desktop/windows10/6";
    private static readonly XNamespace Virtualization = "http://schemas.microsoft.com/appx/manifest/virtualization/windows10";
    private static readonly XNamespace Rescap = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";

    private static XDocument Manifest()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            var candidate = Path.Combine(folder.FullName, "packaging", "msix", "AppxManifest.template.xml");
            if (File.Exists(candidate)) return XDocument.Load(candidate);
            folder = folder.Parent;
        }
        throw new FileNotFoundException("AppxManifest.template.xml");
    }

    [Fact]
    public void The_store_package_excludes_only_its_own_data_folder_and_the_startup_switch_from_virtualization()
    {
        var manifest = Manifest();
        var properties = manifest.Root!.Element(Foundation + "Properties")!;

        // Never package-wide again: that is what certification refused.
        Assert.Null(properties.Element(Desktop6 + "FileSystemWriteVirtualization"));
        Assert.Null(properties.Element(Desktop6 + "RegistryWriteVirtualization"));

        var folders = properties.Descendants(Virtualization + "ExcludedDirectory").Select(e => e.Value).ToList();
        Assert.Equal([@"$(KnownFolder:LocalAppData)\DevStorage"], folders);
        var keys = properties.Descendants(Virtualization + "ExcludedKey").Select(e => e.Value).ToList();
        Assert.Equal([@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved"], keys);

        var capabilities = manifest.Root.Element(Foundation + "Capabilities")!.Elements(Rescap + "Capability")
            .Select(c => c.Attribute("Name")?.Value).ToList();
        Assert.Contains("unvirtualizedResources", capabilities);
        Assert.Contains("runFullTrust", capabilities);

        // Older Windows builds that do not know the virtualization namespace must still install the package.
        Assert.Contains("virtualization", manifest.Root.Attribute("IgnorableNamespaces")!.Value.Split(' '));
    }
}
