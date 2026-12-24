using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Projects;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A run's environment, edited: its .env files and its variables. One editor for a run configuration and Project
/// settings, with one set of rules. The files are chips in order with Browse (<see cref="PathChips"/>): one in the repo
/// kept from its top with "/", one outside it in full (a secrets file kept out of the repo works); the same file twice,
/// in any case, is one. The variables are a row each (name, value, remove), built once and kept; with a secret store
/// (Project settings) a lock keeps a value in Credential Manager instead of the settings file, else the row says its
/// values are plain text. Names are one in any case, as Windows takes them: Save refuses two rows with one name
/// (<see cref="Problem"/>).
/// </summary>
internal sealed class EnvEditor
{
    private readonly List<VariableEdit> _rows;
    private readonly Action _changed;
    private readonly Func<string, string?>? _secret;
    private readonly ISet<string>? _gone;
    private readonly Dictionary<VariableEdit, (FrameworkElement Root, Action Show)> _ui = [];
    private readonly StackPanel _panel = new() { Spacing = 6, Padding = new Thickness(18, 0, 18, 12) };
    private readonly PathChips _files;
    private bool _filling;

    /// <summary>The .env files' row (its help and the line under it are the page's).</summary>
    public SettingRow Files { get; }
    /// <summary>The Variables row (Add), its rows under it: one block for a <see cref="SettingsKit.Group"/>.</summary>
    public FrameworkElement Variables { get; }

    /// <param name="variables">The rows, the caller's list: Add and Remove change it, a row's edits change its <see cref="VariableEdit"/>.</param>
    /// <param name="changed">After any edit (files, a variable's name, value or lock, a row added or removed).</param>
    /// <param name="secret">A secret's value kept now, by name: with it, the lock (unlocking shows the kept value).</param>
    /// <param name="gone">With <paramref name="secret"/>: a removed row's kept name goes here, for Save to take out of the store.</param>
    public EnvEditor(string repo, FrameworkElement toastAt, Func<List<string>> files, Action<List<string>> setFiles, List<VariableEdit> variables, Action changed,
        string? filesHelp = null, string? variablesHelp = null, Func<string, string?>? secret = null, ISet<string>? gone = null)
    {
        _rows = variables;
        _changed = changed;
        _secret = secret;
        _gone = gone;
        _files = new PathChips(repo, "Add file", folder: false, outside: true, files, v =>
        {
            setFiles(v);
            changed();
        }, toastAt, joiner: "→"); // in order: a click on one moves or removes it, as Base branches
        Files = new SettingRow(".env files", filesHelp ?? "Read in order, later ones win", _files.Controls);

        var add = CrewButton("\uE710", "Add");
        add.Click += (_, _) =>
        {
            var r = new VariableEdit { Var = new ProjectVariable() };
            _rows.Add(r);
            var name = AddRow(r);
            changed();
            name.Focus(FocusState.Programmatic);
        };
        var row = new SettingRow("Variables", variablesHelp ?? "After the .env files", add);
        if (secret is null) Hint(row.Root, "Saved as plain text: keep secrets in an .env file");
        foreach (var r in _rows) AddRow(r);
        Variables = new StackPanel { Children = { row.Root, _panel } };
    }

    /// <summary>What Save can't take (two variables with one name, in any case); null when none.</summary>
    public static string? Problem(IEnumerable<VariableEdit> rows) =>
        ProjectSecrets.Twice(rows.Select(r => r.Var.Name)) is { } twice ? $"Two variables are named {twice}" : null;

    /// <summary>The files show their value again (after a load, a save, a change from elsewhere).</summary>
    public void Fill() => _files.Fill();

    /// <summary>Saved: rows with no name go; each row shows what's kept (a secret saved shows as Saved).</summary>
    public void Saved()
    {
        foreach (var r in _rows.Where(r => r.Var.Name.Trim().Length == 0).ToList())
        {
            _rows.Remove(r);
            if (_ui.Remove(r, out var ui)) _panel.Children.Remove(ui.Root);
        }
        foreach (var r in _rows) if (_ui.TryGetValue(r, out var ui)) ui.Show();
    }

