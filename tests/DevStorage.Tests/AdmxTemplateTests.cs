using System.Xml.Linq;
using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>
/// The Group Policy template in packaging/enterprise names exactly the registry values the engine
/// reads, under the key it reads them from, and every string and presentation it refers to exists
/// in the English ADML. A template that set a value nobody read would manage nothing.
/// </summary>
public sealed class AdmxTemplateTests
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions";

    private static string Enterprise(params string[] parts)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            var candidate = Path.Combine([folder.FullName, "packaging", "enterprise", .. parts]);
            if (File.Exists(candidate)) return candidate;
            folder = folder.Parent;
        }
        throw new FileNotFoundException(string.Join("/", parts));
    }

    [Fact]
    public void Every_policy_writes_a_value_the_engine_reads_under_the_policy_key()
    {
        var admx = XDocument.Load(Enterprise("Sparewise.admx"));
        var policies = admx.Descendants(Ns + "policy").ToList();
        Assert.Equal(11, policies.Count);

        var engineValues = new HashSet<string>
        {
            ManagedPolicy.AllowUnattendedReversibleValue, ManagedPolicy.MaxUnattendedGbValue, ManagedPolicy.AutopilotFloorGbValue,
            ManagedPolicy.UnattendedActionsValue, ManagedPolicy.AutomaticUpdatesValue, ManagedPolicy.UndoRetentionDaysValue,
            ManagedPolicy.UndoMaxGbValue, ManagedPolicy.DisableAgentChangesValue, ManagedPolicy.FleetAlertFreeBelowGbValue,
            ManagedPolicy.FleetAlertDaysUntilFullBelowValue
        };
        var written = new HashSet<string>();
        foreach (var p in policies)
        {
            Assert.Equal("Both", (string?)p.Attribute("class"));
            Assert.Equal(RegistryPolicySource.PolicySubKey, (string?)p.Attribute("key"));
            if (p.Attribute("valueName") is { } v) written.Add(v.Value);
            foreach (var e in p.Elements(Ns + "elements").Elements())
            {
                if (e.Attribute("valueName") is { } ev) written.Add(ev.Value);
                if (e.Name == Ns + "list")
                {
                    Assert.Equal(RegistryPolicySource.PolicySubKey + "\\" + ManagedPolicy.ExcludedPathsKey, (string?)e.Attribute("key"));
                    written.Add(ManagedPolicy.ExcludedPathsKey);
                }
            }
        }
        engineValues.Add(ManagedPolicy.ExcludedPathsKey);
        Assert.Equal(engineValues.OrderBy(x => x), written.OrderBy(x => x));
    }

    [Fact]
    public void Every_string_and_presentation_the_template_uses_exists_in_English()
    {
        var admx = File.ReadAllText(Enterprise("Sparewise.admx"));
        var adml = XDocument.Load(Enterprise("en-US", "Sparewise.adml"));
        var strings = adml.Descendants(Ns + "string").Select(s => (string)s.Attribute("id")!).ToHashSet();
        var presentations = adml.Descendants(Ns + "presentation").Select(s => (string)s.Attribute("id")!).ToHashSet();

        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(admx, @"\$\(string\.([A-Za-z0-9_]+)\)"))
            Assert.Contains(m.Groups[1].Value, strings);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(admx, @"\$\(presentation\.([A-Za-z0-9_]+)\)"))
            Assert.Contains(m.Groups[1].Value, presentations);

        // Every presentation control refers to an element the template declares.
        var elementIds = XDocument.Parse(admx).Descendants(Ns + "elements").Elements().Select(e => (string)e.Attribute("id")!).ToHashSet();
        foreach (var control in adml.Descendants(Ns + "presentation").Elements())
            Assert.Contains((string)control.Attribute("refId")!, elementIds);

        // The action names the explanation lists are the ones the engine knows.
        var explain = adml.Descendants(Ns + "string").First(s => (string?)s.Attribute("id") == "UnattendedActions_Explain").Value;
        foreach (var kind in Enum.GetValues<SystemActionKind>())
            Assert.Contains(SystemActions.Code(kind), explain);
    }
}
