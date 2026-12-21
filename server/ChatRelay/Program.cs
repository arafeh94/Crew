// The Crew chat relay: Microsoft Graph posts Teams chat change notifications here (a public HTTPS address), and each
// Crew keeps a WebSocket open to hear its own. See README.md.
var builder = WebApplication.CreateBuilder(args);
Crew.ChatRelay.RelayApp.Configure(builder);
var app = builder.Build();
Crew.ChatRelay.RelayApp.Map(app);
app.Run();

/// <summary>The entry point, named for tests.</summary>
public partial class Program;
