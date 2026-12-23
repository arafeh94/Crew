using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Browser;

/// <summary>
/// What a page pretends to be (the browser's emulate action), kept per page and carried out with DevTools' Emulation
/// and Network domains: a device's screen (or a size), its user agent, the colour scheme and other media features,
/// timezone, locale, a place, a network (offline, 3G) and a slower CPU. Each emulate merges its options into what's
/// set; reset drops them all.
/// </summary>
public sealed class BrowserEmulation
{
    public sealed record Device(string Name, int Width, int Height, double Scale, bool Mobile, string UserAgent);

    private const string IPhoneUa = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1";
    private const string AndroidUa = "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Mobile Safari/537.36";

    public static readonly IReadOnlyList<Device> Devices =
    [
        new("iphone", 390, 844, 3, true, IPhoneUa),
        new("iphone-se", 375, 667, 2, true, IPhoneUa),
        new("iphone-pro-max", 430, 932, 3, true, IPhoneUa),
        new("pixel", 412, 915, 2.625, true, AndroidUa),
        new("galaxy", 360, 800, 3, true, AndroidUa),
        new("ipad", 820, 1180, 2, true, "Mozilla/5.0 (iPad; CPU OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1"),
        new("laptop", 1366, 768, 1, false, ""),
        new("desktop", 1920, 1080, 1, false, ""),
    ];

    /// <summary>DevTools' network presets: latency (ms), download and upload (bytes a second).</summary>
    public static readonly IReadOnlyDictionary<string, (double Latency, double Down, double Up)> Networks = new Dictionary<string, (double, double, double)>(StringComparer.OrdinalIgnoreCase)
    {
        ["slow-3g"] = (2000, 50_000, 50_000),
        ["fast-3g"] = (562.5, 180_000, 84_375),
        ["4g"] = (150, 1_200_000, 600_000),
    };

    public (int Width, int Height, double Scale, bool Mobile)? Screen { get; private set; }
    public bool Touch { get; private set; }
    public string? UserAgent { get; private set; }
    public string? Media { get; private set; }
    public Dictionary<string, string> Features { get; } = new(StringComparer.Ordinal);
    public string? Timezone { get; private set; }
    public string? Locale { get; private set; }
    public (double Latitude, double Longitude, double Accuracy)? Geolocation { get; private set; }
    /// <summary>"offline", a preset's name, or "custom"; null: the real network.</summary>
    public string? Network { get; private set; }
    private (bool Offline, double Latency, double Down, double Up) _net = (false, 0, -1, -1);
    public double Cpu { get; private set; } = 1;

    /// <summary>
    /// The last Apply took an override away (reset, or "none"): DevTools drops it for the next document, so a page that
    /// already read it (a media query) keeps it until it reloads.
    /// </summary>
    public bool Cleared { get; private set; }

    public bool Any => Screen is not null || Touch || UserAgent is not null || Media is not null || Features.Count > 0 || Timezone is not null
        || Locale is not null || Geolocation is not null || Network is not null || Cpu != 1;

