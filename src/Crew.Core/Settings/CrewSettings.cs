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
    public List<string> LocalProviders { get; set; } = ["claude-ollama-laptop"];
    public bool StartWithWindows { get; set; } = true;
    public string? MyAccountId { get; set; }

    public int EffectivePollSeconds => Math.Max(30, PollSeconds);

    public string IssueUrl(string key) => $"{JiraBaseUrl.TrimEnd('/')}/browse/{key}";
}
