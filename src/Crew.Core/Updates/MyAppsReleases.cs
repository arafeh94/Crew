using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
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

/// <summary>An app's own installer in My Apps, as the store signed it: where it is, what it must be, and what makes it ask nothing.</summary>
public sealed record StoreSetup(Version Version, string Url, string Sha256, long Size, string Arguments);

/// <summary>
/// What My Apps, the store Crew and Relay can be installed from, has now. Only to say that there is something newer: My Apps
/// itself downloads, checks the signature and installs (Crew.App's MyAppsDoor asks it to).
/// </summary>
public sealed class MyAppsReleases(HttpClient http, string server = MyAppsReleases.Server)
{
    public const string Server = "https://apps.ngrol.de", Crew = "com.arafeh.crew", Relay = "com.arafeh.relay";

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

    /// <summary>The installer of an app, for a PC without My Apps (Crew's setup installs Relay with it); null when there is none.</summary>
    public async Task<StoreSetup?> SetupAsync(string package, CancellationToken ct)
    {
        using var res = await http.GetAsync(server + "/api/apps?platform=windows", ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"My Apps answered {(int)res.StatusCode}.");
        return ParseSetup(await res.Content.ReadAsStringAsync(ct), package, server, StoreKey);
    }

    /// <summary>
    /// The newest release that the store's key signed as this app's silent installer. The key is only on the publisher's PC, so
    /// a server that was broken into can't make Crew run something else.
    /// </summary>
    public static StoreSetup? ParseSetup(string json, string package, string server, string key)
    {
        try
        {
            using var cert = X509Certificate2.CreateFromPem(key);
            using var rsa = cert.GetRSAPublicKey();
            var app = JsonNode.Parse(json)?["apps"]?.AsArray().FirstOrDefault(a => (string?)a?["package"] == package);
            foreach (var r in app?["releases"]?.AsArray() ?? [])
            {
                var text = (string?)r?["signed"] ?? "";
                if (Full((string?)r?["versionName"]) is not { } version || (string?)r?["file"] is not { } file || !file.StartsWith('/')
                    || !rsa!.VerifyData(Encoding.UTF8.GetBytes(text), Convert.FromBase64String((string?)r?["signature"] ?? ""), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) continue;
                var said = text.Split('\n');
                string Value(string name) => said.FirstOrDefault(l => l.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..] ?? "";
                if (said[0] != "myapps-release 2" || Value("package") != package || Value("platform") != "windows" || Value("install") != "setup"
                    || Value("versionCode") != ((long?)r?["versionCode"])?.ToString() || Value("arguments").Length == 0) continue;
                return new StoreSetup(version, server + file, Value("sha256"), (long?)r?["size"] ?? 0, Value("arguments"));
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { }
        return null;
    }

    /// <summary>What My Apps checks its releases with (windows/art/release.pem in its repo): a certificate, nothing secret.</summary>
    public const string StoreKey = """
        -----BEGIN CERTIFICATE-----
        MIIEyTCCArGgAwIBAgIIbFj63W1BlaMwDQYJKoZIhvcNAQEMBQAwEjEQMA4GA1UE
        AxMHTXkgQXBwczAgFw0yNjEyMjcwNDEzMjFaGA8yMDc2MTIxNDA0MTMyMVowEjEQ
        MA4GA1UEAxMHTXkgQXBwczCCAiIwDQYJKoZIhvcNAQEBBQADggIPADCCAgoCggIB
        AJ/Nmu+2QtouorGiAzrjRISFeB9T1uhTDFSgntswygL79DPY8OewJF+cPpmChady
        HaKP7mw9BVF7DPMNOcToZ1m8QVRJZYPmzKV7VKufoeC0EjABkLB9qiA1/WCOPqJh
        bUtfILwAnlyUg6m6efHGOCfAGZpKzSXhI1t6M+pfub1QQb2arH6idUFTkFTtrcEA
        K6y1GRqzzqnfVU63BHO7PIn5GJpo4DKU0kSkBlwW5RLjS0IyxiQbAEt9SroqGun2
        r4MY4Oi7TSCHrY8HxuicN763VcC6SRFcKaZpKznxiuqn9gf+oWSUJlXRgXnOXz1Y
        32nMRUILvXAHY1W3SBx+jsQti3rEGKz2XHyvPSMS+TL0I9rCjU6kv/+MZBiz/ASy
        YQbWegerESPNDJdDvfiqWquGLBuRgCEiNE3jdF9P+gd4XFWbfe1yBHUYRcXNkQtP
        /Y90ksg9OQJvyCAy0TwEj/Qdc7Se67gftXPJ/QWPBe5ZGR9u83NjsibHHohRKQEQ
        aJujEVLIiXUnpYYDk/mrNX3Mi+qagMsiDJiMo+hUIi5em8Mv6eSdoDqDiIrlYcGE
        tvk2c4wm8lBZ/Dh4DOmEYH6MCiO/BX0vwtt3dp2p92S6XBRIYWWZSj86X2mX7xQB
        n2Gqk3At+D5n9l8vC4Rvu50mVLgWskS7s9iN6CPY38mZAgMBAAGjITAfMB0GA1Ud
        DgQWBBToctE3yzQRwA4brP3h43NZFcDpODANBgkqhkiG9w0BAQwFAAOCAgEANvq+
        j7sLnUt0B+I/ZiUmRXOSwtyIizI2S1Lbqh6cdlgnt9/0b5tVNcCbmFIoNne0fgf8
        pp3pAL26DAtkVIkrsiw2678LDdTefSqqTLHWROcISaWmZqLcvuTRu2tGgvEJmzej
        OJUA2oxO02KvD2ThkIjg3tIbFSzPanz1c1xRVCzMWpUvviDHyIHK2QOw96llvxEE
        dcMRPTgAl16/ZCySs11X9aAJH/7Ks3rYq3wr4nvEvRiiWzmx8tLM+iiaWmXnqC43
        S8/MeUL2Ma+21zMi1ArevWa2QGqn0FisQa8JEyi9KkXJQyF6z84koyfjEs8Ff2Ik
        so/K0miPtshr5swqtIoD1im0jhXQK5n2+3YmyX9azPN68OyKgdQ8rAZHiVoOIOW5
        3VmPphdo8f95JVvR8RJfXpPvjD2hXT2A3ZixqlJqCmj3mmOlGc6k6Qkf6nRk2e69
        VH2rxzmTJ9hRZvcvxqyw3vdMo+oeeRGQ++HRYXbGaDVtWM5wlOIFGr5J5ctTeGFv
        O5IIEF8PTJiSPumW7cT/g1OSrw+RPvtwmzxDxHmCB9ywHVoVu/QloOhtXRmgygXU
        y5NT8W6o0OshgjBB1XjJjwF6zURytpBuEjHhmsQM1Bbwl2NHRVdQOlRL3hddMNeJ
        Dw+0L1l/wk0aOK14V5q2QnuDrnFeM+GputjlKR0=
        -----END CERTIFICATE-----
        """;

    /// <summary>"0.5" as 0.5.0: My Apps leaves a last 0 out, and .NET counts 0.5 as older than 0.5.0.</summary>
    private static Version? Full(string? name) =>
        Version.TryParse(name, out var v) ? v.Build < 0 ? new Version(v.Major, v.Minor, 0) : v : null;
}
