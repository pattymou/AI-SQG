using System.Collections.Immutable;
using System.Security.Claims;
using AI.SQG.SharedKernel;

namespace AI.SQG.Governance.Domain;

// The server must obtain this principal from verified authentication, load the actual target,
// and inject a trusted authority. No production authority or approval endpoint exists in Phase 0.
public interface IApprovalAuthority
{
    bool AuthorizeHuman(ClaimsPrincipal actor, ApprovalRequest request);
}
public sealed class DenyAllApprovalAuthority : IApprovalAuthority
{
    public bool AuthorizeHuman(ClaimsPrincipal actor, ApprovalRequest request) => false;
}
public sealed class ApprovalRequest
{
    public Guid Id { get; }
    public ApprovalPurpose Purpose { get; }
    public Guid TargetId { get; }
    public ReviewScope Scope { get; }
    public string SnapshotDigest { get; }
    public string SubmittedBy { get; }
    public HumanDecision Decision { get; }
    public string Reason { get; }
    public ImmutableArray<ApprovalReceipt> Prerequisites { get; }
    public EngineerDesignBasis? EngineerBasis {get;}
    public ApprovalRequest(Guid id, ApprovalPurpose purpose, Guid targetId, ReviewScope scope, string snapshotDigest,
        string submittedBy, HumanDecision decision, string reason, IEnumerable<ApprovalReceipt>? prerequisites = null,EngineerDesignBasis? engineerBasis=null)
    {
        Id = Contract.Id(id); Purpose = Contract.Defined(purpose); TargetId = Contract.Id(targetId);
        Scope = scope ?? throw new ArgumentNullException(nameof(scope)); SnapshotDigest = Contract.Digest(snapshotDigest);
        SubmittedBy = Contract.Text(submittedBy); Decision = Contract.Defined(decision); Reason = Contract.Text(reason);
        EngineerBasis=engineerBasis;
        Prerequisites = (prerequisites ?? []).ToImmutableArray();
        if (Prerequisites.Select(p => p.ApprovalId).Distinct().Count() != Prerequisites.Length)
            throw new ArgumentException("Duplicate prerequisite approval.");
    }
}
public sealed class Approval
{
    public ApprovalRequest Request { get; }
    public string HumanSubjectId { get; }
    public DateTimeOffset DecidedAt { get; }
    private Approval(ApprovalRequest request, string subject, DateTimeOffset at)
    { Request = request; HumanSubjectId = subject; DecidedAt = at; }
    public static Approval Record(ApprovalRequest request, ClaimsPrincipal actor, IApprovalAuthority authority, DateTimeOffset at)
    {
        var subject = actor.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (actor.Identity?.IsAuthenticated != true || string.IsNullOrWhiteSpace(subject) ||
            !authority.AuthorizeHuman(actor, request))
            throw new UnauthorizedAccessException("Verified human authentication and target-specific authorization are required.");
        if (subject == request.SubmittedBy)
            throw new UnauthorizedAccessException("A submitter cannot approve their own request.");
        if (request.Prerequisites.Any(p => p.ApprovedAt > at))
            throw new InvalidOperationException("A prerequisite cannot come from the future.");
        request.EngineerBasis?.Require(request.Scope,at);
        ValidatePrerequisites(request);
        if (request.Purpose == ApprovalPurpose.FinalRelease && request.Prerequisites.Any(p => p.SubjectId == subject))
            throw new UnauthorizedAccessException("Final release requires separation from all Gate approvers.");
        return new(request, subject, at);
    }
    private static void ValidatePrerequisites(ApprovalRequest r)
    {
        if (r.Purpose == ApprovalPurpose.DesignBaseline &&
            (r.Scope.Source is not null || r.TargetId != r.Scope.DesignBaselineId || r.SnapshotDigest != r.Scope.DesignDigest))
            throw new InvalidOperationException("A design approval must identify the reserved baseline and frozen design digest.");
        if (r.Purpose is ApprovalPurpose.Gate2 or ApprovalPurpose.Gate3)
        {
            r.Scope.RequireCode();
            if(r.Purpose==ApprovalPurpose.Gate2 && r.EngineerBasis is not null){
                if(r.Prerequisites.Length!=0)throw new InvalidOperationException("Engineer basis cannot masquerade as a prior approval.");
                return;
            }
            var purpose = r.Purpose == ApprovalPurpose.Gate2 ? ApprovalPurpose.DesignBaseline : ApprovalPurpose.Gate2;
            var prior = r.Prerequisites.SingleOrDefault(p => p.Purpose == purpose)
                ?? throw new InvalidOperationException("The required prior Gate approval is missing.");
            if (!prior.Scope.SameDesign(r.Scope) || (r.Purpose == ApprovalPurpose.Gate3 && !prior.Scope.SameSource(r.Scope)))
                throw new InvalidOperationException("The prerequisite belongs to another design or source.");
        }
        if (r.Purpose == ApprovalPurpose.FinalRelease)
        {
            r.Scope.RequireCode();
            if(r.EngineerBasis is not null){
                var quality=r.Prerequisites.SingleOrDefault(x=>x.Purpose==ApprovalPurpose.Gate2);
                var use=r.Prerequisites.SingleOrDefault(x=>x.Purpose==ApprovalPurpose.Gate3);
                if(r.Prerequisites.Length!=2 || quality is null || use is null || !quality.Scope.SameSource(r.Scope) || !use.Scope.SameSource(r.Scope) || quality.PrerequisiteApprovalIds.Length!=0 || use.PrerequisiteApprovalIds.Length!=1 || !use.PrerequisiteApprovalIds.Contains(quality.ApprovalId) || quality.ApprovedAt<r.EngineerBasis.ConfirmedAt || use.ApprovedAt<quality.ApprovedAt)
                    throw new InvalidOperationException("Exact engineer design, quality and RD chain required.");
                return;
            }
            var one = r.Prerequisites.SingleOrDefault(p => p.Purpose == ApprovalPurpose.DesignBaseline)
                ?? throw new InvalidOperationException("Gate 1 is missing.");
            var two = r.Prerequisites.SingleOrDefault(p => p.Purpose == ApprovalPurpose.Gate2)
                ?? throw new InvalidOperationException("Gate 2 is missing.");
            var three = r.Prerequisites.SingleOrDefault(p => p.Purpose == ApprovalPurpose.Gate3)
                ?? throw new InvalidOperationException("Gate 3 is missing.");
            if (r.Prerequisites.Length != 3 || !one.Scope.SameDesign(r.Scope) ||
                !two.Scope.SameSource(r.Scope) || !three.Scope.SameSource(r.Scope) ||
                !two.PrerequisiteApprovalIds.Contains(one.ApprovalId) || !three.PrerequisiteApprovalIds.Contains(two.ApprovalId))
                throw new InvalidOperationException("All three Gate approvals must form one exact version chain.");
        }
    }
    public ApprovalReceipt ToReceipt()
    {
        if (Request.Decision != HumanDecision.Approved)
            throw new InvalidOperationException("Rejected or returned decisions do not issue approval evidence.");
        return new(Request.Id, Request.Purpose, Request.TargetId, Request.Scope, Request.SnapshotDigest,
            HumanSubjectId, DecidedAt, Request.Prerequisites.Select(p => p.ApprovalId).ToImmutableArray());
    }
}
public sealed class RiskAcceptance
{
    public Guid Id { get; }
    public Guid FindingId { get; }
    public ReviewScope Scope { get; }
    public string Reason { get; }
    public string CompensatingControls { get; }
    public string ReReviewCondition { get; }
    public DateTimeOffset ExpiresAt { get; }
    public ApprovalReceipt Approval { get; }
    public string Digest { get; }
    private RiskAcceptance(Guid id, Guid findingId, ReviewScope scope, string reason, string controls,
        string condition, DateTimeOffset expiresAt, ApprovalReceipt approval)
    { Id = id; FindingId = findingId; Scope = scope; Reason = reason; CompensatingControls = controls;
      ReReviewCondition = condition; ExpiresAt = expiresAt; Approval = approval;
      Digest = ComputeDigest(id, findingId, scope, reason, controls, condition, expiresAt); }
    public static string ComputeDigest(Guid id, Guid findingId, ReviewScope scope, string reason, string controls,
        string condition, DateTimeOffset expiresAt) => Contract.Hash(id.ToString(), findingId.ToString(), scope.Digest,
            reason, controls, condition, expiresAt.ToUniversalTime().ToString("O"));
    public static RiskAcceptance Record(Guid id, Guid findingId, ReviewScope scope, string reason, string controls,
        string condition, DateTimeOffset expiresAt, ApprovalReceipt approval)
    {
        Contract.Id(id); Contract.Id(findingId); scope.RequireCode();
        Contract.Text(reason); Contract.Text(controls); Contract.Text(condition);
        approval.Require(ApprovalPurpose.RiskAcceptance, id, scope,
            ComputeDigest(id, findingId, scope, reason, controls, condition, expiresAt), sourceBound: true);
        if (expiresAt <= approval.ApprovedAt) throw new ArgumentException("Risk acceptance must have a future expiry.");
        return new(id, findingId, scope, reason, controls, condition, expiresAt, approval);
    }
    public bool IsEffectiveAt(DateTimeOffset at) => at >= Approval.ApprovedAt && at < ExpiresAt;
}
public sealed class FinalReleaseDecision
{
    public Guid Id { get; }
    public ReviewScope Scope { get; }
    public ImmutableArray<ApprovalReceipt> Gates { get; }
    public ImmutableArray<RiskAcceptance> Risks { get; }
    public ImmutableArray<Guid> UnresolvedFindingIds { get; }
    public ApprovalReceipt Approval { get; }
    public DateTimeOffset DecidedAt { get; }
    public string Digest { get; }
    private FinalReleaseDecision(Guid id, ReviewScope scope, ImmutableArray<ApprovalReceipt> gates,
        ImmutableArray<RiskAcceptance> risks, ImmutableArray<Guid> unresolved, ApprovalReceipt approval, DateTimeOffset at, string digest)
    { Id = id; Scope = scope; Gates = gates; Risks = risks; UnresolvedFindingIds = unresolved; Approval = approval; DecidedAt = at; Digest = digest; }
    public static string ComputeDigest(Guid id, ReviewScope scope, IEnumerable<ApprovalReceipt> gates,
        IEnumerable<RiskAcceptance> risks, IEnumerable<Guid> unresolved) => Contract.Hash(
            new[] { id.ToString(), scope.Digest }
                .Concat(gates.OrderBy(g => g.ApprovalId).Select(g => Contract.Hash(g.ApprovalId.ToString(), g.SnapshotDigest)))
                .Concat(risks.OrderBy(r => r.Id).Select(r => Contract.Hash(r.Id.ToString(), r.Digest, r.Approval.ApprovalId.ToString())))
                .Concat(unresolved.Order().Select(x => x.ToString())).ToArray());
    public static string ComputeEngineerDigest(Guid id,ReviewScope scope,IEnumerable<ApprovalReceipt> gates,IEnumerable<RiskAcceptance> risks,IEnumerable<Guid> unresolved,EngineerDesignBasis basis)=>Contract.Hash(ComputeDigest(id,scope,gates,risks,unresolved),basis.ConfirmationDigest);
    public static FinalReleaseDecision Record(Guid id, ReviewScope scope, IEnumerable<ApprovalReceipt> gates,
        IEnumerable<RiskAcceptance> risks, IEnumerable<Guid> unresolved, ApprovalReceipt approval, DateTimeOffset at,EngineerDesignBasis? engineerBasis=null)
    {
        Contract.Id(id); scope.RequireCode();engineerBasis?.Require(scope,at);
        var gs = gates.ToImmutableArray(); var rs = risks.ToImmutableArray(); var us = unresolved.ToImmutableArray();
        if (us.Any(x => x == Guid.Empty) || us.Distinct().Count() != us.Length ||
            rs.Select(x => x.FindingId).Distinct().Count() != rs.Length ||
            rs.Any(r => !r.Scope.SameSource(scope) || !r.IsEffectiveAt(at)) ||
            !rs.Select(r => r.FindingId).Order().SequenceEqual(us.Order()))
            throw new InvalidOperationException("Every unresolved risk needs one effective, source-bound acceptance.");
        var digest = engineerBasis is null?ComputeDigest(id, scope, gs, rs, us):ComputeEngineerDigest(id,scope,gs,rs,us,engineerBasis);
        approval.Require(ApprovalPurpose.FinalRelease, id, scope, digest, sourceBound: true);
        if (approval.ApprovedAt > at || gs.Length != (engineerBasis is null?3:2) ||
            !approval.PrerequisiteApprovalIds.Order().SequenceEqual(gs.Select(g => g.ApprovalId).Order()) ||
            gs.Any(g => g.SubjectId == approval.SubjectId))
            throw new InvalidOperationException("An independent final authorization must cover these three Gate decisions.");
        return new(id, scope, gs, rs, us, approval, at, digest);
    }
    // This evidence is not a deployment command. Re-evaluate expiry and scope whenever it is consumed.
    public bool IsEffectiveAt(ReviewScope scope, DateTimeOffset at) =>
        at >= DecidedAt && Scope.SameSource(scope) && Risks.All(r => r.IsEffectiveAt(at));
}
public sealed record AuditLog(ProjectId ProjectId, Guid Id, string ActorSubjectId, string Action,
    Guid TargetId, string? BeforeDigest, string AfterDigest, Guid CorrelationId, DateTimeOffset RecordedAt);
public sealed record ProjectMembership(ProjectId ProjectId, string SubjectId, string Role);
