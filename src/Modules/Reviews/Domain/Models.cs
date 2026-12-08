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

public sealed record QualityGateSealEvaluation(bool Allowed, bool RequiresRiskAcknowledgement, string? ErrorMessage, bool IsArgumentError = false);

// Fail-closed sealing policy for AI Design Quality Gate:
// - Never bypasses the Quality Gate when AI is offline/unavailable.
// - Allows reusing an existing valid PASS or acknowledged REVIEW_REQUIRED report matching the exact current input digest even when DGX is temporarily offline.
// - Rejects missing, stale, NEEDS_REVISION, unacknowledged REVIEW_REQUIRED, or unrecognized verdicts unconditionally.
public static class DesignQualityGatePolicy
{
    public static QualityGateSealEvaluation EvaluateForSeal(
        bool aiCurrentlyAvailable,
        bool hasMatchingCurrentReport,
        string? reportVerdict,
        string? verdictSummary,
        string[]? blockingReasons,
        bool acknowledgeReviewRisks)
    {
        if (!hasMatchingCurrentReport || string.IsNullOrWhiteSpace(reportVerdict))
        {
            var detail = !aiCurrentlyAvailable
                ? "目前 DGX AI 不可用或暫時離線，系統採 Fail-Closed 原則，不會因 AI 離線而自動略過品質審查，本機非 AI 草稿亦不得冒充已通過 AI 品質 Gate；請待 DGX AI 恢復後完成檢查再封存。"
                : "修改需求、回答、設計或模組後舊檢查已失效，系統不允許跳過或沿用過期結果。";
            return new(false, false, $"封存前須先於步驟 3 完成符合當前輸入的「AI 設計品質 Gate 檢查」（{detail}）。");
        }

        var normalized = reportVerdict.Trim().ToUpperInvariant();
        if (normalized == "NEEDS_REVISION")
        {
            var reasons = blockingReasons is { Length: > 0 }
                ? string.Join("；", blockingReasons.Take(3))
                : (string.IsNullOrWhiteSpace(verdictSummary) ? "存在重大缺漏或矛盾" : verdictSummary.Trim());
            return new(false, false, $"設計品質 Gate 判定為 NEEDS_REVISION（存在影響開發的重大缺漏或矛盾），請先回步驟 3 修正並重新檢查：{reasons}");
        }

        if (normalized == "REVIEW_REQUIRED")
        {
            if (!acknowledgeReviewRisks)
                return new(false, true, "設計品質 Gate 判定為 REVIEW_REQUIRED（存在可接受但需確認之風險）；請於步驟 4 明確勾選確認接受並追蹤風險，或回步驟 3 補充修正。", IsArgumentError: true);
            return new(true, true, null);
        }

        if (normalized == "PASS")
            return new(true, false, null);

        return new(false, false, $"設計品質 Gate 判定值無效（{reportVerdict}），基於 Fail-Closed 原則拒絕封存，請重新執行品質 Gate 檢查。");
    }
}
