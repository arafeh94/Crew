using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

public sealed partial class SettingsPage
{
    /// <summary>
    /// Settings → General → About: the installed version and, when GitHub has newer commits, Update. It looks again
    /// (git fetch) each time the page opens, and on Check now. When this clone can't take the update (another branch,
    /// local changes), Update shows in outline and a click says why.
    /// </summary>
    private SettingRow AboutRow(Button setup)
    {
        var update = CrewButton(Updates.Glyph, "Update", primary: true);
        var blocked = CrewButton(Updates.Glyph, "Update");
        var check = CrewButton("\uE72C", "Check now");
        update.Click += (_, _) =>
        {
            if (Updates.Run() is { } why) Toast(update, why, error: true);
        };
        blocked.Click += (_, _) => Toast(blocked, "Can't update: " + (Updates.Status?.Blocker ?? "unknown reason"));
        var row = SRow("Crew", null, update, blocked, check, setup);

        void Show()
        {
            row.Label.Text = "Crew " + (App.Version() ?? "(not installed)");
            var s = Updates.Status;
            row.Help.Text = Updates.Source is null && !Updates.FromRelease ? ""
                : Updates.Error is not null ? "Couldn't look for updates"
                : s is null ? "Looking for updates…"
                : s.Behind == 0 ? "Up to date"
                : s.Version is { } newer ? $"Version {newer} is out"
                : $"{s.Behind} new change{(s.Behind == 1 ? "" : "s")} on GitHub";
            row.Help.Visibility = row.Help.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            var any = s is { Behind: > 0 } && Updates.Error is null;
            update.Visibility = any && s!.Blocker is null ? Visibility.Visible : Visibility.Collapsed;
            blocked.Visibility = any && s!.Blocker is not null ? Visibility.Visible : Visibility.Collapsed;
            check.Visibility = Updates.Source is null && !Updates.FromRelease ? Visibility.Collapsed : Visibility.Visible;
        }
        void Changed() => row.Root.DispatcherQueue?.TryEnqueue(Show);
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false;
            try { await Updates.CheckAsync(); }
            finally { check.IsEnabled = true; Show(); }
        };

        row.Root.Loaded += (_, _) =>
        {
            Updates.Changed += Changed;
            Show();
            _ = Updates.CheckAsync();
        };
        row.Root.Unloaded += (_, _) => Updates.Changed -= Changed;
        Show();
        return row;
    }
}
