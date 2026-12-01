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
public sealed class SettingsPage
{
    private const string StoredSecret = "Stored — leave empty to keep";
    private readonly AppHost _host = AppHost.Instance;
    private readonly CrewSettings _s;

    // Jira
    private readonly TextBox _baseUrl = new() { Header = "Jira site" };
    private readonly TextBox _email = new() { Header = "Jira email" };
    private readonly PasswordBox _token = new() { Header = "Jira API token" };
    private readonly TextBox _projects = new() { Header = "Project keys (comma separated)" };
    private readonly TextBlock _jiraResult = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    // Team
    private readonly StackPanel _teamRows = new() { Spacing = 4 };
    private readonly TextBox _statuses = new() { Header = "\"In progress\" status names (comma separated)" };
    private readonly NumberBox _staleDays = new() { Header = "Stale after (days without update)", Minimum = 1, Maximum = 60, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    private readonly TextBlock _teamResult = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    // Alerts
    private readonly NumberBox _poll = new() { Header = "Poll every (seconds, min 30)", Minimum = 30, Maximum = 3600, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    private readonly ToggleSwitch _ownChanges = new() { Header = "Alert me about my own changes" };

    // AI
    private readonly PasswordBox _relayKey = new() { Header = "Relay key (from: relay key add crew)" };
    private readonly AutoSuggestBox _model = new()
    {
        Header = "Add a model",
        PlaceholderText = "Search models: name, provider, free, paid, local…",
        MinWidth = 420,
        QueryIcon = new SymbolIcon(Symbol.Find),
        UpdateTextOnSelect = false,
    };
    private List<ModelChoice> _choices = [];
    private readonly ToggleSwitch _fallback = new() { Header = "After the list, fall back to Auto (free → laptop Ollama)" };
    private readonly StackPanel _chainRows = new() { Spacing = 6 };
    private List<ModelRef> _chain = [];
    private readonly TextBlock _aiResult = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly ToggleSwitch _daily = new() { Header = "Daily team brief" };
    private readonly TimePicker _dailyAt = new() { Header = "Daily brief at", ClockIdentifier = "24HourClock", MinuteIncrement = 5 };

    // Git
    private readonly TextBox _gitRepos = new() { Header = "Repository folders (one per line)", AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 64, PlaceholderText = @"C:\code\backend" };
    private readonly TextBlock _gitResult = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    // General
    private readonly ToggleSwitch _startup = new() { Header = "Start with Windows" };
    private readonly ComboBox _theme = new() { Header = "Theme", MinWidth = 260 };
    private readonly ComboBox _widgetCorner = new() { Header = "Glance tile position", MinWidth = 200 };
    private readonly Slider _widgetOpacity = new() { Header = "Glance tile opacity (%)", Minimum = 20, Maximum = 100, StepFrequency = 5, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ToggleSwitch _apiOn = new() { Header = "Local API for other programs on this PC (127.0.0.1, no key)" };
    private readonly NumberBox _apiPort = new() { Header = "Local API port", Minimum = 1024, Maximum = 65535, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    private readonly TextBlock _apiStatus = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    private readonly TextBlock _saveResult = Text("", "CaptionTextBlockStyle", "SystemFillColorCriticalBrush");

    private sealed record TeamRow(string AccountId, string JiraName, CheckBox Check, TextBox Name, ComboBox Group);
    private readonly List<TeamRow> _team = [];

    /// <summary>Raised on Save or Cancel; the window closes the tab.</summary>
    public event Action? CloseRequested;

    public UIElement Root { get; }

    public SettingsPage()
    {

        _s = _host.SettingsStore.Load();
        Root = Layout();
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
        // Search to add: filter as you type (every word must match); picking a result adds it to the list.
        _model.TextChanged += (box, e) =>
        {
            if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            ShowModelMatches(box.Text);
        };
        _model.GotFocus += (_, _) => { if (_model.Text.Length == 0) ShowModelMatches(""); };
        _model.QuerySubmitted += (_, e) =>
        {
            var label = e.ChosenSuggestion as string ?? (MatchingModels(_model.Text).Count == 1 ? Label(MatchingModels(_model.Text)[0]) : null);
            if (_choices.FirstOrDefault(c => Label(c) == label) is not { } m) return;
            var r = new ModelRef(m.Provider, m.Model);
            if (_chain.All(x => x.Id != r.Id)) _chain.Add(r);
            _model.Text = "";
            _model.IsSuggestionListOpen = false;
            RenderChain();
        };
        var testAi = CrewButton("\uE73E", "Test");
        var clearAi = CrewButton("\uE74D", "Clear saved AI answers");
        clearAi.Click += (_, _) =>
        {
            AppHost.Instance.ClearAiCache();
            _aiResult.Text = "Saved AI answers cleared. The next request asks the AI again.";
        };
        testAi.Click += async (_, _) => await TestAiAsync();
        var addRepo = CrewButton("\uE8B7", "Add");
        addRepo.Click += async (_, _) => await AddRepoAsync();
        var checkGit = CrewButton("\uE73E", "Check");
        checkGit.Click += async (_, _) => await CheckGitAsync();
        var save = CrewButton("\uE74E", "Save", primary: true);
        save.Click += async (_, _) => await SaveAsync();
        var cancel = CrewButton("\uE711", "Cancel", text: true);
        cancel.Click += (_, _) => CloseRequested?.Invoke();

        var panel = new StackPanel { Spacing = 24, Padding = new Thickness(24, 16, 24, 24), HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(Text("Settings", "TitleTextBlockStyle"));
        panel.Children.Add(Section("Jira", _baseUrl, _email, _token, _projects, Row(testJira, _jiraResult)));
        panel.Children.Add(Section("Team",
            Row(loadTeam, _teamResult),
            Text("Tick the people to watch. You can shorten their names (toasts use them) and put people in groups to filter by.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            _teamRows, _statuses, _staleDays));
        panel.Children.Add(Section("Alerts", _poll, _ownChanges));
        panel.Children.Add(Section("AI analysis", _relayKey,
            Text("Models, tried in order. If one fails Crew uses the next: limits lock it until they reset, broken models are stopped until you re-enable them.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            _chainRows, Row(_model, loadModels), _fallback, Row(testAi, clearAi, _aiResult), _daily, _dailyAt));
        panel.Children.Add(Section("Git",
            Text("Crew reads these repos for branches and commits that name an issue key (e.g. INSTRUCT-24) and whether they are merged into main, so the AI knows what really shipped. It only reads and fetches; it never changes your files.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"),
            _gitRepos, Row(addRepo, checkGit, _gitResult)));
        panel.Children.Add(Section("General", _theme, _widgetCorner, _widgetOpacity, _startup, _apiOn, _apiPort, _apiStatus));

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(24, 12, 24, 16), Children = { _saveResult, save, cancel } };
        _saveResult.VerticalAlignment = VerticalAlignment.Center;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scroll = new ScrollViewer
        {
            Content = panel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        Grid.SetRow(footer, 1);
        root.Children.Add(scroll);
        root.Children.Add(footer);
        return root;
    }

    private static UIElement Section(string title, params UIElement[] children)
    {
        var p = new StackPanel { Spacing = 12 };
        p.Children.Add(Text(title, "SubtitleTextBlockStyle"));
        foreach (var c in children) p.Children.Add(c);
        return Card(p);
    }

    private static StackPanel Row(params UIElement[] children)
    {
        // Next to a labelled field (e.g. a dropdown with a header), line buttons up with the field, not the label.
        var labelled = children.Any(c => c is ComboBox { Header: not null });
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var c in children)
        {
            if (c is FrameworkElement f && c is not ComboBox) f.VerticalAlignment = labelled ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            p.Children.Add(c);
        }
        return p;
    }

    private void LoadValues()
    {
        _baseUrl.Text = _s.JiraBaseUrl;
        _email.Text = _s.JiraEmail;
        if (_host.Secrets.Get(SecretNames.Jira) != null) _token.PlaceholderText = StoredSecret;
        _projects.Text = string.Join(", ", _s.ProjectKeys);
        foreach (var m in _s.Team) AddTeamRow(m.AccountId, m.DisplayName, m.DisplayName, true, m.Group);
        _statuses.Text = string.Join(", ", _s.InProgressStatuses);
        _staleDays.Value = _s.StaleDays;
        _poll.Value = _s.EffectivePollSeconds;
        _ownChanges.IsOn = _s.AlertOnMyChanges;
        if (_host.Secrets.Get(SecretNames.Relay) != null) _relayKey.PlaceholderText = StoredSecret;
        _fallback.IsOn = _s.AiFallbackToAuto;
        _chain = _s.AiChain.Count > 0 ? _s.AiChain.ToList()
            : _s.AiProvider is not null ? [new ModelRef(_s.AiProvider, _s.AiModel)]
            : [new ModelRef(null, null)];
        RenderChain();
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
        _gitRepos.Text = string.Join("\r", _s.GitRepos);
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

    private async Task TestJiraAsync()
    {
        if (EnteredJira(_jiraResult) is not { } jira) return;
        _jiraResult.Text = "Connecting…";
        try
        {
            var me = await jira.MyselfAsync(CancellationToken.None);
            _s.MyAccountId = me.AccountId;
            _s.MyDisplayName = me.DisplayName;
            _jiraResult.Text = $"Connected as {me.DisplayName}";
        }
        catch (Exception ex) { _jiraResult.Text = ex is JiraException je ? je.Message : "Can't reach Jira: " + ex.Message; }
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
        _model.PlaceholderText = $"Search {_choices.Count} models: name, provider, free, paid, local…";
    }

    /// <summary>Models whose label contains every word typed (case-insensitive).</summary>
    private List<ModelChoice> MatchingModels(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return _choices.Where(c =>
        {
            var label = Label(c);
            return words.All(w => label.Contains(w, StringComparison.OrdinalIgnoreCase));
        }).ToList();
    }

    private void ShowModelMatches(string query)
    {
        var matches = MatchingModels(query).Take(60).Select(Label).ToList();
        if (matches.Count == 0) matches = ["No models match"];
        _model.ItemsSource = matches;
        _model.IsSuggestionListOpen = true;
    }

    private string Label(ModelChoice c)
    {
        if (c.IsAuto) return c.Label;
        var local = _s.LocalProviders.Contains(c.Provider!, StringComparer.OrdinalIgnoreCase);
        var kind = local ? "local" : c.Selectable ? "free" : "paid";
        return $"{c.Provider} / {c.Model} · {kind}{(c.Offline ? " · offline" : "")}";
    }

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

    private async Task SaveAsync()
    {
        _saveResult.Text = "";
        if (!Uri.TryCreate(_baseUrl.Text.Trim(), UriKind.Absolute, out _)) { _saveResult.Text = "The Jira site must be a URL."; return; }
        var projects = SplitList(_projects.Text);
        var statuses = SplitList(_statuses.Text);
        if (projects.Count == 0) { _saveResult.Text = "Add at least one project key."; return; }
        if (statuses.Count == 0) { _saveResult.Text = "Add at least one \"in progress\" status."; return; }

        var ai = AiSettingsFromForm();
        _s.JiraBaseUrl = _baseUrl.Text.Trim().TrimEnd('/');
        _s.JiraEmail = _email.Text.Trim();
        _s.ProjectKeys = projects.Select(p => p.ToUpperInvariant()).ToList();
        _s.Team = _team.Where(t => t.Check.IsChecked == true)
            .Select(t => new TeamMember(t.AccountId, string.IsNullOrWhiteSpace(t.Name.Text) ? t.JiraName : t.Name.Text.Trim(),
                GroupOf(t.Group)))
            .ToList();
        _s.InProgressStatuses = statuses;
        _s.StaleDays = double.IsNaN(_staleDays.Value) ? 3 : (int)_staleDays.Value;
        _s.PollSeconds = double.IsNaN(_poll.Value) ? 60 : Math.Max(30, (int)_poll.Value);
        _s.AlertOnMyChanges = _ownChanges.IsOn;
        _s.AiChain = ai.AiChain;
        _s.AiProvider = null; // replaced by the chain
        _s.AiModel = null;
        _s.AiFallbackToAuto = _fallback.IsOn;
        _s.DailyBrief = _daily.IsOn;
        _s.DailyBriefAt = TimeOnly.FromTimeSpan(_dailyAt.Time);
        _s.StartWithWindows = _startup.IsOn;
        _s.WidgetOpacity = (int)_widgetOpacity.Value;
        _s.WidgetCorner = (_widgetCorner.SelectedItem as ComboBoxItem)?.Tag as string ?? "BottomRight";
        App.ApplyWidgetSettings(_s.WidgetOpacity, _s.WidgetCorner);
        var oldTheme = _s.Theme;
        _s.Theme = (_theme.SelectedItem as ComboBoxItem)?.Tag as string ?? Theme.System;
        _s.GitRepos = GitRepoLines();
        _s.ApiEnabled = _apiOn.IsOn;
        _s.ApiPort = double.IsNaN(_apiPort.Value) ? Crew.Core.Api.ApiServer.DefaultPort : (int)_apiPort.Value;

        if (!string.IsNullOrEmpty(_token.Password)) _host.Secrets.Set(SecretNames.Jira, _token.Password);
        if (!string.IsNullOrEmpty(_relayKey.Password)) _host.Secrets.Set(SecretNames.Relay, _relayKey.Password);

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
        _host.SettingsStore.Save(_s);
        _host.ReloadSettings();
        await ApplyStartupAsync(_s.StartWithWindows);
        _ = App.RefreshNowAsync();
        CloseRequested?.Invoke();
        if (!string.Equals(oldTheme, _s.Theme, StringComparison.OrdinalIgnoreCase)) App.RunOnUi(() => App.ApplyTheme(_s.Theme));
    }

    private List<string> GitRepoLines() =>
        _gitRepos.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Trim('"')).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private async Task AddRepoAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        if (await picker.PickSingleFolderAsync() is not { } folder) return;
        var lines = GitRepoLines();
        if (!lines.Contains(folder.Path, StringComparer.OrdinalIgnoreCase)) lines.Add(folder.Path);
        _gitRepos.Text = string.Join("\r", lines);
        await CheckGitAsync();
    }

    /// <summary>Checks each folder is a git repo with a main branch.</summary>
    private async Task CheckGitAsync()
    {
        var lines = GitRepoLines();
        if (lines.Count == 0) { _gitResult.Text = "No folders yet."; return; }
        _gitResult.Text = "Checking…";
        var results = new List<string>();
        foreach (var repo in lines)
        {
            var error = await Task.Run(() => _host.Git.CheckAsync(repo, CancellationToken.None));
            results.Add($"{System.IO.Path.GetFileName(repo.TrimEnd('\\', '/'))}: {error ?? "ok"}");
        }
        _gitResult.Text = string.Join(" · ", results);
    }

    private static async Task ApplyStartupAsync(bool on)
    {
        try
        {
            var task = await StartupTask.GetAsync("CrewStartup");
            if (on && task.State == StartupTaskState.Disabled) await task.RequestEnableAsync();
            else if (!on && task.State == StartupTaskState.Enabled) task.Disable();
        }
        catch (Exception) { /* not packaged */ }
    }
}
