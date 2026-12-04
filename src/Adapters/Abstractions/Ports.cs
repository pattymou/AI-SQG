using System.Collections.Immutable;
using AI.SQG.SharedKernel;

namespace AI.SQG.Adapters.Abstractions;

public enum AdapterStatus { Disabled, Failed, Completed }
public sealed record AdapterArtifact(ArtifactLocation Location, string MediaType, string PayloadSchemaVersion, string Digest);
public sealed class AdapterResult
{
    public string SchemaVersion => "1.0";
    public Guid CorrelationId { get; }
    public AdapterStatus Status { get; }
    public string SourceIdentifier { get; }
    public string ToolName { get; }
    public string ToolVersion { get; }
    public string InputDigest { get; }
    public string? OutputDigest { get; }
    public string Message { get; }
    public ImmutableArray<AdapterArtifact> Artifacts { get; }
    public AdapterResult(Guid correlationId, AdapterStatus status, string sourceIdentifier, string toolName, string toolVersion,
        string inputDigest, string? outputDigest, string message, IEnumerable<AdapterArtifact>? artifacts = null)
    {
        CorrelationId = Contract.Id(correlationId); Status = Contract.Defined(status); SourceIdentifier = Contract.Text(sourceIdentifier);
        ToolName = Contract.Text(toolName); ToolVersion = Contract.Text(toolVersion); InputDigest = Contract.Digest(inputDigest);
        OutputDigest = outputDigest is null ? null : Contract.Digest(outputDigest); Message = Contract.Text(message);
        Artifacts = (artifacts ?? []).ToImmutableArray();
        foreach (var artifact in Artifacts)
        { ArgumentNullException.ThrowIfNull(artifact.Location); Contract.Text(artifact.MediaType); Contract.Text(artifact.PayloadSchemaVersion); Contract.Digest(artifact.Digest); }
        if (status == AdapterStatus.Completed && (OutputDigest is null || Artifacts.IsEmpty))
            throw new ArgumentException("Completed results require a digest and controlled, versioned output artifacts.");
        if (status != AdapterStatus.Completed && (OutputDigest is not null || !Artifacts.IsEmpty))
            throw new ArgumentException("A disabled or failed tool cannot report successful output.");
    }
}
public sealed record AdviceRequest(ProjectId ProjectId, Guid CorrelationId, string SanitizedPrompt)
{
    public string InputDigest => Contract.Hash(ProjectId.Value.ToString(), SanitizedPrompt);
}
public sealed record GitSnapshotRequest(ProjectId ProjectId, Guid RepositoryId, CommitId Commit)
{
    public string InputDigest => Contract.Hash(ProjectId.Value.ToString(), RepositoryId.ToString(), Commit.Value);
}
public sealed record ToolExecutionRequest(ProjectId ProjectId, Guid RevisionId, Guid ApprovedExecutionProfileId)
{
    public string InputDigest => Contract.Hash(ProjectId.Value.ToString(), RevisionId.ToString(), ApprovedExecutionProfileId.ToString());
}
public interface IAiAdvisor { Task<AdapterResult> AdviseAsync(AdviceRequest request, CancellationToken cancellationToken); }
public interface IGitRevisionReader { Task<AdapterResult> ReadAsync(GitSnapshotRequest request, CancellationToken cancellationToken); }
public interface ITestRunner { Task<AdapterResult> RunAsync(ToolExecutionRequest request, CancellationToken cancellationToken); }
public interface ISecurityScanner { Task<AdapterResult> ScanAsync(ToolExecutionRequest request, CancellationToken cancellationToken); }
