using System.Security.Claims;
using AI.SQG.Governance.Application;
using AI.SQG.Governance.Domain;
using AI.SQG.SharedKernel;

namespace AI.SQG.Host;

public sealed record VerifiedEmployeeRow(
    string SubjectId,
    string Account,
    string DisplayName,
    string? Email,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt,
    IdentityRole[] ActiveRoles);

public sealed class IdentityRoleStore(IDataSessions sessions)
{
    public const string SharedIdentityAdminClaimType = "ai_sqg_shared_admin";

    public void RecordVerifiedLogin(string subjectId, string issuer, string account, string displayName, string? email)
    {
        if (string.IsNullOrWhiteSpace(subjectId) || !subjectId.StartsWith("csit:", StringComparison.Ordinal))
            throw new ArgumentException("Only verified Shared Identity subjects may be recorded.");
        static string Clamp(string value, int maxLen) { var t = value.Trim(); return t.Length <= maxLen ? t : t[..maxLen]; }
        using var s = sessions.Open("role-admin");
        // Least-privilege column UPDATE grant on governance.verified_identity covers (account, display_name, email, is_active, last_seen_at); issuer is immutable once inserted.
        s.Query(
            "INSERT INTO governance.verified_identity(subject_id,issuer,account,display_name,email,first_seen_at,last_seen_at,is_active) " +
            "VALUES($1,$2,$3,$4,$5,clock_timestamp(),clock_timestamp(),true) " +
            "ON CONFLICT (subject_id) DO UPDATE SET account=EXCLUDED.account, display_name=EXCLUDED.display_name, email=EXCLUDED.email, last_seen_at=clock_timestamp(), is_active=true",
            Clamp(subjectId, 125), Clamp(issuer, 300), Clamp(account, 128), Clamp(displayName, 200), string.IsNullOrWhiteSpace(email) ? null : Clamp(email, 320));
        s.Commit();
    }

    public IdentityRole[] GetActiveRoles(string subjectId)
    {
        if (string.IsNullOrWhiteSpace(subjectId) || !subjectId.StartsWith("csit:", StringComparison.Ordinal))
            return [];
        using var s = sessions.Open("role-admin");
        var rows = s.Query(
            "SELECT role FROM governance.identity_role_assignment WHERE subject_id=$1 AND is_active=true ORDER BY role",
            subjectId.Trim());
        var list = new List<IdentityRole>();
        foreach (var r in rows)
            if (Enum.TryParse<IdentityRole>(r[0], out var role)) list.Add(role);
        return list.ToArray();
    }

    /// <summary>
    /// Formal authorization ONLY: verified Shared Identity Admin Role Claim OR active AI-SQG RoleAdmin assignment.
    /// NEVER treats account name "admin" as administrator without formal claim/assignment.
    /// </summary>
    public bool CanManageRoles(ClaimsPrincipal principal, string subjectId)
    {
        if (principal.Identity?.IsAuthenticated != true) return false;
        if (!principal.HasClaim("identity_mode", "SHARED-IDENTITY-OIDC")) return false;
        if (principal.HasClaim(SharedIdentityAdminClaimType, "true")) return true;
        return GetActiveRoles(subjectId).Contains(IdentityRole.RoleAdmin);
    }

    public IReadOnlyList<VerifiedEmployeeRow> ListVerifiedEmployees(string? query)
    {
        using var s = sessions.Open("role-admin");
        var q = (query ?? "").Trim();
        var users = string.IsNullOrWhiteSpace(q)
            ? s.Query("SELECT subject_id,account,display_name,email,first_seen_at::text,last_seen_at::text FROM governance.verified_identity WHERE is_active=true ORDER BY last_seen_at DESC LIMIT 200")
            : s.Query(
                "SELECT subject_id,account,display_name,email,first_seen_at::text,last_seen_at::text FROM governance.verified_identity WHERE is_active=true AND (lower(account) LIKE lower($1) OR lower(display_name) LIKE lower($1) OR lower(coalesce(email,'')) LIKE lower($1)) ORDER BY last_seen_at DESC LIMIT 200",
                "%" + q + "%");
        var assigns = s.Query("SELECT subject_id,role FROM governance.identity_role_assignment WHERE is_active=true");
        var bySub = new Dictionary<string, List<IdentityRole>>(StringComparer.Ordinal);
        foreach (var a in assigns)
        {
            if (a[0] is null || !Enum.TryParse<IdentityRole>(a[1], out var r)) continue;
            if (!bySub.TryGetValue(a[0]!, out var lst)) bySub[a[0]!] = lst = [];
            lst.Add(r);
        }
        return users.Select(u => new VerifiedEmployeeRow(
            u[0]!, u[1]!, u[2]!, u[3],
            DateTimeOffset.TryParse(u[4], out var fs) ? fs : DateTimeOffset.UtcNow,
            DateTimeOffset.TryParse(u[5], out var ls) ? ls : DateTimeOffset.UtcNow,
            bySub.TryGetValue(u[0]!, out var rs) ? rs.ToArray() : [])).ToArray();
    }

