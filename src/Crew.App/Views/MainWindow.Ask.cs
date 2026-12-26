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

    private UIElement AskLayer(UIElement window)
    {
        // Before the focused element sees the keys, so not a KeyboardAccelerator: on a tab, the strip's list takes
        // Ctrl+Space as "unselect", and Crew was left with no page (black).
        window.PreviewKeyDown += (_, e) =>
        {
            // Ctrl+Shift+F with the Git tab open: its search, wherever on the window the keyboard is.
            if (e.Key == VirtualKey.F && Down(VirtualKey.Control) && Down(VirtualKey.Shift) && !Down(VirtualKey.Menu) && !_ask.IsOpen)
            {
                e.Handled = FindInGit();
                return;
            }
            if (e.Key != VirtualKey.Space || !Down(VirtualKey.Control) || !Down(VirtualKey.Shift) || Down(VirtualKey.Menu)) return;
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) OpenAsk();
        };
        static bool Down(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        AskKey.Pressed += OpenAsk;
        AskKey.FindPressed += () => FindInGit();
        // Back in front with nothing focused (what had it is gone), Crew would hear no key until a click: the tab on screen takes it.
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) return;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (window.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is null) (_tabs.SelectedItem as TabViewItem ?? _home).Focus(FocusState.Programmatic);
            });
        };
        return _ask.Root;
    }

    /// <summary>The Git tab's search, when that tab is the one on screen; false when it isn't.</summary>
    private bool FindInGit()
    {
        if (_gitPage is not { } page || !ReferenceEquals(_tabs.SelectedItem, _gitTab)) return false;
        page.Find();
        return true;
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
/// Ctrl+Shift+Space and Ctrl+Shift+F inside a web view of Crew's own (the code views, the terminals), which keeps its keys
/// to itself: its page says so with a message, and the window opens Ask Crew, or the Git tab's search.
/// </summary>
internal static class AskKey
{
    public const string Message = "askCrew", FindMessage = "findInGit";
    public static event Action? Pressed, FindPressed;
    public static void Press() => Pressed?.Invoke();
    public static void PressFind() => FindPressed?.Invoke();

    /// <param name="findFirst">Ctrl+Shift+F is heard before the page (a terminal takes every key); else only when the page
    /// didn't use it itself (an open file searches for its selected text).</param>
    public static async Task WatchAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core, bool findFirst = false) => await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
        window.addEventListener('keydown', (e) => {
          if (e.code !== 'Space' || !e.ctrlKey || !e.shiftKey || e.altKey) return;
          e.preventDefault(); e.stopImmediatePropagation();
          if (!e.repeat) window.chrome.webview.postMessage({ type: '{{Message}}' });
        }, true);
        if (window === window.top) window.addEventListener('keydown', (e) => {
          if (e.code !== 'KeyF' || !e.ctrlKey || !e.shiftKey || e.altKey || e.defaultPrevented) return;
          e.preventDefault(); e.stopImmediatePropagation();
          if (!e.repeat) window.chrome.webview.postMessage({ type: '{{FindMessage}}' });
        }, {{(findFirst ? "true" : "false")}});
        """);
}
