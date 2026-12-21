using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Settings;

/// <summary>
/// Settings → General → Export settings: one JSON file with how Crew is set up, to keep or to bring to another PC.
/// It holds every setting except this PC's session (tabs, window spots, setup progress) and who is signed in, plus the
/// status icon picks and the Jeff key. The Jira token, Relay key and Teams sign-in stay out: they live in Windows'
/// credential vault, not in the settings.
/// </summary>
public static class SettingsExport
{
    public const int Version = 1;

    /// <summary>Left out: this PC's session and layout, setup progress, and the signed-in accounts.</summary>
    public static readonly IReadOnlyList<string> Excluded =
    [
        nameof(CrewSettings.MyAccountId), nameof(CrewSettings.MyDisplayName),
        nameof(CrewSettings.TeamsTenantId), nameof(CrewSettings.TeamsClientId), nameof(CrewSettings.TeamsAccount),
        nameof(CrewSettings.WidgetX), nameof(CrewSettings.WidgetY), nameof(CrewSettings.BottomPanelHeight),
        nameof(CrewSettings.PinnedTabs), nameof(CrewSettings.PinnedWidgets), nameof(CrewSettings.LauncherLayout), nameof(CrewSettings.OpenTabs), nameof(CrewSettings.DockedTabs), nameof(CrewSettings.SelectedTab),
        nameof(CrewSettings.OnboardedSteps), nameof(CrewSettings.OnboardingShown), nameof(CrewSettings.OnboardedVersion),
        nameof(CrewSettings.SetupAfterUpdates),
    ];

    private static readonly JsonSerializerOptions Pretty = new(SettingsStore.Json) { WriteIndented = true };

    /// <param name="statusIconsJson">status-icons.json's text, or null when there is none.</param>
    /// <param name="jeffKey">The stored Jeff key, or null.</param>
    public static string Build(CrewSettings s, string? statusIconsJson, string? jeffKey, DateTimeOffset now)
    {
        var settings = JsonSerializer.SerializeToNode(s, SettingsStore.Json)!.AsObject();
        foreach (var name in settings.Select(p => p.Key).ToList())
            if (Excluded.Contains(name, StringComparer.OrdinalIgnoreCase)) settings.Remove(name);

        var file = new JsonObject
        {
            ["crew"] = "settings",
            ["version"] = Version,
            ["exportedAt"] = now.ToString("O"),
            ["settings"] = settings,
        };
        if (statusIconsJson is not null)
        {
            try { if (JsonNode.Parse(statusIconsJson) is JsonObject icons) file["statusIcons"] = icons; }
            catch (JsonException) { } // a broken icon file isn't worth failing the export for
        }
        if (!string.IsNullOrWhiteSpace(jeffKey)) file["secrets"] = new JsonObject { ["jeffKey"] = jeffKey };
        return file.ToJsonString(Pretty);
    }

    /// <summary>The file name the save dialog suggests: crew-settings-2026-12-07.json.</summary>
    public static string FileName(DateTimeOffset now) => $"crew-settings-{now:yyyy-MM-dd}.json";
}
