using System.Globalization;

namespace Crew.Core.Widgets;

public record SetCookie(string Name, string Value, string Domain, string Path, DateTimeOffset? Expires, bool Secure, bool HttpOnly, string? SameSite);

/// <summary>
/// Lets any site load in a widget's iframe: drops X-Frame-Options and the CSP frame-ancestors directive, which make
/// the browser show a blank frame. Everything else in the response stays as the site sent it.
/// </summary>
public static class FrameHeaders
{
    public static IReadOnlyList<(string Name, string Value)> Strip(IEnumerable<(string Name, string Value)> headers)
    {
        var kept = new List<(string, string)>();
        foreach (var (name, value) in headers)
        {
            if (name.Equals("X-Frame-Options", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Equals("Content-Security-Policy", StringComparison.OrdinalIgnoreCase))
            {
                var rest = string.Join("; ", value.Split(';').Select(d => d.Trim())
                    .Where(d => d.Length > 0 && !d.StartsWith("frame-ancestors", StringComparison.OrdinalIgnoreCase)));
                if (rest.Length > 0) kept.Add((name, rest));
                continue;
            }
            kept.Add((name, value));
        }
        return kept;
    }

    /// <summary>A Set-Cookie answer from a frame Crew fetched, to put into the widget browser's cookie store. Null if it has no name=value.</summary>
    public static SetCookie? ParseSetCookie(string header, Uri from, DateTimeOffset now)
    {
        var parts = header.Split(';');
        var eq = parts[0].IndexOf('=');
        if (eq <= 0) return null;
        var cookie = new SetCookie(parts[0][..eq].Trim(), parts[0][(eq + 1)..].Trim(), from.Host, "/", null, false, false, null);
        DateTimeOffset? maxAge = null;
        foreach (var part in parts.Skip(1))
        {
            var i = part.IndexOf('=');
            var key = (i < 0 ? part : part[..i]).Trim().ToLowerInvariant();
            var value = i < 0 ? "" : part[(i + 1)..].Trim();
            cookie = key switch
            {
                "domain" when value.Length > 0 => cookie with { Domain = value },
                "path" when value.StartsWith('/') => cookie with { Path = value },
                "expires" when DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) => cookie with { Expires = at },
                "secure" => cookie with { Secure = true },
                "httponly" => cookie with { HttpOnly = true },
                "samesite" => cookie with { SameSite = value },
                _ => cookie,
            };
            if (key == "max-age" && long.TryParse(value, out var seconds)) maxAge = now.AddSeconds(seconds);
        }
        return maxAge is null ? cookie : cookie with { Expires = maxAge };
    }
}