    /// <summary>
    /// Merges <paramref name="options"/> into what's set and gives the DevTools calls that carry it out, or an error
    /// (nothing changes then). Options: device, width, height, scale, mobile, touch, user_agent, color_scheme,
    /// reduced_motion, media, timezone, locale, geolocation {latitude, longitude, accuracy} (null: clear), network
    /// (offline, slow-3g, fast-3g, 4g, none, or {latency, download, upload} in ms and kbit/s), cpu (a slowdown, 1 none),
    /// reset: true.
    /// </summary>
    public (List<(string Method, string Params)> Calls, string? Error) Apply(JsonElement options)
    {
        var calls = new List<(string, string)>();
        Cleared = false;
        if (options.ValueKind != JsonValueKind.Object) return (calls, "Give options: an object, e.g. {\"device\": \"iphone\"} or {\"color_scheme\": \"dark\"}.");
        var o = JsonNode.Parse(options.GetRawText())!.AsObject();
        if (o["reset"]?.GetValueKind() == JsonValueKind.True) { Cleared = true; return (Reset(), null); }

        // Check everything first: a bad option changes nothing.
        Device? device = null;
        if (Str(o, "device") is { } dn && (device = Devices.FirstOrDefault(d => d.Name.Equals(dn.Replace(' ', '-'), StringComparison.OrdinalIgnoreCase))) is null)
            return (calls, $"No device {dn}: {string.Join(", ", Devices.Select(d => d.Name))}; or give width and height.");
        var scheme = Str(o, "color_scheme");
        if (scheme is not null and not ("dark" or "light" or "no-preference" or "none")) return (calls, "color_scheme: dark, light or none.");
        var motion = Str(o, "reduced_motion");
        if (motion is not null and not ("reduce" or "no-preference" or "none")) return (calls, "reduced_motion: reduce or none.");
        var media = Str(o, "media");
        if (media is not null and not ("print" or "screen" or "none")) return (calls, "media: print, screen or none.");
        (bool, double, double, double)? net = null;
        string? netName = null;
        if (o.ContainsKey("network"))
        {
            var n = o["network"];
            if (n is JsonObject custom)
            {
                net = (false, Num(custom, "latency") ?? 0, Num(custom, "download") is { } d ? d * 125 : -1, Num(custom, "upload") is { } u ? u * 125 : -1);
                netName = "custom";
            }
            else if (n?.GetValueKind() == JsonValueKind.String && n.GetValue<string>() is var name)
            {
                if (name.Equals("offline", StringComparison.OrdinalIgnoreCase)) (net, netName) = ((true, 0, -1, -1), "offline");
                else if (name is "none" or "online" or "") (net, netName) = ((false, 0, -1, -1), null);
                else if (Networks.TryGetValue(name, out var preset)) (net, netName) = ((false, preset.Latency, preset.Down, preset.Up), name.ToLowerInvariant());
                else return (calls, $"network: offline, {string.Join(", ", Networks.Keys)}, none, or {{latency, download, upload}}.");
            }
            else if (n is null) (net, netName) = ((false, 0, -1, -1), null);
        }
        (double, double, double)? geo = null;
        var clearGeo = o.ContainsKey("geolocation") && o["geolocation"] is null;
        if (o["geolocation"] is JsonObject g)
        {
            if (Num(g, "latitude") is not { } lat || Num(g, "longitude") is not { } lon || lat is < -90 or > 90 || lon is < -180 or > 180)
                return (calls, "geolocation: {latitude, longitude} in degrees (accuracy in metres, optional).");
            geo = (lat, lon, Num(g, "accuracy") ?? 50);
        }
        if (Num(o, "cpu") is { } cpu && cpu is < 1 or > 20) return (calls, "cpu: a slowdown from 1 (none) to 20.");

        // Screen: a device, or a size (the device's own when only some are given).
        var width = (int?)Num(o, "width");
        var height = (int?)Num(o, "height");
        if (device is not null || width is not null || height is not null || o.ContainsKey("scale") || o.ContainsKey("mobile"))
        {
            var was = Screen;
            var w = width ?? device?.Width ?? was?.Width ?? 0;
            var h = height ?? device?.Height ?? was?.Height ?? 0;
            if (w is < 0 or > 10_000 || h is < 0 or > 10_000) return (calls, "width and height: CSS pixels, up to 10000.");
            Screen = (w, h, Num(o, "scale") ?? device?.Scale ?? was?.Scale ?? 0, Bool(o, "mobile") ?? device?.Mobile ?? was?.Mobile ?? false);
            calls.Add(("Emulation.setDeviceMetricsOverride", new JsonObject
            {
                ["width"] = Screen.Value.Width, ["height"] = Screen.Value.Height, ["deviceScaleFactor"] = Screen.Value.Scale, ["mobile"] = Screen.Value.Mobile,
            }.ToJsonString()));
        }
        var touch = Bool(o, "touch") ?? device?.Mobile;
        if (touch is { } t)
        {
            Touch = t;
            calls.Add(("Emulation.setTouchEmulationEnabled", new JsonObject { ["enabled"] = t, ["maxTouchPoints"] = t ? 5 : 1 }.ToJsonString()));
        }
        // Before the user agent: its Accept-Language follows the locale.
        if (o.ContainsKey("locale"))
        {
            Locale = Str(o, "locale") is { Length: > 0 } l && l != "none" ? l : null;
            calls.Add(("Emulation.setLocaleOverride", Locale is null ? "{}" : new JsonObject { ["locale"] = Locale }.ToJsonString()));
        }
        var ua = o.ContainsKey("user_agent") ? Str(o, "user_agent") ?? "" : device is { UserAgent.Length: > 0 } ? device.UserAgent : device is not null ? "" : null;
        if (ua is not null)
        {
            UserAgent = ua.Length > 0 ? ua : null;
            var call = new JsonObject { ["userAgent"] = ua };
            if (Locale is { } loc) call["acceptLanguage"] = loc;
            calls.Add(("Emulation.setUserAgentOverride", call.ToJsonString()));
        }
        if (scheme is not null || motion is not null || media is not null)
        {
            if (scheme is not null) Set("prefers-color-scheme", scheme);
            if (motion is not null) Set("prefers-reduced-motion", motion);
            if (media is not null) Media = media == "none" ? null : media;
            calls.Add(MediaCall());
        }
        if (o.ContainsKey("timezone"))
        {
            Timezone = Str(o, "timezone") is { Length: > 0 } tz && tz != "none" ? tz : null;
            calls.Add(("Emulation.setTimezoneOverride", new JsonObject { ["timezoneId"] = Timezone ?? "" }.ToJsonString()));
        }
        if (geo is { } at)
        {
            Geolocation = at;
            calls.Add(("Emulation.setGeolocationOverride", new JsonObject { ["latitude"] = at.Item1, ["longitude"] = at.Item2, ["accuracy"] = at.Item3 }.ToJsonString()));
        }
        else if (clearGeo)
        {
            Geolocation = null;
            calls.Add(("Emulation.clearGeolocationOverride", "{}"));
        }
        if (net is { } nw)
        {
            _net = nw;
            Network = netName;
            calls.Add(NetworkCall());
        }
        if (Num(o, "cpu") is { } rate)
        {
            Cpu = rate;
            calls.Add(("Emulation.setCPUThrottlingRate", new JsonObject { ["rate"] = rate }.ToJsonString()));
        }
        if (calls.Count == 0) return (calls, "Nothing to emulate in those options: device, width, height, user_agent, color_scheme, timezone, locale, geolocation, network, cpu, or reset.");
        return (calls, null);

        void Set(string feature, string value)
        {
            if (value is "none" or "") Cleared |= Features.Remove(feature);
            else Features[feature] = value;
        }
    }

