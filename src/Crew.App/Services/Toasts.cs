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
    private const string ChangeArg = "app-change";
    private const string ReadArg = "read"; // the Inbox notifications the toast stands for (ids, comma-separated)
    private const string MainAction = "main";
    private const string SettingsAction = "settings";
    private const string GeneralAction = "general"; // Settings, at General (where Update is)
    private const string UpdateAction = "update";
    private const string PrArg = "pr"; // a pull request to open in the Pull Requests page's side panel ("pr:repo#number")
    private const string ActionsAction = "actions"; // Home's Actions panel (the daily brief's cards)
    private const string InboxAction = "inbox"; // the Inbox (the "while you were away" notification)
    private const string ToolsAction = "install-tools"; // Claude Code or GitHub's CLI is missing: install in a Terminal tab
    private const string GhAction = "install-gh"; // older toasts still in Action Center: same as ToolsAction
    private const string GetTeamsAction = "get-teams"; // the Teams app is missing: its download page in the browser
    private const string JoinArg = "join"; // a Teams meeting's join link: the reminder's Join opens it in Teams
    private const string ChatArg = "chat"; // a Teams chat's id: a click or Open opens the chat in Crew
    private const string ChatActionArg = "chat-action"; // with ChatArg: SendAction, the chat's Send
    private const string SendAction = "send"; // Send replies with what was typed in ReplyBox, Crew staying where it is
    private const string ReplyBox = "reply"; // a chat notification's Reply box
    private const string AwayTag = "away"; // the one "while you were away" notification: each update replaces it
    private const string ThreadArg = "thread"; // an Ask Claude thread (InboxTarget.Thread): a click opens it in the Git tab
    private const string PhoneAction = "phone"; // Crew was opened on a phone: its button opens the account in My Apps
    private const string RestartAction = "restart"; // Crew's window stopped drawing (a layout cycle): restart it now
    private const string LayoutTag = "layout-stopped"; // the one "window stopped drawing" notification

    /// <summary>Notifications while nobody is at the PC: one summary instead of a queue Windows plays back later.</summary>
    private static readonly AwayDigest Away = new();

    public static void Register()
    {
        // Before Register, as the SDK wants: a click while Crew runs comes here (one that starts Crew, to App.HandleActivation).
        AppNotificationManager.Default.NotificationInvoked += (_, e) => Handle(e.Arguments, e.UserInput);
        try { AppNotificationManager.Default.Register(); }
        catch (Exception ex) { Log.Error("toast registration (toasts may not show)", ex); }
    }

    public static void Unregister()
    {
        try { AppNotificationManager.Default.Unregister(); } catch (Exception) { /* shutting down */ }
    }

    /// <summary>
    /// Raised after a notification is kept for the Inbox, or marked read by a click on its Windows toast (the bell's
    /// badge and the Inbox tab refresh).
    /// </summary>
    public static event Action? Kept;

    /// <summary>
    /// Keeps a notification for the Inbox, as the Inbox rules say (Settings → Notifications): a rule can delete it (not kept)
    /// or mark it read. A batch ("12 changes") keeps each change on its own.
    /// </summary>
    /// <returns>Its Inbox id, or null when it wasn't kept.</returns>
    public static long? Keep(string title, string body, string? issueKey) => Keep(title, body, issueKey, Ruled(title, body));

    private static long? Keep(string title, string body, string? issueKey, InboxRules.Outcome rules)
    {
        if (rules.Delete) return null;
        try
        {
            var id = AppHost.Instance.State.AddToast(title, body, issueKey, DateTimeOffset.UtcNow);
            if (rules.Read) AppHost.Instance.State.MarkToastRead(id);
            Kept?.Invoke();
            return id;
        }
        catch (Exception ex) { Log.Write("inbox: " + ex.Message); return null; }
    }

    /// <summary>
    /// Keeps a notification as <paramref name="o"/> says and shows it on Windows unless it's silent; <paramref name="args"/>
    /// says what a click on it opens. Its Inbox id, or null when it wasn't kept.
    /// </summary>
    private static long? Deliver(string title, string body, string? keep, InboxRules.Outcome o, Func<AppNotificationBuilder, AppNotificationBuilder> args)
    {
        var id = Keep(title, body, keep, o);
        if (!o.Silent) Send(args(new AppNotificationBuilder()).Reads([id]).AddText(title).AddText(body), title, quiet: o.Quiet);
        return id;
    }

    /// <summary>A signal without a notification of its own that the decision model wants seen (notify, perfect, report).</summary>
    public static long? ShowDecided(Crew.Core.Signals.CrewSignal s, InboxRules.Outcome o) =>
        Deliver(s.Title, s.Body, s.IssueKey, o, b => s.IssueKey is { Length: > 0 } key ? b.AddArgument(IssueArg, key) : b.AddArgument(ActionArg, MainAction));

    /// <summary>What the Inbox rules do to a notification arriving now.</summary>
    private static InboxRules.Outcome Ruled(string title, string body) =>
        InboxRules.Apply(title, body, AppHost.Instance.Settings.InboxRules, AppHost.Instance.Settings.MyName());

    // A click on the Windows toast marks the Inbox notifications it stands for read, like a click in the Inbox.
    private static AppNotificationBuilder Reads(this AppNotificationBuilder b, IEnumerable<long?> ids)
    {
        var list = string.Join(",", ids.OfType<long>());
        return list.Length > 0 ? b.AddArgument(ReadArg, list) : b;
    }

    /// <summary>
    /// A poll's changes: each kept for the Inbox and shown on Windows, as the Inbox rules say (ignored and deleted
    /// ones aren't shown, quiet ones play no sound). More than a few at once: one "N changes" toast for them.
    /// </summary>
    public static void ShowEvents(IReadOnlyList<CrewEvent> events)
    {
        var shown = new List<(CrewEvent E, string Title, string Body, long? Id, bool Quiet)>();
        foreach (var e in events)
        {
            var (title, body) = EventText.For(e);
            // On the broadcast; a decision rule for it: the decision model decides first, then it's delivered.
            var signal = new Crew.Core.Signals.CrewSignal(Crew.Core.Signals.SignalKinds.Of(e.Kind), title, body, e.IssueKey, e.ByMe, e.At);
            Crew.Core.Signals.CrewBus.Publish(signal);
            var key = e.IssueKey;
            if (AppHost.Instance.Decisions.Claim(signal, o => Deliver(title, body, key, o ?? Ruled(title, body), b => b.AddArgument(IssueArg, key)))) continue;
            var rules = Ruled(title, body);
            var id = Keep(title, body, e.IssueKey, rules);
            if (!rules.Silent) shown.Add((e, title, body, id, rules.Quiet));
        }
        if (shown.Count > Crew.Core.Polling.PollResult.BatchThreshold)
        {
            // One Windows toast, but each change in the Inbox; clicking the toast marks them all read.
            var (title, body) = EventText.Batch(shown.Count);
            Send(new AppNotificationBuilder().AddArgument(ActionArg, MainAction).Reads(shown.Select(x => x.Id)).AddText(title).AddText(body),
                title, shown.Count, quiet: shown.All(x => x.Quiet));
            return;
        }
        foreach (var x in shown)
            Send(new AppNotificationBuilder()
                .AddArgument(IssueArg, x.E.IssueKey)
                .Reads([x.Id])
                .AddText(x.Title)
                .AddText(x.Body), x.Title, quiet: x.Quiet);
    }

    /// <param name="target">What its Inbox row opens (<see cref="Crew.Core.Changes.InboxTarget"/>); only Home's Actions so far.</param>
    public static void ShowText(string title, string body, bool opensSettings = false, string? target = null)
    {
        var signal = new Crew.Core.Signals.CrewSignal(Crew.Core.Signals.SignalKinds.Notice, title, body, null, false, DateTimeOffset.UtcNow);
        Crew.Core.Signals.CrewBus.Publish(signal);
        var action = opensSettings ? SettingsAction : target == Crew.Core.Changes.InboxTarget.Actions ? ActionsAction : MainAction;
        if (AppHost.Instance.Decisions.Claim(signal, o => Deliver(title, body, target, o ?? Ruled(title, body), b => b.AddArgument(ActionArg, action)))) return;
        var rules = Ruled(title, body);
        var id = Keep(title, body, target, rules);
        if (rules.Silent) return;
        Send(new AppNotificationBuilder()
            .AddArgument(ActionArg, opensSettings ? SettingsAction : target == Crew.Core.Changes.InboxTarget.Actions ? ActionsAction : MainAction)
            .Reads([id])
            .AddText(title)
            .AddText(body), title, quiet: rules.Quiet);
    }

    /// <summary>New Crew commits on GitHub: a click opens Settings at General; the button updates now.</summary>
    public static void ShowUpdate(Crew.Core.Updates.UpdateStatus s)
    {
        const string title = Crew.Core.Changes.InboxTarget.UpdateTitle;
        var body = s.Behind == 0 && s.Relay is { } relay ? $"Relay {relay} is out."
            : s.Version is { } v ? $"Version {v} is out. Latest: {s.Subject}"
            : $"{s.Behind} new change{(s.Behind == 1 ? "" : "s")}. Latest: {s.Subject}";
        // In the Inbox too (the bell), where a click opens Settings at General: the Update button is its first row.
        var rules = Ruled(title, body);
        var id = Keep(title, body, Crew.Core.Changes.InboxTarget.Settings("General"), rules);
        if (rules.Silent) return;
        var update = new AppNotificationButton("Update").AddArgument(ActionArg, UpdateAction);
        if (id is { } read) update.AddArgument(ReadArg, read.ToString());
        Send(new AppNotificationBuilder()
            .AddArgument(ActionArg, GeneralAction)
            .Reads([id])
            .AddText(title)
            .AddText(body)
            .AddButton(update), title, quiet: rules.Quiet);
    }

    /// <summary>
    /// Tools Crew needs aren't installed (<see cref="MissingTools.AtStart"/>): Install installs them in a Terminal tab,
    /// then Crew restarts; Get Teams, when the Teams app is missing too, opens its download page in the browser.
    /// </summary>
    public static void ShowMissingTools(MissingTools.Notice notice)
    {
        var id = Keep(notice.Title, notice.Body, null);
        AppNotificationButton Button(string label, string action)
        {
            var button = new AppNotificationButton(label).AddArgument(ActionArg, action);
            if (id is { } read) button.AddArgument(ReadArg, read.ToString());
            return button;
        }
        var b = new AppNotificationBuilder()
            .AddArgument(ActionArg, ToolsAction)
            .Reads([id])
            .AddText(notice.Title)
            .AddText(notice.Body)
            .AddButton(Button("Install", ToolsAction));
        if (notice.GetTeams) b.AddButton(Button("Get Teams", GetTeamsAction));
        Send(b, notice.Title);
    }

    /// <summary>
    /// Crew's windows stopped drawing (WinUI's layout cycle, see App.LayoutStopped) and Crew didn't restart by itself:
    /// terminals run, or it restarted for this a moment ago. The button restarts Crew. A reminder, so it stays on screen
    /// until answered (also for someone away), and not kept for the Inbox, which can't show now.
    /// </summary>
    public static void ShowLayoutStopped(int runningTerminals)
    {
        var ends = runningTerminals switch
        {
            0 => "",
            1 => " Restarting ends the running terminal.",
            _ => $" Restarting ends the {runningTerminals} running terminals.",
        };
        var n = new AppNotificationBuilder()
            .AddArgument(ActionArg, MainAction)
            .SetScenario(AppNotificationScenario.Reminder)
            .AddText("Crew's window stopped drawing")
            .AddText("A layout error froze it. Restart Crew to bring it back." + ends)
            .AddButton(new AppNotificationButton("Restart").AddArgument(ActionArg, RestartAction))
            .BuildNotification();
        n.Tag = LayoutTag;
        n.Group = LayoutTag;
        Show(n);
    }

    /// <summary>A merge GitHub refused: a click opens the pull request's diff in the Pull Requests page's side panel.</summary>
    public static void ShowMergeFailed(string title, string body, Crew.Core.Git.PrDetails pr) =>
        ShowTarget(title, body, Crew.Core.Git.ReviewNotice.Pr(pr.Repo, pr.Pr.Number));

    /// <summary>
    /// Kept for the Inbox and shown on Windows; a click opens the target: a pull request ("pr:repo#n", in the Pull
    /// Requests page's side panel), an issue key, or Crew when there is none.
    /// </summary>
    public static void ShowTarget(string title, string body, string? target)
    {
        var rules = Ruled(title, body);
        var id = Keep(title, body, target, rules);
        if (rules.Silent) return;
        var b = new AppNotificationBuilder();
        if (Crew.Core.Git.ReviewNotice.ParsePr(target) is not null) b.AddArgument(PrArg, target);
        else if (target is not null) b.AddArgument(IssueArg, target);
        else b.AddArgument(ActionArg, MainAction);
        Send(b.Reads([id]).AddText(title).AddText(body), title, quiet: rules.Quiet);
    }

    /// <summary>
    /// A passing note (a teammate clocked in): not kept for the Inbox; a click opens Crew. Dropped while you're away:
    /// it's stale by the time you're back, and the away summary only counts what the Inbox has.
    /// </summary>
    public static void ShowQuiet(string title, string body)
    {
        if (PhoneService.PhoneOpen) return;
        ShowPassing(new AppNotificationBuilder().AddArgument(ActionArg, MainAction).AddText(title).AddText(body).BuildNotification());
    }

    /// <summary>
    /// A notification not kept for the Inbox (a passing note, a meeting's reminder, a chat's messages): shown, or
    /// dropped while you're away (false then), as the away summary only counts what the Inbox has. One rule for all of
    /// them, but <paramref name="ignoreAway"/>: a meeting's reminder is about a time, not a backlog, so it shows even
    /// then (it waits in Action Center). Who shows one has already decided where it goes (Crew not in front, or
    /// <see cref="Crew.Core.Teams.CalendarAgenda.ReminderWay"/>).
    /// </summary>
    private static bool ShowPassing(AppNotification n, bool ignoreAway = false)
    {
        if (IsAway && !ignoreAway) return false;
        Show(n);
        return true;
    }

    /// <summary>Takes a notification shown with a Tag and Group off Windows, Action Center too.</summary>
    public static Task RemoveAsync(string tag, string group) =>
        AppNotificationManager.Default.RemoveByTagAndGroupAsync(tag, group).AsTask();

    /// <summary>Takes every notification of a Group off Windows, Action Center too (every chat's, <see cref="ChatNotifications.Reset"/>).</summary>
    public static Task RemoveGroupAsync(string group) =>
        AppNotificationManager.Default.RemoveByGroupAsync(group).AsTask();

    /// <summary>Nobody has been at the PC for a while: notifications not kept for the Inbox are dropped.</summary>
    private static bool IsAway => UserIdle.For >= AwayDigest.AwayAfter;

    /// <summary>
    /// A widget's agent finished (or stopped); a click brings up that widget's tab. Not kept for the Inbox, and shown
    /// on its own even while you're away: you started that build.
    /// </summary>
    public static void ShowWidget(string title, string body, string widgetId) =>
        Show(new AppNotificationBuilder().AddArgument(WidgetArg, widgetId).AddText(title).AddText(body).BuildNotification());

    /// <summary>
    /// A widget's crew.reminders notification; a click brings up its tab. One that stays is on screen until dismissed
    /// (Windows only keeps a reminder up when it has a button), and leaves Action Center once it's out of date.
    /// </summary>
    public static void ShowWidgetReminder(Crew.Core.Widgets.WidgetReminder r)
    {
        if (!r.Stay) { ShowWidget(r.Title, r.Text, r.Widget); return; }
        var note = new AppNotificationBuilder().AddArgument(WidgetArg, r.Widget).SetScenario(AppNotificationScenario.Reminder)
            .AddText(r.Title).AddText(r.Text)
            .AddButton(new AppNotificationButton("Open").AddArgument(WidgetArg, r.Widget)).BuildNotification();
        if (r.Until is { } until && until > DateTimeOffset.Now) note.Expiration = until;
        Show(note);
    }

    /// <summary>A message's Remind me: a click opens its chat. It stays on screen until answered, as a reminder does.</summary>
    public static void ShowChatReminder(string title, string body, string chatId) =>
        Show(new AppNotificationBuilder().AddArgument(ChatArg, chatId).SetScenario(AppNotificationScenario.Reminder).AddText(title).AddText(body)
            .AddButton(new AppNotificationButton("Open").AddArgument(ChatArg, chatId)).BuildNotification());

    /// <summary>
    /// An Ask Claude thread ended while Crew was behind (spec 7); a click opens it in the Git tab. One that finished is
    /// a passing note (<see cref="ShowPassing"/>); one that waits for a decision or failed is kept for the Inbox too.
    /// </summary>
    public static void ShowThread(string repo, string id, string title, string body, bool keep)
    {
        var target = Crew.Core.Changes.InboxTarget.Thread(repo, id);
        if (keep) Deliver(title, body, target, Ruled(title, body), b => b.AddArgument(ThreadArg, target));
        else if (!PhoneService.PhoneOpen) ShowPassing(new AppNotificationBuilder().AddArgument(ThreadArg, target).AddText(title).AddText(body).BuildNotification());
    }

    /// <summary>A phone that wasn't here before opened Crew; the button opens the account in My Apps, where a device is signed out.</summary>
    public static void ShowPhone(string name) => Show(new AppNotificationBuilder().AddArgument(ActionArg, MainAction)
        .AddText($"Crew was opened on {name}").AddText("Not you? Sign it out in My Apps.")
        .AddButton(new AppNotificationButton("Open My Apps").AddArgument(ActionArg, PhoneAction)).BuildNotification());

    /// <summary>A Self heal or Idea! round finished (or stopped), or its install failed; a click opens its tab.</summary>
    public static void ShowChange(string title, string body, string changeId) =>
        Show(new AppNotificationBuilder().AddArgument(ChangeArg, changeId).AddText(title).AddText(body).BuildNotification());

    /// <summary>
    /// A meeting's reminder on Windows (the calendar's, <see cref="Crew.Core.Teams.CalendarAgenda.ReminderOf"/>): its
    /// name, when and where, with Join for an online meeting (<paramref name="joinUrl"/>; none for one in a room), which
    /// opens it in Teams (the app when it's here); a click elsewhere opens Crew. Not kept for the Inbox, but shown even
    /// while you're away (<see cref="ShowPassing"/>'s ignoreAway): it waits in Action Center until the meeting
    /// <paramref name="ends"/>, then Windows takes it off.
    /// </summary>
    public static void ShowMeeting(string title, string body, string? joinUrl, DateTimeOffset ends)
    {
        var b = new AppNotificationBuilder()
            .AddArgument(ActionArg, MainAction)
            .AddText(title)
            .AddText(body);
        if (joinUrl is { Length: > 0 }) b.AddButton(new AppNotificationButton("Join").AddArgument(JoinArg, joinUrl));
        var note = b.BuildNotification();
        if (ends > DateTimeOffset.Now) note.Expiration = ends;
        ShowPassing(note, ignoreAway: true);
    }

    /// <summary>
    /// A Teams chat's notification while Crew isn't in front (<see cref="ChatNotifications"/> decides and counts): who
    /// and what, "3 new messages", a Reply box with Send, and Open. One per chat: <paramref name="tag"/> and
    /// <paramref name="group"/> let the next replace it and <see cref="RemoveAsync"/> take it off. A click or Open
    /// opens the chat in Crew, Send replies without showing Crew (<see cref="Handle"/>). Dropped while you're away
    /// (<see cref="ShowPassing"/>); false when not shown.
    /// </summary>
    /// <param name="reply">Text the Reply box starts with: a reply Teams didn't take, to send again without retyping it.</param>
    /// <param name="quiet">
    /// Replaces the chat's notification without popping up (<c>SuppressDisplay</c>: straight to the notification center),
    /// so a pop-up with an empty box doesn't come over one a reply is being typed in.
    /// </param>
    public static bool ShowChat(string chatId, string title, string text, string? more, DateTimeOffset at, string tag, string group,
        string? reply = null, bool quiet = false)
    {
        var b = new AppNotificationBuilder()
            .AddArgument(ChatArg, chatId)
            .SetTimeStamp(at.LocalDateTime)
            .AddText(title)
            .AddText(text);
        if (more is not null) b.SetAttributionText(more);
        b.AddTextBox(ReplyBox, "Reply", "")
            .AddButton(new AppNotificationButton("Send").AddArgument(ChatArg, chatId).AddArgument(ChatActionArg, SendAction).SetInputId(ReplyBox))
            .AddButton(new AppNotificationButton("Open").AddArgument(ChatArg, chatId));
        AppNotification note;
        try
        {
            note = b.BuildNotification();
            // The builder can't give a box its text: the content with defaultInput on the box, as Windows reads it.
            if (reply is { Length: > 0 }) note = new AppNotification(Crew.Core.Teams.ChatNotices.WithReply(note.Payload, ReplyBox, reply));
        }
        catch (Exception ex)
        {
            Log.Write($"toast: chat: couldn't build: {ex.GetType().Name} 0x{ex.HResult:X8}"); // not its message: it may quote the reply
            return false;
        }
        note.Tag = tag;
        note.Group = group;
        note.SuppressDisplay = quiet;
        return ShowPassing(note);
    }

    /// <summary>
    /// Routes a toast click (live, or the one that launched the app); <paramref name="input"/> is what was typed in it
    /// (a chat notification's reply).
    /// </summary>
    public static void Handle(IDictionary<string, string> args, IDictionary<string, string>? input = null)
    {
        if (args.TryGetValue(JoinArg, out var join) && join.Length > 0)
        {
            _ = JoinAsync(join);
            return;
        }
        if (args.TryGetValue(ChatArg, out var chatId) && chatId.Length > 0)
        {
            if (args.TryGetValue(ChatActionArg, out var chatAction) && chatAction == SendAction)
                ChatNotifications.Reply(chatId, input is not null && input.TryGetValue(ReplyBox, out var typed) ? typed : "");
            else
            {
                ChatNotifications.Opened(chatId);
                App.RunOnUi(() => App.OpenChatFromNotice(chatId));
            }
            return;
        }
        if (args.TryGetValue(ReadArg, out var read))
        {
            try
            {
                foreach (var part in read.Split(','))
                    if (long.TryParse(part, out var id)) AppHost.Instance.State.MarkToastRead(id);
                Kept?.Invoke();
            }
            catch (Exception ex) { Log.Write("inbox: mark read: " + ex.Message); }
        }
        if (args.TryGetValue(ThreadArg, out var threadKey) && Crew.Core.Changes.InboxTarget.ParseThread(threadKey) is { } thread)
        {
            App.RunOnUi(() => App.OpenGitThread(thread.Repo, thread.Id));
            return;
        }
        if (args.TryGetValue(WidgetArg, out var widget) && widget.Length > 0)
        {
            App.RunOnUi(() => App.ShowWidget(widget));
            return;
        }
        if (args.TryGetValue(ChangeArg, out var change) && change.Length > 0)
        {
            App.RunOnUi(() => App.OpenChange(change));
            return;
        }
        if (args.TryGetValue(PrArg, out var prKey) && Crew.Core.Git.ReviewNotice.ParsePr(prKey) is { } pr)
        {
            App.RunOnUi(() => App.OpenPrInPanel(pr.Repo, pr.Number));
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
        else if (a == GeneralAction)
            App.RunOnUi(() => App.ShowSettings("General"));
        else if (a == InboxAction)
            App.RunOnUi(App.ShowInbox);
        else if (a == ActionsAction)
            App.RunOnUi(App.ShowActions);
        else if (a == ToolsAction || a == GhAction)
            App.RunOnUi(() =>
            {
                App.ShowMain();
                if (Requirements.Install() is { } why) ShowText("Couldn't install", why);
            });
        else if (a == GetTeamsAction)
            _ = GetTeamsAsync();
        else if (a == PhoneAction)
            PhoneService.OpenAccount();
        else if (a == RestartAction)
            App.RunOnUi(App.RestartNow);
        else if (a == UpdateAction)
            App.RunOnUi(() =>
            {
                if (Updates.Run() is { } why) ShowText("Couldn't update Crew", why, opensSettings: true);
            });
        else
            App.RunOnUi(App.ShowMain);
    }

    /// <summary>
    /// Shows a notification kept in the Inbox; while nobody is at the PC it updates the one "while you were away"
    /// notification instead (Windows would queue each and play them back one by one, for minutes, on your return).
    /// While Crew is open on the phone nothing pops up here: it waits in the Inbox.
    /// </summary>
    /// <param name="count">How many notifications it stands for (a batch counts each change).</param>
    /// <param name="quiet">An Inbox rule said Notify without sound.</param>
    private static void Send(AppNotificationBuilder b, string title, int count = 1, bool quiet = false)
    {
        if (PhoneService.PhoneOpen) { Log.Write("toast: only in the Inbox, the phone is open"); return; }
        if (Away.Add(title, count, UserIdle.For, DateTimeOffset.Now) is not { } away)
        {
            if (quiet) b.MuteAudio();
            Show(b.BuildNotification());
            return;
        }
        // A click opens the Inbox, where each one is still marked new.
        var summary = new AppNotificationBuilder().AddArgument(ActionArg, InboxAction).AddText(away.Title).AddText(away.Body).BuildNotification();
        summary.Tag = AwayTag;
        summary.Group = AwayTag;
        Show(summary);
    }

    /// <summary>A meeting's Join from a Windows notification: in the Teams app when it's here, else the browser.</summary>
    private static async Task JoinAsync(string joinUrl)
    {
        try
        {
            var link = await TeamsChat.JoinLinkAsync(joinUrl);
            if (link.Length == 0) Log.Write("toast: join: not a Teams or web link, not opened");
            else if (!await TeamsChat.OpenJoinLinkAsync(link)) Log.Write("toast: join: Windows couldn't open it");
        }
        catch (Exception ex) { Log.Write("toast: join: " + ex.Message); }
    }

    /// <summary>Get Teams: Microsoft's download page for the Teams app, in the browser.</summary>
    private static async Task GetTeamsAsync()
    {
        try { await Windows.System.Launcher.LaunchUriAsync(new Uri(Crew.Core.Teams.TeamsApp.Download)); }
        catch (Exception ex) { Log.Write("toast: get teams: " + ex.Message); }
    }

    private static void Show(AppNotification n)
    {
        try { AppNotificationManager.Default.Show(n); }
        catch (Exception ex) { Log.Write("toast failed: " + ex.Message); }
    }
}
