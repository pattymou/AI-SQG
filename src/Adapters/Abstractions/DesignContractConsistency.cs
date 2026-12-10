using System.Text.RegularExpressions;

namespace AI.SQG.Adapters.Abstractions;

// Minimal, verifiable structured development contracts (optional for small simple cases).
public sealed record AiFieldSpec(
    string Name,
    string Type,
    bool Required = true,
    string Constraints = "");

public sealed record AiEnumContract(
    string Id,
    string Name,
    string[] Values,
    string SourceEvidence);

public sealed record AiRequiredAtomicOperation(
    string Id,
    string CapabilityId,
    string Name,
    string AllowedRoles,
    string ExpectedInputSummary,
    string ExpectedOutputSummary,
    bool IsCore,
    bool HasUnresolvedRule,
    string SourceEvidence)
{
    public string SourceLocation { get; init; } = "";
    public string TriggerCondition { get; init; } = "";
    public string UnresolvedBusinessCondition { get; init; } = "";
    public bool Stage1Origin { get; init; } = false;
    public string Disposition { get; init; } = "Retained"; // Retained | MergedInto:<id> | Excluded | AddedByStage2
    public string DispositionReason { get; init; } = "";
}

public sealed record AiMissingSourceItem(
    string Id,
    string Kind, // UnmappedRequirement | UnhandledBranch | MissingErrorRecovery | UnimplementedConfirmedDecision | UnsourcedAiOperation
    string SourceLocation,
    string SourceQuote,
    string Description,
    string SuggestedFix,
    bool IsBlocking);

public sealed record AiSourceCompletenessAudit(
    string AuditStatus, // Verified | Incomplete | Unverified
    int SourceRequiredOperationCount,
    int IdentifiedAtomicOperationCount,
    int ContractedOperationCount,
    int AssertedOperationCount,
    AiMissingSourceItem[] MissingSourceItems,
    string EmptyOperationListJustification,
    string EvidenceSummary);

public sealed record AiArchitecturalScopeProfile(
    bool RequiresAuthOrRoles,
    bool RequiresPersistenceOrDb,
    bool RequiresStateMachine,
    bool RequiresExternalSystems,
    bool RequiresMultiImplReplaceability,
    bool IsMinimalLocalTool,
    string Summary);

public sealed record AiDtoContract(
    string Id,
    string Name,
    AiFieldSpec[] Fields,
    string SourceEvidence);

public sealed record AiParameterSpec(
    string Name,
    string Type,
    bool Required = true);

public sealed record AiOperationContract(
    string Id,
    string OwnerModule,
    string Name,
    string ActorOrRole,
    AiParameterSpec[] Parameters,
    string ReturnType,
    string[] ErrorCodes,
    string IdempotencyScope,
    bool IsAsync,
    string SourceEvidence,
    string[] CapabilityIds)
{
    public string AtomicOperationId {get;init;}="";
    public string InputDto {get;init;}="";
    public string OutputDto {get;init;}="";
}

public sealed record AiErrorCodeSpec(
    string Code,
    string Meaning,
    string Category,
    bool Retryable,
    string RecoveryAction,
    string SourceEvidence);

public sealed record AiStateTransition(
    string FromState,
    string ToState,
    string Trigger,
    string AllowedRoles = "",
    bool IsRollback = false);

public sealed record AiBusinessInvariantSpec(
    string Id,
    string RuleStatement,
    string Scope,
    string ConcurrencyProtection,
    bool RequiresHistoricalLog,
    string SourceEvidence);

public sealed record AiAcceptanceAssertionSpec(
    string Id,
    string CapabilityOrDecisionRef,
    string Given,
    string When,
    string Then,
    string ExpectedErrorCode,
    string SourceEvidence);

public sealed record AiContractConsistencyFinding(
    string Id,
    string Category,
    string IssueKind,
    string Severity,
    string Location,
    string SourceEvidence,
    string Description,
    string SuggestedFix,
    string VerifiedBy,
    bool IsBlocking);

public sealed record AiContractRepairRecord(
    int PassNumber,
    string[] TargetedFindingIds,
    string[] RepairedSections,
    int ResolvedCount,
    int RemainingCount,
    string Summary);

public sealed record AiContractCoverageSummary(
    int RequiredAtomicOperationCount,
    int CoveredAtomicOperationCount,
    int ReferencedDtoCount,
    int DefinedDtoCount,
    bool EnumAndStateConsistent,
    int EnumStateDefectCount,
    int ConfirmedDecisionCount,
    int CoveredDecisionCount,
    int MajorContradictionCount,
    string[] MissingCriticalInfoItems,
    bool MeetsCompleteCoreSpecGate,
    string Summary)
{
    public int SourceRequiredOperationCount { get; init; } = RequiredAtomicOperationCount;
    public int AssertedOperationCount { get; init; } = 0;
    public string SourceAuditStatus { get; init; } = "NotRun"; // Verified | Incomplete | Unverified | NotRun
    public int MissingSourceCount { get; init; } = 0;
}

public sealed record ContractModuleRef(
    string Name,
    string ModuleRole,
    string SharedInterface,
    string Dependencies,
    string InterfaceContract);

