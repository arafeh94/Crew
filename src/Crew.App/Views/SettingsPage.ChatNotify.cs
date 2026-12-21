using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.SettingsKit;

namespace Crew.App.Views;

/// <summary>
/// Settings → Microsoft → Chat notifications: Windows notifications for new Teams messages while Crew isn't in front
/// (on by default; <see cref="Services.ChatNotifications"/>). Its own section, beside the Teams chat delivery's.
/// </summary>
public sealed partial class SettingsPage
{
    private readonly ToggleSwitch _chatNotify = new();

    private Border ChatNotifySection()
    {
        var row = SRow("Windows notifications", "New messages while Crew isn't in front, with Reply and Open.", Switch(_chatNotify, "Windows notifications"));
        Track(() => _chatNotify.IsOn, v => _chatNotify.IsOn = v);
        return Group(row.Root);
    }

    private void LoadChatNotify() => _chatNotify.IsOn = _s.TeamsChatNotify;

    private void SaveChatNotify() => _s.TeamsChatNotify = _chatNotify.IsOn;
}
