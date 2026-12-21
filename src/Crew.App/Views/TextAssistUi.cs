using System.Runtime.CompilerServices;
using System.Text.Json;
using Crew.App.Services;
using Crew.Core.Text;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The AI group on selected text (<see cref="TextAssist"/>), one look everywhere: rows at the top of the right-click
/// menu (Correct, Improve, Summarize for words; Optimize, Validate, Explain for code), then a card under the selection
/// that says what it's doing and shows the answer. In Crew's text boxes (their own menu), in web pages' editable text
/// (the browser's menu: <see cref="AttachWeb"/>), and in the code editors (Monaco's menu, run through
/// <see cref="RunAsync"/> by MonacoDiffView).
/// </summary>
public static class TextAssistUi
{
    /// <summary>Marks the menu rows this adds, to take them out again before the menu's next opening.</summary>
    private static readonly object Ours = new();

    private static readonly ConditionalWeakTable<FlyoutBase, object> Hooked = new();
    private static bool _started;

    /// <summary>Every text box's right-click menu gets the group: the box's menu is hooked the first time it takes the focus.</summary>
    public static void Start()
    {
        if (_started) return;
        _started = true;
        FocusManager.GotFocus += (_, e) => { if (e.NewFocusedElement is TextBox box) Hook(box); };
    }

    private static void Hook(TextBox box)
    {
        if (box.ContextFlyout is not TextCommandBarFlyout menu || Hooked.TryGetValue(menu, out _)) return;
        Hooked.Add(menu, Ours);
        menu.Opening += Opening; // after the menu's own (it sets its buttons again on every opening)
    }

    private static void Opening(object? sender, object e)
    {
        if (sender is not TextCommandBarFlyout menu) return;
        foreach (var old in menu.SecondaryCommands.Where(c => c is FrameworkElement { Tag: var t } && ReferenceEquals(t, Ours)).ToList())
            menu.SecondaryCommands.Remove(old);
        if (menu.Target is not TextBox box || box.SelectionLength == 0 || box.SelectedText.Trim().Length == 0) return;
        var (start, selected) = (box.SelectionStart, box.SelectedText);
        var actions = Actions(selected, box.IsReadOnly);
        var i = 0;
        foreach (var a in actions)
        {
            var row = new AppBarButton { Label = a.Label, Icon = new FontIcon { Glyph = a.Glyph }, Tag = Ours };
            row.Click += (_, _) =>
            {
                menu.Hide();
                _ = RunAsync(box, TextFixes.Under(box, box.Text, start + selected.Length), a, selected, null, text => Put(box, start, selected, text));
            };
            menu.SecondaryCommands.Insert(i++, row);
        }
        if (i > 0) menu.SecondaryCommands.Insert(i, new AppBarSeparator { Tag = Ours });
    }

    /// <summary>The group for a selection: code's or words', without the ones that change it when it can't be changed.</summary>
    public static IReadOnlyList<TextAction> Actions(string selected, bool readOnly, bool? code = null) =>
        TextAssist.For(code ?? TextAssist.LooksLikeCode(selected)).Where(a => !readOnly || !a.Replaces).ToList();

    /// <summary>The new text in place of the selection, through the box so Ctrl+Z takes it back; false when it changed meanwhile.</summary>
    private static bool Put(TextBox box, int start, string selected, string text)
    {
        var now = box.Text;
        var at = start + selected.Length <= now.Length && string.CompareOrdinal(now, start, selected, 0, selected.Length) == 0 ? start
            : now.IndexOf(selected, StringComparison.Ordinal) is var first && first >= 0 && now.IndexOf(selected, first + 1, StringComparison.Ordinal) < 0 ? first
            : -1;
        if (at < 0) return false;
        var put = text.Replace("\n", "\r"); // a text box's line ends
        box.Focus(FocusState.Programmatic);
        box.Select(at, selected.Length);
        box.SelectedText = put;
        box.Select(at, put.Length); // what changed, selected
        return true;
    }