    /// <summary>Every override dropped: the page is itself again.</summary>
    public List<(string Method, string Params)> Reset()
    {
        Screen = null; Touch = false; UserAgent = null; Media = null; Features.Clear(); Timezone = null; Locale = null; Geolocation = null;
        Network = null; _net = (false, 0, -1, -1); Cpu = 1;
        return
        [
            ("Emulation.clearDeviceMetricsOverride", "{}"),
            ("Emulation.setTouchEmulationEnabled", """{"enabled":false}"""),
            ("Emulation.setUserAgentOverride", """{"userAgent":""}"""),
            MediaCall(),
            ("Emulation.setTimezoneOverride", """{"timezoneId":""}"""),
            ("Emulation.setLocaleOverride", "{}"),
            ("Emulation.clearGeolocationOverride", "{}"),
            NetworkCall(),
            ("Emulation.setCPUThrottlingRate", """{"rate":1}"""),
        ];
    }

    private (string, string) MediaCall()
    {
        var features = new JsonArray();
        foreach (var (k, v) in Features) features.Add(new JsonObject { ["name"] = k, ["value"] = v });
        return ("Emulation.setEmulatedMedia", new JsonObject { ["media"] = Media ?? "", ["features"] = features }.ToJsonString());
    }

    private (string, string) NetworkCall() => ("Network.emulateNetworkConditions", new JsonObject
    {
        ["offline"] = _net.Offline, ["latency"] = _net.Latency, ["downloadThroughput"] = _net.Down, ["uploadThroughput"] = _net.Up,
    }.ToJsonString());

    /// <summary>What's emulated now, for the agent.</summary>
    public string Text()
    {
        if (!Any) return "Nothing emulated: the page sees Crew's browser as it is.";
        var parts = new List<string>();
        if (Screen is { } s) parts.Add($"screen {s.Width}×{s.Height}{(s.Scale > 0 ? " @" + s.Scale.ToString("0.###", CultureInfo.InvariantCulture) + "x" : "")}{(s.Mobile ? " mobile" : "")}");
        if (Touch) parts.Add("touch");
        if (UserAgent is { } ua) parts.Add("user agent " + (ua.Length > 60 ? ua[..60] + "…" : ua));
        if (Media is { } m) parts.Add("media " + m);
        foreach (var (k, v) in Features) parts.Add($"{k}: {v}");
        if (Timezone is { } tz) parts.Add("timezone " + tz);
        if (Locale is { } l) parts.Add("locale " + l);
        if (Geolocation is { } g) parts.Add($"at {g.Latitude.ToString(CultureInfo.InvariantCulture)}, {g.Longitude.ToString(CultureInfo.InvariantCulture)}");
        if (Network is { } n) parts.Add("network " + n);
        if (Cpu != 1) parts.Add($"CPU {Cpu.ToString(CultureInfo.InvariantCulture)}× slower");
        return "Emulating: " + string.Join("; ", parts) + ".";
    }

    private static string? Str(JsonObject o, string k) => o[k] is { } v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>().Trim() : null;
    private static double? Num(JsonObject o, string k) => o[k] is { } v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>()
        : o[k] is { } s && s.GetValueKind() == JsonValueKind.String && double.TryParse(s.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    private static bool? Bool(JsonObject o, string k) => o[k]?.GetValueKind() switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
}
