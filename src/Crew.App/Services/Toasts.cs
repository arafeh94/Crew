using Crew.Core.Changes;
using Crew.Core.Settings;
using Crew.Core.State;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Crew.App.Services;

public static class Toasts
{
    private const string IssueArg = "issue";
    private const string OpenArg = "open"; // older toasts still in Action Center: the issue's Jira URL
    private const string ActionArg = "action";
    private const string MainAction = "main";
    private const string SettingsAction = "settings";

    public static void Register()
    {
        AppNotificationManager.Default.NotificationInvoked += (_, e) => Handle(e.Arguments);
        try { AppNotificationManager.Default.Register(); }
        catch (Exception ex) { Log.Error("toast registration (toasts may not show)", ex); }
    }

    public static void Unregister()
    {
        try { AppNotificationManager.Default.Unregister(); } catch (Exception) { /* shutting down */ }
    }

    public static void Show(CrewEvent e, CrewSettings s)
    {
        var (title, body) = EventText.For(e);
        Send(new AppNotificationBuilder()
            .AddArgument(IssueArg, e.IssueKey)
            .AddText(title)
            .AddText(body));
    }

    public static void ShowBatch(int n)
    {
        var (title, body) = EventText.Batch(n);
        Send(new AppNotificationBuilder().AddArgument(ActionArg, MainAction).AddText(title).AddText(body));
    }

    public static void ShowText(string title, string body, bool opensSettings = false) =>
        Send(new AppNotificationBuilder()
            .AddArgument(ActionArg, opensSettings ? SettingsAction : MainAction)
            .AddText(title)
            .AddText(body));

    /// <summary>Routes a toast click (live, or the one that launched the app).</summary>
    public static void Handle(IDictionary<string, string> args)
    {
        // Issue toasts open the issue in a Crew tab, not Jira in the browser.
        var key = args.TryGetValue(IssueArg, out var k) ? k
            : args.TryGetValue(OpenArg, out var url) ? url[(url.LastIndexOf('/') + 1)..] // ".../browse/KEY"
            : null;
        if (!string.IsNullOrWhiteSpace(key))
            App.RunOnUi(() => App.OpenIssue(key));
        else if (args.TryGetValue(ActionArg, out var a) && a == SettingsAction)
            App.RunOnUi(App.ShowSettings);
        else
            App.RunOnUi(App.ShowMain);
    }

    private static void Send(AppNotificationBuilder b)
    {
        try { AppNotificationManager.Default.Show(b.BuildNotification()); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("toast failed: " + ex.Message); }
    }
}
