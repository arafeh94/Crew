using Crew.Core.Board;

namespace Crew.App.Views;

/// <summary>Icons shared by every status and issue-type choice, so the same thing always has the same icon.</summary>
public static class Glyphs
{
    /// <summary>The board's status filters.</summary>
    public static string BoardStatus(string status) => status switch
    {
        BoardFilter.Working => "",    // play
        BoardFilter.ToDo => "",       // clock
        BoardFilter.InProgress => "", // sync
        BoardFilter.Open => "",       // list
        BoardFilter.Done => "",       // completed
        _ => "",
    };

    /// <summary>A Jira status, by its category when known (new / indeterminate / done), else by its name.</summary>
    public static string Status(string name, string? category = null)
    {
        var n = name.ToLowerInvariant();
        if (category?.ToLowerInvariant() is "done" || n.Contains("done") || n.Contains("closed") || n.Contains("resolved")) return "";
        if (n.Contains("review") || n.Contains("qa") || n.Contains("test")) return ""; // eye
        if (n.Contains("block") || n.Contains("hold")) return ""; // pause
        if (n.Contains("progress") || category?.ToLowerInvariant() is "indeterminate") return "";
        if (category?.ToLowerInvariant() is "new" || n.Contains("to do") || n.Contains("todo") || n.Contains("open") || n.Contains("backlog")) return "";
        return ""; // forward
    }

    /// <summary>A Jira issue type.</summary>
    public static string Type(string type) => type.ToLowerInvariant() switch
    {
        "" => "",                       // all types
        "bug" => "",
        "epic" => "",                   // layers (lightning is the AI icon)
        "story" => "",                  // book
        "task" => "",                   // checklist
        "subtask" or "sub-task" => "",  // check mark
        _ => "",                        // page
    };
}
