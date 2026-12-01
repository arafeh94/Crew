namespace Crew.Core.Settings;

public record TeamMember(string AccountId, string DisplayName);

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

    public int EffectivePollSeconds => Math.Max(30, PollSeconds);

    public string IssueUrl(string key) => $"{JiraBaseUrl.TrimEnd('/')}/browse/{key}";
}