    /// <summary>A variable's row: name, value (hidden, Peek shows it), the lock (with a secret store), remove. Built once, kept.</summary>
    private TextBox AddRow(VariableEdit r)
    {
        var p = Theme.Current;
        var name = new TextBox { Text = r.Var.Name, PlaceholderText = "NAME", FontFamily = SettingsKit.Mono, Width = 200 };
        Named(name, "Variable name");
        var value = new PasswordBox { PasswordRevealMode = PasswordRevealMode.Peek, MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Stretch };
        Named(value, "Value");
        var lockIcon = new FontIcon { FontSize = 13 };
        var lockButton = _secret is null ? null : ToolButton(lockIcon, "Secret");
        var remove = ToolButton("\uE74D", "Remove");
        var grid = new Grid { ColumnSpacing = 8 };

        void Show()
        {
            var was = _filling;
            _filling = true;
            try
            {
                if (name.Text != r.Var.Name) name.Text = r.Var.Name; // trimmed by a save
                var shown = r.Var.Secret ? r.Typed ?? "" : r.Var.Value;
                if (value.Password != shown) value.Password = shown;
                value.PlaceholderText = r.Var.Secret && r.Kept is not null && r.Typed is null ? "Saved" : "Value";
            }
            finally { _filling = was; }
            if (lockButton is null) return;
            lockIcon.Glyph = r.Var.Secret ? "\uE72E" : "\uE785";
            lockIcon.Foreground = Theme.B(r.Var.Secret ? p.AccentText : p.Text2);
            Named(lockButton, r.Var.Secret ? "Secret: in Credential Manager" : "Keep in Credential Manager");
        }

        name.TextChanged += (_, _) =>
        {
            if (name.Text == r.Var.Name) return;
            r.Var.Name = name.Text;
            _changed();
        };
        value.PasswordChanged += (_, _) =>
        {
            if (_filling) return;
            if (r.Var.Secret) r.Typed = value.Password.Length > 0 ? value.Password : null; // cleared: the saved one stays
            else r.Var.Value = value.Password;
            Show();
            _changed();
        };
        if (lockButton is not null)
        {
            lockButton.Click += (_, _) =>
            {
                if (!r.Var.Secret)
                {
                    // Into the locker at Save; the settings file keeps no value.
                    r.Typed = r.Var.Value.Length > 0 ? r.Var.Value : null;
                    r.Var.Value = "";
                    r.Var.Secret = true;
                }
                else
                {
                    r.Var.Value = r.Typed ?? (r.Kept is { } kept ? _secret!(kept) ?? "" : "");
                    r.Typed = null;
                    r.Var.Secret = false;
                }
                Show();
                _changed();
            };
        }
        remove.Click += (_, _) =>
        {
            if (r.Kept is { } kept) _gone?.Add(kept); // its secret goes at Save
            _rows.Remove(r);
            _ui.Remove(r);
            _panel.Children.Remove(grid);
            _changed();
        };

        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(name);
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        if (lockButton is not null)
        {
            Grid.SetColumn(lockButton, 2);
            grid.Children.Add(lockButton);
        }
        Grid.SetColumn(remove, 3);
        grid.Children.Add(remove);
        _ui[r] = (grid, Show);
        Show();
        _panel.Children.Add(grid);
        return name;
    }

    private static void Named(FrameworkElement e, string name) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(e, name);
}

/// <summary>
/// Paths as chips (the shared <see cref="ChipList"/>) with Browse for a file or a folder: .env files, source folders and
/// hidden folders, in Project settings and a run configuration alike. One picked in the repo is kept from its top with
/// "/"; one outside it in full when <c>outside</c> allows it, else refused (Hidden: only the repo's own make sense).
/// The same path twice, in any case, is one. Paths are separated by ';' (or new lines), as in PATH: a comma is part of
/// a path (C:\Secrets, Inc\.env).
/// </summary>
internal sealed class PathChips
{
    private readonly TextBox _backing = new();
    private readonly Func<List<string>> _read;

    /// <summary>The chips and Browse, for a <see cref="SettingRow"/>.</summary>
    public UIElement[] Controls { get; }

    /// <param name="write">The list after an edit (a chip added, moved or removed, one browsed).</param>
    /// <param name="joiner">Between the chips when their order counts (<see cref="ChipList"/>): each then has a menu to move or remove it.</param>
    public PathChips(string repo, string placeholder, bool folder, bool outside, Func<List<string>> read, Action<List<string>> write, FrameworkElement toastAt, double width = 300, string? joiner = null)
    {
        _read = read;
        var chips = new ChipList(_backing, placeholder, joiner: joiner, width: width, separator: ';', refuse: p => RepoFileOps.PathProblem(p));
        // Not TextChanged: this box is never on screen, and a box off screen doesn't raise it (chips changed, nothing was saved).
        _backing.RegisterPropertyChangedCallback(TextBox.TextProperty, (_, _) =>
        {
            var list = Parse(_backing.Text);
            if (list.SequenceEqual(read())) return; // a fill's text: no edit
            write(list);
        });
        var browse = InterpreterPicker.BrowseButton("Browse", async () =>
        {
            var path = folder ? await InterpreterPicker.PickFolderAsync() : await InterpreterPicker.PickFileAsync(["*"]);
            if (path is null) return;
            var rel = RepoFileOps.Rel(repo, path);
            if (rel == "" || (rel is null && !outside))
            {
                Toast(toastAt, rel == "" ? "That's the repository itself" : "Pick one inside the repository", error: true);
                return;
            }
            _backing.Text = Text(Parse(Text(read().Append(rel ?? path))));
        });
        Controls = [chips.Root, browse];
    }

    /// <summary>Shows the list as it is now.</summary>
    public void Fill()
    {
        var text = Text(_read());
        if (_backing.Text != text) _backing.Text = text;
    }

    /// <summary>The chips' text as a list: in order, the same path twice (in any case) once.</summary>
    private static List<string> Parse(string text) =>
        text.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>A list as the chips' text (the way <see cref="ChipList"/> writes it with ';').</summary>
    private static string Text(IEnumerable<string> paths) => string.Join("; ", paths);
}
