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
/// Ask Claude's agents, in its box after the model: when it uses them, how many may work at once, and who they are
/// (<see cref="AgentTeam"/>). A click on one opens it, in the same popup, to change its name, role or model.
/// Everything is saved as it's changed, for every thread's next question.
/// </summary>
internal sealed class AgentTeamPicker
{
    private const double Wide = 340;
    /// <summary>The fewest there can be, when there are any: one alone is only a slower chat.</summary>
    private const int Fewest = 2;

    private readonly AppHost _host;
    private readonly TextBlock _count = new() { FontSize = 13 };
    private readonly Button _button;
    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.TopEdgeAlignedLeft };
    private readonly Grid _pages = new() { Width = Wide };
    private readonly StackPanel _home = new() { Spacing = 8 };
    private readonly Segments _when = new([("", "Off"), ("", "When needed"), ("", "Always")], new Thickness(2, 0, 2, 0));
    private readonly TextBlock _says = Words(12.5, Theme.Current.Text2);
    private readonly Grid _atOnce = new() { Margin = new Thickness(10, 4, 2, 0) };
    private readonly StackPanel _people = new() { Spacing = 2 };
    private readonly List<PersonRow> _rows = [];
    private readonly TextBlock _amount = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Width = 32, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _fewer = ToolButton("\uE738", "Fewer agents", 11, 28), _more = ToolButton("\uE710", "More agents", 11, 28);
    private readonly SearchPicker _roles = new("", "Search roles") { NoSearch = true, Ticks = true, FixedWidth = 300, MoreGlyph = "\uE710", MoreCloses = true };
    private readonly SearchPicker _models = new("\uE943", "Search models") { GroupFilters = true };
    private readonly AgentPage _agent;
    private Dictionary<string, ModelRef> _refs = [];
    private int _of;
    /// <summary>How many there were before Off, for when they're back.</summary>
    private int _before = 3;
    /// <summary>The button's fill: tinted while every question uses them, so it's seen in a narrow box too.</summary>
    private readonly SolidColorBrush _fill = Theme.B(Theme.Current.Card2, 0);
    private bool _narrow;
    private ModelRef _chat = new(null, null);
    private bool _leads;

    public FrameworkElement Root => _button;

    public AgentTeamPicker(AppHost host)
    {
        _host = host;
        var p = Theme.Current;
        _button = PickerButton(AgentsBlock.Mark(p.AccentText), _count);
        var clear = Theme.B(p.Card2, 0);
        Paint(_button, _fill, Theme.Soft(p.Text3), Theme.Soft(p.Text3), Theme.B(p.Text2), Theme.B(p.Text1), clear, clear);
        _button.Padding = new Thickness(7, 0, 7, 0);
        ((StackPanel)_button.Content).Spacing = 5;

        _amount.Foreground = Theme.B(p.Text1);
        _fewer.Click += (_, _) => Count(-1);
        _more.Click += (_, _) => Count(1);
        _when.Picked += i => Save(i == 0 ? 0 : Most == 0 ? _before : Most, i == 2);
        _atOnce.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _atOnce.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var stepper = new StackPanel { Orientation = Orientation.Horizontal, Children = { _fewer, _amount, _more } };
        Grid.SetColumn(stepper, 1);
        _atOnce.Children.Add(new TextBlock { Text = "At once", FontSize = 13, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center });
        _atOnce.Children.Add(stepper);
        var title = Title("Agents");
        title.Margin = new Thickness(10, 2, 0, 0);
        _says.Margin = new Thickness(10, 0, 10, 0);
        _home.Children.Add(title);
        _home.Children.Add(_when.Root);
        _home.Children.Add(_says);
        _home.Children.Add(_atOnce);
        _home.Children.Add(new ScrollViewer { Content = _people, MaxHeight = 480, HorizontalScrollMode = ScrollMode.Disabled });

        _agent = new AgentPage(this);
        _roles.More = ("New role", () => DefineRole(_of));
        _roles.Changed += role =>
        {
            Team[_of].Role = role;
            Save();
        };
        _models.Changed += tag =>
        {
            var member = Team[_of];
            (member.Provider, member.Model) = tag.Length > 0 && _refs.TryGetValue(tag, out var m) ? (m.Provider, m.Model) : (null, null);
            Save();
        };

        _flyout.Content = _pages;
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = FlyoutBase(),
            Setters =
            {
                new Setter(FrameworkElement.MaxWidthProperty, Wide + 40),
                new Setter(Control.PaddingProperty, new Thickness(8, 10, 8, 8)),
                new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled),
                new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
            },
        };
        _flyout.Opening += (_, _) => Home();
        _flyout.Opened += (_, _) => _when.Focus(); // on what's picked: Enter then changes nothing
        _flyout.Closed += (_, _) => _agent.Rename(); // a name being typed
        _button.Flyout = _flyout;
    }

    private List<AgentMember> Team => _host.Settings.GitAskTeam;

    private int Most => Math.Clamp(_host.Settings.GitAskAgents, 0, GitAgent.MaxAgents);

    /// <summary>A narrow box: the button leaves out "Always", so the model's name beside it has room.</summary>
    public void Narrow(bool narrow)
    {
        if (_narrow == narrow) return;
        _narrow = narrow;
        Show(_chat, _leads);
    }

    private void Count(int by) => Save(Math.Clamp(Most + by, Fewest, GitAgent.MaxAgents), _host.Settings.GitAskAgentsAlways);

    private void Save(int most, bool always)
    {
        if (most == 0) _before = Math.Max(Most, Fewest);
        _host.SaveGitAskAgents(most, always);
        Show(_chat, _leads);
    }

    /// <summary>The button and the open popup as the settings are now.</summary>
    /// <param name="chat">The chat's own model: what "Same as chat" is.</param>
    /// <param name="leads">Whether that model can lead agents by name; else only how many is offered.</param>
    public void Show(ModelRef chat, bool leads)
    {
        (_chat, _leads) = (chat, leads);
        var most = Most;
        var always = most > 0 && _host.Settings.GitAskAgentsAlways;
        _amount.Text = most.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _count.Text = most == 0 ? "Off" : always && !_narrow ? _amount.Text + " · Always" : _amount.Text;
        _fill.Color = (always ? Theme.Soft(Theme.Current.AccentText) : Theme.B(Theme.Current.Card2, 0)).Color;
        Named(_button, most == 0 ? "Agents, off" : always ? $"Agents, {most}, always" : $"Agents, {most}");
        _when.Select(most == 0 ? 0 : always ? 2 : 1);
        _says.Text = most == 0 ? "Claude works alone." : always ? "Every question is shared out. Takes longer." : "For big work, or when you ask for them.";
        _atOnce.Visibility = most > 0 ? Visibility.Visible : Visibility.Collapsed;
        _fewer.IsEnabled = most > Fewest;
        _more.IsEnabled = most < GitAgent.MaxAgents;
        if (leads && Team.Count < most) _host.SaveGitAskTeam(AgentTeam.Filled(Team, most, Random.Shared));
        var shown = leads ? most : 0;
        while (_rows.Count < shown)
        {
            var index = _rows.Count;
            var row = new PersonRow();
            row.Root.Click += (_, _) => Open(index);
            _rows.Add(row);
            _people.Children.Add(row.Root);
        }
        for (var i = 0; i < _rows.Count; i++)
        {
            _rows[i].Root.Visibility = i < shown ? Visibility.Visible : Visibility.Collapsed;
            if (i < shown) _rows[i].Show(Team[i]);
        }
        if (_of < Team.Count) _agent.Show(Team[_of], AgentTeam.Role(_host.Settings, Team[_of].Role));
    }

    private void Save()
    {
        _host.SaveGitAskTeam(Team);
        Show(_chat, _leads);
    }

    private static string ModelOf(AgentMember m) => m.SameAsChat ? "Same as chat" : RelayAgentCli.PlainName(m.Model is { Length: > 0 } model ? model : m.Provider!);

    // ---- The popup's pages ----------------------------------------------------------------------------------------

    private void Page(FrameworkElement page)
    {
        _pages.Children.Clear();
        _pages.Children.Add(page);
    }

    private void Home()
    {
        _agent.Rename();
        Show(_chat, _leads);
        Page(_home);
    }

    private void Open(int index)
    {
        _of = index;
        Show(_chat, _leads);
        Page(_agent.Root);
    }

    private void Back()
    {
        Home();
        _rows[_of].Root.Focus(FocusState.Programmatic);
    }

    private static TextBlock Title(string text) => new() { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.Text1), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    /// <summary>A page's first line: the way back, its title, and a word at the right.</summary>
    private static Grid Head(TextBlock title, Action back, TextBlock? note = null)
    {
        var arrow = ToolButton("\uE72B", "Back", 12, 28);
        arrow.Click += (_, _) => back();
        var head = new Grid { ColumnSpacing = 6, Margin = new Thickness(0, 0, 12, 0) };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Grid.SetColumn(title, 1);
        head.Children.Add(arrow);
        head.Children.Add(title);
        if (note is not null)
        {
            Grid.SetColumn(note, 2);
            head.Children.Add(note);
        }
        return head;
    }

    private void PickRole(FrameworkElement at)
    {
        _agent.Rename();
        _roles.Set([.. AgentTeam.Roles(_host.Settings).Select(r => new SearchPicker.Choice(r.Name, r.Name, Note: r.Edits ? "Can edit" : "Read only", Sub: r.Line))], Team[_of].Role);
        _roles.OpenAt(at);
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
        var may = new Segments([("", "Read only"), ("", "Can edit")], new Thickness(0));
        may.Picked += i => edits = i == 1;
        var problem = new TextBlock { FontSize = 12, Foreground = Theme.B(p.CriticalText), Visibility = Visibility.Collapsed };
        void Say(string why) => (problem.Text, problem.Visibility) = (why, why.Length > 0 ? Visibility.Visible : Visibility.Collapsed);
        var cancel = CrewButton("", "Cancel", text: true);
        cancel.Click += (_, _) => Open(index);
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
            Team[index].Role = role.Name;
            Save();
            Open(index);
        };
        name.TextChanged += (_, _) => Say("");
        about.TextChanged += (_, _) => Say("");
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0), Children = { cancel, save } };
        Page(new StackPanel { Spacing = 8, Children = { Head(Title("New role"), () => Open(index)), new StackPanel { Spacing = 10, Margin = new Thickness(6, 0, 6, 4), Children = { Field("Name", name), Field("What it does", about), may.Root, problem, foot } } } });
        OnceLoaded(name, () => name.Focus(FocusState.Programmatic));
    }

    private async void PickModel(FrameworkElement at)
    {
        _agent.Rename();
        var (index, member) = (_of, Team[_of]);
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
        Fill(await BuilderAgents.ModelsAsync());
        if (_of != index || !_pages.Children.Contains(_agent.Root)) return;
        _models.OpenAt(at);
        // What's known shows at once; what changed meanwhile (a tool installed or gone) comes in place.
        _models.Loading(true);
        if (await BuilderAgents.RefreshAsync() is { } now && _of == index) Fill(now);
        _models.Loading(false);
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

    /// <summary>A line of the popup that is pressed: no box, a soft fill under the pointer.</summary>
    private static Button Line(UIElement content, double height)
    {
        var p = Theme.Current;
        var b = new Button
        {
            Content = content,
            Height = height,
            MinHeight = 0,
            Padding = new Thickness(10, 0, 12, 0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        var clear = Theme.B(p.Card2, 0);
        Paint(b, clear, Theme.Soft(p.Text3), Theme.Soft(p.Text3), Theme.B(p.Text1), Theme.B(p.Text1), clear, clear);
        return b;
    }

    private static TextBlock Words(double size, string colour, bool strong = false) => new()
    {
        FontSize = size, Foreground = Theme.B(colour), FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>An agent in the list: its initial, its name, and what it is. Made once, changed in place.</summary>
    private sealed class PersonRow
    {
        private readonly TextBlock _initial = Words(14, Theme.Current.Text1, true), _name = Words(14, Theme.Current.Text1, true), _what = Words(12.5, Theme.Current.Text2);

        public Button Root { get; }

        public PersonRow()
        {
            var p = Theme.Current;
            (_initial.HorizontalAlignment, _initial.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
            var face = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Theme.Soft(p.Text3), Child = _initial };
            var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { _name, _what } };
            var arrow = new FontIcon { Glyph = "\uE76C", FontSize = 11, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
            var line = new Grid { ColumnSpacing = 12 };
            var column = 0;
            foreach (var (e, w) in new (FrameworkElement, GridLength)[] { (face, GridLength.Auto), (words, new(1, GridUnitType.Star)), (arrow, GridLength.Auto) })
            {
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
                Grid.SetColumn(e, column++);
                line.Children.Add(e);
            }
            Root = Line(line, 54);
            void Lit(bool on)
            {
                face.Background = Theme.Soft(on ? p.Accent : p.Text3);
                _initial.Foreground = Theme.B(on ? p.AccentText : p.Text1);
            }
            Root.PointerEntered += (_, _) => Lit(true);
            Root.PointerExited += (_, _) => Lit(false);
            Root.PointerCanceled += (_, _) => Lit(false);
            Root.Unloaded += (_, _) => Lit(false); // its page opened under the pointer
        }

        public void Show(AgentMember m)
        {
            _initial.Text = new System.Globalization.StringInfo(m.Name).SubstringByTextElements(0, 1).ToUpper(System.Globalization.CultureInfo.CurrentCulture);
            _name.Text = m.Name;
            _what.Text = $"{m.Role} \u00B7 {ModelOf(m)}";
            Named(Root, $"{m.Name}, {_what.Text}");
        }
    }

    /// <summary>One agent opened: its name to type over, its role and its model to pick. One page for all of them.</summary>
    private sealed class AgentPage
    {
        private readonly AgentTeamPicker _of;
        private readonly TextBlock _title = Title(""), _may = Words(12.5, Theme.Current.Text3), _role = Words(13.5, Theme.Current.Text1, true), _does = Words(12, Theme.Current.Text2),
            _model = Words(13.5, Theme.Current.Text1, true), _from = Words(12, Theme.Current.Text2);
        private readonly TextBox _name = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold, MaxLength = AgentTeam.NameLength, Height = 32, MinHeight = 0, Padding = new Thickness(9, 5, 4, 4), IsSpellCheckEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button _pickRole, _pickModel;
        private AgentMember? _member;

        public StackPanel Root { get; }

        public AgentPage(AgentTeamPicker of)
        {
            _of = of;
            // Words until it's typed in: no box at rest, and its text in line with the values under it.
            var p = Theme.Current;
            foreach (var (state, back) in new[] { ("", Theme.B(p.Card2, 0)), ("PointerOver", Theme.Soft(p.Text3)), ("Focused", Theme.B(p.Page)) })
            {
                _name.Resources["TextControlBackground" + state] = back;
                if (state != "Focused") _name.Resources["TextControlBorderBrush" + state] = Theme.B(p.Card2, 0);
            }
            _name.CornerRadius = new CornerRadius(6);
            _name.Margin = new Thickness(-10, 0, 0, 0);
            Named(_name, "Name");
            _may.VerticalAlignment = VerticalAlignment.Center;
            _name.LostFocus += (_, _) => Rename();
            _name.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                Rename();
                e.Handled = true;
            };
            var name = Labelled("Name", _name, new FontIcon { Glyph = "\uE70F", FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center });
            name.Height = 52;
            name.Margin = new Thickness(10, 0, 12, 0);
            _pickRole = Line(Labelled("Role", Two(_role, _does), Chevron()), 54);
            _pickModel = Line(Labelled("Model", Two(_model, _from), Chevron()), 54);
            _pickRole.Click += (_, _) => of.PickRole(_pickRole);
            _pickModel.Click += (_, _) => of.PickModel(_pickModel);
            Root = new StackPanel { Spacing = 2, Children = { Head(_title, of.Back, _may), name, _pickRole, _pickModel } };
        }

        private static StackPanel Two(TextBlock first, TextBlock second) => new() { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { first, second } };

        private static FontIcon Chevron() => new() { Glyph = "\uE70D", FontSize = 10, Foreground = Theme.B(Theme.Current.Text3), VerticalAlignment = VerticalAlignment.Center };

        private static Grid Labelled(string label, FrameworkElement value, FontIcon end)
        {
            var g = new Grid { ColumnSpacing = 10 };
            foreach (var w in new[] { new GridLength(56), new GridLength(1, GridUnitType.Star), GridLength.Auto }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var words = Words(13, Theme.Current.Text2);
            words.Text = label;
            words.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(value, 1);
            g.Children.Add(words);
            g.Children.Add(value);
            Grid.SetColumn(end, 2);
            g.Children.Add(end);
            return g;
        }

        /// <summary>Takes the name typed; one it can't have goes back to what it was.</summary>
        public void Rename()
        {
            if (_member is not { } member || _of.Team.IndexOf(member) is var at && at < 0) return;
            var typed = _name.Text.Trim();
            if (typed == member.Name) return;
            if (!AgentTeam.CanName(_of.Team, at, typed)) { _name.Text = member.Name; return; }
            member.Name = typed;
            _of.Save();
        }

        public void Show(AgentMember m, AgentRole role)
        {
            if (_member != m || _name.FocusState == FocusState.Unfocused || _name.Text.Trim() == m.Name) _name.Text = m.Name;
            _member = m;
            _title.Text = m.Name;
            _may.Text = role.Edits ? "Can edit" : "Read only";
            _role.Text = role.Name;
            _does.Text = role.Line;
            _model.Text = ModelOf(m);
            _from.Text = m.SameAsChat ? RelayAgentCli.PlainName(_of._chat.Model ?? _of._chat.Provider ?? "") : m.Provider;
            Named(_pickRole, $"Role, {role.Name}");
            Named(_pickModel, $"Model, {_model.Text}");
        }
    }
}