// Pure deterministic cross-section contract consistency validator & overall coverage gate (100% domain-agnostic).
// Structural defects are verified mathematically in C#; semantic business nuances remain for DGX analysis.
public static class DesignContractConsistencyValidator
{
    private static readonly HashSet<string> BuiltInTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "string", "str", "text", "int", "int32", "int64", "long", "short", "byte", "bytes", "byte[]",
        "decimal", "double", "float", "number", "numeric", "bool", "boolean", "guid", "uuid",
        "datetime", "datetimeoffset", "date", "dateonly", "timeonly", "timespan", "timestamp",
        "stream", "file", "object", "any", "void", "unit", "json", "enum", "dictionary", "map", "record", "result", "task", "ok"
    };

    private static readonly HashSet<string> InfraDependencies = new(StringComparer.OrdinalIgnoreCase)
    {
        "HttpClient", "SmtpClient", "Configuration", "IConfiguration", "Logger", "ILogger",
        "IClock", "Clock", "Database", "DbContext", "ObjectStorage", "FileStorage", "FileSystem",
        "Cache", "MessageQueue", "EventBus", "無", "None", "N/A"
    };

    private static readonly HashSet<string> TerminalStateNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Completed", "Cancelled", "Canceled", "Closed", "Rejected", "Archived", "Resolved",
        "Failed", "NoShow", "Expired", "Deleted", "Done", "Terminated", "Refunded", "Voided", "Disabled"
    };

    public static bool IsSmallSimpleCase(AiDesignBlueprint bp, IReadOnlyList<ContractModuleRef>? activeModules = null)
    {
        var modCount = activeModules is { Count: > 0 } ? activeModules.Count : bp.SuggestedModules.Length;
        var hasExternalCap = bp.RequiredCapabilities.Any(c =>
            !string.IsNullOrWhiteSpace(c.ExternalDependency) &&
            !c.ExternalDependency.Contains("無", StringComparison.Ordinal) &&
            !c.ExternalDependency.Equals("None", StringComparison.OrdinalIgnoreCase) &&
            !c.ExternalDependency.Equals("N/A", StringComparison.OrdinalIgnoreCase));
        return modCount <= 2
            && bp.SharedInterfaces.Length == 0
            && bp.CoreDataModels.Length == 0
            && bp.StateLifecycles.Length == 0
            && bp.BusinessInvariants.Length == 0
            && bp.RequiredAtomicOperations.Length == 0
            && !hasExternalCap;
    }

    public static AiArchitecturalScopeProfile DetectArchitecturalScopeProfile(
        string? requirementText,
        AiDesignBlueprint? bp = null,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions = null)
    {
        var raw = string.Join("\n", new[]
        {
            requirementText ?? "",
            bp?.RequirementSummary ?? "",
            string.Join("\n", (confirmedDecisions ?? []).Select(d => $"{d.QuestionText} {d.Answer}"))
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

        bool ExplicitNeg(string pattern) => Regex.IsMatch(raw, pattern, RegexOptions.IgnoreCase);
        bool Positive(string pattern) => Regex.IsMatch(raw, pattern, RegexOptions.IgnoreCase);

        var negAuth = ExplicitNeg(@"(?:無權限|不需權限|無帳號|不需帳號|不需登入|無登入|無身分驗證|無角色|no\s+auth|no\s+rbac|no\s+login|single[- ]user)");
        var negDb = ExplicitNeg(@"(?:無資料庫|不需資料庫|免資料庫|無持久化|no\s+database|no\s+db|stateless\s+cli)");
        var negState = ExplicitNeg(@"(?:無狀態機|不需狀態機|無狀態流轉|no\s+state\s*machine)");
        var negExt = ExplicitNeg(@"(?:無外部系統|無網路|不連網|純離線|無第三方|no\s+network|no\s+external)");

        var hasAuthPos = Positive(@"(?:權限|角色|登入|帳號|管理者|管理員|審核者|操作員|一般員工|租戶|RBAC|OIDC|SSO|JWT|authorization|permission|role|admin|tenant|multi[- ]user)") ||
            (bp?.RequiredAtomicOperations.Any(a => !string.IsNullOrWhiteSpace(a.AllowedRoles) &&
                !a.AllowedRoles.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                !a.AllowedRoles.Equals("無", StringComparison.OrdinalIgnoreCase) &&
                !a.AllowedRoles.Equals("Any", StringComparison.OrdinalIgnoreCase) &&
                !a.AllowedRoles.Equals("LocalUser", StringComparison.OrdinalIgnoreCase)) ?? false);

        var hasDbPos = Positive(@"(?:資料庫|資料表|儲存|歷史紀錄|歷程|查詢紀錄|主檔|累計|SQL|PostgreSQL|MySQL|Mongo|database|persist|repository|audit\s*log|table)") ||
            (bp?.CoreDataModels.Length > 0);

        var hasStatePos = Positive(@"(?:狀態機|狀態轉換|生命週期|簽核|審核|核准|駁回|鎖定|停用|維修中|取消|逾時|重試|state\s*machine|lifecycle|status\s*transition|workflow)") ||
            (bp?.StateLifecycles.Length > 0);

        var hasExtPos = Positive(@"(?:外部系統|外部\s*API|閘道|第三方|硬體|設備|儀器|通訊協定|串接|Email|Teams|SMTP|Webhook|REST\s*API|HTTP|gateway|device|controller|adapter|sensor|ITSM)") ||
            (bp?.SharedInterfaces.Length > 0) ||
            (bp?.RequiredCapabilities.Any(c => !string.IsNullOrWhiteSpace(c.ExternalDependency) &&
                !c.ExternalDependency.Contains("無", StringComparison.Ordinal) &&
                !c.ExternalDependency.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                !c.ExternalDependency.Equals("N/A", StringComparison.OrdinalIgnoreCase)) ?? false);

        var hasMultiImpl = !negExt && Positive(@"(?:可替換|更換廠牌|多家|多種工具|不同協定|不同提供者|抽象介面|plugin|provider|swappable|replaceable|adapter)");
        var explicitLocalTool = Positive(@"(?:單機\s*CLI|極簡單機|指令工具|命令列工具|command[- ]line\s+tool|standalone\s+cli|local\s+utility|純文字檔|標準輸出)");

        var isMinimal = (negAuth && negDb && negState && negExt) ||
                        (explicitLocalTool && !hasAuthPos && !hasDbPos && !hasStatePos && !hasExtPos && !hasMultiImpl);

        // Only forbid a layer when explicitly negated in source OR verified as a minimal local tool!
        var hasAuth = !negAuth && (!isMinimal || hasAuthPos);
        var hasDb = !negDb && (!isMinimal || hasDbPos);
        var hasState = !negState && (!isMinimal || hasStatePos);
        var hasExt = !negExt && (!isMinimal || hasExtPos);
        var summary = $"Auth/RBAC={(hasAuth ? "是" : "否")}｜DB={(hasDb ? "是" : "否")}｜StateMachine={(hasState ? "是" : "否")}｜External={(hasExt ? "是" : "否")}｜Replaceable={(hasMultiImpl ? "是" : "否")}｜MinimalTool={(isMinimal ? "是" : "否")}";
        return new AiArchitecturalScopeProfile(hasAuth, hasDb, hasState, hasExt, hasMultiImpl, isMinimal, summary);
    }

    public static (AiRequiredAtomicOperation[] Reconciled, AiContractConsistencyFinding[] ReconciliationFindings) ReconcileStage1AndStage2AtomicOperations(
        AiRequiredAtomicOperation[] stage1Ops,
        AiRequiredAtomicOperation[] stage2Ops)
    {
        var findings = new List<AiContractConsistencyFinding>();
        var seq = 0;
        var s1 = stage1Ops ?? [];
        var s2 = stage2Ops ?? [];
        if (s1.Length == 0 && s2.Length == 0)
            return ([], []);

        var result = new List<AiRequiredAtomicOperation>();
        var matchedS2Indices = new HashSet<int>();
        var s2Ids = new HashSet<string>(s2.Select(x => x.Id), StringComparer.OrdinalIgnoreCase);

        foreach (var op1 in s1)
        {
            var idx = -1;
            for (var i = 0; i < s2.Length; i++)
            {
                if (matchedS2Indices.Contains(i)) continue;
                if (s2[i].Id.Equals(op1.Id, StringComparison.OrdinalIgnoreCase) ||
                    NormalizeOpName(s2[i].Name).Equals(NormalizeOpName(op1.Name), StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }

            if (idx >= 0)
            {
                matchedS2Indices.Add(idx);
                var op2 = s2[idx];
                var disp = string.IsNullOrWhiteSpace(op2.Disposition) ? "Retained" : op2.Disposition.Trim();
                var isMergedOrExcluded = disp.StartsWith("MergedInto:", StringComparison.OrdinalIgnoreCase) ||
                                         disp.Equals("Excluded", StringComparison.OrdinalIgnoreCase);
                if (isMergedOrExcluded)
                {
                    var validTarget = !disp.StartsWith("MergedInto:", StringComparison.OrdinalIgnoreCase) ||
                                      s2Ids.Contains(disp["MergedInto:".Length..].Trim());
                    if (string.IsNullOrWhiteSpace(op2.DispositionReason) || !validTarget)
                    {
                        findings.Add(new AiContractConsistencyFinding(
                            $"S1-{++seq:D3}", "Stage1OperationDropped", "DesignContradiction", "High",
                            $"AtomicOp:{op1.Id} ({op1.Name})",
                            string.IsNullOrWhiteSpace(op1.SourceLocation) ? op1.SourceEvidence : $"{op1.SourceLocation}｜{op1.SourceEvidence}",
                            $"Stage 2 將 Stage 1 盤點之原始操作「{op1.Id} {op1.Name}」標記為「{disp}」，但未提供有效合併目標或來源理由，已依防靜默刪除規則還原保留。",
                            $"若需合併或排除「{op1.Id}」，必須指定有效目標操作 ID 並附上原始需求依據；否則應保留並補齊操作契約。",
                            "DeterministicCSharp", true));
                        result.Add(op1 with { Stage1Origin = true, Disposition = "Retained" });
                    }
                    else
                    {
                        result.Add(op2 with
                        {
                            Id = op1.Id,
                            Stage1Origin = true,
                            SourceLocation = string.IsNullOrWhiteSpace(op2.SourceLocation) ? op1.SourceLocation : op2.SourceLocation,
                            SourceEvidence = string.IsNullOrWhiteSpace(op2.SourceEvidence) ? op1.SourceEvidence : op2.SourceEvidence,
                            TriggerCondition = string.IsNullOrWhiteSpace(op2.TriggerCondition) ? op1.TriggerCondition : op2.TriggerCondition
                        });
                    }
                }
                else
                {
                    result.Add(op2 with
                    {
                        Id = op1.Id,
                        Stage1Origin = true,
                        Disposition = "Retained",
                        SourceLocation = string.IsNullOrWhiteSpace(op2.SourceLocation) ? op1.SourceLocation : op2.SourceLocation,
                        SourceEvidence = string.IsNullOrWhiteSpace(op2.SourceEvidence) ? op1.SourceEvidence : op2.SourceEvidence,
                        TriggerCondition = string.IsNullOrWhiteSpace(op2.TriggerCondition) ? op1.TriggerCondition : op2.TriggerCondition,
                        UnresolvedBusinessCondition = string.IsNullOrWhiteSpace(op2.UnresolvedBusinessCondition) ? op1.UnresolvedBusinessCondition : op2.UnresolvedBusinessCondition
                    });
                }
            }
            else
            {
                // Stage 2 silently dropped a Stage 1 atomic operation -> RESTORE it & record blocking finding!
                result.Add(op1 with { Stage1Origin = true, Disposition = "Retained" });
                findings.Add(new AiContractConsistencyFinding(
                    $"S1-{++seq:D3}", "Stage1OperationDropped", "DesignContradiction", "High",
                    $"AtomicOp:{op1.Id} ({op1.Name})",
                    string.IsNullOrWhiteSpace(op1.SourceLocation) ? op1.SourceEvidence : $"{op1.SourceLocation}｜{op1.SourceEvidence}",
                    $"Stage 2 靜默刪除了 Stage 1 從原始來源盤點出的操作「{op1.Id} {op1.Name}」（來源：{op1.SourceEvidence}），系統已自動還原並要求補齊對應操作契約或給出明確合併／排除理由。",
                    $"為「{op1.Id} {op1.Name}」補齊 operationContracts，或提供具來源證據的 MergedInto／Excluded 理由。",
                    "DeterministicCSharp", op1.IsCore));
            }
        }

        // Preserve Stage 2 additions ONLY if backed by concrete source evidence; flag unsourced fabrications
        for (var i = 0; i < s2.Length; i++)
        {
            if (matchedS2Indices.Contains(i)) continue;
            var op2 = s2[i];
            var hasEvidence = !string.IsNullOrWhiteSpace(op2.SourceEvidence) &&
                              !op2.SourceEvidence.Trim().Equals("待補", StringComparison.OrdinalIgnoreCase) &&
                              !op2.SourceEvidence.Trim().Equals("N/A", StringComparison.OrdinalIgnoreCase);
            if (!hasEvidence && string.IsNullOrWhiteSpace(op2.SourceLocation))
            {
                findings.Add(new AiContractConsistencyFinding(
                    $"S1-{++seq:D3}", "UnsourcedAiOperation", "DesignContradiction", "Medium",
                    $"AtomicOp:{op2.Id} ({op2.Name})",
                    "Stage 2 新增操作（無原始來源）",
                    $"Stage 2 新增了未出現於 Stage 1 且缺少原始需求來源依據的操作「{op2.Id} {op2.Name}」，疑似 AI 依通用 CRUD 模板自行臆測補造。",
                    $"請補充原始需求／流程節點來源依據，或移除未經需求授權之補造操作。",
                    "DeterministicCSharp", false));
            }
            result.Add(op2 with
            {
                Stage1Origin = false,
                Disposition = string.IsNullOrWhiteSpace(op2.Disposition) || op2.Disposition == "Retained" ? "AddedByStage2" : op2.Disposition
            });
        }

        return (result.ToArray(), findings.ToArray());
    }

    public static bool IsOverEngineeredEnumForScope(AiEnumContract e, AiArchitecturalScopeProfile scope)
    {
        if (scope.RequiresAuthOrRoles) return false;
        var n = (e.Name ?? "").Trim();
        return Regex.IsMatch(n, @"(?:Role|Permission|AccessLevel|Auth|Privilege)", RegexOptions.IgnoreCase) ||
               e.Values.Any(v => v.Equals("ADMIN", StringComparison.OrdinalIgnoreCase) || v.Equals("USER", StringComparison.OrdinalIgnoreCase) || v.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsOverEngineeredDtoForScope(AiDtoContract d, AiArchitecturalScopeProfile scope)
    {
        if (scope.RequiresAuthOrRoles) return false;
        var n = (d.Name ?? "").Trim();
        return Regex.IsMatch(n, @"(?:ActorContext|UserContext|AuthContext|RoleDto|PermissionDto|LoginRequest|TokenDto)", RegexOptions.IgnoreCase);
    }

    public static (AiContractConsistencyFinding[] Findings, AiContractCoverageSummary Coverage) ValidateWithCoverage(
        AiDesignBlueprint bp,
        IReadOnlyList<ContractModuleRef>? activeModules = null,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions = null,
        string? requirementText = null,
        AiSourceCompletenessAudit? sourceAudit = null)
    {
        var findings = Validate(bp, activeModules, confirmedDecisions, requirementText, sourceAudit);
        var coverage = EvaluateOverallCoverage(bp, activeModules, confirmedDecisions, findings, requirementText, sourceAudit);
        return (findings, coverage);
    }

    public static AiContractConsistencyFinding[] Validate(
        AiDesignBlueprint bp,
        IReadOnlyList<ContractModuleRef>? activeModules = null,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions = null,
        string? requirementText = null,
        AiSourceCompletenessAudit? sourceAudit = null)
    {
        var findings = new List<AiContractConsistencyFinding>();
        var seq = 0;
        void Add(string category, string issueKind, string severity, string location, string sourceEvidence, string description, string suggestedFix, bool isBlocking)
        {
            var id = $"CC-{++seq:D3}";
            if (findings.Any(f => f.Category == category && f.Location.Equals(location, StringComparison.OrdinalIgnoreCase) && f.Description.Equals(description, StringComparison.OrdinalIgnoreCase)))
                return;
            findings.Add(new AiContractConsistencyFinding(
                id, category, issueKind, severity, location,
                string.IsNullOrWhiteSpace(sourceEvidence) ? "跨章節契約檢查" : sourceEvidence,
                description, suggestedFix, "DeterministicCSharp", isBlocking));
        }

        var modules = activeModules is { Count: > 0 }
            ? activeModules
            : bp.SuggestedModules.Select(m => new ContractModuleRef(m.Name, m.ModuleRole, m.SharedInterface, m.Dependencies, m.InterfaceContract)).ToArray();

        var moduleNames = new HashSet<string>(modules.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
        var sharedIfNames = new HashSet<string>(bp.SharedInterfaces.Select(s => s.InterfaceName), StringComparer.OrdinalIgnoreCase);
        var adapterNames = new HashSet<string>(
            modules.Where(m => m.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) ||
                               m.Name.Contains("Adapter", StringComparison.OrdinalIgnoreCase) ||
                               bp.SharedInterfaces.Any(si => si.ConcreteAdapters.Any(a => a.Trim().Equals(m.Name, StringComparison.OrdinalIgnoreCase))))
                   .Select(m => m.Name),
            StringComparer.OrdinalIgnoreCase);

        var scopeProfile = DetectArchitecturalScopeProfile(requirementText, bp, confirmedDecisions);
        var hasSubstantiveNonMinimalReq = !string.IsNullOrWhiteSpace(requirementText) && requirementText.Trim().Length >= 40 && !scopeProfile.IsMinimalLocalTool;
        var isSmall = scopeProfile.IsMinimalLocalTool || (!hasSubstantiveNonMinimalReq && IsSmallSimpleCase(bp, modules));

        // ---------------------------------------------------------------------
        // CHECK 0: Stable Unique Contract IDs (no duplicate IDs after incremental merges!)
        // ---------------------------------------------------------------------
        void CheckDuplicateIds(string section, IEnumerable<string> ids)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in ids.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                var id = raw.Trim();
                if (!seen.Add(id))
                {
                    Add("DuplicateContractId", "DesignContradiction", "High",
                        $"{section}:{id}",
                        $"{section} 識別碼清冊",
                        $"契約章節「{section}」出現重複識別碼「{id}」，將破壞跨章節穩定追溯關係。",
                        $"保留既有項目之原始識別碼，僅為新增項目指派下一個未使用的穩定識別碼。",
                        isBlocking: true);
                }
            }
        }
        CheckDuplicateIds("EnumContracts", bp.EnumContracts.Select(x => x.Id));
        CheckDuplicateIds("RequiredAtomicOperations", bp.RequiredAtomicOperations.Select(x => x.Id));
        CheckDuplicateIds("DtoContracts", bp.DtoContracts.Select(x => x.Id));
        CheckDuplicateIds("OperationContracts", bp.OperationContracts.Select(x => x.Id));
        CheckDuplicateIds("CoreDataModels", bp.CoreDataModels.Select(x => x.Id));
        CheckDuplicateIds("StateLifecycles", bp.StateLifecycles.Select(x => x.Id));
        CheckDuplicateIds("BusinessInvariants", bp.BusinessInvariants.Select(x => x.Id));
        CheckDuplicateIds("AcceptanceAssertions", bp.AcceptanceAssertions.Select(x => x.Id));

        // Build known type registry: CoreDataModels + DtoContracts + EnumContracts + StateLifecycles + inline Enum names
        var dataModelNames = new HashSet<string>(bp.CoreDataModels.Select(m => m.EntityName.Trim()), StringComparer.OrdinalIgnoreCase);
        var dtoByName = new Dictionary<string, AiDtoContract>(StringComparer.OrdinalIgnoreCase);
        foreach (var dto in bp.DtoContracts)
        {
            if (string.IsNullOrWhiteSpace(dto.Name)) continue;
            dtoByName[dto.Name.Trim()] = dto;
        }
        var enumByName = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var ec in bp.EnumContracts)
        {
            if (string.IsNullOrWhiteSpace(ec.Name) || ec.Values.Length == 0) continue;
            enumByName[ec.Name.Trim()] = new HashSet<string>(ec.Values.Select(v => v.Trim()).Where(v => v.Length > 0), StringComparer.OrdinalIgnoreCase);
        }

        var knownTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in dataModelNames) knownTypes.Add(n);
        foreach (var n in dtoByName.Keys) knownTypes.Add(n);
        foreach (var n in enumByName.Keys) knownTypes.Add(n);
        foreach (var sl in bp.StateLifecycles) knownTypes.Add(sl.EntityName.Trim());
        var enumScanText = string.Join(" ",
            bp.CoreDataModels.Select(m => m.KeyFields)
              .Concat(bp.SharedInterfaces.Select(s => s.ContractOperations))
              .Concat(bp.DtoContracts.SelectMany(d => d.Fields.Select(f => f.Type))));
        foreach (Match em in Regex.Matches(enumScanText, @"\b([A-Z][A-Za-z0-9]*(?:Status|Role|State|Type|Mode|Level|Kind|Category|Action))\b"))
            knownTypes.Add(em.Groups[1].Value);

        var errorCodesDefined = new HashSet<string>(bp.ErrorCodeCatalog.Select(e => e.Code.Trim()), StringComparer.OrdinalIgnoreCase);

        // ---------------------------------------------------------------------
        // CHECK 1: Orchestrator direct coupling to concrete Adapter & undefined dependencies
        // ---------------------------------------------------------------------
        foreach (var mod in modules)
        {
            var isOrch = mod.ModuleRole.Equals("Orchestrator", StringComparison.OrdinalIgnoreCase) ||
                         mod.Name.Contains("Orchestrator", StringComparison.OrdinalIgnoreCase) ||
                         mod.Name.Contains("Coordinator", StringComparison.OrdinalIgnoreCase);
            var depTokens = ParseDependencyTokens(mod.Dependencies);

            foreach (var dep in depTokens)
            {
                if (isOrch && adapterNames.Contains(dep))
                {
                    var expectedPort = bp.SharedInterfaces.FirstOrDefault(si =>
                        si.ConcreteAdapters.Any(a => a.Trim().Equals(dep, StringComparison.OrdinalIgnoreCase)))?.InterfaceName
                        ?? modules.FirstOrDefault(m => m.Name.Equals(dep, StringComparison.OrdinalIgnoreCase))?.SharedInterface;
                    var fix = !string.IsNullOrWhiteSpace(expectedPort)
                        ? $"將「{mod.Name}」的相依對象由具體 Adapter「{dep}」改為抽象介面「{expectedPort}」（依賴反轉原則）。"
                        : $"為「{dep}」定義共用抽象介面（Port）並讓「{mod.Name}」僅依賴該抽象介面。";
                    Add("OrchestratorAdapterCoupling", "DesignContradiction", "High",
                        $"Module:{mod.Name} -> {dep}",
                        $"模組清單 {mod.Name}.Dependencies",
                        $"編排模組「{mod.Name}」直接耦合具體外部實作「{dep}」，未依賴抽象介面契約。",
                        fix, isBlocking: true);
                }
                else if (dep.StartsWith('I') && dep.Length >= 3 && char.IsUpper(dep[1]) &&
                         !sharedIfNames.Contains(dep) && !moduleNames.Contains(dep) &&
                         !InfraDependencies.Contains(dep) && !dep.EndsWith("Repository", StringComparison.OrdinalIgnoreCase) &&
                         !dep.EndsWith("Service", StringComparison.OrdinalIgnoreCase) && !dep.EndsWith("Lock", StringComparison.OrdinalIgnoreCase))
                {
                    Add("UndefinedDependency", "MissingContract", "High",
                        $"Module:{mod.Name} -> {dep}",
                        $"模組清單 {mod.Name}.Dependencies",
                        $"模組「{mod.Name}」相依於未定義的抽象介面「{dep}」（未出現在 sharedInterfaces 或模組清單中）。",
                        $"於 sharedInterfaces 補齊介面「{dep}」的操作契約與實作 Adapter，或修正相依名稱。",
                        isBlocking: true);
                }
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 2: Canonical Enum Consistency Across CoreDataModels, StateLifecycles, DtoContracts, OperationContracts
        // (Zero silent alias guessing: e.g. User vs Employee or InUse vs CheckedIn MUST match explicitly!)
        // ---------------------------------------------------------------------
        var canonicalEnumSets = new Dictionary<string, (HashSet<string> Values, string Source)>(StringComparer.OrdinalIgnoreCase);
        foreach (var ec in bp.EnumContracts.Where(e => !string.IsNullOrWhiteSpace(e.Name) && e.Values.Length > 0))
            canonicalEnumSets[ec.Name.Trim()] = (new HashSet<string>(ec.Values.Select(v => v.Trim()).Where(v => v.Length > 0), StringComparer.OrdinalIgnoreCase), $"EnumContract:{ec.Name}");
        foreach (var sl in bp.StateLifecycles.Where(s => !string.IsNullOrWhiteSpace(s.EntityName) && s.States.Length > 0))
        {
            var statusKey = $"{sl.EntityName.Trim()}Status";
            var slVals = new HashSet<string>(sl.States.Select(v => v.Trim()).Where(v => v.Length > 0), StringComparer.OrdinalIgnoreCase);
            if (canonicalEnumSets.TryGetValue(statusKey, out var existingEnum))
            {
                if (!existingEnum.Values.SetEquals(slVals))
                {
                    Add("EnumDefinitionDrift", "DesignContradiction", "High",
                        $"Enum:{statusKey} vs StateLifecycle:{sl.EntityName}",
                        $"{existingEnum.Source} vs 狀態機 {sl.EntityName}",
                        $"列舉「{statusKey}」成員（{string.Join(", ", existingEnum.Values)}）與狀態機「{sl.EntityName}」狀態清單（{string.Join(", ", slVals)}）不一致。",
                        $"以單一權威列舉「{statusKey}」為準，同步修正狀態機與列舉成員集合。",
                        isBlocking: true);
                }
            }
            else
            {
                canonicalEnumSets[statusKey] = (slVals, $"StateLifecycle:{sl.EntityName}");
            }
        }

        // Extract inline Enum(a, b, c) definitions from CoreDataModels & DtoContracts and compare per semantic concept
        var conceptEnums = new Dictionary<string, List<(string Location, HashSet<string> Values)>>(StringComparer.OrdinalIgnoreCase);
        void RecordConceptEnum(string conceptKey, string location, HashSet<string> vals)
        {
            if (vals.Count == 0) return;
            if (!conceptEnums.TryGetValue(conceptKey, out var list))
            {
                list = [];
                conceptEnums[conceptKey] = list;
            }
            list.Add((location, vals));
        }
        foreach (var kv in canonicalEnumSets)
        {
            var cKey = NormalizeEnumConceptKey(kv.Key);
            RecordConceptEnum(cKey, kv.Value.Source, kv.Value.Values);
        }
        foreach (var dm in bp.CoreDataModels)
        {
            foreach (Match m in Regex.Matches(dm.KeyFields ?? "", @"([A-Za-z][A-Za-z0-9_]*)\s*[:：]\s*Enum\s*\(([^)]+)\)", RegexOptions.IgnoreCase))
            {
                var field = m.Groups[1].Value.Trim();
                var vals = ParseEnumMembers(m.Groups[2].Value);
                var cKey = NormalizeEnumConceptKey(field.Equals("Role", StringComparison.OrdinalIgnoreCase) ? "Role" : $"{dm.EntityName}{field}");
                RecordConceptEnum(cKey, $"DataModel:{dm.EntityName}.{field}", vals);
            }
        }
        foreach (var dto in bp.DtoContracts)
        {
            var dtoBase = Regex.Replace(dto.Name, @"(?:Request|Response|Result|Summary)?Dto$", "", RegexOptions.IgnoreCase);
            foreach (var f in dto.Fields)
            {
                var em = Regex.Match(f.Type ?? "", @"Enum\s*\(([^)]+)\)", RegexOptions.IgnoreCase);
                if (!em.Success) continue;
                var vals = ParseEnumMembers(em.Groups[1].Value);
                var cKey = NormalizeEnumConceptKey(f.Name.Equals("Role", StringComparison.OrdinalIgnoreCase) ? "Role" : $"{dtoBase}{f.Name}");
                RecordConceptEnum(cKey, $"DTO:{dto.Name}.{f.Name}", vals);
            }
        }

        foreach (var kv in conceptEnums)
        {
            var entries = kv.Value;
            if (entries.Count < 2) continue;
            var baseline = entries[0];
            for (var i = 1; i < entries.Count; i++)
            {
                var other = entries[i];
                // For Role enum, ActorContext may legitimately add "System" scheduler ONLY if all domain roles from baseline exist!
                var isRoleConcept = kv.Key.Equals("Role", StringComparison.OrdinalIgnoreCase);
                var baselineWithoutSys = baseline.Values.Where(v => !v.Equals("System", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var otherWithoutSys = other.Values.Where(v => !v.Equals("System", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var matches = isRoleConcept
                    ? baselineWithoutSys.SetEquals(otherWithoutSys)
                    : baseline.Values.SetEquals(other.Values);
                if (!matches)
                {
                    Add("EnumDefinitionDrift", "DesignContradiction", "High",
                        $"EnumDrift:{kv.Key} ({baseline.Location} vs {other.Location})",
                        $"{baseline.Location} vs {other.Location}",
                        $"跨章節列舉「{kv.Key}」成員集合矛盾：{baseline.Location} 定義為 [{string.Join(", ", baseline.Values)}]，但 {other.Location} 定義為 [{string.Join(", ", other.Values)}]（禁止靜默猜測名稱別名等價）。",
                        $"在 enumContracts 建立單一權威列舉定義，並讓資料模型、DTO、狀態機與操作契約統一引用完全一致之成員名稱。",
                        isBlocking: true);
                }
            }
        }

        // Validate OperationContracts.ActorOrRole against canonical Role enum (when Role enum exists!)
        if (conceptEnums.TryGetValue("Role", out var roleDefs) && roleDefs.Count > 0)
        {
            var canonicalRoles = new HashSet<string>(roleDefs[0].Values, StringComparer.OrdinalIgnoreCase);
            canonicalRoles.Add("System");
            foreach (var op in bp.OperationContracts)
            {
                if (string.IsNullOrWhiteSpace(op.ActorOrRole) || op.ActorOrRole.Trim() is "—" or "-" or "無" or "Any" or "All") continue;
                var opRoles = Regex.Matches(op.ActorOrRole, @"\b([A-Za-z][A-Za-z0-9_]*)\b")
                    .Select(m => m.Groups[1].Value)
                    .Where(r => r is not ("or" or "and" or "only" or "Role" or "Any" or "All"))
                    .ToArray();
                var invalidRoles = opRoles.Where(r => !canonicalRoles.Contains(r)).ToArray();
                if (invalidRoles.Length > 0)
                {
                    Add("EnumDefinitionDrift", "DesignContradiction", "High",
                        $"Operation:{op.OwnerModule}.{op.Name}.ActorOrRole ({string.Join(",", invalidRoles)})",
                        $"權威角色列舉（{roleDefs[0].Location}）vs 操作契約 {op.Id}",
                        $"操作「{op.OwnerModule}.{op.Name}」使用未定義於權威角色列舉的角色名稱「{string.Join("、", invalidRoles)}」（權威角色為 [{string.Join(", ", roleDefs[0].Values)}]）。",
                        $"將操作允許角色統一改為權威角色列舉成員（不可混用未映射別名）。",
                        isBlocking: true);
                }
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 3: DTO definitions (empty fields) & CoreDataModels dangling entity references
        // ---------------------------------------------------------------------
        foreach (var dto in bp.DtoContracts)
        {
            if (dto.Fields.Length == 0 || dto.Fields.All(f => string.IsNullOrWhiteSpace(f.Name) || string.IsNullOrWhiteSpace(f.Type)))
            {
                Add("MissingEntityOrDto", "MissingContract", "High",
                    $"DTO:{dto.Name}",
                    dto.SourceEvidence,
                    $"DTO「{dto.Name}」缺少具體欄位名稱與型別定義，開發者無法直接建構資料契約。",
                    $"為「{dto.Name}」補齊所有欄位名稱、型別、是否必填與檢核約束。",
                    isBlocking: true);
            }
        }

        foreach (var dm in bp.CoreDataModels)
        {
            var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in dm.ReferencedEntities)
                if (!string.IsNullOrWhiteSpace(r)) refs.Add(r.Trim());
            foreach (Match rm in Regex.Matches(dm.Relationships ?? "", @"(?:1:N|N:1|1:1|M:N|與|to|with)\s*(?:與|to|with)?\s*([A-Z][A-Za-z0-9_]{2,})"))
            {
                var target = rm.Groups[1].Value.Trim();
                if (!target.Equals(dm.EntityName, StringComparison.OrdinalIgnoreCase) && !BuiltInTypes.Contains(target))
                    refs.Add(target);
            }
            foreach (var target in refs)
            {
                if (!dataModelNames.Contains(target))
                {
                    Add("MissingEntityOrDto", "DesignContradiction", "High",
                        $"DataModel:{dm.EntityName}.Relationships -> {target}",
                        string.IsNullOrWhiteSpace(dm.SourceEvidence) ? $"資料模型 {dm.EntityName}" : dm.SourceEvidence,
                        $"資料模型「{dm.EntityName}」關聯引用了未定義的實體「{target}」（coreDataModels 中不存在該實體）。",
                        $"在 coreDataModels 補齊實體「{target}」定義，或將關聯名稱修正為已定義之實際實體名稱。",
                        isBlocking: true);
                }
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 4: OperationContracts vs DTOs / ErrorCodes / Result<T> Envelope / OwnerModules / RBAC
        // ---------------------------------------------------------------------
                var hasRbacModel = scopeProfile.RequiresAuthOrRoles && (
                           bp.CoreDataModels.Any(dm => dm.KeyFields.Contains("Role", StringComparison.OrdinalIgnoreCase)) ||
                           bp.EnumContracts.Any(e => e.Name.Contains("Role", StringComparison.OrdinalIgnoreCase)) ||
                           (bp.SecurityPermissionsAndErrors?.Contains("RBAC", StringComparison.OrdinalIgnoreCase) ?? false));

        if (!scopeProfile.RequiresAuthOrRoles)
        {
            foreach (var e in bp.EnumContracts.Where(x => IsOverEngineeredEnumForScope(x, scopeProfile)))
            {
                Add("OverEngineeredArtifact", "DesignContradiction", "High",
                    $"Enum:{e.Name}", e.SourceEvidence,
                    $"原始需求明確不含帳號或權限控制，但設計中出現無來源支持的角色／權限列舉「{e.Name}（{string.Join(", ", e.Values)}）」，屬於過度設計。",
                    $"移除未經需求授權之角色／權限列舉「{e.Name}」及相關權限欄位，保持單純設計。",
                    isBlocking: true);
            }
            foreach (var d in bp.DtoContracts.Where(x => IsOverEngineeredDtoForScope(x, scopeProfile)))
            {
                Add("OverEngineeredArtifact", "DesignContradiction", "Medium",
                    $"DTO:{d.Name}", d.SourceEvidence,
                    $"原始需求不含帳號或權限控制，但設計中自行加入了權限上下文 DTO「{d.Name}」，屬於過度設計。",
                    $"移除非必要之權限上下文 DTO「{d.Name}」。",
                    isBlocking: false);
            }
        }

        if (!isSmall && bp.OperationContracts.Length == 0 && modules.Count >= 3)
        {
            var referencedDtosInSignatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sig in modules.Select(m => m.InterfaceContract).Concat(bp.SharedInterfaces.Select(s => s.ContractOperations)))
            {
                foreach (Match dm in Regex.Matches(sig ?? "", @"\b([A-Z][A-Za-z0-9]*(?:Dto|DTO|Request|Response|Command|Query|Input|Output|Payload|Report|Result))\b(?!\s*\()"))
                {
                    var name = dm.Groups[1].Value;
                    if (!name.Equals("Result", StringComparison.OrdinalIgnoreCase))
                        referencedDtosInSignatures.Add(name);
                }
            }
            var undefinedDtos = referencedDtosInSignatures.Where(d => !knownTypes.Contains(d)).ToArray();
            if (undefinedDtos.Length > 0)
            {
                Add("MissingEntityOrDto", "MissingContract", "High",
                    "DtoContracts",
                    "介面契約簽章",
                    $"介面契約引用了未定義欄位結構的 DTO：{string.Join("、", undefinedDtos)}。",
                    $"於 dtoContracts 逐一定義 {string.Join("、", undefinedDtos)} 的欄位名稱、型別、必填與檢核條件。",
                    isBlocking: true);
            }
        }

        var usesResultEnvelope = bp.OperationContracts.Any(o => o.ReturnType.Contains("Result<", StringComparison.OrdinalIgnoreCase));
        foreach (var op in bp.OperationContracts)
        {
            var loc = $"Operation:{op.OwnerModule}.{op.Name}";
            if (!string.IsNullOrWhiteSpace(op.OwnerModule) && !moduleNames.Contains(op.OwnerModule) && !sharedIfNames.Contains(op.OwnerModule))
            {
                Add("SignatureDtoMismatch", "DesignContradiction", "High",
                    loc, op.SourceEvidence,
                    $"操作契約「{op.Name}」指定之負責模組「{op.OwnerModule}」不存在於模組或共用介面清單中。",
                    $"將 ownerModule 修正為有效採納之模組或共用介面名稱。",
                    isBlocking: true);
            }

            // Envelope consistency: if sibling ops use Result<T> and this op declares ErrorCodes yet returns bare DTO -> mismatch!
            if (usesResultEnvelope && op.ErrorCodes.Length > 0 && !op.ReturnType.Contains("Result<", StringComparison.OrdinalIgnoreCase) && !op.ReturnType.Equals("Result", StringComparison.OrdinalIgnoreCase))
            {
                Add("SignatureDtoMismatch", "DesignContradiction", "High",
                    $"{loc} (ReturnType:{op.ReturnType})",
                    op.SourceEvidence,
                    $"操作「{op.OwnerModule}.{op.Name}」宣告錯誤碼 [{string.Join(", ", op.ErrorCodes)}]，卻回傳裸型別「{op.ReturnType}」而非統一封裝 `Result<{op.ReturnType}>`，與同系統其餘操作契約不一致。",
                    $"將回傳型別統一改為 `Result<{op.ReturnType}>` 以一致傳遞錯誤碼。",
                    isBlocking: true);
            }

            var typeRefs = op.Parameters.Select(p => (Kind: $"參數 {p.Name}", TypeExpr: p.Type))
                .Append((Kind: "回傳型別", TypeExpr: op.ReturnType));
            foreach (var (kind, typeExpr) in typeRefs)
            {
                foreach (var customType in ExtractCustomTypeNames(typeExpr))
                {
                    if (!knownTypes.Contains(customType))
                    {
                        Add("MissingEntityOrDto", "MissingContract", "High",
                            $"{loc} ({kind}: {customType})",
                            op.SourceEvidence,
                            $"操作「{op.OwnerModule}.{op.Name}」的{kind}引用了未定義的 DTO／實體「{customType}」。",
                            $"於 dtoContracts 或 coreDataModels 補齊「{customType}」的完整欄位與型別定義。",
                            isBlocking: true);
                    }
                }
            }

            foreach (var code in op.ErrorCodes.Where(c => !string.IsNullOrWhiteSpace(c)))
            {
                if (!errorCodesDefined.Contains(code.Trim()))
                {
                    Add("MissingErrorCodeDefinition", "MissingContract", "High",
                        $"{loc} (ErrorCode:{code.Trim()})",
                        op.SourceEvidence,
                        $"操作「{op.OwnerModule}.{op.Name}」宣告錯誤碼「{code.Trim()}」，但統一錯誤碼清冊（errorCodeCatalog）中未定義其語意與恢復行為。",
                        $"於 errorCodeCatalog 補齊「{code.Trim()}」的語意、分類、是否可重試與恢復動作。",
                        isBlocking: true);
                }
            }

            var isExternalAdapterOp = adapterNames.Contains(op.OwnerModule) || sharedIfNames.Contains(op.OwnerModule);
            if (hasRbacModel && !isExternalAdapterOp && string.IsNullOrWhiteSpace(op.ActorOrRole) &&
                !op.Parameters.Any(p => p.Name.Contains("actor", StringComparison.OrdinalIgnoreCase) ||
                                        p.Name.Contains("user", StringComparison.OrdinalIgnoreCase) ||
                                        p.Name.Contains("role", StringComparison.OrdinalIgnoreCase) ||
                                        p.Name.Contains("caller", StringComparison.OrdinalIgnoreCase) ||
                                        p.Type.Contains("Actor", StringComparison.OrdinalIgnoreCase)))
            {
                Add("SignatureDtoMismatch", "MissingContract", "High",
                    loc, op.SourceEvidence,
                    $"系統已啟用 RBAC 權限控制，但操作「{op.OwnerModule}.{op.Name}」未指定允許角色（actorOrRole）或操作者上下文參數。",
                    $"於操作契約明確標註 actorOrRole（須與權威角色列舉一致）或加入操作者身分上下文參數。",
                    isBlocking: true);
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 4B (Cross-Contract A): SharedInterfaces.ContractOperations & Module InterfaceContract DTOs + Port Dependencies
        // ---------------------------------------------------------------------
        var dtoSuffixRegex = new Regex(@"(?:Dto|Request|Response|Result|Payload|Context|Command|Query|Record|Report|Spec|Summary|Info|Event|Filter|Criteria|Item|Token)$", RegexOptions.IgnoreCase);
        void CheckTextualInterfaceDtos(string location, string sourceEvidence, string contractText, bool requireDtoSuffixOrReturn)
        {
            if (string.IsNullOrWhiteSpace(contractText)) return;
            var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(contractText, @"(?:->|:\s*)\s*([A-Za-z0-9_]+(?:<[A-Za-z0-9_<>,\s\?]+>)?(?:\[\])?)"))
            {
                foreach (var t in ExtractCustomTypeNames(m.Groups[1].Value))
                    candidates.Add(t);
            }
            var textWithoutMethodNames = Regex.Replace(contractText, @"\b[A-Za-z_][A-Za-z0-9_]*\s*\(", "(");
            foreach (var t in ExtractCustomTypeNames(textWithoutMethodNames))
            {
                if (!requireDtoSuffixOrReturn || dtoSuffixRegex.IsMatch(t))
                    candidates.Add(t);
            }
            foreach (var t in candidates)
            {
                if (knownTypes.Contains(t) || moduleNames.Contains(t) || sharedIfNames.Contains(t) || adapterNames.Contains(t)) continue;
                if (t.StartsWith("I", StringComparison.Ordinal) && t.Length > 2 && char.IsUpper(t[1])) continue; // interface name
                Add("MissingEntityOrDto", "MissingContract", "High",
                    $"{location} (引用型別:{t})",
                    sourceEvidence,
                    $"介面契約「{location}」引用了自訂 DTO／資料模型「{t}」，但在 dtoContracts、coreDataModels 與 enumContracts 中皆找不到正式定義。",
                    $"於 dtoContracts 或 coreDataModels 補齊「{t}」的完整欄位與型別定義。",
                    isBlocking: true);
            }
        }

        foreach (var si in bp.SharedInterfaces)
        {
            CheckTextualInterfaceDtos($"SharedInterface:{si.InterfaceName}", si.BusinessPurpose, si.ContractOperations, requireDtoSuffixOrReturn: true);
        }
        foreach (var m in modules)
        {
            if (string.IsNullOrWhiteSpace(m.InterfaceContract)) continue;
            // Only flag explicit *Dto / *Request / *Response / *Result types referenced in active module prose if not covered by authoritative ops
            var modIfaceWithoutMethodNames = Regex.Replace(m.InterfaceContract, @"\b[A-Za-z_][A-Za-z0-9_]*\s*\(", "(");
            foreach (var t in ExtractCustomTypeNames(modIfaceWithoutMethodNames).Where(x => dtoSuffixRegex.IsMatch(x)))
            {
                if (knownTypes.Contains(t) || moduleNames.Contains(t) || sharedIfNames.Contains(t) || adapterNames.Contains(t)) continue;
                Add("MissingEntityOrDto", "MissingContract", "High",
                    $"Module:{m.Name}.InterfaceContract (引用型別:{t})",
                    $"模組 {m.Name} 介面契約",
                    $"模組「{m.Name}」之介面契約引用了自訂型別「{t}」，但在 dtoContracts、coreDataModels 與 enumContracts 中皆找不到正式定義。",
                    $"於 dtoContracts 補齊「{t}」定義，或同步更新模組介面契約以與權威 operationContracts 一致。",
                    isBlocking: true);
            }
        }

        // Cross-check CapabilityMappings collaborating external adapters against PrimaryModule declared dependencies (catches missing Port like ITicketingAdapter)
        foreach (var cm in bp.CapabilityMappings)
        {
            if (string.IsNullOrWhiteSpace(cm.PrimaryModule) || cm.CollaboratingModules.Length == 0) continue;
            var primaryMod = modules.FirstOrDefault(m => m.Name.Equals(cm.PrimaryModule.Trim(), StringComparison.OrdinalIgnoreCase));
            if (primaryMod is null) continue;
            var primaryDeps = ParseDependencyTokens(primaryMod.Dependencies);
            foreach (var collab in cm.CollaboratingModules)
            {
                var adapterMod = modules.FirstOrDefault(m => m.Name.Equals(collab.Trim(), StringComparison.OrdinalIgnoreCase));
                if (adapterMod is null || string.IsNullOrWhiteSpace(adapterMod.SharedInterface)) continue;
                var portName = adapterMod.SharedInterface.Trim();
                if (!primaryDeps.Contains(portName, StringComparer.OrdinalIgnoreCase) &&
                    !primaryMod.Dependencies.Contains(portName, StringComparison.OrdinalIgnoreCase))
                {
                    Add("MissingModuleDependency", "DesignContradiction", "High",
                        $"Module:{primaryMod.Name}.Dependencies (缺漏抽象介面:{portName})",
                        $"能力對照 {cm.CapabilityId} ({cm.CapabilityName})",
                        $"功能對照指明「{primaryMod.Name}」需透過外部實作「{adapterMod.Name}」承接能力「{cm.CapabilityId}」，但「{primaryMod.Name}」的模組相依清單遺漏抽象介面「{portName}」。",
                        $"於「{primaryMod.Name}」之相依清單補齊抽象介面「{portName}」（嚴禁直接相依具體 Adapter）。",
                        isBlocking: true);
                }
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 5: Atomic Operation Coverage + Stage 1 Preservation + Role Completeness
        // ---------------------------------------------------------------------
        if (bp.Stage1AtomicOperations.Length > 0)
        {
            var (_, s1Findings) = ReconcileStage1AndStage2AtomicOperations(bp.Stage1AtomicOperations, bp.RequiredAtomicOperations);
            foreach (var sf in s1Findings)
                Add(sf.Category, sf.IssueKind, sf.Severity, sf.Location, sf.SourceEvidence, sf.Description, sf.SuggestedFix, sf.IsBlocking);
        }
        // ---------------------------------------------------------------------
        if (!isSmall && bp.RequiredAtomicOperations.Length > 0)
        {
            foreach (var aop in bp.RequiredAtomicOperations.Where(x => x.IsCore && !x.HasUnresolvedRule && !IsMergedOrExcluded(x)))
            {
                var matchedOp = FindMatchingOperationContract(aop, bp.OperationContracts);
                if (matchedOp is null)
                {
                    Add("MissingAtomicOperationContract", "MissingContract", "High",
                        $"AtomicOp:{aop.Id} ({aop.Name} / {aop.CapabilityId})",
                        string.IsNullOrWhiteSpace(aop.SourceLocation) ? aop.SourceEvidence : $"{aop.SourceLocation}｜{aop.SourceEvidence}",
                        $"原需求盤點之核心原子操作「{aop.Id} {aop.Name}」（隸屬能力 {aop.CapabilityId}）缺少對應的結構化操作契約（不可因同能力已有其他操作如 Create 即宣稱完整）。",
                        $"於 operationContracts 補齊「{aop.Name}」（atomicOperationId={aop.Id}）之負責模組、角色、輸入／回傳 DTO 與錯誤碼。",
                        isBlocking: true);
                }
                else if (scopeProfile.RequiresAuthOrRoles &&
                         !string.IsNullOrWhiteSpace(aop.AllowedRoles) &&
                         string.IsNullOrWhiteSpace(matchedOp.ActorOrRole))
                {
                    Add("MissingOperationRole", "MissingContract", "High",
                        $"Operation:{matchedOp.OwnerModule}.{matchedOp.Name}.ActorOrRole",
                        $"原子操作 {aop.Id} 允許角色：{aop.AllowedRoles}",
                        $"操作契約「{matchedOp.OwnerModule}.{matchedOp.Name}」之允許角色欄位（actorOrRole）為空，與對應原子操作「{aop.Id}」宣告的角色限制「{aop.AllowedRoles}」不一致。",
                        $"於 operationContracts 的「{matchedOp.Id}」補齊 actorOrRole（須與權威角色列舉一致）。",
                        isBlocking: true);
                }
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 6: StateLifecycles — undefined states, duplicate triggers, dead-ends, rollback conflicts
        // ---------------------------------------------------------------------
        foreach (var sl in bp.StateLifecycles)
        {
            var declaredStates = new HashSet<string>(sl.States.Select(s => s.Trim()).Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
            var transitions = new List<(string From, string To, string Trigger, bool IsRollback)>();
            foreach (var t in sl.Transitions)
            {
                if (!string.IsNullOrWhiteSpace(t.FromState) && !string.IsNullOrWhiteSpace(t.ToState))
                    transitions.Add((t.FromState.Trim(), t.ToState.Trim(), (t.Trigger ?? "").Trim(), t.IsRollback));
            }
            if (transitions.Count == 0)
            {
                foreach (var raw in sl.AllowedTransitions)
                {
                    foreach (Match tm in Regex.Matches(raw ?? "", @"([A-Za-z][A-Za-z0-9_]*)\s*(?:->|→)\s*([A-Za-z][A-Za-z0-9_]*)(?:\s*[（(]([^）)]+)[）)])?"))
                        transitions.Add((tm.Groups[1].Value.Trim(), tm.Groups[2].Value.Trim(), tm.Groups[3].Value.Trim(), false));
                }
            }

            foreach (var (from, to, _, _) in transitions)
            {
                if (declaredStates.Count > 0 && !declaredStates.Contains(from))
                {
                    Add("UndefinedStateOrTransition", "DesignContradiction", "High",
                        $"StateLifecycle:{sl.EntityName} ({from} -> {to})",
                        string.IsNullOrWhiteSpace(sl.SourceEvidence) ? $"狀態機 {sl.EntityName}" : sl.SourceEvidence,
                        $"狀態機「{sl.EntityName}」的轉換規則使用了未宣告的起始狀態「{from}」。",
                        $"將「{from}」加入 states 清單或修正為已宣告之合法狀態名稱。",
                        isBlocking: true);
                }
                if (declaredStates.Count > 0 && !declaredStates.Contains(to))
                {
                    Add("UndefinedStateOrTransition", "DesignContradiction", "High",
                        $"StateLifecycle:{sl.EntityName} ({from} -> {to})",
                        string.IsNullOrWhiteSpace(sl.SourceEvidence) ? $"狀態機 {sl.EntityName}" : sl.SourceEvidence,
                        $"狀態機「{sl.EntityName}」的轉換規則使用了未宣告的目標狀態「{to}」。",
                        $"將「{to}」加入 states 清單或修正為已宣告之合法狀態名稱。",
                        isBlocking: true);
                }
            }

            // Catch chained ambiguous duplicate triggers (e.g. A -> B (X) AND B -> C (X) with identical trigger!)
            foreach (var t1 in transitions.Where(t => !string.IsNullOrWhiteSpace(t.Trigger) && t.Trigger.Length >= 3))
            {
                var dupChain = transitions.FirstOrDefault(t2 =>
                    t2.From.Equals(t1.To, StringComparison.OrdinalIgnoreCase) &&
                    !t2.To.Equals(t1.From, StringComparison.OrdinalIgnoreCase) &&
                    t2.Trigger.Equals(t1.Trigger, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(dupChain.From))
                {
                    Add("UndefinedStateOrTransition", "DesignContradiction", "High",
                        $"StateLifecycle:{sl.EntityName} ({t1.From}->{t1.To}->{dupChain.To})",
                        $"狀態機 {sl.EntityName}",
                        $"狀態機「{sl.EntityName}」的連續轉換「{t1.From} -> {t1.To}」與「{dupChain.From} -> {dupChain.To}」共用完全相同的觸發條件「{t1.Trigger}」，造成狀態轉換語意歧義。",
                        $"明確區分兩個轉換的觸發事件（或合併冗餘中間狀態），確保每個觸發事件對應唯一明確的目標狀態。",
                        isBlocking: true);
                }
            }

            var fallbackText = sl.ErrorOrFallbackStates ?? "";
            foreach (Match rbm in Regex.Matches(fallbackText, @"(?:回退至|回滾至|退回至|回復至|revert\s+to|rollback\s+to|fall\s*back\s+to)\s*[「`""']?([A-Za-z][A-Za-z0-9_]*)[」`""']?", RegexOptions.IgnoreCase))
            {
                var targetState = rbm.Groups[1].Value.Trim();
                if (declaredStates.Count > 0 && !declaredStates.Contains(targetState))
                {
                    Add("RollbackStateConflict", "DesignContradiction", "High",
                        $"StateLifecycle:{sl.EntityName}.ErrorOrFallbackStates -> {targetState}",
                        $"狀態機 {sl.EntityName}",
                        $"異常回退策略指定回退至「{targetState}」，但該狀態未宣告於「{sl.EntityName}」狀態清單中。",
                        $"補齊狀態定義或修正異常回退目標狀態名稱。",
                        isBlocking: true);
                }
                else
                {
                    var hasIncomingToRollbackTarget = transitions.Any(t => t.To.Equals(targetState, StringComparison.OrdinalIgnoreCase));
                    if (!hasIncomingToRollbackTarget)
                    {
                        Add("RollbackStateConflict", "DesignContradiction", "High",
                            $"StateLifecycle:{sl.EntityName}.Transitions (missing -> {targetState})",
                            $"狀態機 {sl.EntityName}",
                            $"異常回退策略要求失敗時回退至「{targetState}」，但允許狀態轉換表中缺少任何指向「{targetState}」的合法回退轉換路徑。",
                            $"於「{sl.EntityName}」的 transitions／allowedTransitions 明確補齊失敗回退轉換（標記 isRollback=true）。",
                            isBlocking: true);
                    }
                }
            }

            if (transitions.Count > 0)
            {
                var fromSet = new HashSet<string>(transitions.Select(t => t.From), StringComparer.OrdinalIgnoreCase);
                foreach (var st in declaredStates)
                {
                    if (!fromSet.Contains(st) && !TerminalStateNames.Contains(st) &&
                        (st.Contains("Overtime", StringComparison.OrdinalIgnoreCase) ||
                         st.Contains("Grace", StringComparison.OrdinalIgnoreCase) ||
                         st.Contains("Pending", StringComparison.OrdinalIgnoreCase) ||
                         st.Contains("Hold", StringComparison.OrdinalIgnoreCase) ||
                         st.Contains("Retry", StringComparison.OrdinalIgnoreCase) ||
                         st.Contains("InProgress", StringComparison.OrdinalIgnoreCase) ||
                         st.Contains("Processing", StringComparison.OrdinalIgnoreCase)))
                    {
                        Add("UndefinedStateOrTransition", "MissingContract", "High",
                            $"StateLifecycle:{sl.EntityName} (dead-end:{st})",
                            $"狀態機 {sl.EntityName}",
                            $"狀態機「{sl.EntityName}」的非終止狀態「{st}」缺少任何後續結束或恢復轉換路徑（無出口懸空狀態）。",
                            $"於「{sl.EntityName}」補齊由「{st}」轉出至恢復或終止狀態的合法轉換規則。",
                            isBlocking: true);
                    }
                }
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 7: Rolling time-window invariants require a timestamped historical record entity
        // ---------------------------------------------------------------------
        var rollingWindowRegex = new Regex(@"(\d+\s*(?:天|日|小時|週|月|分鐘|days?|hours?|weeks?|months?)\s*(?:內|以內|滾動|滑動|累計|累積))|((?:rolling|sliding|past|last|within)\s+\d+\s*(?:day|hour|week|month)s?)", RegexOptions.IgnoreCase);
        var hasRollingWindowRule = bp.BusinessInvariants.Any(inv => inv.RequiresHistoricalLog || inv.Scope.Equals("PerTimeWindow", StringComparison.OrdinalIgnoreCase) || rollingWindowRegex.IsMatch(inv.RuleStatement))
            || rollingWindowRegex.IsMatch(bp.RequirementSummary ?? "")
            || (confirmedDecisions is not null && confirmedDecisions.Any(d => rollingWindowRegex.IsMatch(d.Answer)));

        if (hasRollingWindowRule && bp.CoreDataModels.Length > 0)
        {
            var hasTimestampedHistoryEntity = bp.CoreDataModels.Any(dm =>
            {
                var nameLower = dm.EntityName.ToLowerInvariant();
                var fieldsLower = dm.KeyFields.ToLowerInvariant();
                var isDedicatedRecord = nameLower.Contains("record") || nameLower.Contains("history") || nameLower.Contains("event") ||
                                        nameLower.Contains("violation") || nameLower.Contains("entry") || nameLower.Contains("ledger") ||
                                        nameLower.Contains("transaction") || nameLower.Contains("attempt");
                var isNotGenericAuditOnly = !nameLower.Equals("auditlog", StringComparison.OrdinalIgnoreCase);
                var hasTimestamp = fieldsLower.Contains("utc") || fieldsLower.Contains("at") || fieldsLower.Contains("time") || fieldsLower.Contains("date");
                return isDedicatedRecord && isNotGenericAuditOnly && hasTimestamp;
            });
            if (!hasTimestampedHistoryEntity)
            {
                Add("HistoricalWindowModelMissing", "MissingContract", "High",
                    "CoreDataModels (rolling-window history)",
                    "業務不變條件／已確認決策",
                    "需求或業務不變條件包含滾動時間視窗累計規則（例如 N 天內累計次數），但 coreDataModels 僅有純量計數欄位而缺少帶時間戳記的獨立明細紀錄實體，無法正確計算過期與滾動視窗。",
                    "於 coreDataModels 新增帶時間戳記（如 OccurredAtUtc）之明細紀錄實體（如 *Record／*History）並建立與主體的 1:N 關聯。",
                    isBlocking: true);
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 8: Concurrency protection vs time-overlap & actor-scoped business invariants
        // ---------------------------------------------------------------------
        var intervalOverlapRegex = new Regex(@"(?:重疊|撞期|時間區間|時段.{0,8}不可|overlap|time[\s_-]*range|interval)", RegexOptions.IgnoreCase);
        var plainUniqueOnlyRegex = new Regex(@"(?:唯一索引|unique\s+index|unique\s+key)", RegexOptions.IgnoreCase);
        var rangeLockCapableRegex = new Regex(@"(?:exclusion|exclude\s+using|gist|排他約束|範圍鎖|悲觀鎖|for\s+update|serializable|分散式鎖|distributed\s+lock|應用程式鎖|臨界區|semaphore|transaction\s+lock|樂觀鎖|排他鎖)", RegexOptions.IgnoreCase);

        var concurrencyTexts = new List<(string Loc, string Text, string Src)>();
        foreach (var inv in bp.BusinessInvariants)
            concurrencyTexts.Add(($"BusinessInvariant:{inv.Id}", $"{inv.RuleStatement} {inv.ConcurrencyProtection}", inv.SourceEvidence));
        if (!string.IsNullOrWhiteSpace(bp.SecurityPermissionsAndErrors))
            concurrencyTexts.Add(("Section7:SecurityPermissionsAndErrors", bp.SecurityPermissionsAndErrors, "第 7 節安全與異常處理"));
        foreach (var dm in bp.CoreDataModels)
            concurrencyTexts.Add(($"DataModel:{dm.EntityName}.ValidationAndConstraints", dm.ValidationAndConstraints, $"資料模型 {dm.EntityName}"));

        var mentionsOverlapRule = concurrencyTexts.Any(x => intervalOverlapRegex.IsMatch(x.Text)) ||
                                  intervalOverlapRegex.IsMatch(bp.RequirementSummary ?? "");
        if (mentionsOverlapRule)
        {
            foreach (var (loc, text, src) in concurrencyTexts)
            {
                if (plainUniqueOnlyRegex.IsMatch(text) && !rangeLockCapableRegex.IsMatch(text))
                {
                    Add("ConcurrencyConstraintMismatch", "DesignContradiction", "High",
                        loc, src,
                        $"並發保護宣告僅依賴一般資料庫唯一索引（Unique Index）防範任意時間區間重疊；傳統 Unique Index 無法阻擋部分重疊區間（例如 10:00–12:00 與 11:00–13:00）。",
                        "改為明確指定資料庫區間排他約束（如 PostgreSQL EXCLUDE USING gist）、悲觀列鎖（SELECT FOR UPDATE）或受控交易／鎖定策略。",
                        isBlocking: true);
                }
            }
        }

        var hasPerActorCategoryInv = bp.BusinessInvariants.Any(i => i.Scope.Equals("PerActorAndCategory", StringComparison.OrdinalIgnoreCase));
        if (hasPerActorCategoryInv && !string.IsNullOrWhiteSpace(bp.SecurityPermissionsAndErrors))
        {
            var sec = bp.SecurityPermissionsAndErrors;
            if (Regex.IsMatch(sec, @"防止同一時段同類型.{0,6}重複", RegexOptions.IgnoreCase) &&
                !Regex.IsMatch(sec, @"同一(?:位)?(?:員工|使用者|操作者|用戶|actor|user)", RegexOptions.IgnoreCase))
            {
                Add("ConcurrencyConstraintMismatch", "DesignContradiction", "High",
                    "Section7:SecurityPermissionsAndErrors",
                    "業務不變條件 vs 第 7 節並發描述",
                    "第 7 節並發規則寫成「防止同一時段同類型重複」，漏掉「同一使用者／操作者」作用域限制，與 PerActorAndCategory 業務不變條件矛盾。",
                    "明確區分兩條獨立並發保護：(1) 同一資源實體同一時段不可重疊；(2) 同一操作者於同一時段同分類最多佔用上限。",
                    isBlocking: true);
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 9: External operation idempotency key collision & format consistency
        // ---------------------------------------------------------------------
        var externalOps = bp.OperationContracts
            .Where(op => adapterNames.Contains(op.OwnerModule) || sharedIfNames.Contains(op.OwnerModule))
            .Where(op => !op.Name.StartsWith("Get", StringComparison.OrdinalIgnoreCase) &&
                         !op.Name.StartsWith("Check", StringComparison.OrdinalIgnoreCase) &&
                         !op.Name.StartsWith("Query", StringComparison.OrdinalIgnoreCase) &&
                         !op.Name.StartsWith("List", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        foreach (var grp in externalOps.Where(o => !string.IsNullOrWhiteSpace(o.IdempotencyScope))
                                       .GroupBy(o => (Owner: o.OwnerModule.ToLowerInvariant(), Key: o.IdempotencyScope.Trim().ToLowerInvariant())))
        {
            var distinctOps = grp.Select(o => o.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (distinctOps.Length >= 2)
            {
                Add("IdempotencyRetryCollision", "DesignContradiction", "High",
                    $"ExternalOps:{grp.First().OwnerModule} ({string.Join(" / ", distinctOps)})",
                    "外部操作契約與冪等鍵設計",
                    $"外部模組「{grp.First().OwnerModule}」的多個不同變更操作（{string.Join("、", distinctOps)}）共用完全相同的冪等鍵範圍「{grp.First().IdempotencyScope}」，重試或連續操作時將發生鍵值碰撞。",
                    "為每個外部操作設計含操作名稱或步驟識別之複合冪等鍵（例如 `{EntityId}:{OperationName}`），並於外部 Port 契約明確納入 idempotencyKey 參數。",
                    isBlocking: true);
            }
        }

        if (!string.IsNullOrWhiteSpace(bp.SecurityPermissionsAndErrors) && bp.SharedInterfaces.Length > 0)
        {
            var bareIdem = Regex.Match(bp.SecurityPermissionsAndErrors, @"冪等鍵(?:為|是|使用)\s*([A-Za-z][A-Za-z0-9_]*Id)\b(?![:\+\-\/\{])", RegexOptions.IgnoreCase);
            var hasMultiMutatingExternal = bp.SharedInterfaces.Any(si =>
            {
                var ops = Regex.Matches(si.ContractOperations ?? "", @"\b([A-Z][A-Za-z0-9_]*)\s*\(")
                    .Select(m => m.Groups[1].Value)
                    .Where(n => !n.StartsWith("Get", StringComparison.OrdinalIgnoreCase) && !n.StartsWith("Check", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count();
                return ops >= 2;
            });
            if (bareIdem.Success && hasMultiMutatingExternal)
            {
                var bareKey = bareIdem.Groups[1].Value;
                Add("IdempotencyRetryCollision", "DesignContradiction", "High",
                    $"Section7:IdempotencyKey ({bareKey})",
                    "第 7 節外部介面冪等設計",
                    $"第 7 節將所有外部介面冪等鍵籠統設為單一裸識別碼「{bareKey}」，但同一共用介面包含多個不同狀態變更操作，將導致不同操作間冪等鍵碰撞。",
                    $"改為操作作用域複合冪等鍵（如 `{{{bareKey}}}:<Action>`），避免不同外部操作互相覆蓋。",
                    isBlocking: true);
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 10: Cross-section contradictions — Unverified vs OpenRisks, AND Confirmed Decisions re-listed as OpenRisks!
        // ---------------------------------------------------------------------
        var openRisksText = string.Join(" ", bp.OpenQuestionsAndRisks);
        foreach (var si in bp.SharedInterfaces)
        {
            var claimsNoneUnverified = si.UnverifiedCapabilities.Length == 0 ||
                si.UnverifiedCapabilities.All(u => string.IsNullOrWhiteSpace(u) || u.Trim() is "無" or "None" or "N/A");
            if (claimsNoneUnverified && !string.IsNullOrWhiteSpace(openRisksText))
            {
                var purposeTokens = Regex.Matches(si.BusinessPurpose ?? "", @"[\u4e00-\u9fff]{2,4}|[A-Za-z]{4,}")
                    .Select(m => m.Value)
                    .Where(t => t is not ("抽象化" or "操作介面" or "系統" or "服務" or "企業" or "介面" or "契約" or "提供"))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var riskMentionsUnconfirmed = purposeTokens.Any(tok =>
                    Regex.IsMatch(openRisksText, $@"{Regex.Escape(tok)}[^。\n]{{0,24}}(?:尚未確認|待查證|未取得|未確認|待確認)", RegexOptions.IgnoreCase));
                if (riskMentionsUnconfirmed)
                {
                    Add("BusinessRuleContradiction", "DesignContradiction", "Medium",
                        $"SharedInterface:{si.InterfaceName} vs OpenQuestionsAndRisks",
                        $"共用介面 {si.InterfaceName} 與第 9 節風險清單",
                        $"共用介面「{si.InterfaceName}」標示「無待查證外部能力」，但第 9 節風險清單卻列明該外部通道／設定尚未確認，兩章節自相矛盾。",
                        $"同步更新「{si.InterfaceName}.unverifiedCapabilities」列出尚未確認的外部設定或 API 項目。",
                        isBlocking: false);
                }
            }
        }

        // Confirmed decisions MUST NOT reappear as undecided open risks in Section 9!
        if (confirmedDecisions is { Count: > 0 } && bp.OpenQuestionsAndRisks.Length > 0)
        {
            var undecidedRiskRegex = new Regex(@"(?:待決定|尚未決定|進一步討論|待討論|需進一步確認|尚未確定|未定義.*策略|具體策略需)", RegexOptions.IgnoreCase);
            foreach (var risk in bp.OpenQuestionsAndRisks)
            {
                if (string.IsNullOrWhiteSpace(risk) || !undecidedRiskRegex.IsMatch(risk)) continue;
                var normRisk = risk.Replace(" ", "");
                foreach (var (key, qText, ans) in confirmedDecisions)
                {
                    if (string.IsNullOrWhiteSpace(ans)) continue;
                    var keyToken = key.StartsWith("ai:", StringComparison.OrdinalIgnoreCase) ? key[3..] : key;
                    var qTokens = ExtractDecisionKeywords($"{qText} {ans} {keyToken}");
                    var hitCount = qTokens.Count(t => normRisk.Contains(t, StringComparison.OrdinalIgnoreCase));
                    if (hitCount >= 2 || normRisk.Contains(keyToken, StringComparison.OrdinalIgnoreCase))
                    {
                        Add("ConfirmedDecisionContradictedByRisk", "DesignContradiction", "High",
                            $"OpenQuestionsAndRisks vs ConfirmedDecision:{key}",
                            $"已確認決策 {key} vs 第 9 節未決風險",
                            $"第 9 節仍將「{Truncate(risk, 80)}」列為尚未決定的風險，但工程師已於決策「{key}」明確拍板，造成跨章節矛盾。",
                            $"從 openQuestionsAndRisks 移除已拍板之決策項目「{key}」，僅保留真正尚未取得之外部規格或待核對事項。",
                            isBlocking: true);
                        break;
                    }
                }
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 11: Core capabilities & confirmed decisions must have operation contracts and acceptance assertions
        // ---------------------------------------------------------------------
        if (!isSmall && bp.RequiredCapabilities.Length > 0)
        {
            if (bp.OperationContracts.Length > 0)
            {
                foreach (var cap in bp.RequiredCapabilities.Where(c => c.IsCore))
                {
                    var hasOp = bp.OperationContracts.Any(op =>
                        op.CapabilityIds.Any(id => id.Equals(cap.Id, StringComparison.OrdinalIgnoreCase)) ||
                        op.SourceEvidence.Contains(cap.Name, StringComparison.OrdinalIgnoreCase) ||
                        op.SourceEvidence.Contains(cap.Id, StringComparison.OrdinalIgnoreCase));
                    if (!hasOp)
                    {
                        Add("MissingCapabilityContractOrAssertion", "MissingContract", "High",
                            $"Capability:{cap.Id} ({cap.Name})",
                            cap.SourceEvidence,
                            $"核心必要能力「{cap.Id} {cap.Name}」在 operationContracts 中沒有任何對應的方法／API 操作契約。",
                            $"於 operationContracts 補齊承接「{cap.Id} {cap.Name}」的具體操作簽章、輸入輸出與錯誤碼。",
                            isBlocking: true);
                    }
                }
            }

            if (bp.AcceptanceAssertions.Length > 0)
            {
                foreach (var cap in bp.RequiredCapabilities.Where(c => c.IsCore))
                {
                    var hasAssert = bp.AcceptanceAssertions.Any(a =>
                        a.CapabilityOrDecisionRef.Contains(cap.Id, StringComparison.OrdinalIgnoreCase) ||
                        a.CapabilityOrDecisionRef.Contains(cap.Name, StringComparison.OrdinalIgnoreCase) ||
                        a.When.Contains(cap.Name, StringComparison.OrdinalIgnoreCase) ||
                        a.Then.Contains(cap.Name, StringComparison.OrdinalIgnoreCase));
                    if (!hasAssert)
                    {
                        Add("MissingCapabilityContractOrAssertion", "MissingContract", "Medium",
                            $"AcceptanceAssertion:{cap.Id} ({cap.Name})",
                            cap.SourceEvidence,
                            $"核心必要能力「{cap.Id} {cap.Name}」缺少對應之結構化可執行驗收斷言（Given/When/Then）。",
                            $"於 acceptanceAssertions 補齊「{cap.Id} {cap.Name}」之正常與異常驗收斷言。",
                            isBlocking: false);
                    }
                }

                foreach (var a in bp.AcceptanceAssertions)
                {
                    var assertionFull = $"{a.Given} {a.When} {a.Then} {a.ExpectedErrorCode}";
                    // (B1) ExpectedErrorCode must exist in ErrorCodeCatalog
                    var ec = (a.ExpectedErrorCode ?? "").Trim();
                    if (!string.IsNullOrWhiteSpace(ec) && ec is not ("NONE" or "無" or "N/A" or "-") && errorCodesDefined.Count > 0 && !errorCodesDefined.Contains(ec))
                    {
                        Add("MissingErrorCodeDefinition", "MissingContract", "High",
                            $"AcceptanceAssertion:{a.Id} (ErrorCode:{ec})",
                            a.SourceEvidence,
                            $"驗收斷言「{a.Id}」預期錯誤碼「{ec}」，但 errorCodeCatalog 中尚未定義該錯誤碼。",
                            $"於 errorCodeCatalog 補齊錯誤碼「{ec}」的定義。",
                            isBlocking: true);
                    }

                    // (B2) AcceptanceAssertion error codes vs referenced OperationContract.ErrorCodes
                    var mentionedErrCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (!string.IsNullOrWhiteSpace(ec) && errorCodesDefined.Contains(ec)) mentionedErrCodes.Add(ec);
                    foreach (var code in errorCodesDefined)
                    {
                        if (Regex.IsMatch(assertionFull, $@"(?<![A-Za-z0-9_]){Regex.Escape(code)}(?![A-Za-z0-9_])"))
                            mentionedErrCodes.Add(code);
                    }
                    if (mentionedErrCodes.Count > 0 && bp.OperationContracts.Length > 0)
                    {
                        var matchedOps = bp.OperationContracts.Where(op =>
                            Regex.IsMatch(assertionFull, $@"(?<![A-Za-z0-9_]){Regex.Escape(op.Name)}(?![A-Za-z0-9_])", RegexOptions.IgnoreCase)).ToArray();
                        if (matchedOps.Length == 1)
                        {
                            var op = matchedOps[0];
                            foreach (var code in mentionedErrCodes)
                            {
                                if (!op.ErrorCodes.Any(x => x.Equals(code, StringComparison.OrdinalIgnoreCase)))
                                {
                                    Add("AssertionContractMismatch", "DesignContradiction", "High",
                                        $"AcceptanceAssertion:{a.Id} vs Operation:{op.OwnerModule}.{op.Name} (ErrorCode:{code})",
                                        a.SourceEvidence,
                                        $"驗收斷言「{a.Id}」驗證操作「{op.OwnerModule}.{op.Name}」回傳錯誤碼「{code}」，但該操作契約的 errorCodes 並未宣告「{code}」。",
                                        $"於「{op.OwnerModule}.{op.Name}」之 errorCodes 補齊「{code}」，或修正驗收斷言使兩者一致。",
                                        isBlocking: true);
                                }
                            }
                        }
                    }

                    // (B3) AcceptanceAssertion Given/Then state transitions vs StateLifecycles.AllowedTransitions
                    foreach (var sl in bp.StateLifecycles)
                    {
                        var states = sl.States.Select(s => s.Trim()).Where(s => s.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        if (states.Length < 2) continue;
                        var givenStates = states.Where(s => Regex.IsMatch(a.Given ?? "", $@"(?<![A-Za-z0-9_]){Regex.Escape(s)}(?![A-Za-z0-9_])")).ToArray();
                        var thenStates = states.Where(s => Regex.IsMatch(a.Then ?? "", $@"(?<![A-Za-z0-9_]){Regex.Escape(s)}(?![A-Za-z0-9_])")).ToArray();
                        if (givenStates.Length == 1 && thenStates.Length == 1 &&
                            !givenStates[0].Equals(thenStates[0], StringComparison.OrdinalIgnoreCase))
                        {
                            var fromSt = givenStates[0];
                            var toSt = thenStates[0];
                            var legal = sl.Transitions.Any(t =>
                                t.FromState.Trim().Equals(fromSt, StringComparison.OrdinalIgnoreCase) &&
                                t.ToState.Trim().Equals(toSt, StringComparison.OrdinalIgnoreCase));
                            if (!legal)
                            {
                                Add("AssertionStateLifecycleConflict", "DesignContradiction", "High",
                                    $"AcceptanceAssertion:{a.Id} vs StateLifecycle:{sl.EntityName} ({fromSt}->{toSt})",
                                    a.SourceEvidence,
                                    $"驗收斷言「{a.Id}」預期實體「{sl.EntityName}」由狀態「{fromSt}」轉移至「{toSt}」，但 stateLifecycles 並未定義此合法狀態轉移。",
                                    $"於 stateLifecycles 補齊「{fromSt} → {toSt}」之合法轉移（含觸發條件與角色），或修正驗收斷言的前置／目標狀態。",
                                    isBlocking: true);
                            }
                        }

                        // (B4) Creation assertion initial-state conflict (e.g., Create* asserts Pending, while lifecycle says Pending->Confirmed on creation and no Confirm* op exists)
                        var isCreateWhen = Regex.IsMatch(a.When ?? "", @"(?:(?<![A-Za-z0-9_])(?:Create|Submit|Register)[A-Z]|建立|新增)", RegexOptions.IgnoreCase);
                        if (isCreateWhen && givenStates.Length == 0 && thenStates.Length == 1)
                        {
                            var assertedInit = thenStates[0];
                            var autoCreateTrans = sl.Transitions.FirstOrDefault(t =>
                                t.FromState.Trim().Equals(assertedInit, StringComparison.OrdinalIgnoreCase) &&
                                !t.ToState.Trim().Equals(assertedInit, StringComparison.OrdinalIgnoreCase) &&
                                Regex.IsMatch(t.Trigger ?? "", @"(?:建立成功|創建成功|新增成功|created|on\s+create)", RegexOptions.IgnoreCase));
                            if (autoCreateTrans is not null)
                            {
                                var hasSeparateConfirmOp = bp.OperationContracts.Any(op =>
                                    Regex.IsMatch(op.Name, @"(?:Confirm|Approve|Finalize|確認|核准)", RegexOptions.IgnoreCase));
                                if (!hasSeparateConfirmOp)
                                {
                                    Add("AssertionStateLifecycleConflict", "DesignContradiction", "High",
                                        $"AcceptanceAssertion:{a.Id} vs StateLifecycle:{sl.EntityName} (初始狀態 {assertedInit} vs {autoCreateTrans.ToState})",
                                        a.SourceEvidence,
                                        $"驗收斷言「{a.Id}」預期建立操作後狀態停留在「{assertedInit}」，但狀態機定義建立成功即轉為「{autoCreateTrans.ToState}」且系統不存在獨立確認操作，導致後續依賴「{autoCreateTrans.ToState}」的操作不可達。",
                                        $"統一建立操作之結果狀態（例如建立成功直接為「{autoCreateTrans.ToState}」，或補齊獨立確認操作），並同步修正狀態機與驗收斷言。",
                                        isBlocking: true);
                                }
                            }
                        }
                    }
                }
            }
        }

        // Cross-Contract Check C: Substantive Confirmed-Decision Clause Verification (NO single-keyword rubber-stamping!)
        if (!isSmall && confirmedDecisions is { Count: > 0 })
        {
            var structAssertions = bp.AcceptanceAssertions.Select(a => new
            {
                a.Id,
                Ref = a.CapabilityOrDecisionRef ?? "",
                Text = $"{a.CapabilityOrDecisionRef} {a.Given} {a.When} {a.Then} {a.ExpectedErrorCode}".Replace(" ", "")
            }).ToArray();

            foreach (var (key, qText, ans) in confirmedDecisions)
            {
                if (string.IsNullOrWhiteSpace(ans)) continue;
                var keyToken = key.StartsWith("ai:", StringComparison.OrdinalIgnoreCase) ? key[3..] : key;
                var clauses = ExtractSubstantiveDecisionClauses(ans);
                var quantTokens = ExtractQuantitativeAndProhibitiveTokens(ans);

                var linkedAssertions = structAssertions.Where(a =>
                    a.Ref.Contains(key, StringComparison.OrdinalIgnoreCase) ||
                    a.Ref.Contains(keyToken, StringComparison.OrdinalIgnoreCase)).ToArray();

                var allAssertNorm = string.Join("\n", structAssertions.Select(a => a.Text));
                var missingClauses = new List<string>();

                // Verify quantitative thresholds & explicit safety prohibitions (cannot pass on generic keyword hit!)
                foreach (var qt in quantTokens)
                {
                    if (!allAssertNorm.Contains(qt, StringComparison.OrdinalIgnoreCase))
                        missingClauses.Add(qt);
                }

                // Also verify each substantive clause has meaningful token overlap in at least one structured Given/When/Then assertion
                foreach (var clause in clauses)
                {
                    var clauseTokens = ExtractDecisionKeywords(clause);
                    if (clauseTokens.Count == 0) continue;
                    var clauseHit = structAssertions.Any(a =>
                        clauseTokens.Count(t => a.Text.Contains(t, StringComparison.OrdinalIgnoreCase)) >= Math.Min(2, clauseTokens.Count));
                    if (!clauseHit)
                        missingClauses.Add(Truncate(clause, 36));
                }

                if (structAssertions.Length == 0 || (linkedAssertions.Length == 0 && missingClauses.Count > 0) || missingClauses.Count > 0)
                {
                    var detail = missingClauses.Count > 0
                        ? $"缺少以下關鍵條款／數值／禁止條件之具體 Given/When/Then 驗收斷言：[{string.Join("、", missingClauses.Distinct().Take(5))}]"
                        : "驗收斷言清冊中完全沒有對應的結構化 Given/When/Then 驗證案例";
                    Add("MissingDecisionClauseAssertion", "MissingContract", "High",
                        $"ConfirmedDecision:{key}",
                        $"已確認決策 {key}（{qText}）",
                        $"已確認的關鍵業務決策「{key}」未完成實質條款覆蓋（不得僅因泛用關鍵字出現即判通過）：{detail}。",
                        $"於 acceptanceAssertions 新增具明確 targetId='{key}' 且完整驗證每一條規則、數值門檻與安全禁止條件的 Given/When/Then 斷言。",
                        isBlocking: true);
                }
            }
        }

        return findings.ToArray();
    }

    public static AiContractCoverageSummary EvaluateOverallCoverage(
        AiDesignBlueprint bp,
        IReadOnlyList<ContractModuleRef>? activeModules,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions,
        IReadOnlyList<AiContractConsistencyFinding> findings,
        string? requirementText = null,
        AiSourceCompletenessAudit? sourceAudit = null)
    {
        var scopeProfile = DetectArchitecturalScopeProfile(requirementText, bp, confirmedDecisions);
        var hasSubstantiveNonMinimalReq = !string.IsNullOrWhiteSpace(requirementText) && requirementText.Trim().Length >= 40 && !scopeProfile.IsMinimalLocalTool;
        var isSmall = scopeProfile.IsMinimalLocalTool || (!hasSubstantiveNonMinimalReq && IsSmallSimpleCase(bp, activeModules));
        var coreAtomicOps = bp.RequiredAtomicOperations.Where(x => x.IsCore && !x.HasUnresolvedRule && !IsMergedOrExcluded(x)).ToArray();
        var coveredAtomicOps = coreAtomicOps.Count(aop => FindMatchingOperationContract(aop, bp.OperationContracts) is not null);
        var assertedOps = coreAtomicOps.Count(aop =>
        {
            var op = FindMatchingOperationContract(aop, bp.OperationContracts);
            if (op is null) return false;
            return bp.AcceptanceAssertions.Any(a =>
                a.CapabilityOrDecisionRef.Contains(aop.Id, StringComparison.OrdinalIgnoreCase) ||
                a.CapabilityOrDecisionRef.Contains(op.Id, StringComparison.OrdinalIgnoreCase) ||
                a.When.Contains(op.Name, StringComparison.OrdinalIgnoreCase) ||
                a.When.Contains(aop.Name, StringComparison.OrdinalIgnoreCase) ||
                a.Then.Contains(op.Name, StringComparison.OrdinalIgnoreCase));
        });

        var referencedDtos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var definedDtos = new HashSet<string>(bp.DtoContracts.Where(d => d.Fields.Length > 0).Select(d => d.Name.Trim()), StringComparer.OrdinalIgnoreCase);
        var dataModels = new HashSet<string>(bp.CoreDataModels.Select(m => m.EntityName.Trim()), StringComparer.OrdinalIgnoreCase);
        var enums = new HashSet<string>(bp.EnumContracts.Select(e => e.Name.Trim()), StringComparer.OrdinalIgnoreCase);
        var dtoSuffixRx = new Regex(@"(?:Dto|Request|Response|Result|Payload|Context|Command|Query|Record|Report|Spec|Summary|Info|Event|Filter|Criteria|Item|Token)$", RegexOptions.IgnoreCase);
        foreach (var d in definedDtos) referencedDtos.Add(d);
        foreach (var op in bp.OperationContracts)
        {
            foreach (var t in op.Parameters.SelectMany(p => ExtractCustomTypeNames(p.Type)).Concat(ExtractCustomTypeNames(op.ReturnType)))
            {
                if (!dataModels.Contains(t) && !enums.Contains(t))
                    referencedDtos.Add(t);
            }
        }
        foreach (var si in bp.SharedInterfaces)
        {
            foreach (var t in ExtractCustomTypeNames(si.ContractOperations).Where(x => dtoSuffixRx.IsMatch(x)))
            {
                if (!dataModels.Contains(t) && !enums.Contains(t))
                    referencedDtos.Add(t);
            }
        }
        var definedReferencedDtos = referencedDtos.Count(r => definedDtos.Contains(r));

        var enumStateDefects = findings.Count(f => f.Category is "EnumDefinitionDrift" or "UndefinedStateOrTransition" or "RollbackStateConflict" or "AssertionStateLifecycleConflict");
        var majorContradictions = findings.Count(f => f.IsBlocking && f.IssueKind == "DesignContradiction");

        var confirmedCount = confirmedDecisions?.Count(d => !string.IsNullOrWhiteSpace(d.Answer)) ?? 0;
        var uncoveredDecisions = findings.Count(f => f.Location.StartsWith("ConfirmedDecision:", StringComparison.OrdinalIgnoreCase));
        var coveredDecisions = Math.Max(0, confirmedCount - uncoveredDecisions);

        var missingCritical = new List<string>();
        foreach (var aop in bp.RequiredAtomicOperations.Where(x => x.HasUnresolvedRule))
            missingCritical.Add($"待確認原子操作規則：{aop.Id} {aop.Name}（{(string.IsNullOrWhiteSpace(aop.UnresolvedBusinessCondition) ? aop.SourceEvidence : aop.UnresolvedBusinessCondition)}）");
        foreach (var si in bp.SharedInterfaces)
        {
            foreach (var uv in si.UnverifiedCapabilities.Where(u => !string.IsNullOrWhiteSpace(u) && u.Trim() is not ("無" or "None" or "N/A")))
                missingCritical.Add($"待查證外部能力（{si.InterfaceName}）：{uv}");
        }

        // Empty 0/0 guard: NEVER treat empty atomic operations on a non-minimal requirement as "100% complete"!
        var hasSubstantiveRequirement = !string.IsNullOrWhiteSpace(requirementText) && requirementText.Trim().Length >= 40;
        var emptyOpListUnverified = coreAtomicOps.Length == 0 && !isSmall && (hasSubstantiveRequirement || bp.RequiredCapabilities.Length > 0);
        if (emptyOpListUnverified)
        {
            var justif = sourceAudit?.EmptyOperationListJustification ?? "";
            if (string.IsNullOrWhiteSpace(justif))
                missingCritical.Add("原始需求非極簡無操作案件，但 Stage 1/2 盤點出 0 個核心原子操作（不可直接以 0/0 判定完整，狀態標記為未驗證）。");
        }

        var missingSourceBlockingCount = sourceAudit?.MissingSourceItems.Count(x => x.IsBlocking) ?? 0;
        var sourceRequiredCount = sourceAudit is not null
            ? Math.Max(sourceAudit.SourceRequiredOperationCount, coreAtomicOps.Length + missingSourceBlockingCount)
            : coreAtomicOps.Length;
        var sourceAuditStatus = sourceAudit?.AuditStatus ?? (emptyOpListUnverified ? "Unverified" : "NotRun");
        if (sourceAudit is not null)
        {
            foreach (var ms in sourceAudit.MissingSourceItems.Take(8))
                missingCritical.Add($"來源反查遺漏（{ms.Kind} @ {ms.SourceLocation}）：{ms.Description}");
        }

        var blockingFindingsCount = findings.Count(f => f.IsBlocking);
        var sourceAuditPassed = sourceAudit is null
            ? !emptyOpListUnverified
            : sourceAudit.AuditStatus == "Verified" && missingSourceBlockingCount == 0 && sourceRequiredCount <= coveredAtomicOps;
        var atomicComplete = !emptyOpListUnverified && (coreAtomicOps.Length == 0 || coveredAtomicOps == coreAtomicOps.Length);
        var dtoComplete = isSmall || referencedDtos.Count == 0 || definedReferencedDtos == referencedDtos.Count;
        var decisionsComplete = confirmedCount == 0 || coveredDecisions == confirmedCount;
        var meetsGate = atomicComplete && dtoComplete && enumStateDefects == 0 && decisionsComplete && majorContradictions == 0 && blockingFindingsCount == 0 && sourceAuditPassed;

        var funnelPart = sourceAudit is not null
            ? $"來源要求 {sourceRequiredCount} → 已識別 {coreAtomicOps.Length} → 已具契約 {coveredAtomicOps} → 已具斷言 {assertedOps}（來源稽核={sourceAuditStatus}）"
            : $"原子操作覆蓋 {coveredAtomicOps}/{coreAtomicOps.Length}（已具斷言 {assertedOps}）";
        var summary = $"{funnelPart}｜DTO 定義 {definedReferencedDtos}/{referencedDtos.Count}｜Enum/狀態機一致={(enumStateDefects == 0 ? "是" : $"否({enumStateDefects}項)")}｜已確認決策驗收 {coveredDecisions}/{confirmedCount}｜重大矛盾 {majorContradictions} 項";
        return new AiContractCoverageSummary(
            coreAtomicOps.Length,
            coveredAtomicOps,
            referencedDtos.Count,
            definedReferencedDtos,
            enumStateDefects == 0,
            enumStateDefects,
            confirmedCount,
            coveredDecisions,
            majorContradictions,
            missingCritical.Distinct(StringComparer.Ordinal).Take(16).ToArray(),
            meetsGate,
            summary)
        {
            SourceRequiredOperationCount = sourceRequiredCount,
            AssertedOperationCount = assertedOps,
            SourceAuditStatus = sourceAuditStatus,
            MissingSourceCount = missingSourceBlockingCount
        };
    }

    private static bool IsMergedOrExcluded(AiRequiredAtomicOperation aop)
    {
        var d = (aop.Disposition ?? "").Trim();
        return (d.StartsWith("MergedInto:", StringComparison.OrdinalIgnoreCase) || d.Equals("Excluded", StringComparison.OrdinalIgnoreCase)) &&
               !string.IsNullOrWhiteSpace(aop.DispositionReason);
    }

    private static string[] ExtractSubstantiveDecisionClauses(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        return Regex.Split(text, @"[。；;\n]+|，(?=但|若|否則|超過|未滿|累計|且不|不可|不得|禁止)")
            .Select(s => s.Trim())
            .Where(s => s.Length >= 6)
            .Distinct(StringComparer.Ordinal)
            .Take(6)
            .ToArray();
    }

    private static string[] ExtractQuantitativeAndProhibitiveTokens(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var list = new List<string>();
        foreach (Match m in Regex.Matches(text, @"\d+\s*(?:分鐘|小時|天|點|次|張|%|MB|GB|秒)"))
            list.Add(m.Value.Replace(" ", ""));
        foreach (Match m in Regex.Matches(text, @"(?:不得|禁止|不可|不自動|嚴禁|勿自動)[\u4e00-\u9fffA-Za-z]{2,6}"))
            list.Add(m.Value);
        return list.Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
    }

    public static AiOperationContract? FindMatchingOperationContract(AiRequiredAtomicOperation aop, IReadOnlyList<AiOperationContract> ops)
    {
        var byId = ops.FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.AtomicOperationId) && o.AtomicOperationId.Equals(aop.Id, StringComparison.OrdinalIgnoreCase));
        if (byId is not null) return byId;
        var normTarget = NormalizeOpName(aop.Name);
        return ops.FirstOrDefault(o =>
            NormalizeOpName(o.Name).Equals(normTarget, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(aop.CapabilityId) || o.CapabilityIds.Length == 0 ||
             o.CapabilityIds.Any(c => c.Equals(aop.CapabilityId, StringComparison.OrdinalIgnoreCase))));
    }

    private static string NormalizeOpName(string name)
    {
        var s = Regex.Replace(name ?? "", @"Async$", "", RegexOptions.IgnoreCase);
        return new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    }

    private static string NormalizeEnumConceptKey(string raw)
    {
        var s = (raw ?? "").Trim();
        if (s.EndsWith("Role", StringComparison.OrdinalIgnoreCase) || s.Equals("UserRole", StringComparison.OrdinalIgnoreCase) || s.Equals("ActorRole", StringComparison.OrdinalIgnoreCase))
            return "Role";
        return Regex.Replace(s, @"[^A-Za-z0-9]", "", RegexOptions.IgnoreCase);
    }

    private static HashSet<string> ParseEnumMembers(string rawList)
    {
        return rawList.Split([',', '|', '、', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim().Trim('"', '\'', '`'))
            .Where(x => x.Length > 0 && Regex.IsMatch(x, @"^[A-Za-z0-9_]+$"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> ExtractCustomTypeNames(string? typeExpr)
    {
        if (string.IsNullOrWhiteSpace(typeExpr)) yield break;
        // Strip inline Enum(...) member names so enum values like Pending/Confirmed aren't treated as missing DTOs!
        var cleaned = Regex.Replace(typeExpr, @"Enum\s*\([^)]*\)", "Enum", RegexOptions.IgnoreCase);
        foreach (Match m in Regex.Matches(cleaned, @"\b([A-Z][A-Za-z0-9_]{2,})\b"))
        {
            var t = m.Groups[1].Value;
            if (BuiltInTypes.Contains(t)) continue;
            if (t is "List" or "IList" or "IReadOnlyList" or "IEnumerable" or "ICollection" or "Array" or "HashSet" or "Nullable" or "CancellationToken" or "Task" or "ValueTask" or "Result" or "OperationResult")
                continue;
            yield return t;
        }
    }

    private static string[] ParseDependencyTokens(string? deps)
    {
        if (string.IsNullOrWhiteSpace(deps)) return [];
        return Regex.Matches(deps, @"\b([A-Za-z][A-Za-z0-9_]{2,})\b")
            .Select(m => m.Groups[1].Value.Trim())
            .Where(t => !InfraDependencies.Contains(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static HashSet<string> ExtractDecisionKeywords(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(text, @"[A-Za-z][A-Za-z0-9_-]{3,}|\d+\s*(?:分鐘|小時|天|點|次|%|MB|GB)"))
            set.Add(m.Value.Replace(" ", ""));
        string[] genericSkip = ["系統應該", "如何處理", "如果使用者", "未決事項", "尚未決定", "自動取消", "通知使用者", "人工確認", "應該如何", "系統"];
        foreach (Match m in Regex.Matches(text, @"[\u4e00-\u9fff]{2,}"))
        {
            var seg = m.Value;
            if (seg.Length <= 4)
            {
                if (!genericSkip.Any(g => g.Contains(seg, StringComparison.Ordinal))) set.Add(seg);
            }
            for (var k = 0; k <= seg.Length - 2; k++)
            {
                var bg = seg.Substring(k, 2);
                if (!genericSkip.Any(g => g.Contains(bg, StringComparison.Ordinal))) set.Add(bg);
            }
        }
        return set.Take(24).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}
