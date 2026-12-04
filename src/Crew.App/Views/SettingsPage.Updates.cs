using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

public sealed partial class SettingsPage
{
    /// <summary>
    /// Settings → General: the installed version and, when GitHub has newer commits, Update. It looks again (git fetch)
    /// each time the page opens. When this clone can't take the update (another branch, local changes), Update shows
    /// in outline and a click says why.
    /// </summary>
    private FrameworkElement UpdateRow()
    {
        var version = Text("", "BodyTextBlockStyle");
        version.VerticalAlignment = VerticalAlignment.Center;
        var update = CrewButton("\uE777", "Update", primary: true);
        var blocked = CrewButton("\uE777", "Update");
        update.Click += (_, _) =>
        {
            if (Updates.Run() is { } why) Toast(update, why, error: true);
        };
        blocked.Click += (_, _) => Toast(blocked, "Can't update: " + (Updates.Status?.Blocker ?? "unknown reason"));
        var row = Row(version, update, blocked);

        void Show()
        {
            var v = "Crew " + (App.Version() ?? "(not installed)");
            var s = Updates.Status;
            version.Text = Updates.Source is null && !Updates.FromRelease ? v
                : Updates.Error is not null ? v + " · couldn't look for updates"
                : s is null ? v
                : s.Behind == 0 ? v + " · up to date"
                : s.Version is { } newer ? $"{v} · version {newer} is out"
                : $"{v} · {s.Behind} new change{(s.Behind == 1 ? "" : "s")} on GitHub";
            var any = s is { Behind: > 0 } && Updates.Error is null;
            update.Visibility = any && s!.Blocker is null ? Visibility.Visible : Visibility.Collapsed;
            blocked.Visibility = any && s!.Blocker is not null ? Visibility.Visible : Visibility.Collapsed;
        }
        void Changed() => row.DispatcherQueue?.TryEnqueue(Show);

        row.Loaded += (_, _) =>
        {
            Updates.Changed += Changed;
            Show();
            _ = Updates.CheckAsync();
        };
        row.Unloaded += (_, _) => Updates.Changed -= Changed;
        return row;
    }
}
