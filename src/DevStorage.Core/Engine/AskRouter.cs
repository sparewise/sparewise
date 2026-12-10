using System.Text.RegularExpressions;

namespace DevStorage.Core.Engine;

/// <summary>What a plain-language question is about.</summary>
public enum AskTopic
{
    Unknown,
    WhatIsFolder,
    WhyFull,
    FreeSpace,
    Backup,
    Biggest,
    Apps,
    AiModels,
    PhoneBackups,
    StorageSense,
    WindowsUpdate,
    Containers,
    Slow
}

/// <summary>The topic a question is about, and the folder it names, if any.</summary>
public sealed record AskRoute(AskTopic Topic, string? Path);

/// <summary>
/// "Ask about my drive": a typed question matched to one of the things the app
/// can answer from its own read-only checks. Matching is by rules (a folder path,
/// then keywords, the most specific topic first), so the answer is predictable,
/// works offline in every language (the keyword lists are translated), and no
/// question ever leaves the PC. The router only picks a topic; it never decides
/// anything about a file, and nothing it leads to deletes without the usual
/// confirmations.
/// </summary>
public static class AskRouter
{
    /// <summary>English keywords per topic, most specific first. The window passes translated lists too.</summary>
    public static readonly IReadOnlyList<(AskTopic Topic, string Keywords)> English =
    [
        (AskTopic.PhoneBackups, "iphone,ipad,phone backup,itunes,apple devices"),
        (AskTopic.StorageSense, "storage sense,automatic cleanup,clean automatically"),
        (AskTopic.WindowsUpdate, "windows update,update failed,can't update,cannot update,won't update,not updating,0x80070070"),
        (AskTopic.Containers, "docker,wsl,vhdx,virtual disk,virtual machine,container"),
        (AskTopic.Slow, "slow,faster,speed up,laggy,freez,hangs,memory,sluggish"),
        (AskTopic.AiModels, "ai model,ollama,hugging face,lm studio,models,llm"),
        (AskTopic.Backup, "backup,back up,backed up,onedrive,file history,lose my"),
        (AskTopic.Apps, "uninstall,apps,programs,installed,startup"),
        (AskTopic.Biggest, "biggest,largest,large files,big files,duplicates,photos"),
        (AskTopic.WhyFull, "why,full,filling,grow,grew,where did,what is using,what takes"),
        (AskTopic.FreeSpace, "free up,free space,make room,clean,clear,delete,remove,how much")
    ];

    // A Windows path: C:\..., or a folder under the profile written as %UserProfile%\... is not expected from people.
    private static readonly Regex PathPattern = new(@"[A-Za-z]:\\[^""<>|?*\r\n]*", RegexOptions.Compiled);

    /// <summary>
    /// More English ways to say the same things, matched after the translated lists. Kept apart so the
    /// translated keyword lists (and their 18 translations) stay as they are.
    /// </summary>
    public static readonly IReadOnlyList<(AskTopic Topic, string Keywords)> MoreEnglish =
    [
        (AskTopic.WindowsUpdate, "install update,installing update,updates fail,update error"),
        (AskTopic.Slow, "ram,hangs,hanging,forever,takes ages,take ages,lagging,boot slow,slow boot"),
        (AskTopic.Apps, "software,starts with windows,start with windows,startup apps"),
        (AskTopic.WhyFull, "is red,turned red,gone red,eating,eats,filled,no space,low disk,low on space,out of space,running out,space left,storage full,disk full"),
        (AskTopic.FreeSpace, "get rid of,temp files,junk,cleanup,clean up"),
    ];

    /// <summary>Well-known Windows folders people name without a path ("can I delete windows.old?").</summary>
    public static readonly IReadOnlyList<(string Name, string Path)> NamedFolders =
    [
        ("winsxs", @"C:\Windows\WinSxS"), ("windows.old", @"C:\Windows.old"), ("hiberfil", @"C:\hiberfil.sys"),
        ("pagefile", @"C:\pagefile.sys"), ("softwaredistribution", @"C:\Windows\SoftwareDistribution"),
        ("system volume information", @"C:\System Volume Information"), ("$recycle.bin", @"C:\$Recycle.Bin"),
        ("installer folder", @"C:\Windows\Installer"), ("driverstore", @"C:\Windows\System32\DriverStore"),
    ];

