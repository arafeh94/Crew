using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Projects;
using Crew.Core.Settings;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Commands Ask Claude offers to run (npm install, npm run dev, the tests): a card each in the thread with Run, which
/// starts it in a terminal in Crew's bottom panel, in the developer's own folder with the project's environment, as Run
/// tests does. Never run without that click: the command is the model's words.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>A command's turn: Text is the command, Plan [title], and in a linked project the repository's folder.</summary>
    private const string RunRole = "run";

    private static ChatTurn RunTurn(GitCommand c, LinkedProject? link) =>
        new(RunRole, c.Command, DateTimeOffset.Now, Plan: link is null ? [c.Title] : [c.Title, link.Repos.FirstOrDefault(r => string.Equals(Name(r), c.Repo, StringComparison.OrdinalIgnoreCase)) ?? link.Repos[0]]);

    private FrameworkElement RunCard(string repo, ChatTurn turn)
    {
        var p = P;
        var title = turn.Plan is [{ Length: > 0 } t, ..] ? t : turn.Text;
        var linked = turn.Plan is [_, { Length: > 0 }, ..];
        if (linked) repo = turn.Plan![1];
        var run = CrewButton("\uE768", "Run", primary: true);
        run.Click += (_, _) => RunCommand(repo, title, turn.Text);
        var words = new StackPanel
        {
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = linked ? $"{title} · {Name(repo)}" : title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 },
                new TextBlock
                {
                    Text = turn.Text,
                    FontSize = 12.5,
                    FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
                    Foreground = Theme.B(p.Text2),
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                },
            },
        };
        var icon = new FontIcon { Glyph = "\uE756", FontSize = 15, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(words, 1);
        Grid.SetColumn(run, 2);
        run.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(icon);
        row.Children.Add(words);
        row.Children.Add(run);
        return new Border
        {
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            Child = row,
        };
    }

    /// <summary>Starts a command Claude offered in a new terminal in the bottom panel; a failed run offers Fix, as Run tests.</summary>
    private void RunCommand(string repo, string title, string command)
    {
        if (repo.Length == 0 || !Directory.Exists(repo))
        {
            Toast(_root, "That repository isn't here anymore", error: true);
            return;
        }
        var run = new ProjectCommand { Program = "terminal", Project = ProjectRuns.WorkFolder(repo, ProjectOf(repo)), Title = title, Command = command };
        var terminal = Terminals.NewId();
        MainWindow.OpenDocked(terminal);
        if (CommandRunner.Run(run, _host.Settings, terminal, ProjectEnv(repo)) is { } error) Toast(_root, error, error: true);
        else
        {
            Log.Write($"git ask: ran \"{title}\" in {Name(repo)}");
            OfferFix(terminal, repo, title, command);
        }
    }
}
