using System.Collections.Immutable;
using AI.SQG.SharedKernel;

namespace AI.SQG.Design.Contracts;

public sealed record ApprovedDesignBaseline(Guid BaselineId, Guid IntakeId, ReviewScope Scope, ApprovalReceipt Approval);
public sealed record IntakeDraftReference(ProjectId ProjectId, Guid IntakeId, string Status);
public sealed record DesignArtifactSummary(Guid ArtifactId, int Version, string Kind, string Origin,
    string AuthorSubject, string ConfirmationStatus, string? ConfirmedBy, ArtifactLocation Location, string Digest, Guid? PreviousArtifactId);
public sealed record ModuleProposalSummary(Guid ProposalId, string Responsibility, string InterfaceContract,
    string ChangeReason, string ReusePotential, string NoSplitRationale, ModuleClassification ProposedClassification);
public sealed record DesignDraftSnapshot(ProjectId ProjectId, Guid IntakeId, Guid VersionId,
    ImmutableArray<DesignArtifactSummary> Artifacts, ImmutableArray<ModuleProposalSummary> Proposals, string Digest);
public interface IRequirementIntakeDrafts
{
    // Submitter identity comes from the server's verified principal; no repository or diagram is required.
    Task<IntakeDraftReference> StartAsync(ProjectId projectId, string requirementText, CancellationToken cancellationToken);
}
public interface IDesignBaselineReader
{
    // Only trusted server implementations may return an issued receipt; incoming client DTOs are never proof.
    Task<ApprovedDesignBaseline?> FindApprovedAsync(ProjectId projectId, Guid baselineId, CancellationToken cancellationToken);
}
