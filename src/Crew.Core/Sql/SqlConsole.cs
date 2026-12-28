namespace Crew.Core.Sql;

/// <summary>What the Database panel's query box runs, and the databases it offers to add.</summary>
public static class SqlConsole
{
    /// <summary>How many rows a click on a table reads.</summary>
    public const int FirstRows = 500;

    /// <summary>A table's first rows, by its key when it has one.</summary>
    public static string FirstRowsOf(SqlEngine engine, SqlTable table) =>
        SqlBrowse.SelectSql(engine, table.Schema, table.Name, [.. (table.Detail ?? []).Where(c => c.Key).Select(c => c.Name)], desc: false, null, FirstRows - 1, 0);

    /// <summary>
    /// What Run takes of the box: the selection, else the statement at the cursor, else (the cursor isn't known) all of
    /// it; and what that's called.
    /// </summary>
    public static (IReadOnlyList<SqlStatement> Statements, string What) Pick(string text, SqlEngine engine, int start, int end, int cursor)
    {
        if (start >= 0 && end > start) return (SqlScript.SplitPart(text, engine, start, end), "the selection");
        var all = SqlScript.Split(text, engine);
        if (cursor < 0 || all.Count < 2) return (all, "the query");
        return (SqlScript.At(text, engine, cursor) is { } one ? [one] : [], "the statement at the cursor");
    }

    /// <summary>The databases the project's files name that aren't saved yet, each once.</summary>
    public static IReadOnlyList<FoundConnection> NotSaved(IEnumerable<FoundConnection> found, IReadOnlyList<SqlConnectionInfo> saved)
    {
        var left = new List<FoundConnection>();
        foreach (var f in found)
            if (!saved.Any(s => s.SameAs(f.Connection)) && !left.Any(o => o.Connection.SameAs(f.Connection))) left.Add(f);
        return left;
    }

    /// <summary>A name no saved connection has: "shop", else "shop (2)".</summary>
    public static string FreeName(IEnumerable<SqlConnectionInfo> saved, string wanted)
    {
        var taken = saved.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(wanted)) return wanted;
        for (var n = 2; ; n++)
            if (!taken.Contains($"{wanted} ({n})")) return $"{wanted} ({n})";
    }
}
