using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Ask Claude's agents, in its box after the model: how many may work at once, and each one's name, role and model
/// (<see cref="AgentTeam"/>). A role, a new role and a model are picked on a page of the same popup, with a way back.
/// Everything is saved as it's changed, for every thread's next question.
/// </summary>
internal sealed class AgentTeamPicker
{
    private const double Wide = 480;

    private readonly AppHost _host;
    private readonly TextBlock _count = new() { FontSize = 13 };
    private readonly Button _button;
    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.TopEdgeAlignedLeft };
    private readonly Grid _pages = new() { Width = Wide };
    private readonly StackPanel _home = new() { Spacing = 8 };
    private readonly StackPanel _team = new() { Spacing = 6 };
    private readonly Segments _amount = new([("", "Off"), .. Enumerable.Range(2, GitAgent.MaxAgents - 1).Select(n => ("", n.ToString(System.Globalization.CultureInfo.InvariantCulture)))], new Thickness(0));
    private readonly List<Row> _rows = [];
    private readonly SearchPicker _models = new("\uE943", "Search models") { GroupFilters = true, FixedWidth = Wide };
    private readonly FrameworkElement _modelList;
    private Dictionary<string, ModelRef> _refs = [];
    private int _of;
    private ModelRef _chat = new(null, null);
    private bool _leads;

    private readonly TextBlock _modelTitle = Title("");
    private StackPanel? _modelPage;

    public FrameworkElement Root => _button;

    public AgentTeamPicker(AppHost host)
    {
        _host = host;
        var p = Theme.Current;
        _button = PickerButton(AgentsBlock.Mark(p.AccentText), _count);
        var clear = Theme.B(p.Card2, 0);
        Paint(_button, clear, Theme.Soft(p.Text3), Theme.Soft(p.Text3), Theme.B(p.Text2), Theme.B(p.Text1), clear, clear);
        _button.Padding = new Thickness(7, 0, 7, 0);
        ((StackPanel)_button.Content).Spacing = 5;
        Named(_button, "Agents at once");

        _home.Children.Add(Title("Agents at once"));
        _home.Children.Add(_amount.Root);
        var heads = Columns();
        foreach (var (text, i) in new[] { "Name", "Role", "Model" }.Select((t, i) => (t, i)))
        {
            var head = new TextBlock { Text = text, FontSize = 12, Foreground = Theme.B(p.Text3), Margin = new Thickness(1, 0, 0, 0) };
            Grid.SetColumn(head, i);
            heads.Children.Add(head);
        }
        _team.Children.Add(heads);
        _home.Children.Add(_team);
        _amount.Picked += i =>
        {
            _host.SaveGitAskAgents(i == 0 ? 0 : i + 1);
            Show(_chat, _leads);
        };

        _modelList = _models.Embed(tag =>
        {
            var member = Team[_of];
            (member.Provider, member.Model) = tag.Length > 0 && _refs.TryGetValue(tag, out var m) ? (m.Provider, m.Model) : (null, null);
            Save();
            Home();
            _rows[_of].Model.Focus(FocusState.Programmatic);
        });

        _flyout.Content = _pages;
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = FlyoutBase(),
            Setters =
            {
                new Setter(FrameworkElement.MaxWidthProperty, Wide + 40),
                new Setter(Control.PaddingProperty, new Thickness(14)),
                new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled),
                new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
            },
        };
        _flyout.Opening += (_, _) => Home();
        _flyout.Closed += (_, _) => { foreach (var row in _rows) row.Rename(); }; // a name being typed
        _button.Flyout = _flyout;
    }

    private List<AgentMember> Team => _host.Settings.GitAskTeam;

    /// <summary>The button and the open popup as the settings are now.</summary>
    /// <param name="chat">The chat's own model: what "Same as chat" is.</param>
    /// <param name="leads">Whether that model can lead agents by name; else only how many is offered.</param>
    public void Show(ModelRef chat, bool leads)
    {
        (_chat, _leads) = (chat, leads);
        var most = Math.Clamp(_host.Settings.GitAskAgents, 0, GitAgent.MaxAgents);
        _count.Text = most == 0 ? "Off" : most.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _amount.Select(most == 0 ? 0 : most - 1);
        if (leads && Team.Count < most) _host.SaveGitAskTeam(AgentTeam.Filled(Team, most, Random.Shared));
        var shown = leads ? most : 0;
        while (_rows.Count < shown)
        {
            var row = new Row(this, _rows.Count);
            _rows.Add(row);
            _team.Children.Add(row.Root);
        }
        _team.Visibility = shown > 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < _rows.Count; i++)
        {
            _rows[i].Root.Visibility = i < shown ? Visibility.Visible : Visibility.Collapsed;
            if (i < shown) _rows[i].Show();
        }
    }

    private void Save()
    {
        _host.SaveGitAskTeam(Team);
        Show(_chat, _leads);
    }

    // ---- The popup's pages ----------------------------------------------------------------------------------------

    private void Page(FrameworkElement page)
    {
        _pages.Children.Clear();
        _pages.Children.Add(page);
    }

    private void Home()
    {
        Show(_chat, _leads);
        Page(_home);
    }

    private static TextBlock Title(string text) => new() { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.Text1), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    private static StackPanel Under(string title, Action back, FrameworkElement content) => Under(Title(title), back, content);

    private static StackPanel Under(TextBlock title, Action back, FrameworkElement content)
    {
        var arrow = ToolButton("\uE72B", "Back", 12, 28);
        arrow.Click += (_, _) => back();
        return new StackPanel { Spacing = 8, Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(-6, -4, 0, 0), Children = { arrow, title } }, content } };
    }

    private void PickRole(int index)
    {
        _of = index;
        var p = Theme.Current;
        var member = Team[index];
        var list = new StackPanel { Spacing = 2 };
        Button? chosen = null;
        foreach (var role in AgentTeam.Roles(_host.Settings))
        {
            var on = string.Equals(role.Name, member.Role, StringComparison.OrdinalIgnoreCase);
            var row = RoleRow(role, on);
            row.Click += (_, _) => SetRole(index, role.Name);
            if (on) chosen = row;
            list.Children.Add(row);
        }
        var add = CrewButton("\uE710", "Define new", text: true);
        add.Click += (_, _) => DefineRole(index);
        Page(Under($"{member.Name}\u2019s role", Home, new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new ScrollViewer { Content = list, MaxHeight = 400, HorizontalScrollMode = ScrollMode.Disabled },
                new Border { BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 6, 0, 0), Child = add },
            },
        }));
        if (chosen is not null) OnceLoaded(chosen, () => chosen.Focus(FocusState.Programmatic));
    }

    private void SetRole(int index, string role)
    {
        Team[index].Role = role;
        Save();
        Home();
        _rows[index].Role.Focus(FocusState.Programmatic);
    }

    private static Button RoleRow(AgentRole role, bool on)
    {
        var p = Theme.Current;
        var line = new Grid { ColumnSpacing = 10 };
        foreach (var w in new[] { new GridLength(104), new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(14) }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var tick = new FontIcon { Glyph = "\uE73E", FontSize = 12, Foreground = Theme.B(p.AccentText), Visibility = on ? Visibility.Visible : Visibility.Collapsed };
        var column = 0;
        foreach (var e in new FrameworkElement[]
        {
            new TextBlock { Text = role.Name, FontSize = 13, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock { Text = role.Line, FontSize = 12, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock { Text = role.Edits ? "Can edit" : "Read only", FontSize = 12, Foreground = Theme.B(p.Text3) },
            tick,
        })
        {
            e.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(e, column++);
            line.Children.Add(e);
        }
        var row = new Button
        {
            Content = line,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Height = 32,
            MinHeight = 0,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
        };
        var clear = Theme.B(p.Card2, 0);
        Paint(row, on ? Theme.Soft(p.Accent) : clear, Theme.Soft(on ? p.Accent : p.Text3), Theme.Soft(on ? p.Accent : p.Text3), Theme.B(p.Text1), Theme.B(p.Text1), clear, clear);
        Named(row, role.Name);
        return row;
    }

    private void DefineRole(int index)
    {
        var p = Theme.Current;
        var name = new TextBox { MaxLength = AgentTeam.NameLength, FontSize = 13 };
        Named(name, "Name");
        var about = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 92, FontSize = 13, MaxLength = 2000 };
        Named(about, "What it does");
        Plain(name);
        Plain(about);
        var edits = false;
        var may = new Segments([("", "Read only"), ("", "Can edit")], new Thickness(0)) { Root = { Width = 220 } };
        may.Picked += i => edits = i == 1;
        var problem = new TextBlock { FontSize = 12, Foreground = Theme.B(p.CriticalText), Visibility = Visibility.Collapsed };
        void Say(string why) => (problem.Text, problem.Visibility) = (why, why.Length > 0 ? Visibility.Visible : Visibility.Collapsed);
        var cancel = CrewButton("", "Cancel", text: true);
        cancel.Click += (_, _) => PickRole(index);
        var save = CrewButton("", "Save", primary: true);
        save.Click += (_, _) =>
        {
            if (AgentTeam.Problem(_host.Settings, name.Text, about.Text) is { } why)
            {
                Say(why);
                (about.Text.Trim().Length == 0 && name.Text.Trim().Length > 0 ? about : name).Focus(FocusState.Programmatic);
                return;
            }
            var role = new AgentRole { Name = name.Text.Trim(), About = about.Text.Trim().ReplaceLineEndings("\n"), Edits = edits };
            _host.SaveAgentRoles([.. _host.Settings.AgentRoles, role]);
            SetRole(index, role.Name);
        };
        name.TextChanged += (_, _) => Say("");
        about.TextChanged += (_, _) => Say("");
        var foot = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) foot.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var column = 0;
        foreach (var e in new FrameworkElement[] { may.Root, new Border(), cancel, save })
        {
            Grid.SetColumn(e, column++);
            foot.Children.Add(e);
        }
        Page(Under("New role", () => PickRole(index), new StackPanel { Spacing = 10, Children = { Field("Name", name), Field("What it does", about), problem, foot } }));
        OnceLoaded(name, () => name.Focus(FocusState.Programmatic));
    }

    private async void PickModel(int index)
    {
        _of = index;
        var member = Team[index];
        // One page for every agent, made once: the list can't be put on a second page.
        var page = _modelPage ??= Under(_modelTitle, Home, _modelList);
        _modelTitle.Text = $"{member.Name}\u2019s model";
        void Fill(IReadOnlyList<ModelChoice> all)
        {
            var models = all.Where(m => !m.IsAuto).ToList();
            _refs = models.ToDictionary(m => new ModelRef(m.Provider, m.Model).Id, m => new ModelRef(m.Provider, m.Model));
            var choices = new List<SearchPicker.Choice> { new("", "Same as chat", null, RelayAgentCli.PlainName(_chat.Model ?? _chat.Provider ?? "")) };
            var own = member.SameAsChat ? null : new ModelRef(member.Provider, member.Model);
            if (own is not null && _refs.TryAdd(own.Id, own)) choices.Add(new(own.Id, own.Model ?? own.Id, own.Provider)); // Relay no longer lists it
            choices.AddRange(models.Select(m => BuilderAgents.Model(m, _host.Settings)));
            _models.Set(choices, own?.Id ?? "");
        }
        bool Here() => _of == index && _pages.Children.Contains(page);
        Page(page);
        _models.Begin();
        Fill(await BuilderAgents.ModelsAsync());
        if (!Here()) return;
        // What's known shows at once; what changed meanwhile (a tool installed or gone) comes in place.
        _models.Loading(true);
        var now = await BuilderAgents.RefreshAsync();
        if (Here() && now is not null) Fill(now);
        _models.Loading(false);
    }

    // ---- One agent ------------------------------------------------------------------------------------------------

    private static Grid Columns()
    {
        var g = new Grid { ColumnSpacing = 6 };
        foreach (var w in new[] { new GridLength(96), new GridLength(122), new GridLength(1, GridUnitType.Star) }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        return g;
    }

    private static void Named(UIElement e, string name) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(e, name);

    /// <summary>A text box on the page's colour, as the selectors beside it.</summary>
    private static void Plain(TextBox box)
    {
        var p = Theme.Current;
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            box.Resources["TextControlBackground" + state] = Theme.B(state == "PointerOver" ? p.Card2 : p.Page);
            if (state != "Focused") box.Resources["TextControlBorderBrush" + state] = Theme.B(p.Border);
        }
        box.CornerRadius = new CornerRadius(6);
    }

    private static void OnceLoaded(FrameworkElement e, Action run)
    {
        void Loaded(object _, RoutedEventArgs __) { e.Loaded -= Loaded; run(); }
        e.Loaded += Loaded;
    }

    /// <summary>An agent's line: its name to type over, its role and its model to pick. Made once, changed in place.</summary>
    private sealed class Row
    {
        private readonly AgentTeamPicker _of;
        private readonly int _index;
        private readonly TextBox _name = new() { FontSize = 13, MaxLength = AgentTeam.NameLength, Height = 32, MinHeight = 0, Padding = new Thickness(9, 5, 4, 4), IsSpellCheckEnabled = false };
        private readonly TextBlock _role = new(), _model = new(), _provider = new() { FontSize = 12, Foreground = Theme.B(Theme.Current.Text3) };

        public Grid Root { get; } = Columns();
        public Button Role { get; }
        public Button Model { get; }

        public Row(AgentTeamPicker of, int index)
        {
            (_of, _index) = (of, index);
            Plain(_name);
            Role = Select(_role, null);
            Model = Select(_model, _provider);
            Role.Click += (_, _) => { Rename(); of.PickRole(index); };
            Model.Click += (_, _) => { Rename(); of.PickModel(index); };
            _name.LostFocus += (_, _) => Rename();
            _name.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                Rename();
                e.Handled = true;
            };
            Grid.SetColumn(Role, 1);
            Grid.SetColumn(Model, 2);
            Root.Children.Add(_name);
            Root.Children.Add(Role);
            Root.Children.Add(Model);
        }

        /// <summary>Takes the name typed; one it can't have goes back to what it was.</summary>
        public void Rename()
        {
            if (_index >= _of.Team.Count) return;
            var (member, typed) = (_of.Team[_index], _name.Text.Trim());
            if (typed == member.Name) return;
            if (!AgentTeam.CanName(_of.Team, _index, typed)) { _name.Text = member.Name; return; }
            member.Name = typed;
            _of.Save();
        }

        public void Show()
        {
            var m = _of.Team[_index];
            if (_name.FocusState == FocusState.Unfocused || _name.Text.Trim() == m.Name) _name.Text = m.Name;
            _role.Text = m.Role;
            _model.Text = m.SameAsChat ? "Same as chat" : RelayAgentCli.PlainName(m.Model is { Length: > 0 } model ? model : m.Provider!);
            _provider.Text = m.SameAsChat ? "" : m.Provider;
            Named(_name, $"Name of agent {_index + 1}");
            Named(Role, $"{m.Name}: role, {m.Role}");
            Named(Model, $"{m.Name}: model, {_model.Text}");
        }

        private static Button Select(TextBlock label, TextBlock? note)
        {
            var p = Theme.Current;
            label.FontSize = 13;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.VerticalAlignment = VerticalAlignment.Center;
            var line = new Grid { ColumnSpacing = 8 };
            foreach (var w in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var chevron = new FontIcon { Glyph = "\uE70D", FontSize = 10, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(chevron, 2);
            line.Children.Add(label);
            line.Children.Add(chevron);
            if (note is not null)
            {
                note.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(note, 1);
                line.Children.Add(note);
            }
            var b = new Button
            {
                Content = line,
                Height = 32,
                MinHeight = 0,
                Padding = new Thickness(10, 0, 9, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            Paint(b, Theme.B(p.Page), Theme.Soft(p.Text3), Theme.Soft(p.Text3), Theme.B(p.Text1), Theme.B(p.Text1), Theme.B(p.Border), Theme.B(p.Border));
            return b;
        }
    }
}
