using DevStorage.Core.Engine;

namespace DevStorage.Tests;

public class WordingTests
{
    // The engine's own names. People never see these on their own.
    private static readonly string[] Jargon = ["hold", "held", "release", "undo window", "compress", "policy", "cold"];

    [Fact]
    public void Every_action_has_a_plain_label()
    {
        foreach (var kind in Enum.GetValues<ActionKind>())
        {
            var label = Wording.Action(kind);
            Assert.NotEqual(kind.ToString(), label);
            AssertNoJargon(label);
        }
    }

    [Fact]
    public void Set_aside_states_the_days_and_that_the_space_is_not_back_at_once()
    {
        var text = Wording.SetAsideExplained;

        Assert.Contains($"{(int)Core.Cleanup.UndoWindow.DefaultRetention.TotalDays} days", text);
        Assert.Contains(Wording.BinName, text);
        Assert.Contains($"when the {Wording.BinName} is emptied", text);
        AssertNoJargon(text);
    }

    [Fact]
    public void Shrink_says_nothing_is_deleted()
    {
        Assert.Contains("Nothing is deleted", Wording.ShrinkExplained);
        AssertNoJargon(Wording.ShrinkExplained);
    }

    private static void AssertNoJargon(string text)
    {
        foreach (var word in Jargon)
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
    }
}
