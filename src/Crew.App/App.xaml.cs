using Crew.App.Services;
using Crew.App.Views;
using Crew.Core.Updates;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;

namespace Crew.App;

public partial class App : Application
{
    private static DispatcherQueue? _ui;
    private static MainWindow? _main;

    /// <summary>The main window's handle, for pickers (FileOpenPicker needs an owner window).</summary>
    public static IntPtr MainHwnd => _main is null ? IntPtr.Zero : WinRT.Interop.WindowNative.GetWindowHandle(_main);
    private static Tray? _tray;
    private static PollLoop? _loop;

    public App()
    {
        InitializeComponent();
        // Lives in the tray: closing every window must not end the process.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        // On "Layout cycle detected", WinUI writes which elements kept re-measuring to the debug output (silent otherwise).
        DebugSettings.LayoutCycleTracingLevel = LayoutCycleTracingLevel.High;
        UnhandledException += (_, e) =>
        {
            Log.Error("unhandled (UI)", e.Exception);
            e.Handled = true;
            if (e.Exception.HResult == LayoutRecovery.LayoutCycle) LayoutStopped();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Write("unhandled: " + e.ExceptionObject);
            Log.Flush(TimeSpan.FromSeconds(2)); // the process ends next
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("unobserved task", e.Exception); e.SetObserved(); };
        // A null thrown where WinUI called Crew (a layout pass, a native callback) ends the app with no trace: WinUI turns
        // it into a "stowed exception" (E_POINTER) that none of the handlers above sees. Its stack is written as it's
        // thrown, so the log says where (at most 20 a run; Crew doesn't throw these on purpose).
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (e.Exception is not NullReferenceException || _nullsLogged >= 20 || _inFirstChance) return;
            _inFirstChance = true;
            try
            {
                _nullsLogged++;
                Log.Write($"null thrown: {e.Exception.Message}{Environment.NewLine}{Environment.StackTrace}");
                Log.Flush(TimeSpan.FromMilliseconds(500)); // WinUI may end the app right after
            }
            catch { /* the log itself failed: nothing more to do */ }
            finally { _inFirstChance = false; }
        };
    }

    private static int _nullsLogged;
    [ThreadStatic] private static bool _inFirstChance;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { Launch(); }
        catch (Exception ex) { Log.Error("launch", ex); throw; }
    }

    private void Launch()
    {
        var ui = DispatcherQueue.GetForCurrentThread();
        // Set _ui and take what waited for it under the same lock RunOnUi adds under, so nothing lands after the drain.
        lock (_pending)
        {
            _ui = ui;
            foreach (var p in _pending) ui.TryEnqueue(() => p()); // queued only: they run after Launch, in order
            _pending.Clear();
        }
        UiWatch.Start(ui); // logs UI freezes ("lag:" in crew.log)
        _ = Task.Run(Crew.Core.Git.GitService.CleanScratch); // the git checks' throwaway objects from earlier runs
        Theme.Apply(AppHost.Instance.Settings.Theme);
#if CREW_TEST
        // The test copy: its window and nothing else (no accounts, polling, chats, notifications or updates).
        _main = new MainWindow();
        UiTest.Start(_main);
        JointTest.Start();
        PhoneService.Start(); // its account there is a folder (TestPhoneCloud), and only once turned on
#else
        LaunchAll(ui);
#endif
    }

