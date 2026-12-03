using Crew.Core.Changes;
using Crew.Core.Polling;
using Crew.Core.State;

namespace Crew.App.Services;

/// <summary>Polls Jira on a timer, raises toasts and runs the daily brief.</summary>
public sealed class PollLoop
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _one = new(1, 1);
    private bool _authToastShown;

    public void Start() => _ = Task.Run(RunAsync);

    public void Stop() => _cts.Cancel();

    /// <summary>Runs one poll now (skipped if one is already running).</summary>
    public async Task TickAsync()
    {
        if (!await _one.WaitAsync(0)) return;
        try
        {
            var r = await _host.PollAsync(_cts.Token);
            if (r is null) return;
            Notify(r);
            if (r.Ok) await MaybeDailyBriefAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("poll failed: " + ex);
        }
        finally { _one.Release(); }
    }

    private async Task RunAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            await TickAsync();
            try { await Task.Delay(TimeSpan.FromSeconds(_host.Settings.EffectivePollSeconds), _cts.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Notify(PollResult r)
    {
        if (!r.Ok)
        {
            if (r.AuthError && !_authToastShown)
            {
                _authToastShown = true;
                Toasts.ShowText("Jira rejected the token — open Settings", "Crew can't read Jira until the token is fixed.", opensSettings: true);
            }
            return;
        }
        _authToastShown = false;
        if (r.Batch)
        {
            // One Windows toast, but each change in the Inbox; clicking the toast marks them all read.
            Toasts.ShowBatch(r.ToToast.Select(Toasts.Keep).ToList());
        }
        else foreach (var e in r.ToToast) Toasts.Show(e, _host.Settings);
    }

    private async Task MaybeDailyBriefAsync()
    {
        var s = _host.Settings;
        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        if (!s.DailyBrief || TimeOnly.FromDateTime(now) < s.DailyBriefAt || _host.State.LastDailyBrief() == today) return;

        _host.State.SetLastDailyBrief(today); // once per day even if the AI is down
        var outcome = await _host.GenerateBriefAsync(_cts.Token);
        if (outcome.Brief is { Cards.Count: > 0 } b)
            Toasts.ShowText(b.Cards.Count == 1 ? "1 thing needs you" : $"{b.Cards.Count} things need you", b.Headline);
    }
}
