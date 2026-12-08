using System.Runtime.ExceptionServices;
using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// The password of a packed widget (Designs/crew-widget-pack, frames 1-4): Pack asks whether to protect the pack with
/// one (typed twice); Unpack asks for it when the pack has one, and stays open on a wrong one. One dialog for both, in
/// the look of Crew's other dialogs (<see cref="WindowHelpers.ConfirmAsync"/>). Its error is the one message shown in
/// place, not as a toast: a toast would show behind the dialog.
/// </summary>
internal static class PackPassword
{
    /// <summary>Before a pack: the password, "" for none, or null when the user cancelled.</summary>
    public static async Task<string?> ForPackAsync(XamlRoot root, string widgetName)
    {
        var p = Theme.Current;
        var protect = new CheckBox { Content = "Protect it with a password", IsChecked = true };
        var first = new PasswordBox { Header = "Password", PasswordRevealMode = PasswordRevealMode.Peek };
        var second = new PasswordBox { Header = "Type it again", PasswordRevealMode = PasswordRevealMode.Hidden };
        var error = Error();
        var note = new TextBlock
        {
            Text = "Send the password separately: Crew can't get it back if it's lost.",
            FontSize = 12,
            Foreground = Theme.B(p.Text3),
            TextWrapping = TextWrapping.Wrap,
        };
        var fields = new StackPanel { Spacing = 12, Children = { first, second, error, note } };
        var dialog = Dialog(root, $"Pack {widgetName}", "Pack",
            "Its files are encrypted in the pack. With a password, only someone who has it can unpack it; without one, it opens in any Crew.",
            protect, fields);

        void Update()
        {
            var on = protect.IsChecked == true;
            fields.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = !on || first.Password.Length > 0 && second.Password.Length > 0;
            error.Visibility = Visibility.Collapsed;
        }
        protect.Checked += (_, _) => { Update(); first.Focus(FocusState.Programmatic); };
        protect.Unchecked += (_, _) => Update();
        first.PasswordChanged += (_, _) => Update();
        second.PasswordChanged += (_, _) => Update();
        dialog.Opened += (_, _) => first.Focus(FocusState.Programmatic);
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (protect.IsChecked != true || first.Password == second.Password) return;
            args.Cancel = true;
            Show(error, "The two passwords don't match.");
            second.Password = "";
            second.Focus(FocusState.Programmatic);
        };
        Update();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return protect.IsChecked == true ? first.Password : "";
    }

    /// <summary>
    /// A pack that has a password: asks for it and tries <paramref name="open"/> with it until it opens (its result) or
    /// the user cancels (default). A wrong one keeps the dialog open; any other failure closes it and is thrown.
    /// </summary>
    public static async Task<T?> ToUnpackAsync<T>(XamlRoot root, string fileName, Func<string, Task<T>> open)
    {
        var box = new PasswordBox { Header = "Password", PasswordRevealMode = PasswordRevealMode.Peek };
        var error = Error();
        var name = Path.GetFileNameWithoutExtension(fileName);
        var dialog = Dialog(root, $"Unpack {name}", "Unpack",
            $"{fileName} is protected with a password. Type it to unpack the widget.",
            new StackPanel { Spacing = 8, Children = { box, error } });
        dialog.IsPrimaryButtonEnabled = false;
        box.PasswordChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Password.Length > 0;
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);

        T? result = default;
        Exception? failed = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            error.Visibility = Visibility.Collapsed;
            try { result = await open(box.Password); }
            catch (WrongPasswordException ex)
            {
                args.Cancel = true;
                Show(error, ex.Message + " Try again.");
                box.Password = "";
                box.Focus(FocusState.Programmatic);
            }
            catch (Exception ex) { failed = ex; }
            finally { deferral.Complete(); }
        };
        var shown = await dialog.ShowAsync();
        if (failed is not null) ExceptionDispatchInfo.Throw(failed);
        return shown == ContentDialogResult.Primary ? result : default;
    }

    private static ContentDialog Dialog(XamlRoot root, string title, string action, string text, params UIElement[] below)
    {
        var body = new StackPanel { Spacing = 14, Width = 392 };
        body.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = Theme.B(Theme.Current.Text2), TextWrapping = TextWrapping.Wrap });
        foreach (var e in below) body.Children.Add(e);
        return new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = Theme.ElementTheme,
            Title = title,
            Content = body,
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
    }

    private static TextBlock Error() => new()
    {
        FontSize = 12,
        Foreground = Theme.B(Theme.Current.Critical),
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };

    private static void Show(TextBlock error, string message)
    {
        error.Text = message;
        error.Visibility = Visibility.Visible;
    }
}
