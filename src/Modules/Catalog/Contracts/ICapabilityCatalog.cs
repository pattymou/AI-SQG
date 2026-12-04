using System.Collections.Immutable;
using AI.SQG.SharedKernel;

namespace AI.SQG.Catalog.Contracts;

public sealed record CapabilitySummary(ProjectId ProjectId, Guid CapabilityId, string Name, string Version, string ContractDigest);
public sealed record RequestedRepository(ProjectId ProjectId, Guid RepositoryId);
public sealed record SearchScopeAudit(ProjectId ProjectId, Guid RepositoryId, string Authorization,
    string Outcome, string? IndexVersion, string Freshness, DateTimeOffset? IndexedAt, string? FailureCode);
public sealed record CapabilitySearchResult(Guid SearchId, string SchemaVersion, SearchCoverage Coverage,
    string Conclusion, ImmutableArray<CapabilitySummary> Matches, ImmutableArray<SearchScopeAudit> Scope, DateTimeOffset SearchedAt);
public sealed record CapabilityComparisonRequest(ProjectId ProjectId, ImmutableArray<RequestedRepository> Sources, string RequirementDigest);
public sealed record CapabilityComparisonResult(Guid ComparisonId, Guid SearchId, ArtifactLocation EvidenceLocation, string Digest);
public interface ICapabilityCatalog
{
    Task<CapabilitySearchResult> SearchAsync(ProjectId requestingProject, string query,
        ImmutableArray<RequestedRepository> requestedSources, CancellationToken cancellationToken);
    Task<CapabilityComparisonResult> CompareAsync(CapabilityComparisonRequest request, CancellationToken cancellationToken);
}
