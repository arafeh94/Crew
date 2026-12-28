using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Updates;

namespace Crew.Core.Tests;

public class RelaySetupTests
{
    private static RelayProviderModels P(string name, string? standard, params string[] models) =>
        new(name, standard, models.Select(m => new RelayModel(m, m.EndsWith("-free"), "")).ToList(), null);

    [Fact]
    public void Signed_in_AIs_are_found_Claude_first_and_once()
    {
        var found = RelaySetup.Found(
            [P("codex", null, "gpt-a", "gpt-b"), P("claude-work", "sonnet", "sonnet"), P("claude", "sonnet", "sonnet"), P("qwen", null, "coder")],
            new Dictionary<string, string> { ["codex"] = "signed_in", ["claude-work"] = "signed_in", ["claude"] = "signed_in", ["qwen"] = "signed_out" });
        Assert.Equal([new ModelRef("claude", "sonnet"), new ModelRef("codex", "gpt-a")], found.Select(f => f.Model));
        Assert.Equal("Claude and Codex", RelaySetup.List(found));
    }

    [Fact]
    public void A_signed_out_main_account_leaves_the_other_Claude()
    {
        var found = RelaySetup.Found([P("claude", "sonnet"), P("claude-work", "sonnet")],
            new Dictionary<string, string> { ["claude"] = "signed_out", ["claude-work"] = "signed_in" });
        Assert.Equal("claude-work", Assert.Single(found).Model.Provider);
    }

    [Fact]
    public void Without_a_sign_in_only_the_free_model_that_keeps_nothing_counts()
    {
        var none = new Dictionary<string, string> { ["opencode"] = "not_applicable" };
        Assert.Equal(RelaySetup.Free, Assert.Single(RelaySetup.Found([P("opencode", null, "opencode/big-pickle", RelaySetup.Free.Model!)], none)).Model);
        Assert.Empty(RelaySetup.Found([P("opencode", "opencode/big-pickle", "opencode/big-pickle")], none));
        Assert.Empty(RelaySetup.Found([P("claude", "sonnet", "sonnet")], new Dictionary<string, string> { ["claude"] = "unknown" }));
    }

