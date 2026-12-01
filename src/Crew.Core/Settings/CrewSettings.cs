namespace Crew.Core.Settings;

public record TeamMember(string AccountId, string DisplayName);

/// <summary>One column of the activity table: its id, width in pixels, and whether it is shown.</summary>
public record FeedColumn(string Id, double Width, bool Visible);

public class CrewSettings
{
    public string JiraBaseUrl { get; set; } = "https://example.atlassian.net";
    public string JiraEmail { get; set; } = "";
    public List<string> ProjectKeys { get; set; } = ["PROJ"];
    public List<TeamMember> Team { get; set; } = [];
    public List<string> InProgressStatuses { get; set; } = ["In Progress"];
    public int PollSeconds { get; set; } = 60;
    public int StaleDays { get; set; } = 3;
    public bool AlertOnMyChanges { get; set; }
    public bool DailyBrief { get; set; } = true;
    public TimeOnly DailyBriefAt { get; set; } = new(9, 0);

    /// <summary>Pinned Relay provider. Null together with <see cref="AiModel"/> means the Auto route.</summary>
    public string? AiProvider { get; set; }
    public string? AiModel { get; set; }
    public bool AiFallbackToAuto { get; set; } = true;

    /// <summary>
    /// Models to try in order (any model, paid included). Empty = the single pinned model above, or Auto.
    /// A failing model is locked or disabled by ModelHealth and the next one is used.
    /// </summary>
    public List<Ai.ModelRef> AiChain { get; set; } = [];

    /// <summary>The order actually tried: the chain (or the pinned model / Auto), then Auto if fallback is on.</summary>
    public IReadOnlyList<Ai.ModelRef> EffectiveChain()
    {
        var list = AiChain.Count > 0 ? AiChain.ToList()
            : AiProvider is not null ? [new Ai.ModelRef(AiProvider, AiModel)]
            : [new Ai.ModelRef(null, null)];
        if (AiFallbackToAuto && !list.Any(m => m.IsAuto)) list.Add(new Ai.ModelRef(null, null));
        return list.DistinctBy(m => m.Id).ToList();
    }
    public List<string> LocalProviders { get; set; } = ["claude-ollama-laptop"];
    public bool StartWithWindows { get; set; } = true;
    public string? MyAccountId { get; set; }

    /// <summary>Local HTTP API on 127.0.0.1 for other programs on this PC.</summary>
    public bool ApiEnabled { get; set; } = true;
    public int ApiPort { get; set; } = 4792;

    /// <summary>Colour theme: System (Glance when dark), Glance, Slate, Midnight, Graphite, Light or Paper.</summary>
    public string Theme { get; set; } = "System";

    /// <summary>Glance tile (widget mode) opacity in percent, 20–100.</summary>
    public int WidgetOpacity { get; set; } = 40;

    /// <summary>Glance tile corner: BottomRight, BottomLeft, TopRight, TopLeft, or Custom (dragged to WidgetX/WidgetY).</summary>
    public string WidgetCorner { get; set; } = "BottomRight";
    public int? WidgetX { get; set; }
    public int? WidgetY { get; set; }

    /// <summary>Board view "Assigned to me": only the open issues assigned to the signed-in user.</summary>
    public bool BoardMineOnly { get; set; }

    /// <summary>Board view for one team member (account id). Null = everyone. Ignored while <see cref="BoardMineOnly"/>.</summary>
    public string? BoardMember { get; set; }

    /// <summary>Board status filter (Board.BoardFilter keys). Null = the default for the view.</summary>
    public string? BoardStatus { get; set; }

    /// <summary>Board issue-type filter (type name). Null = all types.</summary>
    public string? BoardType { get; set; }

    /// <summary>Local git repo folders. Crew reads branches and commits that name an issue key, so the AI can see what is merged.</summary>
    public List<string> GitRepos { get; set; } = [];

    /// <summary>Activity table columns in display order. Resized and toggled from the table header.</summary>
    public List<FeedColumn> FeedColumns { get; set; } = DefaultFeedColumns();

    public static List<FeedColumn> DefaultFeedColumns() =>
    [
        new("When", 60, true),
        new("Issue", 44, true),
        new("Person", 120, true),
        new("Change", 170, true),
        new("By", 100, true),
        new("Summary", 240, false),
    ];

    /// <summary>The saved columns, minus unknown ids, plus any known column missing from the file (hidden).</summary>
    public List<FeedColumn> EffectiveFeedColumns()
    {
        var defaults = DefaultFeedColumns();
        var list = (FeedColumns ?? []).Where(c => defaults.Any(d => d.Id == c.Id)).DistinctBy(c => c.Id).ToList();
        list.AddRange(defaults.Where(d => !list.Any(c => c.Id == d.Id)).Select(d => d with { Visible = false }));
        if (!list.Any(c => c.Visible)) return defaults;
        return list;
    }

    public int EffectivePollSeconds => Math.Max(30, PollSeconds);

    public string IssueUrl(string key) => $"{JiraBaseUrl.TrimEnd('/')}/browse/{key}";
}