    public IReadOnlyList<IdentityRoleAssignment> ListActiveAssignments()
    {
        using var s = sessions.Open("role-admin");
        var rows = s.Query(
            "SELECT id::text,subject_id,account,display_name,role,assigned_by_subject,assigned_by_account,assigned_at::text,reason " +
            "FROM governance.identity_role_assignment WHERE is_active=true ORDER BY assigned_at DESC");
        return rows.Select(r => new IdentityRoleAssignment(
            Guid.Parse(r[0]!), r[1]!, r[2]!, r[3]!, Enum.Parse<IdentityRole>(r[4]!), true,
            r[5]!, r[6]!, DateTimeOffset.Parse(r[7]!), null, null, null, r[8] ?? "")).ToArray();
    }

    public IReadOnlyList<IdentityRoleHistoryEntry> ListHistory(int limit = 100)
    {
        using var s = sessions.Open("role-admin");
        var rows = s.Query(
            "SELECT id::text,assignment_id::text,subject_id,account,display_name,role,action,actor_subject,actor_account,reason,recorded_at::text " +
            "FROM governance.identity_role_history ORDER BY recorded_at DESC LIMIT " + Math.Clamp(limit, 1, 500));
        return rows.Select(r => new IdentityRoleHistoryEntry(
            Guid.Parse(r[0]!), Guid.Parse(r[1]!), r[2]!, r[3]!, r[4]!, Enum.Parse<IdentityRole>(r[5]!),
            r[6]!, r[7]!, r[8]!, r[9] ?? "", DateTimeOffset.Parse(r[10]!))).ToArray();
    }

    public void GrantRole(string targetSubjectId, IdentityRole role, string reason, ClaimsPrincipal actorPrincipal, string actorSubjectId, string actorAccount)
    {
        var canManage = CanManageRoles(actorPrincipal, actorSubjectId);
        if (!canManage)
            throw new UnauthorizedAccessException("僅具備正式授權的系統管理員可指定審核資格。");
        Contract.Text(reason);
        using var s = sessions.Open("role-admin");
        var target = s.Query("SELECT subject_id,account,display_name FROM governance.verified_identity WHERE subject_id=$1 AND is_active=true", targetSubjectId).FirstOrDefault()
            ?? throw new ArgumentException("找不到已登入驗證的員工紀錄，請確認該員工已完成首次公司帳號登入。");
        var activeRows = s.Query("SELECT role FROM governance.identity_role_assignment WHERE subject_id=$1 AND is_active=true", targetSubjectId);
        var activeRoles = activeRows.Select(r => Enum.Parse<IdentityRole>(r[0]!)).ToArray();
        IdentityRolePolicy.ValidateGrant(targetSubjectId, role, activeRoles, actorSubjectId, canManage);

        var assignId = Guid.NewGuid().ToString();
        var histId = Guid.NewGuid().ToString();
        s.Query(
            "INSERT INTO governance.identity_role_assignment(id,subject_id,account,display_name,role,is_active,assigned_by_subject,assigned_by_account,assigned_at,reason) " +
            "VALUES($1::uuid,$2,$3,$4,$5,true,$6,$7,clock_timestamp(),$8)",
            assignId, target[0]!, target[1]!, target[2]!, role.ToString(), actorSubjectId, actorAccount, reason.Trim());
        s.Query(
            "INSERT INTO governance.identity_role_history(id,assignment_id,subject_id,account,display_name,role,action,actor_subject,actor_account,reason,recorded_at) " +
            "VALUES($1::uuid,$2::uuid,$3,$4,$5,$6,'Granted',$7,$8,$9,clock_timestamp())",
            histId, assignId, target[0]!, target[1]!, target[2]!, role.ToString(), actorSubjectId, actorAccount, reason.Trim());
        s.Commit();
    }

