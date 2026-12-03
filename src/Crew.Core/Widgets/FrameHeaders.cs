namespace Crew.Core.Widgets;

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
}
