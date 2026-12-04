using System.Security.Claims;
using AI.SQG.SharedKernel;
using AI.SQG.Governance.Domain;
using AI.SQG.Governance.Contracts;

namespace AI.SQG.Governance.Application;

public sealed class GateDecisions(ICurrentActor actor,IApprovalAuthority authority,IWorkspaceAuthorization authorization) : IGateDecisions
{
    public ApprovalReceipt? Record(IDataSession s,Guid project,Guid target,Guid version,string digest,string submittedBy,HumanDecision decision,string reason)
    {
        authorization.Require(actor,WorkspaceAction.ReviewGate1);
        var request=new ApprovalRequest(Guid.NewGuid(),ApprovalPurpose.DesignBaseline,target,
            new ReviewScope(new ProjectId(project),version,target,digest),digest,submittedBy,decision,reason);
        var approval=Approval.Record(request,actor.Principal,authority,DateTimeOffset.UtcNow);
        s.Query("INSERT INTO governance.approval(project_id,id,purpose,target_id,design_version_id,baseline_id,design_digest,snapshot_digest,submitted_by,human_subject_id,decision,reason,decided_at) VALUES($1::uuid,$2::uuid,'DesignBaseline',$3::uuid,$4::uuid,$3::uuid,$5,$5,$6,$7,$8,$9,$10::timestamptz)",project.ToString(),request.Id.ToString(),target.ToString(),version.ToString(),digest,submittedBy,approval.HumanSubjectId,decision.ToString(),reason,approval.DecidedAt.ToString("O"));
        return decision==HumanDecision.Approved ? approval.ToReceipt() : null;
    }
}

public static class SharedIdentitySubject
{
    public static bool IsVerifiedSharedUser(ICurrentActor actor) =>
        actor.Principal.Identity?.IsAuthenticated == true
        && actor.Principal.HasClaim("identity_mode", "SHARED-IDENTITY-OIDC")
        && actor.Subject.StartsWith("csit:", StringComparison.Ordinal);

    public static IdentityRole[] LoadActiveRoles(IDataSessions sessions, string subjectId)
    {
        WorkspaceOperationContext.Set(WorkspaceAction.Read);
        using var s = sessions.Open(subjectId);
        var rows = s.Query("SELECT role FROM governance.identity_role_assignment WHERE subject_id=$1 AND is_active=true", subjectId);
        var list = new List<IdentityRole>();
        foreach (var r in rows)
            if (Enum.TryParse<IdentityRole>(r[0], out var role)) list.Add(role);
        return list.ToArray();
    }
}

public sealed class DevWorkspaceAuthorization(bool isDevelopment, IDataSessions? sessions = null) : IWorkspaceAuthorization
{
    public string Require(ICurrentActor actor, WorkspaceAction operation)
    {
        if (!isDevelopment) throw new UnauthorizedAccessException("DEV test authorization is disabled.");
        if (!Enum.IsDefined(operation)) throw new UnauthorizedAccessException("未定義的操作權限。");

        if (SharedIdentitySubject.IsVerifiedSharedUser(actor))
        {
            if (sessions is null) throw new InvalidOperationException("Identity role session store unavailable.");
            if (operation is WorkspaceAction.Read or WorkspaceAction.AuthorDraft)
            {
                WorkspaceOperationContext.Set(operation);
                return actor.Subject;
            }
            var roles = SharedIdentitySubject.LoadActiveRoles(sessions, actor.Subject);
            var allowed = operation switch
            {
                WorkspaceAction.ReviewGate1 => roles.Contains(IdentityRole.QualityReviewer),
                WorkspaceAction.AcceptUse => roles.Contains(IdentityRole.RdAcceptance),
                WorkspaceAction.CloseCase => roles.Contains(IdentityRole.ReleaseApprover),
                _ => false
            };
            if (!allowed)
                throw new UnauthorizedAccessException("您目前未被指派此審核職責，無法執行此操作。");
            WorkspaceOperationContext.Set(operation);
            return actor.Subject;
        }

        var subject = DevSubjects.Require(actor);
        if (operation == WorkspaceAction.AuthorDraft && subject != "dev-engineer" ||
            operation == WorkspaceAction.ReviewGate1 && subject != "dev-reviewer" ||
            operation == WorkspaceAction.AcceptUse && subject != "dev-acceptance" ||
            operation == WorkspaceAction.CloseCase && subject != "dev-release")
            throw new UnauthorizedAccessException("此DEV測試身分沒有此操作權限。");
        WorkspaceOperationContext.Set(operation);
        return subject;
    }
}

