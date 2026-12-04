using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

[assembly: InternalsVisibleTo("AI.SQG.Governance.Domain")]

namespace AI.SQG.SharedKernel;

public readonly record struct ProjectId(Guid Value);
public enum GateType { Gate1, Gate2, Gate3 }
public enum ReviewState { EngineerConfirmed, Developing, Draft, InAnalysis, PendingConfirmation, AwaitingHuman, ChangesRequested, Approved, Rejected, Cancelled }
public enum ModuleClassification { Internal, SharedCandidate, Shared }
public enum SearchCoverage { NotSearched, Completed, AccessDenied, Failed }
public enum Severity { Informational, Low, Medium, High, Critical }
public enum Certainty { Verified, Inferred, InsufficientInformation }
public enum HumanDecision { Approved, ChangesRequested, Rejected }
public enum RunStatus { Running, Completed, Failed, Cancelled }
public enum AcceptanceOutcome { Pending, Accepted, ChangesRequested }
public enum ApprovalPurpose { DesignBaseline, Gate2, Gate3, ModulePromotion, RiskAcceptance, FinalRelease }

public static class Contract
{
    public static Guid Id(Guid value) => value != Guid.Empty ? value : throw new ArgumentException("An identifier is required.");
    public static ProjectId Project(ProjectId value) { Id(value.Value); return value; }
    public static string Text(string value) => !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("Text is required.");
    public static int Version(int value) => value > 0 ? value : throw new ArgumentException("A positive version is required.");
    public static string Digest(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit)
        ? value.ToLowerInvariant() : throw new ArgumentException("A SHA-256 digest is required.");
    public static T Defined<T>(T value) where T : struct, Enum => Enum.IsDefined(value) ? value : throw new ArgumentException("Unknown enum value.");
    // Arrays give an unambiguous ordered UTF-8 representation. Callers explicitly sort unordered identifiers.
    public static string Hash(params string[] values) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));
}

public sealed record CommitId
{
    public string Value { get; }
    public CommitId(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length is not (40 or 64) || !value.All(Uri.IsHexDigit))
            throw new ArgumentException("A complete 40 or 64 character hexadecimal commit is required.", nameof(value));
        Value = value.ToLowerInvariant();
    }
}
public sealed record SourceRevision
{
    public Guid RevisionId { get; }
    public Guid RepositoryId { get; }
    public CommitId Commit { get; }
    public SourceRevision(Guid revisionId, Guid repositoryId, CommitId commit)
    { RevisionId = Contract.Id(revisionId); RepositoryId = Contract.Id(repositoryId); Commit = commit ?? throw new ArgumentNullException(nameof(commit)); }
}
public sealed record ReviewScope
{
    public ProjectId ProjectId { get; }
    public Guid DesignVersionId { get; }
    public Guid DesignBaselineId { get; }
    public string DesignDigest { get; }
    public SourceRevision? Source { get; }
    public ReviewScope(ProjectId projectId, Guid designVersionId, Guid designBaselineId, string designDigest, SourceRevision? source = null)
    { ProjectId = Contract.Project(projectId); DesignVersionId = Contract.Id(designVersionId); DesignBaselineId = Contract.Id(designBaselineId); DesignDigest = Contract.Digest(designDigest); Source = source; }
    public bool SameDesign(ReviewScope other) => ProjectId == other.ProjectId && DesignVersionId == other.DesignVersionId &&
        DesignBaselineId == other.DesignBaselineId && DesignDigest == other.DesignDigest;
    public bool SameSource(ReviewScope other) => SameDesign(other) && Source is not null && Source == other.Source;
    public void RequireCode() { if (Source is null) throw new ArgumentException("A fixed source revision is required."); }
    public string Digest => Contract.Hash(ProjectId.Value.ToString(), DesignVersionId.ToString(), DesignBaselineId.ToString(),
        DesignDigest, Source?.RevisionId.ToString() ?? "", Source?.RepositoryId.ToString() ?? "", Source?.Commit.Value ?? "");
}
// In-process receipt, not a client DTO or a transferable identity credential.
// Only Governance.Domain can construct it; only an approved server composition may supply its authority port.
public sealed class ApprovalReceipt
{
    public Guid ApprovalId { get; }
    public ApprovalPurpose Purpose { get; }
    public Guid TargetId { get; }
    public ReviewScope Scope { get; }
    public string SnapshotDigest { get; }
    public string SubjectId { get; }
    public DateTimeOffset ApprovedAt { get; }
    public ImmutableArray<Guid> PrerequisiteApprovalIds { get; }
    internal ApprovalReceipt(Guid id, ApprovalPurpose purpose, Guid targetId, ReviewScope scope, string digest,
        string subject, DateTimeOffset at, ImmutableArray<Guid> prerequisites)
    { ApprovalId = id; Purpose = purpose; TargetId = targetId; Scope = scope; SnapshotDigest = digest; SubjectId = subject; ApprovedAt = at; PrerequisiteApprovalIds = prerequisites; }
    public void Require(ApprovalPurpose purpose, Guid targetId, ReviewScope scope, string digest, bool sourceBound = false)
    {
        if (Purpose != purpose || TargetId != targetId || SnapshotDigest != Contract.Digest(digest) ||
            !(sourceBound ? Scope.SameSource(scope) : Scope.SameDesign(scope)))
            throw new InvalidOperationException("Approval does not cover this purpose, target, design or source snapshot.");
    }
}
public sealed record ArtifactLocation
{
    public string StoreId { get; }
    public string ObjectKey { get; }
    public ArtifactLocation(string storeId, string objectKey)
    {
        StoreId = Contract.Text(storeId); ObjectKey = Contract.Text(objectKey);
        if (StoreId.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') ||
            ObjectKey.StartsWith('/') || ObjectKey.Any(c => char.IsControl(c) || c is '\\' or ':' or '%' or '?' or '#') ||
            ObjectKey.Split('/').Any(s => s is "" or "." or ".."))
            throw new ArgumentException("Use an approved store identifier and a relative controlled object key.");
    }
}
