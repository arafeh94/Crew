using System.Globalization;
using System.Text.Json;

namespace Crew.Core.Widgets;

/// <summary>A command a widget asks to run in a Terminal tab (crew.terminal.run), as the user is shown it.</summary>
/// <param name="Folder">The full path it starts in.</param>
/// <param name="Id">The widget's terminal to run it in again, or null for a new one.</param>
/// <param name="Show">Go to the terminal's tab (else the widget stays in front).</param>
public sealed record WidgetCommand(string Command, string Folder, string? Title, string? Id, bool Show)
{
    public const int MostChars = 2000;

    /// <summary>What a yes is remembered for: the folder and the command, exactly (neither can hold a line break).</summary>
    public string Key => Folder + "\n" + Command;

    /// <summary>
    /// Reads the call's arguments. Refuses what the permission prompt couldn't show as it is: line breaks, control and
    /// invisible characters (which could reorder or hide part of the text), and very long commands.
    /// </summary>
    public static WidgetCommand Read(JsonElement args, string home)
    {
        var command = args.GetArrayLength() > 0 && args[0].ValueKind == JsonValueKind.String ? args[0].GetString()!.Trim() : "";
        var options = args.GetArrayLength() > 1 && args[1].ValueKind == JsonValueKind.Object ? args[1] : default;
        string? Text(string name) => options.ValueKind == JsonValueKind.Object && options.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim() is { Length: > 0 } s ? s : null;

        if (command.Length == 0) throw new ArgumentException("terminal.run needs a command");
        if (command.Length > MostChars) throw new ArgumentException($"terminal.run takes a command of at most {MostChars} characters");
        var folder = Text("folder") ?? home;
        if (Hidden(command) || Hidden(folder)) throw new ArgumentException("terminal.run takes one line of plain text: no line breaks or invisible characters");
        if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException("terminal.run's folder is a full path");
        var title = Text("title");
        if (title is not null && Hidden(title)) title = null;
        if (title is { Length: > 40 }) title = title[..40].TrimEnd();
        var show = options.ValueKind == JsonValueKind.Object && options.TryGetProperty("show", out var sh) && sh.ValueKind == JsonValueKind.True;
        return new WidgetCommand(command, folder, title, Text("id"), show);
    }

    private static bool Hidden(string s) => s.EnumerateRunes().Any(r => System.Text.Rune.GetUnicodeCategory(r) is
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned);
}
