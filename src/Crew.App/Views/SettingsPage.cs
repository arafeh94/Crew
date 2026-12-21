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
    /// <summary>What this page changed in <see cref="_s"/>: only that is saved over the file.</summary>
    private readonly SettingsEdit _edit;

    // Jira
    private readonly TextBox _baseUrl = new() { Header = "Jira site" };
    // Microsoft account (Teams time clock): the connected work account and the team whose Shifts schedule holds the
    // time card. Crew's app registration is built in (TeamsClock.DefaultTenantId / DefaultClientId).
    private readonly SearchPicker _teamsTeam = new("\uE716", "Search your teams") { Placeholder = "Connect to pick a team" };
    private readonly TextBlock _teamsResult = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));
    private string _teamsAccount = "";
    // Teams chat → Delivery: "relay" (the Crew chat relay at this address) or "checking" (Settings.TeamsChatChecks).
    private readonly TextBox _chatRelayUrl = new() { PlaceholderText = "Relay address", Width = 300 };
    private string _chatDelivery = "relay";
    private List<Crew.Core.Teams.TeamInfo> _teamsList = [];
    private readonly TextBox _email = new() { Header = "Jira email" };
    private readonly PasswordBox _token = new() { Header = "Jira API token" };
    private readonly TextBox _projects = new() { Header = "Project keys (comma separated)" };
    private readonly TextBlock _jiraResult = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));

    // Team
    private readonly StackPanel _teamRows = new() { Spacing = 4 };
    private readonly NumberBox _staleDays = new() { Header = "Stale after (days past the due date)", Minimum = 1, Maximum = 60, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    private readonly TextBlock _teamResult = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));

    // Alerts
    private readonly NumberBox _poll = new() { Header = "Poll every (seconds, min 30)", Minimum = 30, Maximum = 3600, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    private readonly ToggleSwitch _ownChanges = new() { Header = "Alert me about my own changes" };
    private readonly ToggleSwitch _claudeTasks = new() { Header = "Claude tasks (@claude in New issue)" };
    private readonly ToggleSwitch _openAfterBranch = new();
    private readonly ComboBox _openAfterApp = new() { Width = 200 };

    // AI
    private readonly PasswordBox _relayKey = new() { Header = "Relay key (from: relay key add crew)" };
    /// <summary>Adds a model to the list: the same dropdown with search as the assignee picker.</summary>
    private readonly SearchPicker _model = new("\uE710", "Search models: name, provider, free, paid, local") { Placeholder = "Add a model", Command = true, GroupFilters = true };
    private List<ModelChoice> _choices = [];
    /// <summary>The image viewer's AI model: the same models, one pick.</summary>
    private readonly SearchPicker _autoGroup = new("\uE716", "Search groups") { Placeholder = "Everyone" };
    private readonly SearchPicker _imageModel = new("\uEB9F", "Search models: pick one that can edit images") { Placeholder = "Relay default", GroupFilters = true };

    /// <summary>Settings → Models: the jobs that get a model each, in the order shown.</summary>
    private static readonly (AiJob Job, string Title, string Help)[] Jobs =
    [
        (AiJob.Git, "Git AI", "Answers, explains and writes in the Git tab; Optimize, Validate and Explain on code you select (right-click)"),
        (AiJob.Vision, "Vision AI", "Reads, edits and makes images in the image viewer"),
        (AiJob.Conflict, "Conflict AI", "Resolves a pull request's conflicts in a terminal (Auto resolve): a Claude Code, OpenCode, Codex or Antigravity model"),
        (AiJob.Review, "Review AI", "Reviews code changes and answers in their threads (Discuss)"),
        (AiJob.Report, "Reporting AI", "Writes the daily brief and scores the monthly performance report"),
        (AiJob.Grammar, "Grammar AI", "Corrects, improves and summarizes text you select, in any box (right-click)"),
    ];

    /// <summary>Each job's picker (Vision's is <see cref="_imageModel"/>, which onboarding shows too).</summary>
    private readonly Dictionary<AiJob, SearchPicker> _jobPickers = [];

    /// <summary>Each job's pick; null = Relay's default.</summary>
    private readonly Dictionary<AiJob, ModelRef?> _jobPicks = [];

    /// <summary>Settings → Models' row for each job, for a notification's Switch model.</summary>
    private readonly Dictionary<AiJob, SettingRow> _jobRows = [];

    /// <summary>The model a notification's Switch model came for: its row in Relay's order is tinted.</summary>
    private string? _shownModel;
    private FrameworkElement? _shownModelRow;
    /// <summary>The model for decisions: the same models, one pick.</summary>
    private readonly PasswordBox _jeffKey = new() { Width = 260, PlaceholderText = "Jeff API key" };
    private List<string> _jeffFunctions = []; // Jeff's functions (the rules' models), once it has listed them
    private string _decisionProvider = ""; // the decision provider (e.g. jeff); its models are picked per decision rule
    /// <summary>Decision functions (Relay's decision providers, e.g. Jeff): only the decision picker offers them.</summary>
    /// <summary>The Relay agent that builds widgets: "" = Relay's default route, else "provider/model".</summary>
    private readonly SearchPicker _widgetBuilder = BuilderAgents.Picker();
    private string _widgetBuilderPick = "";
    private readonly ToggleSwitch _suggestions = new();
    private readonly ToggleSwitch _fallback = new() { Header = "After the list, fall back to Auto (free → laptop Ollama)" };
    private readonly StackPanel _chainRows = new() { Spacing = 6 };
    private List<ModelRef> _chain = [];
    private readonly TextBlock _aiResult = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));
    private readonly ToggleSwitch _daily = new() { Header = "Daily team brief" };
    private readonly TimePicker _dailyAt = new() { Header = "Daily brief at", ClockIdentifier = "24HourClock", MinuteIncrement = 5 };

    // Projects: where Claude opens, and the git repos Crew reads
    private readonly TextBlock _gitResult = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));

    private readonly TextBlock _branchResult = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));
    private readonly TextBox _baseBranches = new() { Header = "Base branches for new work branches (comma separated, in order)", PlaceholderText = "app, uat, dev" };
    private readonly ComboBox _agentProvider = new() { Header = "Agent", MinWidth = 220 };
    private readonly TextBox _agentRunner = new() { Header = "Runner (optional)", PlaceholderText = "claude", MinWidth = 260 };
    private readonly StackPanel _commandRows = new() { Spacing = 8 };
    private readonly List<(ComboBox Program, ComboBox Project, TextBox Title, TextBox Command, FlagToggle Merge, FlagToggle Run, UIElement Row)> _commands = [];
    private readonly ListView _terminalList = SettingsKit.ReorderList(6);
    private readonly Grid _terminalHead = TerminalGrid(new Border(),
        ColumnHead("Name"), ColumnHead("Command"), ColumnHead("Folder"), ColumnHead("Crew tools"), ColumnHead("Default"), new Border());
    private readonly List<(TextBox Name, TextBox Command, ComboBox Folder, CheckBox CrewTools, RadioButton Default, UIElement Row)> _terminalProfiles = [];
    /// <summary>Settings → Notifications: the Inbox rules as sentence cards (saved as they change).</summary>
    private RulesEditor? _rulesEditor;

    /// <summary>
    /// A rule started from a notification (the Inbox's right-click Create rule): added as a new row, filled in, when
    /// Settings shows its Rules section. Saved with the rest on Save.
    /// </summary>
    public static Crew.Core.Settings.InboxRule? PendingRule { get; set; }

    /// <summary>Add project (<see cref="App.AddProject"/>): Projects' Add folder starts when Settings shows that section.</summary>
    public static bool PendingAddProject { get; set; }
    private readonly TextBox _projectPaths = new() { Header = "Project folders (one per line)", AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 64, PlaceholderText = @"C:\code\my-app" };

    // General
    private readonly ToggleSwitch _startup = new() { Header = "Start with Windows" };
    private readonly ToggleSwitch _gitUi = new() { Header = "Enable Git UI" };

    /// <summary>Settings → Git: what deleting a branch does with its copy on origin, in <see cref="GitDelete.All"/>'s order.</summary>
    private readonly Segments _gitDelete = new([("", "Ask each time"), ("", "Delete on origin too"), ("", "Keep on origin")], new Thickness(0));
    private readonly ComboBox _theme = new() { Header = "Theme", MinWidth = 260 };
    private readonly ComboBox _boardLayout = new() { Header = "Board view", MinWidth = 260 };
    /// <summary>Settings → Jira → Board: the board's default grouping (BoardGrouping tag).</summary>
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
    /// <summary>The extension's folder under the steps, in the accent colour and selectable, with a copy button.</summary>
    private readonly TextBlock _extensionPathText = new() { FontSize = 12.5, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _extensionPath = new() { ColumnSpacing = 6, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, // the button right after the path; a long path wraps
        ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
    private readonly TextBlock _apiStatus = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));

    private readonly TextBlock _saveResult = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Critical));

    private sealed record TeamRow(string AccountId, string JiraName, CheckBox Check, TextBox Name, ComboBox Group, UIElement Root);
    private readonly List<TeamRow> _team = [];

    /// <summary>Raised on Save or Cancel; the window closes the tab.</summary>
    public event Action? CloseRequested;

    public UIElement Root { get; }

    /// <summary>Scrolls to a section by its tab's label (e.g. "Projects").</summary>
    public void ShowSection(string label)
    {
        if (label.StartsWith(ModelSection, StringComparison.Ordinal)) { ShowModel(label[ModelSection.Length..]); return; }
        if (label == "Rules" && PendingRule is { } draft)
        {
            PendingRule = null;
            _rulesEditor?.NewRule(draft.Contains); // from a notification's Create rule: its words, the action to pick
        }
        if (label == "StatusFilters") OpenFilterBox(); // the board's + tile: straight to writing a new one
        if (_tabList.Count > 0) Jump(label);
        if (label == "Projects" && PendingAddProject)
        {
            PendingAddProject = false;
            // After the section has drawn: the folder picker opens over Settings → Projects, where the folder will show.
            Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () => await AddProjectAsync());
        }
        if (label == "NewView") NewView(); // Home's New view tile: one with the board's filters, open to name it
    }

    /// <param name="onboarding">First run: only these steps (Onboarding.*), one page each, instead of the whole page.</param>
    public SettingsPage(IReadOnlyList<string>? onboarding = null)
    {
        _s = _host.SettingsStore.Load();
        _edit = new SettingsEdit(_s);
        // Picking a model adds it to the list (in order); the image model is a single choice.
        _model.Changed += tag =>
        {
            if (Ref(tag) is not { } r) return;
            if (_chain.All(x => x.Id != r.Id)) _chain.Add(r);
            RenderChain();
        };
        foreach (var (job, title, _) in Jobs)
        {
            var picker = job == AiJob.Vision ? _imageModel
                : new SearchPicker("\uE99A", $"Search models for {title}") { Placeholder = "Relay default", GroupFilters = true };
            _jobPickers[job] = picker;
            picker.Changed += tag => _jobPicks[job] = tag.Length == 0 ? null : Ref(tag);
        }
        _jeffKey.PasswordChanged += (_, _) =>
        {
            _decisionProvider = EnteredJeffKey() is { Length: > 0 } ? "jeff" : "";
            ShowDecisionSetup();
        };
        _widgetBuilder.Changed += tag => _widgetBuilderPick = tag;
        Root = onboarding is { Count: > 0 } ? Wizard(onboarding) : Layout();
        LoadValues();
        if (_tabList.Count > 0)
        {
            foreach (var then in _afterLoad) then();
            Snapshot();
        }
        _ = LoadModelsAsync();
        _ = LoadStartupAsync();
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
        _chatRelayUrl.Text = _s.TeamsChatRelayUrl;
        _chatDelivery = _s.TeamsChatChecks ? "checking" : "relay";
        LoadCalendar();
        _email.Text = _s.JiraEmail;
        if (_host.Secrets.Get(SecretNames.Jira) != null) _token.PlaceholderText = StoredSecret;
        _projects.Text = string.Join(", ", _s.ProjectKeys);
        foreach (var m in _s.Team) AddTeamRow(m.AccountId, m.DisplayName, m.DisplayName, true, m.Group);
        _staleDays.Value = _s.StaleDays;
        _poll.Value = _s.EffectivePollSeconds;
        _ownChanges.IsOn = _s.AlertOnMyChanges;
        LoadChatNotify();
        _claudeTasks.IsOn = _s.ClaudeTasks;
        _openAfterBranch.IsOn = _s.OpenAfterBranch;
        FillEditors();
        _openAfterApp.SelectedItem = _openAfterApp.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == _s.OpenAfterBranchApp)
            ?? _openAfterApp.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == Crew.Core.Settings.Editors.Default);
        if (_host.Secrets.Get(SecretNames.Relay) != null) _relayKey.PlaceholderText = StoredSecret;
        _fallback.IsOn = _s.AiFallbackToAuto;
        _suggestions.IsOn = _s.AiSuggestedActions;
        _chain = _s.AiChain.Count > 0 ? _s.AiChain.ToList()
            : _s.AiProvider is not null ? [new ModelRef(_s.AiProvider, _s.AiModel)]
            : [new ModelRef(null, null)];
        RenderChain();
        foreach (var (job, _, _) in Jobs) _jobPicks[job] = _s.JobModel(job);
        // Jeff is the decision model; it is set up when it has a key.
        var jeffStored = _host.Secrets.Get(SecretNames.Jeff) is { Length: > 0 };
        if (jeffStored) _jeffKey.PlaceholderText = StoredSecret;
        _decisionProvider = jeffStored ? "jeff" : "";
        LoadDecisionSetup();
        if (jeffStored) _ = LoadJeffAsync(quiet: true);
        _widgetBuilderPick = _s.WidgetBuilder ?? "";
        FillModelPickers();
        _daily.IsOn = _s.DailyBrief;
        _dailyAt.Time = _s.DailyBriefAt.ToTimeSpan();
        _startup.IsOn = _s.StartWithWindows;
        _gitUi.IsOn = _s.GitUi;
        _gitDelete.Select(Math.Max(0, Array.IndexOf(GitDelete.All, _s.GitDeleteRemote)));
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
        foreach (var sf in _s.CustomStatusFilters) AddFilterRow(sf);
        LoadViews(_s.HomeViews);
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
        _rulesEditor?.Load(_s.InboxRules);
        // New or removed folders show up in the commands' project lists.
        _projectPaths.LostFocus += (_, _) => ProjectsChanged();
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
        var jira = new TextBlock { Text = jiraName == displayName ? "" : jiraName, FontSize = 12, Foreground = Theme.B(Theme.Current.Text3), VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, "Watch " + displayName);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "Short name for " + jiraName);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(groupBox, "Group of " + jiraName);
        name.Width = double.NaN;
        name.HorizontalAlignment = HorizontalAlignment.Stretch;
        // Up to 300 px wide, against the avatar: a box with a MaxWidth of its own is centred in its column instead.
        var nameCell = new Grid();
        nameCell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 300 });
        nameCell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nameCell.Children.Add(name);
        var grid = TeamGrid(check, Avatar(displayName, 28), nameCell, jira, groupBox);
        grid.Padding = new Thickness(18, 7, 18, 7);
        var root = SettingsKit.Divided(grid);
        _teamRows.Children.Add(root);
        _team.Add(new TeamRow(accountId, jiraName, check, name, groupBox, root));
    }

    /// <summary>The people table's columns: watch, avatar, short name, Jira name, group.</summary>
    private static Grid TeamGrid(params FrameworkElement[] cells) =>
        TableRow([new GridLength(52), new GridLength(40), new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(170)], cells);

    private string? EnteredToken() => string.IsNullOrEmpty(_token.Password) ? _host.Secrets.Get(SecretNames.Jira) : _token.Password;
    /// <summary>The Jeff key typed here, else the stored one.</summary>
    private string? EnteredJeffKey() => string.IsNullOrWhiteSpace(_jeffKey.Password) ? _host.Secrets.Get(SecretNames.Jeff) : _jeffKey.Password.Trim();

    private static readonly HttpClient JeffHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private JeffClient? _enteredJeff;
    private string? _enteredJeffFor;

    /// <summary>Jeff with the key as entered (so a new key works before Save); the app's own when it's the stored one.</summary>
    private JeffClient EnteredJeff()
    {
        var key = EnteredJeffKey();
        if (key == _host.Secrets.Get(SecretNames.Jeff) && _host.Jeff.Configured) return _host.Jeff;
        if (_enteredJeff is null || _enteredJeffFor != key) { _enteredJeff = new JeffClient(JeffHttp, key); _enteredJeffFor = key; }
        return _enteredJeff;
    }

    /// <summary>
    /// Lists Jeff's functions (the rules' models); Test says how it went. A typed key that works is stored there and
    /// then, so Jeff is on at once (no Save needed for it).
    /// </summary>
    private async Task LoadJeffAsync(bool quiet = false)
    {
        var jeff = EnteredJeff();
        if (!jeff.Configured) { if (!quiet) Toast(_jeffKey, "Paste your Jeff API key first.", error: true); return; }
        try
        {
            _jeffFunctions = (await jeff.FunctionIdsAsync(CancellationToken.None)).ToList();
            var typed = _jeffKey.Password.Trim();
            if (typed.Length > 0 && typed != _host.Secrets.Get(SecretNames.Jeff))
            {
                _host.Secrets.Set(SecretNames.Jeff, typed);
                _host.ReloadJeff();
                _jeffKey.Password = "";
                _jeffKey.PlaceholderText = StoredSecret;
                _decisionProvider = "jeff";
                Log.Write("jeff: key tested and stored");
            }
            if (!quiet) Toast(_jeffKey, $"Jeff is on: {_jeffFunctions.Count} decision models.");
            ShowDecisionSetup();
        }
        catch (Exception ex)
        {
            Log.Write("jeff: listing functions: " + ex.Message);
            if (!quiet) Toast(_jeffKey, ex.Message, error: true);
        }
    }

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
                if (!known.Contains(u.AccountId)) AddTeamRow(u.AccountId, u.DisplayName, u.DisplayName, true); // ticked: untick who isn't on the team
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
        var list = _choices.Select(c => BuilderAgents.Model(c, _s)).ToList();
        _model.Set(list, "");
        var models = list.Where(c => c.Tag != "auto").ToList();
        // A saved pick shows even before the models are loaded (or if Relay no longer lists it).
        List<SearchPicker.Choice> With(ModelRef? saved, IEnumerable<SearchPicker.Choice>? more = null)
        {
            var l = models.Concat(more ?? []).ToList();
            if (saved is { IsAuto: false } pick && l.All(c => c.Tag != pick.Id))
                l.Insert(0, new SearchPicker.Choice(pick.Id, pick.Model ?? "", pick.Provider, null));
            return l;
        }
        var images = With(_jobPicks.GetValueOrDefault(AiJob.Vision));
        // Each job: Relay's default first (naming the model it starts with), then every model.
        var first = _chain.FirstOrDefault();
        var relayDefault = new SearchPicker.Choice("", "Relay default", null, first is null ? "the models in Settings → Relay" : $"{first} first");
        foreach (var (job, picker) in _jobPickers)
        {
            var pick = _jobPicks.GetValueOrDefault(job);
            picker.Set([relayDefault, .. With(pick)], pick?.Id ?? "");
        }
        // The same list as the ⌄ beside the widget launcher's Build button (BuilderAgents).
        _widgetBuilder.Set(BuilderAgents.Choices(images, _widgetBuilderPick), _widgetBuilderPick);
    }

    private static string Id(ModelChoice c) => new ModelRef(c.Provider, c.Model).Id;

    private ModelRef? Ref(string tag) =>
        tag == "auto" ? new ModelRef(null, null)
        : _choices.FirstOrDefault(c => Id(c) == tag) is { } m ? new ModelRef(m.Provider, m.Model)
        : _jobPicks.Values.FirstOrDefault(p => p?.Id == tag);

    private string Kind(ModelChoice c) => BuilderAgents.Kind(c, _s);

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

    /// <summary>The ordered model list: number, provider / model, its state, move up/down, remove and re-enable.</summary>
    private void RenderChain()
    {
        var p = Theme.Current;
        _chainRows.Children.Clear();
        if (_chain.Count == 0)
        {
            var none = SettingsKit.Help("No models: Crew uses Auto.");
            none.Margin = new Thickness(18, 14, 18, 14);
            _chainRows.Children.Add(none);
            return;
        }
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < _chain.Count; i++)
        {
            var index = i;
            var m = _chain[i];
            var state = AppHost.Instance.State.GetModelState(m.Id);
            var (word, detail, hex, textHex) = state switch
            {
                { Disabled: true } => ("stopped", $"Stopped: {state.Reason}", p.Critical, p.CriticalText),
                { Until: { } u } when u > now => ("locked", $"Locked until {u.ToLocalTime():ddd HH:mm}", p.Warning, p.WarningText),
                _ => ("ok", "If a model fails Crew uses the next; limits lock it until they reset", p.Success, p.SuccessText),
            };

            var number = new TextBlock { Text = $"{i + 1}", FontSize = 13, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center, MinWidth = 14 };
            var name = new TextBlock { Text = m.ToString(), FontFamily = SettingsKit.Mono, FontSize = 13.5, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
            var help = SettingsKit.Help(detail);
            help.MaxLines = 2;
            var label = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { name, help } };

            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            tools.Children.Add(SettingsKit.Pill(word, hex, textHex));
            if (state is not null && word != "ok")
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

            var row = new Grid { ColumnSpacing = 14, Padding = new Thickness(18, 8, 10, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(number);
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            Grid.SetColumn(tools, 2);
            row.Children.Add(tools);
            if (m.Id == _shownModel)
            {
                row.Background = Theme.Soft(p.Accent); // the model a notification's Switch model came for
                _shownModelRow = row;
            }
            _chainRows.Children.Add(i == 0 ? row : SettingsKit.Divided(row));
        }
    }

    /// <summary>A section naming a model ("model:" + its id): <see cref="ShowModel"/>.</summary>
    public const string ModelSection = "model:";

    /// <summary>
    /// A notification's Switch model: where this model is set. A job in Settings → Models that picked it (Git AI,
    /// Vision AI…) opens there at that job's row; otherwise Settings → Relay, at its row in the order. The row is tinted.
    /// </summary>
    private void ShowModel(string id)
    {
        if (_tabList.Count == 0) return;
        var job = _jobPicks.Where(kv => kv.Key != AiJob.Default && kv.Value?.Id == id).Select(kv => (AiJob?)kv.Key).FirstOrDefault();
        if (job is { } j && _jobRows.TryGetValue(j, out var jobRow))
        {
            Jump("models");
            foreach (var r in _jobRows.Values) r.Highlight(r == jobRow);
            BringIntoView(jobRow.Root);
            return;
        }
        _shownModel = id;
        RenderChain();
        Jump("relay");
        if (_shownModelRow is not null) BringIntoView(_shownModelRow);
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
            await using var relay = new RelayClient(RelayClient.DefaultEndpoint, key) { NoToolsFolder = Paths.NoTools };
            using var aiLabel = AiLog.As("Settings test");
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
                if (_startupRow is not null) _startupRow.Help.Text = "Turned off in Task Manager → Startup apps";
        }
        catch (Exception) { _startup.IsEnabled = false; } // not packaged
        if (_snapshotted && Changed().Count() <= 1) Snapshot(); // the switch read late is the saved state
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
            _extensionPath.Visibility = Visibility.Collapsed;
            return;
        }
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(BrowserExtension.Folder);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        var browser = BrowserExtension.OpenExtensionsPage();
        _extensionResult.Text = browser switch
        {
            null => "Couldn't open your default browser. Open its extensions page, then load the folder below (the path is on the clipboard).",
            { IsFirefox: true } => "In the Firefox page that just opened: click Load Temporary Add-on…, paste the folder path below (it's on the clipboard) and pick manifest.json. Firefox drops add-ons loaded this way when it restarts; click this button again after a restart.",
            _ => $"In the {browser.Name} extensions page that just opened: turn on Developer mode, click Load unpacked and paste the folder path below (it's on the clipboard).",
        };
        _extensionPathText.Text = BrowserExtension.Folder;
        _extensionPath.Visibility = Visibility.Visible;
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
        _s.TeamsChatChecks = _chatDelivery == "checking";
        _s.TeamsChatRelayUrl = _chatRelayUrl.Text.Trim().TrimEnd('/');
        SaveCalendar();
        _s.JiraEmail = _email.Text.Trim();
        _s.ProjectKeys = projects.Select(p => p.ToUpperInvariant()).ToList();
        _s.CustomStatusFilters = FiltersNow();
        _s.ReportPrompt = _reportPrompt.Text.Replace("\r", "\n").Trim();
        _s.BoardLayout = (_boardLayout.SelectedItem as ComboBoxItem)?.Tag as string ?? "list";
        _s.HomeViews = ViewsNow();
        _s.Team = TeamNow();
        _s.StaleDays = double.IsNaN(_staleDays.Value) ? 3 : (int)_staleDays.Value;
        _s.PollSeconds = double.IsNaN(_poll.Value) ? 60 : Math.Max(30, (int)_poll.Value);
        _s.AlertOnMyChanges = _ownChanges.IsOn;
        SaveChatNotify();
        _s.ClaudeTasks = _claudeTasks.IsOn;
        _s.OpenAfterBranch = _openAfterBranch.IsOn;
        _s.OpenAfterBranchApp = (_openAfterApp.SelectedItem as ComboBoxItem)?.Tag as string ?? Crew.Core.Settings.Editors.Default;
        _s.AiChain = ai.AiChain;
        _s.AiProvider = null; // replaced by the chain
        _s.AiModel = null;
        _s.AiFallbackToAuto = _fallback.IsOn;
        _s.AiSuggestedActions = _suggestions.IsOn;
        foreach (var (job, _, _) in Jobs) _s.SetJobModel(job, _jobPicks.GetValueOrDefault(job));
        _s.DecisionProvider = _decisionProvider.Length > 0 ? "jeff" : null;
        _s.DecisionModel = null; // older settings: the provider is kept above
        SaveDecisionSetup();
        _s.WidgetBuilder = _widgetBuilderPick.Length > 0 ? _widgetBuilderPick : null;
        _s.AutoAssignGroup = _autoGroup.Selected.Length > 0 ? _autoGroup.Selected : null;
        _s.DailyBrief = _daily.IsOn;
        _s.DailyBriefAt = TimeOnly.FromTimeSpan(_dailyAt.Time);
        _s.StartWithWindows = _startup.IsOn;
        _s.GitUi = _gitUi.IsOn;
        _s.GitDeleteRemote = GitDelete.All[_gitDelete.Selected];
        _s.WidgetOpacity = (int)_widgetOpacity.Value;
        _s.WidgetCorner = (_widgetCorner.SelectedItem as ComboBoxItem)?.Tag as string ?? "BottomRight";
        var oldTheme = _s.Theme;
        _s.Theme = (_theme.SelectedItem as ComboBoxItem)?.Tag as string ?? new CrewSettings().Theme;
        _s.ProjectPaths = ProjectLines();
        _s.ProjectColors = _colors.Where(c => ProjectLines().Any(l => System.IO.Path.GetFileName(l.TrimEnd('\\', '/')).Equals(c.Key, StringComparison.OrdinalIgnoreCase)))
            .ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase);
        _s.AgentProvider = (_agentProvider.SelectedItem as ComboBoxItem)?.Tag as string ?? "claude";
        _s.AgentRunner = _agentRunner.Text.Trim();
        _s.ProjectCommands = CommandsNow();
        _s.TerminalProfiles = TerminalsNow();
        if (_rulesEditor is not null) _s.InboxRules = _rulesEditor.Rules(); // saved as they changed; the same here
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

        // Pins, filters, open tabs and the rest changed elsewhere since this page opened: kept as they are on disk.
        _edit.TakeUnchangedFrom(_host.SettingsStore.Load());
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // The settings file first, then the secrets: a failure stops here and the page stays open.
        try
        {
            _host.SettingsStore.Save(_s);
            _edit.Saved();
            if (!string.IsNullOrEmpty(_token.Password)) _host.Secrets.Set(SecretNames.Jira, _token.Password.Trim());
            if (!string.IsNullOrEmpty(_relayKey.Password)) _host.Secrets.Set(SecretNames.Relay, _relayKey.Password);
            if (!string.IsNullOrWhiteSpace(_jeffKey.Password)) _host.Secrets.Set(SecretNames.Jeff, _jeffKey.Password.Trim());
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

    private List<ProjectCommand> CommandsNow() => _commands
        .Select(c => new ProjectCommand
        {
            Program = (c.Program.SelectedItem as ComboBoxItem)?.Tag as string ?? "terminal",
            Project = (c.Project.SelectedItem as ComboBoxItem)?.Tag as string ?? "",
            Title = c.Title.Text.Trim(),
            Command = c.Command.Text.Trim(),
            Merge = c.Merge.IsChecked == true,
            Run = c.Run.IsChecked == true,
        })
        .Where(c => c.Runnable)
        .ToList();

    /// <summary>The terminals as saved, in the list's order (rows can be dragged).</summary>
    private List<TerminalProfile> TerminalsNow()
    {
        var terminals = _terminalProfiles
            .OrderBy(t => _terminalList.Items.IndexOf(t.Row))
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
        return terminals;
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
        var command = new TextBox { PlaceholderText = "pwsh -NoLogo", Text = p?.Command ?? "", FontFamily = SettingsKit.Mono };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "Terminal name");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(command, "Command");
        MentionPopup.AttachPlaceholders(command, () => CommandPlaceholders(false));
        var folder = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        FillProjects(folder, p?.Folder ?? "", UserFolder);
        var isDefault = new RadioButton { GroupName = "terminal-default", IsChecked = p?.Default == true || _terminalProfiles.Count == 0 && p is null, MinWidth = 0, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(isDefault, "Opened by +");
        var tools = new CheckBox { IsChecked = p?.CrewTools == true, MinWidth = 0, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tools, "Give it Crew's tools (Claude Code)");
        Hint(tools, "Adds --mcp-config with Crew's tools: open issues and diffs in Crew, Jira, pull requests. For Claude Code and its launchers.");
        var remove = IconButton("\uE74D", "Remove terminal");
        remove.VerticalAlignment = VerticalAlignment.Center;
        var grip = new FontIcon { Glyph = "\uE76F", FontSize = 12, Foreground = Theme.B(Theme.Current.Text3) };
        var row = TerminalGrid(grip, name, command, folder, tools, isDefault, remove);
        var entry = (name, command, folder, tools, isDefault, (UIElement)row);
        _terminalProfiles.Add(entry);
        _terminalList.Items.Add(row);
        _terminalHead.Visibility = Visibility.Visible;
        remove.Click += (_, _) =>
        {
            _terminalProfiles.Remove(entry);
            _terminalList.Items.Remove(row);
            if (_terminalProfiles.Count == 0) _terminalHead.Visibility = Visibility.Collapsed;
            else if (isDefault.IsChecked == true) _terminalProfiles[0].Default.IsChecked = true;
        };
    }

    private static Grid TerminalGrid(params FrameworkElement[] cells) =>
        TableRow([new GridLength(20), new GridLength(150), new GridLength(1, GridUnitType.Star), new GridLength(180), new GridLength(80), new GridLength(60), new GridLength(40)], cells);

    private Button AddCommandButton()
    {
        var add = CrewButton("\uE710", "Add command");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) => AddCommandRow(null);
        return add;
    }

    /// <summary>
    /// Rules in your own words: Write rules asks the AI (through Relay), with the Inbox's notifications as examples;
    /// what it writes arrives as draft cards to accept. Rules already there aren't added twice.
    /// </summary>
    private FrameworkElement RulesAiBox() => AiBox(
        "Describe a rule, e.g. replies to me go to Focused, mute build bots", "Write rules", "AI couldn't write the rules: ",
        async text =>
        {
            var (rules, error) = await _host.WriteInboxRulesAsync(text, CancellationToken.None);
            if (rules is null) return (null, error);
            if (rules.Count == 0) return (null, "nothing matched. Try words from the notification.");
            return (_rulesEditor!.AddAiDrafts(rules), null);
        }).Root;

    /// <summary>
    /// The AI bar: say what you want in your own words and press the button (or Enter); <paramref name="write"/> asks
    /// the AI, adds what it wrote below, and says what it did or gives the error. Shared by Notification rules and the
    /// status filters. The input empties once it worked and is kept when it didn't.
    /// </summary>
    private static (FrameworkElement Root, TextBox Describe) AiBox(string placeholder, string button, string failure,
        Func<string, Task<(string? Done, string? Error)>> write)
    {
        var p = Theme.Current;
        var describe = new TextBox { PlaceholderText = placeholder, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(describe, placeholder);
        var run = CrewButton("\uE945", button);
        run.VerticalAlignment = VerticalAlignment.Center;
        var spark = new FontIcon { Glyph = "\uE945", FontSize = 16, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center };
        var bar = new Grid { ColumnSpacing = 12 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(spark);
        Grid.SetColumn(describe, 1);
        bar.Children.Add(describe);
        Grid.SetColumn(run, 2);
        bar.Children.Add(run);
        var shell = new Border
        {
            Background = Theme.B(p.Page),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 8, 8, 8),
            Child = bar,
        };
        var busy = SkeletonLines(1); // while the AI writes
        busy.Visibility = Visibility.Collapsed;
        describe.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            if (run.IsEnabled) new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(run).Invoke(); // as a click
        };
        run.Click += async (_, _) =>
        {
            if (describe.Text.Trim().Length == 0) { describe.Focus(FocusState.Programmatic); return; }
            run.IsEnabled = describe.IsEnabled = false;
            busy.Visibility = Visibility.Visible;
            try
            {
                var (done, error) = await write(describe.Text);
                if (done is null) { Toast(describe, failure + error, error: true); return; }
                describe.Text = ""; // done: the box is ready for the next request (kept when the AI fails)
                Toast(describe, done);
            }
            catch (Exception ex) { Toast(describe, failure + ex.Message, error: true); }
            finally
            {
                run.IsEnabled = describe.IsEnabled = true;
                busy.Visibility = Visibility.Collapsed;
            }
        };
        return (new StackPanel { Spacing = 8, Children = { shell, busy } }, describe);
    }

    /// <summary>A terminal's first folder choice: no project, the user's own folder.</summary>
    private static readonly (string Label, string Tag) UserFolder = ("Contextual", "");

    /// <param name="first">
    /// The choice before the projects: by default "Any project" (a command runs in the project at hand); a
    /// terminal's is <see cref="UserFolder"/>, and a new one starts on it.
    /// </param>
    private void FillProjects(ComboBox box, string? selected, (string Label, string Tag)? first = null)
    {
        box.Items.Clear();
        // First: the project at hand when it runs (a merge's pull request, the project picked in Run a command).
        var current = new ComboBoxItem { Content = (first ?? ("Any project", ProjectCommand.CurrentProject)).Label, Tag = (first ?? ("", ProjectCommand.CurrentProject)).Tag };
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
        var command = new TextBox { Text = c?.Command ?? "" };
        // An agent's text is its first message, and can be left out (it then just starts); a shell's is required.
        void Hint() => command.PlaceholderText = CommandRunner.IsAgent((program.SelectedItem as ComboBoxItem)?.Tag as string ?? "terminal") ? "First message (optional)" : "pytest -q";
        Hint();
        program.SelectionChanged += (_, _) => Hint();
        var merge = new FlagToggle(MergeDialog.Glyph, "Offer on the merge button", c?.Merge == true);
        var run = new FlagToggle("\uE768", "The project's Run (▶ in Files)", c?.Run == true);
        MentionPopup.AttachPlaceholders(command, () => CommandPlaceholders(merge.IsChecked == true));
        var remove = IconButton("\uE74D", "Remove command");
        remove.VerticalAlignment = VerticalAlignment.Center;

        // A table: the column names once above the rows, every row on the same columns.
        if (_commandRows.Children.Count == 0)
            _commandRows.Children.Add(CommandGrid(
                ColumnHead("Program"), ColumnHead("Project"), ColumnHead("Title"), ColumnHead("Command"), EndHead("Run · Merge")));
        // The last column: the Run and merge toggles, then the bin.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { run.Root, merge.Root, remove } };
        var row = CommandGrid(program, project, title, command, actions);
        var entry = (program, project, title, command, merge, run, (UIElement)row);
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

    /// <summary>
    /// A Commands row's flag (Run: ▶ in the Git tab's Files runs it; Merge: offered on the merge button of its
    /// project's pull requests): its icon is the toggle, tinted in the accent when on, grey when off. A click flips it.
    /// </summary>
    private sealed class FlagToggle
    {
        private readonly Border _back = new() { CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
        private readonly FontIcon _icon;
        private readonly Button _button;
        private readonly string _name;
        private bool _on;

        public FrameworkElement Root => _back;

        public FlagToggle(string glyph, string name, bool on)
        {
            _name = name;
            _icon = new FontIcon { Glyph = glyph, FontSize = 15 };
            _button = IconButton(_icon, name);
            _button.Click += (_, _) => IsChecked = !_on;
            _back.Child = _button;
            IsChecked = on;
        }

        /// <summary>On or off (the name a CheckBox would have, so saving reads it the same).</summary>
        public bool? IsChecked
        {
            get => _on;
            set
            {
                _on = value == true;
                var p = Theme.Current;
                _back.Background = _on ? Theme.Soft(p.Accent) : null;
                _icon.Foreground = Theme.B(_on ? p.AccentText : p.Text3);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_button, _name + (_on ? " (on)" : " (off)"));
            }
        }
    }

    /// <summary>The last column's name, centred over its controls.</summary>
    private static TextBlock EndHead(string text)
    {
        var t = ColumnHead(text);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        return t;
    }

    private static Grid CommandGrid(params FrameworkElement[] cells) =>
        TableRow([new GridLength(120), new GridLength(155), new GridLength(120), new GridLength(1, GridUnitType.Star), new GridLength(128)], cells); // the command gets the room; the last: ▶, merge, bin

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
    private readonly Dictionary<string, (Border Root, Border Dot)> _folderRows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The project folders, a row each: its colour (as names show it on issues and the board), name and path, whether
    /// it's a git repo, Colour (the colours to pick from, with Auto) and remove. Rows are kept by folder; a change
    /// re-arranges them and repaints the dots.
    /// </summary>
    private void RenderColors()
    {
        var lines = ProjectLines();
        _colorRows.Children.Clear();
        foreach (var gone in _folderRows.Keys.Where(k => !lines.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList()) _folderRows.Remove(gone);
        if (lines.Count == 0)
        {
            var none = SettingsKit.Help("No folders yet: Add folder picks one.");
            none.Margin = new Thickness(18, 14, 18, 14);
            _colorRows.Children.Add(none);
            return;
        }
        for (var i = 0; i < lines.Count; i++)
        {
            var path = lines[i];
            if (!_folderRows.TryGetValue(path, out var row)) _folderRows[path] = row = FolderRow(path);
            var name = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
            row.Dot.Background = Theme.B(_colors.TryGetValue(name, out var c) ? c : Theme.Auto(name));
            row.Root.BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0);
            _colorRows.Children.Add(row.Root);
        }
    }

    private (Border Root, Border Dot) FolderRow(string path)
    {
        var p = Theme.Current;
        var name = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
        var shown = name.Length > 0 ? name : path;
        var dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
        var text = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = shown, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.B(p.Text1) },
                new TextBlock { Text = path, FontFamily = SettingsKit.Mono, FontSize = 12, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (!System.IO.Directory.Exists(path)) tools.Children.Add(SettingsKit.Pill("not found", p.Critical, p.CriticalText));
        else if (IsGitRepo(path)) tools.Children.Add(GitRepoPill());
        else
        {
            // Not a repo yet (Claude only): Init Git makes it one, on this click.
            var init = CrewButton(BranchIcon(), "Init Git");
            init.Click += async (_, _) => await InitGitAsync(path, shown, tools, init);
            tools.Children.Add(init);
        }
        var colour = CrewButton("\uE790", "Colour");
        colour.Click += (_, _) => PickColor(colour, name);
        colour.IsEnabled = name.Length > 0;
        var remove = IconButton("\uE711", "Remove " + shown);
        remove.Click += (_, _) =>
        {
            var lines = ProjectLines();
            lines.RemoveAll(l => l.Equals(path, StringComparison.OrdinalIgnoreCase));
            _projectPaths.Text = string.Join("\r", lines);
            ProjectsChanged();
        };
        tools.Children.Add(colour);
        tools.Children.Add(remove);
        var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(18, 10, 10, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(dot);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Grid.SetColumn(tools, 2);
        grid.Children.Add(tools);
        return (new Border { BorderBrush = Theme.B(p.Border), Child = grid }, dot);
    }

    private static bool IsGitRepo(string folder) =>
        System.IO.Directory.Exists(System.IO.Path.Combine(folder, ".git")) || System.IO.File.Exists(System.IO.Path.Combine(folder, ".git"));

    private static Border GitRepoPill() => SettingsKit.Pill("git repo", Theme.Current.Info, Theme.Current.InfoText);

    /// <summary>
    /// Init Git on a project folder that isn't a repo: git init and an empty first commit (<c>GitService.InitAsync</c>;
    /// the folder's files aren't added). The row's button becomes the git repo pill in place, and a toast says how it went.
    /// </summary>
    private async Task InitGitAsync(string path, string shown, Panel tools, Button init)
    {
        init.IsEnabled = false;
        string? error = null;
        try { await Task.Run(() => _host.Git.InitAsync(path, CancellationToken.None)); }
        catch (Exception ex)
        {
            Log.Error("init git " + shown, ex);
            error = ex.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? ex.Message;
        }
        var repo = IsGitRepo(path);
        if (repo && tools.Children.IndexOf(init) is var at and >= 0)
        {
            tools.Children.RemoveAt(at);
            tools.Children.Insert(at, GitRepoPill());
        }
        else init.IsEnabled = true;
        Toast(tools, error is null ? $"{shown} is a git repo now"
            : repo ? $"{shown} is a git repo, but its first commit failed: {error}"
            : $"Couldn't init git in {shown}: {error}", error: error is not null);
        if (repo && _gitResult.Text.Length > 0) await CheckGitAsync(); // an earlier Check said "not a git repo"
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
                BorderBrush = string.Equals(hex, current, StringComparison.OrdinalIgnoreCase) ? Theme.B(Theme.Current.Text1) : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            swatch.Click += (_, _) => { _colors[name] = hex; flyout.Hide(); RenderColors(); };
            grid.Children.Add(swatch);
        }
        var auto = CrewButton("\uE72C", "Auto", text: true);
        auto.Click += (_, _) => { _colors.Remove(name); flyout.Hide(); RenderColors(); };
        flyout.Content = new StackPanel { Spacing = 8, Children = { Text(name, "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2)), grid, auto } };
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
    /// <summary>
    /// Open after branch creation's apps, once: VS Code first, then IntelliJ IDEA and the rest; one not found on this
    /// PC is greyed with "not installed" (like a base branch that isn't on the remote).
    /// </summary>
    private void FillEditors()
    {
        if (_openAfterApp.Items.Count > 0) return;
        foreach (var e in Crew.Core.Settings.Editors.All)
        {
            var installed = EditorLauncher.Find(e.Id) is not null;
            var content = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
            content.Children.Add(new TextBlock { Text = e.Name, VerticalAlignment = VerticalAlignment.Center });
            if (!installed)
            {
                var note = new TextBlock { Text = "not installed", FontSize = 11, Foreground = Theme.B(Theme.Current.Text3), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(note, 1);
                content.Children.Add(note);
            }
            _openAfterApp.Items.Add(new ComboBoxItem { Content = content, Tag = e.Id, IsEnabled = installed, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
    }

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
        var detect = CrewButton("\uE721", "Detect");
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
