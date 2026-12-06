using Crew.App.Services;
using Crew.Core.Issues;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;
using B = Crew.Core.Issues.DescriptionBlocks;

namespace Crew.App.Views;

/// <summary>
/// Draws a description's blocks (<see cref="DescriptionBlocks"/>): plain text as Jira text (through the page's
/// text renderer, so images, files and mentions work), and each Crew block as its designed card. Every colour is
/// the theme's.
/// </summary>
public static class DescriptionView
{
    /// <param name="Text">Draws Jira text (a paragraph, a list, a code block, an item's note).</param>
    /// <param name="OpenIssue">Opens an issue named in a links block.</param>
    /// <param name="Status">An empty pill for a linked issue's status, filled when its status arrives.</param>
    /// <param name="Check">
    /// Ticks or clears the checklist item on a line of the text (<see cref="B.Check.Line"/>) and saves it; true once
    /// saved. Null: the boxes can't be clicked.
    /// </param>
    public sealed record Context(Func<string, UIElement> Text, Action<string> OpenIssue, Func<string, Border> Status,
        Func<int, bool, Task<bool>>? Check = null);

    public static StackPanel Build(IReadOnlyList<B.Block> blocks, Context ctx)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var panel = new StackPanel { Spacing = 12 };
        foreach (var b in blocks)
        {
            try { panel.Children.Add(One(b, ctx)); }
            catch (Exception ex) { Log.Write($"description block {b.Kind}: {ex.Message}"); }
        }
        if (started.ElapsedMilliseconds > 40) Log.Write($"timing: description drew {blocks.Count} blocks in {started.ElapsedMilliseconds} ms");
        return panel;
    }

    private static Palette P => Theme.Current;

    private static UIElement One(B.Block b, Context ctx) => b switch
    {
        B.Paragraph p => ctx.Text(p.Text),
        B.Bullets l => ctx.Text(string.Join("\n", l.Items.Select(i => "- " + i))),
        B.Numbers n => ctx.Text(string.Join("\n", n.Items.Select((i, k) => $"{k + 1}. {i}"))),
        B.Code c => ctx.Text(c.Text),
        B.Box x => ctx.Text(x.Text),
        B.Heading h => new TextBlock
        {
            Text = Crew.Core.Jira.Markup.PlainText(h.Text), // "**Expected Behavior**" reads as its words
            FontSize = h.Level <= 1 ? 18 : h.Level == 2 ? 16 : 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(P.Text1),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        },
        B.Checklist c => Checklist(c, ctx),
        B.Parts p => Parts(p, ctx),
        B.Steps s => Steps(s, ctx),
        B.Callout c => Callout(c, ctx),
        B.Scope s => Scope(s, ctx),
        B.Files f => Files(f),
        B.Endpoints e => Endpoints(e),
        B.Repro r => Repro(r, ctx),
        B.Compare c => Compare(c, ctx),
        B.Links l => Links(l, ctx),
        B.Unknown u => Unknown(u),
        _ => ctx.Text(""),
    };

    // ---- Shared pieces.

    /// <summary>A block's frame: a soft card with a small caps label on top.</summary>
    private static Border Frame(string label, string glyph, UIElement body, string? tint = null, string? extra = null)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        head.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12, Foreground = Theme.B(tint is null ? P.Text3 : Theme.TextOn(tint)), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(Caps(label, tint is null ? P.Text3 : Theme.TextOn(tint)));
        if (extra is not null) head.Children.Add(new TextBlock { Text = extra, FontSize = 11.5, Foreground = Theme.B(P.Text3), VerticalAlignment = VerticalAlignment.Center });
        return new Border
        {
            Background = tint is null ? Theme.B(P.Card2) : Theme.Soft(tint),
            BorderBrush = Theme.B(tint ?? P.Border, tint is null ? (byte)255 : (byte)0x55),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10, 14, 12),
            Child = new StackPanel { Spacing = 8, Children = { head, body } },
        };
    }

    /// <summary>Small upper-case label (block names, column heads).</summary>
    internal static TextBlock Caps(string text, string hex) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 60,
        Foreground = Theme.B(hex),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Strong(string text) => new()
    {
        Text = text.Replace("**", ""),
        FontWeight = FontWeights.SemiBold,
        Foreground = Theme.B(P.Text1),
        TextWrapping = TextWrapping.Wrap,
    };

    private static TextBlock Mono(string text, string? hex = null) => new()
    {
        Text = text,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 12.5,
        Foreground = Theme.B(hex ?? P.Text1),
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A row: a fixed lead (number, icon, badge) and a body that wraps.</summary>
    private static Grid Row(UIElement lead, UIElement body)
    {
        var g = new Grid { ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn((FrameworkElement)body, 1);
        g.Children.Add(lead);
        g.Children.Add(body);
        return g;
    }

    private static UIElement TitleNote(B.Item i, Context ctx)
    {
        var s = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        s.Children.Add(Strong(i.Title));
        if (i.Note is { Length: > 0 } note) s.Children.Add(Muted(ctx.Text(note)));
        return s;
    }

    private static UIElement Muted(UIElement e)
    {
        if (e is FrameworkElement fe) fe.Opacity = 0.82;
        return e;
    }

    private static Border Dot(string hex, double size = 8) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = Theme.B(hex),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static Border Badge(string text, string hex) => new()
    {
        Background = Theme.Soft(hex),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 1, 6, 2),
        VerticalAlignment = VerticalAlignment.Top,
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.TextOn(hex)), FontFamily = new FontFamily("Cascadia Mono, Consolas") },
    };

    // ---- Blocks.

    /// <summary>
    /// A checklist. With <see cref="Context.Check"/>, a click on a box ticks or clears it at once and saves it to
    /// Jira; if the save fails the box goes back.
    /// </summary>
    private static UIElement Checklist(B.Checklist c, Context ctx)
    {
        var list = new StackPanel { Spacing = 6 };
        var done = c.Items.Select(i => i.Done).ToArray();
        TextBlock? count = null;
        string Count() => $"{done.Count(d => d)} of {done.Length} done";
        for (var k = 0; k < c.Items.Count; k++)
        {
            var item = c.Items[k];
            var at = k;
            var icon = new FontIcon { FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
            var text = ctx.Text(item.Text);
            void Show(bool on, bool hover = false)
            {
                icon.Glyph = on ? "\uE73A" : "\uE739";
                icon.Foreground = Theme.B(on ? Theme.TextOn(P.Success) : hover ? P.Text1 : P.Text3);
                if (text is FrameworkElement fe) fe.Opacity = on ? 0.82 : 1;
            }
            Show(item.Done);
            if (ctx.Check is not { } check || item.Line < 0)
            {
                icon.VerticalAlignment = VerticalAlignment.Top;
                icon.Margin = new Thickness(0, 2, 0, 0);
                list.Children.Add(Row(icon, text));
                continue;
            }
            // A see-through background so the whole square takes the click, not only the glyph's strokes.
            var box = new Border
            {
                Child = icon,
                Background = Theme.B(P.Card2, 0),
                CornerRadius = new CornerRadius(4),
                Width = 22,
                Height = 22,
                Margin = new Thickness(-3, -1, -3, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, item.Text);
            WindowHelpers.Hover(box, () => Show(done[at], hover: true), () => Show(done[at]));
            box.Tapped += async (_, e) =>
            {
                e.Handled = true;
                var now = !done[at];
                done[at] = now;
                Show(now);
                if (count is not null) count.Text = Count();
                if (await check(item.Line, now)) return;
                done[at] = !now;
                Show(!now);
                if (count is not null) count.Text = Count();
            };
            list.Children.Add(Row(box, text));
        }
        var frame = Frame(c.Title ?? "Checklist", "\uE73E", list, extra: Count());
        count = ((StackPanel)((StackPanel)frame.Child).Children[0]).Children.OfType<TextBlock>().LastOrDefault();
        return frame;
    }

    private static UIElement Parts(B.Parts p, Context ctx)
    {
        var list = new StackPanel { Spacing = 8 };
        foreach (var item in p.Items)
        {
            var bar = new Border { Width = 3, CornerRadius = new CornerRadius(2), Background = Theme.B(P.Accent), VerticalAlignment = VerticalAlignment.Stretch };
            list.Children.Add(Row(bar, TitleNote(item, ctx)));
        }
        return Frame("Parts", "\uE8A9", list, extra: $"{p.Items.Count}");
    }

    private static UIElement Steps(B.Steps s, Context ctx)
    {
        var list = new StackPanel { Spacing = 10 };
        for (var k = 0; k < s.Items.Count; k++)
        {
            var num = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = Theme.Soft(P.Accent),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = (k + 1).ToString(), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(P.AccentText), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            list.Children.Add(Row(num, TitleNote(s.Items[k], ctx)));
        }
        return Frame("Steps", "\uE9D5", list, extra: $"{s.Items.Count}");
    }

    private static UIElement Callout(B.Callout c, Context ctx)
    {
        var (hex, glyph, label) = c.Tone switch
        {
            "warn" => (P.Warning, "\uE7BA", "Heads up"),
            "decision" => (P.Review, "\uE7C1", "Decision"),
            "risk" => (P.Critical, "\uE783", "Risk"),
            _ => (P.Info, "\uE946", "Note"),
        };
        var body = new StackPanel { Spacing = 4 };
        if (c.Title is { Length: > 0 } t) body.Children.Add(Strong(t));
        if (c.Text.Length > 0) body.Children.Add(ctx.Text(c.Text));
        return Frame(label, glyph, body, tint: hex);
    }

    private static UIElement Scope(B.Scope s, Context ctx)
    {
        StackPanel Column(string head, string hex, string glyph, IReadOnlyList<string> items)
        {
            var col = new StackPanel { Spacing = 6 };
            col.Children.Add(Caps(head, Theme.TextOn(hex)));
            if (items.Count == 0) col.Children.Add(new TextBlock { Text = "None listed", Foreground = Theme.B(P.Text3) });
            foreach (var i in items)
                col.Children.Add(Row(new FontIcon { Glyph = glyph, FontSize = 12, Foreground = Theme.B(Theme.TextOn(hex)), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) }, ctx.Text(i)));
            return col;
        }
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(TwoColumns(Column("In scope", P.Success, "\uE73E", s.In), Column("Out of scope", P.Text3, "\uE711", s.Out)));
        foreach (var e in s.Extra) body.Children.Add(ctx.Text(e));
        return Frame("Scope", "\uE8B3", body);
    }

    /// <summary>Two equal columns, one under the other when the block is narrow.</summary>
    private static Grid TwoColumns(FrameworkElement left, FrameworkElement right)
    {
        var g = new Grid { ColumnSpacing = 16, RowSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.Children.Add(left);
        g.Children.Add(right);
        var stacked = (bool?)null;
        void Fit(double width)
        {
            var narrow = width < 420;
            if (stacked == narrow) return;
            stacked = narrow;
            Grid.SetColumn(right, narrow ? 0 : 1);
            Grid.SetRow(right, narrow ? 1 : 0);
            g.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            g.ColumnSpacing = narrow ? 0 : 16;
        }
        Fit(1000);
        g.SizeChanged += (_, e) => Fit(e.NewSize.Width);
        return g;
    }

    private static UIElement Files(B.Files f)
    {
        var list = new StackPanel { Spacing = 6 };
        foreach (var file in f.Items)
        {
            var line = new StackPanel { Spacing = 2 };
            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (file.Repo is { Length: > 0 } repo)
                top.Children.Add(new TextBlock { Text = repo, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.ProjectText(Theme.Project(repo))), VerticalAlignment = VerticalAlignment.Center });
            top.Children.Add(Mono(file.Path));
            line.Children.Add(top);
            if (file.Note is { Length: > 0 } note) line.Children.Add(new TextBlock { Text = note, Foreground = Theme.B(P.Text2), TextWrapping = TextWrapping.Wrap });
            list.Children.Add(Row(new FontIcon { Glyph = "\uE8A5", FontSize = 13, Foreground = Theme.B(P.Text3), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) }, line));
        }
        return Frame("Files", "\uE8B7", list, extra: $"{f.Items.Count}");
    }

    private static UIElement Endpoints(B.Endpoints e)
    {
        var list = new StackPanel { Spacing = 6 };
        foreach (var ep in e.Items)
        {
            var hex = ep.Method?.ToUpperInvariant() switch
            {
                "GET" => P.Success,
                "POST" => P.Info,
                "PUT" or "PATCH" => P.Warning,
                "DELETE" => P.Critical,
                _ => P.Text3,
            };
            var line = new StackPanel { Spacing = 2 };
            line.Children.Add(Mono(ep.Path));
            if (ep.Note is { Length: > 0 } note) line.Children.Add(new TextBlock { Text = note, Foreground = Theme.B(P.Text2), TextWrapping = TextWrapping.Wrap });
            var badge = Badge((ep.Method ?? "API").ToUpperInvariant(), hex);
            badge.MinWidth = 52;
            ((TextBlock)badge.Child).HorizontalAlignment = HorizontalAlignment.Center;
            list.Children.Add(Row(badge, line));
        }
        return Frame("API", "\uE968", list, extra: $"{e.Items.Count}");
    }

    private static UIElement Repro(B.Repro r, Context ctx)
    {
        var body = new StackPanel { Spacing = 10 };
        if (r.Env is { Length: > 0 } env)
            body.Children.Add(Row(Caps("Env", P.Text3), new TextBlock { Text = env, Foreground = Theme.B(P.Text2), TextWrapping = TextWrapping.Wrap }));
        if (r.Steps.Count > 0)
            body.Children.Add(Steps(new B.Steps(r.Steps.Select(s => new B.Item(s, null)).ToList()), ctx) is Border b ? Unframed(b) : new StackPanel());
        if (r.Expected is not null || r.Actual is not null)
        {
            Border Outcome(string head, string hex, string? text) => new()
            {
                Background = Theme.Soft(hex),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 10),
                Child = new StackPanel { Spacing = 4, Children = { Caps(head, Theme.TextOn(hex)), text is null ? new TextBlock { Text = "Not given", Foreground = Theme.B(P.Text3) } : ctx.Text(text) } },
            };
            body.Children.Add(TwoColumns(Outcome("Expected", P.Success, r.Expected), Outcome("Actual", P.Critical, r.Actual)));
        }
        foreach (var e in r.Extra) body.Children.Add(ctx.Text(e));
        return Frame("Reproduce", "\uEBE8", body);
    }

    /// <summary>A block's list without its frame (the steps inside a repro block).</summary>
    private static UIElement Unframed(Border framed)
    {
        var inner = (StackPanel)framed.Child;
        var list = inner.Children[1];
        inner.Children.Remove(list);
        return list;
    }

    private static UIElement Compare(B.Compare c, Context ctx)
    {
        StackPanel Side(string head, string hex, IReadOnlyList<string> items)
        {
            var col = new StackPanel { Spacing = 6 };
            col.Children.Add(Caps(head, hex));
            foreach (var i in items) col.Children.Add(ctx.Text("- " + i));
            return col;
        }
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(TwoColumns(Side(c.LeftLabel, P.Text3, c.Left), Side(c.RightLabel, P.AccentText, c.Right)));
        foreach (var e in c.Extra) body.Children.Add(ctx.Text(e));
        return Frame("Compare", "\uE8EF", body);
    }

    private static UIElement Links(B.Links l, Context ctx)
    {
        var list = new StackPanel { Spacing = 4 };
        foreach (var link in l.Items)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 6, 8, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var key = Mono(link.Key ?? "—", link.Key is null ? P.Text3 : P.AccentText);
            key.FontWeight = FontWeights.SemiBold;
            var relation = new TextBlock { Text = link.Relation ?? "", Foreground = Theme.B(P.Text2), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(relation, 1);
            row.Children.Add(key);
            row.Children.Add(relation);
            if (link.Key is { } k)
            {
                var status = ctx.Status(k);
                Grid.SetColumn(status, 2);
                row.Children.Add(status);
                var card = new Border { CornerRadius = new CornerRadius(6), Child = row };
                list.Children.Add(Pressable(card, () => ctx.OpenIssue(k)));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, $"Open {k}");
            }
            else list.Children.Add(row);
        }
        return Frame("Linked issues", "\uE71B", list, extra: $"{l.Items.Count}");
    }

    private static UIElement Unknown(B.Unknown u) =>
        Frame("crew " + u.Type, "\uE9CE", new TextBlock { Text = u.Text, Foreground = Theme.B(P.Text2), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
}
