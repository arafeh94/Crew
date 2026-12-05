using Crew.Core.Api;

namespace Crew.App.Services;

/// <summary>Runs Crew's local HTTP API according to settings (ApiEnabled, ApiPort).</summary>
public static class LocalApi
{
    private static readonly object Gate = new();
    private static ApiServer? _server;
    private static int _port;

    private const string McpKeyName = "Crew/Mcp";

    /// <summary>
    /// The --mcp-config file that gives an agent Crew's tools (CrewMcp at /mcp, with the key), while the API runs;
    /// null when it's off. In LocalState, which only this user can read.
    /// </summary>
    public static string? McpConfigFile { get; private set; }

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
                var api = new CrewApi(AppHost.Instance, TimeProvider.System);
                var key = McpKey();
                _server = ApiServer.Start(api, s.ApiPort, new CrewMcp(AppHost.Instance, api), key);
                _port = s.ApiPort;
                McpConfigFile = WriteMcpConfig(s.ApiPort, key);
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

    /// <summary>Made once (32 random bytes) and kept in Credential Locker; agents get it only through the config file.</summary>
    private static string McpKey()
    {
        var secrets = AppHost.Instance.Secrets;
        if (secrets.Get(McpKeyName) is { Length: > 0 } key) return key;
        key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        secrets.Set(McpKeyName, key);
        return key;
    }

    private static string? WriteMcpConfig(int port, string key)
    {
        try
        {
            var file = Path.Combine(Paths.LocalState, "crew-mcp.json");
            var config = new { mcpServers = new { crew = new { type = "http", url = $"http://127.0.0.1:{port}/mcp", headers = new { Authorization = "Bearer " + key } } } };
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(config));
            return file;
        }
        catch (Exception ex)
        {
            Log.Error("agent tools config", ex);
            return null;
        }
    }

    private static void StopLocked()
    {
        McpConfigFile = null;
        if (_server is not { } server) return;
        _server = null; // first, so a second Stop (quitting twice) finds nothing to stop
        try { server.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        catch (Exception ex) { Log.Error("local API stop", ex); }
    }
}
