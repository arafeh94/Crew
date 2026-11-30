using Crew.Core.Ai;

namespace Crew.Core.Tests.Fakes;

public class FakeRelay : IRelay
{
    public List<AskRequest> Requests { get; } = [];
    public Queue<AskResult> Results { get; } = new();
    public List<RelayProviderModels> Models { get; } = [];

    public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RelayProviderModels>>(Models);

    public Task<AskResult> AskAsync(AskRequest r, CancellationToken ct)
    {
        Requests.Add(r);
        return Task.FromResult(Results.Dequeue());
    }
}
