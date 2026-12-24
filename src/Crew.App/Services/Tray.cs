using System.Windows.Input;
using Crew.Core.Polling;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Services;

public sealed class Tray : IDisposable
{
    private readonly TaskbarIcon _icon;
    private readonly System.Drawing.Icon _normal = LoadIcon("crew.ico");
    private readonly System.Drawing.Icon _warning = LoadIcon("crew-warning.ico");

    public Tray()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item("Open", App.ShowMain));
        menu.Items.Add(Item("Refresh now", () => _ = App.RefreshNowAsync()));
        menu.Items.Add(Item("Settings", App.ShowSettings));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Quit", App.Quit));

        _icon = new TaskbarIcon
        {
            Icon = _normal,
            ToolTipText = "Crew",
            ContextMenuMode = ContextMenuMode.PopupMenu,
            ContextFlyout = menu,
            NoLeftClickDelay = true,
            LeftClickCommand = new Command(App.ShowMain),
        };
        // Not its default, efficiency mode: that puts all of Crew, and the browser, terminals and agents it starts, at
        // Windows' lowest priority on slowed cores, so everything stuttered whenever the PC was busy.
        _icon.ForceCreate(enablesEfficiencyMode: false);
    }

    public void Update(PollResult r)
    {
        if (r.Ok)
        {
            _icon.Icon = _normal;
            _icon.ToolTipText = $"Crew · last poll {r.At.ToLocalTime():HH:mm}";
        }
        else
        {
            _icon.Icon = _warning;
            var text = $"Crew · {r.Error}";
            _icon.ToolTipText = text.Length > 120 ? text[..120] : text;
        }
    }

    public void Dispose()
    {
        _icon.Dispose();
        _normal.Dispose();
        _warning.Dispose();
    }

    private static MenuFlyoutItem Item(string text, Action a) => new() { Text = text, Command = new Command(a) };

    private static System.Drawing.Icon LoadIcon(string name) => new(Path.Combine(AppContext.BaseDirectory, "Assets", name));

    private sealed class Command(Action a) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => a();
    }
}
