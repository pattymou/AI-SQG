using System.Text.Json;
using AI.SQG.Design.Contracts;
using AI.SQG.Reviews.Application;
using AI.SQG.SharedKernel;

namespace AI.SQG.Host;

file sealed record CaseMeta(
    DateTimeOffset UpdatedAt,
    string State,
    int Step,
    bool AiDesign,
    bool AiCode,
    bool HasReport,
    int ConfirmedVer,
    int HumanDecisions,
    bool Deleted);

public sealed record WorkbenchCaseItem(
    DevelopmentCard Card,
    DateTimeOffset UpdatedAt,
    string DesignState,
    int WizardStep,
    bool HasRealAiDesign,
    bool HasRealAiCodeReview,
    bool HasCodeReport,
    int ConfirmedDesignVersion,
    int HumanDecisionCount,
    bool IsTestData)
{
    public string StageTab =>
        Card.Closed ? "closed" :
        Card.Progress is "品質待人工確認" or "等待使用驗收" or "等待授權結案" or "設計待確認" ? "human-review" :
        Card.Progress is "程式需要修正" or "程式資料待補充" ? "code-review" :
        Card.Progress == "開發中" ? "developing" :
        (DesignState == "Draft" && WizardStep <= 1) || Card.Progress == "需求整理中" ? "intake" :
        "design";

    public string DirectHref => Card.Progress switch
    {
        "開發中" or "程式需要修正" or "程式資料待補充" => $"/work/{Card.Project}/{Card.Intake}/code",
        "品質待人工確認" => $"/work/{Card.Project}/{Card.Intake}/report",
        "等待使用驗收" => $"/work/{Card.Project}/{Card.Intake}/acceptance",
        "等待授權結案" => $"/work/{Card.Project}/{Card.Intake}/closure",
        _ => $"/work/{Card.Project}/{Card.Intake}"
    };

    public string ActionLabel => Card.Progress switch
    {
        "需求整理中" => "整理需求",
        "需求待補充" => WizardStep >= 2 ? "進入 AI 設計" : "補充需求",
        "設計草案待確認" => "檢視設計草稿",
        "設計待工程師確認" => "確認設計",
        "設計已確認（DEV）" => "開始開發",
        "設計待確認" => "查看案件",
        "開發中" => "上傳程式碼",
        "程式需要修正" or "程式資料待補充" => "修正並重送",
        "品質待人工確認" => "查看審查",
        "等待使用驗收" => "前往驗收",
        "等待授權結案" => "前往結案",
        "已結案（DEV）" => "查看紀錄",
        _ => "進入案件"
    };

    /// <summary>
    /// Allowed ONLY for the case creator (engineer) BEFORE the case enters human review or receives any human decision.
    /// Once submitted to human review (設計待確認 / 品質待人工確認 / 等待使用驗收 / 等待授權結案 / 已結案) or reviewed by a human, deletion is permanently blocked.
    /// </summary>
    public bool CanDelete(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject) || Card.Owner != subject || (subject != "dev-engineer" && !subject.StartsWith("csit:", StringComparison.Ordinal))) return false;
        if (Card.Closed) return false;
        if (DesignState == "AwaitingHuman") return false;
        if (HumanDecisionCount > 0) return false;
        if (Card.Progress is "設計待確認" or "品質待人工確認" or "等待使用驗收" or "等待授權結案" or "已結案（DEV）") return false;
        return true;
    }

    public string DeleteDisabledReason(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject) || Card.Owner != subject) return "僅原建立工程師可刪除案件";
        if (Card.Closed || Card.Progress == "已結案（DEV）") return "案件已結案，不可刪除";
        if (DesignState == "AwaitingHuman" || HumanDecisionCount > 0
            || Card.Progress is "設計待確認" or "品質待人工確認" or "等待使用驗收" or "等待授權結案")
            return "已進入人工審核，不可刪除";
        return "目前狀態不可刪除";
    }

    public bool NeedsMyAction(string subject)
    {
        if (Card.Closed) return false;
        return subject switch
        {
            "dev-engineer" => Card.Owner == subject && Card.Progress is
                "需求整理中" or "需求待補充" or "設計草案待確認" or "設計待工程師確認" or "設計已確認（DEV）"
                or "開發中" or "程式需要修正" or "程式資料待補充",
            var s when s.StartsWith("csit:", StringComparison.Ordinal) => Card.Owner == subject && Card.Progress is
                "需求整理中" or "需求待補充" or "設計草案待確認" or "設計待工程師確認" or "設計已確認（DEV）"
                or "開發中" or "程式需要修正" or "程式資料待補充",
            "dev-reviewer" => Card.Progress is "品質待人工確認" or "設計待確認",
            "dev-acceptance" => Card.Progress == "等待使用驗收",
            "dev-release" => Card.Progress == "等待授權結案",
            _ => false
        };
    }
}

