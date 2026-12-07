using Crew.Core.Ai;

namespace Crew.Core.Tests;

public class RelayRoutesTests
{
    [Fact]
    public void Parse_reads_each_route_and_its_chain()
    {
        var routes = RelayRoutes.Parse("""
            # Named fallback chains
            [route.quick]
            chain = ["opencode:opencode/*-free", "claude:claude-haiku-5-5"]

            [route.code] # coding
            chain = ["claude:claude-opus-5-5", "deepcode"]

            [providers.claude]
            chain = ["not a route"]
            """.Replace("\r\n", "\n"));

        Assert.Equal(["quick", "code"], routes.Select(r => r.Name));
        Assert.Equal(["opencode:opencode/*-free", "claude:claude-haiku-5-5"], routes[0].Chain);
        Assert.Equal(["claude:claude-opus-5-5", "deepcode"], routes[1].Chain);
    }

    [Fact]
    public void Read_joins_relay_and_routes_files_and_is_empty_without_relay()
    {
        var dir = Path.Combine(Path.GetTempPath(), "crew-relay-" + Guid.NewGuid().ToString("N"));
        Assert.Empty(RelayRoutes.Read(dir));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "relay.toml"), "default_route = \"quick\"\r\n[route.quick]\r\nchain = [\"a\"]\r\n");
            File.WriteAllText(Path.Combine(dir, "routes.toml"), "[route.quick]\nchain = [\"b\"]\n[route.code]\nchain = [\"c\"]\n");
            var routes = RelayRoutes.Read(dir);
            Assert.Equal(["quick", "code"], routes.Select(r => r.Name));
            Assert.Equal(["a"], routes[0].Chain);
        }
        finally { Directory.Delete(dir, true); }
    }
}
