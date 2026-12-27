#if CREW_TEST
using System.Text.Json;
using Crew.Core.Phone;

namespace Crew.App.Services;

/// <summary>
/// Only in the test copy: an account that is a folder on this PC instead of My Apps, so a check needs no sign-in and no
/// network. What Crew saves is in out\&lt;id&gt;.json; a file put in in\ (a phone's or a request's record) is received and taken away.
/// </summary>
internal sealed class TestPhoneCloud(string folder) : IPhoneCloud
{
    private Timer? _timer;
    private string Signed => Path.Combine(folder, "signed-in");
    private string In => Path.Combine(folder, "in");
    private string Out => Path.Combine(folder, "out");

    public bool IsSignedIn => File.Exists(Signed);
    public string? Name => "Test";
    public string? Email => IsSignedIn ? "test@example.com" : null;
    public PhoneCloudStatus Status => IsSignedIn ? PhoneCloudStatus.UpToDate : PhoneCloudStatus.SignedOut;
    public int MaxItemBytes => 512 * 1024;
    public int NotSent => 0;
    public bool HasMyApps => true;

    public void Start()
    {
        Directory.CreateDirectory(In);
        Directory.CreateDirectory(Out);
        _timer ??= new Timer(_ => Look(), null, 200, 200);
    }

    private void Look()
    {
        lock (In)
            foreach (var file in Directory.GetFiles(In, "*.json"))
                try
                {
                    var text = File.ReadAllText(file);
                    using (JsonDocument.Parse(text)) { }
                    File.Delete(file);
                    Changed?.Invoke([new(Path.GetFileNameWithoutExtension(file), text)]);
                }
                catch (Exception ex) when (ex is IOException or JsonException) { }
    }

    public void Save(IReadOnlyList<PhoneChange> changes)
    {
        Directory.CreateDirectory(Out);
        foreach (var c in changes)
            if (c.Text is null) File.Delete(Path.Combine(Out, c.Id + ".json"));
            else File.WriteAllText(Path.Combine(Out, c.Id + ".json"), c.Text);
    }

    public void ReceiveEverything() { }
    public Task SignInAsync(CancellationToken ct) { Directory.CreateDirectory(folder); File.WriteAllText(Signed, ""); return Task.CompletedTask; }
    public Task SignOutAsync() { Directory.Delete(folder, recursive: true); return Task.CompletedTask; }
    public Task OpenMyAppsAsync() => Task.CompletedTask;
    public void Dispose() => _timer?.Dispose();

    public event Action<IReadOnlyList<PhoneChange>>? Changed;
    public event Action? SendEverything { add { } remove { } }
    public event Action? SignedOut { add { } remove { } }
    public event Action? StatusChanged { add { } remove { } }
}
#endif
