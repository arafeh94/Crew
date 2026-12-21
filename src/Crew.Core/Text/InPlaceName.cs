namespace Crew.Core.Text;

/// <summary>
/// Renaming in place, where a row's name turns into a box (the Git tab's Files, Pull Requests' saved filters): the part
/// of the name picked when the box opens, and what a typed name comes to.
/// </summary>
public static class InPlaceName
{
    /// <summary>
    /// The part picked at first: a file's name before its extension ("main" of main.py, "archive.tar" of
    /// archive.tar.gz), so typing replaces the name and keeps the type. The whole name for a folder
    /// (<paramref name="keepExtension"/> false), a name with no extension, or one that starts with its only dot (.env).
    /// </summary>
    public static (int Start, int Length) Pick(string name, bool keepExtension)
    {
        var dot = keepExtension ? name.LastIndexOf('.') : -1;
        return (0, dot > 0 ? dot : name.Length);
    }

    /// <summary>
    /// The name to rename to (trimmed), or null to leave the name as it was: nothing typed, or the same name. A change of
    /// case only (readme.md → README.md) is a new name.
    /// </summary>
    public static string? Typed(string was, string typed)
    {
        var name = typed.Trim();
        return name.Length == 0 || name.Equals(was, StringComparison.Ordinal) ? null : name;
    }
}