public sealed record DesignFileProvenance(
    int VersionNumber,
    string FileName,
    string? ConfirmedBy,
    DateTimeOffset? ConfirmedAt,
    bool HasRealAiDesign,
    string[] SourceDocuments);

public sealed class WorkbenchCaseIndex(
    DevelopmentWorkbench workbench,
    IDataSessions sessions,
    ICurrentActor actor,
    IWorkspaceAuthorization authorization,
    IHostEnvironment env)
{
    public const string DeletedAction = "CaseDeletedByEngineer";
    private readonly string _manifestPath = Path.Combine(env.ContentRootPath, "artifacts/local-secrets/dev-synthetic-cases.json");

    public IReadOnlyList<WorkbenchCaseItem> ListAll()
    {
        var cards = workbench.List();
        if (cards.Count == 0) return [];

        var testKeys = LoadRegisteredTestKeys();
        var meta = new Dictionary<(Guid, Guid), CaseMeta>();

        using (var s = sessions.Open(authorization.Require(actor, WorkspaceAction.Read)))
        {
            var rows = s.Query(@"
                SELECT
                    c.project_id::text,
                    c.intake_id::text,
                    c.state,
                    c.wizard_step::text,
                    coalesce(
                        (SELECT max(al.recorded_at) FROM governance.audit_log al WHERE al.project_id = c.project_id),
                        i.created_at
                    )::text AS updated_at,
                    EXISTS(SELECT 1 FROM design.design_artifact a WHERE a.project_id = c.project_id AND a.intake_id = c.intake_id AND a.author_subject = 'DGX-AI-DESIGN/1.0')::text AS has_ai_design,
                    EXISTS(SELECT 1 FROM design.design_artifact a WHERE a.project_id = c.project_id AND a.intake_id = c.intake_id AND a.author_subject = 'DGX-AI-CODE/1.0')::text AS has_ai_code,
                    EXISTS(SELECT 1 FROM reviews.review_case rc2 WHERE rc2.project_id = c.project_id AND rc2.intake_id = c.intake_id AND rc2.gate = 'Gate2')::text AS has_report,
                    coalesce((SELECT max(v.version) FROM design.design_version v JOIN design.design_baseline b ON (b.project_id, b.design_version_id) = (v.project_id, v.id) WHERE v.project_id = c.project_id AND v.intake_id = c.intake_id), 0)::text AS confirmed_ver,
                    coalesce((SELECT count(*) FROM governance.approval ap JOIN design.design_version dv ON (dv.project_id, dv.id) = (ap.project_id, ap.design_version_id) WHERE dv.project_id = c.project_id AND dv.intake_id = c.intake_id), 0)::text AS human_decisions,
                    EXISTS(SELECT 1 FROM governance.audit_log al WHERE al.project_id = c.project_id AND al.target_id = c.intake_id AND al.action = 'CaseDeletedByEngineer')::text AS is_deleted
                FROM reviews.review_case c
                JOIN design.requirement_intake i ON (i.project_id, i.id) = (c.project_id, c.intake_id)
                WHERE c.gate = 'Gate1'
            ");
            foreach (var r in rows)
            {
                var key = (Guid.Parse(r[0]!), Guid.Parse(r[1]!));
                var upd = DateTimeOffset.TryParse(r[4], out var dto) ? dto : DateTimeOffset.UtcNow;
                meta[key] = new CaseMeta(
                    upd,
                    r[2] ?? "Draft",
                    int.TryParse(r[3], out var step) ? step : 1,
                    r[5] == "t" || r[5] == "true",
                    r[6] == "t" || r[6] == "true",
                    r[7] == "t" || r[7] == "true",
                    int.TryParse(r[8], out var ver) ? ver : 0,
                    int.TryParse(r[9], out var dec) ? dec : 0,
                    r[10] == "t" || r[10] == "true"
                );
            }
        }

        var result = new List<WorkbenchCaseItem>(cards.Count);
        foreach (var card in cards)
        {
            var key = (card.Project, card.Intake);
            var m = meta.TryGetValue(key, out var found)
                ? found
                : new CaseMeta(DateTimeOffset.UtcNow, "Draft", 1, false, false, false, 0, 0, false);
            if (m.Deleted) continue;
            result.Add(new WorkbenchCaseItem(
                card,
                m.UpdatedAt,
                m.State,
                m.Step,
                m.AiDesign,
                m.AiCode,
                m.HasReport,
                m.ConfirmedVer,
                m.HumanDecisions,
                testKeys.Contains(key)));
        }
        return result.OrderByDescending(x => x.UpdatedAt).ToArray();
    }

    public bool IsDeleted(Guid projectId, Guid intakeId)
    {
        using var s = sessions.Open(authorization.Require(actor, WorkspaceAction.Read));
        return s.Query(
            "SELECT 1 FROM governance.audit_log WHERE project_id=$1::uuid AND target_id=$2::uuid AND action=$3 LIMIT 1",
            projectId.ToString(), intakeId.ToString(), DeletedAction
        ).Count > 0;
    }

    public bool CanDeleteCase(Guid projectId, Guid intakeId)
    {
        var item = ListAll().FirstOrDefault(x => x.Card.Project == projectId && x.Card.Intake == intakeId);
        return item is not null && item.CanDelete(actor.Subject);
    }

    public void DeleteCase(Guid projectId, Guid intakeId)
    {
        authorization.Require(actor, WorkspaceAction.AuthorDraft);
        var item = ListAll().FirstOrDefault(x => x.Card.Project == projectId && x.Card.Intake == intakeId);
        if (item is null)
            throw new InvalidOperationException("找不到此案件或案件已刪除。");
        var subject = authorization.Require(actor, WorkspaceAction.AuthorDraft);
        if (!item.CanDelete(subject))
            throw new UnauthorizedAccessException("此案件已進入人工審核或已結案，依治理規範不可刪除。");

        using var s = sessions.Open(subject);
        var digest = Contract.Hash($"case-deleted:{projectId}:{intakeId}:{subject}");
        s.Query("SELECT governance.record_dev_event($1::uuid,$2,$3::uuid,$4)", projectId.ToString(), DeletedAction, intakeId.ToString(), digest);
        s.Commit();
    }

    public DesignFileProvenance? ReadDesignFileProvenance(Guid projectId, Guid intakeId)
    {
        using var s = sessions.Open(authorization.Require(actor, WorkspaceAction.Read));
        var rows = s.Query(@"
            SELECT v.version::text, coalesce(b.confirmed_by, a.human_subject_id), coalesce(b.confirmed_at, a.decided_at)::text
            FROM design.design_baseline b
            JOIN design.design_version v ON (v.project_id, v.id) = (b.project_id, b.design_version_id)
            LEFT JOIN governance.approval a ON (a.project_id, a.id) = (b.project_id, b.approval_id)
            WHERE b.project_id = $1::uuid AND v.intake_id = $2::uuid
              AND (b.baseline_kind = 'EngineerConfirmedDEV' OR a.decision = 'Approved')
            ORDER BY v.version DESC
            LIMIT 1
        ", projectId.ToString(), intakeId.ToString());
        if (rows.Count == 0) return null;
        var r = rows[0];
        var ver = int.TryParse(r[0], out var vn) ? vn : 1;
        DateTimeOffset? confirmedAt = DateTimeOffset.TryParse(r[2], out var dt) ? dt : null;
        var hasAi = s.Query("SELECT 1 FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject='DGX-AI-DESIGN/1.0' LIMIT 1", projectId.ToString(), intakeId.ToString()).Count > 0;
        var docs = s.Query("SELECT DISTINCT object_key FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND kind <> 'AiOutput'", projectId.ToString(), intakeId.ToString())
            .Select(x => Path.GetFileName(x[0] ?? "")).Where(x => !string.IsNullOrEmpty(x)).ToArray();
        return new DesignFileProvenance(ver, $"開發設計-v{ver}.md", r[1], confirmedAt, hasAi, docs);
    }

    private HashSet<(Guid, Guid)> LoadRegisteredTestKeys()
    {
        var set = new HashSet<(Guid, Guid)>();
        if (!File.Exists(_manifestPath)) return set;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(_manifestPath));
            if (doc.RootElement.TryGetProperty("cases", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.TryGetProperty("project", out var pEl) && item.TryGetProperty("intake", out var iEl)
                        && Guid.TryParse(pEl.GetString(), out var p) && Guid.TryParse(iEl.GetString(), out var i))
                    {
                        set.Add((p, i));
                    }
                }
            }
        }
        catch { }
        return set;
    }
}
