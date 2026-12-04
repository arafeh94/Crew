using Crew.Core.Api;

namespace Crew.App.Services;

/// <summary>Runs Crew's local HTTP API according to settings (ApiEnabled, ApiPort).</summary>
public static class LocalApi
{
    private static readonly object Gate = new();
    private static ApiServer? _server;
    private static int _port;

    /// <summary>"Running on http://127.0.0.1:4792", "Off", or why it couldn't start.</summary>
    public static string Status { get; private set; } = "Off";

    public static void Apply()
    {
        var s = AppHost.Instance.Settings;
        lock (Gate)
        {
            if (s.ApiEnabled && _server != null && _port == s.ApiPort) return;
            StopLocked();
            if (!s.ApiEnabled) { Status = "Off"; return; }
            try
            {
                _server = ApiServer.Start(new CrewApi(AppHost.Instance, TimeProvider.System), s.ApiPort);
                _port = s.ApiPort;
                Status = $"Running on http://127.0.0.1:{s.ApiPort}";
            }
            catch (Exception ex)
            {
                Status = $"Could not start on port {s.ApiPort}: {ex.Message}";
                Log.Error("local API", ex);
            }
        }
    }

    public static void Stop()
    {
        lock (Gate) StopLocked();
    }

    private static void StopLocked()
    {
        if (_server is not { } server) return;
        _server = null; // first, so a second Stop (quitting twice) finds nothing to stop
        try { server.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        catch (Exception ex) { Log.Error("local API stop", ex); }
    }
}