    public static AskRoute Route(string question, IEnumerable<(AskTopic Topic, string Keywords)>? keywords = null)
    {
        if (string.IsNullOrWhiteSpace(question)) return new(AskTopic.Unknown, null);

        // A folder named in the question is the strongest signal: "what is C:\Windows\WinSxS?", "can I delete C:\...".
        if (PathPattern.Match(question) is { Success: true } m)
            return new(AskTopic.WhatIsFolder, m.Value.Trim().TrimEnd('.', '?', '!', ',', ';', ':').TrimEnd('\\') is { Length: > 0 } p
                ? (p.EndsWith(':') ? p + "\\" : p)
                : null);

        var q = " " + Regex.Replace(question.ToLowerInvariant(), @"\s+", " ") + " ";
        foreach (var (name, path) in NamedFolders)
            if (q.Contains(name, StringComparison.Ordinal)) return new(AskTopic.WhatIsFolder, path);

        // The extra English phrasings join their own topic, so the topics' priority order still decides.
        var lists = (keywords ?? English)
            .Select(k => (k.Topic, Keywords: k.Keywords + "," + string.Join(",", MoreEnglish.Where(m => m.Topic == k.Topic).Select(m => m.Keywords))))
            .ToList();
        // First as written, then allowing one slip of the keyboard in longer words ("slwo", "driev").
        foreach (var typo in new[] { false, true })
        foreach (var (topic, list) in lists)
        foreach (var word in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Matches(q, word.ToLowerInvariant(), typo))
                return new(topic, null);

        return new(AskTopic.Unknown, null);
    }

    /// <summary>
    /// A keyword in Latin script must start a word ("ram" is not in "program", "hang" not in "change") but may
    /// continue ("slow" finds "slowly"). Other scripts (Chinese, Japanese, Hindi...) have no word gaps, so they
    /// match anywhere. With <paramref name="typo"/>, a single-word keyword of 4+ letters also matches a word one
    /// letter-swap, -change, -add or -drop away.
    /// </summary>
    internal static bool Matches(string q, string word, bool typo)
    {
        if (word.Length == 0) return false;
        var latin = word.All(c => c < 0x250);
        if (!typo)
        {
            if (!latin) return q.Contains(word, StringComparison.Ordinal);
            for (var i = q.IndexOf(word, StringComparison.Ordinal); i >= 0; i = q.IndexOf(word, i + 1, StringComparison.Ordinal))
                if (i == 0 || !char.IsLetterOrDigit(q[i - 1])) return true;
            return false;
        }
        if (!latin || word.Length < 4 || word.Contains(' ')) return false;
        foreach (var token in q.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = token.Trim('?', '!', '.', ',', ';', ':', '"', '\'');
            if (Math.Abs(t.Length - word.Length) <= 1 && OneEditAway(t, word)) return true;
        }
        return false;
    }

    /// <summary>Equal, or one change, insertion, deletion or swap of neighbours apart.</summary>
    internal static bool OneEditAway(string a, string b)
    {
        if (a == b) return true;
        if (a.Length == b.Length)
        {
            var diff = Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]).ToList();
            return diff.Count == 1 || (diff.Count == 2 && diff[1] == diff[0] + 1 && a[diff[0]] == b[diff[1]] && a[diff[1]] == b[diff[0]]);
        }
        var (s, l) = a.Length < b.Length ? (a, b) : (b, a);
        for (int i = 0, j = 0, skips = 0; i < s.Length; j++)
        {
            if (s[i] == l[j]) { i++; continue; }
            if (++skips > 1) return false;
        }
        return true;
    }
}
