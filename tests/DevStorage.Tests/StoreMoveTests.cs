using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class StoreMoveTests
{
    private static readonly IReadOnlyList<StoreMove.Store> Stores =
        StoreMove.Known(v => null, @"C:\Users\you");

    private static StoreMove.Store Tool(string name) => Stores.First(s => s.Tool == name);

    [Fact]
    public void A_big_model_store_on_C_is_suggested_for_the_internal_drive_with_room_and_the_tool_setting()
    {
        var drives = new[] { new MoveTarget(@"C:\", 5L << 30, false), new MoveTarget(@"D:\", 400L << 30, false), new MoveTarget(@"E:\", 900L << 30, true) };
        var picked = StoreMove.Suggest([(Tool("Ollama"), 40L << 30), (Tool("pip cache"), 1L << 30)], @"C:\", drives);

        var s = Assert.Single(picked);                       // the 1 GB pip cache is not worth moving
        Assert.Equal("Ollama", s.Tool);
        Assert.Equal(@"D:\", s.Target.Root);                 // never the USB drive, even with more room
        Assert.Contains(@"setx OLLAMA_MODELS ""D:\Sparewise-moved\models""", s.Steps);
    }

    [Fact]
    public void Stores_already_moved_by_their_setting_are_left_where_they_are()
    {
        var moved = StoreMove.Known(v => v == "OLLAMA_MODELS" ? @"D:\models" : null, @"C:\Users\you");
        var picked = StoreMove.Suggest([(moved.First(s => s.Tool == "Ollama"), 40L << 30)], @"C:\", [new MoveTarget(@"F:\", 400L << 30, false)]);
        Assert.Empty(picked);
    }

    [Fact]
    public void Nothing_is_suggested_when_no_internal_drive_has_room() =>
        Assert.Empty(StoreMove.Suggest([(Tool("Hugging Face"), 50L << 30)], @"C:\",
            [new MoveTarget(@"D:\", 20L << 30, false), new MoveTarget(@"E:\", 900L << 30, true)]));

    [Fact]
    public void Every_store_names_its_setting_and_steps() =>
        Assert.All(Stores, s => { Assert.NotEmpty(s.Setting); Assert.Contains(@"X:\y", s.Steps(@"X:\y")); });
}
