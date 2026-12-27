using Crew.App.Services;
using Crew.Core.Phone;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.SettingsKit;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Settings → Phone: Crew on the phone through the person's own My Apps account. Optional and off: this page is the only
/// place that mentions it, and My Apps is looked for only when Sign in is pressed. Its buttons act at once (nothing to save).
/// </summary>
public sealed partial class SettingsPage
{
    private FrameworkElement PhoneTab()
    {
        var signIn = CrewButton("\uE77B", "Sign in", primary: true);
        var signOut = CrewButton("\uE711", "Sign out");
        var get = CrewButton("", "Get My Apps");
        var pill = Ok("Signed in");
        var said = new TextBlock();
        var account = SRow("Not signed in", "Optional. Your phone and this PC share records through your own My Apps account.", pill, signOut, get, signIn);
        account.Under(Result(said));

        var on = new ToggleSwitch();
        var phone = SRow("Crew on the phone", "Shows your work on your phone, and does here what you ask there. Off: nothing is sent.", Switch(on, "Crew on the phone"));
        var use = CrewButton("", "Use this PC");
        var pc = SRow("This PC", "Serves the phone.", use);
        var open = CrewButton("", "Open");
        var devices = SRow("Devices", "Sign a phone out in your account in My Apps.", open);

        var more = Group(phone.Root, pc.Root, devices.Root);
        var head = Label("Phone");
        var showing = false;
        var busy = false;
        void Show()
        {
            var has = PhoneService.HasAccount;
            var state = has ? PhoneService.Hub.State : PhoneState.Off;
            var signedIn = has && state != PhoneState.SignedOut;
            var email = has ? PhoneService.Hub.Email : null;
            account.Label.Text = !signedIn ? "Not signed in" : email is { Length: > 0 } ? email : "My Apps";
            pill.Visibility = signOut.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
            signIn.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
            if (signedIn) get.Visibility = Visibility.Collapsed;
            head.Visibility = more.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
            pc.Root.Visibility = devices.Root.Visibility = state is PhoneState.Serving or PhoneState.OtherServes ? Visibility.Visible : Visibility.Collapsed;
            showing = true;
            on.IsOn = state is PhoneState.Serving or PhoneState.OtherServes;
            showing = false;
            use.Visibility = state == PhoneState.OtherServes ? Visibility.Visible : Visibility.Collapsed;
            pc.Help.Text = state == PhoneState.OtherServes ? $"{PhoneService.Hub.Other} serves the phone now."
                : !has ? "Serves the phone." : PhoneService.Hub.Status switch
                {
                    PhoneCloudStatus.Offline => "Serves the phone, but My Apps can't be reached now.",
                    PhoneCloudStatus.Full => "Your My Apps storage is full, so the phone isn't up to date.",
                    PhoneCloudStatus.Connecting => "Serves the phone. Connecting…",
                    _ => "Serves the phone.",
                };
        }
        async Task DoAsync(Func<Task> work)
        {
            if (busy) return;
            busy = true;
            signIn.IsEnabled = signOut.IsEnabled = on.IsEnabled = use.IsEnabled = false;
            said.Text = "";
            get.Visibility = Visibility.Collapsed;
            try { await Task.Run(work); }
            catch (NoMyAppsException) { said.Text = "My Apps isn't on this PC. Get it, then sign in."; get.Visibility = Visibility.Visible; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { said.Text = PhoneText.Error(ex.Message, "It didn't work. Try again."); }
            busy = false;
            signIn.IsEnabled = signOut.IsEnabled = on.IsEnabled = use.IsEnabled = true;
            Show();
        }
        signIn.Click += async (_, _) => await DoAsync(() => PhoneService.Hub.SignInAsync(CancellationToken.None));
        signOut.Click += async (_, _) => await DoAsync(() => PhoneService.Hub.SignOutAsync());
        use.Click += async (_, _) => await DoAsync(() => { PhoneService.Hub.TurnOn(); return Task.CompletedTask; });
        open.Click += async (_, _) => await DoAsync(() => PhoneService.Hub.OpenAccountAsync());
        get.Click += (_, _) => App.OpenInBrowser(MyAppsPhoneCloud.GetIt);
        on.Toggled += async (_, _) =>
        {
            if (showing) return;
            var turnOn = on.IsOn;
            await DoAsync(() => { if (turnOn) return PhoneService.Hub.SignInAsync(CancellationToken.None); PhoneService.Hub.TurnOff(); return Task.CompletedTask; });
        };

        get.Visibility = Visibility.Collapsed;
        Show();
        var page = Page(Label("Account"), Group(account.Root), head, more);
        void Changed() => App.RunOnUi(() => { if (!busy) Show(); });
        page.Loaded += (_, _) => { PhoneService.Changed -= Changed; PhoneService.Changed += Changed; Show(); };
        page.Unloaded += (_, _) => PhoneService.Changed -= Changed;
        return page;
    }
}
