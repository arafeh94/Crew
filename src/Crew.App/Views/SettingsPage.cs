using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>Settings, shown as a tab of the main window.</summary>
public sealed partial class SettingsPage
{
    private const string StoredSecret = "Stored — leave empty to keep";
    private readonly AppHost _host = AppHost.Instance;
    private readonly CrewSettings _s;

    // Jira
    private readonly TextBox _baseUrl = new() { Header = "Jira site" };
    // Microsoft account (Teams time clock): the connected work account and the team whose Shifts schedule holds the
    // time card. Crew's app registration is built in (TeamsClock.DefaultTenantId / DefaultClientId).
    private readonly SearchPicker _teamsTeam = new("\uE716", "Search your teams") { Placeholder = "Connect to pick a team" };
    private readonly TextBlock _teamsResult = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
    private string _teamsAccount = "";
    private List<Crew.Core.Teams.TeamInfo> _teamsList = [];
    private readonly TextBox _email = new() { Header = "Jira email" };
    private readonly PasswordBox _token = new() { Header = "Jira API token" };
    private readonly TextBox _projects = new() { Header = "Project keys (comma separated)" };
    private readonly TextBox _customStatuses = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 64, PlaceholderText = "Review & QA: In Review, In QA, Ready For QA   (or describe them, e.g. \"one for testing, one for planning\")" };
    private readonly TextBlock _jiraResult = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    // Team
    private readonly StackPanel _teamRows = new() { Spacing = 4 };
    private readonly NumberBox _staleDays = new() { Header = "Stale after (days without update)", Minimum = 1, Maximum = 60, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    private readonly TextBlock _teamResult = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    // Alerts
    private readonly NumberBox _poll = new() { Header = "Poll every (seconds, min 30)", Minimum = 30, Maximum = 3600, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    private readonly ToggleSwitch _ownChanges = new() { Header = "Alert me about my own changes" };

    // AI
    private readonly PasswordBox _relayKey = new() { Header = "Relay key (from: relay key add crew)" };
    /// <summary>Adds a model to the list: the same dropdown with search as the assignee picker.</summary>
    private readonly SearchPicker _model = new("", "Search models: name, provider, free, paid, local") { Placeholder = "Add a model", Command = true };
    private List<ModelChoice> _choices = [];
    /// <summary>The image viewer's AI model: the same models, one pick.</summary>
    private readonly SearchPicker _imageModel = new("", "Search models: pick one that can edit images") { Placeholder = "Not chosen" };
    private ModelRef? _imagePick;
    /// <summary>The Relay agent that builds widgets: "" = Relay's default route, else "provider/model".</summary>
    private readonly SearchPicker _widgetBuilder = new("", "Search agents: provider or model") { Placeholder = "Relay default" };
    private string _widgetBuilderPick = "";
    private readonly ToggleSwitch _fallback = new() { Header = "After the list, fall back to Auto (free → laptop Ollama)" };
    private readonly StackPanel _chainRows = new() { Spacing = 6 };
    private List<ModelRef> _chain = [];
    private readonly TextBlock _aiResult = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly ToggleSwitch _daily = new() { Header = "Daily team brief" };
    private readonly TimePicker _dailyAt = new() { Header = "Daily brief at", ClockIdentifier = "24HourClock", MinuteIncrement = 5 };

    // Projects: where Claude opens, and the git repos Crew reads
    private readonly TextBlock _gitResult = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    private readonly TextBlock _branchResult = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly TextBox _baseBranches = new() { Header = "Base branches for new work branches (comma separated, in order)", PlaceholderText = "app, uat, dev" };
    private readonly ComboBox _agentProvider = new() { Header = "Agent", MinWidth = 220 };
    private readonly TextBox _agentRunner = new() { Header = "Runner (optional)", PlaceholderText = "claude", MinWidth = 260 };
    private readonly StackPanel _commandRows = new() { Spacing = 8 };
    private readonly List<(ComboBox Program, ComboBox Project, TextBox Title, TextBox Command, CheckBox Merge, UIElement Row)> _commands = [];
    private readonly StackPanel _terminalRows = new() { Spacing = 8 };
    private readonly List<(TextBox Name, TextBox Command, ComboBox Folder, CheckBox CrewTools, RadioButton Default, UIElement Row)> _terminalProfiles = [];
    private readonly StackPanel _ruleRows = new() { Spacing = 8 };
    private readonly List<(List<TextBox> Words, Func<List<string>> Actions, UIElement Row)> _rules = [];

    /// <summary>
    /// A rule started from a notification (the Inbox's right-click Create rule): added as a new row, filled in, when
    /// Settings shows its Rules section. Saved with the rest on Save.
    /// </summary>
    public static Crew.Core.Settings.InboxRule? PendingRule { get; set; }
    private readonly TextBox _projectPaths = new() { Header = "Project folders (one per line)", AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 64, PlaceholderText = @"C:\code\my-app" };

    // General
    private readonly ToggleSwitch _startup = new() { Header = "Start with Windows" };
    private readonly ComboBox _theme = new() { Header = "Theme", MinWidth = 260 };
    private readonly ComboBox _boardLayout = new() { Header = "Board view", MinWidth = 260 };
    private readonly TextBox _reportPrompt = new()
    {
        Header = "Report prompt",
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 140,
        MaxHeight = 360,
    };
    private readonly ComboBox _widgetCorner = new() { Header = "Glance tile position", MinWidth = 200 };
    private readonly Slider _widgetOpacity = new() { Header = "Glance tile opacity (%)", Minimum = 20, Maximum = 100, StepFrequency = 5, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ToggleSwitch _apiOn = new() { Header = "Local API for other programs on this PC (127.0.0.1, no key)" };
    private readonly NumberBox _apiPort = new() { Header = "Local API port", Minimum = 1024, Maximum = 65535, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    private readonly TextBlock _extensionResult = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly TextBlock _apiStatus = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    private readonly TextBlock _saveResult = Text("", "CaptionTextBlockStyle", "SystemFillColorCriticalBrush");

    private sealed record TeamRow(string AccountId, string JiraName, CheckBox Check, TextBox Name, ComboBox Group);
    private readonly List<TeamRow> _team = [];

    /// <summary>Raised on Save or Cancel; the window closes the tab.</summary>
    public event Action? CloseRequested;

    public UIElement Root { get; }

    private Action<string>? _jump;

    /// <summary>Scrolls to a section by its tab's label (e.g. "Projects").</summary>
    public void ShowSection(string label)
    {
        if (label == "Rules" && PendingRule is { } draft)
        {
            PendingRule = null;
            AddRuleRow(draft, focus: true);
        }
        _jump?.Invoke(label);
    }

    /// <param name="onboarding">First run: only these steps (Onboarding.*), one page each, instead of the whole page.</param>
    public SettingsPage(IReadOnlyList<string>? onboarding = null)
    {
        _s = _host.SettingsStore.Load();
        // Picking a model adds it to the list (in order); the image model is a single choice.
        _model.Changed += tag =>
        {
            if (Ref(tag) is not { } r) return;
            if (_chain.All(x => x.Id != r.Id)) _chain.Add(r);
            RenderChain();
        };
        _imageModel.Changed += tag => _imagePick = Ref(tag);
        _widgetBuilder.Changed += tag => _widgetBuilderPick = tag;
        Root = onboarding is { Count: > 0 } ? Wizard(onboarding) : Layout();
        LoadValues();
        _ = LoadModelsAsync();
        _ = LoadStartupAsync();
    }



    private UIElement Layout()
    {
        var testJira = CrewButton("\uE703", "Test");
        testJira.Click += async (_, _) => await TestJiraAsync();
        var loadTeam = CrewButton("\uE716", "Load team");
        loadTeam.Click += async (_, _) => await LoadTeamAsync();
        var loadModels = CrewButton("\uE72C", "Reload");
        loadModels.Click += async (_, _) => await LoadModelsAsync();
        var testAi = CrewButton("\uE73E", "Test");
        var clearAi = CrewButton("\uE74D", "Clear saved AI answers");
        clearAi.Click += (_, _) =>
        {
            AppHost.Instance.ClearAiCache();
            _aiResult.Text = "Saved AI answers cleared. The next request asks the AI again.";
        };
        testAi.Click += async (_, _) => await TestAiAsync();
        var addProject = CrewButton("\uE8B7", "Add");
        addProject.Click += async (_, _) => await AddProjectAsync();
        var checkGit = CrewButton("\uE73E", "Check");
        checkGit.Click += async (_, _) => await CheckGitAsync();
        var extension = CrewButton("\uE896", "Install browser extension");
        extension.Click += (_, _) => InstallExtension();
        var save = CrewButton("\uE74E", "Save", primary: true);
        save.Click += async (_, _) => await SaveAsync();
        var cancel = CrewButton("\uE711", "Cancel", text: true);
        cancel.Click += (_, _) => CloseRequested?.Invoke();

        var panel = new StackPanel { Spacing = 24, Padding = new Thickness(24, 16, 24, 24), HorizontalAlignment = HorizontalAlignment.Stretch };
        FrameworkElement secJira, secTeam, secAlerts, secRules, secAi, secWidgets, secProjects, secTerminals, secTeams, secGeneral;
        panel.Children.Add(Text("Settings", "TitleTextBlockStyle"));
        panel.Children.Add(secJira = Section("Jira", _baseUrl, _email, _token, _projects, Row(testJira, _jiraResult), CustomStatusesBox(),
            Text("Each line adds a tile to the board's status filter that shows issues in any of those statuses. Use the exact status names from Jira, or describe the filters you want in your own words and press the lightning button: the AI writes the lines from your projects' real statuses.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush")));
        panel.Children.Add(secTeam = Section("Team",
            Row(loadTeam, _teamResult),
            Text("Tick the people to watch. You can shorten their names (toasts use them) and put people in groups to filter by.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            _teamRows, _staleDays));
        panel.Children.Add(secAlerts = Section("Alerts", _poll, _ownChanges));
        panel.Children.Add(secRules = Section("Rules",
            Text("Like email rules: a notification whose title or text contains these words gets the rule's actions. It can go to an Inbox tab (Focused, Favorites or one you name), be marked read or important, arrive without sound, not notify you, or be deleted. Right-click a notification and pick Create rule to start one from it, or describe what you want and press the lightning button: the AI writes the rules from your real notifications.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            RulesAiBox(), _ruleRows, AddRuleButton()));
        panel.Children.Add(secAi = Section("AI analysis", _relayKey,
            Text("Models, tried in order. If one fails Crew uses the next: limits lock it until they reset, broken models are stopped until you re-enable them.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            _chainRows, Row(_model.Root, loadModels), _fallback,
            Labelled("Image model (the image viewer's AI button)", _imageModel.Root),
            Row(testAi, clearAi, _aiResult), _daily, _dailyAt, _reportPrompt));
        panel.Children.Add(secWidgets = Section("Widgets",
            Labelled("Widget builder (the agent that builds widgets from the widget launcher)", _widgetBuilder.Root),
            Text("Pack saves a widget's files as a .zip to share or keep (not what it saved, such as keys). Unpack installs one as a new widget.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            WidgetPacks.List(),
            Text("Install adds a widget as a pinned tab; then it's yours: change it by asking. ✓ Installed shows Reinstall and Remove.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            GalleryCards.Build()));
        MentionPopup.AttachPlaceholders(_reportPrompt, () => ReportPlaceholders);
        panel.Children.Add(secProjects = Section("Projects",
            Text("Where your project code is. \"Open with Claude\" on an issue starts Claude Code in one of these folders, ready to plan the task (it asks which when there are several). Folders that are git repos are also read for branches and commits that name an issue key (e.g. INSTRUCT-24) and whether they are merged into the base branches below, so the AI knows what really shipped. \"Create git branch\" on an issue makes a branch from one of the base branches below and pushes it; Crew never switches branches or changes your files.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            _projectPaths, Row(addProject, checkGit, _gitResult),
            _colorRows,
            _baseBranches,
            Row(DetectBranchesButton(), _branchResult),
            Row(_agentProvider, _agentRunner),
            Text("Commands", "BodyStrongTextBlockStyle"),
            Text("Saved commands per project, run from the Run button on the home page. With an agent, the command is its first message; with Terminal or PowerShell it runs in the project folder. Either way it opens in a Terminal tab, which stays when it ends. Tick Merge to also offer a command on the merge button of that project's pull requests; it can use {pr}, {title}, {head}, {base}, {repo}, {url} and {issue}.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            _commandRows, AddCommandButton(),
            Text("\"Open with Claude\" starts the agent in a new terminal with the task. The agent decides which options Crew passes. The runner is what you type to start it, when that isn't just the agent's name: a program, a PowerShell profile command or a launcher (e.g. claude-work, ori claude).", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush")));
        panel.Children.Add(secTerminals = Section("Terminals",
            Text("The terminals the tab bar offers: + opens the default one, the arrow beside it lists them all. A command is a program and its arguments (pwsh -NoLogo, cmd, wsl, claude); a PowerShell profile command works too. Inputs like {branch} are asked when it opens. Crew tools gives a Claude Code terminal Crew's own tools (open issues and diffs in Crew, Jira, pull requests).", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            _terminalRows, AddTerminalButton()));
        var teamsConnect = CrewButton("\uE77B", "Connect", primary: true);
        teamsConnect.Click += async (_, _) => await TeamsConnectAsync();
        var teamsOut = CrewButton("\uE711", "Disconnect", text: true);
        teamsOut.Click += async (_, _) =>
        {
            await Services.TeamsClock.Instance.SignOutAsync();
            _teamsAccount = ""; _teamsList = []; _teamsTeam.Set([], "");
            _teamsResult.Text = "Disconnected. Save to turn the clock off.";
        };
        panel.Children.Add(secTeams = Section("Microsoft account",
            Text("Connect your work Microsoft account to clock in and out of the Teams Shifts time clock from Crew's top bar. Windows keeps the sign-in; Crew never sees your password.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            Row(teamsConnect, teamsOut, _teamsResult),
            Labelled("Team (its Shifts schedule holds your time card)", _teamsTeam.Root)));
        // The first-run steps again, filled with what's set now (unsaved changes on this page are dropped).
        var setup = CrewButton("", "Run setup");
        setup.Click += (_, _) => { CloseRequested?.Invoke(); App.RunSetup(); };
        panel.Children.Add(secGeneral = Section("General", UpdateRow(), setup, _theme, _boardLayout, _widgetCorner, _widgetOpacity, _startup, _apiOn, _apiPort, _apiStatus,
            Text("The Crew links extension for Edge and Chrome opens Jira issue links in Crew and adds a Crew button to Jira's issue view. It needs the Local API.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            extension, _extensionResult));

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(24, 12, 24, 16), Children = { _saveResult, save, cancel } };
        _saveResult.VerticalAlignment = VerticalAlignment.Center;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scroll = new ScrollViewer
        {
            Content = panel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        // Opened at a section (the Pull Requests page's Add repo opens Projects): scrolled there once it's laid out.
        _jump = label =>
        {
            FrameworkElement? target = label switch
            {
                "Jira" => secJira, "Team" => secTeam, "Alerts" => secAlerts, "Rules" => secRules, "AI" => secAi, "Widgets" => secWidgets,
                "Projects" => secProjects, "Terminals" => secTerminals, "Microsoft" => secTeams, "General" => secGeneral, _ => null,
            };
            if (target is null) return;
            void Go() => scroll.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                scroll.ChangeView(null, Math.Max(0, target.TransformToVisual(panel).TransformPoint(new Windows.Foundation.Point(0, 0)).Y - 8), null, disableAnimation: true));
            if (scroll.IsLoaded) { Go(); return; }
            void Once(object sender, RoutedEventArgs e) { scroll.Loaded -= Once; Go(); }
            scroll.Loaded += Once;
        };
        // The same segmented tabs as the board and issue pages: jump to a section, follow the scroll.
        var tabs = SectionTabs(scroll, panel,
        [
            ("", "Jira", () => secJira),
            ("", "Team", () => secTeam),
            ("", "Alerts", () => secAlerts),
            ("\uE71C", "Rules", () => secRules),
            ("", "AI", () => secAi),
            ("", "Widgets", () => secWidgets),
            ("", "Projects", () => secProjects),
            ("\uE756", "Terminals", () => secTerminals),
            ("", "Microsoft", () => secTeams),
            ("", "General", () => secGeneral),
        ], new Thickness(24, 12, 24, 0));
        Grid.SetRow(scroll, 1);
        Grid.SetRow(footer, 2);
        root.Children.Add(tabs);
        root.Children.Add(scroll);
        root.Children.Add(footer);
        return root;
    }

    /// <summary>
    /// The custom status filters box with the AI button inside it, top right: it turns what is written (a description
    /// or rough lines) into "Name: Status, Status" lines using the projects' real statuses. Nothing is saved until Save.
    /// </summary>
    private UIElement CustomStatusesBox()
    {
        _customStatuses.Padding = new Thickness(10, 6, 48, 6); // room for the button
        var write = IconButton("", "Write the filters with AI");
        write.Width = write.Height = 32;
        write.HorizontalAlignment = HorizontalAlignment.Right;
        write.VerticalAlignment = VerticalAlignment.Top;
        write.Margin = new Thickness(0, 4, 6, 0);
        var result = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        result.TextWrapping = TextWrapping.Wrap;
        result.Visibility = Visibility.Collapsed;
        write.Click += async (_, _) =>
        {
            write.IsEnabled = _customStatuses.IsEnabled = false;
            result.Visibility = Visibility.Visible;
            result.Foreground = Brush("TextFillColorSecondaryBrush");
            result.Text = "Writing the filters with AI…";
            try
            {
                var (filters, error) = await _host.WriteStatusFiltersAsync(_customStatuses.Text, CancellationToken.None);
                if (filters is not null)
                {
                    _customStatuses.Text = Crew.Core.Board.BoardFilter.FormatCustom(filters);
                    result.Text = $"✓ {filters.Count} filter{(filters.Count == 1 ? "" : "s")} written. Check them, then Save.";
                }
                else
                {
                    result.Foreground = Brush("SystemFillColorCriticalBrush");
                    result.Text = "AI couldn't write the filters: " + error;
                }
            }
            catch (Exception ex)
            {
                result.Foreground = Brush("SystemFillColorCriticalBrush");
                result.Text = "AI couldn't write the filters: " + ex.Message;
            }
            finally { write.IsEnabled = _customStatuses.IsEnabled = true; }
        };
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Custom status filters (one per line: Name: Status, Status)" },
                new Grid { Children = { _customStatuses, write } },
                result,
            },
        };
    }

    private static FrameworkElement Section(string title, params UIElement[] children)
    {
        var p = new StackPanel { Spacing = 12 };
        p.Children.Add(Text(title, "SubtitleTextBlockStyle"));
        foreach (var c in children) p.Children.Add(c);
        return Card(p);
    }

    private static StackPanel Row(params UIElement[] children)
    {
        // Next to a labelled field (e.g. a dropdown with a header), line buttons up with the field, not the label.
        static bool Field(UIElement c) => c is ComboBox or AutoSuggestBox or TextBox;
        static bool Labelled(UIElement c) => c is ComboBox { Header: not null } or AutoSuggestBox { Header: not null } or TextBox { Header: not null };
        var labelled = children.Any(Labelled);
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var c in children)
        {
            if (c is FrameworkElement f && !Field(c)) f.VerticalAlignment = labelled ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            p.Children.Add(c);
        }
        return p;
    }

    private void LoadValues()
    {
        _baseUrl.Text = _s.JiraBaseUrl;
        _teamsAccount = _s.TeamsAccount;
        _teamsList = _s.TeamsTeamId.Length > 0 ? [new(_s.TeamsTeamId, _s.TeamsTeamName)] : [];
        _teamsTeam.Set(_teamsList.Select(t => new SearchPicker.Choice(t.Id, t.Name)).ToList(), _s.TeamsTeamId);
        _teamsResult.Text = _teamsAccount.Length > 0 ? "Connected as " + _teamsAccount : "Not connected";
        _email.Text = _s.JiraEmail;
        if (_host.Secrets.Get(SecretNames.Jira) != null) _token.PlaceholderText = StoredSecret;
        _projects.Text = string.Join(", ", _s.ProjectKeys);
        foreach (var m in _s.Team) AddTeamRow(m.AccountId, m.DisplayName, m.DisplayName, true, m.Group);
        _staleDays.Value = _s.StaleDays;
        _poll.Value = _s.EffectivePollSeconds;
        _ownChanges.IsOn = _s.AlertOnMyChanges;
        if (_host.Secrets.Get(SecretNames.Relay) != null) _relayKey.PlaceholderText = StoredSecret;
        _fallback.IsOn = _s.AiFallbackToAuto;
        _chain = _s.AiChain.Count > 0 ? _s.AiChain.ToList()
            : _s.AiProvider is not null ? [new ModelRef(_s.AiProvider, _s.AiModel)]
            : [new ModelRef(null, null)];
        RenderChain();
        _imagePick = _s.ImageModel;
        _widgetBuilderPick = _s.WidgetBuilder ?? "";
        FillModelPickers();
        _daily.IsOn = _s.DailyBrief;
        _dailyAt.Time = _s.DailyBriefAt.ToTimeSpan();
        _startup.IsOn = _s.StartWithWindows;
        _widgetOpacity.Value = Math.Clamp(_s.WidgetOpacity, 20, 100);
        foreach (var (key, label) in new[] { ("BottomRight", "Bottom right"), ("BottomLeft", "Bottom left"), ("TopRight", "Top right"), ("TopLeft", "Top left"), ("Custom", "Custom (where you dragged it)") })
        {
            var item = new ComboBoxItem { Content = label, Tag = key };
            _widgetCorner.Items.Add(item);
            if (key == _s.WidgetCorner) _widgetCorner.SelectedItem = item;
        }
        _widgetCorner.SelectedItem ??= _widgetCorner.Items[0];
        foreach (var name in Theme.Names)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var p = name == Theme.System ? null : Theme.All.First(x => x.Name == name);
            if (p is not null)
                foreach (var hex in new[] { p.Page, p.Card, p.Accent })
                    row.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Theme.Parse(hex)), BorderBrush = Brush("CrewDivider"), BorderThickness = new Thickness(1) });
            row.Children.Add(new TextBlock { Text = name == Theme.System ? "System (follows Windows)" : name });
            var item = new ComboBoxItem { Content = row, Tag = name };
            _theme.Items.Add(item);
            if (string.Equals(name, _s.Theme, StringComparison.OrdinalIgnoreCase)) _theme.SelectedItem = item;
        }
        _theme.SelectedItem ??= _theme.Items[0];
        foreach (var (key, label) in new[] { ("list", "List (one card per person, stacked)"), ("grid", "Grid (cards side by side)") })
        {
            var item = new ComboBoxItem { Content = label, Tag = key };
            _boardLayout.Items.Add(item);
            if (string.Equals(key, _s.BoardLayout, StringComparison.OrdinalIgnoreCase)) _boardLayout.SelectedItem = item;
        }
        _boardLayout.SelectedItem ??= _boardLayout.Items[0];
        _customStatuses.Text = Crew.Core.Board.BoardFilter.FormatCustom(_s.CustomStatusFilters);
        _reportPrompt.Text = _s.ReportPrompt.Replace("\r\n", "\r").Replace("\n", "\r");
        foreach (var (id, label) in ClaudeLauncher.Providers)
        {
            var item = new ComboBoxItem { Content = label, Tag = id };
            _agentProvider.Items.Add(item);
            if (id == _s.AgentProvider) _agentProvider.SelectedItem = item;
        }
        _agentProvider.SelectedItem ??= _agentProvider.Items[0];
        // The runner is a terminal command: only the CLIs take one.
        void RunnerFor()
        {
            var id = (_agentProvider.SelectedItem as ComboBoxItem)?.Tag as string ?? "claude";
            _agentRunner.IsEnabled = ClaudeLauncher.IsCli(id);
            _agentRunner.PlaceholderText = ClaudeLauncher.IsCli(id) ? id : "not used by apps";
        }
        _agentProvider.SelectionChanged += (_, _) => RunnerFor();
        RunnerFor();
        _agentRunner.Text = _s.AgentRunner;
        _baseBranches.Text = string.Join(", ", _s.BaseBranches);
        _projectPaths.Text = string.Join("\r", _s.ProjectPaths);
        foreach (var c in _s.ProjectCommands) AddCommandRow(c);
        foreach (var p in Terminals.Profiles(_s)) AddTerminalRow(p);
        foreach (var r in _s.InboxRules) AddRuleRow(r);
        // New or removed folders show up in the commands' project lists.
        _projectPaths.LostFocus += (_, _) =>
        {
            foreach (var c in _commands) FillProjects(c.Project, c.Project.SelectedItem is ComboBoxItem { Tag: string sel } ? sel : null);
            foreach (var t in _terminalProfiles) FillProjects(t.Folder, t.Folder.SelectedItem is ComboBoxItem { Tag: string sel } ? sel : null, UserFolder);
            RenderColors();
        };
        _colors = new(_s.ProjectColors, StringComparer.OrdinalIgnoreCase);
        RenderColors();
        _apiOn.IsOn = _s.ApiEnabled;
        _apiPort.Value = _s.ApiPort;
        _apiStatus.Text = LocalApi.Status + " · see README → Local API";
        FillModels([], null);
    }

    /// <summary>The typed group, or the picked one; null when empty.</summary>
    private static string? GroupOf(ComboBox box) =>
        !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim()
        : box.SelectedItem is string s && !string.IsNullOrWhiteSpace(s) ? s.Trim()
        : null;

    private void AddTeamRow(string accountId, string jiraName, string displayName, bool isChecked, string? group = null)
    {
        var check = new CheckBox { IsChecked = isChecked, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBox { Text = displayName, Width = 220 };
        // Type a new group or pick one already used by someone else.
        var groupBox = new ComboBox { IsEditable = true, PlaceholderText = "Group", Width = 160 };
        // An editable ComboBox drops Text set before its template loads, so the saved group is a selected item too.
        if (!string.IsNullOrWhiteSpace(group))
        {
            groupBox.Items.Add(group);
            groupBox.SelectedItem = group;
            groupBox.Loaded += (_, _) => { if (string.IsNullOrEmpty(groupBox.Text)) groupBox.Text = group; };
        }
        groupBox.DropDownOpened += (_, _) =>
        {
            var typed = groupBox.Text;
            groupBox.Items.Clear();
            foreach (var g in _team.Select(t => GroupOf(t.Group)).OfType<string>()
                         .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase))
                groupBox.Items.Add(g);
            groupBox.Text = typed;
        };
        var jira = Text(jiraName == displayName ? "" : jiraName, "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
        jira.VerticalAlignment = VerticalAlignment.Center;
        _teamRows.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { check, name, groupBox, jira } });
        _team.Add(new TeamRow(accountId, jiraName, check, name, groupBox));
    }

    private string? EnteredToken() => string.IsNullOrEmpty(_token.Password) ? _host.Secrets.Get(SecretNames.Jira) : _token.Password;
    private string? EnteredRelayKey() => string.IsNullOrEmpty(_relayKey.Password) ? _host.Secrets.Get(SecretNames.Relay) : _relayKey.Password;
    private static List<string> SplitList(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private JiraClient? EnteredJira(TextBlock result)
    {
        var token = EnteredToken();
        if (string.IsNullOrWhiteSpace(_email.Text) || string.IsNullOrEmpty(token) || !Uri.TryCreate(_baseUrl.Text.Trim(), UriKind.Absolute, out _))
        {
            result.Text = "Fill in the Jira site, email and API token first.";
            return null;
        }
        return new JiraClient(new HttpClient { Timeout = TimeSpan.FromSeconds(20) }, _baseUrl.Text.Trim(), _email.Text.Trim(), token);
    }

    private async Task<bool> TestJiraAsync()
    {
        if (EnteredJira(_jiraResult) is not { } jira) return false;
        _jiraResult.Text = "Connecting…";
        try
        {
            var me = await jira.MyselfAsync(CancellationToken.None);
            _s.MyAccountId = me.AccountId;
            _s.MyDisplayName = me.DisplayName;
            _jiraResult.Text = $"Connected as {me.DisplayName}";
            return true;
        }
        catch (Exception ex) { _jiraResult.Text = ex is JiraException je ? je.Message : "Can't reach Jira: " + ex.Message; return false; }
    }

    private async Task LoadTeamAsync()
    {
        if (EnteredJira(_teamResult) is not { } jira) return;
        _teamResult.Text = "Loading…";
        try
        {
            var users = new Dictionary<string, JiraUser>();
            foreach (var p in SplitList(_projects.Text))
                foreach (var u in await jira.AssignableUsersAsync(p, CancellationToken.None))
                    users.TryAdd(u.AccountId, u);
            var known = _team.Select(t => t.AccountId).ToHashSet();
            foreach (var u in users.Values.OrderBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase))
                if (!known.Contains(u.AccountId)) AddTeamRow(u.AccountId, u.DisplayName, u.DisplayName, false);
            _teamResult.Text = $"{users.Count} people can be assigned in {string.Join(", ", SplitList(_projects.Text))}";
        }
        catch (Exception ex) { _teamResult.Text = ex is JiraException je ? je.Message : "Can't reach Jira: " + ex.Message; }
    }

    private async Task LoadModelsAsync()
    {
        var key = EnteredRelayKey();
        if (string.IsNullOrEmpty(key)) { _aiResult.Text = "Enter the Relay key to list models."; return; }
        _aiResult.Text = "Loading models…";
        try
        {
            // Off the UI thread: the first MCP connection does slow one-time setup.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var list = await Task.Run(async () =>
            {
                await using var relay = new RelayClient(RelayClient.DefaultEndpoint, key);
                return await relay.ModelsAsync(CancellationToken.None);
            });
            Log.Write($"timing: relay models loaded in {sw.ElapsedMilliseconds} ms");
            FillModels(ModelCatalog.Build(list, _s.LocalProviders), null);
            _aiResult.Text = "";
        }
        catch (Exception ex) { _aiResult.Text = ex is HttpRequestException ? RelayClient.NotRunning : ex.Message; }
    }

    private void FillModels(IReadOnlyList<ModelChoice> choices, ModelChoice? keep)
    {
        // Every model can be picked, paid ones included.
        _choices = choices.Count == 0 ? [new ModelChoice(ModelCatalog.AutoLabel, null, null, true, false, "")] : choices.ToList();
        FillModelPickers();
    }

    /// <summary>Both model dropdowns: models under their provider, with free / paid / local on the right.</summary>
    private void FillModelPickers()
    {
        var list = _choices.Select(c => new SearchPicker.Choice(Id(c), c.IsAuto ? c.Label : c.Model ?? "", c.IsAuto ? null : c.Provider, c.IsAuto ? null : Kind(c))).ToList();
        _model.Set(list, "");
        var images = list.Where(c => c.Tag != "auto").ToList();
        // The saved image model shows even before the models are loaded (or if Relay no longer lists it).
        if (_imagePick is { IsAuto: false } pick && images.All(c => c.Tag != pick.Id))
            images.Insert(0, new SearchPicker.Choice(pick.Id, pick.Model ?? "", pick.Provider, null));
        _imageModel.Set(images, _imagePick?.Id ?? "");
        var agents = new List<SearchPicker.Choice> { new("", "Relay default") };
        agents.AddRange(images);
        if (_widgetBuilderPick.Length > 0 && agents.All(c => c.Tag != _widgetBuilderPick))
            agents.Insert(1, new SearchPicker.Choice(_widgetBuilderPick, _widgetBuilderPick));
        _widgetBuilder.Set(agents, _widgetBuilderPick);
    }

    private static string Id(ModelChoice c) => new ModelRef(c.Provider, c.Model).Id;

    private ModelRef? Ref(string tag) =>
        tag == "auto" ? new ModelRef(null, null)
        : _choices.FirstOrDefault(c => Id(c) == tag) is { } m ? new ModelRef(m.Provider, m.Model)
        : _imagePick is { } p && p.Id == tag ? p : null;

    private string Kind(ModelChoice c)
    {
        var local = _s.LocalProviders.Contains(c.Provider!, StringComparer.OrdinalIgnoreCase);
        return (local ? "local" : c.Selectable ? "free" : "paid") + (c.Offline ? " · offline" : "");
    }

    /// <summary>Windows' sign-in window for the work Microsoft account, then the user's teams for the picker.</summary>
    private async Task TeamsConnectAsync()
    {
        _teamsResult.Text = "Connecting…";
        try
        {
            var clock = Services.TeamsClock.Instance;
            _teamsAccount = await clock.SignInAsync();
            _teamsResult.Text = "Connected as " + _teamsAccount + ". Loading your teams…";
            _teamsList = (await clock.Client(account: _teamsAccount).TeamsAsync(CancellationToken.None)).ToList();
            var keep = _teamsList.Any(t => t.Id == _teamsTeam.Selected) ? _teamsTeam.Selected : _teamsList.Count == 1 ? _teamsList[0].Id : "";
            _teamsTeam.Set(_teamsList.Select(t => new SearchPicker.Choice(t.Id, t.Name)).ToList(), keep);
            _teamsResult.Text = _teamsList.Count == 0
                ? $"Connected as {_teamsAccount}, but you aren't in any team."
                : $"Connected as {_teamsAccount}. Pick the team, then Save.";
        }
        catch (Exception ex)
        {
            _teamsResult.Text = ex.Message;
            Services.Log.Write("teams connect: " + ex.Message);
        }
    }

    /// <summary>A small header over a picker (pickers have none of their own).</summary>
    private static StackPanel Labelled(string header, UIElement picker) =>
        new() { Spacing = 6, Children = { new TextBlock { Text = header }, picker } };

    /// <summary>The ordered model list with health, move up/down, remove and re-enable.</summary>
    private void RenderChain()
    {
        _chainRows.Children.Clear();
        if (_chain.Count == 0)
        {
            _chainRows.Children.Add(Text("No models: Crew uses Auto.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            return;
        }
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < _chain.Count; i++)
        {
            var index = i;
            var m = _chain[i];
            var state = AppHost.Instance.State.GetModelState(m.Id);
            var (status, brush) = state switch
            {
                { Disabled: true } => ($"stopped: {state.Reason}", "SystemFillColorCriticalBrush"),
                { Until: { } u } when u > now => ($"locked until {u.ToLocalTime():ddd HH:mm}", "SystemFillColorCautionBrush"),
                _ => ("ok", "SystemFillColorSuccessBrush"),
            };

            var label = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(new TextBlock { Text = $"{i + 1}.  {m}", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var st = Text(status, "CaptionTextBlockStyle", brush);
            st.MaxLines = 2;
            label.Children.Add(st);

            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            if (state is not null && status != "ok")
            {
                var enable = CrewButton("\uE72C", "Re-enable", text: true);
                enable.Click += (_, _) => { AppHost.Instance.ReEnableModel(m.Id); RenderChain(); };
                tools.Children.Add(enable);
            }
            var up = IconButton("\uE70E", "Move up");
            up.IsEnabled = i > 0;
            up.Click += (_, _) => { (_chain[index - 1], _chain[index]) = (_chain[index], _chain[index - 1]); RenderChain(); };
            var down = IconButton("\uE70D", "Move down");
            down.IsEnabled = i < _chain.Count - 1;
            down.Click += (_, _) => { (_chain[index + 1], _chain[index]) = (_chain[index], _chain[index + 1]); RenderChain(); };
            var remove = IconButton("\uE711", "Remove");
            remove.Click += (_, _) => { _chain.RemoveAt(index); RenderChain(); };
            tools.Children.Add(up);
            tools.Children.Add(down);
            tools.Children.Add(remove);

            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 6, 6, 6), Background = Brush("CrewPageBackground"), CornerRadius = new CornerRadius(6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(label);
            Grid.SetColumn(tools, 1);
            row.Children.Add(tools);
            _chainRows.Children.Add(row);
        }
    }

    private CrewSettings AiSettingsFromForm() => new()
    {
        AiChain = _chain.ToList(),
        AiFallbackToAuto = _fallback.IsOn,
        LocalProviders = _s.LocalProviders,
    };
    private async Task TestAiAsync()
    {
        var key = EnteredRelayKey();
        if (string.IsNullOrEmpty(key)) { _aiResult.Text = "Enter the Relay key first."; return; }
        _aiResult.Text = "Asking…";
        var settings = AiSettingsFromForm();
        var r = await Task.Run(async () =>
        {
            await using var relay = new RelayClient(RelayClient.DefaultEndpoint, key);
            return await new BriefService(relay).TestAsync(settings, CancellationToken.None);
        });
        _aiResult.Text = r.Error is null
            ? $"{(r.Answer ?? "").Trim().TrimEnd('.').ToLowerInvariant()} · {r.Provider}/{r.Model} · {r.DurationMs / 1000.0:0.#}s"
            : r.Error;
    }

    private async Task LoadStartupAsync()
    {
        try
        {
            var task = await StartupTask.GetAsync("CrewStartup");
            _startup.IsOn = task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
            if (task.State is StartupTaskState.DisabledByUser or StartupTaskState.DisabledByPolicy)
                _startup.Header = "Start with Windows (turned off in Task Manager → Startup apps)";
        }
        catch (Exception) { _startup.IsEnabled = false; } // not packaged
    }

    /// <summary>Copies the extension to a folder the browser can load, puts the folder on the clipboard and opens the extensions page.</summary>
    private void InstallExtension()
    {
        _extensionResult.Visibility = Visibility.Visible;
        try
        {
            BrowserExtension.Write(_s.ApiPort);
        }
        catch (Exception ex)
        {
            _extensionResult.Text = "Couldn't copy the extension: " + ex.Message;
            return;
        }
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(BrowserExtension.Folder);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        var browser = BrowserExtension.OpenExtensionsPage();
        _extensionResult.Text = browser switch
        {
            null => $"Couldn't open your default browser. Open its extensions page, then load the folder below (the path is on the clipboard):\n{BrowserExtension.Folder}",
            { IsFirefox: true } => $"In the Firefox page that just opened: click Load Temporary Add-on…, paste the folder path (it's on the clipboard) and pick manifest.json. Firefox drops add-ons loaded this way when it restarts; click this button again after a restart.\n{BrowserExtension.Folder}",
            _ => $"In the {browser.Name} extensions page that just opened: turn on Developer mode, click Load unpacked and paste the folder path (it's on the clipboard):\n{BrowserExtension.Folder}",
        };
    }

    /// <param name="close">Close the page after saving (not between onboarding steps).</param>
    private async Task<bool> SaveAsync(bool close = true)
    {
        _saveResult.Text = "";
        if (!Uri.TryCreate(_baseUrl.Text.Trim(), UriKind.Absolute, out _)) { _saveResult.Text = "The Jira site must be a URL."; return false; }
        var projects = SplitList(_projects.Text);
        if (projects.Count == 0) { _saveResult.Text = "Add at least one project key."; return false; }

        var ai = AiSettingsFromForm();
        // A different Jira login is a different "me": read it again below.
        var loginChanged = !string.Equals(_s.JiraBaseUrl, _baseUrl.Text.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_s.JiraEmail, _email.Text.Trim(), StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(_token.Password) && _token.Password != _host.Secrets.Get(SecretNames.Jira));
        _s.JiraBaseUrl = _baseUrl.Text.Trim().TrimEnd('/');
        _s.TeamsAccount = _teamsAccount;
        _s.TeamsTeamId = _teamsAccount.Length > 0 ? _teamsTeam.Selected : "";
        _s.TeamsTeamName = _teamsList.FirstOrDefault(t => t.Id == _s.TeamsTeamId)?.Name ?? "";
        _s.JiraEmail = _email.Text.Trim();
        _s.ProjectKeys = projects.Select(p => p.ToUpperInvariant()).ToList();
        _s.CustomStatusFilters = Crew.Core.Board.BoardFilter.ParseCustom(_customStatuses.Text);
        _s.ReportPrompt = _reportPrompt.Text.Replace("\r", "\n").Trim();
        _s.ReportAnchors = _host.SettingsStore.Load().ReportAnchors; // set from reports, not this page
        _s.BoardLayout = (_boardLayout.SelectedItem as ComboBoxItem)?.Tag as string ?? "list";
        _s.Team = _team.Where(t => t.Check.IsChecked == true)
            .Select(t => new TeamMember(t.AccountId, string.IsNullOrWhiteSpace(t.Name.Text) ? t.JiraName : t.Name.Text.Trim(),
                GroupOf(t.Group)))
            .ToList();
        _s.StaleDays = double.IsNaN(_staleDays.Value) ? 3 : (int)_staleDays.Value;
        _s.PollSeconds = double.IsNaN(_poll.Value) ? 60 : Math.Max(30, (int)_poll.Value);
        _s.AlertOnMyChanges = _ownChanges.IsOn;
        _s.AiChain = ai.AiChain;
        _s.AiProvider = null; // replaced by the chain
        _s.AiModel = null;
        _s.AiFallbackToAuto = _fallback.IsOn;
        _s.ImageModel = _imagePick;
        _s.WidgetBuilder = _widgetBuilderPick.Length > 0 ? _widgetBuilderPick : null;
        _s.DailyBrief = _daily.IsOn;
        _s.DailyBriefAt = TimeOnly.FromTimeSpan(_dailyAt.Time);
        _s.StartWithWindows = _startup.IsOn;
        _s.WidgetOpacity = (int)_widgetOpacity.Value;
        _s.WidgetCorner = (_widgetCorner.SelectedItem as ComboBoxItem)?.Tag as string ?? "BottomRight";
        var oldTheme = _s.Theme;
        _s.Theme = (_theme.SelectedItem as ComboBoxItem)?.Tag as string ?? new CrewSettings().Theme;
        _s.ProjectPaths = ProjectLines();
        _s.ProjectColors = _colors.Where(c => ProjectLines().Any(l => System.IO.Path.GetFileName(l.TrimEnd('\\', '/')).Equals(c.Key, StringComparison.OrdinalIgnoreCase)))
            .ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase);
        _s.AgentProvider = (_agentProvider.SelectedItem as ComboBoxItem)?.Tag as string ?? "claude";
        _s.AgentRunner = _agentRunner.Text.Trim();
        _s.ProjectCommands = _commands
            .Select(c => new ProjectCommand
            {
                Program = (c.Program.SelectedItem as ComboBoxItem)?.Tag as string ?? "terminal",
                Project = (c.Project.SelectedItem as ComboBoxItem)?.Tag as string ?? "",
                Title = c.Title.Text.Trim(),
                Command = c.Command.Text.Trim(),
                Merge = c.Merge.IsChecked == true,
            })
            .Where(c => c.Command.Length > 0)
            .ToList();
        var terminals = _terminalProfiles
            .Select(t => new TerminalProfile
            {
                Name = t.Name.Text.Trim(),
                Command = t.Command.Text.Trim(),
                Folder = (t.Folder.SelectedItem as ComboBoxItem)?.Tag as string ?? "",
                Default = t.Default.IsChecked == true,
                CrewTools = t.CrewTools.IsChecked == true,
            })
            .Where(t => t.Command.Length > 0)
            .ToList();
        if (terminals.Count > 0 && !terminals.Any(t => t.Default)) terminals[0].Default = true; // + always has one to open
        _s.TerminalProfiles = terminals;
        _s.InboxRules = _rules
            .Select(r => Crew.Core.Settings.InboxRule.Of(r.Words.Select(w => w.Text), r.Actions()))
            .OfType<Crew.Core.Settings.InboxRule>()
            .DistinctBy(r => string.Join("\n", r.Conditions.Concat(r.Actions)).ToLowerInvariant())
            .ToList();
        var bases = SplitList(_baseBranches.Text);
        _s.BaseBranches = bases.Count > 0 ? bases : ["main"];
        _s.ApiEnabled = _apiOn.IsOn;
        _s.ApiPort = double.IsNaN(_apiPort.Value) ? Crew.Core.Api.ApiServer.DefaultPort : (int)_apiPort.Value;

        if (loginChanged) { _s.MyAccountId = null; _s.MyDisplayName = null; }
        if ((_s.MyAccountId is null || _s.MyDisplayName is null) && EnteredJira(_saveResult) is { } jira)
        {
            try
            {
                var me = await jira.MyselfAsync(CancellationToken.None);
                _s.MyAccountId = me.AccountId;
                _s.MyDisplayName = me.DisplayName;
            }
            catch (Exception) { /* Test connection reports this; saving still works */ }
            _saveResult.Text = "";
        }

        // Changed from the main window since this page opened: keep what is on disk.
        var onDisk = _host.SettingsStore.Load();
        _s.FeedColumns = onDisk.FeedColumns;
        _s.BoardMineOnly = onDisk.BoardMineOnly;
        _s.BoardUnassigned = onDisk.BoardUnassigned;
        _s.BoardMember = onDisk.BoardMember;
        _s.BoardGroup = onDisk.BoardGroup;
        _s.BoardStatus = onDisk.BoardStatus;
        _s.BoardType = onDisk.BoardType;
        _s.IssueBranches = onDisk.IssueBranches;
        _s.MergeMethod = onDisk.MergeMethod;
        _s.PinnedTabs = onDisk.PinnedTabs;
        _s.InboxMineOnly = onDisk.InboxMineOnly;
        _s.InboxView = onDisk.InboxView;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // The settings file first, then the secrets: a failure stops here and the page stays open.
        try
        {
            _host.SettingsStore.Save(_s);
            if (!string.IsNullOrEmpty(_token.Password)) _host.Secrets.Set(SecretNames.Jira, _token.Password);
            if (!string.IsNullOrEmpty(_relayKey.Password)) _host.Secrets.Set(SecretNames.Relay, _relayKey.Password);
        }
        catch (Exception ex)
        {
            Log.Write($"settings: save failed: {ex.Message}");
            Toast(_saveResult, "Couldn't save the settings: " + ex.Message, error: true);
            return false;
        }
        App.ApplyWidgetSettings(_s.WidgetOpacity, _s.WidgetCorner);
        var saved = sw.ElapsedMilliseconds;
        _host.ReloadSettings();
        var reloaded = sw.ElapsedMilliseconds;
        await ApplyStartupAsync(_s.StartWithWindows);
        Log.Write($"timing: settings saved in {saved} ms, reloaded at {reloaded} ms, start-with-Windows at {sw.ElapsedMilliseconds} ms");
        _ = App.RefreshNowAsync();
        if (close) CloseRequested?.Invoke();
        if (!string.Equals(oldTheme, _s.Theme, StringComparison.OrdinalIgnoreCase)) App.RunOnUi(() => App.ApplyTheme(_s.Theme));
        return true;
    }

    private Button AddTerminalButton()
    {
        var add = CrewButton("\uE710", "Add terminal");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) => AddTerminalRow(null);
        return add;
    }

    /// <summary>One terminal: name, command, folder, whether + opens it, and a remove button. The same table as Commands.</summary>
    private void AddTerminalRow(TerminalProfile? p)
    {
        var name = new TextBox { PlaceholderText = "PowerShell", Text = p?.Name ?? "" };
        var command = new TextBox { PlaceholderText = "pwsh -NoLogo", Text = p?.Command ?? "" };
        MentionPopup.AttachPlaceholders(command, () => CommandPlaceholders(false));
        var folder = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        FillProjects(folder, p?.Folder ?? "", UserFolder);
        var isDefault = new RadioButton { GroupName = "terminal-default", IsChecked = p?.Default == true || _terminalProfiles.Count == 0 && p is null, MinWidth = 0, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(isDefault, "Opened by +");
        var tools = new CheckBox { IsChecked = p?.CrewTools == true, MinWidth = 0, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tools, "Give it Crew's tools (Claude Code)");
        ToolTipService.SetToolTip(tools, "Adds --mcp-config with Crew's tools: open issues and diffs in Crew, Jira, pull requests. For Claude Code and its launchers.");
        var remove = IconButton("\uE74D", "Remove terminal");
        remove.VerticalAlignment = VerticalAlignment.Center;
        if (_terminalRows.Children.Count == 0)
            _terminalRows.Children.Add(TerminalGrid(
                Text("Name", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                Text("Command", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                Text("Folder", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                Text("Crew tools", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                Text("Default", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                new Border()));
        var row = TerminalGrid(name, command, folder, tools, isDefault, remove);
        var entry = (name, command, folder, tools, isDefault, (UIElement)row);
        _terminalProfiles.Add(entry);
        _terminalRows.Children.Add(row);
        remove.Click += (_, _) =>
        {
            _terminalProfiles.Remove(entry);
            _terminalRows.Children.Remove(row);
            if (_terminalProfiles.Count == 0) _terminalRows.Children.Clear();
            else if (isDefault.IsChecked == true) _terminalProfiles[0].Default.IsChecked = true;
        };
    }

    private static Grid TerminalGrid(params FrameworkElement[] cells) =>
        TableRow([new GridLength(170), new GridLength(1, GridUnitType.Star), new GridLength(200), new GridLength(80), new GridLength(60), new GridLength(40)], cells);

    private Button AddCommandButton()
    {
        var add = CrewButton("", "Add command");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) => AddCommandRow(null);
        return add;
    }

    /// <summary>
    /// Rules in your own words: the lightning button inside the box asks the AI (through Relay) and adds what it writes
    /// as rule rows below, to check before Save. Rules already in the list aren't added twice.
    /// </summary>
    private UIElement RulesAiBox()
    {
        var describe = new TextBox
        {
            PlaceholderText = "Describe the rules you want, e.g. replies to me, and my tasks moving to review",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 64,
            Padding = new Thickness(10, 6, 48, 6), // room for the button
        };
        var write = IconButton("\uE945", "Write the rules with AI");
        write.Width = write.Height = 32;
        write.HorizontalAlignment = HorizontalAlignment.Right;
        write.VerticalAlignment = VerticalAlignment.Top;
        write.Margin = new Thickness(0, 4, 6, 0);
        var busy = SkeletonLines(1); // while the AI writes
        busy.Visibility = Visibility.Collapsed;
        write.Click += async (_, _) =>
        {
            write.IsEnabled = describe.IsEnabled = false;
            busy.Visibility = Visibility.Visible;
            try
            {
                var (rules, error) = await _host.WriteInboxRulesAsync(describe.Text, CancellationToken.None);
                if (rules is null) { Toast(describe, "AI couldn't write the rules: " + error, error: true); return; }
                static string KeyOf(IEnumerable<string> words) => string.Join("\n", words.Select(w => w.Trim())).ToLowerInvariant();
                var have = _rules.Select(x => KeyOf(x.Words.Select(w => w.Text).Where(w => w.Trim().Length > 0))).ToHashSet();
                var fresh = rules.Where(r => !have.Contains(KeyOf(r.Conditions))).ToList();
                foreach (var r in fresh) AddRuleRow(r);
                describe.Text = ""; // done: the box is ready for the next request (kept when the AI fails)
                Toast(describe, fresh.Count == 0 ? "Those rules are already in the list."
                    : $"{fresh.Count} rule{(fresh.Count == 1 ? "" : "s")} added. Check them, then Save.");
            }
            catch (Exception ex) { Toast(describe, "AI couldn't write the rules: " + ex.Message, error: true); }
            finally
            {
                write.IsEnabled = describe.IsEnabled = true;
                busy.Visibility = Visibility.Collapsed;
            }
        };
        return new StackPanel { Spacing = 8, Children = { new Grid { Children = { describe, write } }, busy } };
    }

    private Button AddRuleButton()
    {
        var add = CrewButton("\uE710", "Add rule");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) => AddRuleRow(null, focus: true);
        return add;
    }

    /// <summary>The Inbox's notifications, read once, for the rules' live match counts.</summary>
    private IReadOnlyList<Crew.Core.State.StateStore.SentToast>? _inboxForRules;

    /// <summary>
    /// One rule: the words a notification contains (one box per condition; all must match, And adds one), what it does
    /// (one line per action, Action adds one), how many notifications it matches now, and remove.
    /// </summary>
    private void AddRuleRow(Crew.Core.Settings.InboxRule? r, bool focus = false)
    {
        var words = new List<TextBox>();
        var lines = new StackPanel { Spacing = 6 };
        var (does, actionsOf) = RuleActions(r?.Actions ?? [Crew.Core.Settings.InboxRule.Focus]);
        // How many notifications in the Inbox it catches, as you type: shows the words are right before saving.
        var count = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        void Count()
        {
            if (Crew.Core.Settings.InboxRule.Of(words.Select(w => w.Text)) is not { } rule) { count.Text = ""; return; }
            _inboxForRules ??= _host.State.Toasts();
            var n = _inboxForRules.Count(t => Crew.Core.Changes.InboxRules.Matches(rule, t.Title, t.Body));
            count.Text = n == 0 ? "No matches yet" : n == 1 ? "1 notification" : $"{n} notifications";
        }

        // A condition: its words box, with a remove button once there is more than one.
        void AddLine(string text, bool focusIt)
        {
            var box = new TextBox { PlaceholderText = words.Count == 0 ? "→ In Review" : "INSTRUCT-12", Text = text };
            var drop = IconButton("\uE711", "Remove condition");
            drop.Width = drop.Height = 32;
            ((FontIcon)drop.Content).FontSize = 11;
            drop.VerticalAlignment = VerticalAlignment.Center;
            var line = new Grid { ColumnSpacing = 6 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(drop, 1);
            line.Children.Add(box);
            line.Children.Add(drop);
            words.Add(box);
            lines.Children.Add(line);
            box.TextChanged += (_, _) => Count();
            drop.Click += (_, _) =>
            {
                words.Remove(box);
                lines.Children.Remove(line);
                Drops();
                Count();
            };
            Drops();
            if (focusIt)
                box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectionStart = box.Text.Length; };
        }
        // One condition can't be removed on its own (the rule's trash button does that).
        void Drops()
        {
            foreach (var l in lines.Children.OfType<Grid>()) l.Children[1].Visibility = words.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        var conditions = r?.Conditions ?? [""];
        for (var i = 0; i < conditions.Count; i++) AddLine(conditions[i], focus && i == conditions.Count - 1);
        var and = CrewButton("\uE710", "And", text: true);
        and.HorizontalAlignment = HorizontalAlignment.Left;
        and.Click += (_, _) => AddLine("", focusIt: true);
        Count();
        var remove = IconButton("\uE74D", "Remove rule");

        if (_ruleRows.Children.Count == 0)
            _ruleRows.Children.Add(RuleGrid(
                Text("A notification containing all of", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                Text("Then", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                Text("Matches now", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                new Border()));
        // The actions, the count and remove start on the first condition's line.
        foreach (var cell in new FrameworkElement[] { does, count, remove })
        {
            cell.VerticalAlignment = VerticalAlignment.Top;
            cell.Margin = new Thickness(0, cell == count ? 6 : 0, 0, 0);
        }
        var row = RuleGrid(new StackPanel { Spacing = 4, Children = { lines, and } }, does, count, remove);
        var entry = (words, actionsOf, (UIElement)row);
        _rules.Add(entry);
        _ruleRows.Children.Add(row);
        remove.Click += (_, _) =>
        {
            _rules.Remove(entry);
            _ruleRows.Children.Remove(row);
            if (_rules.Count == 0) _ruleRows.Children.Clear(); // no rows: no header either
        };
    }

    /// <summary>What a rule does, as its action names (Goes to → Focused, Favorites or Custom…).</summary>
    private static readonly (string Tag, string Label)[] RuleActionKinds =
    [
        ("goto", "Goes to"),
        (Crew.Core.Settings.InboxRule.Read, "Mark as read"),
        (Crew.Core.Settings.InboxRule.Important, "Mark as important"),
        (Crew.Core.Settings.InboxRule.Quiet, "Notify without sound"),
        (Crew.Core.Settings.InboxRule.Ignore, "Ignore (don't notify)"),
        (Crew.Core.Settings.InboxRule.Delete, "Delete"),
        (Crew.Core.Settings.InboxRule.Stop, "Stop processing more rules"),
    ];

    private const string CustomTab = "custom";

    /// <summary>
    /// A rule's Then column: one line per action (what it does; for Goes to, which tab, Custom… asking for a name),
    /// a remove button once there is more than one, and Action to add one. Returns the column and a reader of its
    /// actions as stored ("focus", "tab:Favorites", "tab:Releases", "read" …).
    /// </summary>
    private static (FrameworkElement Column, Func<List<string>> Actions) RuleActions(IReadOnlyList<string> actions)
    {
        var lines = new StackPanel { Spacing = 6 };
        var readers = new List<(Grid Line, Func<string?> Read)>();

        void Drops()
        {
            foreach (var (line, _) in readers) line.Children[line.Children.Count - 1].Visibility = readers.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        void AddLine(string action)
        {
            var kind = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(kind, "Action");
            foreach (var (tag, label) in RuleActionKinds) kind.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
            var target = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(target, "Goes to tab");
            foreach (var (tag, label) in new[] { (Crew.Core.Settings.InboxRule.Focus, "Focused"), (Crew.Core.Settings.InboxRule.Favorites, "Favorites"), (CustomTab, "Custom…") })
                target.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
            var name = new TextBox { PlaceholderText = "Tab name, e.g. Releases" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "Tab name");
            var drop = IconButton("\uE711", "Remove action");
            drop.Width = drop.Height = 32;
            ((FontIcon)drop.Content).FontSize = 11;
            drop.VerticalAlignment = VerticalAlignment.Top;

            // Where it is now: a tab ("focus", "tab:…") picks Goes to and that tab; a name of its own is Custom….
            var tab = Crew.Core.Settings.InboxRule.TabOf(action);
            var kindTag = tab is not null ? "goto" : action;
            kind.SelectedItem = kind.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == kindTag) ?? kind.Items[0];
            var targetTag = tab is null || action == Crew.Core.Settings.InboxRule.Focus ? Crew.Core.Settings.InboxRule.Focus
                : action == Crew.Core.Settings.InboxRule.Favorites ? Crew.Core.Settings.InboxRule.Favorites : CustomTab;
            target.SelectedItem = target.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == targetTag);
            if (targetTag == CustomTab) name.Text = tab!;

            var line = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(target, 1);
            Grid.SetRow(name, 1);
            Grid.SetColumnSpan(name, 2);
            Grid.SetColumn(drop, 2);
            line.Children.Add(kind);
            line.Children.Add(target);
            line.Children.Add(name);
            line.Children.Add(drop); // last: Drops() shows or hides it

            // The tab picker only for Goes to; the name box only for Custom….
            void Shape()
            {
                var goes = (kind.SelectedItem as ComboBoxItem)?.Tag as string == "goto";
                var custom = goes && (target.SelectedItem as ComboBoxItem)?.Tag as string == CustomTab;
                target.Visibility = goes ? Visibility.Visible : Visibility.Collapsed;
                Grid.SetColumnSpan(kind, goes ? 1 : 2);
                name.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            }
            kind.SelectionChanged += (_, _) => Shape();
            target.SelectionChanged += (_, _) =>
            {
                Shape();
                if (name.Visibility == Visibility.Visible && name.Text.Length == 0) name.Focus(FocusState.Programmatic);
            };
            Shape();

            string? Read()
            {
                var k = (kind.SelectedItem as ComboBoxItem)?.Tag as string;
                if (k != "goto") return k;
                var t = (target.SelectedItem as ComboBoxItem)?.Tag as string;
                return t == CustomTab ? Crew.Core.Settings.InboxRule.TabPrefix + name.Text : t;
            }
            var entry = (line, (Func<string?>)Read);
            readers.Add(entry);
            lines.Children.Add(line);
            drop.Click += (_, _) =>
            {
                readers.Remove(entry);
                lines.Children.Remove(line);
                Drops();
            };
            Drops();
        }

        foreach (var a in actions) AddLine(a);
        var add = CrewButton("\uE710", "Action", text: true);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) => AddLine(Crew.Core.Settings.InboxRule.Read);
        return (new StackPanel { Spacing = 4, Children = { lines, add } },
            () => readers.Select(x => Crew.Core.Settings.InboxRule.Normal(x.Read())).OfType<string>().ToList());
    }

    private static Grid RuleGrid(params FrameworkElement[] cells)
    {
        var row = new Grid { ColumnSpacing = 12 };
        foreach (var w in new[] { new GridLength(1, GridUnitType.Star), new GridLength(340), new GridLength(130), new GridLength(40) })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        for (var i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], i);
            row.Children.Add(cells[i]);
        }
        return row;
    }

    /// <summary>A terminal's first folder choice: no project, the user's own folder.</summary>
    private static readonly (string Label, string Tag) UserFolder = ("Your user folder", "");

    /// <param name="first">
    /// The choice before the projects: by default "Current project" (a command runs in the project at hand); a
    /// terminal's is <see cref="UserFolder"/>, and a new one starts on it.
    /// </param>
    private void FillProjects(ComboBox box, string? selected, (string Label, string Tag)? first = null)
    {
        box.Items.Clear();
        // First: the project at hand when it runs (a merge's pull request, the project picked in Run a command).
        var current = new ComboBoxItem { Content = (first ?? ("Current project", ProjectCommand.CurrentProject)).Label, Tag = (first ?? ("", ProjectCommand.CurrentProject)).Tag };
        box.Items.Add(current);
        if (selected == (string)current.Tag) box.SelectedItem = current;
        foreach (var path in ProjectLines())
        {
            var name = Path.GetFileName(path.TrimEnd('\\', '/'));
            var item = new ComboBoxItem { Content = name.Length > 0 ? name : path, Tag = path };
            box.Items.Add(item);
            if (string.Equals(path, selected, StringComparison.OrdinalIgnoreCase)) box.SelectedItem = item;
        }
        if (box.SelectedItem is null && first is null && box.Items.Count > 1) box.SelectedIndex = 1; // a new command: the first real project
        box.SelectedItem ??= current;
    }

    /// <summary>One command: program, project, title and the command, with a remove button.</summary>
    private void AddCommandRow(ProjectCommand? c)
    {
        var program = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (id, label) in CommandRunner.Programs)
        {
            var item = new ComboBoxItem { Content = label, Tag = id };
            program.Items.Add(item);
            if (id == (c?.Program ?? "terminal")) program.SelectedItem = item;
        }
        program.SelectedItem ??= program.Items[0];
        var project = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        FillProjects(project, c?.Project);
        var title = new TextBox { PlaceholderText = "Run tests", Text = c?.Title ?? "" };
        var command = new TextBox { PlaceholderText = "pytest -q", Text = c?.Command ?? "" };
        var merge = new CheckBox { IsChecked = c?.Merge == true, MinWidth = 0, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(merge, "Use as merge method");
        MentionPopup.AttachPlaceholders(command, () => CommandPlaceholders(merge.IsChecked == true));
        var remove = IconButton("", "Remove command");
        remove.VerticalAlignment = VerticalAlignment.Center;

        // A table: the column names once above the rows, every row on the same columns.
        if (_commandRows.Children.Count == 0)
            _commandRows.Children.Add(CommandGrid(
                Text("Program", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                Text("Project", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                Text("Title", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                Text("Command", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                Text("Merge", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"),
                new Border()));
        var row = CommandGrid(program, project, title, command, merge, remove);
        var entry = (program, project, title, command, merge, (UIElement)row);
        _commands.Add(entry);
        _commandRows.Children.Add(row);
        remove.Click += (_, _) =>
        {
            _commands.Remove(entry);
            _commandRows.Children.Remove(row);
            if (_commands.Count == 0) _commandRows.Children.Clear(); // no rows: no header either
        };
    }

    /// <summary>What "{" offers in a command: the branch picker, and the pull request's values when it's a merge method.</summary>
    private static IReadOnlyList<(string, string)> CommandPlaceholders(bool merge) =>
    [
        ("branch", "a base branch, picked when it runs"),
        ("branch:Target", "the same, asked as Target (rename after the colon)"),
        .. merge
            ?
            [
                ("pr", "the pull request's number"),
                ("title", "its title"),
                ("head", "its branch"),
                ("base", "the branch it merges into"),
                ("repo", "owner/name on GitHub"),
                ("url", "its GitHub link"),
                ("issue", "the Jira key in its title or branch"),
            ]
            : Array.Empty<(string, string)>(),
    ];

    /// <summary>What "{" offers in the report prompt (MonthReports fills them).</summary>
    private static readonly IReadOnlyList<(string, string)> ReportPlaceholders =
    [
        ("month", "the month, e.g. November 2026"),
        ("member", "the person the report is about"),
        ("tasks", "their tasks finished that month, one per line"),
        ("anchors", "your own past scores, to keep scoring consistent"),
        ("hours", "their hours on the Teams time clock"),
    ];

    private static Grid CommandGrid(params FrameworkElement[] cells) =>
        TableRow([new GridLength(170), new GridLength(170), new GridLength(200), new GridLength(1, GridUnitType.Star), new GridLength(60), new GridLength(40)], cells);

    /// <summary>One row of a settings table (Commands, Terminals): fixed columns, cells centred vertically.</summary>
    private static Grid TableRow(GridLength[] widths, FrameworkElement[] cells)
    {
        var row = new Grid { ColumnSpacing = 12 };
        foreach (var w in widths)
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cells[i], i);
            row.Children.Add(cells[i]);
        }
        return row;
    }

    private readonly StackPanel _colorRows = new() { Spacing = 6 };
    private Dictionary<string, string> _colors = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Each project's colour (as names show it on issues and the board): a swatch that opens the colours to pick
    /// from, with Auto (the colour it gets by itself). Saved with Save.
    /// </summary>
    private void RenderColors()
    {
        _colorRows.Children.Clear();
        var names = ProjectLines().Select(l => System.IO.Path.GetFileName(l.TrimEnd('\\', '/'))).Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0) return;
        _colorRows.Children.Add(Text("Colours", "BodyStrongTextBlockStyle"));
        var wrap = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 220, ItemHeight = 40 };
        foreach (var name in names)
        {
            var hex = _colors.TryGetValue(name, out var c) ? c : Theme.Auto(name);
            var dot = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Theme.B(hex), VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = name, Foreground = Theme.B(hex), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150 };
            var button = new Button
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { dot, label } },
                Padding = new Thickness(10, 5, 12, 6),
                Margin = new Thickness(0, 0, 8, 0),
                Background = Brush("CrewChipBackground"),
                BorderThickness = new Thickness(1),
                BorderBrush = Brush("CardStrokeColorDefaultBrush"),
                CornerRadius = new CornerRadius(6),
            };
            button.Click += (_, _) => PickColor(button, name);
            wrap.Children.Add(button);
        }
        _colorRows.Children.Add(wrap);
    }

    private void PickColor(FrameworkElement anchor, string name)
    {
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 34, ItemHeight = 34, MaximumRowsOrColumns = 6 };
        var choices = Theme.ProjectChoices.Concat([Theme.Current.Accent, Theme.Current.Critical, Theme.Current.Success, Theme.Current.Warning])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var current = _colors.TryGetValue(name, out var cur) ? cur : null;
        foreach (var hex in choices)
        {
            var swatch = new Button
            {
                Width = 28, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                Background = Theme.B(hex),
                BorderThickness = new Thickness(2),
                BorderBrush = string.Equals(hex, current, StringComparison.OrdinalIgnoreCase) ? Brush("TextFillColorPrimaryBrush") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            swatch.Click += (_, _) => { _colors[name] = hex; flyout.Hide(); RenderColors(); };
            grid.Children.Add(swatch);
        }
        var auto = CrewButton("\uE72C", "Auto", text: true);
        auto.Click += (_, _) => { _colors.Remove(name); flyout.Hide(); RenderColors(); };
        flyout.Content = new StackPanel { Spacing = 8, Children = { Text(name, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"), grid, auto } };
        flyout.ShowAt(anchor);
    }

    private List<string> ProjectLines() =>
        _projectPaths.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Trim('"')).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private async Task AddProjectAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        if (await picker.PickSingleFolderAsync() is not { } folder) return;
        var lines = ProjectLines();
        if (!lines.Contains(folder.Path, StringComparer.OrdinalIgnoreCase)) lines.Add(folder.Path);
        _projectPaths.Text = string.Join("\r", lines);
        await CheckGitAsync();
    }

    /// <summary>Checks each folder exists and whether it is a git repo with a main branch (others are for Claude only).</summary>
    private async Task CheckGitAsync()
    {
        var lines = ProjectLines();
        if (lines.Count == 0) { _gitResult.Text = "No folders yet."; return; }
        _gitResult.Text = "Checking…";
        var results = new List<string>();
        foreach (var folder in lines)
        {
            var name = System.IO.Path.GetFileName(folder.TrimEnd('\\', '/'));
            string? error;
            if (!System.IO.Directory.Exists(folder)) error = "folder not found";
            else if (!System.IO.Directory.Exists(System.IO.Path.Combine(folder, ".git")) && !System.IO.File.Exists(System.IO.Path.Combine(folder, ".git"))) error = "not a git repo (Claude only)";
            else error = await Task.Run(() => _host.Git.CheckAsync(folder, CancellationToken.None));
            results.Add($"{name}: {error ?? "ok"}");
        }
        _gitResult.Text = string.Join(" · ", results);
    }

    private Button DetectBranchesButton()
    {
        var detect = CrewButton("", "Detect");
        detect.Click += async (_, _) => await DetectBranchesAsync(detect);
        return detect;
    }

    /// <summary>
    /// Fills the base branches from the project repos: each one's active environment branches on its remote (default
    /// branch, app / main / uat / staging / qa / dev… with a commit in the last 30 days), production-like first. Nothing is saved until Save / Next.
    /// </summary>
    private async Task DetectBranchesAsync(Button button)
    {
        var folders = ProjectLines();
        if (folders.Count == 0) { _branchResult.Text = "Add project folders first."; return; }
        button.IsEnabled = false;
        _branchResult.Text = "Reading the branches on each project's remote…";
        try
        {
            var branches = new Crew.Core.Git.GitBranches(new Crew.Core.Git.ProcessGitRunner());
            var found = await Task.WhenAll(folders.Select(f => Task.Run(async () =>
            {
                try { return (Folder: f, Bases: await branches.DetectBasesAsync(f, CancellationToken.None), Error: (string?)null); }
                catch (Exception ex) { return (Folder: f, Bases: (IReadOnlyList<string>)[], Error: (string?)ex.Message); }
            })));
            // Across projects: in the order the detection gives, a branch found in several projects once.
            var all = Crew.Core.Git.GitBranches.PickBases(found.SelectMany(x => x.Bases).Select(b => (b, DateTimeOffset.Now)), null, DateTimeOffset.Now);
            if (all.Count == 0) { _branchResult.Text = "No long-lived branches found. Type them in."; return; }
            _baseBranches.Text = string.Join(", ", all);
            _branchResult.Text = string.Join(" · ", found.Select(x =>
                $"{System.IO.Path.GetFileName(x.Folder.TrimEnd('\\', '/'))}: " + (x.Error is not null ? "not a git repo" : x.Bases.Count == 0 ? "none" : string.Join(", ", x.Bases))));
        }
        finally { button.IsEnabled = true; }
    }

    private static async Task ApplyStartupAsync(bool on)
    {
        try
        {
            var task = await StartupTask.GetAsync("CrewStartup");
            // Windows may answer with a prompt that never comes up: wait 5 s at most, never block saving on it.
            if (on && task.State == StartupTaskState.Disabled)
                await Task.WhenAny(task.RequestEnableAsync().AsTask(), Task.Delay(TimeSpan.FromSeconds(5)));
            else if (!on && task.State == StartupTaskState.Enabled) task.Disable();
        }
        catch (Exception) { /* not packaged */ }
    }
}
