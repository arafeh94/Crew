using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

public sealed partial class SettingsPage
{
    /// <summary>
    /// Settings → General → About: the installed version and, when the place it came from (GitHub or My Apps) has a newer one,
    /// Update. It looks again each time the page opens, and on Check now. Update always installs GitHub's version,
    /// whatever the clone holds.
    /// </summary>
    private SettingRow AboutRow(Button setup)
    {
        var update = CrewButton(Updates.Glyph, "Update", primary: true);
        var check = CrewButton("\uE72C", "Check now");
        update.Click += (_, _) =>
        {
            if (Updates.Run() is { } why) Toast(update, why, error: true);
        };
        var row = SRow("Crew", null, update, check, setup);

        void Show()
        {
            row.Label.Text = "Crew " + (App.Version() ?? "(not installed)");
            var s = Updates.Status;
            row.Help.Text = Updates.Origin == Crew.Core.Updates.UpdateOrigin.None ? ""
                : Updates.Error is not null ? "Couldn't look for updates"
                : s is null ? "Looking for updates…"
                : s.Behind == 0 ? s.Relay is { } relay ? $"Relay {relay} is out" : "Up to date"
                : s.Version is { } newer ? $"Version {newer} is out"
                : $"{s.Behind} new change{(s.Behind == 1 ? "" : "s")} on GitHub";
            row.Help.Visibility = row.Help.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            update.Visibility = s is { Ready: true } && Updates.Error is null ? Visibility.Visible : Visibility.Collapsed;
            check.Visibility = Updates.Origin == Crew.Core.Updates.UpdateOrigin.None ? Visibility.Collapsed : Visibility.Visible;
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
