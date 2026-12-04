using System.Collections.Immutable;
using AI.SQG.SharedKernel;

namespace AI.SQG.Reviews.Domain;

public sealed record ReviewCase(ProjectId ProjectId, Guid Id, Guid IntakeId, GateType Gate, ReviewState State);
public sealed class ReviewRun
{
    private readonly object completionLock = new();
    public ProjectId ProjectId => Scope.ProjectId;
    public Guid Id { get; }
    public Guid ReviewCaseId { get; }
    public GateType Gate { get; }
    public ReviewScope Scope { get; }
    public int Version { get; }
    public Guid? PreviousRunId { get; }
    public Guid? PrerequisiteApprovalId { get; }
    public string? EngineerConfirmationDigest {get;}
    public ImmutableArray<Guid> RuleVersionIds { get; }
    public string ToolManifestDigest { get; }
    public DateTimeOffset StartedAt { get; }
    public RunStatus Status { get; private set; } = RunStatus.Running;
    public string? ResultDigest { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    private ReviewRun(Guid id, Guid caseId, GateType gate, ReviewScope scope, int version,
        ReviewRun? previous, ApprovalReceipt? prerequisite, IEnumerable<Guid> rules, string toolManifestDigest, DateTimeOffset at, EngineerDesignBasis? engineerBasis=null)
    {
        Id = Contract.Id(id); ReviewCaseId = Contract.Id(caseId); Gate = Contract.Defined(gate); Scope = scope;
        Version = Contract.Version(version); PreviousRunId = previous?.Id; PrerequisiteApprovalId = prerequisite?.ApprovalId;
        RuleVersionIds = rules.ToImmutableArray(); ToolManifestDigest = Contract.Digest(toolManifestDigest); StartedAt = at;
        if (RuleVersionIds.IsEmpty || RuleVersionIds.Any(x => x == Guid.Empty) || RuleVersionIds.Distinct().Count() != RuleVersionIds.Length)
            throw new ArgumentException("Exact, distinct rule versions must be selected.");
        if (previous is null ? version != 1 : previous.Status == RunStatus.Running || previous.ProjectId != ProjectId ||
            previous.ReviewCaseId != caseId || previous.Gate != gate || previous.Version + 1 != version ||
            previous.Id == id || previous.CompletedAt > at)
            throw new ArgumentException("A resubmission must follow a terminal run of the same project, case and Gate.");
        if (gate == GateType.Gate1)
        {
            if (scope.Source is not null || prerequisite is not null || engineerBasis is not null) throw new ArgumentException("Gate 1 is a design-only run.");
        }
        else if(gate==GateType.Gate2 && engineerBasis is not null)
        {
            scope.RequireCode();engineerBasis.Require(scope,at);
            if(prerequisite is not null)throw new InvalidOperationException("Engineer confirmation is not an approval prerequisite.");
            EngineerConfirmationDigest=engineerBasis.ConfirmationDigest;
        }
        else
        {
            if(engineerBasis is not null)throw new InvalidOperationException("Engineer basis is only a design input to Gate2.");
            scope.RequireCode();
            var expected = gate == GateType.Gate2 ? ApprovalPurpose.DesignBaseline : ApprovalPurpose.Gate2;
            if (prerequisite is null || prerequisite.Purpose != expected || prerequisite.ApprovedAt > at ||
                !prerequisite.Scope.SameDesign(scope) || (gate == GateType.Gate3 && !prerequisite.Scope.SameSource(scope)) ||
                (gate == GateType.Gate2 && (prerequisite.TargetId != scope.DesignBaselineId || prerequisite.SnapshotDigest != scope.DesignDigest)))
                throw new InvalidOperationException("A matching prior Gate approval is required for this fixed source and baseline.");
        }
    }
    public static ReviewRun Start(Guid id, Guid caseId, GateType gate, ReviewScope scope, int version,
        IEnumerable<Guid> ruleVersionIds, string toolManifestDigest, DateTimeOffset at, ApprovalReceipt? prerequisite = null, ReviewRun? previous = null,EngineerDesignBasis? engineerBasis=null)
        => new(id, caseId, gate, scope, version, previous, prerequisite, ruleVersionIds, toolManifestDigest, at,engineerBasis);
    public void Complete(string resultDigest, DateTimeOffset at) => Finish(RunStatus.Completed, resultDigest, at);
    public void Fail(string failureDigest, DateTimeOffset at) => Finish(RunStatus.Failed, failureDigest, at);
    public void Cancel(string reasonDigest, DateTimeOffset at) => Finish(RunStatus.Cancelled, reasonDigest, at);
    private void Finish(RunStatus status, string digest, DateTimeOffset at)
    {
        lock (completionLock)
        {
            if (Status != RunStatus.Running) throw new InvalidOperationException("Completed history cannot be overwritten.");
            if (at < StartedAt) throw new ArgumentException("Completion precedes start.");
            var verified = Contract.Digest(digest);
            ResultDigest = verified; CompletedAt = at; Status = status;
        }
    }
    private string LegacySnapshotDigest => Status != RunStatus.Completed ? throw new InvalidOperationException("Only completed results can be approved.") :
        Contract.Hash(new[] { Id.ToString(), ReviewCaseId.ToString(), Gate.ToString(), Scope.Digest,
            Version.ToString(System.Globalization.CultureInfo.InvariantCulture), PreviousRunId?.ToString() ?? "",
            PrerequisiteApprovalId?.ToString() ?? "", ToolManifestDigest, ResultDigest!, CompletedAt!.Value.ToUniversalTime().ToString("O") }
            .Concat(RuleVersionIds.Order().Select(x => x.ToString())).ToArray());
    public string SnapshotDigest=>EngineerConfirmationDigest is null?LegacySnapshotDigest:Contract.Hash(LegacySnapshotDigest,EngineerConfirmationDigest);
}
public sealed record ReviewRule(Guid Id, string Code, string Name);
public sealed record RuleVersion(Guid Id, Guid RuleId, int Version, string Content, string ContentDigest,
    string Applicability, DateTimeOffset EffectiveFrom, DateTimeOffset? EffectiveUntil);
public sealed record RuleSetVersion(Guid Id, int Version, ImmutableArray<Guid> RuleVersionIds, string ContentDigest);
public sealed record RunRuleVersion(ProjectId ProjectId, Guid ReviewRunId, Guid RuleVersionId);
public enum EvidenceKind { ProgramFile, Screenshot, OperationVideo, TestRecord, FlowDiagram, DesignDocument, Other }

public sealed class Evidence
{
    public ProjectId ProjectId { get; }
    public Guid Id { get; }
    public Guid FindingId { get; }
    public EvidenceKind Kind { get; }
    public string Source { get; }
    public ArtifactLocation Location { get; }
    public string ContentDigest { get; }
    public string Excerpt { get; }
    public DateTimeOffset CapturedAt { get; }
    public string? FilePath { get; }
    public int? StartLine { get; }
    public Evidence(ProjectId projectId, Guid id, Guid findingId, EvidenceKind kind, string source, ArtifactLocation location,
        string contentDigest, string excerpt, DateTimeOffset capturedAt, string? filePath = null, int? startLine = null)
    {
        ProjectId = Contract.Project(projectId); Id = Contract.Id(id); FindingId = Contract.Id(findingId);
        Kind = Contract.Defined(kind); Source = Contract.Text(source); Location = location ?? throw new ArgumentNullException(nameof(location));
        ContentDigest = Contract.Digest(contentDigest); Excerpt = Contract.Text(excerpt); CapturedAt = capturedAt;
        if (startLine is < 1 || (startLine is not null && string.IsNullOrWhiteSpace(filePath)) ||
            (kind == EvidenceKind.ProgramFile && string.IsNullOrWhiteSpace(filePath)))
            throw new ArgumentException("File evidence needs a path; a line is optional but must be positive and have a path.");
        FilePath = filePath; StartLine = startLine;
    }
}
public sealed class Finding
{
    public ProjectId ProjectId { get; }
    public Guid Id { get; }
    public Guid ReviewRunId { get; }
    public Guid RuleVersionId { get; }
    public string Summary { get; }
    public Severity Severity { get; }
    public Certainty Certainty { get; }
    public string? FilePath { get; }
    public int? StartLine { get; }
    public Finding(ProjectId projectId, Guid id, Guid reviewRunId, Guid ruleVersionId, string summary,
        Severity severity, Certainty certainty, string? filePath = null, int? startLine = null)
    {
        ProjectId = Contract.Project(projectId); Id = Contract.Id(id); ReviewRunId = Contract.Id(reviewRunId);
        RuleVersionId = Contract.Id(ruleVersionId); Summary = Contract.Text(summary);
        Severity = Contract.Defined(severity); Certainty = Contract.Defined(certainty);
        if (startLine is < 1 || (startLine is not null && string.IsNullOrWhiteSpace(filePath)))
            throw new ArgumentException("Optional code locations must be consistent.");
        FilePath = filePath; StartLine = startLine;
    }
}
public sealed class FindingSnapshot
{
    public Finding Finding { get; }
    public ImmutableArray<Evidence> Evidence { get; }
    public FindingSnapshot(Finding finding, IEnumerable<Evidence> evidence)
    {
        var items = evidence.ToImmutableArray();
        if (items.Any(e => e.ProjectId != finding.ProjectId || e.FindingId != finding.Id) ||
            items.Select(e => e.Id).Distinct().Count() != items.Length)
            throw new ArgumentException("Distinct evidence must belong to this finding and project.");
        if (finding.Certainty == Certainty.Verified && items.IsEmpty)
            throw new ArgumentException("Verified findings require verifiable evidence, not necessarily code lines.");
        Finding = finding; Evidence = items;
    }
}
public sealed record ConformanceDifference(Guid Id, string DesignElement, string ActualBehavior, string Reason,
    bool IsMajor, ImmutableArray<Guid> EvidenceIds);
public sealed class DesignConformance
{
    public ProjectId ProjectId => Scope.ProjectId;
    public Guid Id { get; }
    public Guid ReviewRunId { get; }
    public ReviewScope Scope { get; }
    public ImmutableArray<ConformanceDifference> Differences { get; }
    public bool RequiresDesignReReview => Differences.Any(d => d.IsMajor);
    public DesignConformance(Guid id, Guid reviewRunId, ReviewScope scope, IEnumerable<ConformanceDifference> differences)
    {
        Id = Contract.Id(id); ReviewRunId = Contract.Id(reviewRunId); Scope = scope; scope.RequireCode();
        Differences = differences.ToImmutableArray();
        if (Differences.Any(d => d.Id == Guid.Empty || string.IsNullOrWhiteSpace(d.DesignElement) ||
            string.IsNullOrWhiteSpace(d.ActualBehavior) || string.IsNullOrWhiteSpace(d.Reason) ||
            d.EvidenceIds.IsDefaultOrEmpty || d.EvidenceIds.Any(x => x == Guid.Empty)) ||
            Differences.Select(d => d.Id).Distinct().Count() != Differences.Length)
            throw new ArgumentException("Each difference requires a design element, explanation and evidence.");
    }
}
public sealed record AcceptanceSession(ProjectId ProjectId, Guid Id, Guid ReviewRunId, string RdSubjectId,
    string Scenario, AcceptanceOutcome Outcome, DateTimeOffset CapturedAt);
public sealed record AcceptanceStep(ProjectId ProjectId, Guid Id, Guid SessionId, int Sequence,
    string Expected, string Actual, int ManualActions, int RepeatedInputs, int PageSwitches,
    bool SafetyStepRequired = false, string? RecoveryObservation = null, string? PainPoint = null, Guid? EvidenceId = null);
public sealed record CorrectionRecord(ProjectId ProjectId, Guid Id, Guid FindingId, Guid OriginalRevisionId,
    Guid CorrectedRevisionId, Guid? VerificationRunId, string Description, DateTimeOffset RecordedAt);
