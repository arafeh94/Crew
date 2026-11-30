using System.Text.Json;

namespace Crew.Core.Ai;

public record RelayModel(string Model, bool Free, string Source);

public record RelayProviderModels(string Provider, string? Default, IReadOnlyList<RelayModel> Models, string? Error);

public record AskRequest(string Prompt, string? Route, string? Provider, string? Model, string Mode, JsonElement? Schema);

public record AskResult(string? Answer, JsonElement? Json, string? Provider, string? Model, string? Error, long DurationMs);

public interface IRelay
{
    Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct);
    Task<AskResult> AskAsync(AskRequest r, CancellationToken ct);
}