    /// <summary>
    /// Does <paramref name="a"/> with the selected text: a card at <paramref name="at"/> (in <paramref name="anchor"/>'s
    /// coordinates) while the model works, then <paramref name="put"/> for a new text (false: the text changed meanwhile)
    /// or the answer in the card. Closing the card stops it.
    /// </summary>
    public static async Task RunAsync(FrameworkElement anchor, Point at, TextAction a, string selected, string? language, Func<string, bool>? put)
    {
        var host = AppHost.Instance;
        using var stop = new CancellationTokenSource();
        var card = new AssistCard(a);
        card.Closed += () => stop.Cancel();
        card.ShowAt(anchor, at);
        (string? Text, string? Error) r;
        try { r = await Task.Run(() => TextAssist.RunAsync(host.Relay, a, selected, language, host.Settings, stop.Token, host.Health)); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { r = (null, ex.Message); }
        if (stop.IsCancellationRequested) return; // closed: nothing more
        if (r.Error is { } error || r.Text is not { } text)
        {
            card.Hide();
            Toast(anchor, r.Error ?? $"{a.Label} didn't answer.", error: true);
            return;
        }
        if (!a.Replaces || put is null)
        {
            card.Answer(text);
            return;
        }
        card.Hide();
        if (TextAssist.Lines(text).Trim() == TextAssist.Lines(selected).Trim()) Toast(anchor, a == TextAssist.Correct ? "Nothing to correct" : "Nothing to change");
        else if (!put(text)) Toast(anchor, "The text changed meanwhile: select it again.", error: true);
    }

    // ------------------------------------------------------------------ web pages

    /// <summary>
    /// A web page's editable text (and code it shows) gets the group at the top of the browser's right-click menu. With
    /// <paramref name="onlyText"/> (a page with its own menus, as the diff view), no other right-click shows a menu.
    /// </summary>
    public static void AttachWeb(WebView2 web, CoreWebView2 core, bool onlyText = false)
    {
        core.ContextMenuRequested += (sender, e) =>
        {
            var target = e.ContextMenuTarget;
            var selected = target.HasSelection ? target.SelectionText : "";
            IReadOnlyList<TextAction> actions = selected.Trim().Length == 0 ? [] : Actions(selected, !target.IsEditable);
            if (onlyText && !target.IsEditable && actions.Count == 0) { e.Handled = true; return; }
            if (actions.Count == 0) return;
            var at = new Point(e.Location.X, e.Location.Y + 6);
            var items = e.MenuItems;
            var i = 0;
            foreach (var a in actions)
            {
                var item = core.Environment.CreateContextMenuItem(a.Label, null, CoreWebView2ContextMenuItemKind.Command);
                item.CustomItemSelected += (_, _) => web.DispatcherQueue.TryEnqueue(() => _ = RunWebAsync(web, core, at, a));
                items.Insert(i++, item);
            }
            if (items.Count > i) items.Insert(i, core.Environment.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
        };
    }

    // The selection kept in the page (a box's range, or the page's), its text answered.
    private const string KeepSelection = """
        (() => {
          const el = document.activeElement;
          if (el && (el.tagName === 'TEXTAREA' || (el.tagName === 'INPUT' && /^(text|search|url|email|)$/i.test(el.type)))) {
            const text = el.value.slice(el.selectionStart, el.selectionEnd);
            window.__crewSel = { el, start: el.selectionStart, end: el.selectionEnd, text };
            return text;
          }
          const s = getSelection();
          if (!s || !s.rangeCount) return '';
          window.__crewSel = { range: s.getRangeAt(0).cloneRange(), text: s.toString() };
          return s.toString();
        })()
        """;

    // The new text in place of the kept selection, as typing would (so the page sees it and Ctrl+Z takes it back).
    private const string PutSelection = """
        ((t) => {
          const c = window.__crewSel; window.__crewSel = null;
          if (!c) return false;
          if (c.el) {
            if (!c.el.isConnected || c.el.value.slice(c.start, c.end) !== c.text) return false;
            c.el.focus();
            c.el.setSelectionRange(c.start, c.end);
            if (!document.execCommand('insertText', false, t)) c.el.setRangeText(t, c.start, c.end, 'end');
            c.el.setSelectionRange(c.start, c.start + t.length);
            return true;
          }
          if (c.range.toString() !== c.text) return false;
          const s = getSelection();
          s.removeAllRanges();
          s.addRange(c.range);
          return document.execCommand('insertText', false, t);
        })
        """;

    private static async Task RunWebAsync(WebView2 web, CoreWebView2 core, Point at, TextAction a)
    {
        string selected;
        try { selected = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(KeepSelection)) ?? ""; }
        catch (Exception ex) { Log.Write("text assist: " + ex.Message); return; }
        if (selected.Trim().Length == 0) return;
        await RunAsync(web, at, a, selected, null, text =>
        {
            _ = PutWebAsync(web, core, text);
            return true; // the page says when it couldn't
        });
    }

    private static async Task PutWebAsync(WebView2 web, CoreWebView2 core, string text)
    {
        try
        {
            var done = await core.ExecuteScriptAsync($"{PutSelection}({JsonSerializer.Serialize(text)})");
            if (done != "true") Toast(web, "The text changed meanwhile: select it again.", error: true);
        }
        catch (Exception ex) { Log.Write("text assist: " + ex.Message); }
    }

    // ------------------------------------------------------------------ the card

    /// <summary>What the group is doing (Correcting…, under a skeleton), then its answer, with Copy.</summary>
    private sealed class AssistCard
    {
        private readonly Flyout _flyout;
        private readonly TextAction _action;
        private readonly TextBlock _title;
        private readonly StackPanel _body = new() { Spacing = 12 };
        private bool _hiding;

        public event Action? Closed;

        public AssistCard(TextAction a)
        {
            _action = a;
            var p = Theme.Current;
            _title = new TextBlock { Text = a.Working + "…", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center };
            var head = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new FontIcon { Glyph = a.Glyph, FontSize = 14, Foreground = Theme.B(p.Accent) }, _title },
            };
            _body.Children.Add(head);
            _body.Children.Add(SkeletonLines(2));
            _flyout = new Flyout
            {
                Content = new ScrollViewer { Content = _body, MaxHeight = 360, Width = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
                ShowMode = FlyoutShowMode.Transient, // typing carries on in the box
                Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
                FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
                {
                    BasedOn = WindowHelpers.FlyoutBase(),
                    Setters =
                    {
                        new Setter(Control.PaddingProperty, new Thickness(16, 14, 16, 14)),
                        new Setter(FrameworkElement.MaxWidthProperty, 440.0),
                        new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
                    },
                },
            };
            _flyout.Closed += (_, _) => { if (!_hiding) Closed?.Invoke(); };
        }

        public void ShowAt(FrameworkElement anchor, Point at)
        {
            try { _flyout.ShowAt(anchor, new FlyoutShowOptions { Position = at, ShowMode = FlyoutShowMode.Transient, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft }); }
            catch (Exception ex) { Log.Write("text assist: card: " + ex.Message); }
        }

        public void Hide()
        {
            _hiding = true;
            _flyout.Hide();
        }

        public void Answer(string text)
        {
            var p = Theme.Current;
            _title.Text = _action.Label;
            _body.Children.RemoveAt(1); // the skeleton
            var words = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 13.5, LineHeight = 21, Foreground = Theme.B(p.Text1) };
            Inlines(words, text);
            _body.Children.Add(words);
            var copy = CrewButton("\uE8C8", "Copy", text: true);
            copy.HorizontalAlignment = HorizontalAlignment.Right;
            copy.Click += (_, _) =>
            {
                var data = new DataPackage();
                data.SetText(text);
                Clipboard.SetContent(data);
                Toast(copy, "Copied");
            };
            _body.Children.Add(copy);
        }

        /// <summary>The answer's text, `code` in the code font.</summary>
        private static void Inlines(TextBlock block, string text)
        {
            var p = Theme.Current;
            block.Inlines.Clear();
            var parts = text.Split('`');
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0) continue;
                var run = new Run { Text = parts[i] };
                if (i % 2 == 1 && i < parts.Length - 1) // between two backticks
                {
                    run.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                    run.FontSize = 12.5;
                    run.Foreground = Theme.B(p.AccentText);
                }
                block.Inlines.Add(run);
            }
        }
    }
}
