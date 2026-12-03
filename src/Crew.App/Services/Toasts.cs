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
    private const string WidgetArg = "widget";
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

    /// <summary>Raised after a notification is kept for the Inbox (the bell's badge and the Inbox tab refresh).</summary>
    public static event Action? Kept;

    /// <summary>Keeps a notification for the Inbox. A batch ("12 changes") keeps each change on its own.</summary>
    public static void Keep(string title, string body, string? issueKey)
    {
        try { AppHost.Instance.State.AddToast(title, body, issueKey, DateTimeOffset.UtcNow); Kept?.Invoke(); }
        catch (Exception ex) { Log.Write("inbox: " + ex.Message); }
    }

    public static void Keep(CrewEvent e)
    {
        var (title, body) = EventText.For(e);
        Keep(title, body, e.IssueKey);
    }

    public static void Show(CrewEvent e, CrewSettings s)
    {
        var (title, body) = EventText.For(e);
        Keep(title, body, e.IssueKey);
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

    public static void ShowText(string title, string body, bool opensSettings = false)
    {
        Keep(title, body, null);
        Send(new AppNotificationBuilder()
            .AddArgument(ActionArg, opensSettings ? SettingsAction : MainAction)
            .AddText(title)
            .AddText(body));
    }

    /// <summary>A widget's agent finished (or stopped); a click brings up that widget's tab. Not kept for the Inbox.</summary>
    public static void ShowWidget(string title, string body, string widgetId) =>
        Send(new AppNotificationBuilder().AddArgument(WidgetArg, widgetId).AddText(title).AddText(body));

    /// <summary>Routes a toast click (live, or the one that launched the app).</summary>
    public static void Handle(IDictionary<string, string> args)
    {
        if (args.TryGetValue(WidgetArg, out var widget) && widget.Length > 0)
        {
            App.RunOnUi(() => App.ShowWidget(widget));
            return;
        }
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
