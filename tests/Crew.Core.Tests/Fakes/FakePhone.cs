using System.Text;
using Crew.Core.Phone;

namespace Crew.Core.Tests.Fakes;

/// <summary>The account in My Apps, in memory: what was saved, and other devices' changes by hand.</summary>
internal sealed class FakePhoneCloud : IPhoneCloud
{
    public Dictionary<string, string> Items { get; } = [];
    public List<PhoneChange> Log { get; } = [];
    public bool Started, Disposed;
    public int Everything;
    public Exception? SignInFails;
    public bool IsSignedIn { get; set; } = true;
    public string? Name => "Sara";
    public string? Email => "sara@example.com";
    public PhoneCloudStatus Status => PhoneCloudStatus.UpToDate;
    public int MaxItemBytes { get; set; } = 512 * 1024;
    public int NotSent => 0;
    public bool HasMyApps => true;

    public void Start() => Started = true;

    public void Save(IReadOnlyList<PhoneChange> changes)
    {
        lock (Items)
            foreach (var c in changes)
            {
                if (c.Text is not null && Encoding.UTF8.GetByteCount(c.Text) > MaxItemBytes) throw new ArgumentException("Too big");
                Log.Add(c);
                if (c.Text is null) Items.Remove(c.Id);
                else Items[c.Id] = c.Text;
            }
    }

    public void ReceiveEverything() => Everything++;
    public Task SignInAsync(CancellationToken ct)
    {
        if (SignInFails is { } ex) return Task.FromException(ex);
        IsSignedIn = true;
        return Task.CompletedTask;
    }
    public Task SignOutAsync() { IsSignedIn = false; return Task.CompletedTask; }
    public Task OpenMyAppsAsync() => Task.CompletedTask;

    public event Action<IReadOnlyList<PhoneChange>>? Changed;
    public event Action? SendEverything;
    public event Action? SignedOut;
    public event Action? StatusChanged;

    public void Arrive(params PhoneChange[] changes) => Changed?.Invoke(changes);
    public void AskEverything() => SendEverything?.Invoke();
    public void Out() { IsSignedIn = false; SignedOut?.Invoke(); StatusChanged?.Invoke(); }

    public IReadOnlyList<PhoneRecord> Records(string type)
    {
        lock (Items) return [.. Items.Values.Select(PhoneRecord.Parse).OfType<PhoneRecord>().Where(r => r.Type == type)];
    }

    public void Dispose() => Disposed = true;
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("crew-phone-").FullName;
    public string At(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}
