using System.Text;
using System.Text.Json;

namespace Crew.Core.Widgets;

public record ContextUser(string? AccountId, string? Name, string SiteUrl);

/// <param name="State">in, out or break.</param>
public record ContextClock(string State, DateTimeOffset? Since, double TodayHours);

/// <param name="Month">yyyy-MM.</param>
public record ContextHours(string Month, double Hours);

public record ContextFilter(string? Member, string? Group, string? Status, string? Type, bool MineOnly, bool Unassigned, string? Search);

public record ContextBoard(ContextFilter Filter, IReadOnlyList<ContextIssue> Issues);

public record ContextIssue(string Key, string Summary, string Status, string? Assignee, string? Priority, string? Type, string Url);

public record ContextMember(string AccountId, string Name, IReadOnlyList<ContextIssue> InProgress);

/// <summary>A custom status filter from Settings → Jira: a name for a set of Jira statuses.</summary>
public record ContextStatusFilter(string Name, IReadOnlyList<string> Statuses);

public record ContextNotification(long Id, string Title, string Text, string? IssueKey, DateTimeOffset At);

/// <param name="Colors">Palette entries by property name (Page, Text1, AccentHover, …) → #rrggbb.</param>
public record ContextTheme(string Name, bool Dark, IReadOnlyDictionary<string, string> Colors);

/// <param name="State">normal, maximized, minimized or compact.</param>
public record ContextWindow(double Width, double Height, string State);

/// <summary>What <c>crew.context()</c> returns. WIDGET.md (<see cref="WidgetPrompt.Reference"/>) documents it for agents.</summary>
public record WidgetContext(
    ContextUser User,
    ContextClock? Clock,
    ContextHours? WorkHours,
    ContextBoard Board,
    ContextIssue? FocusedIssue,
    IReadOnlyList<ContextMember> Team,
    JsonElement? Actions,
    IReadOnlyList<ContextNotification> Notifications,
    IReadOnlyList<string> Repos,
    ContextTheme Theme,
    ContextWindow Window,
    IReadOnlyList<ContextStatusFilter>? StatusFilters = null)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Serialize(WidgetContext c) => JsonSerializer.Serialize(c, Json);

    /// <summary>":root{--crew-page:#…;…}": one variable per palette entry, lower-kebab (AccentHover → --crew-accent-hover).</summary>
    public static string CssVariables(ContextTheme t)
    {
        var sb = new StringBuilder(":root{");
        sb.Append("color-scheme:").Append(t.Dark ? "dark" : "light").Append(';');
        foreach (var (name, value) in t.Colors) sb.Append("--crew-").Append(Kebab(name)).Append(':').Append(value).Append(';');
        return sb.Append('}').ToString();
    }

    private static string Kebab(string name)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0) sb.Append('-');
            sb.Append(char.ToLowerInvariant(name[i]));
        }
        return sb.ToString();
    }
}
