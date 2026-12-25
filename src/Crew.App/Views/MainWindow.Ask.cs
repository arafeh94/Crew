using Crew.App.Services;
using Crew.Core.Ask;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Crew.App.Views;

/// <summary>
/// Ask Crew's box over this window (<see cref="AskBox"/>), and the tab it is asked from. Ctrl+Shift+Space opens it, only
/// while Crew's window has the keyboard; the code views and the terminals pass the keys on (<see cref="AskKey"/>).
/// </summary>
public sealed partial class MainWindow
{
    private readonly AskBox _ask = new();

    private UIElement AskLayer()
    {
        var open = new KeyboardAccelerator { Key = VirtualKey.Space, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift };
        open.Invoked += (_, e) => { e.Handled = true; OpenAsk(); };
        _tabs.KeyboardAccelerators.Add(open);
        AskKey.Pressed += OpenAsk;
        return _ask.Root;
    }

    private void OpenAsk()
    {
        if (_ask.IsOpen) { _ask.Close(); return; }
        if (_launcher is { IsOpen: true } launcher) launcher.Close();
        _ask.Open(PlaceNow());
    }

    /// <summary>What "this" means now: the issue, pull request, chat, repository or page on screen.</summary>
    private AskPlace PlaceNow()
    {
        var selected = SelectedText();
        var tab = _tabs.SelectedItem as TabViewItem ?? _home;
        if (ReferenceEquals(tab, _home)) return _panel is { } open ? AskHost.IssuePlace(open.Key, selected) : AskPlace.Everything with { Selected = selected };
        if (ReferenceEquals(tab, _settingsTab) || _terminals.ContainsKey(tab)) return AskPlace.Everything with { Selected = selected };
        if (tab.Tag is string key && _issuePages.ContainsKey(key)) return AskHost.IssuePlace(key, selected);
        var pr = _diffPages.TryGetValue(tab, out var diff) ? diff.Pr : ReferenceEquals(tab, _prTab) ? _prPage?.OpenPr : null;
        if (pr is not null)
        {
            var id = $"{pr.Repo[(pr.Repo.LastIndexOf('/') + 1)..]}#{pr.Pr.Number}";
            return new AskPlace(AskPlaceKind.PullRequest, id, id, $"{pr.Pr.Title} · {pr.State} · by {pr.Pr.Author} · {pr.Pr.Head} into {pr.Pr.Base}", selected);
        }
        if (ReferenceEquals(tab, _chatsTab) && _chatsPage?.Thread.Chat is { } chat) return new AskPlace(AskPlaceKind.Chat, chat.Title, chat.Id, "", selected);
        if (ReferenceEquals(tab, _gitTab) && _gitPage?.Where is { Repo.Length: > 0 } at) return new AskPlace(AskPlaceKind.Repo, at.Repo, at.Repo, "On the branch " + at.Branch, selected);
        var title = TabText(tab);
        return new AskPlace(AskPlaceKind.Page, title, title, "", selected);
    }

    /// <summary>The text selected in the page on screen (a message, a comment, a box; never a password).</summary>
    private string SelectedText() => Content?.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) switch
    {
        TextBox box => box.SelectedText,
        RichTextBlock rich => rich.SelectedText,
        TextBlock text => text.SelectedText,
        _ => "",
    } : "";
}

/// <summary>
/// Ctrl+Shift+Space inside a web view of Crew's own (the code views, the terminals), which keeps its keys to itself:
/// its page says so with a message, and the window opens Ask Crew.
/// </summary>
internal static class AskKey
{
    public const string Message = "askCrew";
    public static event Action? Pressed;
    public static void Press() => Pressed?.Invoke();

    public static async Task WatchAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core) => await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
        window.addEventListener('keydown', (e) => {
          if (e.code !== 'Space' || !e.ctrlKey || !e.shiftKey || e.altKey) return;
          e.preventDefault(); e.stopImmediatePropagation();
          if (!e.repeat) window.chrome.webview.postMessage({ type: '{{Message}}' });
        }, true);
        """);
}