// Trusted server-side composition. Supports both verified Shared Identity OIDC users and isolated DEV test identities.
public sealed class DevGateAuthority(ICurrentActor current, IDataSessions sessions, bool isDevelopment) : IApprovalAuthority
{
    public bool AuthorizeHuman(ClaimsPrincipal principal, ApprovalRequest request)
    {
        if (!isDevelopment || !ReferenceEquals(principal, current.Principal)) return false;

        if (SharedIdentitySubject.IsVerifiedSharedUser(current))
        {
            var roles = SharedIdentitySubject.LoadActiveRoles(sessions, current.Subject);
            var op = request.Purpose switch
            {
                ApprovalPurpose.DesignBaseline or ApprovalPurpose.Gate2 => WorkspaceAction.ReviewGate1,
                ApprovalPurpose.Gate3 => WorkspaceAction.AcceptUse,
                ApprovalPurpose.FinalRelease => WorkspaceAction.CloseCase,
                _ => WorkspaceAction.Read
            };
            if (op == WorkspaceAction.Read) return false;
            WorkspaceOperationContext.Set(op);
            using var s = sessions.Open(current.Subject);
            if (request.EngineerBasis is { } basis && s.Query(
                "SELECT 1 FROM design.design_baseline WHERE project_id=$1::uuid AND id=$2::uuid AND baseline_kind='EngineerConfirmedDEV' AND confirmation_digest=$3 AND confirmed_by=$4 AND design_version_id=$5::uuid AND design_digest=$6",
                request.Scope.ProjectId.Value.ToString(), request.Scope.DesignBaselineId.ToString(), basis.ConfirmationDigest, basis.ConfirmedBy, request.Scope.DesignVersionId.ToString(), request.Scope.DesignDigest).Count != 1)
                return false;
            var priorRows = s.Query(
                "SELECT DISTINCT human_subject_id FROM governance.approval WHERE project_id=$1::uuid AND baseline_id=$2::uuid AND purpose IN ('DesignBaseline','Gate2','Gate3') AND decision='Approved'",
                request.Scope.ProjectId.Value.ToString(), request.Scope.DesignBaselineId.ToString());
            var priorApprovers = priorRows.Where(r => !string.IsNullOrWhiteSpace(r[0])).Select(r => r[0]!).ToArray();
            return IdentityRolePolicy.CanApprove(current.Subject, roles, request.SubmittedBy, request.Purpose, priorApprovers);
        }

        var expected = request.Purpose switch { ApprovalPurpose.DesignBaseline or ApprovalPurpose.Gate2 => "dev-reviewer", ApprovalPurpose.Gate3 => "dev-acceptance", ApprovalPurpose.FinalRelease => "dev-release", _ => "" };
        if (DevSubjects.Require(current) != expected) return false;
        var role = expected switch { "dev-reviewer" => "DevReviewer", "dev-acceptance" => "DevAcceptance", _ => "DevRelease" };
        using var ds = sessions.Open(current.Subject);
        if (request.EngineerBasis is { } dbasis && ds.Query("SELECT 1 FROM design.design_baseline WHERE project_id=$1::uuid AND id=$2::uuid AND baseline_kind='EngineerConfirmedDEV' AND confirmation_digest=$3 AND confirmed_by=$4 AND design_version_id=$5::uuid AND design_digest=$6", request.Scope.ProjectId.Value.ToString(), request.Scope.DesignBaselineId.ToString(), dbasis.ConfirmationDigest, dbasis.ConfirmedBy, request.Scope.DesignVersionId.ToString(), request.Scope.DesignDigest).Count != 1) return false;
        return ds.Query("SELECT 1 FROM governance.project_membership WHERE project_id=$1::uuid AND subject_id='db:'||session_user::text AND role=$2", request.Scope.ProjectId.Value.ToString(), role).Count == 1;
    }
}
