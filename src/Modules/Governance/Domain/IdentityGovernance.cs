using AI.SQG.SharedKernel;

namespace AI.SQG.Governance.Domain;

public enum IdentityRole
{
    QualityReviewer,
    RdAcceptance,
    ReleaseApprover,
    RoleAdmin
}

public sealed record IdentityRoleAssignment(
    Guid Id,
    string SubjectId,
    string Account,
    string DisplayName,
    IdentityRole Role,
    bool IsActive,
    string AssignedBySubject,
    string AssignedByAccount,
    DateTimeOffset AssignedAt,
    string? RevokedBySubject,
    string? RevokedByAccount,
    DateTimeOffset? RevokedAt,
    string Reason);

public sealed record IdentityRoleHistoryEntry(
    Guid Id,
    Guid AssignmentId,
    string SubjectId,
    string Account,
    string DisplayName,
    IdentityRole Role,
    string Action,
    string ActorSubject,
    string ActorAccount,
    string Reason,
    DateTimeOffset RecordedAt);

public static class IdentityRolePolicy
{
    public static void ValidateGrant(
        string targetSubjectId,
        IdentityRole targetRole,
        IReadOnlyCollection<IdentityRole> targetActiveRoles,
        string actorSubjectId,
        bool actorCanManageRoles)
    {
        if (!actorCanManageRoles)
            throw new UnauthorizedAccessException("僅系統管理員（Shared Identity Admin 或 AI-SQG RoleAdmin）可管理審核人員資格。");
        Contract.Text(targetSubjectId);
        Contract.Text(actorSubjectId);
        Contract.Defined(targetRole);
        if (targetActiveRoles.Contains(targetRole))
            throw new InvalidOperationException($"該帳號已具備 {targetRole} 資格。");
        if (targetRole == IdentityRole.ReleaseApprover
            && (targetActiveRoles.Contains(IdentityRole.QualityReviewer) || targetActiveRoles.Contains(IdentityRole.RdAcceptance)))
            throw new InvalidOperationException("依職責分離原則，結案授權者不可同時持有品質審核或 RD 驗收資格。");
        if (targetRole is IdentityRole.QualityReviewer or IdentityRole.RdAcceptance
            && targetActiveRoles.Contains(IdentityRole.ReleaseApprover))
            throw new InvalidOperationException("依職責分離原則，品質審核或 RD 驗收人員不可同時持有最終結案授權。");
    }

    public static void ValidateRevoke(
        string targetSubjectId,
        IdentityRole targetRole,
        IReadOnlyCollection<IdentityRole> targetActiveRoles,
        string actorSubjectId,
        bool actorCanManageRoles)
    {
        if (!actorCanManageRoles)
            throw new UnauthorizedAccessException("僅系統管理員可撤銷審核人員資格。");
        Contract.Text(targetSubjectId);
        Contract.Text(actorSubjectId);
        Contract.Defined(targetRole);
        if (!targetActiveRoles.Contains(targetRole))
            throw new InvalidOperationException($"該帳號目前未持有 {targetRole} 資格。");
    }

    public static bool CanApprove(
        string actorSubjectId,
        IReadOnlyCollection<IdentityRole> actorActiveRoles,
        string caseSubmittedBy,
        ApprovalPurpose purpose,
        IReadOnlyCollection<string> priorGateApprovers)
    {
        if (string.IsNullOrWhiteSpace(actorSubjectId) || string.IsNullOrWhiteSpace(caseSubmittedBy))
            return false;
        if (string.Equals(actorSubjectId.Trim(), caseSubmittedBy.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;

        return purpose switch
        {
            ApprovalPurpose.DesignBaseline or ApprovalPurpose.Gate2 =>
                actorActiveRoles.Contains(IdentityRole.QualityReviewer),
            ApprovalPurpose.Gate3 =>
                actorActiveRoles.Contains(IdentityRole.RdAcceptance),
            ApprovalPurpose.FinalRelease =>
                actorActiveRoles.Contains(IdentityRole.ReleaseApprover)
                && !priorGateApprovers.Any(a => string.Equals(a.Trim(), actorSubjectId.Trim(), StringComparison.OrdinalIgnoreCase)),
            _ => false
        };
    }

    public static bool HasAnyReviewerWorkbenchRole(IReadOnlyCollection<IdentityRole> activeRoles) =>
        activeRoles.Contains(IdentityRole.QualityReviewer)
        || activeRoles.Contains(IdentityRole.RdAcceptance)
        || activeRoles.Contains(IdentityRole.ReleaseApprover);
}
