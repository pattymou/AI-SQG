using AI.SQG.Adapters.Abstractions;

namespace AI.SQG.Adapters.Disabled;

public sealed class DisabledAdapters : IAiAdvisor, IGitRevisionReader, ITestRunner, ISecurityScanner
{
    private static Task<AdapterResult> Disabled(Guid correlation, string source, string tool, string inputDigest, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new AdapterResult(correlation, AdapterStatus.Disabled, source, tool, "not-configured",
            inputDigest, null, "No external provider or execution environment is approved."));
    }
    public Task<AdapterResult> AdviseAsync(AdviceRequest request, CancellationToken cancellationToken) =>
        Disabled(request.CorrelationId, request.ProjectId.Value.ToString(), "AI", request.InputDigest, cancellationToken);
    public Task<AdapterResult> ReadAsync(GitSnapshotRequest request, CancellationToken cancellationToken) =>
        Disabled(Guid.NewGuid(), request.RepositoryId + ":" + request.Commit.Value, "Git", request.InputDigest, cancellationToken);
    public Task<AdapterResult> RunAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Disabled(Guid.NewGuid(), request.RevisionId.ToString(), "Test", request.InputDigest, cancellationToken);
    public Task<AdapterResult> ScanAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Disabled(Guid.NewGuid(), request.RevisionId.ToString(), "Security", request.InputDigest, cancellationToken);
}
