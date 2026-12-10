using System.Text.Json;
using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>
/// The Ask box on realistic questions: casual wording, typos and several languages. Measured 2026-10-07 at 82%
/// before word-start matching, typo tolerance and named folders; it must stay at 95% or better.
/// </summary>
public sealed class AskQualityTests
{
    private static readonly (string Lang, string Question, AskTopic Want)[] Cases =
    [
        ("en", "why is my c drive full", AskTopic.WhyFull),
        ("en", "where did all my space go??", AskTopic.WhyFull),
        ("en", "my storage keeps filling up", AskTopic.WhyFull),
        ("en", "what is eating my disk space", AskTopic.WhyFull),
        ("en", "c drive almost full what do i do", AskTopic.WhyFull),
        ("en", "why does my laptop say low disk space", AskTopic.WhyFull),
        ("en", "disk is red in file explorer", AskTopic.WhyFull),
        ("en", "hard drive filled up overnight", AskTopic.WhyFull),
        ("en", "what takes up so much room on my pc", AskTopic.WhyFull),
        ("en", "no space left on device", AskTopic.WhyFull),
        ("en", "how do i free up space", AskTopic.FreeSpace),
        ("en", "clean my pc", AskTopic.FreeSpace),
        ("en", "make room for a game", AskTopic.FreeSpace),
        ("en", "delete junk files", AskTopic.FreeSpace),
        ("en", "how much can i free", AskTopic.FreeSpace),
        ("en", "i need 20gb for windows update", AskTopic.WindowsUpdate),
        ("en", "get rid of temp files", AskTopic.FreeSpace),
        ("en", "clear cache", AskTopic.FreeSpace),
        ("en", "why is my pc so slow", AskTopic.Slow),
        ("en", "laptop is really laggy", AskTopic.Slow),
        ("en", "computer freezes a lot", AskTopic.Slow),
        ("en", "how to speed up my computer", AskTopic.Slow),
        ("en", "pc takes forever to start", AskTopic.Slow),
        ("en", "everything is sluggish", AskTopic.Slow),
        ("en", "my ram is always full", AskTopic.Slow),
        ("en", "high memory usage", AskTopic.Slow),
        ("en", "computer runs slowly", AskTopic.Slow),
        ("en", "apps take ages to open", AskTopic.Slow),
        ("en", "are my photos backed up", AskTopic.Backup),
        ("en", "is onedrive saving my files", AskTopic.Backup),
        ("en", "will i lose my documents", AskTopic.Backup),
        ("en", "do i have a backup", AskTopic.Backup),
        ("en", "which programs are biggest", AskTopic.Apps),
        ("en", "uninstall apps i dont use", AskTopic.Apps),
        ("en", "what starts with windows", AskTopic.Apps),
        ("en", "remove old software", AskTopic.Apps),
        ("en", "find big files", AskTopic.Biggest),
        ("en", "show largest videos", AskTopic.Biggest),
        ("en", "find duplicate photos", AskTopic.Biggest),
        ("en", "what are my biggest files", AskTopic.Biggest),
        ("en", "how big are my ollama models", AskTopic.AiModels),
        ("en", "delete old llm models", AskTopic.AiModels),
        ("en", "hugging face cache is huge", AskTopic.AiModels),
        ("en", "docker is using too much space", AskTopic.Containers),
        ("en", "wsl disk too big", AskTopic.Containers),
        ("en", "shrink vhdx", AskTopic.Containers),
        ("en", "old iphone backups", AskTopic.PhoneBackups),
        ("en", "itunes backup taking space", AskTopic.PhoneBackups),
        ("en", "windows update failed not enough space", AskTopic.WindowsUpdate),
        ("en", "cant install update", AskTopic.WindowsUpdate),
        ("en", "error 0x80070070", AskTopic.WindowsUpdate),
        ("en", "turn on storage sense", AskTopic.StorageSense),
        ("en", "clean automatically every week", AskTopic.StorageSense),
        ("en", "what is C:\\Windows\\WinSxS", AskTopic.WhatIsFolder),
        ("en", "can i delete C:\\hiberfil.sys", AskTopic.WhatIsFolder),
        ("en", "what is winsxs folder", AskTopic.WhatIsFolder),
        ("en", "can i delete the windows.old folder", AskTopic.WhatIsFolder),
        ("en", "is node_modules safe to delete", AskTopic.WhatIsFolder),
        ("en", "why is my driev full", AskTopic.WhyFull),
        ("en", "pc is very slwo", AskTopic.Slow),
        ("en", "free up spcae", AskTopic.FreeSpace),
        ("en", "unistall programs", AskTopic.Apps),
        ("es", "¿por qué mi disco está lleno?", AskTopic.WhyFull),
        ("es", "mi pc está muy lento", AskTopic.Slow),
        ("es", "liberar espacio", AskTopic.FreeSpace),
        ("es", "¿tengo copia de seguridad?", AskTopic.Backup),
        ("fr", "pourquoi mon disque est plein", AskTopic.WhyFull),
        ("fr", "mon pc est lent", AskTopic.Slow),
        ("fr", "libérer de l'espace", AskTopic.FreeSpace),
        ("fr", "désinstaller des programmes", AskTopic.Apps),
        ("de", "warum ist meine festplatte voll", AskTopic.WhyFull),
        ("de", "mein pc ist langsam", AskTopic.Slow),
        ("de", "speicherplatz freigeben", AskTopic.FreeSpace),
        ("de", "große dateien finden", AskTopic.Biggest),
        ("hi", "मेरी ड्राइव भरी क्यों है", AskTopic.WhyFull),
        ("hi", "मेरा पीसी धीमा है", AskTopic.Slow),
        ("hi", "जगह खाली करें", AskTopic.FreeSpace),
        ("pt-BR", "por que meu disco está cheio", AskTopic.WhyFull),
        ("pt-BR", "meu pc está lento", AskTopic.Slow),
        ("pt-BR", "liberar espaço", AskTopic.FreeSpace),
        ("ja", "ドライブがいっぱいなのはなぜ", AskTopic.WhyFull),
        ("ja", "パソコンが遅い", AskTopic.Slow),
        ("ja", "空き容量を増やしたい", AskTopic.FreeSpace),
        ("zh-Hans", "为什么我的磁盘满了", AskTopic.WhyFull),
        ("zh-Hans", "电脑很慢", AskTopic.Slow),
        ("zh-Hans", "释放空间", AskTopic.FreeSpace),
        ("ru", "почему диск заполнен", AskTopic.WhyFull),
        ("ru", "компьютер тормозит", AskTopic.Slow),
        ("ru", "освободить место", AskTopic.FreeSpace),
        ("ta", "என் டிரைவ் ஏன் நிரம்பியுள்ளது", AskTopic.WhyFull),
        ("ta", "கணினி மெதுவாக உள்ளது", AskTopic.Slow),
    ];

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src", "DevStorage.App", "Localization"))) d = d.Parent;
        return d?.FullName ?? "";
    }

    private static IEnumerable<(AskTopic, string)> Lists(string lang, string root)
    {
        if (lang == "en") return AskRouter.English;
        var file = Path.Combine(root, "src", "DevStorage.App", "Localization", lang + ".json");
        var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!;
        return AskRouter.English.Select(k => (k.Topic, k.Keywords + "," + map.GetValueOrDefault(k.Keywords, "")));
    }

    [Fact]
    public void Realistic_questions_reach_the_right_answer()
    {
        var root = Root();
        if (root.Length == 0) return;   // sources not alongside the test binaries
        var misses = Cases.Where(c => AskRouter.Route(c.Question, Lists(c.Lang, root)).Topic != c.Want)
            .Select(c => $"{c.Lang} '{c.Question}' -> {AskRouter.Route(c.Question, Lists(c.Lang, root)).Topic} (want {c.Want})").ToList();
        var right = Cases.Length - misses.Count;
        Assert.True(right * 100 >= Cases.Length * 95, $"{right}/{Cases.Length} right. Misses: " + string.Join(" | ", misses));
    }

    [Theory]
    [InlineData("which programs take space", AskTopic.Apps)]     // "ram" must not match inside "programs"
    [InlineData("change startup apps", AskTopic.Apps)]          // "hang" must not match inside "change"
    [InlineData("my ram is full", AskTopic.Slow)]
    public void Keywords_start_a_word(string q, AskTopic want) => Assert.Equal(want, AskRouter.Route(q).Topic);
}