#if !CREW_TEST
    private void LaunchAll(DispatcherQueue ui)
    {
        Toasts.Register();
        ChatNotifications.Start(); // a chat read in Crew loses its Windows notification
        UiWatch.ReportRestart(); // Crew started again by itself because its window had stopped: says so
        if (Recovery.TakeNotice()) // Crew restarted itself: its window had stopped drawing (LayoutStopped)
            Toasts.ShowText("Crew restarted", "Its window had stopped drawing after a layout error. Your tabs are back.");

        var host = AppHost.Instance;
        _tray = new Tray();
        host.Polled += r => RunOnUi(() => _tray?.Update(r));
        _loop = new PollLoop();
        host.RefreshHook = _loop.TickAsync;
        _loop.Start();
        LocalApi.Apply();
        if (host.IsConfigured) host.ResumeReports(); // reports Crew was making when it last closed carry on
        TeamsClock.Instance.Start(); // reads the Teams time clock now and every few minutes (once set up)
        TeamsChat.Instance.Follow(); // the Teams chat relay (the default delivery; silent sign-ins only, quiet until usable)
        host.SettingsReloaded += TeamsChat.Instance.FollowAndRetry; // saved: a relay waiting to try again tries now
        TeamsCalendar.Instance.Start(); // the next hours' meetings, only once the user connected the calendar
        host.SettingsReloaded += TeamsCalendar.Instance.Start;
        host.SettingsReloaded += LocalApi.Apply;
        BrowserExtension.Refresh(host.Settings.ApiPort);
        Updates.Start(); // says how the last update went; looks for new commits now and then
        PhoneService.Start(); // Crew on the phone, only when the person turned it on in Settings
        GcReasons.Start(); // why full collections start, for the freeze and scroll lines
        UiStalls.Start(ui); // a "timing: ui thread busy" line when the UI thread keeps the window waiting
        Requirements.CheckAtStart(); // Claude Code or GitHub's CLI missing: a notification offers to install them; Windows asked about the Teams app
        BackgroundReviews.Resume(); // reviews that kept going while Crew was closed: notified when they finish
        AppChanges.Start(); // Self heal / Idea! rounds left running carry on; after a Restart, its tab asks whether it works
        host.SettingsReloaded += () => BrowserExtension.Refresh(AppHost.Instance.Settings.ApiPort);

        // Setup, one step per page, before the home page: after each update (a new Crew version) every step; on a
        // first run every missing step (optional ones too); after that only the required ones (Jira, team, Teams, chat, AI),
        // at every start until they are done.
        var version = Version();
        // Chat allowed before this step existed (or on another install): asked silently, so setup doesn't ask again.
        if (TeamsClock.Connected && !TeamsChat.AllowedNow)
            try { Task.Run(() => TeamsChat.AllowedAsync()).Wait(TimeSpan.FromSeconds(3)); }
            catch (AggregateException ex) { Log.Write("onboarding: chat check: " + ex.InnerException?.GetType().Name); }
        var missing = Crew.Core.Settings.Onboarding.AtStart(host.Settings,
            host.Secrets.Get(Crew.Core.Settings.SecretNames.Jira) is not null, host.Secrets.Get(Crew.Core.Settings.SecretNames.Relay) is not null, version);
        if (!host.Settings.OnboardingShown || (version is not null && host.Settings.OnboardedVersion != version))
        {
            var onDisk = host.SettingsStore.Load();
            onDisk.OnboardingShown = host.Settings.OnboardingShown = true;
            if (version is not null) onDisk.OnboardedVersion = host.Settings.OnboardedVersion = version;
            host.SettingsStore.Save(onDisk);
        }
        if (missing.Count > 0)
        {
            Log.Write("onboarding: " + string.Join(", ", missing));
            ShowMain();
            // Started from a notification or a crew: link: handled once setup is closed, not dropped.
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            _main!.ShowOnboarding(missing, () => HandleActivation(activation, firstStart: true));
            return;
        }
        HandleActivation(AppInstance.GetCurrent().GetActivatedEventArgs(), firstStart: true);
        // Widgets are always awake: their tabs live in the main window, so build it (hidden) even when starting to tray.
        if (_main is null && Directory.Exists(WidgetHost.Instance.Store.Root) && Directory.EnumerateDirectories(WidgetHost.Instance.Store.Root).Any())
            _main = new MainWindow();
    }
