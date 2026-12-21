using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Discord inside Crew (discord.com in a WebView2). Its sign-in lives in Crew's own folder, so after the first
/// login it stays signed in across restarts. The page stays alive while other tabs are shown, so a voice call
/// keeps going; closing the tab leaves it. Microphone, camera and notifications are allowed for Discord only.
/// </summary>
public sealed class DiscordPage
{
    private readonly WebView2 _web = new();
    private readonly Grid _root = new();
    private readonly Uri _start;

    public UIElement Root => _root;

    public DiscordPage(Uri start)
    {
        _start = start;
        // The browser paints white before Discord draws: cover it with the page colour and the animation until then.
        var animation = new BuildingAnimation("Discord");
        var loading = new Border { Padding = new Thickness(24), Background = Theme.B(Theme.Current.Page), Child = animation };
        _web.DefaultBackgroundColor = Theme.Parse(Theme.Current.Page);
        _root.Children.Add(_web);
        _root.Children.Add(loading);
        animation.Start();
        var shown = false;
        _web.NavigationCompleted += async (_, _) =>
        {
            if (shown) return;
            shown = true;
            await Task.Delay(400);
            animation.Stop();
            loading.Visibility = Visibility.Collapsed;
        };
        _ = StartAsync(loading);
    }

    /// <summary>Opens another channel in the same page (the button again, with a different channel).</summary>
    public void Go(Uri channel)
    {
        if (_web.CoreWebView2 is not null && _web.Source != channel) _web.Source = channel;
    }

    private async Task StartAsync(Border loading)
    {
        try
        {
            // Crew's own WebView profile: cookies and Discord's login persist here.
            var folder = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "WebView");
            var env = await CoreWebView2Environment.CreateWithOptionsAsync("", folder, new CoreWebView2EnvironmentOptions());
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = true;
            TextAssistUi.AttachWeb(_web, core); // selected text: Correct, Improve, Summarize at the top of the menu
            core.Settings.IsStatusBarEnabled = false;
            core.PermissionRequested += (_, e) =>
            {
                // Voice and video need the mic and camera; only Discord gets them, without a prompt each time.
                if (IsDiscord(e.Uri) && e.PermissionKind is CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Camera
                        or CoreWebView2PermissionKind.Notifications or CoreWebView2PermissionKind.ClipboardRead)
                {
                    e.State = CoreWebView2PermissionState.Allow;
                    e.SavesInProfile = true;
                }
            };
            // Links out of Discord (an invite's web page, a shared link) open in the browser; Discord's own pages stay here.
            core.NewWindowRequested += async (_, e) =>
            {
                e.Handled = true;
                if (IsDiscord(e.Uri)) _web.Source = new Uri(e.Uri);
                else if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) await OpenLinkAsync(u);
            };
            _web.Source = _start;
        }
        catch (Exception ex)
        {
            Log.Write("discord tab: " + ex.Message);
            loading.Child = Text("Couldn't start the Discord view: " + ex.Message + ". The Microsoft Edge WebView2 Runtime may be missing.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
        }
    }

    private static bool IsDiscord(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) && (u.Host == "discord.com" || u.Host.EndsWith(".discord.com") || u.Host == "discord.gg");
}