    private static (string Json, string Key) Store(Func<string, string>? change = null, string? otherText = null)
    {
        using var rsa = RSA.Create(2048);
        using var cert = new CertificateRequest("CN=Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.Now, DateTimeOffset.Now.AddDays(1));
        var text = "myapps-release 2\npackage=com.arafeh.relay\nplatform=windows\nversionCode=5001\nsha256=ab12\ninstall=setup\npath=LocalAppData/Relay/app/Relay.exe\narguments=/silent\nuninstall=Relay\n";
        text = change?.Invoke(text) ?? text;
        var signature = Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        return (JsonSerializer.Serialize(new { apps = new[] { new { package = "com.arafeh.relay", releases = new[] { new { versionCode = 5001, versionName = "0.5.1", size = 7, file = "/files/r.exe", signed = otherText ?? text, signature } } } } }), cert.ExportCertificatePem());
    }

    [Fact]
    public void The_installer_is_what_the_store_signed()
    {
        var (json, key) = Store();
        Assert.Equal(new StoreSetup(new Version(0, 5, 1), "https://s/files/r.exe", "ab12", 7, "/silent"), MyAppsReleases.ParseSetup(json, "com.arafeh.relay", "https://s", key));
        Assert.Null(MyAppsReleases.ParseSetup(json, "com.arafeh.relay", "https://s", MyAppsReleases.StoreKey)); // someone else's key
        Assert.Null(MyAppsReleases.ParseSetup(json, "com.arafeh.crew", "https://s", key));
    }

    [Theory]
    [InlineData("package=com.arafeh.relay", "package=com.other")]
    [InlineData("versionCode=5001", "versionCode=5000")]
    [InlineData("install=setup", "install=copy")]
    public void A_signature_for_something_else_is_refused(string from, string to)
    {
        var (json, key) = Store(t => t.Replace(from, to));
        Assert.Null(MyAppsReleases.ParseSetup(json, "com.arafeh.relay", "https://s", key));
    }

    [Fact]
    public void A_changed_text_is_refused()
    {
        var (json, key) = Store(otherText: "myapps-release 2\npackage=com.arafeh.relay\nplatform=windows\nversionCode=5001\nsha256=evil\ninstall=setup\narguments=/silent\n");
        Assert.Null(MyAppsReleases.ParseSetup(json, "com.arafeh.relay", "https://s", key));
    }

    /// <summary>Runs a script as Outside does, without the task: what it says, line by line.</summary>
    private static async Task<List<string>> RunAsync(string body, Func<string, bool>? go = null, string? path = null)
    {
        var name = "crew-test-" + Guid.NewGuid().ToString("N");
        var file = Path.Combine(Path.GetTempPath(), name + ".ps1");
        await File.WriteAllTextAsync(file, RelaySetup.Script(body, name, name), new UTF8Encoding(true));
        var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{file}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        var said = new List<string>();
        using (pipe)
        {
            await pipe.WaitForConnectionAsync(new CancellationTokenSource(20000).Token);
            using var reader = new StreamReader(pipe);
            while (await reader.ReadLineAsync() is { } line)
            {
                said.Add(line);
                if (go?.Invoke(line) == false) break;
            }
        }
        await p.WaitForExitAsync(new CancellationTokenSource(20000).Token);
        Assert.False(File.Exists(file)); // it deletes itself
        return said;
    }

    [Fact]
    public async Task Connecting_hands_over_the_key_and_a_failure_says_why()
    {
        var root = Directory.CreateTempSubdirectory("crew relay ").FullName;
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        await File.WriteAllTextAsync(Path.Combine(root, "bin", "relay.cmd"), "@echo off\r\necho rk_%1_%2_%3\r\necho (shown once) 1>&2\r\n");
        Assert.Equal(["key rk_key_add_crew", "ok"], await RunAsync(RelaySetup.Connect(root, "crew", start: false)));
        Assert.Equal(["key rk_key_add_crew", "ok"], (await RunAsync(RelaySetup.Connect(root, "crew", start: true))).Where(l => l != "wait"));

        Directory.CreateDirectory(Path.Combine(root, "logs"));
        await File.WriteAllTextAsync(Path.Combine(root, "logs", "setup.log"), "2026-12-28 0.5.1 [1] stopped: The disk is full.\r\n");
        var setup = Path.Combine(root, "setup.cmd");
        await File.WriteAllTextAsync(setup, "@exit /b 1\r\n");
        Assert.Equal("failed The disk is full.", (await RunAsync(RelaySetup.Install(setup, "/silent", root))).Last());
        await File.WriteAllTextAsync(setup, "@if not \"%1\"==\"/silent\" exit /b 1\r\n");
        Assert.Equal("ok", (await RunAsync(RelaySetup.Install(setup, "/silent", root))).Last());
        Directory.Delete(root, true);
    }

    /// <summary>With stand-ins on a PATH of the test's own: a winget that "installs" the program, which signs in with the words Crew uses.</summary>
    [Theory]
    [InlineData(AiHelp.Claude, "claude", "auth login", "Anthropic.ClaudeCode", 0, "ok")]
    [InlineData(AiHelp.Claude, "claude", "auth login", "Anthropic.ClaudeCode", 1, "failed The sign-in to Claude was not finished.")]
    [InlineData(AiHelp.Free, "opencode", null, "Anomaly.OpenCode", 0, "ok")]
    public async Task An_AI_is_installed_when_it_is_missing_then_signed_in(AiHelp ai, string cli, string? login, string id, int code, string end)
    {
        var dir = Directory.CreateTempSubdirectory("crew-ai-").FullName;
        await File.WriteAllTextAsync(Path.Combine(dir, "made.txt"), $"@echo %*>>\"{dir}\\login.txt\"\r\n@exit /b {code}\r\n");
        await File.WriteAllTextAsync(Path.Combine(dir, "winget.cmd"), $"@echo %*>>\"{dir}\\winget.txt\"\r\n@copy /y \"{dir}\\made.txt\" \"{dir}\\{cli}.cmd\" >nul\r\n");
        var body = $"function Update-Path {{ $env:Path = '{dir}' }}\n" + RelaySetup.Get(ai);
        var first = (await RunAsync(body)).Where(l => l != "wait").ToList();
        Assert.Equal(login is null ? ["installing", end] : ["installing", "signin", end], first);
        Assert.Contains($"install --id {id} --exact", await File.ReadAllTextAsync(Path.Combine(dir, "winget.txt")));
        if (login is not null) Assert.Equal(login, (await File.ReadAllTextAsync(Path.Combine(dir, "login.txt"))).Trim());
        // Now it is there: nothing is installed again.
        Assert.DoesNotContain("installing", await RunAsync(body));
        Assert.Single(await File.ReadAllLinesAsync(Path.Combine(dir, "winget.txt")));
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task An_install_that_brings_nothing_is_said()
    {
        var dir = Directory.CreateTempSubdirectory("crew-ai-").FullName;
        var body = $"function Update-Path {{ $env:Path = '{dir}' }}\n" + RelaySetup.Get(AiHelp.Claude);
        Assert.StartsWith("failed Windows' App Installer is missing.", (await RunAsync(body)).Last());
        await File.WriteAllTextAsync(Path.Combine(dir, "winget.cmd"), "@exit /b 1\r\n");
        Assert.Equal("failed Claude could not be installed.", (await RunAsync(body)).Last());
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task Cancel_ends_what_was_started()
    {
        var mark = "crew-cancel-" + Guid.NewGuid().ToString("N");
        var file = Path.Combine(Path.GetTempPath(), mark + ".cmd");
        await File.WriteAllTextAsync(file, "@ping -n 60 127.0.0.1 >nul\r\n@echo late> \"%~dpn0.late\"\r\n");
        var timer = Stopwatch.StartNew();
        await RunAsync($"$null = Wait-App '{file}' 'x' 100", go: line => line != "wait");
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(20));
        Assert.False(File.Exists(Path.ChangeExtension(file, ".late")));
        File.Delete(file);
    }
}
