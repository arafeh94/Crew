using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Updates;

/// <summary>Where the installed Crew came from, which is where its updates come from.</summary>
public enum UpdateOrigin { None, Clone, GitHub, MyApps }

public static class UpdateOrigins
{
    /// <summary>
    /// The build says it (build\package.ps1 puts "github" or "myapps" in the app). source.json counts only for a build without a
    /// word: it stays in Crew's folder when another copy is installed over a clone's. A release from before the word was there
    /// has neither.
    /// </summary>
    public static UpdateOrigin Of(string? built, bool clone, bool packaged) => built switch
    {
        "myapps" => UpdateOrigin.MyApps,
        "github" => UpdateOrigin.GitHub,
        _ => clone ? UpdateOrigin.Clone : packaged ? UpdateOrigin.GitHub : UpdateOrigin.None,
    };
}

/// <summary>
/// What My Apps, the store Crew and Relay can be installed from, has now. Only to say that there is something newer: My Apps
/// itself downloads, checks the signature and installs (Crew.App's MyAppsDoor asks it to).
/// </summary>
public sealed class MyAppsReleases(HttpClient http, string server = MyAppsReleases.Server)
{
    public const string Server = "https://ocivm0.tail663633.ts.net:10000", Crew = "com.arafeh.crew", Relay = "com.arafeh.relay";

    /// <summary>The newest version of an app; null when My Apps doesn't install it.</summary>
    public async Task<Release?> LatestAsync(string package, CancellationToken ct)
    {
        using var res = await http.GetAsync(server + "/api/apps?platform=windows", ct);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"My Apps answered {(int)res.StatusCode} when asked for the latest version.");
        return Parse(await res.Content.ReadAsStringAsync(ct), package);
    }

    public static Release? Parse(string json, string package)
    {
        try
        {
            var app = JsonNode.Parse(json)?["apps"]?.AsArray().FirstOrDefault(a => (string?)a?["package"] == package);
            foreach (var r in app?["releases"]?.AsArray() ?? [])
            {
                // Crew was first only listed there, with a link to GitHub: "get=" in what the store signed.
                if (((string?)r?["signed"] ?? "").Contains("\nget=") || Full((string?)r?["versionName"]) is not { } v) continue;
                var notes = ((string?)r?["notes"] ?? "").Trim();
                return new Release(v, v.ToString(), notes.Length > 0 ? notes : v.ToString(), "", "");
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return null;
    }

    /// <summary>"0.5" as 0.5.0: My Apps leaves a last 0 out, and .NET counts 0.5 as older than 0.5.0.</summary>
    private static Version? Full(string? name) =>
        Version.TryParse(name, out var v) ? v.Build < 0 ? new Version(v.Major, v.Minor, 0) : v : null;
}
