namespace DevStorage.Core.Engine;

/// <summary>
/// The words people see for what the engine does. The code, the commands and
/// the JSON keep their exact names (hold, release, compress, plan, apply), so
/// scripts and agents never break; a person reads these instead.
///
/// Written for someone who has never used a command line: a student, a
/// parent, a video editor. One idea per sentence, no internal terms.
/// </summary>
public static class Wording
{
    /// <summary>
    /// Turns an English sentence (a format with {0} values) into what a person
    /// reads. The window passes its translator; everything else uses <see cref="English"/>.
    /// Sentences go through it as literals, so the window's tests can find and
    /// require a translation for each one.
    /// </summary>
    public delegate string Say(string format, params object?[] args);

    /// <summary>The sentence as written, with its values filled in.</summary>
    public static string English(string format, params object?[] args) =>
        args.Length == 0 ? format : string.Format(System.Globalization.CultureInfo.CurrentCulture, format, args);

    /// <summary>What the bin is called on this system.</summary>
    public static string BinName => OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";

    /// <summary>A short label for a step, such as "Set aside" or "Shrink".</summary>
    public static string Action(ActionKind kind) => kind switch
    {
        ActionKind.Hold => "Set aside",
        ActionKind.Recycle => "To " + BinName,
        ActionKind.Compress => "Shrink",
        _ => kind.ToString()
    };

    /// <summary>What "set aside" means, in one line.</summary>
    public static string SetAsideExplained =>
        $"Set aside = moved out of the way for {(int)Cleanup.UndoWindow.DefaultRetention.TotalDays} days, so undo can put it back. " +
        $"Then it moves on to the {BinName}. The space comes back when the {BinName} is emptied, or at once if you delete it for good.";

    /// <summary>What "shrink" means, in one line.</summary>
    public const string ShrinkExplained =
        "Shrink = Windows stores the files in less space, like a zip file, but they stay where they are and open as normal. " +
        "Nothing is deleted. Undo puts them back to full size.";

    /// <summary>The word a person types to delete set-aside items for good.</summary>
    public const string DeleteForGoodWord = "DELETE";
}
