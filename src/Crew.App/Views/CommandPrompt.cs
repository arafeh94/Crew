using Crew.App.Services;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The one prompt for a command's "{…}" inputs, before it runs: Run a command and the merge button's commands. A
/// branch input is picked from Settings' base branches, anything else is typed; Enter runs.
/// </summary>
public static class CommandPrompt
{
    /// <param name="run">Runs with the values by token; returns an error to show, or null (the flyout then closes).</param>
    /// <param name="back">Shows a Back button that calls it, when given.</param>
    public static void Show(Flyout flyout, string title, string subtitle, IReadOnlyList<CommandInputs.Input> inputs, CrewSettings s,
        Func<IReadOnlyDictionary<string, string>, string?> run, Action? back = null)
    {
        var fields = new StackPanel { Spacing = 12 };
        var values = new List<(CommandInputs.Input Input, Func<string> Value)>();
        foreach (var input in inputs)
        {
            if (input.Kind == CommandInputs.Kind.Branch)
            {
                var pick = new GridPicker { Placeholder = "Pick a branch", Icon = BranchIcon };
                pick.Set(s.BaseBranches.Select(b => (b, b, "")).ToList(), "");
                fields.Children.Add(new StackPanel { Spacing = 6, Children = { Text(input.Label, "BodyTextBlockStyle", Theme.B(Theme.Current.Text2)), pick.Root } });
                values.Add((input, () => pick.Selected));
            }
            else
            {
                var box = new TextBox { Header = input.Label, PlaceholderText = input.Label };
                fields.Children.Add(box);
                values.Add((input, () => box.Text.Trim()));
            }
        }
        var error = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Critical));
        error.TextWrapping = TextWrapping.Wrap;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (back is not null)
        {
            var b = CrewButton("", "Back", text: true);
            b.Click += (_, _) => back();
            buttons.Children.Add(b);
        }
        var go = CrewButton("", "Run", primary: true);
        buttons.Children.Add(go);
        void Go()
        {
            var missing = values.FirstOrDefault(v => v.Value().Length == 0);
            if (missing.Input is not null) { error.Text = $"Fill in {missing.Input.Label}."; return; }
            var result = run(values.ToDictionary(v => v.Input.Token, v => v.Value()));
            if (result is null) flyout.Hide();
            else error.Text = result;
        }
        go.Click += (_, _) => Go();
        foreach (var box in fields.Children.OfType<TextBox>())
            box.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Go(); } };
        flyout.Content = new StackPanel
        {
            Spacing = 12,
            Width = 560,
            Children =
            {
                Text(title, "SubtitleTextBlockStyle"),
                Text(subtitle, "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2)),
                fields,
                IssuePage.PickerFooter(error, buttons),
            },
        };
        fields.Children.OfType<TextBox>().FirstOrDefault()?.Focus(FocusState.Programmatic);
    }
}
