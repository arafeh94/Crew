using System.Text.Json;

namespace Crew.Core.Ai;

public record RelayModel(string Model, bool Free, string Source);

public record RelayProviderModels(string Provider, string? Default, IReadOnlyList<RelayModel> Models, string? Error);

/// <param name="Attachments">Images or files on this PC handed to the model.</param>
/// <param name="Cwd">The model's working folder (Relay's default: an empty scratch folder).</param>
public record AskRequest(string Prompt, string? Route, string? Provider, string? Model, string Mode, JsonElement? Schema,
    IReadOnlyList<string>? Attachments = null, string? Cwd = null);

public record AskResult(string? Answer, JsonElement? Json, string? Provider, string? Model, string? Error, long DurationMs);

public interface IRelay
{
    Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct);
    Task<AskResult> AskAsync(AskRequest r, CancellationToken ct);
}
