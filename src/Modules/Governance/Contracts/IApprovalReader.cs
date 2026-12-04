using AI.SQG.SharedKernel;

namespace AI.SQG.Governance.Contracts;

public sealed record FinalReleaseEvidence(Guid DecisionId, ReviewScope Scope, string Digest,
    DateTimeOffset DecidedAt, DateTimeOffset? EarliestRiskExpiry);
public interface IApprovalReader
{
    // Must revalidate persisted scope, current policy, revocation and trusted identity; never accept a client receipt.
    Task<ApprovalReceipt?> FindAsync(ProjectId projectId, ApprovalPurpose purpose, Guid targetId,
        string snapshotDigest, CancellationToken cancellationToken);
}
public interface IFinalReleaseEvidenceReader
{
    // Read-only evidence for the existing release process, not a deployment API.
    Task<FinalReleaseEvidence?> FindEffectiveAsync(ProjectId projectId, Guid decisionId,
        ReviewScope requestedScope, DateTimeOffset at, CancellationToken cancellationToken);
}
