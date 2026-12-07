using System.Text.RegularExpressions;

namespace Crew.Core.Ai;

/// <summary>A Relay route: a named fallback chain of providers ("code": Opus, then Sonnet, then deepcode).</summary>
public sealed record RelayRoute(string Name, IReadOnlyList<string> Chain);

/// <summary>
/// The routes Relay on this PC has, read from its config (relay.toml and routes.toml in %LOCALAPPDATA%\Relay):
/// Relay's tools don't list them, and an agent setting such as the widget builder's can name one.
/// </summary>
public static partial class RelayRoutes
{
    [GeneratedRegex(@"^\s*\[route\.([A-Za-z0-9_.-]+)\]\s*(#.*)?$")]
    private static partial Regex Header();

    [GeneratedRegex(@"^\s*chain\s*=\s*\[(.*)\]")]
    private static partial Regex ChainLine();

    [GeneratedRegex(@"""([^""]*)""")]
    private static partial Regex Quoted();

    /// <summary>The [route.NAME] sections of a TOML text, each with its chain, in file order.</summary>
    public static IReadOnlyList<RelayRoute> Parse(string toml)
    {
        var routes = new List<RelayRoute>();
        string? name = null;
        foreach (var line in toml.Split('\n'))
        {
            if (Header().Match(line) is { Success: true } h) { name = h.Groups[1].Value; routes.Add(new RelayRoute(name, [])); continue; }
            if (line.TrimStart().StartsWith('[')) { name = null; continue; } // another table
            if (name is not null && ChainLine().Match(line) is { Success: true } c)
                routes[^1] = routes[^1] with { Chain = Quoted().Matches(c.Groups[1].Value).Select(m => m.Groups[1].Value).ToList() };
        }
        return routes;
    }

    /// <summary>Relay's routes from its folder (relay.toml, then routes.toml; a name in both keeps the first). Empty
    /// when Relay isn't installed or its files can't be read.</summary>
    public static IReadOnlyList<RelayRoute> Read(string relayDir)
    {
        var all = new List<RelayRoute>();
        foreach (var file in new[] { "relay.toml", "routes.toml" })
        {
            try
            {
                var path = Path.Combine(relayDir, file);
                if (File.Exists(path)) all.AddRange(Parse(File.ReadAllText(path)));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return all.DistinctBy(r => r.Name).ToList();
    }

    /// <summary>Where Relay keeps its config on this PC.</summary>
    public static string DefaultDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Relay");
}