#endif

    /// <summary>The installed package's version (each build\package.ps1 install is a new one); null when run unpackaged.</summary>
    public static string? Version()
    {
        try
        {
            var v = Windows.ApplicationModel.Package.Current.Id.Version;
            return $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
        }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Launch, toast click, or a second instance redirected to this one.</summary>
    public static void HandleActivation(AppActivationArguments a, bool firstStart = false)
    {
        switch (a.Kind)
        {
            case ExtendedActivationKind.AppNotification:
                var note = (AppNotificationActivatedEventArgs)a.Data;
                Toasts.Handle(note.Arguments, note.UserInput); // a chat's Send replies without showing Crew
                break;
            case ExtendedActivationKind.Protocol:
                var link = ((Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs)a.Data).Uri?.ToString();
                if (Crew.Core.Issues.IssueLinks.Key(link, AppHost.Instance.Settings.JiraBaseUrl) is { } key)
                    RunOnUi(() => OpenIssue(key));
                else
                    RunOnUi(ShowMain);
                break;
            case ExtendedActivationKind.File:
                // A .crewwidget double-clicked in Explorer: install it, one after another when several were opened.
                var packs = ((Windows.ApplicationModel.Activation.IFileActivatedEventArgs)a.Data).Files
                    .Select(f => f.Path)
                    .Where(p => p.EndsWith(Crew.Core.Widgets.PackCrypto.Extension, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                RunOnUi(() => OpenWidgetPacks(packs));
                break;
            case ExtendedActivationKind.StartupTask:
                break; // start to tray
            default:
                if (firstStart && Environment.GetCommandLineArgs().Any(x => x.Equals(Program.ComServerArg, StringComparison.OrdinalIgnoreCase)))
                    break; // started by the Widgets board
                RunOnUi(ShowMain);
                break;
        }
    }

    private static readonly List<Action> _pending = [];

    /// <summary>Crew's toast at the bottom of the main window, from anywhere (a service): nothing when the window isn't there.</summary>
    public static void Toast(string text, bool error = false) =>
        RunOnUi(() => { if (_main?.Content is FrameworkElement root && root.XamlRoot is not null) Views.WindowHelpers.Toast(root, text, error); });

    public static void RunOnUi(Action a)
    {
        var ui = _ui;
        if (ui is null)
        {
            lock (_pending)
            {
                if (_ui is null) { _pending.Add(a); return; } // e.g. a widget tap that started Crew; run after launch
                ui = _ui;
            }
        }
        if (ui.HasThreadAccess) a();
        else ui.TryEnqueue(() => a());
    }

    private static WidgetWindow? _widget;

    /// <summary>Switches to the small borderless widget (hides the main window).</summary>
    public static void EnterWidgetMode()
    {
        _main?.AppWindow.Hide();
        if (_widget is null)
        {
            _widget = new WidgetWindow(); // sized and placed in its constructor
            _widget.Closed += (_, _) => _widget = null;
            _widget.Activate();
        }
        else _widget.AppWindow.Show();
        _main?.RaiseWindowEvent();
    }

    /// <summary>Compact widget mode: the small tile is up and the main window hidden.</summary>
    public static bool Compact => _widget is not null;

    /// <summary>Applies the glance tile settings (opacity, corner) to an open tile.</summary>
    public static void ApplyWidgetSettings(int opacity, string corner)
    {
        _widget?.SetOpacity(opacity);
        _widget?.Place(corner);
    }

    /// <summary>Hides the glance tile; Crew keeps running in the tray.</summary>
    public static void CloseWidget()
    {
        _widget?.Close();
        _widget = null;
        _main?.RaiseWindowEvent();
    }

    /// <summary>Back from widget mode to the full window.</summary>
    public static void ExitWidgetMode()
    {
        _widget?.Close();
        _widget = null;
        ShowMain();
        _main?.RaiseWindowEvent();
    }

    /// <summary>
    /// The main window for an agent's work (its browser tool): shown if it was in the tray, but never brought to the
    /// front or given focus. ShowMain's way forward (joining the foreground app's input to take focus) froze Crew's
    /// window when an agent outside Crew drove the browser, and it would pull Crew over what the user is typing in.
    /// </summary>
    private static void MainWithoutFocus()
    {
        if (_main is null)
        {
            if (_widget is not null) { _widget.Close(); _widget = null; }
            _main = new MainWindow();
        }
        if (!_main.AppWindow.IsVisible) _main.AppWindow.Show(activateWindow: false);
    }

    /// <summary>The Git page for a phone's request, on the UI thread: made hidden when no window was opened yet, and never shown by it. Null when the Git tab is off.</summary>
    internal static Views.GitPage? GitForPhone() => AppHost.Instance.Settings.GitUi && !_quitting ? (_main ??= new MainWindow()).GitForPhone() : null;

    public static void ShowMain()
    {
        if (_widget is not null) { _widget.Close(); _widget = null; }
        _main ??= new MainWindow();
        _main.BringToFront();
    }

    /// <summary>Shows the main window at the Inbox (a click on the "while you were away" notification).</summary>
    public static void ShowInbox()
    {
        ShowMain();
        _main!.OpenInboxTab();
    }

    /// <summary>Shows Home at its Actions panel (the daily brief's cards).</summary>
    public static void ShowActions()
    {
        ShowMain();
        _main!.ShowActions();
    }

    /// <summary>Home's New issue box with text in it (a chat message's Create issue).</summary>
    public static void NewIssue(string text)
    {
        ShowMain();
        _main!.NewIssue(text);
    }

    /// <summary>Shows the main window with the issue open in a tab.</summary>
    /// <param name="select">False: a tab behind the one on screen (a middle click, as a browser's new tab).</param>
    public static void OpenIssue(string issueKey, bool select = true)
    {
        ShowMain();
        _main!.OpenIssueTab(issueKey, select);
    }

    /// <summary>Shows the main window with its Teams chats open (at a chat when given).</summary>
    public static void OpenChat(string? chatId)
    {
        ShowMain();
        _main!.OpenChat(chatId);
    }

    /// <summary>A chat's Windows notification clicked (or its Open): Crew in front at that chat, in the Chats tab when it's open.</summary>
    public static void OpenChatFromNotice(string chatId)
    {
        ShowMain();
        _main!.OpenChatFromNotice(chatId);
    }

    /// <summary>A widget just installed from the gallery: its pinned tab, selected.</summary>
    /// <summary>The gallery list's Remove: uninstalls the widget (asks first, at <paramref name="at"/>: the Remove button). True when it went.</summary>
    public static Task<bool> UninstallWidgetAsync(string widgetId, Microsoft.UI.Xaml.FrameworkElement at) => _main is null ? Task.FromResult(false) : _main.UninstallWidgetAsync(widgetId, at);

    /// <summary>
    /// .crewwidget files opened from Explorer: the main window, then each installed as a new widget (asking for its
    /// password when it has one) with its tab opened. Waits for the window to load when Crew was just started by it.
    /// </summary>
    public static void OpenWidgetPacks(IReadOnlyList<string> paths)
    {
        ShowMain();
        if (paths.Count == 0 || _main!.Content is not FrameworkElement root) return;
        async void Install()
        {
            foreach (var path in paths)
            {
                Log.Write($"widgets: opened {path} from Explorer");
                await Views.WidgetPacks.UnpackFileAsync(root, path, select: true);
            }
        }
        if (root.XamlRoot is not null && root.IsLoaded) { Install(); return; }
        void Loaded(object sender, RoutedEventArgs e) { root.Loaded -= Loaded; Install(); }
        root.Loaded += Loaded;
    }

    public static void ShowInstalledWidget(string widgetId, bool select = true)
    {
        ShowMain();
        _main!.AddInstalledWidget(widgetId, select);
    }

    /// <summary>
    /// A widget installed or reinstalled while the user may be elsewhere (after a download): its tab is added, or loads
    /// the new files, without bringing Crew to the front. No window: the next one reads it from the store.
    /// </summary>
    public static void AddWidget(string widgetId, bool select) => _main?.ReloadWidget(widgetId, select);

    /// <summary><see cref="MainWindow.WidgetInUse"/></summary>
    public static bool WidgetInUse(string widgetId) => _main?.WidgetInUse(widgetId) == true;

    /// <summary><see cref="MainWindow.WidgetUpdated"/></summary>
    public static void WidgetUpdated(string widgetId) => _main?.WidgetUpdated(widgetId);

    /// <summary>The widget store tab (the gallery's Show all, the launcher's Store).</summary>
    public static void OpenWidgetStore()
    {
        ShowMain();
        _main!.OpenWidgetStoreTab();
    }

    /// <summary>The widgets page, to describe a new widget (the Marketplace's Create Widget).</summary>
    public static void CreateWidget()
    {
        ShowMain();
        _main!.OpenWidgetsPage();
    }

    /// <summary>Brings up a widget's tab, if it is still open (from a "widget ready" notification).</summary>
    public static void ShowWidget(string widgetId)
    {
        ShowMain();
        _main!.SelectWidget(widgetId);
    }

    /// <summary>A Self heal or Idea! tab (opened, or brought to the front).</summary>
    public static void OpenChange(string changeId)
    {
        ShowMain();
        _main!.OpenChangeTab(changeId);
    }

    /// <summary>The change's tab is the one on screen, with Crew in front: no Windows notification needed.</summary>
    public static bool ChangeShown(string changeId) => _main?.ChangeShown(changeId) == true;

    /// <summary>A widget's bug report (crew.reportBug): Crew in front with Home's New issue panel filled in.</summary>
    public static Task<Crew.Core.Jira.CreatedIssue?> ReportBug(Crew.Core.Issues.IssueDraft draft, IReadOnlyList<Crew.Core.Jira.UploadFile> files, string from)
    {
        ShowMain();
        return _main!.ReportBug(draft, files, from);
    }

    /// <summary>After a reinstall: the widget's tab loads the new files (or opens, if it has none).</summary>
    public static void ReloadWidget(string widgetId, bool select = true)
    {
        ShowMain();
        _main!.ReloadWidget(widgetId, select);
    }

    /// <summary>One of Crew's pages: inbox, pull_requests, git, reports or settings.</summary>
    public static void OpenPage(string page)
    {
        ShowMain();
        switch (page)
        {
            case "inbox": _main!.OpenInboxTab(); break;
            case "pull_requests": _main!.OpenPullRequestsTab(); break;
            case "git": _main!.OpenGitTab(); break;
            case "reports": _main!.OpenReportsTab(); break;
            case "settings": _main!.OpenSettingsTab(); break;
            case "browser": _main!.OpenBrowserTab(); break;
        }
    }

    /// <summary>Crew's browser, in front, at <paramref name="url"/>, in a Browser tab (a project's ▶ opens beside its files instead).</summary>
    public static void OpenInBrowser(string url) => RunOnUi(() => { ShowMain(); _main!.OpenBrowserTab(url); });

    /// <summary>
    /// A link clicked in Crew (an answer's, a terminal's, a viewer's): in Crew's browser. One to an app on this PC
    /// (localhost) goes to the page already showing that app (a project's ▶ beside its files, a Browser tab), brought to
    /// the front; anything else, or a local app with no page yet, opens a Browser tab.
    /// </summary>
    public static void OpenWebPage(string url) => RunOnUi(() =>
    {
        var open = Crew.Core.Browser.LocalLinks.IsLocal(url)
            ? Views.BrowserPages.All.Where(p => !p.Closed && Crew.Core.Browser.LocalLinks.SameApp(p.Core?.Source ?? p.Start, url)).ToList()
            : [];
        var page = open.FirstOrDefault(p => p == Views.BrowserPages.Front) ?? open.FirstOrDefault(p => p.Opener is null) ?? open.FirstOrDefault();
        if (page?.Host is { } host)
        {
            ShowMain();
            host.Show(page);
            page.Go(url);
            Views.BrowserPages.Use(page);
            return;
        }
        ShowMain();
        _main!.OpenBrowserTab(url);
    });

    /// <summary>An agent's action in Crew's browser, on the UI thread (the MCP tool "browser").</summary>
    public static Task<Crew.Core.Browser.BrowserReply> BrowserAsync(Crew.Core.Browser.BrowserCall call, CancellationToken ct)
    {
        var done = new TaskCompletionSource<Crew.Core.Browser.BrowserReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUi(async () =>
        {
            try
            {
                MainWithoutFocus();
                done.TrySetResult(await _main!.BrowserAsync(call, ct));
            }
            catch (Exception ex) { done.TrySetException(ex); }
        });
        return done.Task;
    }

    /// <summary>
    /// Crew's browser hands a page to Ask Claude: the Git tab in front, on <paramref name="project"/> when given, its box
    /// holding <paramref name="text"/> (not sent). Why it can't, or null.
    /// </summary>
    public static string? AskClaudeAbout(string text, string? project)
    {
        ShowMain();
        return _main!.AskClaudeAbout(text, project);
    }

    /// <summary>An issue's Start plan in the Git tab (see <see cref="Views.MainWindow.PlanInGit"/>); false when the Git tab can't show the repo.</summary>
    public static bool PlanInGit(string repo, string branch, string question, string title, string? issueKey = null)
    {
        ShowMain();
        return _main!.PlanInGit(repo, branch, question, title, issueKey);
    }

    /// <summary>The Git tab in front (a failed run's Fix asks there).</summary>
    public static void ShowGit() => _main?.OpenGitTab();

    /// <summary>An issue's thread in the Git tab (see <see cref="Views.MainWindow.OpenGitThread"/>).</summary>
    public static bool OpenGitThread(string repo, string id)
    {
        ShowMain();
        return _main!.OpenGitThread(repo, id);
    }

    /// <summary>Shows a terminal session in its tab (or switches to it).</summary>
    /// <param name="show">False: its tab is added and what's in front stays (a widget's terminal).</param>
    public static void OpenTerminal(TerminalSession session, bool show = true)
    {
        // A linked project's run may start much later (it waited for another): Crew stays where it is, also behind another app.
        if (_main is null || (show && Crew.App.Views.RunsView.SlotOf(session.Id) is null)) ShowMain();
        _main!.OpenTerminalTab(session, show);
    }

    /// <summary>Runs SQL (a .sql file's run configuration) in its results tab in the bottom panel.</summary>
    internal static void RunSql(Crew.App.Views.SqlJob job)
    {
        ShowMain();
        _main!.RunSql(job);
    }

    /// <summary>Opens the Diff tab for the issue's branches (or switches to it).</summary>
    /// <param name="terminal">The Crew terminal whose agent asked: the diff shows over it (else, or when it's gone, in a tab).</param>
    public static void OpenDiff(string issueKey, IReadOnlyList<Crew.Core.Git.GitBranch> branches, string? terminal = null)
    {
        ShowMain();
        var main = _main!;
        if (!main.ShowOverTerminal(terminal, (tab, close) => Views.DiffPage.OverTerminal(issueKey, branches, tab, close).Root, () => main.OpenDiffTab(issueKey, branches)))
            main.OpenDiffTab(issueKey, branches);
    }

    /// <summary>The tab the user has open (current_tab), read on the UI thread.</summary>
    public static Task<Crew.Core.Api.CrewTab> CurrentTabAsync(CancellationToken ct)
    {
        var done = new TaskCompletionSource<Crew.Core.Api.CrewTab>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUi(async () =>
        {
            try { done.TrySetResult(_main is null ? new Crew.Core.Api.CrewTab("none", "", "main") : await _main.CurrentTabAsync(ct)); }
            catch (Exception ex) { done.TrySetException(ex); }
        });
        return done.Task;
    }

    /// <summary>Applies a new theme by rebuilding the main window (colours are read when views are built).</summary>
    public static void ApplyTheme(string name)
    {
        Theme.Apply(name);
        if (_main is null) return;
        var old = _main;
        _main = new MainWindow { OpenMaximized = old.OpenMaximized || old.IsMaximized }; // as the user had it
        _main.BringToFront();
        old.CloseForQuit();
    }

    /// <summary>All the onboarding steps again, from Settings → General → Run setup.</summary>
    public static void RunSetup()
    {
        ShowMain();
        _main!.ShowOnboarding(Crew.Core.Settings.Onboarding.Order);
    }

    /// <summary>Shows the main window with Settings open in a tab.</summary>
    public static void ShowSettings()
    {
        ShowMain();
        _main!.OpenSettingsTab();
    }

    /// <summary>Shows Settings scrolled to a section, by its tab's label (e.g. "Projects").</summary>
    public static void ShowSettings(string section)
    {
        ShowMain();
        _main!.OpenSettingsTab(section);
    }

    /// <summary>
    /// Add project (the Git tab's repository list, Pull requests): Settings on Projects, its Add folder started (the
    /// folder picker). The folder is kept on Save, like any other setting.
    /// </summary>
    public static void AddProject()
    {
        Views.SettingsPage.PendingAddProject = true;
        ShowSettings("Projects");
    }

    /// <summary>The Install Guide tab: what a decision model is and how to install one.</summary>
    public static void OpenDecisionGuide()
    {
        ShowMain();
        _main!.OpenDecisionGuideTab();
    }

    /// <summary>The Auto assign tab: what Jeff was given for one pick and how it scored each person.</summary>
    public static void OpenAutoAssign(Crew.Core.Ai.AutoAssign.Run run)
    {
        ShowMain();
        _main!.OpenAutoAssignTab(run);
    }

    /// <summary>Shows the main window with the Auto epic tab for <paramref name="run"/>.</summary>
    public static void OpenAutoParent(Crew.Core.Ai.AutoParent.Run run)
    {
        ShowMain();
        _main!.OpenAutoParentTab(run);
    }

    /// <summary>Shows the main window with the Pull Requests tab.</summary>
    /// <summary>A repo's file opened in the Git tab's Files (from a pull request's files): see <see cref="GitPage.ViewInFilesAsync"/>.</summary>
    public static void ViewInFiles(string repo, string rel, string? branch, int line = 0)
    {
        ShowMain();
        _main!.ViewInFiles(repo, rel, branch, line);
    }

    /// <summary>A pull request's branch in the Git tab's Files, checked out: see <see cref="GitPage.OpenBranchFilesAsync"/>.</summary>
    public static void OpenBranchFiles(string repo, string branch)
    {
        ShowMain();
        _main!.OpenBranchFiles(repo, branch);
    }

    public static void OpenPullRequests()
    {
        ShowMain();
        _main!.OpenPullRequestsTab();
    }

    /// <summary>Opens a pull request's Diff tab (PR mode).</summary>
    /// <summary>The Pull Requests page, with the pull request's diff in its side panel (a notification's click).</summary>
    public static void OpenPrInPanel(string repo, int number)
    {
        ShowMain();
        _main!.OpenPrInPanel(repo, number);
    }

    /// <summary>The Pull Requests tab with two branches' diff in its side panel (Crew's open_diff tool).</summary>
    public static void OpenCompareInPanel(string repoName, string branch, string baseBranch)
    {
        ShowMain();
        _main!.OpenInPrPanel(page => page.ShowCompare(repoName, branch, baseBranch));
    }

    /// <summary>The Pull Requests tab with an issue's branches in its side panel (Crew's open_diff tool).</summary>
    public static void OpenDiffInPanel(string issueKey, IReadOnlyList<Crew.Core.Git.GitBranch> branches)
    {
        ShowMain();
        _main!.OpenInPrPanel(page => page.ShowIssueDiff(issueKey, branches));
    }

    /// <summary>The Diff tab comparing two branches of a repo (no pull request needed).</summary>
    public static void OpenCompare(string repoName, string branch, string baseBranch, string? terminal = null)
    {
        ShowMain();
        var main = _main!;
        if (!main.ShowOverTerminal(terminal, (tab, close) => Views.DiffPage.OverTerminal(repoName, branch, baseBranch, tab, close).Root,
                () => main.OpenCompareTab(repoName, branch, baseBranch)))
            main.OpenCompareTab(repoName, branch, baseBranch);
    }

    public static void OpenPrDiff(Crew.Core.Git.PrDetails pr, string? terminal = null)
    {
        ShowMain();
        var main = _main!;
        if (!main.ShowOverTerminal(terminal, (tab, close) => Views.DiffPage.OverTerminal(pr, tab, close).Root, () => main.OpenPrDiffTab(pr)))
            main.OpenPrDiffTab(pr);
    }

    /// <summary>Closes a pull request's Diff tab, if it's open (after a merge from it).</summary>
    public static void ClosePrDiff(string repo, int number) => _main?.ClosePrDiffTab(repo, number);

    /// <summary>Fetches the Pull Requests list again if its page exists (a PR was merged from its Diff tab).</summary>
    public static void RefreshPullRequests() => _main?.RefreshPullRequests();
    public static Task RefreshNowAsync() => _loop?.TickAsync() ?? Task.CompletedTask;

    private static bool _quitting;
    private static bool _askingToQuit;

    /// <summary>Quits; with terminals running, shows Crew and asks first (quitting ends them).</summary>
    public static void Quit()
    {
        if (_quitting || _askingToQuit) return; // a second Quit (tray clicked again while closing) must not stop things twice
        if (Terminals.RunningCount is var n and > 0 && !_layoutStopped) { _ = AskToQuitAsync(n); return; } // stopped: no dialog can show
        QuitNow();
    }

    private static async Task AskToQuitAsync(int running)
    {
        _askingToQuit = true;
        try
        {
            ShowMain();
            if ((_main?.Content as FrameworkElement)?.XamlRoot is not { } root) return;
            var them = running == 1 ? "1 terminal is" : $"{running} terminals are";
            if (await Views.WindowHelpers.ConfirmAsync(root, "Quit Crew?", $"{them} still running. Quitting ends {(running == 1 ? "it" : "them")}.", "Quit", "Keep running"))
                QuitNow();
        }
        finally { _askingToQuit = false; }
    }

    /// <summary>
    /// Quits and starts again (after GitHub's CLI was installed, so Crew sees the new PATH). Asks first while terminals
    /// run, since restarting ends them.
    /// </summary>
    public static async void Restart()
    {
        if (_quitting || _askingToQuit) return;
        if (Terminals.RunningCount is var n and > 0 && !_layoutStopped) // stopped: the dialog would never show (nor answer)
        {
            _askingToQuit = true;
            try
            {
                ShowMain();
                if ((_main?.Content as FrameworkElement)?.XamlRoot is not { } root) return;
                var them = n == 1 ? "1 terminal is" : $"{n} terminals are";
                if (!await Views.WindowHelpers.ConfirmAsync(root, "Restart Crew?", $"{them} still running. Restarting ends {(n == 1 ? "it" : "them")}.", "Restart", "Later"))
                    return;
            }
            finally { _askingToQuit = false; }
        }
        RestartNow();
    }

    /// <summary>Quits and starts again without asking (the caller asked, or nothing can show a question).</summary>
    public static void RestartNow()
    {
        if (_quitting) return;
        if (StartsAgainAfterExit()) QuitNow();
    }

    /// <summary>A hidden PowerShell waits for this Crew to exit, then starts it again from its package. False when it couldn't.</summary>
    private static bool StartsAgainAfterExit()
    {
        try
        {
            var app = $"shell:AppsFolder\\{Windows.ApplicationModel.Package.Current.Id.FamilyName}!App";
            var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in new[] { "-NoProfile", "-WindowStyle", "Hidden", "-Command",
                $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; Start-Process '{app}'" })
                psi.ArgumentList.Add(a);
            System.Diagnostics.Process.Start(psi);
            return true;
        }
        catch (Exception ex) { Log.Error("restart", ex); return false; }
    }

    /// <summary>
    /// Starts again from a background thread when the UI thread can't run anything (<see cref="UiWatch"/>): no window
    /// can close and nothing queued for the UI runs, so this Crew ends at once and the next one opens the tabs it had.
    /// </summary>
    public static void RestartStuck()
    {
        if (_quitting || !StartsAgainAfterExit()) return;
        _quitting = true;
        // The terminals' programs end with their consoles; a few seconds at most, so a stuck one can't keep Crew stuck.
        Task.Run(Terminals.CloseAll).Wait(TimeSpan.FromSeconds(3));
        Log.Flush(TimeSpan.FromSeconds(2)); // Kill runs no exit handlers
        System.Diagnostics.Process.GetCurrentProcess().Kill();
    }

    private static readonly LayoutRecovery Recovery = new(Paths.LocalState);
    private static bool _layoutStopped;

    /// <summary>
    /// WinUI threw "Layout cycle detected". From then on it lays out and draws none of Crew's windows, handled or not:
    /// the window froze, and came back black around the diff's lines (a WebView2 paints on its own) until Crew was
    /// started again. Crew restarts by itself (its tabs come back); while terminals run, or right after such a restart,
    /// a Windows notification asks instead, since a dialog in a window can't show any more.
    /// </summary>
    private static void LayoutStopped()
    {
        if (_layoutStopped) return;
        _layoutStopped = true;
        // WinUI names the elements that kept re-measuring only to a debugger: the scene, for finding the cause.
        string tab;
        try { tab = _main?.TabOnScreen ?? "none (main window not built)"; }
        catch (Exception ex) { tab = "unknown: " + ex.Message; }
        Log.Write($"layout stopped (layout cycle) on tab \"{tab}\", during {UiWatch.Now}");
        var running = Terminals.RunningCount;
        var last = Recovery.LastRestart;
        if (LayoutRecovery.Decide(running, last, DateTimeOffset.Now) == LayoutRecovery.Step.Restart)
        {
            Log.Write("layout stopped: no window can draw any more, restarting Crew");
            Recovery.Restarting(DateTimeOffset.Now);
            if (_ui?.TryEnqueue(DispatcherQueuePriority.Low, RestartNow) != true) RestartNow();
            return;
        }
        Log.Write($"layout stopped: no window can draw any more; asking to restart ({running} terminal(s) running, last restart for this {last:u})");
        Toasts.ShowLayoutStopped(running);
    }

    private static void QuitNow()
    {
        if (_quitting) return;
        _quitting = true;
        Terminals.CloseAll();
        Views.GitPage.PreviewServers.Dispose();
        _loop?.Stop();
        LocalApi.Stop();
        PhoneService.Close(); // the phone hears that this PC is off now
        _tray?.Dispose();
        _widget?.Close();
        _main?.CloseForQuit();
        Toasts.Unregister();
        Current.Exit();
    }
}
