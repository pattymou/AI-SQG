using System.Collections.Immutable;
using AI.SQG.SharedKernel;

namespace AI.SQG.Reviews.Contracts;

public sealed record ReviewSnapshot(Guid ReviewRunId, Guid ReviewCaseId, GateType Gate, ReviewScope Scope,
    int Version, Guid? PreviousRunId, Guid? PrerequisiteApprovalId, ImmutableArray<Guid> RuleVersionIds,
    string ToolManifestDigest, string Digest, bool HasUnverifiedFindings);
public sealed record ConformanceDifferenceSummary(Guid DifferenceId, string DesignElement, string ActualBehavior,
    bool IsMajor, string Reason, ImmutableArray<Guid> EvidenceIds);
public sealed record DesignConformanceSnapshot(Guid ConformanceId, Guid ReviewRunId, ReviewScope Scope,
    ImmutableArray<ConformanceDifferenceSummary> Differences, Guid? DesignChangeRequestId);
public interface IReviewSnapshotReader
{
    Task<ReviewSnapshot?> FindAsync(ProjectId projectId, Guid runId, CancellationToken cancellationToken);
    Task<DesignConformanceSnapshot?> FindConformanceAsync(ProjectId projectId, Guid runId, CancellationToken cancellationToken);
}
