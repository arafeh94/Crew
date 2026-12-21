using System.Globalization;
using System.Text.RegularExpressions;
using Crew.Core.State;

namespace Crew.Core.Ai;

/// <summary>A model to try, in the lead's order. Provider null = the Auto route.</summary>
public record ModelRef(string? Provider, string? Model)
{
    public bool IsAuto => Provider is null;
    public string Id => IsAuto ? "auto" : $"{Provider}/{Model}";
    public override string ToString() => IsAuto ? "Auto (free → laptop Ollama)" : $"{Provider} / {Model}";
}

/// <summary>Why a model call failed, and what to do about it.</summary>
public enum FailureKind
{
    /// <summary>Network, Relay down, bad answer: just try the next model.</summary>
    Transient,
    /// <summary>Rate limit / quota / usage limit: lock until it resets.</summary>
    Limited,
    /// <summary>Took too long: rest it briefly.</summary>
    Slow,
    /// <summary>Model missing, unsupported or not authorised: stop using it until re-enabled.</summary>
    Broken,
}

public record ModelState(string ModelId, string State, DateTimeOffset? Until, string Reason, DateTimeOffset At)
{
    public bool Disabled => State == "disabled";
}

public interface IModelHealth
{
    /// <summary>False while the model is locked (cool-down) or disabled; reason says why.</summary>
    bool IsAvailable(ModelRef m, DateTimeOffset now, out string? reason);

    /// <summary>Records a failed call; may lock or disable the model and raise a notification.</summary>
    void ReportFailure(ModelRef m, string error, DateTimeOffset now);
}

public static partial class Failures
{
    public static readonly TimeSpan DefaultLimitLock = TimeSpan.FromHours(1);
    public static readonly TimeSpan SlowRest = TimeSpan.FromMinutes(15);

    public static FailureKind Classify(string error)
    {
        var e = error.ToLowerInvariant();
        if (e.Contains("took more than") || e.Contains("timed out") || e.Contains("timeout")) return FailureKind.Slow;
        if (Limit().IsMatch(e)) return FailureKind.Limited;
        // The provider couldn't be started or reached, which says nothing about the model: "command not found: claude" is
        // also what Relay says during the seconds Claude Code takes to update itself.
        if (e.Contains("provider_unreachable")) return FailureKind.Transient;
        if (Broken().IsMatch(e)) return FailureKind.Broken;
        return FailureKind.Transient;
    }

    /// <summary>How long a limited model stays locked: the wait the error states, else 1 hour (capped at 7 days).</summary>
    public static TimeSpan LockFor(string error, DateTimeOffset now)
    {
        var m = Wait().Match(error);
        if (m.Success)
        {
            var n = double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
            var unit = m.Groups["u"].Value.ToLowerInvariant();
            var span = unit[0] switch
            {
                'd' => TimeSpan.FromDays(n),
                'h' => TimeSpan.FromHours(n),
                'm' when !unit.StartsWith("ms") => TimeSpan.FromMinutes(n),
                _ => TimeSpan.FromSeconds(unit.StartsWith("ms") ? n / 1000 : n),
            };
            return span < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : span > TimeSpan.FromDays(7) ? TimeSpan.FromDays(7) : span;
        }
        var at = ResetAt().Match(error);
        if (at.Success && DateTimeOffset.TryParse(at.Groups["t"].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when) && when > now)
            return when - now > TimeSpan.FromDays(7) ? TimeSpan.FromDays(7) : when - now;
        return DefaultLimitLock;
    }

    [GeneratedRegex(@"rate.?limit|\b429\b|quota|usage limit|limit reached|too many requests|exhausted|insufficient credit|credits|billing|(limit|quota|usage)[^.\n]{0,60}\bresets?\b|\bresets (at|in|on)\b|try again (in|after|later)|overloaded")]
    private static partial Regex Limit();

    [GeneratedRegex(@"not found|\b404\b|unknown model|no such model|model .*(does not exist|unavailable|not available|not supported)|unsupported|invalid model|unauthori[sz]ed|\b401\b|\b403\b|forbidden|invalid api key|not configured|provider .*not found|no provider|no_readonly_mode|read-?only mode")]
    private static partial Regex Broken();

    /// <summary>The error in words a lead understands, where Relay's code alone says little.</summary>
    public static string Explain(string error) =>
        error.Contains("no_readonly_mode", StringComparison.OrdinalIgnoreCase)
            ? $"this provider can't answer in read-only mode, which Crew always asks for ({error.Trim()})"
            : error;

    [GeneratedRegex(@"(?:in|after|retry[- ]after:?|wait)\s*(?<n>\d+(?:\.\d+)?)\s*(?<u>ms|milliseconds?|s|sec(?:ond)?s?|m|min(?:ute)?s?|h|hours?|hrs?|d|days?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Wait();

    [GeneratedRegex(@"(?:resets?|available|try again)\s+(?:at|on)\s+(?<t>\d{4}-\d{2}-\d{2}[T ][\d:.]+(?:Z|[+-]\d{2}:?\d{2})?)", RegexOptions.IgnoreCase)]
    private static partial Regex ResetAt();
}

/// <summary>Model health kept in Crew's state; notifies the lead when a model is locked or disabled.</summary>
public class ModelHealth(StateStore state, Action<string, string, string?>? notify = null) : IModelHealth
{
    public bool IsAvailable(ModelRef m, DateTimeOffset now, out string? reason)
    {
        reason = null;
        if (state.GetModelState(m.Id) is not { } s) return true;
        if (s.Disabled) { reason = $"disabled: {s.Reason}"; return false; }
        if (s.Until is { } until && until > now) { reason = $"locked until {until.ToLocalTime():ddd HH:mm}: {s.Reason}"; return false; }
        return true;
    }

    public void ReportFailure(ModelRef m, string error, DateTimeOffset now)
    {
        error = Failures.Explain(error);
        var reason = error.Length > 300 ? error[..300] + "…" : error;
        switch (Failures.Classify(error))
        {
            case FailureKind.Broken:
                state.SetModelState(new ModelState(m.Id, "disabled", null, reason, now));
                notify?.Invoke($"{m} stopped", $"Crew won't use it again until you re-enable it in Settings → Relay. Reason: {reason}", m.Id);
                break;
            case FailureKind.Limited:
                var until = now + Failures.LockFor(error, now);
                state.SetModelState(new ModelState(m.Id, "cooldown", until, reason, now));
                notify?.Invoke($"{m} paused until {until.ToLocalTime():ddd HH:mm}", $"It hit a limit; Crew uses the next model meanwhile. Reason: {reason}", m.Id);
                break;
            case FailureKind.Slow:
                state.SetModelState(new ModelState(m.Id, "cooldown", now + Failures.SlowRest, reason, now));
                break;
        }
    }
}

/// <summary>The jobs Settings → Models gives a model each; <see cref="Default"/> is everything else (Relay's default).</summary>
public enum AiJob { Default, Git, Vision, Conflict, Review, Report, Grammar }
