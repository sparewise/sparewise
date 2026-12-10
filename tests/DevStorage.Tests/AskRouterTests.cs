using DevStorage.Core.Engine;

namespace DevStorage.Tests;

public sealed class AskRouterTests
{
    [Theory]
    [InlineData("Why is my drive full?", AskTopic.WhyFull)]
    [InlineData("Why is my PC so slow?", AskTopic.Slow)]
    [InlineData("how to make my laptop faster", AskTopic.Slow)]
    [InlineData("what is using my memory", AskTopic.Slow)]
    [InlineData("Which programs take the most space?", AskTopic.Apps)]
    [InlineData("change startup apps", AskTopic.Apps)]
    [InlineData("where did my space go", AskTopic.WhyFull)]
    [InlineData("How can I free up 20 GB?", AskTopic.FreeSpace)]
    [InlineData("what can I safely delete", AskTopic.FreeSpace)]
    [InlineData("Are my photos backed up?", AskTopic.Backup)]
    [InlineData("show me the biggest files", AskTopic.Biggest)]
    [InlineData("which apps should I uninstall", AskTopic.Apps)]
    [InlineData("how big are my Ollama models", AskTopic.AiModels)]
    [InlineData("old iPhone backup taking space", AskTopic.PhoneBackups)]
    [InlineData("is storage sense on?", AskTopic.StorageSense)]
    [InlineData("Why won't Windows update?", AskTopic.WindowsUpdate)]
    [InlineData("windows update failed 0x80070070", AskTopic.WindowsUpdate)]
    [InlineData("why is docker so big", AskTopic.Containers)]
    [InlineData("my WSL ext4.vhdx keeps growing", AskTopic.Containers)]
    [InlineData("hello", AskTopic.Unknown)]
    [InlineData("   ", AskTopic.Unknown)]
    public void Questions_are_matched_to_what_the_app_can_answer(string question, AskTopic topic)
    {
        Assert.Equal(topic, AskRouter.Route(question).Topic);
    }

    [Theory]
    [InlineData(@"What is C:\Windows\WinSxS?", @"C:\Windows\WinSxS")]
    [InlineData(@"can I delete C:\Users\pat\AppData\Local\Temp", @"C:\Users\pat\AppData\Local\Temp")]
    [InlineData(@"what's using space in D:\", @"D:\")]
    public void A_folder_in_the_question_wins_and_is_extracted(string question, string path)
    {
        var r = AskRouter.Route(question);
        Assert.Equal(AskTopic.WhatIsFolder, r.Topic);
        Assert.Equal(path, r.Path);
    }

    [Fact]
    public void Translated_keyword_lists_route_other_languages()
    {
        (AskTopic, string)[] spanish = [(AskTopic.Backup, "copia de seguridad,respaldo"), (AskTopic.WhyFull, "por qué,lleno")];

        Assert.Equal(AskTopic.Backup, AskRouter.Route("¿Tengo copia de seguridad de mis fotos?", spanish).Topic);
        Assert.Equal(AskTopic.WhyFull, AskRouter.Route("¿Por qué está lleno mi disco?", spanish).Topic);
    }
}
