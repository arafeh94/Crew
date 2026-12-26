using Crew.App.Widget;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Crew.App;

public static class Program
{
    public const string ComServerArg = "-RegisterProcessAsComServer";
    private const string InstanceKey = "Crew";

    [STAThread]
    private static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        // The background reviewer: no window, not the single instance; runs a review and exits.
        if (args.Length == 2 && args[0] == Services.BackgroundReviews.Arg) return Services.BackgroundReviews.Run(args[1]);

        var key = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (!key.IsCurrent)
        {
            // Single instance: hand this activation to the running Crew and exit.
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Task.Run(() => key.RedirectActivationToAsync(activation).AsTask()).GetAwaiter().GetResult();
            return 0;
        }
        key.Activated += (_, a) => App.HandleActivation(a);

        // Every start registers the widget provider, so the Widgets board talks to this process.
#if !CREW_TEST
        WidgetComServer.Register();
#endif
        try
        {
            Application.Start(p =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                _ = new App();
            });
        }
        finally
        {
#if !CREW_TEST
            WidgetComServer.Unregister();
#endif
        }
        return 0;
    }
}