    public void RevokeRole(string targetSubjectId, IdentityRole role, string reason, ClaimsPrincipal actorPrincipal, string actorSubjectId, string actorAccount)
    {
        var canManage = CanManageRoles(actorPrincipal, actorSubjectId);
        if (!canManage)
            throw new UnauthorizedAccessException("僅具備正式授權的系統管理員可取消審核資格。");
        Contract.Text(reason);
        using var s = sessions.Open("role-admin");
        var activeRows = s.Query("SELECT id::text,account,display_name,role FROM governance.identity_role_assignment WHERE subject_id=$1 AND is_active=true", targetSubjectId);
        var activeRoles = activeRows.Select(r => Enum.Parse<IdentityRole>(r[3]!)).ToArray();
        IdentityRolePolicy.ValidateRevoke(targetSubjectId, role, activeRoles, actorSubjectId, canManage);
        var targetRow = activeRows.First(r => r[3] == role.ToString());

        s.Query(
            "UPDATE governance.identity_role_assignment SET is_active=false, revoked_by_subject=$2, revoked_by_account=$3, revoked_at=clock_timestamp(), reason=$4 WHERE id=$1::uuid",
            targetRow[0]!, actorSubjectId, actorAccount, reason.Trim());
        s.Query(
            "INSERT INTO governance.identity_role_history(id,assignment_id,subject_id,account,display_name,role,action,actor_subject,actor_account,reason,recorded_at) " +
            "VALUES($1::uuid,$2::uuid,$3,$4,$5,$6,'Revoked',$7,$8,$9,clock_timestamp())",
            Guid.NewGuid().ToString(), targetRow[0]!, targetSubjectId, targetRow[1]!, targetRow[2]!, role.ToString(), actorSubjectId, actorAccount, reason.Trim());
        s.Commit();
    }

    public bool IsEngineerActor(ICurrentActor actor) =>
        actor.Subject == "dev-engineer" || SharedIdentitySubject.IsVerifiedSharedUser(actor);

    public bool IsCaseAuthor(ICurrentActor actor, string? ownerSubject) =>
        actor.Subject == "dev-engineer"
        || (SharedIdentitySubject.IsVerifiedSharedUser(actor)
            && !string.IsNullOrWhiteSpace(ownerSubject)
            && string.Equals(ownerSubject, actor.Subject, StringComparison.OrdinalIgnoreCase));

    public bool CanQualityReview(ICurrentActor actor, string? ownerSubject) =>
        actor.Subject == "dev-reviewer"
        || (SharedIdentitySubject.IsVerifiedSharedUser(actor)
            && !string.Equals(ownerSubject, actor.Subject, StringComparison.OrdinalIgnoreCase)
            && GetActiveRoles(actor.Subject).Contains(IdentityRole.QualityReviewer));

    public bool CanRdAccept(ICurrentActor actor, string? ownerSubject) =>
        actor.Subject == "dev-acceptance"
        || (SharedIdentitySubject.IsVerifiedSharedUser(actor)
            && !string.Equals(ownerSubject, actor.Subject, StringComparison.OrdinalIgnoreCase)
            && GetActiveRoles(actor.Subject).Contains(IdentityRole.RdAcceptance));

    public bool CanFinalClose(ICurrentActor actor, string? ownerSubject) =>
        actor.Subject == "dev-release"
        || (SharedIdentitySubject.IsVerifiedSharedUser(actor)
            && !string.Equals(ownerSubject, actor.Subject, StringComparison.OrdinalIgnoreCase)
            && GetActiveRoles(actor.Subject).Contains(IdentityRole.ReleaseApprover));

    public string DisplayIdentity(ICurrentActor actor)
    {
        if (SharedIdentitySubject.IsVerifiedSharedUser(actor))
        {
            var acct = actor.Principal.FindFirst("account")?.Value;
            var name = actor.Principal.Identity?.Name;
            return !string.IsNullOrWhiteSpace(acct) && !string.IsNullOrWhiteSpace(name) && !string.Equals(acct, name, StringComparison.OrdinalIgnoreCase)
                ? $"{name}（{acct}）"
                : (acct ?? name ?? "已驗證員工");
        }
        return AI.SQG.Host.Components.WorkbenchLabels.Subject(actor.Subject);
    }

    public static string RoleLabel(IdentityRole role) => role switch
    {
        IdentityRole.QualityReviewer => "品質審核（Gate 1 / Gate 2）",
        IdentityRole.RdAcceptance => "RD 驗收（Gate 3）",
        IdentityRole.ReleaseApprover => "最終結案授權（獨立結案）",
        IdentityRole.RoleAdmin => "審核資格管理員（RoleAdmin）",
        _ => role.ToString()
    };
}
