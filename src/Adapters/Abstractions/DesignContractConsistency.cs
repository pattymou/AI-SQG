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
    public string SourceInputId { get; init; } = "";
    public string SourceDigest { get; init; } = "";
    public string[] MappedSourceIds { get; init; } = [];
}

public sealed record AiOperationConsolidationPatch(
    string RemoveOperationId,
    string MergeIntoOperationId,
    string Reason);

public sealed record AiOperationConsolidationResult(
    AiOperationContract[] Operations,
    AiAcceptanceAssertionSpec[] Assertions,
    string[] AppliedSummaries,
    string[] RejectedSummaries,
    bool AnyApplied);

public sealed record AiMissingSourceItem(
    string Id,
    string Kind, // UnmappedRequirement | UnhandledBranch | MissingErrorRecovery | UnimplementedConfirmedDecision | UnsourcedAiOperation
    string SourceLocation,
    string SourceQuote,
    string Description,
    string SuggestedFix,
    bool IsBlocking);

public sealed record AiSourceRequirementItem(
    string Id,
    string SourceInputId,
    string SourceVersion,
    string SourceDigest,
    string Location,
    string VerbatimExcerpt,
    string ExpectedBehavior,
    string[] MappedCapabilityIds,
    string[] MappedAtomicOperationIds,
    string ResolutionStatus, // Covered | PendingConfirmation | Unmapped | NotApplicable
    bool CitationVerified = false,
    string VerificationNote = "");

public sealed record SourceCorpusDocument(
    string InputId,
    string Version,
    string Digest,
    string Kind,
    string Label,
    string RawText);

public sealed record AiSourceCompletenessAudit(
    string AuditStatus, // Verified | SemanticReviewRequired | Incomplete | Unverified
    int SourceRequiredOperationCount,
    int IdentifiedAtomicOperationCount,
    int ContractedOperationCount,
    int AssertedOperationCount,
    AiMissingSourceItem[] MissingSourceItems,
    string EmptyOperationListJustification,
    string EvidenceSummary)
{
    public AiSourceRequirementItem[] SourceItems { get; init; } = [];
    public int SourceCitationTotalCount { get; init; } = 0;
    public int SourceCitationVerifiedCount { get; init; } = 0;
    public int SemanticReviewRequiredCount { get; init; } = 0;
}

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
    public string SourceAuditStatus { get; init; } = "NotRun"; // Verified | SemanticReviewRequired | Incomplete | Unverified | NotRun
    public int MissingSourceCount { get; init; } = 0;
    public int SourceCitationTotalCount { get; init; } = 0;
    public int SourceCitationVerifiedCount { get; init; } = 0;
    public int SemanticReviewRequiredCount { get; init; } = 0;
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

    internal static readonly HashSet<string> InfraDependencies = new(StringComparer.OrdinalIgnoreCase)
    {
        "HttpClient", "SmtpClient", "Configuration", "IConfiguration", "Logger", "ILogger",
        "IClock", "Clock", "ITimeProvider", "Database", "DbContext", "IDbConnection",
        "IHttpClientFactory", "IOptions", "IMemoryCache", "IServiceProvider", "IServiceScopeFactory",
        "IDisposable", "IAsyncDisposable", "IEnumerable", "IReadOnlyList", "IReadOnlyCollection",
        "IReadOnlyDictionary", "IList", "IDictionary", "ICollection", "IComparable", "IEquatable",
        "IProgress", "IAsyncEnumerable", "IFormatProvider", "IHostApplicationLifetime",
        "ObjectStorage", "FileStorage", "FileSystem", "Cache", "MessageQueue", "EventBus",
        "無", "None", "N/A"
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

        // Evidence-driven scope detection: strictly check requirement text, confirmed decisions, and Stage 1 source evidence
        // (NEVER let AI-hallucinated CoreDataModels or invented AllowedRoles self-justify Database or Auth/RBAC!)
        var sourceOnlyRaw = string.Join("\n", new[]
        {
            requirementText ?? "",
            bp?.RequirementSummary ?? "",
            string.Join("\n", (bp?.SourceRequirements ?? []).Select(s => s.VerbatimExcerpt)),
            string.Join("\n", (confirmedDecisions ?? []).Select(d => $"{d.QuestionText} {d.Answer}"))
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        bool SourcePositive(string pattern) => Regex.IsMatch(sourceOnlyRaw, pattern, RegexOptions.IgnoreCase);

        var hasAuthPos = SourcePositive(@"(?:權限|角色|登入|帳號|管理者|管理員|審核者|審批|簽核|主管|一般員工|租戶|多使用者|權限分級|RBAC|OIDC|SSO|JWT|authorization|permission|role|admin|tenant|multi[- ]user)");

        var hasDbPos = SourcePositive(@"(?:資料庫|資料表|持久化|歷史紀錄|歷史查詢|歷程|查詢紀錄|主檔|累計|SQL|PostgreSQL|MySQL|Mongo|SQLite|database|persist|repository|audit\s*log|table|工單|預約|訂單|報修|資產|庫存|借用|簽核|審核|派工|排班|帳務)");

        var hasStatePos = Positive(@"(?:狀態機|狀態轉換|生命週期|簽核|審核|核准|駁回|鎖定|停用|維修中|取消|逾時|重試|異常恢復|恢復流程|state\s*machine|lifecycle|status\s*transition|workflow)") ||
            (bp?.StateLifecycles.Length > 0);

        var hasExtPos = Positive(@"(?:外部系統|外部\s*API|閘道|第三方|硬體|設備|儀器|通訊協定|串接|Email|Teams|SMTP|Webhook|REST\s*API|HTTP|gateway|device|controller|adapter|sensor|ITSM|chariot|iperf|ping|serial|com\s*port)") ||
            (bp?.SharedInterfaces.Length > 0) ||
            (bp?.RequiredCapabilities.Any(c => !string.IsNullOrWhiteSpace(c.ExternalDependency) &&
                !c.ExternalDependency.Contains("無", StringComparison.Ordinal) &&
                !c.ExternalDependency.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                !c.ExternalDependency.Equals("N/A", StringComparison.OrdinalIgnoreCase)) ?? false);

        var hasMultiImpl = !negExt && Positive(@"(?:可替換|更換廠牌|多家|多種工具|不同協定|不同提供者|抽象介面|plugin|provider|swappable|replaceable|adapter)");
        var explicitLocalTool = Positive(@"(?:單機\s*CLI|極簡單機|指令工具|命令列工具|command[- ]line\s+tool|standalone\s+cli|local\s+utility|純文字檔|標準輸出)");

        var isMinimal = (negAuth && negDb && negState && negExt) ||
                        (explicitLocalTool && !hasAuthPos && !hasDbPos && !hasStatePos && !hasExtPos && !hasMultiImpl);

        // Require positive source evidence for Auth/RBAC and Database persistence when source requirement text is supplied;
        // if requirementText is completely empty (legacy unit fixtures passing only bp), fall back cleanly to bp signals.
        var hasSourceText = !string.IsNullOrWhiteSpace(sourceOnlyRaw);
        var hasAuth = !negAuth && (hasSourceText ? hasAuthPos : (!isMinimal || hasAuthPos));
        var hasDb = !negDb && (hasSourceText ? hasDbPos : (!isMinimal || (bp?.CoreDataModels.Length > 0)));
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

    public static AiOperationConsolidationResult ApplyControlledOperationConsolidations(
        AiDesignBlueprint bp,
        IReadOnlyList<AiOperationConsolidationPatch> patches,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions = null,
        string? requirementText = null)
    {
        if (patches is null || patches.Count == 0 || bp.OperationContracts.Length <= 1)
            return new AiOperationConsolidationResult(bp.OperationContracts, bp.AcceptanceAssertions, [], [], false);

        var currentOps = bp.OperationContracts.ToList();
        var currentAssertions = bp.AcceptanceAssertions.ToList();
        var applied = new List<string>();
        var rejected = new List<string>();

        var coreAops = bp.RequiredAtomicOperations.Where(a => a.IsCore && !a.HasUnresolvedRule && !IsMergedOrExcluded(a)).ToArray();
        var baselineCoveredAops = coreAops
            .Where(a => FindMatchingOperationContract(a, currentOps) is not null)
            .Select(a => a.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var patch in patches.Take(12))
        {
            var remId = (patch.RemoveOperationId ?? "").Trim();
            var keepId = (patch.MergeIntoOperationId ?? "").Trim();
            var reason = (patch.Reason ?? "").Trim();

            // 1. Exact ID validation
            if (string.IsNullOrWhiteSpace(remId) || string.IsNullOrWhiteSpace(keepId) || remId.Equals(keepId, StringComparison.OrdinalIgnoreCase))
            {
                rejected.Add($"拒絕無效合併指令（remove='{remId}', target='{keepId}'）：必須精確指定兩個不同的既有操作契約 ID。");
                continue;
            }
            var remIdx = currentOps.FindIndex(o => o.Id.Equals(remId, StringComparison.OrdinalIgnoreCase));
            var keepIdx = currentOps.FindIndex(o => o.Id.Equals(keepId, StringComparison.OrdinalIgnoreCase));
            if (remIdx < 0 || keepIdx < 0)
            {
                rejected.Add($"拒絕合併 {remId} → {keepId}：找不到精確對應的既有操作契約 ID。");
                continue;
            }

            var remOp = currentOps[remIdx];
            var keepOp = currentOps[keepIdx];

            // 2. AtomicOperationId conflict guard: NEVER delete an op owning a DIFFERENT atomic operation!
            if (!string.IsNullOrWhiteSpace(remOp.AtomicOperationId) &&
                !string.IsNullOrWhiteSpace(keepOp.AtomicOperationId) &&
                !remOp.AtomicOperationId.Equals(keepOp.AtomicOperationId, StringComparison.OrdinalIgnoreCase))
            {
                rejected.Add($"拒絕移除 {remId}（綁定 {remOp.AtomicOperationId}）合併至 {keepId}（綁定 {keepOp.AtomicOperationId}）：兩者承接不同原子操作，不得刪除唯一承接者。");
                continue;
            }

            // 3. Build candidate merged operation (preserve keepOp.Id; inherit missing traceability safely)
            var mergedAopId = !string.IsNullOrWhiteSpace(keepOp.AtomicOperationId) ? keepOp.AtomicOperationId : remOp.AtomicOperationId;
            var mergedCaps = keepOp.CapabilityIds.Concat(remOp.CapabilityIds).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var mergedErrs = keepOp.ErrorCodes.Concat(remOp.ErrorCodes).Where(e => !string.IsNullOrWhiteSpace(e)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var mergedRole = !string.IsNullOrWhiteSpace(keepOp.ActorOrRole) ? keepOp.ActorOrRole : remOp.ActorOrRole;
            var mergedSrc = !string.IsNullOrWhiteSpace(keepOp.SourceEvidence) ? keepOp.SourceEvidence : remOp.SourceEvidence;
            var mergedOp = keepOp with
            {
                AtomicOperationId = mergedAopId,
                CapabilityIds = mergedCaps,
                ErrorCodes = mergedErrs,
                ActorOrRole = mergedRole,
                SourceEvidence = mergedSrc
            };

            var candidateOps = new List<AiOperationContract>(currentOps.Count - 1);
            for (var i = 0; i < currentOps.Count; i++)
            {
                if (i == remIdx) continue;
                candidateOps.Add(i == keepIdx ? mergedOp : currentOps[i]);
            }

            // 4. Sole-owner guard: verify ZERO previously covered core RequiredAtomicOperations lose their owner!
            var lostAop = baselineCoveredAops.FirstOrDefault(aopId =>
            {
                var aop = coreAops.First(x => x.Id.Equals(aopId, StringComparison.OrdinalIgnoreCase));
                return FindMatchingOperationContract(aop, candidateOps) is null;
            });
            if (lostAop is not null)
            {
                rejected.Add($"拒絕移除 {remId}（{remOp.OwnerModule}.{remOp.Name}）：其為核心原子操作「{lostAop}」的唯一有效承接者，已保留原狀。");
                continue;
            }

            // 5. Update traceability in AcceptanceAssertions (remId -> keepId)
            var candidateAssertions = currentAssertions.Select(a =>
            {
                var r = a.CapabilityOrDecisionRef ?? "";
                if (r.Equals(remId, StringComparison.OrdinalIgnoreCase) || r.Contains(remId, StringComparison.OrdinalIgnoreCase))
                    return a with { CapabilityOrDecisionRef = Regex.Replace(r, $@"(?<![A-Za-z0-9_]){Regex.Escape(remId)}(?![A-Za-z0-9_])", keepId, RegexOptions.IgnoreCase) };
                return a;
            }).ToList();

            // 6. Post-validation atomic rollback guard: re-validate DTO, ErrorCodes, StateLifecycles, Assertions & Coverage!
            var beforeBp = bp with { OperationContracts = currentOps.ToArray(), AcceptanceAssertions = currentAssertions.ToArray() };
            var afterBp = bp with { OperationContracts = candidateOps.ToArray(), AcceptanceAssertions = candidateAssertions.ToArray() };
            var (beforeF, beforeCov) = ValidateWithCoverage(beforeBp, confirmedDecisions: confirmedDecisions, requirementText: requirementText);
            var (afterF, afterCov) = ValidateWithCoverage(afterBp, confirmedDecisions: confirmedDecisions, requirementText: requirementText);

            var beforeDups = beforeF.Count(f => f.Category == "DuplicateOperationContract");
            var afterDups = afterF.Count(f => f.Category == "DuplicateOperationContract");
            var regressedCoverage = afterCov.CoveredAtomicOperationCount < beforeCov.CoveredAtomicOperationCount ||
                                    afterCov.DefinedDtoCount < beforeCov.DefinedDtoCount ||
                                    afterF.Count(f => f.IsBlocking && f.Category != "DuplicateOperationContract") > beforeF.Count(f => f.IsBlocking && f.Category != "DuplicateOperationContract");

            if (regressedCoverage || afterDups > beforeDups)
            {
                rejected.Add($"拒絕移除 {remId} → {keepId}：合併後重驗發生覆蓋或一致性退化，已原子回滾保留原狀。");
                continue;
            }

            currentOps = candidateOps;
            currentAssertions = candidateAssertions;
            applied.Add($"已安全移除重複契約 {remId}（{remOp.OwnerModule}.{remOp.Name}）並整併追溯至 {keepId}（{keepOp.OwnerModule}.{keepOp.Name}）" + (string.IsNullOrWhiteSpace(reason) ? "" : $"｜理由：{Truncate(reason, 120)}"));
        }

        return new AiOperationConsolidationResult(
            currentOps.ToArray(),
            currentAssertions.ToArray(),
            applied.ToArray(),
            rejected.ToArray(),
            applied.Count > 0);
    }

    public static AiSourceCompletenessAudit VerifySourceEvidenceClosure(
        AiDesignBlueprint? bp,
        IReadOnlyList<SourceCorpusDocument> sourceCorpus,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions,
        AiSourceCompletenessAudit? llmAudit)
    {
        var corpus = sourceCorpus ?? [];
        var normalizedCorpus = corpus.Select(c => new
        {
            Doc = c,
            Norm = NormalizeForSourceMatch(c.RawText)
        }).ToArray();

        bool VerifyQuoteAgainstCorpus(string? quote, string? location, out string matchedInputId, out string matchedVersion, out string matchedDigest, out string note)
        {
            matchedInputId = "";
            matchedVersion = "";
            matchedDigest = "";
            note = "";
            if (normalizedCorpus.Length == 0)
            {
                note = "無原始來源語料可供機械核對（需人工檢核）";
                return false;
            }
            var q = (quote ?? "").Trim();
            if (q.Length < 2)
            {
                note = "引用原文為空或過短，無法核對原始來源";
                return false;
            }
            var normQ = NormalizeForSourceMatch(q);
            // 1. Direct normalized substring match against actual raw source text
            foreach (var entry in normalizedCorpus)
            {
                if (normQ.Length >= 4 && entry.Norm.Contains(normQ, StringComparison.OrdinalIgnoreCase))
                {
                    matchedInputId = entry.Doc.InputId;
                    matchedVersion = entry.Doc.Version;
                    matchedDigest = entry.Doc.Digest;
                    note = $"原文完全命中來源「{entry.Doc.Label}」";
                    return true;
                }
            }
            // 2. Multi-anchor token verification (>= 50% of substantive tokens and at least 2 tokens present in same source doc)
            var anchors = ExtractSourceMatchTokens(q);
            if (anchors.Count > 0)
            {
                foreach (var entry in normalizedCorpus)
                {
                    var hits = anchors.Count(t => entry.Norm.Contains(t, StringComparison.OrdinalIgnoreCase));
                    var requiredHits = anchors.Count == 1 ? 1 : Math.Max(2, (int)Math.Ceiling(anchors.Count * 0.5));
                    if (hits >= requiredHits)
                    {
                        matchedInputId = entry.Doc.InputId;
                        matchedVersion = entry.Doc.Version;
                        matchedDigest = entry.Doc.Digest;
                        note = $"多詞錨點命中來源「{entry.Doc.Label}」（{hits}/{anchors.Count}）";
                        return true;
                    }
                }
            }
            // 3. Fallback: check location label match ONLY if it references a confirmed decision key present in corpus
            var loc = (location ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(loc))
            {
                var normLoc = NormalizeForSourceMatch(loc);
                foreach (var entry in normalizedCorpus)
                {
                    if (entry.Doc.Kind == "ConfirmedDecision" && normLoc.Contains(NormalizeForSourceMatch(entry.Doc.Label), StringComparison.OrdinalIgnoreCase))
                    {
                        matchedInputId = entry.Doc.InputId;
                        matchedVersion = entry.Doc.Version;
                        matchedDigest = entry.Doc.Digest;
                        note = $"命中已確認決策鍵「{entry.Doc.Label}」（語意細節仍需覆核）";
                        return true;
                    }
                }
            }
            note = $"無法於原始需求／附件／流程圖／已確認決策中核對引用原文「{Truncate(q, 50)}」";
            return false;
        }

        var verifiedItems = new List<AiSourceRequirementItem>();
        var totalCitations = 0;
        var verifiedCitations = 0;
        var semanticReviewCount = 0;
        var extraMissing = new List<AiMissingSourceItem>();

        var rawSourceItems = bp?.SourceRequirements ?? [];
        var allAops = bp?.RequiredAtomicOperations ?? [];
        var ops = bp?.OperationContracts ?? [];

        // Verify explicit SourceRequirementItems from Stage 1
        foreach (var item in rawSourceItems)
        {
            totalCitations++;
            var ok = VerifyQuoteAgainstCorpus(item.VerbatimExcerpt, item.Location, out var mid, out var mver, out var mdig, out var note);
            if (ok) verifiedCitations++;
            else
            {
                extraMissing.Add(new AiMissingSourceItem(
                    $"cit_{extraMissing.Count + 1:00}", "UnsourcedAiOperation",
                    string.IsNullOrWhiteSpace(item.Location) ? item.Id : item.Location,
                    item.VerbatimExcerpt,
                    $"來源紀錄「{item.Id}」引用的原文或節點在原始輸入中無法核對：{note}",
                    "修正為原始需求／流程圖／已確認決策中的真實原文，或移除無來源依據的項目。",
                    IsBlocking: true));
            }
            var status = item.ResolutionStatus;
            if (status == "Covered" && item.MappedAtomicOperationIds.Length == 0 && item.MappedCapabilityIds.Length == 0)
                status = "Unmapped";
            verifiedItems.Add(item with
            {
                SourceInputId = string.IsNullOrWhiteSpace(item.SourceInputId) ? mid : item.SourceInputId,
                SourceVersion = string.IsNullOrWhiteSpace(item.SourceVersion) ? mver : item.SourceVersion,
                SourceDigest = string.IsNullOrWhiteSpace(item.SourceDigest) ? mdig : item.SourceDigest,
                ResolutionStatus = status,
                CitationVerified = ok,
                VerificationNote = note
            });
        }

        // Also verify every Stage 1 / Reconciled RequiredAtomicOperation's source citation against raw corpus!
        foreach (var aop in allAops.Where(a => !IsMergedOrExcluded(a)))
        {
            if (rawSourceItems.Any(si => si.MappedAtomicOperationIds.Any(id => id.Equals(aop.Id, StringComparison.OrdinalIgnoreCase))))
                continue;
            totalCitations++;
            var quote = !string.IsNullOrWhiteSpace(aop.SourceEvidence) ? aop.SourceEvidence : aop.Name;
            var ok = VerifyQuoteAgainstCorpus(quote, aop.SourceLocation, out var mid, out var mver, out var mdig, out var note);
            if (ok) verifiedCitations++;
            var hasOp = FindMatchingOperationContract(aop, ops) is not null;
            verifiedItems.Add(new AiSourceRequirementItem(
                $"src_{aop.Id}", mid, mver, mdig,
                string.IsNullOrWhiteSpace(aop.SourceLocation) ? "原始需求" : aop.SourceLocation,
                quote,
                aop.Name,
                string.IsNullOrWhiteSpace(aop.CapabilityId) ? [] : [aop.CapabilityId],
                [aop.Id],
                aop.HasUnresolvedRule ? "PendingConfirmation" : (hasOp ? "Covered" : "Unmapped"),
                ok,
                note));
            if (!ok)
            {
                extraMissing.Add(new AiMissingSourceItem(
                    $"cit_{extraMissing.Count + 1:00}", "UnsourcedAiOperation",
                    string.IsNullOrWhiteSpace(aop.SourceLocation) ? aop.Id : aop.SourceLocation,
                    quote,
                    $"原子操作「{aop.Id} {aop.Name}」宣稱之來源依據無法在原始輸入語料中核對：{note}",
                    "補齊可核對之原始需求原文與位置，或移除 AI 自行補造的操作。",
                    IsBlocking: false));
            }
        }

        // Independent deterministic clause audit on RAW requirement & confirmed decisions (NEVER rely only on Stage 1's own list!)
        var rawClauses = ExtractDeterministicSourceClauses(corpus, confirmedDecisions);
        var mappedPool = string.Join("\n",
            allAops.Select(a => $"{a.Name} {a.SourceEvidence} {a.SourceLocation} {a.TriggerCondition} {a.ExpectedOutputSummary}")
              .Concat(ops.Select(o => $"{o.Name} {o.SourceEvidence}"))
              .Concat(rawSourceItems.Select(s => $"{s.VerbatimExcerpt} {s.ExpectedBehavior}")));
        var normMappedPool = NormalizeForSourceMatch(mappedPool);

        var unmappedRawClauses = 0;
        foreach (var (clauseLoc, clauseText, isDecision) in rawClauses)
        {
            var tokens = ExtractSourceMatchTokens(clauseText);
            if (tokens.Count == 0) continue;
            var hitTokens = tokens.Count(t => normMappedPool.Contains(t, StringComparison.OrdinalIgnoreCase));
            var ratio = (double)hitTokens / tokens.Count;
            if (hitTokens == 0 || (tokens.Count >= 3 && ratio < 0.25))
            {
                unmappedRawClauses++;
                extraMissing.Add(new AiMissingSourceItem(
                    $"raw_{unmappedRawClauses:00}",
                    isDecision ? "UnimplementedConfirmedDecision" : "UnmappedRequirement",
                    clauseLoc,
                    Truncate(clauseText, 120),
                    $"獨立原始來源條目「{clauseLoc}」尚未在原子操作清單或操作契約中找到明確對應承接（原文：「{Truncate(clauseText, 80)}」）。",
                    "確認該原始條目是否需要新增原子操作與操作契約，或明確標註為非需求／待業務確認。",
                    IsBlocking: isDecision));
                verifiedItems.Add(new AiSourceRequirementItem(
                    $"raw_item_{unmappedRawClauses:00}",
                    corpus.FirstOrDefault()?.InputId ?? "",
                    corpus.FirstOrDefault()?.Version ?? "1",
                    corpus.FirstOrDefault()?.Digest ?? "",
                    clauseLoc,
                    Truncate(clauseText, 120),
                    "原始來源行為／條件",
                    [], [], "Unmapped", true, "由獨立原始來源分段器直接萃取"));
            }
            else if (ratio < 0.55)
            {
                // Cannot prove full semantic equivalence mechanically -> explicitly flag SemanticReviewRequired!
                semanticReviewCount++;
            }
        }

        // Merge with LLM audit items (dedup by description)
        var mergedMissing = new List<AiMissingSourceItem>(llmAudit?.MissingSourceItems ?? []);
        foreach (var em in extraMissing)
        {
            if (!mergedMissing.Any(m => m.SourceLocation.Equals(em.SourceLocation, StringComparison.OrdinalIgnoreCase) && m.Kind == em.Kind))
                mergedMissing.Add(em);
        }

        // Flowchart visual semantics cannot be 100% mechanically proven by text matching alone -> require SemanticReviewRequired when visual flowchart exists!
        if (bp?.Flowchart?.HasVisualInput == true && semanticReviewCount == 0)
            semanticReviewCount = 1;

        var coreAops = allAops.Where(x => x.IsCore && !x.HasUnresolvedRule && !IsMergedOrExcluded(x)).ToArray();
        var contractedCount = coreAops.Count(a => FindMatchingOperationContract(a, ops) is not null);
        var assertedCount = coreAops.Count(a =>
        {
            var op = FindMatchingOperationContract(a, ops);
            if (op is null) return false;
            return (bp?.AcceptanceAssertions ?? []).Any(asrt =>
                asrt.CapabilityOrDecisionRef.Contains(a.Id, StringComparison.OrdinalIgnoreCase) ||
                asrt.CapabilityOrDecisionRef.Contains(op.Id, StringComparison.OrdinalIgnoreCase) ||
                asrt.When.Contains(op.Name, StringComparison.OrdinalIgnoreCase) ||
                asrt.When.Contains(a.Name, StringComparison.OrdinalIgnoreCase));
        });

        var blockingMissing = mergedMissing.Count(x => x.IsBlocking);
        var unverifiedCitationCount = totalCitations - verifiedCitations;
        var baseSrcCount = Math.Max(llmAudit?.SourceRequiredOperationCount ?? 0, coreAops.Length + blockingMissing);

        // Determine honest AuditStatus: NEVER let LLM self-certify "Verified" without real corpus verification!
        string finalStatus;
        if (llmAudit?.AuditStatus == "Unverified" || (corpus.Count == 0 && (llmAudit is null || string.IsNullOrWhiteSpace(llmAudit.EvidenceSummary))))
            finalStatus = "Unverified";
        else if (blockingMissing > 0 || contractedCount < coreAops.Length || baseSrcCount > contractedCount || (totalCitations > 0 && verifiedCitations == 0))
            finalStatus = "Incomplete";
        else if (semanticReviewCount > 0 || unverifiedCitationCount > 0 || unmappedRawClauses > 0)
            finalStatus = "SemanticReviewRequired";
        else if (llmAudit?.AuditStatus == "Verified" && !string.IsNullOrWhiteSpace(llmAudit.EvidenceSummary) && verifiedCitations > 0)
            finalStatus = "Verified";
        else
            finalStatus = "SemanticReviewRequired";

        var closureSummary = $"來源引用真實性核對 {verifiedCitations}/{totalCitations} 筆命中原始語料；獨立原始條目反查未對應 {unmappedRawClauses} 項、需語意人工覆核 {semanticReviewCount} 項。";
        var combinedEv = string.IsNullOrWhiteSpace(llmAudit?.EvidenceSummary)
            ? closureSummary
            : $"{llmAudit.EvidenceSummary}｜{closureSummary}";

        return new AiSourceCompletenessAudit(
            finalStatus,
            baseSrcCount,
            coreAops.Length,
            contractedCount,
            assertedCount,
            mergedMissing.ToArray(),
            llmAudit?.EmptyOperationListJustification ?? "",
            Truncate(combinedEv, 700))
        {
            SourceItems = verifiedItems.Take(64).ToArray(),
            SourceCitationTotalCount = totalCitations,
            SourceCitationVerifiedCount = verifiedCitations,
            SemanticReviewRequiredCount = semanticReviewCount
        };
    }

    private static List<(string Location, string Text, bool IsDecision)> ExtractDeterministicSourceClauses(
        IReadOnlyList<SourceCorpusDocument> corpus,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions)
    {
        var clauses = new List<(string Location, string Text, bool IsDecision)>();
        var actionSignal = new Regex(@"(?:查詢|建立|新增|修改|更新|取消|刪除|停用|恢復|解除|簽到|簽退|開啟|關閉|上傳|回報|串接|通知|匯出|排程|自動|人工|審核|核准|駁回|改派|統計|驗證|啟動|停機|鎖定|復歸|query|create|update|cancel|delete|export|notify|approve|reject|schedule)", RegexOptions.IgnoreCase);
        var skipHeading = new Regex(@"^(?:需求名稱|【背景|【目前|【技術|我們研發部門共有|目前全靠)", RegexOptions.IgnoreCase);

        foreach (var doc in corpus.Where(c => c.Kind is "Requirement" or "Attachment"))
        {
            var lines = (doc.RawText ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            var inOpenQuestionsSection = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim().TrimStart('-', '*', '•', ' ');
                if (line.Contains("還沒有定案") || line.Contains("待討論") || line.Contains("待確認問題"))
                {
                    inOpenQuestionsSection = true;
                    continue;
                }
                if (line.StartsWith("【") && !line.Contains("還沒有定案"))
                    inOpenQuestionsSection = false;
                if (inOpenQuestionsSection || line.Length < 10 || skipHeading.IsMatch(line)) continue;
                if (actionSignal.IsMatch(line))
                    clauses.Add(($"{doc.Label}#L{i + 1}", line, false));
            }
        }
        foreach (var (key, _, ans) in confirmedDecisions ?? [])
        {
            if (string.IsNullOrWhiteSpace(ans)) continue;
            foreach (var sub in ExtractSubstantiveDecisionClauses(ans))
            {
                if (actionSignal.IsMatch(sub))
                    clauses.Add(($"ConfirmedDecision:{key}", sub, true));
            }
        }
        return clauses.Take(40).ToList();
    }

    private static string NormalizeForSourceMatch(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        return Regex.Replace(s, @"[\s\p{P}\p{S}]+", "").ToLowerInvariant();
    }

    private static HashSet<string> ExtractSourceMatchTokens(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(text ?? "", @"[A-Za-z][A-Za-z0-9_]{2,}|\d+\s*(?:分鐘|小時|天|點|次|張|%|秒)"))
            set.Add(m.Value.Replace(" ", "").ToLowerInvariant());
        string[] stopWords = ["系統", "功能", "操作", "需求", "進行", "處理", "相關", "透過", "使用", "可以", "必須", "應該", "資料", "支援", "提供", "完成", "執行", "自動", "方式", "情況"];
        foreach (Match m in Regex.Matches(text ?? "", @"[\u4e00-\u9fff]{2,}"))
        {
            var seg = m.Value;
            for (var i = 0; i <= seg.Length - 2; i += 2)
            {
                var tok = seg.Substring(i, 2);
                if (!stopWords.Contains(tok)) set.Add(tok);
            }
            if (seg.Length >= 3 && seg.Length % 2 == 1)
            {
                var tail = seg[^2..];
                if (!stopWords.Contains(tail)) set.Add(tail);
            }
        }
        return set.Take(14).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static (AiContractConsistencyFinding[] Findings, AiContractCoverageSummary Coverage) ValidateWithCoverage(
        AiDesignBlueprint bp,
        IReadOnlyList<ContractModuleRef>? activeModules = null,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions = null,
        string? requirementText = null,
        AiSourceCompletenessAudit? sourceAudit = null,
        string? designScope = null,
        IReadOnlyDictionary<string, string>? allAnswers = null)
    {
        var findings = Validate(bp, activeModules, confirmedDecisions, requirementText, sourceAudit, designScope, allAnswers);
        var coverage = EvaluateOverallCoverage(bp, activeModules, confirmedDecisions, findings, requirementText, sourceAudit);
        return (findings, coverage);
    }

    public static AiContractConsistencyFinding[] Validate(
        AiDesignBlueprint bp,
        IReadOnlyList<ContractModuleRef>? activeModules = null,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions = null,
        string? requirementText = null,
        AiSourceCompletenessAudit? sourceAudit = null,
        string? designScope = null,
        IReadOnlyDictionary<string, string>? allAnswers = null)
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
        // Only infer {Entity}Status/{Entity}State for legacy blueprints lacking EnumContracts; NEVER auto-whitelist undefined types like SendStatus from SharedInterfaces!
        if (bp.EnumContracts.Length == 0)
        {
            foreach (var sl in bp.StateLifecycles)
            {
                knownTypes.Add(sl.EntityName.Trim() + "Status");
                knownTypes.Add(sl.EntityName.Trim() + "State");
            }
        }

        var errorCodesDefined = new HashSet<string>(bp.ErrorCodeCatalog.Select(e => e.Code.Trim()), StringComparer.OrdinalIgnoreCase);

        // ---------------------------------------------------------------------
        // CHECK 1: Orchestrator direct coupling to concrete Adapter & undefined dependencies
        // ---------------------------------------------------------------------
        if (!scopeProfile.RequiresExternalSystems)
        {
            foreach (var mod in modules.Where(m => m.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(m.SharedInterface)))
            {
                Add("OverEngineeredArtifact", "DesignContradiction", "Medium",
                    $"Module:{mod.Name}", $"模組 {mod.Name}",
                    $"原始需求不含外部系統或可替換硬體依賴，但模組「{mod.Name}」被設計為外部 Adapter／Port（{mod.SharedInterface}），屬於非必要過度設計。",
                    $"將「{mod.Name}」改為一般內部模組（CoreImplementation）並移除非必要的外部 Port／Adapter 包裝。",
                    isBlocking: false);
            }
        }

        foreach (var mod in modules)
        {
            if (!scopeProfile.RequiresExternalSystems) continue; // Small local tools MUST NOT be forced into external Adapter/Port DIP!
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

        // CHECK 1B: Dangling Interface Dependency — any I* interface/port referenced by an active module MUST have an active implementer!
        var activeImplementedInterfaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in modules)
        {
            if (!string.IsNullOrWhiteSpace(m.SharedInterface))
            {
                foreach (var tok in ParseDependencyTokens(m.SharedInterface))
                    activeImplementedInterfaces.Add(tok);
            }
            else if (!string.IsNullOrWhiteSpace(m.Dependencies))
            {
                var sm = Regex.Match(m.Dependencies, @"共用介面[：:]([^｜\r\n]+)");
                if (sm.Success)
                    foreach (Match im in Regex.Matches(sm.Groups[1].Value, @"\b(I[A-Z][A-Za-z0-9_]{2,})\b"))
                        activeImplementedInterfaces.Add(im.Groups[1].Value);
            }
            foreach (Match im in Regex.Matches(m.InterfaceContract ?? "", @"\b(I[A-Z][A-Za-z0-9_]{2,})\b"))
                activeImplementedInterfaces.Add(im.Groups[1].Value);
            if (m.Name.StartsWith('I') && m.Name.Length >= 3 && char.IsUpper(m.Name[1]))
                activeImplementedInterfaces.Add(m.Name.Trim());
        }
        foreach (var si in bp.SharedInterfaces)
        {
            if (string.IsNullOrWhiteSpace(si.InterfaceName)) continue;
            var hasActiveAdapter = si.ConcreteAdapters.Any(a =>
                !string.IsNullOrWhiteSpace(a) && moduleNames.Contains(a.Trim()));
            if (hasActiveAdapter)
                activeImplementedInterfaces.Add(si.InterfaceName.Trim());
        }
        var reportedDangling = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reportedMissingIfNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in modules)
        {
            foreach (var dep in ParseDependencyTokens(mod.Dependencies))
            {
                if (!(dep.StartsWith('I') && dep.Length >= 3 && char.IsUpper(dep[1]))) continue;
                if (InfraDependencies.Contains(dep) || moduleNames.Contains(dep)) continue;
                if (activeImplementedInterfaces.Contains(dep)) continue;
                var key = $"{mod.Name}->{dep}";
                if (!reportedDangling.Add(key)) continue;
                reportedMissingIfNames.Add(dep);
                Add("MissingInterfaceImplementer", "DesignContradiction", "High",
                    $"Module:{mod.Name} -> {dep}",
                    $"模組清單 {mod.Name}.Dependencies",
                    $"模組「{mod.Name}」相依於介面「{dep}」，但目前採納的有效模組清單中沒有任何實作該介面的模組（對應實作可能被移出或留在歷史／候選區，導致依賴斷裂）。",
                    $"採納實作「{dep}」的對應模組，或將「{mod.Name}」的相依介面更新為目前採納模組所實作的介面。",
                    isBlocking: true);
            }
        }

        foreach (var si in bp.SharedInterfaces)
        {
            if (string.IsNullOrWhiteSpace(si.InterfaceName)) continue;
            var ifName = si.InterfaceName.Trim();
            if (InfraDependencies.Contains(ifName) || activeImplementedInterfaces.Contains(ifName) || reportedMissingIfNames.Contains(ifName)) continue;
            var key = $"SharedIf->{ifName}";
            if (!reportedDangling.Add(key)) continue;
            Add("MissingInterfaceImplementer", "DesignContradiction", "High",
                $"SharedInterface:{ifName}",
                $"共用介面清單 {ifName}",
                $"已宣告抽象介面「{ifName}」，但目前正式採納之有效模組中查無任何實作模組（禁止為填補缺口而捏造模組）。",
                $"採納實作「{ifName}」的模組或移除未使用的抽象介面宣告。",
                isBlocking: true);
        }

        // CHECK 1D: Composite Capability Sub-Item Coverage — distinguish external tools/protocols vs physical devices/endpoints,
        // and evaluate coverage via actual operation contracts, data flow, and shared-interface concrete adapters (NOT raw name matching on hardware!)
        var capMapLookup = bp.CapabilityMappings
            .GroupBy(m => m.CapabilityId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var bpModLookup1d = bp.SuggestedModules
            .GroupBy(m => m.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var sifImplsByName1d = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var si in bp.SharedInterfaces)
        {
            if (string.IsNullOrWhiteSpace(si.InterfaceName)) continue;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ad in si.ConcreteAdapters)
                if (!string.IsNullOrWhiteSpace(ad) && moduleNames.Contains(ad.Trim()))
                    set.Add(ad.Trim());
            sifImplsByName1d[si.InterfaceName.Trim()] = set;
        }
        foreach (var sm in bp.SuggestedModules)
        {
            if (!moduleNames.Contains(sm.Name.Trim()) || string.IsNullOrWhiteSpace(sm.SharedInterface)) continue;
            foreach (var tok in ParseDependencyTokens(sm.SharedInterface))
            {
                if (!sifImplsByName1d.TryGetValue(tok, out var set))
                    sifImplsByName1d[tok] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(sm.Name.Trim());
            }
        }

        foreach (var cap in bp.RequiredCapabilities.Where(c => c.IsCore))
        {
            var subItems = AiReadySpecBuilder.ExtractCompositeToolSubItems(cap);
            if (subItems.Length < 2) continue;
            var responsibleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (capMapLookup.TryGetValue(cap.Id, out var cm))
            {
                if (!string.IsNullOrWhiteSpace(cm.PrimaryModule) && moduleNames.Contains(cm.PrimaryModule.Trim()))
                    responsibleNames.Add(cm.PrimaryModule.Trim());
                foreach (var col in cm.CollaboratingModules)
                    if (!string.IsNullOrWhiteSpace(col) && moduleNames.Contains(col.Trim()))
                        responsibleNames.Add(col.Trim());
            }
            foreach (var sm in bp.SuggestedModules)
                if (moduleNames.Contains(sm.Name.Trim()) && sm.CoveredCapabilities.Any(cid =>
                    cid.Equals(cap.Id, StringComparison.OrdinalIgnoreCase) || cid.Equals(cap.Name, StringComparison.OrdinalIgnoreCase)))
                    responsibleNames.Add(sm.Name.Trim());
            foreach (var op in bp.OperationContracts)
                if (moduleNames.Contains(op.OwnerModule.Trim()) && op.CapabilityIds.Any(cid => cid.Equals(cap.Id, StringComparison.OrdinalIgnoreCase)))
                    responsibleNames.Add(op.OwnerModule.Trim());

            // Expand via data flow: if an orchestrator/coordinator responsible for this capability injects a SharedInterface,
            // include active concrete adapters implementing that port when checking tool/protocol coverage.
            var expandedNames = new HashSet<string>(responsibleNames, StringComparer.OrdinalIgnoreCase);
            foreach (var rName in responsibleNames.ToArray())
            {
                if (!bpModLookup1d.TryGetValue(rName, out var rMod)) continue;
                var isOrch = rMod.ModuleRole.Equals("Orchestrator", StringComparison.OrdinalIgnoreCase)
                    || rName.Contains("Orchestrator", StringComparison.OrdinalIgnoreCase)
                    || rName.Contains("Coordinator", StringComparison.OrdinalIgnoreCase);
                if (!isOrch) continue;
                foreach (var depTok in ParseDependencyTokens(rMod.Dependencies))
                {
                    if (sifImplsByName1d.TryGetValue(depTok, out var impls))
                    {
                        foreach (var impl in impls)
                            expandedNames.Add(impl);
                    }
                }
            }

            // Also verify whether the capability actually has at least one operation contract on active modules
            var capOps = bp.OperationContracts
                .Where(o => moduleNames.Contains(o.OwnerModule.Trim()) &&
                    (o.CapabilityIds.Any(cid => cid.Equals(cap.Id, StringComparison.OrdinalIgnoreCase)) ||
                     expandedNames.Contains(o.OwnerModule.Trim())))
                .ToArray();

            var missingSubs = new List<string>();
            foreach (var sub in subItems)
            {
                var covered = expandedNames.Any(rName =>
                {
                    bpModLookup1d.TryGetValue(rName, out var sm);
                    var modOps = string.Join(" ", capOps.Where(o => o.OwnerModule.Equals(rName, StringComparison.OrdinalIgnoreCase))
                        .Select(o => $"{o.Name} {string.Join(" ", o.Parameters.Select(p => p.Name + " " + p.Type))} {o.ReturnType}"));
                    var hay = $"{rName} {sm?.Responsibility} {sm?.InterfaceContract} {sm?.ExternalTechnology} {modOps}";
                    return MatchesExternalToolSubItem(hay, sub);
                });
                if (!covered) missingSubs.Add(sub);
            }
            if (missingSubs.Count > 0)
            {
                Add("IncompleteCompositeCapabilityCoverage", "DesignContradiction", "High",
                    $"Capability:{cap.Id}",
                    cap.SourceEvidence,
                    $"複合必要功能「{cap.Id} {cap.Name}」包含多項獨立工具／協定子項目（{string.Join("、", subItems)}），但目前採納之負責模組與操作契約未完整承接：{string.Join("、", missingSubs)}；不得僅憑部分承接即標示 Covered。",
                    $"為缺少之工具／協定子項目（{string.Join("、", missingSubs)}）補齊對應之獨立採納模組與操作契約。",
                    isBlocking: true);
            }
        }

        // CHECK 1C: Modularity Quality — Independent External Tool Change Boundaries & Anti-Scope-Creep
        var bpModByName = bp.SuggestedModules
            .GroupBy(m => m.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var concreteToolPattern = new Regex(@"(?i)\b(iperf3?|chariot|ping|telnet|ssh|snmp|modbus|opcua|gpib|visa|scpi|rs232|serialport|smtpclient|sqlconnection|npgsql|sqliteconnection|selenium|playwright|ffmpeg|curl|powershell)\b", RegexOptions.Compiled);

        foreach (var mod in modules)
        {
            bpModByName.TryGetValue(mod.Name.Trim(), out var bpMod);
            var modResp = bpMod?.Responsibility ?? "";
            var modExtTech = bpMod?.ExternalTechnology ?? "";
            var modClass = bpMod?.Classification ?? "Internal";

            var isOrch = mod.ModuleRole.Equals("Orchestrator", StringComparison.OrdinalIgnoreCase)
                || mod.Name.Contains("Orchestrator", StringComparison.OrdinalIgnoreCase)
                || mod.Name.Contains("Coordinator", StringComparison.OrdinalIgnoreCase);
            if (isOrch)
            {
                var directTools = concreteToolPattern.Matches($"{ExtractEffectiveDependenciesSegment(mod.Dependencies)} {mod.InterfaceContract}")
                    .Select(mx => mx.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (directTools.Length > 0)
                {
                    Add("OrchestratorDirectExternalToolCoupling", "DesignContradiction", "High",
                        $"Module:{mod.Name}",
                        $"模組清單 {mod.Name}",
                        $"核心流程編排模組「{mod.Name}」直接相依具體外部工具或底層協定（{string.Join("、", directTools)}），未透過抽象介面隔離，將導致工具更換或測試模擬困難。",
                        $"改由抽象介面（如 I*Port / I*Runner）注入，將 {string.Join("、", directTools)} 封裝至各自獨立之 Adapter 模組。",
                        isBlocking: true);
                }
            }

            // Detect over-consolidation of multiple distinct external tools into one single adapter without independent implementations
            var toolMentions = concreteToolPattern.Matches($"{mod.Name} {modResp} {mod.InterfaceContract} {modExtTech}")
                .Select(mx => mx.Groups[1].Value.ToLowerInvariant() switch { "iperf" => "iperf3", var v => v })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (toolMentions.Length >= 2)
            {
                var hasSeparateToolAdapters = toolMentions.All(t =>
                    modules.Any(other => !other.Name.Equals(mod.Name, StringComparison.OrdinalIgnoreCase) &&
                        (other.Name.Contains(t, StringComparison.OrdinalIgnoreCase)
                         || (bpModByName.TryGetValue(other.Name.Trim(), out var oBp) && oBp.ExternalTechnology.Contains(t, StringComparison.OrdinalIgnoreCase)))));
                if (!hasSeparateToolAdapters)
                {
                    Add("OverConsolidatedExternalBoundary", "ModularityRisk", "Medium",
                        $"Module:{mod.Name}",
                        $"模組清單 {mod.Name}",
                        $"單一模組「{mod.Name}」同時綁定多個不同外部工具／協定（{string.Join("、", toolMentions)}），缺乏獨立變更邊界；單一工具升級或參數調整將波及其他工具。",
                        $"於共用抽象介面下為 {string.Join("、", toolMentions)} 各自保留獨立 Adapter 實作或明確策略邊界，避免過度整併。",
                        isBlocking: false);
                }
            }

            // Anti-Speculative Scope Creep: do not invent unrequested DB, history query, auth, or shared modules without evidence
            var modText = $"{mod.Name} {modResp}";
            if (!scopeProfile.RequiresPersistenceOrDb && Regex.IsMatch(modText, @"(?i)\b(Database|DbContext|SqlRepository|HistoryQuery|AuditRepository)\b|資料庫|歷史查詢"))
            {
                Add("UnrequestedScopeCreep", "OverEngineering", "Medium",
                    $"Module:{mod.Name}",
                    $"模組清單 {mod.Name}",
                    $"原始需求未要求資料庫或歷史查詢功能，模組「{mod.Name}」疑似無依據自行擴張資料庫／歷史查詢架構。",
                    $"移除無需求依據之資料庫／歷史查詢模組，或於需求中明文補充持久化需求。",
                    isBlocking: false);
            }
            if (!scopeProfile.RequiresAuthOrRoles && Regex.IsMatch(modText, @"(?i)\b(AuthService|PermissionManager|Rbac|RoleManager|UserAuth)\b|權限管理|帳號管理|角色管理"))
            {
                Add("UnrequestedScopeCreep", "OverEngineering", "Medium",
                    $"Module:{mod.Name}",
                    $"模組清單 {mod.Name}",
                    $"原始需求未要求帳號登入或權限管理功能，模組「{mod.Name}」疑似無依據自行擴張權限管理架構。",
                    $"移除無需求依據之權限／帳號管理模組，避免增加不必要開發複雜度。",
                    isBlocking: false);
            }
            if (scopeProfile.IsMinimalLocalTool && modClass.Equals("SharedCandidate", StringComparison.OrdinalIgnoreCase))
            {
                Add("UnrequestedScopeCreep", "OverEngineering", "Low",
                    $"Module:{mod.Name}",
                    $"模組清單 {mod.Name}",
                    $"本案屬精簡單機工具且無跨專案共用需求，模組「{mod.Name}」不應無依據標記為 SharedCandidate。",
                    $"將「{mod.Name}」改回本案專用（Internal），避免不必要共用抽離。",
                    isBlocking: false);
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
                // If DataModel wrote Enum(TaskStatus) referencing an existing canonical EnumContract name, treat as canonical reference rather than a 1-member enum drift!
                if (vals.Count == 1 && canonicalEnumSets.TryGetValue(vals.First(), out var resolvedCanonical))
                    vals = new HashSet<string>(resolvedCanonical.Values, StringComparer.OrdinalIgnoreCase);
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

        // Blind-Spot Fix 1b: Any inline Enum(A, B, C) in CoreDataModels must be registered in Canonical EnumContracts!
        if (!isSmall && bp.EnumContracts.Length > 0)
        {
            foreach (var dm in bp.CoreDataModels)
            {
                foreach (Match em in Regex.Matches(dm.KeyFields ?? "", @"([A-Za-z_][A-Za-z0-9_]*)\s*:\s*Enum\s*\(([^)]+)\)", RegexOptions.IgnoreCase))
                {
                    var fieldName = em.Groups[1].Value.Trim();
                    var members = ParseEnumMembers(em.Groups[2].Value);
                    if (members.Count < 2) continue;
                    var hasRegistered = bp.EnumContracts.Any(ec =>
                    {
                        var ecSet = new HashSet<string>(ec.Values.Select(v => v.Trim()), StringComparer.OrdinalIgnoreCase);
                        return ecSet.SetEquals(members) || ecSet.IsSupersetOf(members);
                    });
                    if (!hasRegistered)
                    {
                        Add("MissingCanonicalEnum", "MissingContract", "High",
                            $"DataModel:{dm.EntityName}.{fieldName} (Enum({string.Join(", ", members)}))",
                            $"資料模型 {dm.EntityName}",
                            $"資料模型「{dm.EntityName}.{fieldName}」使用內嵌列舉 Enum({string.Join(", ", members)})，但權威列舉清冊（enumContracts）缺少對應定義，易造成跨章節成員漂移。",
                            $"於 enumContracts 補齊「{dm.EntityName}{fieldName}」權威列舉定義（成員：[{string.Join(", ", members)}]）。",
                            isBlocking: true);
                    }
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
        var commonNonTypeWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Errors", "Error", "Throws", "Returns", "Async", "Sync", "Optional", "Required",
            "HTTP", "REST", "API", "JSON", "CSV", "PDF", "PNG", "JPG", "UTC", "GET", "POST", "PUT", "DELETE", "PATCH",
            "RBAC", "OIDC", "JWT", "SQL", "URL", "URI", "UUID", "GUID", "Email", "Teams", "SMS", "Webhook", "System", "Admin", "User"
        };
        void CheckTextualInterfaceDtos(string location, string sourceEvidence, string contractText, bool requireDtoSuffixOrReturn)
        {
            if (string.IsNullOrWhiteSpace(contractText)) return;
            var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Extract custom types strictly from TYPE positions: return types (-> T), parameter types (: T), and generic args (<T>) — catches SendStatus without false-flagging shorthand method names like StartBelt/StopBelt!
            foreach (Match m in Regex.Matches(contractText, @"(?:->|:\s*)\s*([A-Za-z0-9_]+(?:<[A-Za-z0-9_<>,\s\?]+>)?(?:\[\])?)"))
            {
                foreach (var t in ExtractCustomTypeNames(m.Groups[1].Value))
                {
                    if (!commonNonTypeWords.Contains(t) && !Regex.IsMatch(t, @"^[A-Z0-9_]+$"))
                        candidates.Add(t);
                }
            }
            foreach (Match gm in Regex.Matches(contractText, @"<([^<>]+)>"))
            {
                foreach (var t in ExtractCustomTypeNames(gm.Groups[1].Value))
                {
                    if (!commonNonTypeWords.Contains(t) && !Regex.IsMatch(t, @"^[A-Z0-9_]+$"))
                        candidates.Add(t);
                }
            }
            if (requireDtoSuffixOrReturn)
            {
                var textWithoutMethodNames = Regex.Replace(contractText, @"\b[A-Za-z_][A-Za-z0-9_]*\s*\(", "(");
                foreach (var t in ExtractCustomTypeNames(textWithoutMethodNames))
                {
                    if (!commonNonTypeWords.Contains(t) && dtoSuffixRegex.IsMatch(t) && !Regex.IsMatch(t, @"^[A-Z0-9_]+$"))
                        candidates.Add(t);
                }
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

        // Blind-Spot Fix 1a: Resolve ANY custom return/parameter type in SharedInterfaces (NOT restricted to *Dto suffix — catches e.g. SendStatus!)
        foreach (var si in bp.SharedInterfaces)
        {
            CheckTextualInterfaceDtos($"SharedInterface:{si.InterfaceName}", si.BusinessPurpose, si.ContractOperations, requireDtoSuffixOrReturn: false);
        }

        // Blind-Spot Fix 3: Core operations forbid empty ErrorCodes when catalog exists (without inventing fake codes) + ErrorCodeCatalog sanity check
        if (!isSmall && bp.ErrorCodeCatalog.Length > 0)
        {
            foreach (var ec in bp.ErrorCodeCatalog)
            {
                if (Regex.IsMatch(ec.Category ?? "", @"^\d{3}$") ||
                    ec.Meaning.Trim().Equals(ec.Code.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    Add("InvalidErrorCodeCatalogEntry", "MissingContract", "Medium",
                        $"ErrorCodeCatalog:{ec.Code}",
                        ec.SourceEvidence,
                        $"錯誤碼清冊「{ec.Code}」之分類或語意欄位異常（分類為純數字 HTTP 狀態碼「{ec.Category}」或語意僅重複錯誤碼名稱）。",
                        $"將「{ec.Code}」之 category 修正為 Domain|Security|Validation|External|System，並填寫清楚的失敗語意與恢復動作。",
                        isBlocking: false);
                }
            }
            foreach (var op in bp.OperationContracts)
            {
                var isExtAdapter = adapterNames.Contains(op.OwnerModule) || sharedIfNames.Contains(op.OwnerModule);
                if (!isExtAdapter && op.ErrorCodes.Length == 0)
                {
                    Add("MissingOperationErrorCodes", "MissingContract", "High",
                        $"Operation:{op.OwnerModule}.{op.Name}.ErrorCodes",
                        op.SourceEvidence,
                        $"核心操作「{op.OwnerModule}.{op.Name}」的錯誤碼契約（errorCodes）為空；實作端無法確認預期失敗語意（僅應綁定實際適用之既定錯誤碼，嚴禁為通過檢查虛構錯誤碼）。",
                        $"檢視 errorCodeCatalog 與原始需求，為「{op.OwnerModule}.{op.Name}」補上真實適用的錯誤碼（如權限不足、驗證錯誤、資源不存在或外部失敗）。",
                        isBlocking: true);
                }
            }
        }

        // Blind-Spot Fix 4: Detect duplicate operation signatures & duplicate atomic-op / capability ownership
        if (bp.OperationContracts.Length > 1)
        {
            var seenAopOwner = new Dictionary<string, AiOperationContract>(StringComparer.OrdinalIgnoreCase);
            var seenSig = new Dictionary<string, AiOperationContract>(StringComparer.OrdinalIgnoreCase);
            foreach (var op in bp.OperationContracts)
            {
                if (!string.IsNullOrWhiteSpace(op.AtomicOperationId))
                {
                    if (seenAopOwner.TryGetValue(op.AtomicOperationId, out var prevAopOp))
                    {
                        Add("DuplicateOperationContract", "DesignContradiction", "High",
                            $"Operation:{op.Id} vs {prevAopOp.Id} (AtomicOp:{op.AtomicOperationId})",
                            op.SourceEvidence,
                            $"原子操作「{op.AtomicOperationId}」同時被兩個重複操作契約「{prevAopOp.Id} {prevAopOp.OwnerModule}.{prevAopOp.Name}」與「{op.Id} {op.OwnerModule}.{op.Name}」重複承接。",
                            $"保留單一權威操作契約並移除重複項目。",
                            isBlocking: true);
                    }
                    else seenAopOwner[op.AtomicOperationId] = op;
                }

                var normParams = string.Join(",", op.Parameters.Select(p => p.Type.Trim().ToLowerInvariant()));
                var sigKey = $"{op.OwnerModule.Trim().ToLowerInvariant()}|({normParams})->{op.ReturnType.Trim().ToLowerInvariant()}";
                if (seenSig.TryGetValue(sigKey, out var prevSigOp) && !prevSigOp.Name.Equals(op.Name, StringComparison.OrdinalIgnoreCase))
                {
                    static string VerbGroup(string n)
                    {
                        var v = Regex.Match(n ?? "", @"^(Start|Stop|Begin|End|TurnOn|TurnOff|Enable|Disable|Lock|Unlock|CheckIn|CheckOut|Create|Add|Register|Insert|Cancel|Delete|Remove|Modify|Update|Edit|Reassign|Query|Get|List|Search|Find|Report|Upload|Submit|Export|Generate|Send|Notify|Approve|Reject|Charge|Refund)", RegexOptions.IgnoreCase).Value.ToLowerInvariant();
                        return v switch
                        {
                            "report" or "upload" or "submit" => "submit_report",
                            "export" or "generate" => "export_gen",
                            "query" or "get" or "list" or "search" or "find" => "read",
                            "create" or "add" or "register" or "insert" => "create",
                            "modify" or "update" or "edit" or "reassign" => "update",
                            "cancel" or "delete" or "remove" => "cancel",
                            "send" or "notify" => "notify",
                            _ => v
                        };
                    }
                    static HashSet<string> SplitPascal(string n) =>
                        Regex.Matches(n ?? "", @"[A-Z][a-z0-9]+|[a-z0-9]+|[\u4e00-\u9fff]{2,}")
                             .Select(x => x.Value.ToLowerInvariant())
                             .Where(x => x.Length >= 3)
                             .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var distinctBoundAops = !string.IsNullOrWhiteSpace(prevSigOp.AtomicOperationId) &&
                                            !string.IsNullOrWhiteSpace(op.AtomicOperationId) &&
                                            !prevSigOp.AtomicOperationId.Equals(op.AtomicOperationId, StringComparison.OrdinalIgnoreCase);
                    var genericTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        "calculate", "compute", "count", "parse", "format", "process", "handle", "execute", "run",
                        "get", "set", "read", "write", "load", "save", "check", "validate", "verify", "print", "output"
                    };
                    var nouns1 = SplitPascal(prevSigOp.Name).Where(t => !genericTokens.Contains(t)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var nouns2 = SplitPascal(op.Name).Where(t => !genericTokens.Contains(t)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var sharedDomainNouns = nouns1.Intersect(nouns2, StringComparer.OrdinalIgnoreCase).Any();
                    var hasCustomSigType = ExtractCustomTypeNames(normParams + " " + op.ReturnType).Any();
                    var vg1 = VerbGroup(prevSigOp.Name);
                    var vg2 = VerbGroup(op.Name);
                    var compatibleVerb = string.IsNullOrEmpty(vg1) || string.IsNullOrEmpty(vg2) || vg1 == vg2;
                    var sameCap = prevSigOp.CapabilityIds.Intersect(op.CapabilityIds, StringComparer.OrdinalIgnoreCase).Any() ||
                                  string.IsNullOrWhiteSpace(prevSigOp.AtomicOperationId) || string.IsNullOrWhiteSpace(op.AtomicOperationId);
                    if (!distinctBoundAops && sameCap && compatibleVerb && (sharedDomainNouns || (hasCustomSigType && SplitPascal(prevSigOp.Name).Intersect(SplitPascal(op.Name), StringComparer.OrdinalIgnoreCase).Any())))
                    {
                        Add("DuplicateOperationContract", "DesignContradiction", "High",
                            $"Operation:{prevSigOp.Id} ({prevSigOp.Name}) vs {op.Id} ({op.Name})",
                            op.SourceEvidence,
                            $"模組「{op.OwnerModule}」存在兩個簽章完全重疊之競爭操作契約：「{prevSigOp.Id} {prevSigOp.Name}」與「{op.Id} {op.Name}」（參數與回傳型別相同），易導致實作分歧。",
                            $"整併為單一權威操作契約並明確對應唯一的 atomicOperationId。",
                            isBlocking: true);
                    }
                }
                else seenSig[sigKey] = op;
            }

            // Detect unlinked orphan op duplicating a linked op on the same OwnerModule + CapabilityId with overlapping verb
            foreach (var orphan in bp.OperationContracts.Where(o => string.IsNullOrWhiteSpace(o.AtomicOperationId)))
            {
                var verb = Regex.Match(orphan.Name, @"^(Create|Query|Get|List|Update|Modify|Cancel|Delete|CheckIn|CheckOut|Report|Upload|Export|Generate|Send|Notify|Process)", RegexOptions.IgnoreCase).Value;
                if (string.IsNullOrWhiteSpace(verb)) continue;
                var twin = bp.OperationContracts.FirstOrDefault(o =>
                    !o.Id.Equals(orphan.Id, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(o.AtomicOperationId) &&
                    o.OwnerModule.Equals(orphan.OwnerModule, StringComparison.OrdinalIgnoreCase) &&
                    o.CapabilityIds.Intersect(orphan.CapabilityIds, StringComparer.OrdinalIgnoreCase).Any() &&
                    o.Name.StartsWith(verb, StringComparison.OrdinalIgnoreCase));
                if (twin is not null)
                {
                    Add("DuplicateOperationContract", "DesignContradiction", "High",
                        $"Operation:{orphan.Id} ({orphan.Name}) vs {twin.Id} ({twin.Name})",
                        orphan.SourceEvidence,
                        $"未綁定原子操作之孤兒契約「{orphan.Id} {orphan.OwnerModule}.{orphan.Name}」與已綁定「{twin.AtomicOperationId}」的操作「{twin.Id} {twin.OwnerModule}.{twin.Name}」職責重複。",
                        $"移除重複之未綁定操作「{orphan.Id}」，統一使用權威操作「{twin.Id}」。",
                        isBlocking: true);
                }
            }
        }
        var bareMethodVerbPrefixRx = new Regex(@"^(Get|Set|Create|Update|Delete|Remove|Add|Run|Execute|Start|Stop|Generate|Export|Import|Save|Load|Read|Write|Send|Publish|Notify|Check|Verify|Validate|Scan|Ping|Connect|Disconnect|Rotate|Configure|Initialize|Recover|Handle|Query|List|Find|Search|Fetch|Parse|Build|Render|Compute|Calculate|Process|Submit|Approve|Reject|Cancel|Close|Lock|Unlock|Reset)[A-Z]", RegexOptions.Compiled);
        foreach (var m in modules)
        {
            if (string.IsNullOrWhiteSpace(m.InterfaceContract)) continue;
            // Skip bare comma-separated method name lists (e.g. "GenerateReport, SaveTestData") that carry no type syntax (: or -> or <T>)
            var hasTypeSyntax = m.InterfaceContract.Contains("->", StringComparison.Ordinal)
                || m.InterfaceContract.Contains(':')
                || m.InterfaceContract.Contains('<');
            var modIfaceWithoutMethodNames = Regex.Replace(m.InterfaceContract, @"\b[A-Za-z_][A-Za-z0-9_]*\s*\(", "(");
            foreach (var t in ExtractCustomTypeNames(modIfaceWithoutMethodNames).Where(x => dtoSuffixRegex.IsMatch(x)))
            {
                if (!hasTypeSyntax && bareMethodVerbPrefixRx.IsMatch(t)) continue;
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

        // Blind-Spot Fix 2: Non-automatic StateLifecycle transitions MUST have a corresponding OperationContract or verifiable trigger!
        if (!isSmall && bp.StateLifecycles.Length > 0 && bp.OperationContracts.Length > 0)
        {
            var opCorpus = bp.OperationContracts.Select(o => new
            {
                Op = o,
                Norm = NormalizeForSourceMatch($"{o.Name} {o.OwnerModule} {o.SourceEvidence} {o.ReturnType} {string.Join(" ", o.Parameters.Select(p => p.Name + " " + p.Type))}")
            }).ToArray();
            var aopCorpus = bp.RequiredAtomicOperations.Select(a => NormalizeForSourceMatch($"{a.Name} {a.TriggerCondition} {a.ExpectedOutputSummary}")).ToArray();
            var assertCorpus = bp.AcceptanceAssertions.Select(a => new { a.When, a.Then, Norm = NormalizeForSourceMatch($"{a.When} {a.Then}") }).ToArray();
            var autoInitRegex = new Regex(@"(?:建立成功|初始化|系統初始化|auto[- ]?init|on\s+create)", RegexOptions.IgnoreCase);

            foreach (var sl in bp.StateLifecycles)
            {
                var transList = sl.Transitions.Length > 0
                    ? sl.Transitions.Select(t => (t.FromState, t.ToState, t.Trigger, t.IsRollback)).ToList()
                    : sl.AllowedTransitions.Select(raw =>
                    {
                        var m = Regex.Match(raw, @"([A-Za-z0-9_]+)\s*(?:->|→)\s*([A-Za-z0-9_]+)(?:\s*[（(]([^）)]+)[）)])?");
                        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, false) : ("", "", "", false);
                    }).Where(x => !string.IsNullOrWhiteSpace(x.Item1)).ToList();

                foreach (var (fromSt, toSt, trigger, isRb) in transList)
                {
                    if (isRb || autoInitRegex.IsMatch(trigger ?? "")) continue;
                    var isManualOrScheduled = Regex.IsMatch(trigger ?? "", @"(?:人工|手動|延時|延長|斷電|解鎖|解除|強制|停用|(?<!可|不可)恢復|核准|駁回|取消|簽到|簽退|排程|逾時|超時|超過|manual|extend|power|unlock|cancel|approve|reject|schedule|timeout|overtime)", RegexOptions.IgnoreCase);
                    if (!isManualOrScheduled) continue;

                    var normTrigger = NormalizeForSourceMatch(trigger ?? "");
                    var triggerOnlyTokens = ExtractSourceMatchTokens(trigger ?? "");
                    var triggerTokens = ExtractSourceMatchTokens($"{trigger} {toSt}");
                    var hasOp = bp.OperationContracts.Any(op =>
                            !string.IsNullOrWhiteSpace(normTrigger) &&
                            (NormalizeForSourceMatch(op.Name).Equals(normTrigger, StringComparison.OrdinalIgnoreCase) ||
                             (normTrigger.Length >= 4 && NormalizeForSourceMatch(op.Name).Contains(normTrigger, StringComparison.OrdinalIgnoreCase))))
                        || opCorpus.Any(o =>
                            (!string.IsNullOrWhiteSpace(normTrigger) && normTrigger.Length >= 4 && o.Norm.Contains(normTrigger, StringComparison.OrdinalIgnoreCase)) ||
                            o.Norm.Contains(NormalizeForSourceMatch(toSt), StringComparison.OrdinalIgnoreCase) ||
                            (triggerOnlyTokens.Count > 0 && triggerOnlyTokens.All(t => o.Norm.Contains(t, StringComparison.OrdinalIgnoreCase))) ||
                            (triggerTokens.Count > 0 && triggerTokens.Count(t => o.Norm.Contains(t, StringComparison.OrdinalIgnoreCase)) >= Math.Min(2, triggerTokens.Count)));
                    var hasAopAndOp = !hasOp && bp.RequiredAtomicOperations.Any(a =>
                    {
                        var aNorm = NormalizeForSourceMatch($"{a.Name} {a.TriggerCondition} {a.ExpectedOutputSummary}");
                        var hitAop = triggerTokens.Count > 0 && triggerTokens.Count(t => aNorm.Contains(t, StringComparison.OrdinalIgnoreCase)) >= Math.Min(2, triggerTokens.Count);
                        return hitAop && FindMatchingOperationContract(a, bp.OperationContracts) is not null;
                    });

                    if (!hasOp && !hasAopAndOp)
                    {
                        Add("OrphanStateTransition", "MissingContract", "High",
                            $"StateLifecycle:{sl.EntityName} ({fromSt}->{toSt} / {Truncate(trigger ?? "", 30)})",
                            $"狀態機 {sl.EntityName}",
                            $"狀態機「{sl.EntityName}」定義了非自動狀態轉換「{fromSt} → {toSt}（觸發：{trigger}）」，但 operationContracts 中找不到對應的實作操作契約或可驗證觸發入口。",
                            $"於 operationContracts 補齊負責執行「{fromSt} → {toSt}（{trigger}）」的具體操作契約（含角色與錯誤碼），或移除無對應入口的孤兒轉換。",
                            isBlocking: true);
                    }
                }
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 7: Rolling time-window invariants require a timestamped historical record entity
        // (Only trigger on genuine rolling time-window rules or PerTimeWindow scope — NOT ordinary audit logging flags!)
        // ---------------------------------------------------------------------
        var rollingWindowRegex = new Regex(@"(\d+\s*(?:天|日|小時|週|月|分鐘|days?|hours?|weeks?|months?)\s*(?:內|以內|滾動|滑動|累計|累積))|((?:rolling|sliding|past|last|within)\s+\d+\s*(?:day|hour|week|month)s?)", RegexOptions.IgnoreCase);
        var hasRollingWindowRule = bp.BusinessInvariants.Any(inv => inv.Scope.Equals("PerTimeWindow", StringComparison.OrdinalIgnoreCase) || rollingWindowRegex.IsMatch(inv.RuleStatement))
            || rollingWindowRegex.IsMatch(bp.RequirementSummary ?? "")
            || (confirmedDecisions is not null && confirmedDecisions.Any(d => rollingWindowRegex.IsMatch(d.Answer)));

        // CHECK 7B: Entity vs BusinessInvariant composite unique-key consistency (catch missing dimension fields like Angle)
        var uniqueKeyExtractRx = new Regex(@"(?:唯一約束|unique(?:\s+constraint|\s+key)?)\s*[（(]?\s*([A-Za-z][A-Za-z0-9_]*(?:\s*\+\s*[A-Za-z][A-Za-z0-9_]*)+)\s*[）)]?|([A-Za-z][A-Za-z0-9_]*(?:\s*\+\s*[A-Za-z][A-Za-z0-9_]*)+)\s*唯一", RegexOptions.IgnoreCase);
        foreach (var inv in bp.BusinessInvariants)
        {
            var invKeyMatch = uniqueKeyExtractRx.Match($"{inv.ConcurrencyProtection} {inv.RuleStatement}");
            if (!invKeyMatch.Success) continue;
            var invRaw = !string.IsNullOrWhiteSpace(invKeyMatch.Groups[1].Value) ? invKeyMatch.Groups[1].Value : invKeyMatch.Groups[2].Value;
            var invFields = invRaw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (invFields.Length < 2) continue;
            var targetDm = bp.CoreDataModels.FirstOrDefault(dm => dm.EntityName.Equals(inv.Scope.Trim(), StringComparison.OrdinalIgnoreCase));
            if (targetDm is null) continue;
            var missingInEntity = invFields.Where(f => !Regex.IsMatch(targetDm.KeyFields ?? "", $@"\b{Regex.Escape(f)}\b", RegexOptions.IgnoreCase)).ToArray();
            var dmKeyMatch = uniqueKeyExtractRx.Match(targetDm.ValidationAndConstraints ?? "");
            var dmFields = dmKeyMatch.Success
                ? (!string.IsNullOrWhiteSpace(dmKeyMatch.Groups[1].Value) ? dmKeyMatch.Groups[1].Value : dmKeyMatch.Groups[2].Value)
                    .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : [];
            var constraintDrift = dmFields.Length > 0 && !new HashSet<string>(invFields, StringComparer.OrdinalIgnoreCase).SetEquals(dmFields);
            if (missingInEntity.Length > 0 || constraintDrift)
            {
                Add("UniqueConstraintMismatch", "DesignContradiction", "High",
                    $"DataModel:{targetDm.EntityName} vs Invariant:{inv.Id}",
                    inv.SourceEvidence,
                    $"資料模型「{targetDm.EntityName}」與業務不變條件「{inv.Id}」唯一約束不一致" +
                    (missingInEntity.Length > 0 ? $"（實體缺少欄位：{string.Join("、", missingInEntity)}）" : "") +
                    (constraintDrift ? $"（實體定義為 {string.Join("+", dmFields)}，但規則要求 {string.Join("+", invFields)}）" : "") + "。",
                    $"同步補齊「{targetDm.EntityName}」缺少之維度欄位並統一唯一約束定義。",
                    isBlocking: true);
            }
        }

        // CHECK 7C: Guard against unauthorized tool auto-switching on error without requirement evidence
        var toolSwitchRx = new Regex(@"(?<!禁止|不得|不可|嚴禁|不允許)(?:切換工具|改用其他工具|自動切換至?其他工具|switch\s+(?:to\s+another\s+)?tool|fallback\s+to\s+another\s+tool)", RegexOptions.IgnoreCase);
        var sourceAllowsToolSwitch = toolSwitchRx.IsMatch(requirementText ?? "")
            || (confirmedDecisions is not null && confirmedDecisions.Any(d => toolSwitchRx.IsMatch(d.Answer)))
            || bp.Flowchart.RecoveryAndLoopPaths.Any(r => toolSwitchRx.IsMatch(r));
        if (!sourceAllowsToolSwitch)
        {
            foreach (var ec in bp.ErrorCodeCatalog)
            {
                if (toolSwitchRx.IsMatch(ec.RecoveryAction ?? ""))
                {
                    Add("UnauthorizedToolSwitchRule", "DesignContradiction", "High",
                        $"ErrorCode:{ec.Code}",
                        ec.SourceEvidence,
                        $"錯誤碼「{ec.Code}」的恢復策略包含「{ec.RecoveryAction}」，但原始需求與已確認決策並未授權失敗時自動切換其他工具。",
                        $"修正「{ec.Code}」恢復策略為依流程重試或中止回報，禁止未經授權自動切換工具。",
                        isBlocking: true);
                }
            }
        }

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

        // Blind-Spot Fix 5: Cross-check plain-text AcceptanceTests against authoritative OperationContracts.ErrorCodes & StateLifecycles!
        if (!isSmall && bp.AcceptanceTests.Length > 0)
        {
            for (var ti = 0; ti < bp.AcceptanceTests.Length; ti++)
            {
                var testText = bp.AcceptanceTests[ti] ?? "";
                if (string.IsNullOrWhiteSpace(testText)) continue;

                // 5a. Explicit error code symbol mentioned alongside a single OperationContract name
                if (errorCodesDefined.Count > 0 && bp.OperationContracts.Length > 0)
                {
                    var mentionedCodes = errorCodesDefined.Where(c => Regex.IsMatch(testText, $@"(?<![A-Za-z0-9_]){Regex.Escape(c)}(?![A-Za-z0-9_])")).ToArray();
                    if (mentionedCodes.Length > 0)
                    {
                        var matchedOps = bp.OperationContracts.Where(op => Regex.IsMatch(testText, $@"(?<![A-Za-z0-9_]){Regex.Escape(op.Name)}(?![A-Za-z0-9_])", RegexOptions.IgnoreCase)).ToArray();
                        if (matchedOps.Length == 1)
                        {
                            var op = matchedOps[0];
                            foreach (var code in mentionedCodes)
                            {
                                if (!op.ErrorCodes.Any(x => x.Equals(code, StringComparison.OrdinalIgnoreCase)))
                                {
                                    Add("TextTestContractConflict", "DesignContradiction", "High",
                                        $"AcceptanceTests[{ti + 1}] vs Operation:{op.OwnerModule}.{op.Name} (ErrorCode:{code})",
                                        $"補充驗收測試 #{ti + 1}",
                                        $"純文字驗收測試「{Truncate(testText, 70)}」引用操作「{op.OwnerModule}.{op.Name}」回傳錯誤碼「{code}」，但該權威操作契約未宣告「{code}」。",
                                        $"補齊「{op.OwnerModule}.{op.Name}」的錯誤碼「{code}」或修正測試描述以對齊權威契約。",
                                        isBlocking: true);
                                }
                            }
                        }
                    }
                }

                // 5b. Explicit target state in "Then ... 狀態變為/轉為 <State>" vs StateLifecycle transitions triggered by the same action!
                var thenMatch = Regex.Match(testText, @"(?:Then|預期|結果)[^。；\n]*?(?:狀態(?:變為|轉為|切換為|維持為?)|status\s*(?:=|becomes|is))\s*([A-Z][A-Za-z0-9_]{2,})", RegexOptions.IgnoreCase);
                if (thenMatch.Success)
                {
                    var claimedState = thenMatch.Groups[1].Value.Trim();
                    foreach (var sl in bp.StateLifecycles)
                    {
                        if (!sl.States.Any(s => s.Equals(claimedState, StringComparison.OrdinalIgnoreCase))) continue;
                        // Check if test also mentions a subsequent trigger phrase whose lifecycle transition actually lands in a DIFFERENT state (e.g. 開啟電源 -> InUse vs text saying CheckedIn!)
                        var conflictingTrans = sl.Transitions.FirstOrDefault(t =>
                            t.FromState.Equals(claimedState, StringComparison.OrdinalIgnoreCase) &&
                            !t.ToState.Equals(claimedState, StringComparison.OrdinalIgnoreCase) &&
                            !t.IsRollback &&
                            !string.IsNullOrWhiteSpace(t.Trigger) &&
                            ExtractSourceMatchTokens(t.Trigger).Count >= 2 &&
                            ExtractSourceMatchTokens(t.Trigger).Count(tok => NormalizeForSourceMatch(testText).Contains(tok, StringComparison.OrdinalIgnoreCase)) >= 2);
                        if (conflictingTrans is not null)
                        {
                            Add("TextTestContractConflict", "DesignContradiction", "Medium",
                                $"AcceptanceTests[{ti + 1}] vs StateLifecycle:{sl.EntityName} ({claimedState} vs {conflictingTrans.ToState})",
                                $"補充驗收測試 #{ti + 1}（SemanticReviewRequired）",
                                $"純文字驗收測試「{Truncate(testText, 80)}」同時觸發「{conflictingTrans.Trigger}」並宣稱結果狀態為「{claimedState}」，但狀態機定義觸發「{conflictingTrans.Trigger}」應轉移至「{conflictingTrans.ToState}」（語意需人工核對確認）。",
                                $"核對並統一純文字測試與狀態機「{sl.EntityName}」之最終狀態（{claimedState} 或 {conflictingTrans.ToState}）。",
                                isBlocking: false);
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

        // CHECK 9B (Task 1): StateLifecycle vs ErrorCodeCatalog Continue-on-Single-Point Recovery Consistency (Global)
        if (bp.StateLifecycles.Length > 0 && bp.ErrorCodeCatalog.Length > 0)
        {
            foreach (var ec in bp.ErrorCodeCatalog)
            {
                if (!IsContinueOnSinglePointRecovery(ec.RecoveryAction)) continue;
                var stateCheck = DetectContinueVsAbortContradiction(bp, [ec], $"{ec.Code} {ec.Meaning}");
                if (stateCheck.HasContradiction)
                {
                    Add("StateMachineRecoveryContradiction", "DesignContradiction", "High",
                        $"ErrorCode:{ec.Code} vs StateLifecycles",
                        $"錯誤碼 {ec.Code} 與狀態機轉移一致性",
                        stateCheck.Detail,
                        "於狀態機 Transitions 與 AllowedTransitions 明確區分單點可恢復異常續跑轉移與連續／不可恢復失敗轉移至 FAILED，並補齊對應驗收斷言。",
                        isBlocking: true);
                }
            }
        }

        // CHECK 9C (Task 2): Core Operation Completeness — Setup-Only Port/Adapter & Boilerplate-Only Result DTO
        if (!isSmall && bp.OperationContracts.Length > 0)
        {
            var retDtoByName = bp.DtoContracts
                .Where(d => !string.IsNullOrWhiteSpace(d.Name))
                .GroupBy(d => d.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // 9C-1: Boilerplate-only *Result DTO returned by an operation whose capability/assertion requires substantive output data
            foreach (var op in bp.OperationContracts)
            {
                if (moduleNames.Count > 0 && !moduleNames.Contains(op.OwnerModule.Trim())) continue;
                foreach (var retType in ExtractCustomTypeNames(op.ReturnType))
                {
                    if (!retDtoByName.TryGetValue(retType, out var dto)) continue;
                    if (IsBoilerplateOnlyResultDto(dto) && OperationRequiresSubstantiveOutput(op, bp))
                    {
                        var curFields = dto.Fields.Length > 0 ? string.Join("、", dto.Fields.Select(f => f.Name)) : "無欄位";
                        Add("IncompleteOperationResultDto", "MissingContract", "High",
                            $"Dto:{dto.Name} (returned by {op.OwnerModule}.{op.Name})",
                            $"操作輸出模型 {dto.Name}",
                            $"操作「{op.OwnerModule}.{op.Name}」的回傳資料模型「{dto.Name}」僅含通用狀態欄位（{curFields}），缺少原始需求要求之量測／結果輸出欄位。",
                            $"依既有核心資料模型補齊「{dto.Name}」的必要輸出數據、單位與有效狀態欄位（禁止捏造實機 CLI／API 協定）。",
                            isBlocking: true);
                    }
                }
            }

            // 9C-2: ExternalAdapter / Port module owns a core execution capability but only defines setup/init/config operations
            foreach (var mod in bp.SuggestedModules)
            {
                if (moduleNames.Count > 0 && !moduleNames.Contains(mod.Name.Trim())) continue;
                var modPorts = bp.SharedInterfaces.Where(si =>
                    si.ConcreteAdapters.Any(a => a.Equals(mod.Name, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(mod.SharedInterface) && mod.SharedInterface.Contains(si.InterfaceName, StringComparison.OrdinalIgnoreCase))).ToArray();
                var isPortBacked = mod.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) || modPorts.Length > 0;
                if (!isPortBacked) continue;

                var modOps = bp.OperationContracts.Where(o => o.OwnerModule.Equals(mod.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (modOps.Length == 0 || !modOps.All(o => IsSetupOrConfigOnlyOpName(o.Name))) continue;

                var linkedCaps = FindMappedCoreCapabilitiesForModule(mod, modOps, bp);
                var execCap = linkedCaps.FirstOrDefault(CapabilityRequiresCoreExecution);
                if (execCap is not null)
                {
                    var portLabel = modPorts.Length > 0 ? string.Join("、", modPorts.Select(p => p.InterfaceName)) : mod.Name;
                    var opLabels = string.Join("、", modOps.Select(o => o.Name));
                    Add("SetupOnlyInterfaceMissingExecutionOp", "MissingContract", "High",
                        $"Module:{mod.Name} / Interface:{portLabel} / Capability:{execCap.Id}",
                        $"必要功能 {execCap.Id}（{execCap.Name}）核心執行契約",
                        $"模組「{mod.Name}」（介面「{portLabel}」）承接核心功能「{execCap.Id} {execCap.Name}」，但目前僅定義初始化／設定類操作（{opLabels}），缺少實際執行與輸出結果之抽象操作契約。",
                        $"於「{portLabel}」與「{mod.Name}」補齊核心抽象執行操作契約、結構化輸出模型與 Mock 驗收斷言（不更換既有模組與介面架構，亦不捏造實機指令）。",
                        isBlocking: true);
                }
            }
        }

        // CHECK 9D (Task 3): AcceptanceAssertion Module.Method Reference Integrity
        if (bp.AcceptanceAssertions.Length > 0 && bp.OperationContracts.Length > 0)
        {
            foreach (var a in bp.AcceptanceAssertions)
            {
                var invalidRef = FindInvalidModuleOperationRef(a, bp, moduleNames);
                if (invalidRef.HasInvalidRef)
                {
                    Add("AssertionInvalidOperationRef", "DesignContradiction", "High",
                        $"AcceptanceAssertion:{a.Id} ({invalidRef.ReferencedModule}.{invalidRef.ReferencedMethod})",
                        $"驗收斷言 {a.Id} 方法引用一致性",
                        invalidRef.Detail,
                        $"將驗收斷言「{a.Id}」更正為「{invalidRef.ReferencedModule}」實際存在之操作契約，並對齊其輸入輸出型別。",
                        isBlocking: true);
                }
            }
        }

        // CHECK 10: Flowchart MissingOrExceptionPaths Closure Verification (Single Source of Truth with Step 3/Step 4 UI & MD)
        if (!string.IsNullOrWhiteSpace(designScope) && bp.Flowchart.MissingOrExceptionPaths.Length > 0 && modules.Count > 0)
        {
            var exResolutions = EvaluateExceptionPathResolutions(bp, moduleNames, confirmedDecisions, designScope, allAnswers);
            foreach (var er in exResolutions)
            {
                if (er.BlocksProgression)
                {
                    Add("UnresolvedExceptionPath", er.StatusCode == "CoreBusinessPending" ? "MissingData" : "MissingContract", "High",
                        $"ExceptionPath:{er.Id} ({er.OwnerModule})",
                        er.SourceTrace,
                        $"流程圖異常／缺漏項目「{er.OriginalGap}」目前狀態為「{er.StatusLabel}」：{er.BlockingReason}",
                        er.EngineerActionNeeded,
                        isBlocking: true);
                }
                else if (er.StatusCode == "ExternalSpecPending")
                {
                    Add("ExternalExceptionSpecPending", "MissingData", "Informational",
                        $"ExceptionPath:{er.Id} ({er.OwnerModule})",
                        er.SourceTrace,
                        $"流程圖異常／缺漏項目「{er.OriginalGap}」已完成 Port/Adapter 隔離與內部模擬錯誤契約（{string.Join("、", er.LinkedErrorCodes)}），外部實機協定細節留待第 13 節追蹤（本版開發範圍不阻擋）。",
                        er.EngineerActionNeeded,
                        isBlocking: false);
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
        var skipNonTypeTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Errors", "Error", "Throws", "Returns", "Async", "Sync", "Optional", "Required",
            "HTTP", "REST", "API", "JSON", "CSV", "PDF", "PNG", "JPG", "UTC", "GET", "POST", "PUT", "DELETE", "PATCH",
            "RBAC", "OIDC", "JWT", "SQL", "URL", "URI", "UUID", "GUID", "Email", "Teams", "SMS", "Webhook", "System", "Admin", "User"
        };
        foreach (var si in bp.SharedInterfaces)
        {
            foreach (Match m in Regex.Matches(si.ContractOperations ?? "", @"(?:->|:\s*)\s*([A-Za-z0-9_]+(?:<[A-Za-z0-9_<>,\s\?]+>)?(?:\[\])?)"))
            {
                foreach (var t in ExtractCustomTypeNames(m.Groups[1].Value))
                {
                    if (!dataModels.Contains(t) && !enums.Contains(t) && !skipNonTypeTokens.Contains(t) && !Regex.IsMatch(t, @"^[A-Z0-9_]+$"))
                        referencedDtos.Add(t);
                }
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
            : sourceAudit.AuditStatus is "Verified" or "SemanticReviewRequired" && missingSourceBlockingCount == 0 && sourceRequiredCount <= coveredAtomicOps;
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
            MissingSourceCount = missingSourceBlockingCount,
            SourceCitationTotalCount = sourceAudit?.SourceCitationTotalCount ?? 0,
            SourceCitationVerifiedCount = sourceAudit?.SourceCitationVerifiedCount ?? 0,
            SemanticReviewRequiredCount = sourceAudit?.SemanticReviewRequiredCount ?? 0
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

    private static string ExtractEffectiveDependenciesSegment(string? deps)
    {
        if (string.IsNullOrWhiteSpace(deps)) return "";
        var m = Regex.Match(deps, @"相依關係[：:]([^｜\r\n]+)");
        return m.Success ? m.Groups[1].Value : deps;
    }

    private static string[] ParseDependencyTokens(string? deps)
    {
        var effective = ExtractEffectiveDependenciesSegment(deps);
        if (string.IsNullOrWhiteSpace(effective)) return [];
        return Regex.Matches(effective, @"\b([A-Za-z][A-Za-z0-9_]{2,})\b")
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

    public sealed record ModuleHandoffCandidate(string Name, string InterfaceContract, string ChangeReason);
    public sealed record ModuleHandoffMatch(string[] TargetModuleNames, string MatchEvidence, bool HasEvidence);

    private static readonly HashSet<string> GenericModuleTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "module","service","adapter","manager","controller","handler","system","internal","client","helper",
        "provider","orchestrator","coordinator","workflow","engine","processor","runner","executor","wrapper",
        "port","interface","contract","shared","common","core","base","impl","default","async","task","result",
        "data","model","info","item","list","request","response","input","output","config","option","options",
        "string","void","bool","guid","cancellationtoken","ilogger","iconfiguration","idbconnection","ihttpclientfactory",
        "模組","系統","管理","服務","介面","流程","功能","資料","處理","執行","控制","相依關係","共用介面",
        "角色","外部","核心","本案","工具","元件","規格","分析","建議","設計","開發","整合","驗證","檢查","確認"
    };

    public static ModuleHandoffMatch MatchEvidenceBackedSuccessors(
        ModuleHandoffCandidate prior,
        IReadOnlyList<ModuleHandoffCandidate> activeAdopted)
    {
        if (activeAdopted.Count == 0)
            return new([], "目前無已採納之有效模組可供承接。", false);

        // 1. Exact module name match
        var exact = activeAdopted.FirstOrDefault(a => string.Equals(a.Name.Trim(), prior.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return new([exact.Name.Trim()], $"由最新版同名模組「{exact.Name.Trim()}」直接取代。", true);

        var priorIfs = ExtractInterfaceIdentifiers($"{prior.ChangeReason} {prior.InterfaceContract} {prior.Name}");
        var priorMethods = ExtractMethodIdentifiers(prior.InterfaceContract);
        var priorTokens = ExtractDomainTokens($"{prior.Name} {prior.InterfaceContract} {prior.ChangeReason}");

        var scored = new List<(string Name, int Score, string Evidence)>();
        foreach (var act in activeAdopted)
        {
            var actIfs = ExtractInterfaceIdentifiers($"{act.ChangeReason} {act.InterfaceContract} {act.Name}");
            var actMethods = ExtractMethodIdentifiers(act.InterfaceContract);
            var actTokens = ExtractDomainTokens($"{act.Name} {act.InterfaceContract} {act.ChangeReason}");

            var sharedIfs = priorIfs.Intersect(actIfs, StringComparer.OrdinalIgnoreCase).ToArray();
            var sharedMethods = priorMethods.Intersect(actMethods, StringComparer.OrdinalIgnoreCase).ToArray();
            var sharedTokens = priorTokens.Intersect(actTokens, StringComparer.OrdinalIgnoreCase).ToArray();
            var sharedAsciiTokens = sharedTokens.Where(t => t.Length >= 4 && t.All(c => c < 128)).ToArray();

            var score = sharedIfs.Length * 10 + sharedMethods.Length * 6 + sharedAsciiTokens.Length * 4 + sharedTokens.Length * 2;
            var hasConcreteEvidence = sharedIfs.Length > 0
                || sharedMethods.Length > 0
                || sharedTokens.Length >= 2
                || (sharedAsciiTokens.Length >= 1 && (prior.Name.Contains(sharedAsciiTokens[0], StringComparison.OrdinalIgnoreCase) || act.Name.Contains(sharedAsciiTokens[0], StringComparison.OrdinalIgnoreCase)));

            if (hasConcreteEvidence)
            {
                var reasons = new List<string>();
                if (sharedIfs.Length > 0) reasons.Add($"共用介面 {string.Join("、", sharedIfs.Take(3))}");
                if (sharedMethods.Length > 0) reasons.Add($"操作契約 {string.Join("、", sharedMethods.Take(3))}");
                if (sharedTokens.Length > 0) reasons.Add($"功能語意 {string.Join("、", sharedTokens.Take(4))}");
                scored.Add((act.Name.Trim(), score, string.Join("；", reasons)));
            }
        }

        if (scored.Count == 0)
            return new([], "目前採納之有效模組查無明確介面、操作契約或職責承接證據，不得無證據標示已整併。", false);

        var maxScore = scored.Max(x => x.Score);
        // Keep only the strongest evidence-backed successor(s) (never blindly dumping all adopted modules!)
        var threshold = Math.Max(4, maxScore / 2);
        var winners = scored
            .Where(x => x.Score >= threshold)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (winners.Length == activeAdopted.Count && activeAdopted.Count >= 3 && maxScore < 10)
            return new([], "比對僅見泛用詞彙重疊且缺乏具體介面／操作契約證據，不得無證據指派全部模組承接。", false);

        var names = winners.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var evidence = string.Join("｜", winners.Select(w => $"{w.Name}（{w.Evidence}）"));
        return new(names, $"依具體證據判定承接：{evidence}", true);
    }

    private static HashSet<string> ExtractInterfaceIdentifiers(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(text ?? "", @"\b(I[A-Z][A-Za-z0-9_]{2,})\b"))
        {
            var v = m.Groups[1].Value;
            if (!InfraDependencies.Contains(v)) set.Add(v);
        }
        return set;
    }

    private static HashSet<string> ExtractMethodIdentifiers(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var genericMethods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Execute","ExecuteAsync","Run","RunAsync","Process","ProcessAsync","Handle","HandleAsync","Start","Stop","Init","Get","Set","Create","Update","Delete","Dispose" };
        foreach (Match m in Regex.Matches(text ?? "", @"\b([A-Z][A-Za-z0-9_]{3,})\s*\("))
        {
            var v = m.Groups[1].Value;
            if (!genericMethods.Contains(v)) set.Add(v);
        }
        return set;
    }

    private static HashSet<string> ExtractDomainTokens(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return set;
        foreach (Match m in Regex.Matches(text, @"[A-Z]?[a-z0-9]{3,}|[A-Z]{2,}[0-9]*"))
        {
            var tok = m.Value.Trim();
            if (tok.Length >= 3 && !GenericModuleTokens.Contains(tok))
                set.Add(tok);
        }
        foreach (Match m in Regex.Matches(text, @"[\u4e00-\u9fff]{2,6}"))
        {
            var seg = m.Value;
            if (seg.Length <= 4 && !GenericModuleTokens.Contains(seg))
                set.Add(seg);
            else if (seg.Length > 4)
            {
                for (var i = 0; i <= seg.Length - 2; i += 2)
                {
                    var bi = seg.Substring(i, 2);
                    if (!GenericModuleTokens.Contains(bi)) set.Add(bi);
                }
            }
        }
        return set;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";

    private static readonly Regex PhysicalHardwareEndpointRx = new(
        @"(?i)^(?:DUT(?:\s+WIFI|\s+LAN|\s+WLAN)?|UUT|Control\s*PC|STA\s*PC|LAN\s*PC|Test\s*PC|Client\s*PC|Server\s*PC|Host\s*PC|PC|Laptop|Workstation|Server|Client|Host|WIFI|Wi-?Fi|WLAN|LAN|WAN|NIC|Ethernet|COM\s*Port|USB|Serial|Router|Switch|AP|Access\s*Point|Antenna|Turntable|Fixture|轉接器|轉接頭|轉接設備|轉傳設備|網卡|有線網卡|無線網卡|網路線|連接線|線材|機台|設備|裝置|硬體|感測器|轉盤|治具|天線|路由器|測試點|點位|量測點)$",
        RegexOptions.Compiled);

    private static readonly Regex PureTechnicalModuleNameRx = new(
        @"(?i)^(?:SharedKernel|CommonKernel|CoreKernel|Kernel|SharedDtos?|CommonDtos?|DataTransferObjects?|SharedModels?|CommonModels?|DomainModels?|BaseRepository|GenericRepository|InfraCommon|InfrastructureCommon|SharedInfrastructure|CommonInfrastructure|SharedUtils?|CommonUtils?|CommonHelpers?|SharedHelpers?|SharedPrimitives|CrossCutting|LoggingMiddleware|DiContainer|DependencyInjection)$",
        RegexOptions.Compiled);

    public static bool IsPhysicalHardwareOrEndpoint(string? item)
    {
        if (string.IsNullOrWhiteSpace(item)) return false;
        var s = item.Trim();
        if (PhysicalHardwareEndpointRx.IsMatch(s)) return true;
        // Phrases like "DUT 的 WIFI", "Control PC 有線網卡", "STA PC網卡", "STA PC 端"
        if (Regex.IsMatch(s, @"(?i)^(?:DUT|STA|LAN|Control|Test)\s*(?:PC|WIFI|Wi-?Fi|LAN|設備|端|網卡|主機)(?:\s*(?:網卡|端|設備|主機))?$")) return true;
        // Generic network/OS transport protocols & physical hardware/NIC/bridge/turntable/instrument nouns (not standalone software tools)
        if (Regex.IsMatch(s, @"(?i)^(?:遠程桌面|遠端桌面|RDP|SSH|Telnet|Serial|COM\s*Port|COM埠|COM口|USB|NIC|網卡|有線網卡|無線網卡|Bridge\s*Mode|轉檯|轉檯設備|轉檯硬體|轉台|轉台設備|轉盤|轉盤設備|硬體設備|量測設備|測試設備)$")) return true;
        // Hardware model numbers (e.g. "ASUS RT-BE96U", "AX88U", "Model XX-1234")
        if (Regex.IsMatch(s, @"\b[A-Z]{2,5}-[A-Z0-9]{2,}\b")) return true;
        // Pure direction / traffic / access mode enum values (already modeled as Enum parameters, not separate software tools)
        if (Regex.IsMatch(s, @"(?i)^(?:TX|RX|TRX|UL|DL|Up|Down|Read|Write|Get|Set|In|Out)$")) return true;
        return false;
    }

    public static bool IsPureTechnicalArchitectureModule(string? name, string? interfaceContract = null, string? changeReason = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var trimmed = name.Trim();
        if (PureTechnicalModuleNameRx.IsMatch(trimmed)) return true;
        var combined = $"{trimmed} {interfaceContract} {changeReason}";
        if (Regex.IsMatch(trimmed, @"(?i)(?:SharedKernel|CommonKernel|CommonDto|SharedDto|BaseRepository|GenericRepository|SharedUtility|CommonHelper)")
            && !Regex.IsMatch(combined, @"(?i)(?:chariot|iperf|ping|rssi|report|orchestrat|workflow|billing|order|payment|approval)"))
            return true;
        return false;
    }

    public static bool MatchesExternalToolSubItem(string haystack, string subItem)
    {
        if (string.IsNullOrWhiteSpace(haystack) || string.IsNullOrWhiteSpace(subItem)) return false;
        var s = Regex.Replace(subItem.Trim(), @"(?i)(?:\s+(?:Server|Client|Tool|Service|API|Agent|Daemon|Engine)|(?:工具|軟體|軟件|系統|伺服器|服務|程式))$", "").Trim();
        if (string.IsNullOrWhiteSpace(s)) s = subItem.Trim();
        if (haystack.Contains(s, StringComparison.OrdinalIgnoreCase)) return true;
        // Brand-prefix / version normalization (generic: IxChariot <-> Chariot, Iperf3 <-> Iperf, etc.)
        var strippedPrefix = Regex.Replace(s, @"(?i)^(?:Ix|Open|Lib|Py|Go|Net|Ms)(?=[A-Z])", "");
        if (strippedPrefix.Length >= 4 && !strippedPrefix.Equals(s, StringComparison.OrdinalIgnoreCase) &&
            haystack.Contains(strippedPrefix, StringComparison.OrdinalIgnoreCase))
            return true;
        var strippedVer = Regex.Replace(s, @"\d+$", "");
        if (strippedVer.Length >= 4 && !strippedVer.Equals(s, StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(haystack, $@"(?i)\b{Regex.Escape(strippedVer)}\d*\b"))
            return true;
        return false;
    }

    /// <summary>
    /// Deterministic AI internal technical design remediation (0 LLM calls).
    /// Resolves pure internal technical design defects (unrequested DB/Auth pruning, self-referential ports,
    /// missing internal DTO skeletons, enum/state alignment, wildcard terminal-state expansion, missing dimension fields,
    /// unauthorized tool-switch recovery sanitization, missing core acceptance assertions, and promoting unverified external/business
    /// items into actionable business questions) WITHOUT ever fabricating external device commands, SDKs, or unconfirmed business rules.
    /// </summary>
    private static readonly Regex PureTechnicalQuestionRx = new(
        @"(?i)(?:SharedKernel|DTO|Repository|Dependency\s*Injection|DI\s*容器|內部介面名稱|介面命名|方法簽章|類別命名|資料表正規化|ORM\s*框架|命名空間|Namespace|Interface\s*name)",
        RegexOptions.Compiled);

    private static readonly Regex PureExternalHardwareProtocolGapRx = new(
        @"(?i)(?:通訊協定|序列埠|COM\s*Port|RS-?232|RS-?485|GPIB|硬體控制指令|硬體指令格式|SDK\s*(?:版本|函式|規格)|API\s*(?:端點|認證|規格書)|歸零校準|待提供設備規格書|待實機提供|實體控制協定|實機指令規格待)",
        RegexOptions.Compiled);

    /// <summary>
    /// Extracts normalized semantic topic tokens (tool/protocol names + domain intent clusters + meaningful bigrams)
    /// so overlapping questions with different wording or IDs converge into a single business decision.
    /// </summary>
    public static HashSet<string> ExtractQuestionSemanticTokens(string? text, string? context = null)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var combined = $"{context ?? ""} {text ?? ""}".Trim();
        if (combined.Length == 0) return tokens;

        // Normalize well-known tool/protocol aliases without hardcoding any specific project
        var norm = combined
            .Replace("IxChariot", "Chariot", StringComparison.OrdinalIgnoreCase)
            .Replace("iperf-3", "Iperf3", StringComparison.OrdinalIgnoreCase)
            .Replace("iperf 3", "Iperf3", StringComparison.OrdinalIgnoreCase);

        foreach (Match m in Regex.Matches(norm, @"\b([A-Za-z][A-Za-z0-9_]{1,24})\b"))
        {
            var tok = m.Groups[1].Value.Trim();
            if (tok.Equals("AI", StringComparison.OrdinalIgnoreCase) || tok.Equals("ID", StringComparison.OrdinalIgnoreCase)
                || tok.Equals("Port", StringComparison.OrdinalIgnoreCase) || tok.Equals("Adapter", StringComparison.OrdinalIgnoreCase))
                continue;
            // Strip I*Port wrapper to align IChariotPort -> Chariot, IIperf3Port -> Iperf3
            if (tok.StartsWith("I", StringComparison.Ordinal) && tok.Length > 4 && char.IsUpper(tok[1]) && tok.EndsWith("Port", StringComparison.OrdinalIgnoreCase))
            {
                var core = tok[1..^4];
                if (core.Length >= 2) tokens.Add(core.ToLowerInvariant());
            }
            else
            {
                tokens.Add(tok.ToLowerInvariant());
            }
        }

        // Semantic business intent clusters (generic across domains)
        if (Regex.IsMatch(norm, @"(?i)(?:具體參數|指令參數|參數規則|模擬配置|參數設定|參數映射|測試參數|參數規格|雙向參數|上行與下行|CLI\s*參數|command\s*arg|parameter)"))
            tokens.Add("__INTENT_PARAM_RULE__");
        if (Regex.IsMatch(norm, @"(?i)(?:報告格式|匯出格式|輸出格式|檔案格式|報表格式|CSV|PDF|Excel|JSON)"))
            tokens.Add("__INTENT_EXPORT_FORMAT__");
        if (Regex.IsMatch(norm, @"(?i)(?:逾時|超時|timeout|重試|retry|重連|次數|門檻|閾值)"))
            tokens.Add("__INTENT_TIMEOUT_RETRY__");
        if (Regex.IsMatch(norm, @"(?i)(?:角度|間隔|步進|轉盤|旋轉|degree|angle)"))
            tokens.Add("__INTENT_ANGLE_STEP__");
        if (Regex.IsMatch(norm, @"(?i)(?:故障|異常|錯誤後|失敗後|中斷|中止|鎖定|恢復|skip|abort|lock)"))
            tokens.Add("__INTENT_FAILURE_POLICY__");
        if (Regex.IsMatch(norm, @"(?i)(?:實機|硬體|設備規格|通訊協定|指令格式|待實機|規格後補|模擬模式)"))
            tokens.Add("__INTENT_EXTERNAL_SPEC__");
        if (Regex.IsMatch(norm, @"(?i)(?:測試邏輯|差異處理|邏輯不同|邏輯差異|實現方式|實作方式|運作方式|流量方向|雙向|單向|\bTRX\b)"))
            tokens.Add("__INTENT_MODE_LOGIC__");
        if (Regex.IsMatch(norm, @"(?i)(?:版本選擇|版本差異|支援版本|version\s*select|version\s*diff)"))
            tokens.Add("__INTENT_VERSION_SELECT__");

        // Strip boilerplate prompt phrases before extracting meaningful Chinese 2-char bigrams
        var cleanedZh = Regex.Replace(norm,
            @"(?:請確認|實際測試模式與參數規則|避免\s*AI\s*自行臆測|外部設備／規則細節|作為正式開發依據|目前待確認|待實機確認|具體|如何|為何|是否|需要|系統|應該|規格|模式|測試|請問|下列|以下|相關|我們|目前)",
            " ");
        foreach (Match zm in Regex.Matches(cleanedZh, @"[\u4e00-\u9fff]{2,}"))
        {
            var seg = zm.Value;
            for (var k = 0; k <= seg.Length - 2; k++)
                tokens.Add(seg.Substring(k, 2));
        }

        return tokens;
    }

    /// <summary>
    /// Determines whether a candidate question/item semantically overlaps any existing question or confirmed answer
    /// based on business intent, tool/domain anchors, and semantic token overlap (never ID-only).
    /// </summary>
    public static bool IsSemanticallyOverlapping(string candidateText, string? candidateContext, string existingText, string? existingContext = null)
    {
        var a = ExtractQuestionSemanticTokens(candidateText, candidateContext);
        var b = ExtractQuestionSemanticTokens(existingText, existingContext);
        if (a.Count == 0 || b.Count == 0) return false;

        var shared = a.Intersect(b, StringComparer.OrdinalIgnoreCase).ToArray();
        if (shared.Length == 0) return false;

        var sharedIntents = shared.Where(t => t.StartsWith("__INTENT_", StringComparison.Ordinal)).ToArray();
        var sharedAnchors = shared.Where(t => !t.StartsWith("__INTENT_", StringComparison.Ordinal) && Regex.IsMatch(t, @"^[a-z0-9_]{2,}$")).ToArray();

        // Strong match: shared explicit intent + shared tool/mode anchor (e.g. TRX + __INTENT_PARAM_RULE__, or Iperf3 + TRX)
        if (sharedIntents.Length >= 1 && sharedAnchors.Length >= 1)
            return true;

        // Same specific domain intent cluster for single-decision topics (export format, angle step, timeout/retry)
        if (sharedIntents.Any(i => i is "__INTENT_EXPORT_FORMAT__" or "__INTENT_ANGLE_STEP__" or "__INTENT_TIMEOUT_RETRY__"))
            return true;

        // General Jaccard overlap >= 0.45 with at least 2 meaningful tokens AND either a shared business intent or >= 2 shared non-ASCII domain topic bigrams
        // (Never merge two unrelated questions solely because both mention the same two tool names like Chariot + Iperf3 without sharing intent!)
        var sharedZhTopics = shared.Where(t => !t.StartsWith("__INTENT_", StringComparison.Ordinal) && !Regex.IsMatch(t, @"^[a-z0-9_]+$")).ToArray();
        var unionCount = a.Count + b.Count - shared.Length;
        if (shared.Length >= 2 && unionCount > 0 && (double)shared.Length / unionCount >= 0.45 && (sharedIntents.Length >= 1 || sharedZhTopics.Length >= 2))
            return true;

        return false;
    }

    /// <summary>
    /// Classifies an engineer's business answer into one of 4 canonical lifecycle states:
    /// Unanswered (未回答), Confirmed (已確認), ConfirmedPendingLiveSpec (業務方向已確認、實機規格待補), NotApplicable (已不適用).
    /// </summary>
    private static readonly Regex PureUncertainAnswerRx = new(
        @"不知道|不曉得|不晓得|不清楚|不確定|不确定|尚未決定|尚未决定|尚未確認|尚未确认|未定|待定|待確認|待确认|由\s*AI\s*建議|由\s*AI\s*建议|讓\s*AI\s*決定|让\s*AI\s*决定|\bTBD\b|\bTODO\b|\bunsure\b|\bunknown\b|\bnot\s+sure\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ConfirmedPendingLiveSpecRx = new(
        @"(?:業務方向已確認.*(?:實機|規格|指令|待補|後補)|實機規格待補|實機規格後補|實機後補|實機待補|後補實機|模擬模式驗證|模擬介面驗證|先以.*模擬|本版先.*模擬|本版採模擬|待取得.{1,16}(?:實機|設備|API|指令)規格|待補齊.{1,16}(?:實機|設備|指令)|規格書.{0,8}後續)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static (string Code, string Label, bool IsBusinessResolved) ClassifyBusinessAnswerStatus(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
            return ("Unanswered", "未回答／尚未確認", false);
        var trimmed = answer.Trim();
        if (Regex.IsMatch(trimmed, @"(?:非本版必要|暫不實作|不適用|本版不含|免除|不需實作|\bN/A\b|\bNot\s*Applicable\b)", RegexOptions.IgnoreCase))
            return ("NotApplicable", "已不適用", true);
        if (ConfirmedPendingLiveSpecRx.IsMatch(trimmed) &&
            !Regex.IsMatch(trimmed, @"^(?:尚未確認|尚未決定|不知道|不清楚|不確定|由\s*AI\s*建議|讓\s*AI\s*決定)", RegexOptions.IgnoreCase))
            return ("ConfirmedPendingLiveSpec", "業務方向已確認、實機規格待補", true);
        if (PureUncertainAnswerRx.IsMatch(trimmed))
            return ("Unanswered", "未回答／尚未確認", false);
        return ("Confirmed", "已確認", true);
    }

    private static readonly Regex ExternalIntegrationDetailQuestionRx = new(
        @"(?i)(?:版本差異|版本選擇.*差異|版本.*具體差異|API\s*版本|SDK\s*版本|驅動版本|韌體版本|firmware|driver\s*version|\b\d+\.\d+/\d+\.\d+|指令集|通訊協定|通訊協議|具體指令|指令格式|CLI\s*參數|命令列參數|實機參數|實機規格|實機指令|硬體規格|硬體協定|COM\s*埠.*指令|COM口.*指令|API\s*端點|API\s*規格|API\s*格式|介面細節|測試邏輯.*具體差異|具體實現方式|具體實作方式|模擬具體參數|Bridge\s*Mode\s*具體|SSH\s*金鑰)",
        RegexOptions.Compiled);

    private static readonly Regex CoreBlockingBusinessRuleRx = new(
        @"(?i)(?:核准權限|審核流程|覆核層級|資料保留年限|法規合規|計費規則|定價|退款政策|必備欄位|核心流程順序|是否允許跳過|異常中止策略)",
        RegexOptions.Compiled);

    /// <summary>
    /// Determines generically whether a clarifying question concerns external device/tool version differences,
    /// live API/SDK/CLI protocols, or hardware-specific implementation details that can be deferred behind
    /// an abstract port/mock during CoreWithMockableExternals development without blocking core implementation.
    /// </summary>
    public static bool IsExternalIntegrationDetailQuestion(AiClarifyingQuestion q, AiDesignBlueprint? bp = null)
    {
        var combined = $"{q.Question} {q.WhyNeeded} {q.SourceReference}";
        if (CoreBlockingBusinessRuleRx.IsMatch(q.Question ?? ""))
            return false;
        if (ExternalIntegrationDetailQuestionRx.IsMatch(combined))
            return true;
        if (bp is not null && bp.SharedInterfaces.Length > 0)
        {
            var srcNorm = (q.SourceReference ?? "").Trim();
            foreach (var si in bp.SharedInterfaces)
            {
                if (!string.IsNullOrWhiteSpace(srcNorm) &&
                    !string.IsNullOrWhiteSpace(si.InterfaceName) &&
                    srcNorm.Contains(si.InterfaceName, StringComparison.OrdinalIgnoreCase) &&
                    si.UnverifiedCapabilities.Length > 0)
                    return true;
                if (si.UnverifiedCapabilities.Any(u =>
                    !string.IsNullOrWhiteSpace(u) &&
                    IsSemanticallyOverlapping(q.Question ?? "", q.SourceReference, u, si.InterfaceName)))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Evaluates whether an unanswered/deferred clarifying question MUST block advancing from Step 3 to Step 4
    /// (or Step 4 sealing) under the confirmed DesignScope.
    /// Under CoreWithMockableExternals, external device version/CLI/API/protocol details are tracked independently
    /// as external integration gaps rather than blocking core mockable development.
    /// </summary>
    public static bool BlocksStepAdvanceForScope(AiClarifyingQuestion q, string? designScope, AiDesignBlueprint? bp = null)
    {
        if (!q.BlocksConfirmation) return false;
        var normScope = DesignMaturityGateEvaluator.NormalizeScope(designScope);
        if (normScope == DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals &&
            IsExternalIntegrationDetailQuestion(q, bp))
            return false;
        return true;
    }

    public static bool IsPureTechnicalQuestionForNonCoder(string questionText, string? whyNeeded = null)
    {
        var combined = $"{questionText} {whyNeeded}";
        if (!PureTechnicalQuestionRx.IsMatch(combined)) return false;
        if (Regex.IsMatch(combined, @"(?i)(?:業務規則|設備規格|實機|客戶|輸出格式|報告格式|測試條件|角度|逾時|重試)"))
            return false;
        return true;
    }

    public static AiDesignBlueprint RemediateTechnicalDesign(
        AiDesignBlueprint bp,
        string? requirementText = null,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions = null)
    {
        ArgumentNullException.ThrowIfNull(bp);
        var scope = DetectArchitecturalScopeProfile(requirementText, bp, confirmedDecisions);

        var mods = bp.SuggestedModules.ToList();
        var sharedIfs = bp.SharedInterfaces.ToList();
        var models = bp.CoreDataModels.ToList();
        var lifecycles = bp.StateLifecycles.ToList();
        var enums = bp.EnumContracts.ToList();
        var dtos = bp.DtoContracts.ToList();
        var ops = bp.OperationContracts.ToList();
        var errs = bp.ErrorCodeCatalog.ToList();
        var invariants = bp.BusinessInvariants.ToList();
        var assertions = bp.AcceptanceAssertions.ToList();
        var capMaps = bp.CapabilityMappings.ToList();
        var clarQs = bp.ClarifyingQuestions.ToList();
        var secErr = bp.SecurityPermissionsAndErrors ?? "";

        // -----------------------------------------------------------------
        // 1. Prune unrequested Database & Account/Role hallucinations (Defects #1, #2)
        // -----------------------------------------------------------------
        if (!scope.RequiresPersistenceOrDb)
        {
            for (var i = 0; i < mods.Count; i++)
            {
                var m = mods[i];
                var cleanedDeps = string.Join(", ", ParseDependencyTokens(m.Dependencies)
                    .Where(d => !Regex.IsMatch(d, @"(?i)^(?:Database|DbContext|SqlDatabase|PostgreSQL|MySQL|SqlServer|MongoDB)$")));
                var cleanedResp = Regex.Replace(m.Responsibility ?? "", @"(?:並|、|，|,)?\s*(?:持久化至資料庫|寫入資料庫|儲存至資料庫|存取資料庫)", "並匯出結構化檔案（依需求未啟用資料庫）");
                var cleanedIface = Regex.Replace(m.InterfaceContract ?? "", @"\bSaveToDatabase\b", "ExportReportFile");
                if (cleanedDeps != m.Dependencies || cleanedResp != m.Responsibility || cleanedIface != m.InterfaceContract)
                    mods[i] = m with { Dependencies = cleanedDeps, Responsibility = cleanedResp, InterfaceContract = cleanedIface };
            }
            for (var i = 0; i < sharedIfs.Count; i++)
            {
                var si = sharedIfs[i];
                var cleanedPurpose = Regex.Replace(si.BusinessPurpose ?? "", @"(?:、|，|,)?\s*(?:持久化|資料庫儲存)", "");
                if (cleanedPurpose != si.BusinessPurpose)
                    sharedIfs[i] = si with { BusinessPurpose = cleanedPurpose };
            }
        }
        if (!scope.RequiresAuthOrRoles)
        {
            for (var i = 0; i < ops.Count; i++)
            {
                var o = ops[i];
                if (!string.IsNullOrWhiteSpace(o.ActorOrRole) && Regex.IsMatch(o.ActorOrRole, @"(?:測試員|管理員|審核者|操作員|員工|Admin|User|Role)", RegexOptions.IgnoreCase))
                    ops[i] = o with { ActorOrRole = "操作者／系統（無帳號分級）" };
            }
            if (Regex.IsMatch(secErr, @"(?:僅[^\s，。]{1,8}角色|角色可觸發|RBAC|帳號登入|權限控管)"))
            {
                var errNames = errs.Count > 0 ? string.Join("、", errs.Select(e => e.Code).Take(8)) : "標準錯誤處理";
                secErr = $"本案依原始需求未包含帳號登入與角色權限分級，僅於執行期間透過狀態機排他鎖與唯一約束防止並行衝突；異常依錯誤碼（{errNames}）分類重試或鎖定並留存執行日誌。";
            }
        }

        // -----------------------------------------------------------------
        // 2. Fix self-referential / dangling Orchestrator facade ports (CC-001) & enrich placeholder SharedInterfaces
        // -----------------------------------------------------------------
        var sharedIfNamesSet = sharedIfs.Select(s => s.InterfaceName.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < mods.Count; i++)
        {
            var m = mods[i];
            var selfIfs = ParseDependencyTokens(m.SharedInterface).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var depToks = ParseDependencyTokens(m.Dependencies).ToList();
            var filteredDeps = depToks.Where(d => !selfIfs.Contains(d) || sharedIfNamesSet.Contains(d)).ToList();
            // If an Orchestrator listed its own exposed port (e.g. ITestExecutionPort) in BOTH SharedInterface and Dependencies,
            // remove the self-dependency from Dependencies and register it cleanly if not declared in SharedInterfaces.
            var removedSelf = depToks.Where(d => selfIfs.Contains(d) && !sharedIfNamesSet.Contains(d)).ToArray();
            if (removedSelf.Length > 0)
            {
                var remainingSelf = selfIfs.Except(removedSelf, StringComparer.OrdinalIgnoreCase).ToArray();
                mods[i] = m with
                {
                    Dependencies = string.Join(", ", filteredDeps),
                    SharedInterface = string.Join(", ", remainingSelf)
                };
            }
        }

        for (var i = 0; i < sharedIfs.Count; i++)
        {
            var si = sharedIfs[i];
            var isPlaceholder = string.IsNullOrWhiteSpace(si.ContractOperations)
                || si.ContractOperations.Contains("定義共用呼叫契約與統一回傳結構", StringComparison.Ordinal);
            if (!isPlaceholder) continue;
            var implOps = new List<string>();
            foreach (var ad in si.ConcreteAdapters)
            {
                var adOps = ops.Where(o => o.OwnerModule.Equals(ad.Trim(), StringComparison.OrdinalIgnoreCase))
                    .Select(o => $"{o.Name}({string.Join(", ", o.Parameters.Select(p => $"{p.Name}: {p.Type}"))}) -> {o.ReturnType}")
                    .ToArray();
                if (adOps.Length > 0)
                    implOps.AddRange(adOps);
                else
                {
                    var adMod = mods.FirstOrDefault(x => x.Name.Equals(ad.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (adMod is not null && !string.IsNullOrWhiteSpace(adMod.InterfaceContract))
                        implOps.Add(adMod.InterfaceContract.Trim());
                }
            }
            if (implOps.Count > 0)
                sharedIfs[i] = si with { ContractOperations = string.Join("；", implOps.Distinct(StringComparer.OrdinalIgnoreCase).Take(6)) };
        }

        // 2b. Synthesize missing SharedInterfaces when an active module declares SharedInterface or another module depends on an I*Port implemented by an active module (e.g. IRecorderPort)
        var declaredOrDepIfs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods)
        {
            foreach (var tok in ParseDependencyTokens(m.SharedInterface))
                if (tok.StartsWith("I", StringComparison.Ordinal) && tok.Length >= 3 && char.IsUpper(tok[1]) && !InfraDependencies.Contains(tok))
                    declaredOrDepIfs.Add(tok);
            foreach (var tok in ParseDependencyTokens(m.Dependencies))
                if (tok.StartsWith("I", StringComparison.Ordinal) && tok.Length >= 3 && char.IsUpper(tok[1]) && !InfraDependencies.Contains(tok))
                    declaredOrDepIfs.Add(tok);
        }
        foreach (var ifName in declaredOrDepIfs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var coreStem = ifName.StartsWith("I", StringComparison.Ordinal) && ifName.Length > 1 ? ifName[1..] : ifName;
            coreStem = Regex.Replace(coreStem, @"(?:Port|Adapter|Service|Client|Repository|Manager|Handler|Provider|Gateway|Interface)$", "", RegexOptions.IgnoreCase);
            var implementers = mods.Where(m =>
                !m.ModuleRole.Equals("Orchestrator", StringComparison.OrdinalIgnoreCase) &&
                (ParseDependencyTokens(m.SharedInterface).Contains(ifName, StringComparer.OrdinalIgnoreCase)
                 || Regex.IsMatch(m.InterfaceContract ?? "", $@"\b{Regex.Escape(ifName)}\b", RegexOptions.IgnoreCase)
                 || (coreStem.Length >= 3 && m.Name.Contains(coreStem, StringComparison.OrdinalIgnoreCase))))
                .ToArray();

            var existingIdx = sharedIfs.FindIndex(s => s.InterfaceName.Equals(ifName, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
            {
                if (sharedIfs[existingIdx].ConcreteAdapters.Length == 0 && implementers.Length > 0)
                {
                    sharedIfs[existingIdx] = sharedIfs[existingIdx] with
                    {
                        ConcreteAdapters = implementers.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                    };
                }
                continue;
            }

            if (implementers.Length == 0) continue; // Do NOT fabricate interfaces with no active implementer (preserve real blocking gap!)
            var implOpSigs = new List<string>();
            foreach (var im in implementers)
            {
                var modOps = ops.Where(o => o.OwnerModule.Equals(im.Name, StringComparison.OrdinalIgnoreCase))
                    .Select(o => $"{o.Name}({string.Join(", ", o.Parameters.Select(p => $"{p.Name}: {p.Type}"))}) -> {o.ReturnType}")
                    .ToArray();
                if (modOps.Length > 0) implOpSigs.AddRange(modOps);
                else if (!string.IsNullOrWhiteSpace(im.InterfaceContract)) implOpSigs.Add(im.InterfaceContract.Trim());
            }
            var purpose = string.Join("；", implementers.Select(x => x.Responsibility.Trim()).Where(x => x.Length > 0).Distinct()).Trim();
            if (purpose.Length > 160) purpose = purpose[..160];
            sharedIfs.Add(new AiSharedInterfaceContract(
                ifName,
                string.IsNullOrWhiteSpace(purpose) ? $"由 {string.Join("、", implementers.Select(x => x.Name))} 實作之內部邊界介面" : purpose,
                implOpSigs.Count > 0 ? string.Join("；", implOpSigs.Distinct(StringComparer.OrdinalIgnoreCase).Take(6)) : "依實作模組操作契約定義方法簽章",
                implementers.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                "可依介面契約獨立替換底層實作而不影響呼叫端流程",
                []));
            sharedIfNamesSet.Add(ifName);
        }

        // -----------------------------------------------------------------
        // 3. Explicit physical control operation contract when flowchart/capability demands positioning/rotation (Defect #4)
        // -----------------------------------------------------------------
        var hasControlStepInSource = bp.RequiredCapabilities.Any(c =>
            Regex.IsMatch($"{c.Name} {c.SourceEvidence} {c.InputsAndOutputs}", @"(?:轉好角度|旋轉角度|角度控制|切換角度|定位移動|轉盤控制|rotate\s*angle|set\s*angle)", RegexOptions.IgnoreCase))
            || bp.Flowchart.Nodes.Any(n => Regex.IsMatch(n, @"(?:角度|轉盤|旋轉)", RegexOptions.IgnoreCase));
        var hasControlOp = ops.Any(o =>
            !Regex.IsMatch(o.Name, @"^(?:Connect|Reconnect|Disconnect|Open|Close|Ping|Init)", RegexOptions.IgnoreCase) &&
            Regex.IsMatch(o.Name, @"(?:Angle|Rotate|Position|MoveStage|SetDegree|Home|Actuate)", RegexOptions.IgnoreCase));
        if (hasControlStepInSource && !hasControlOp)
        {
            var targetCap = bp.RequiredCapabilities.FirstOrDefault(c =>
                Regex.IsMatch($"{c.Name} {c.SourceEvidence}", @"(?:角度|旋轉|轉檯|轉台|轉盤|RSSI|掃描)", RegexOptions.IgnoreCase));
            var hwMod = mods.FirstOrDefault(m => m.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch($"{m.Name} {m.Responsibility} {m.SharedInterface}", @"(?:Dut|Hardware|Device|Control|Turntable|Position)", RegexOptions.IgnoreCase))
                ?? mods.FirstOrDefault(m => m.ModuleRole.Equals("Orchestrator", StringComparison.OrdinalIgnoreCase));
            if (targetCap is not null && hwMod is not null)
            {
                var nextOpNum = ops.Count + 1;
                if (!errs.Any(e => e.Code.Equals("ANGLE_CONTROL_FAILED", StringComparison.OrdinalIgnoreCase)))
                {
                    errs.Add(new AiErrorCodeSpec(
                        "ANGLE_CONTROL_FAILED",
                        "測試角度／轉盤定位控制失敗或未於時限內就定位",
                        "Hardware",
                        true,
                        "依流程重試定位或中止會話並提示人工檢查設備連線（待實機補齊控制指令協定）",
                        "AI 內部技術設計補齊（依流程圖角度控制節點推導）"));
                }
                if (!dtos.Any(d => d.Name.Equals("AngleControlResult", StringComparison.OrdinalIgnoreCase)))
                {
                    dtos.Add(new AiDtoContract(
                        $"dto_{dtos.Count + 1:D2}",
                        "AngleControlResult",
                        [
                            new AiFieldSpec("TargetAngle", "Int32", true, "目標角度（度）"),
                            new AiFieldSpec("SettledWaitSeconds", "Int32", true, "就定位後穩定等待秒數"),
                            new AiFieldSpec("Success", "Boolean", true, ""),
                            new AiFieldSpec("ErrorMessage", "String", false, "")
                        ],
                        "AI 內部技術設計補齊（依流程圖角度控制步驟推導）"));
                }
                ops.Add(new AiOperationContract(
                    $"op_{nextOpNum:D2}",
                    hwMod.Name,
                    "SetTestAngle",
                    scope.RequiresAuthOrRoles ? "系統" : "操作者／系統（無帳號分級）",
                    [
                        new AiParameterSpec("sessionId", "Guid", true),
                        new AiParameterSpec("targetAngle", "Int32", true),
                        new AiParameterSpec("waitSeconds", "Int32", true)
                    ],
                    "Result<AngleControlResult>",
                    ["ANGLE_CONTROL_FAILED"],
                    "SessionId+TargetAngle",
                    true,
                    targetCap.SourceEvidence,
                    [targetCap.Id]));
                // Sync SetTestAngle into the implementing SharedInterface.ContractOperations AND record unverified live protocol honestly!
                for (var siIdx = 0; siIdx < sharedIfs.Count; siIdx++)
                {
                    if (sharedIfs[siIdx].ConcreteAdapters.Any(a => a.Equals(hwMod.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        var curOpsText = sharedIfs[siIdx].ContractOperations ?? "";
                        const string ctrlSig = "SetTestAngle(sessionId: Guid, targetAngle: Int32, waitSeconds: Int32) -> Result<AngleControlResult>";
                        if (!curOpsText.Contains("SetTestAngle", StringComparison.OrdinalIgnoreCase))
                            curOpsText = string.IsNullOrWhiteSpace(curOpsText) ? ctrlSig : $"{curOpsText.TrimEnd('；', ';')}；{ctrlSig}";
                        var unv = sharedIfs[siIdx].UnverifiedCapabilities.ToList();
                        const string protoGap = "角度／轉盤控制硬體的實際通訊協定、指令格式與歸零校準規則（待提供設備規格書）";
                        if (!unv.Any(u => u.Contains("角度") || u.Contains("轉盤") || u.Contains("轉檯")))
                            unv.Add(protoGap);
                        sharedIfs[siIdx] = sharedIfs[siIdx] with { ContractOperations = curOpsText, UnverifiedCapabilities = unv.ToArray() };
                        break;
                    }
                }
            }
        }

        // -----------------------------------------------------------------
        // 4. Canonicalize EnumContracts & StateLifecycles (CC-005, CC-009, Defect #7)
        // -----------------------------------------------------------------
        var terminalStateRx = new Regex(@"(?i)^(?:COMPLETED|DONE|FINISHED|CLOSED|CANCELLED|CANCELED|ARCHIVED|TERMINATED|FAULT_LOCKED|FAILED|FAILED_FINAL|ABORTED)$", RegexOptions.Compiled);
        var terminalSuccessRx = new Regex(@"(?i)^(?:COMPLETED|DONE|FINISHED|CLOSED|ARCHIVED)$", RegexOptions.Compiled);
        var failureStateRx = new Regex(@"(?i)^(?:FAILED|FAULT_LOCKED|FAILED_FINAL|ERROR|ABORTED)$", RegexOptions.Compiled);
        for (var i = 0; i < lifecycles.Count; i++)
        {
            var sl = lifecycles[i];
            // Derive missing States from AllowedTransitions or Transitions when AI left States empty
            var derivedStates = sl.States.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (derivedStates.Count == 0)
            {
                foreach (var tr in sl.Transitions)
                {
                    if (!string.IsNullOrWhiteSpace(tr.FromState) && !Regex.IsMatch(tr.FromState.Trim(), @"^(?:ANY|\*|ALL)$", RegexOptions.IgnoreCase) && !derivedStates.Contains(tr.FromState.Trim(), StringComparer.OrdinalIgnoreCase))
                        derivedStates.Add(tr.FromState.Trim());
                    if (!string.IsNullOrWhiteSpace(tr.ToState) && !derivedStates.Contains(tr.ToState.Trim(), StringComparer.OrdinalIgnoreCase))
                        derivedStates.Add(tr.ToState.Trim());
                }
                foreach (var tr in sl.AllowedTransitions)
                {
                    var m = Regex.Match(tr, @"^\s*([A-Za-z0-9_*]+)\s*(?:->|→)\s*([A-Za-z0-9_]+)");
                    if (!m.Success) continue;
                    var f = m.Groups[1].Value.Trim();
                    var t = m.Groups[2].Value.Trim();
                    if (!Regex.IsMatch(f, @"^(?:ANY|\*|ALL)$", RegexOptions.IgnoreCase) && !derivedStates.Contains(f, StringComparer.OrdinalIgnoreCase))
                        derivedStates.Add(f);
                    if (!derivedStates.Contains(t, StringComparer.OrdinalIgnoreCase))
                        derivedStates.Add(t);
                }
            }
            var effectiveStates = derivedStates.ToArray();

            var statusEnumName = $"{sl.EntityName.Trim()}Status";
            var existingStatusEnum = enums.FirstOrDefault(e => e.Name.Equals(statusEnumName, StringComparison.OrdinalIgnoreCase))
                ?? enums.FirstOrDefault(e => e.Name.EndsWith("Status", StringComparison.OrdinalIgnoreCase)
                    && effectiveStates.Length > 0
                    && effectiveStates.All(st => e.Values.Contains(st, StringComparer.OrdinalIgnoreCase))
                    && e.Values.Length > effectiveStates.Length);
            if (existingStatusEnum is not null && effectiveStates.Length > 0 && effectiveStates.Length < existingStatusEnum.Values.Length
                && effectiveStates.All(st => existingStatusEnum.Values.Contains(st, StringComparer.OrdinalIgnoreCase)))
            {
                // Repair delta only emitted a subset of states (e.g. [FAULT_LOCKED, IDLE]) while canonical enum holds the full lifecycle states!
                // Restore full canonical state set and synthesize missing sequential transitions cleanly without dropping the repair transition.
                effectiveStates = existingStatusEnum.Values.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            if (effectiveStates.Length > 0 && !enums.Any(e => e.Name.Equals(statusEnumName, StringComparison.OrdinalIgnoreCase)))
            {
                enums.Add(new AiEnumContract(
                    $"enum_{enums.Count + 1:D2}",
                    statusEnumName,
                    effectiveStates,
                    $"AI 內部技術設計補齊（對齊狀態機 {sl.EntityName}）"));
            }

            // Expand wildcard ANY -> Target transitions & strip any illegal terminal-success -> failure transitions (e.g. COMPLETED -> FAILED / FAULT_LOCKED)
            var expandedTrans = new List<string>();
            var hadWildcard = false;
            var strippedIllegal = false;
            var hasCompleted = effectiveStates.Any(s => terminalSuccessRx.IsMatch(s));
            var hasFailureState = effectiveStates.Any(s => failureStateRx.IsMatch(s));
            foreach (var tr in sl.AllowedTransitions)
            {
                var wm = Regex.Match(tr, @"^\s*(?:ANY|\*|ALL)\s*(?:->|→)\s*([A-Za-z0-9_]+)(.*)$", RegexOptions.IgnoreCase);
                if (wm.Success)
                {
                    hadWildcard = true;
                    var target = wm.Groups[1].Value.Trim();
                    var suffix = wm.Groups[2].Value;
                    var nonTerminalSources = effectiveStates
                        .Where(s => !s.Equals(target, StringComparison.OrdinalIgnoreCase) && !terminalStateRx.IsMatch(s.Trim()))
                        .ToArray();
                    foreach (var sTok in nonTerminalSources)
                        expandedTrans.Add($"{sTok.Trim()} -> {target}{suffix}");
                    continue;
                }
                var tm = Regex.Match(tr, @"^\s*([A-Za-z0-9_]+)\s*(?:->|→)\s*([A-Za-z0-9_]+)");
                if (tm.Success && terminalSuccessRx.IsMatch(tm.Groups[1].Value.Trim()) && failureStateRx.IsMatch(tm.Groups[2].Value.Trim()))
                {
                    strippedIllegal = true;
                    continue;
                }
                expandedTrans.Add(tr);
            }

            // If canonical states were restored from enum after a partial repair patch wiped main progression transitions, rebuild main non-failure progression edges!
            if (effectiveStates.Length >= 3 && expandedTrans.Count < effectiveStates.Length - 1)
            {
                var normalChain = effectiveStates.Where(s => !failureStateRx.IsMatch(s)).ToArray();
                for (var k = 0; k + 1 < normalChain.Length; k++)
                {
                    var edgePrefix = $"{normalChain[k]} -> {normalChain[k + 1]}";
                    if (!expandedTrans.Any(t => t.StartsWith(edgePrefix, StringComparison.OrdinalIgnoreCase)))
                        expandedTrans.Insert(k, $"{edgePrefix} (AdvanceTo{normalChain[k + 1]})");
                }
                var firstFail = effectiveStates.FirstOrDefault(s => failureStateRx.IsMatch(s));
                if (!string.IsNullOrWhiteSpace(firstFail))
                {
                    foreach (var sTok in normalChain.Where(s => !terminalSuccessRx.IsMatch(s) && !s.Equals(normalChain[0], StringComparison.OrdinalIgnoreCase)))
                    {
                        var failEdge = $"{sTok} -> {firstFail}";
                        if (!expandedTrans.Any(t => t.StartsWith(failEdge, StringComparison.OrdinalIgnoreCase)))
                            expandedTrans.Add($"{failEdge} (Error)");
                    }
                }
            }
            var finalAllowed = expandedTrans.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var structTransitions = sl.Transitions
                .Where(t => !(terminalSuccessRx.IsMatch(t.FromState.Trim()) && failureStateRx.IsMatch(t.ToState.Trim())))
                .ToList();
            if (finalAllowed.Length > 0)
            {
                foreach (var tr in finalAllowed)
                {
                    var pm = Regex.Match(tr, @"^\s*([A-Za-z0-9_]+)\s*(?:->|→)\s*([A-Za-z0-9_]+)\s*(?:[（(]([^）)]+)[）)]|[:：]\s*(.+))?$");
                    if (!pm.Success) continue;
                    var fromS = pm.Groups[1].Value.Trim();
                    var toS = pm.Groups[2].Value.Trim();
                    if (structTransitions.Any(st => st.FromState.Equals(fromS, StringComparison.OrdinalIgnoreCase) && st.ToState.Equals(toS, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    var trig = !string.IsNullOrWhiteSpace(pm.Groups[3].Value) ? pm.Groups[3].Value.Trim()
                        : (!string.IsNullOrWhiteSpace(pm.Groups[4].Value) ? pm.Groups[4].Value.Trim() : (failureStateRx.IsMatch(toS) ? "執行失敗或不可恢復異常" : "完成前置步驟"));
                    structTransitions.Add(new AiStateTransition(fromS, toS, trig, "", failureStateRx.IsMatch(toS)));
                }
            }

            var fallback = sl.ErrorOrFallbackStates ?? "";
            if (hasCompleted && hasFailureState && !fallback.Contains("不可逆終態", StringComparison.Ordinal))
            {
                var failNames = string.Join("／", effectiveStates.Where(s => failureStateRx.IsMatch(s)).Distinct(StringComparer.OrdinalIgnoreCase));
                fallback = (string.IsNullOrWhiteSpace(fallback) ? "" : fallback.TrimEnd('。') + "；")
                    + $"COMPLETED 為不可逆終態，絕不轉移至 {failNames}；僅進行中（非終態）狀態失敗時方可轉移至 {failNames}，進入異常終態後須排除問題並啟動新會話。";
            }
            if (effectiveStates.Length != sl.States.Length || hadWildcard || strippedIllegal || structTransitions.Count != sl.Transitions.Length || fallback != sl.ErrorOrFallbackStates)
            {
                lifecycles[i] = sl with
                {
                    States = effectiveStates,
                    AllowedTransitions = finalAllowed,
                    Transitions = structTransitions.ToArray(),
                    ErrorOrFallbackStates = fallback
                };
            }
        }

        // Fix DataModel inline alias Enum(SessionStatus) -> Enum(TestSessionStatus) when EntityName+Status exists
        var canonicalEnumNames = enums.Select(e => e.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < models.Count; i++)
        {
            var dm = models[i];
            var expectedStatusEnum = $"{dm.EntityName.Trim()}Status";
            if (canonicalEnumNames.Contains(expectedStatusEnum) && !string.IsNullOrWhiteSpace(dm.KeyFields))
            {
                var fixedFields = Regex.Replace(
                    dm.KeyFields,
                    @"(Status\s*[:：]\s*Enum\s*\()\s*([A-Za-z][A-Za-z0-9_]*)\s*(\))",
                    m =>
                    {
                        var cur = m.Groups[2].Value.Trim();
                        if (canonicalEnumNames.Contains(cur)) return m.Value;
                        return $"{m.Groups[1].Value}{expectedStatusEnum}{m.Groups[3].Value}";
                    },
                    RegexOptions.IgnoreCase);
                if (fixedFields != dm.KeyFields)
                    models[i] = dm with { KeyFields = fixedFields };
            }
        }

        // -----------------------------------------------------------------
        // 5. Align Entity Dimension Fields & Composite Unique Constraints with BusinessInvariants (Defects #5, #6)
        // -----------------------------------------------------------------
        var dtoFieldTypeMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dtos)
            foreach (var f in d.Fields)
                if (!string.IsNullOrWhiteSpace(f.Name) && !string.IsNullOrWhiteSpace(f.Type) && !dtoFieldTypeMap.ContainsKey(f.Name.Trim()))
                    dtoFieldTypeMap[f.Name.Trim()] = f.Type.Trim();

        var uniqKeyRx = new Regex(@"(?:唯一約束|unique(?:\s+constraint|\s+key)?)\s*[（(]?\s*([A-Za-z][A-Za-z0-9_]*(?:\s*\+\s*[A-Za-z][A-Za-z0-9_]*)+)\s*[）)]?|([A-Za-z][A-Za-z0-9_]*(?:\s*\+\s*[A-Za-z][A-Za-z0-9_]*)+)\s*唯一", RegexOptions.IgnoreCase);
        foreach (var inv in invariants)
        {
            var km = uniqKeyRx.Match($"{inv.ConcurrencyProtection} {inv.RuleStatement}");
            if (!km.Success) continue;
            var rawKey = !string.IsNullOrWhiteSpace(km.Groups[1].Value) ? km.Groups[1].Value : km.Groups[2].Value;
            var keyFields = rawKey.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (keyFields.Length < 2) continue;

            var dmIdx = models.FindIndex(dm => dm.EntityName.Equals(inv.Scope.Trim(), StringComparison.OrdinalIgnoreCase));
            if (dmIdx < 0) continue;
            var dm = models[dmIdx];
            var curFields = dm.KeyFields ?? "";
            var addedFields = new List<string>();
            foreach (var kf in keyFields)
            {
                if (!Regex.IsMatch(curFields, $@"\b{Regex.Escape(kf)}\b", RegexOptions.IgnoreCase) &&
                    dtoFieldTypeMap.TryGetValue(kf, out var inferredType))
                {
                    addedFields.Add($"{kf}: {inferredType}");
                }
            }
            var nextKeyFields = addedFields.Count > 0
                ? (string.IsNullOrWhiteSpace(curFields) ? string.Join(", ", addedFields) : $"{curFields}, {string.Join(", ", addedFields)}")
                : curFields;
            var canonicalUniq = $"{string.Join("+", keyFields)} 唯一";
            var nextConstraints = uniqKeyRx.IsMatch(dm.ValidationAndConstraints ?? "")
                ? uniqKeyRx.Replace(dm.ValidationAndConstraints ?? "", canonicalUniq, 1)
                : (string.IsNullOrWhiteSpace(dm.ValidationAndConstraints) ? canonicalUniq : $"{dm.ValidationAndConstraints}；{canonicalUniq}");
            if (nextKeyFields != dm.KeyFields || nextConstraints != dm.ValidationAndConstraints)
                models[dmIdx] = dm with { KeyFields = nextKeyFields, ValidationAndConstraints = nextConstraints };
        }

        // 5b. Generic multi-angle dimension alignment: when flowchart/ops/DTOs/confirmed decisions require multi-angle measurement,
        // ensure measurement result models (e.g. PointResult / MeasurementResult) include Angle: Int32 and align composite key.
        var hasAngleRequirement = hasControlStepInSource
            || ops.Any(o => o.Parameters.Any(p => Regex.IsMatch(p.Name, @"(?i)(?:^angle$|targetAngle|degree)")))
            || dtos.Any(d => d.Fields.Any(f => Regex.IsMatch(f.Name, @"(?i)(?:^angle$|targetAngle)")))
            || (confirmedDecisions is not null && confirmedDecisions.Any(d => Regex.IsMatch($"{d.QuestionText} {d.Answer}", @"(?:角度|間隔\s*\d+\s*度|多角度|旋轉)")));
        if (hasAngleRequirement)
        {
            for (var i = 0; i < models.Count; i++)
            {
                var dm = models[i];
                var isMeasurementResult = Regex.IsMatch(dm.EntityName ?? "", @"(?i)(?:Point|Measurement|Scan|Sample|TestPoint|Coverage).*?(?:Result|Record|Data|Entry)$|^PointResult$");
                var hasPointOrMetricFields = Regex.IsMatch(dm.KeyFields ?? "", @"(?i)\b(?:PointId|Rssi|Throughput|ThroughputUp|ThroughputDown|Metric|MeasuredValue)\b");
                if (!isMeasurementResult && !hasPointOrMetricFields) continue;
                if (Regex.IsMatch(dm.KeyFields ?? "", @"\bAngle\b", RegexOptions.IgnoreCase)) continue;
                var nextFields = string.IsNullOrWhiteSpace(dm.KeyFields)
                    ? "Angle: Int32"
                    : $"{dm.KeyFields.TrimEnd(',', ' ')}, Angle: Int32";
                var nextConstr = dm.ValidationAndConstraints ?? "";
                if (Regex.IsMatch(nextConstr, @"(?i)PointId") && !Regex.IsMatch(nextConstr, @"(?i)\bAngle\b"))
                    nextConstr = new Regex(@"(?i)(PointId)").Replace(nextConstr, "$1+Angle", 1);
                else if (string.IsNullOrWhiteSpace(nextConstr))
                    nextConstr = "量測點與角度（PointId+Angle）須明確記錄以區分多角度測試結果";
                models[i] = dm with { KeyFields = nextFields, ValidationAndConstraints = nextConstr };
            }
            for (var i = 0; i < dtos.Count; i++)
            {
                var d = dtos[i];
                var isResultDto = Regex.IsMatch(d.Name ?? "", @"(?i)(?:Point|Measurement|Scan|TestPoint).*?(?:Result|Record|Dto)$|^PointResult$");
                if (!isResultDto) continue;
                if (d.Fields.Any(f => Regex.IsMatch(f.Name, @"(?i)^(?:Angle|TargetAngle)$"))) continue;
                var updatedFields = d.Fields.Append(new AiFieldSpec("Angle", "Int32", true, "量測角度（度，依多角度掃描規格補齊）")).ToArray();
                dtos[i] = d with { Fields = updatedFields };
            }
        }

        // -----------------------------------------------------------------
        // 5c (Task 2B): Add Missing Abstract Core Execution Operation for Setup-Only Port/Adapter Modules
        // (Preserves existing modules, interfaces, and setup ops; ZERO fabricated live API/CLI flags!)
        // -----------------------------------------------------------------
        {
            var preStep5cBp = bp with
            {
                SuggestedModules = mods.ToArray(),
                SharedInterfaces = sharedIfs.ToArray(),
                CoreDataModels = models.ToArray(),
                EnumContracts = enums.ToArray(),
                DtoContracts = dtos.ToArray(),
                OperationContracts = ops.ToArray(),
                ErrorCodeCatalog = errs.ToArray(),
                AcceptanceAssertions = assertions.ToArray()
            };
            foreach (var mod in mods)
            {
                var siIdx = sharedIfs.FindIndex(si =>
                    si.ConcreteAdapters.Any(a => a.Equals(mod.Name, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(mod.SharedInterface) && mod.SharedInterface.Contains(si.InterfaceName, StringComparison.OrdinalIgnoreCase)));
                var isPortBacked = mod.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) || siIdx >= 0;
                if (!isPortBacked) continue;

                var modOps = ops.Where(o => o.OwnerModule.Equals(mod.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (modOps.Length == 0 || !modOps.All(o => IsSetupOrConfigOnlyOpName(o.Name))) continue;

                var linkedCaps = FindMappedCoreCapabilitiesForModule(mod, modOps, preStep5cBp);
                var execCap = linkedCaps.FirstOrDefault(CapabilityRequiresCoreExecution);
                if (execCap is null) continue;

                var capHay = $"{execCap.Name} {execCap.InputsAndOutputs} {execCap.AcceptanceCriteria}";
                var execOpName = Regex.IsMatch(capHay, @"(?:測試|吞吐|頻寬|test|throughput|bandwidth)", RegexOptions.IgnoreCase)
                    ? "ExecuteTest"
                    : (Regex.IsMatch(capHay, @"(?:量測|採集|讀取|measure|collect|read)", RegexOptions.IgnoreCase) ? "RunMeasurement" : "ExecuteOperation");
                if (ops.Any(o => o.OwnerModule.Equals(mod.Name, StringComparison.OrdinalIgnoreCase) && o.Name.Equals(execOpName, StringComparison.OrdinalIgnoreCase)))
                    continue;

                // Derive abstract parameters strictly from existing blueprint DTOs/Enums (never fabricate vendor CLI/API params)
                var opParams = new List<AiParameterSpec> { new("sessionId", "Guid", true) };
                var modStem = Regex.Replace(mod.Name, @"(?:Adapter|Service|Client|Handler|Manager)$", "", RegexOptions.IgnoreCase);
                var configDto = dtos.FirstOrDefault(d => Regex.IsMatch(d.Name, @"(?:Config|Request)Dto$", RegexOptions.IgnoreCase))
                    ?? dtos.FirstOrDefault(d => Regex.IsMatch(d.Name, @"(?:Config|Request)$", RegexOptions.IgnoreCase));
                if (configDto is not null)
                {
                    opParams.Add(new AiParameterSpec("config", configDto.Name, true));
                }
                else
                {
                    var dirEnum = enums.FirstOrDefault(e => Regex.IsMatch(e.Name, @"(?:Direction|Mode|Action|Type)", RegexOptions.IgnoreCase));
                    if (dirEnum is not null)
                        opParams.Add(new AiParameterSpec("mode", dirEnum.Name, true));
                }

                // Reuse existing structured result DTO if present, otherwise synthesize a structured abstract result DTO
                var existingResDto = dtos.FirstOrDefault(d => Regex.IsMatch(d.Name, @"^(?:Test|Measurement|Execution|Operation)ResultDto$", RegexOptions.IgnoreCase) && !IsBoilerplateOnlyResultDto(d));
                string resultInnerType;
                if (existingResDto is not null)
                {
                    resultInnerType = existingResDto.Name;
                }
                else
                {
                    var shortPrefix = string.IsNullOrWhiteSpace(modStem) ? mod.Name : modStem;
                    resultInnerType = $"{shortPrefix}ExecutionResult";
                }

                var errPrefix = Regex.Replace(mod.Name, @"[^A-Za-z0-9]+", "_").Trim('_').ToUpperInvariant();
                if (errPrefix.Length > 20) errPrefix = errPrefix[..20];
                var execErrCode = $"{errPrefix}_EXECUTION_FAILED";
                if (!errs.Any(e => e.Code.Equals(execErrCode, StringComparison.OrdinalIgnoreCase)))
                {
                    errs.Add(new AiErrorCodeSpec(
                        execErrCode,
                        $"{mod.Name} 核心執行操作失敗（核心抽象契約以 Mock 驗證，實機 API／協定細節待補）",
                        mod.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) ? "ExternalTool" : "System",
                        true,
                        $"記錄結構化錯誤 `{execErrCode}` 並安全收尾；核心流程透過抽象介面與 Mock 驗證，實機 API／指令細節留待實機整合補齊",
                        $"AI 內部技術設計補齊（依必要功能 {execCap.Id} {execCap.Name} 核心執行契約推導）"));
                }

                var newOpId = $"op_{ops.Count + 1:D2}";
                var newOp = new AiOperationContract(
                    newOpId,
                    mod.Name,
                    execOpName,
                    "操作者／系統",
                    opParams.ToArray(),
                    $"Result<{resultInnerType}>",
                    [execErrCode],
                    $"{{sessionId}}:{execOpName}",
                    true,
                    $"AI 內部技術設計補齊（必要功能 {execCap.Id} 僅有初始化操作，補齊核心抽象執行契約；實機 API／指令不捏造）",
                    [execCap.Id]);
                ops.Add(newOp);

                // Sync SharedInterface.ContractOperations cleanly
                if (siIdx >= 0)
                {
                    var sigParams = string.Join(", ", opParams.Select(p => $"{p.Name}: {p.Type}"));
                    var sig = $"{execOpName}({sigParams}) -> Result<{resultInnerType}>";
                    var curOpsText = sharedIfs[siIdx].ContractOperations ?? "";
                    if (!curOpsText.Contains(execOpName, StringComparison.OrdinalIgnoreCase))
                    {
                        curOpsText = string.IsNullOrWhiteSpace(curOpsText) ? sig : $"{curOpsText.TrimEnd('；', ';', ' ')}；{sig}";
                        sharedIfs[siIdx] = sharedIfs[siIdx] with { ContractOperations = curOpsText };
                    }
                }

                // Add executable Mock-compatible AcceptanceAssertion for this core execution operation
                if (!assertions.Any(a => a.When.Contains($"{mod.Name}.{execOpName}", StringComparison.OrdinalIgnoreCase)))
                {
                    assertions.Add(new AiAcceptanceAssertionSpec(
                        $"ac_{assertions.Count + 1:D2}",
                        execCap.Id,
                        $"透過抽象介面注入可測試模擬實作且 {mod.Name} 已完成初始化設定",
                        $"呼叫 {mod.Name}.{execOpName} 執行核心操作",
                        $"回傳 Result<{resultInnerType}> 且包含有效之結構化結果數據與單位欄位；若模擬失敗則回傳結構化錯誤 `{execErrCode}`（實機 API 細節依開發範圍由 Port 隔離）",
                        "",
                        $"AI 內部技術設計補齊（必要功能 {execCap.Id} 核心執行契約驗收）"));
                }
            }
        }

        // -----------------------------------------------------------------
        // 6. Synthesize Missing Internal DTO Skeletons referenced by OperationContracts (CC-006, CC-007)
        //    AND enrich boilerplate-only *Result DTOs from verified CoreDataModels / DtoContracts / Enums (Task 2A)
        // -----------------------------------------------------------------
        var definedTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dtos) if (!string.IsNullOrWhiteSpace(d.Name)) definedTypes.Add(d.Name.Trim());
        foreach (var dm in models) if (!string.IsNullOrWhiteSpace(dm.EntityName)) definedTypes.Add(dm.EntityName.Trim());
        foreach (var e in enums) if (!string.IsNullOrWhiteSpace(e.Name)) definedTypes.Add(e.Name.Trim());
        var modNameSet = mods.Select(m => m.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var op in ops)
        {
            var referenced = ExtractCustomTypeNames(op.ReturnType)
                .Concat(op.Parameters.SelectMany(p => ExtractCustomTypeNames(p.Type)))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var t in referenced)
            {
                if (definedTypes.Contains(t) || modNameSet.Contains(t) || sharedIfNamesSet.Contains(t)) continue;
                if (t.StartsWith("I", StringComparison.Ordinal) && t.Length > 2 && char.IsUpper(t[1])) continue;
                AiFieldSpec[] fields;
                if (t.EndsWith("Status", StringComparison.OrdinalIgnoreCase))
                {
                    fields =
                    [
                        new AiFieldSpec("IsReady", "Boolean", true, "是否就緒"),
                        new AiFieldSpec("StateCode", "String", true, "目前狀態碼"),
                        new AiFieldSpec("Message", "String", false, "狀態說明或錯誤訊息")
                    ];
                }
                else if (t.Contains("Report", StringComparison.OrdinalIgnoreCase))
                {
                    fields =
                    [
                        new AiFieldSpec("SessionId", "Guid", true, "對應測試會話識別碼"),
                        new AiFieldSpec("Format", "String", true, "匯出格式（實際格式待業務確認）"),
                        new AiFieldSpec("GeneratedAtUtc", "DateTime", true, "產出時間"),
                        new AiFieldSpec("FilePath", "String", false, "產出檔案路徑"),
                        new AiFieldSpec("Summary", "String", true, "彙整摘要")
                    ];
                }
                else if (Regex.IsMatch(t, @"(?:Result|Output|Response|Measurement|Reading|Data|Summary)$", RegexOptions.IgnoreCase)
                         && !Regex.IsMatch(t, @"(?:Status|Ack|Health|Ping|Unlock|Reset|ControlResult)$", RegexOptions.IgnoreCase))
                {
                    var tmpBp = bp with { CoreDataModels = models.ToArray(), DtoContracts = dtos.ToArray(), EnumContracts = enums.ToArray(), OperationContracts = ops.ToArray(), AcceptanceAssertions = assertions.ToArray() };
                    fields = OperationRequiresSubstantiveOutput(op, tmpBp)
                        ? BuildSubstantiveResultDtoFields(op, t, models, dtos, enums, bp.RequiredCapabilities, assertions)
                        : [
                            new AiFieldSpec("Success", "Boolean", true, "執行是否成功"),
                            new AiFieldSpec("Message", "String", false, "回傳說明或錯誤訊息")
                          ];
                }
                else
                {
                    fields =
                    [
                        new AiFieldSpec("Success", "Boolean", true, "執行是否成功"),
                        new AiFieldSpec("Message", "String", false, "回傳說明或錯誤訊息")
                    ];
                }
                dtos.Add(new AiDtoContract(
                    $"dto_{dtos.Count + 1:D2}",
                    t,
                    fields,
                    $"AI 內部技術設計補齊（依操作 {op.OwnerModule}.{op.Name} 契約推導）"));
                definedTypes.Add(t);
            }
        }

        // 6a-2 (Task 2A): Upgrade any existing boilerplate-only *Result DTO returned by a substantive measurement/execution op
        {
            var dtoCheckBp = bp with
            {
                CoreDataModels = models.ToArray(),
                DtoContracts = dtos.ToArray(),
                EnumContracts = enums.ToArray(),
                OperationContracts = ops.ToArray(),
                AcceptanceAssertions = assertions.ToArray()
            };
            for (var di = 0; di < dtos.Count; di++)
            {
                var dto = dtos[di];
                if (!IsBoilerplateOnlyResultDto(dto)) continue;
                var ownerOp = ops.FirstOrDefault(o => ExtractCustomTypeNames(o.ReturnType).Contains(dto.Name, StringComparer.OrdinalIgnoreCase));
                if (ownerOp is null || !OperationRequiresSubstantiveOutput(ownerOp, dtoCheckBp)) continue;
                var enrichedFields = BuildSubstantiveResultDtoFields(ownerOp, dto.Name, models, dtos, enums, bp.RequiredCapabilities, assertions);
                if (enrichedFields.Length > dto.Fields.Length)
                {
                    var ev = string.IsNullOrWhiteSpace(dto.SourceEvidence)
                        ? $"AI 內部技術設計補齊（依操作 {ownerOp.OwnerModule}.{ownerOp.Name} 與既有核心資料模型補齊輸出欄位）"
                        : (dto.SourceEvidence.Contains("核心資料模型補齊", StringComparison.Ordinal) ? dto.SourceEvidence : $"{dto.SourceEvidence}｜已依既有核心資料模型補齊結構化輸出欄位（未捏造實機協定）");
                    dtos[di] = dto with { Fields = enrichedFields, SourceEvidence = ev };
                }
            }
        }

        // -----------------------------------------------------------------
        // 7. Sanitize Unauthorized Tool Auto-Switch Recovery Actions (Defect #8)
        // -----------------------------------------------------------------
        var switchRx = new Regex(@"(?<!禁止|不得|不可|嚴禁|不允許)(?:切換工具|改用其他工具|自動切換至?其他工具|switch\s+(?:to\s+another\s+)?tool|fallback\s+to\s+another\s+tool)", RegexOptions.IgnoreCase);
        var allowSwitch = switchRx.IsMatch(requirementText ?? "")
            || (confirmedDecisions is not null && confirmedDecisions.Any(d => switchRx.IsMatch(d.Answer)))
            || bp.Flowchart.RecoveryAndLoopPaths.Any(r => switchRx.IsMatch(r));
        if (!allowSwitch)
        {
            for (var i = 0; i < errs.Count; i++)
            {
                if (switchRx.IsMatch(errs[i].RecoveryAction ?? ""))
                {
                    errs[i] = errs[i] with { RecoveryAction = "依流程重試或中止並回報錯誤（維持原選定方式，禁止未經確認自動變更工具）" };
                }
            }
        }

        // 7b. Normalize numeric HTTP status codes in ErrorCodeCatalog categories so valid catalogs don't fail schema checks
        for (var i = 0; i < errs.Count; i++)
        {
            var ec = errs[i];
            var cat = (ec.Category ?? "").Trim();
            var mappedCat = cat switch
            {
                "400" or "422" => "Validation",
                "401" or "403" => "Authorization",
                "404" => "NotFound",
                "408" or "504" => "Timeout",
                "409" => "Conflict",
                "500" => "InternalError",
                "502" or "503" => "ExternalService",
                "" => "InternalError",
                _ => cat
            };
            if (mappedCat != ec.Category)
                errs[i] = ec with { Category = mappedCat };
        }

        // -----------------------------------------------------------------
        // 8. Converge Business Questions Semantically, Respect Confirmed Answers,
        //    and Separate Business Decisions from Live External Hardware Spec Gaps
        // -----------------------------------------------------------------
        var concreteDecisions = (confirmedDecisions ?? [])
            .Where(d => !string.IsNullOrWhiteSpace(d.Answer) && !AiReadySpecBuilder.IsUncertainText(d.Answer))
            .ToArray();
        var answeredKeysSet = concreteDecisions.Select(d => d.Key.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 8a. Filter pure technical architecture questions & semantically deduplicate existing ClarifyingQuestions
        var convergedQs = new List<AiClarifyingQuestion>();
        foreach (var q in clarQs)
        {
            var qKey = "ai:" + q.Id;
            var isDirectlyAnswered = answeredKeysSet.Contains(qKey) || answeredKeysSet.Contains(q.Id);

            // Never ask non-coders pure technical architecture questions (unless already answered for audit)
            if (!isDirectlyAnswered && IsPureTechnicalQuestionForNonCoder(q.Question, q.WhyNeeded))
                continue;

            // If this question was NOT directly answered by ID, check whether an ALREADY-CONFIRMED decision semantically answered it!
            if (!isDirectlyAnswered && concreteDecisions.Any(d =>
                IsSemanticallyOverlapping(q.Question, q.SourceReference, $"{d.QuestionText} {d.Answer}", d.Key)))
            {
                continue;
            }

            // Merge semantically overlapping questions inside clarQs (keep clearest/first, merge sources & distinct options)
            var overlapIdx = convergedQs.FindIndex(existing =>
                !existing.Id.Equals(q.Id, StringComparison.OrdinalIgnoreCase) &&
                IsSemanticallyOverlapping(q.Question, q.SourceReference, existing.Question, existing.SourceReference));
            if (overlapIdx >= 0)
            {
                var existing = convergedQs[overlapIdx];
                var existingAnswered = answeredKeysSet.Contains("ai:" + existing.Id) || answeredKeysSet.Contains(existing.Id);
                if (isDirectlyAnswered && !existingAnswered)
                {
                    convergedQs[overlapIdx] = q with
                    {
                        BlocksConfirmation = q.BlocksConfirmation || existing.BlocksConfirmation,
                        Options = q.Options.Concat(existing.Options).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToArray()
                    };
                }
                else
                {
                    var mergedSrc = string.IsNullOrWhiteSpace(q.SourceReference) || existing.SourceReference.Contains(q.SourceReference, StringComparison.OrdinalIgnoreCase)
                        ? existing.SourceReference
                        : $"{existing.SourceReference}、{q.SourceReference}";
                    convergedQs[overlapIdx] = existing with
                    {
                        SourceReference = mergedSrc,
                        BlocksConfirmation = existing.BlocksConfirmation || q.BlocksConfirmation,
                        Options = existing.Options.Concat(q.Options).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToArray()
                    };
                }
                continue;
            }

            convergedQs.Add(q);
        }
        clarQs = convergedQs;

        // 8b. Guard unconfirmed external specs from silently becoming hard-coded formal assertions
        var unverifiedEntries = new List<(string Context, string Detail)>();
        foreach (var si in sharedIfs)
        {
            foreach (var u in si.UnverifiedCapabilities.Where(x => !string.IsNullOrWhiteSpace(x)))
                unverifiedEntries.Add((si.InterfaceName, u.Trim()));
        }
        var unresolvedCapKeywords = new List<string>();
        foreach (var (ctx, det) in unverifiedEntries)
        {
            if (Regex.IsMatch(det, @"(?i)TRX")) unresolvedCapKeywords.Add("TRX");
        }
        var trxBusinessConfirmed = concreteDecisions.Any(d =>
            Regex.IsMatch($"{d.QuestionText} {d.Answer}", @"(?i)TRX") ||
            Regex.IsMatch(d.Answer, @"雙向參數|上行與下行|僅保留.*TX"));
        if (unresolvedCapKeywords.Count > 0 && !trxBusinessConfirmed)
        {
            for (var i = 0; i < assertions.Count; i++)
            {
                var a = assertions[i];
                if (unresolvedCapKeywords.Any(kw => a.Then.Contains(kw, StringComparison.OrdinalIgnoreCase)) &&
                    !a.Then.Contains("待確認", StringComparison.Ordinal) && !a.Then.Contains("受限", StringComparison.Ordinal))
                {
                    assertions[i] = a with { Then = a.Then.TrimEnd('。') + "（⚠️ 屬待確認業務／外部規格，未確認前僅作受限介面預留，禁止自行捏造參數映射）" };
                }
            }
            for (var i = 0; i < mods.Count; i++)
            {
                var m = mods[i];
                var curResp = m.Responsibility ?? "";
                if (unresolvedCapKeywords.Any(kw => curResp.Contains(kw, StringComparison.OrdinalIgnoreCase)) &&
                    !curResp.Contains("待確認", StringComparison.Ordinal))
                {
                    mods[i] = m with { Responsibility = curResp.TrimEnd('。') + "（⚠️ 其中未確認之模擬參數規格待工程師確認後補齊，禁止自行捏造）" };
                }
            }
        }

        // 8c. Promote ONLY genuine unresolved business decisions from UnverifiedCapabilities — NEVER stamp boilerplate on pure external hardware/protocol gaps
        //     and ALWAYS cluster semantically overlapping entries into ONE converged business question!
        var businessUnverifiedClusters = new List<(string CanonicalTopic, List<string> Contexts, List<string> Details)>();
        foreach (var (ctx, det) in unverifiedEntries)
        {
            var isBusinessRuleDecision = Regex.IsMatch(det, @"(?i)(?:報告格式|匯出格式|PDF|CSV|JSON|Excel|超時|逾時|timeout|閾值|重試|TRX|測試模式|雙向)");
            if (!isBusinessRuleDecision || (PureExternalHardwareProtocolGapRx.IsMatch(det) && !Regex.IsMatch(det, @"(?i)(?:報告格式|匯出格式|超時|逾時|重試)")))
                continue;

            if (clarQs.Any(q => IsSemanticallyOverlapping(det, ctx, q.Question, q.SourceReference)))
                continue;
            if (concreteDecisions.Any(d => IsSemanticallyOverlapping(det, ctx, $"{d.QuestionText} {d.Answer}", d.Key)))
                continue;

            var clusterIdx = businessUnverifiedClusters.FindIndex(c =>
                c.Details.Any(ed => IsSemanticallyOverlapping(det, ctx, ed, string.Join(" ", c.Contexts))));
            if (clusterIdx >= 0)
            {
                if (!businessUnverifiedClusters[clusterIdx].Contexts.Contains(ctx, StringComparer.OrdinalIgnoreCase))
                    businessUnverifiedClusters[clusterIdx].Contexts.Add(ctx);
                if (!businessUnverifiedClusters[clusterIdx].Details.Contains(det, StringComparer.OrdinalIgnoreCase))
                    businessUnverifiedClusters[clusterIdx].Details.Add(det);
            }
            else
            {
                businessUnverifiedClusters.Add((det, [ctx], [det]));
            }
        }

        foreach (var cluster in businessUnverifiedClusters)
        {
            var combinedDet = string.Join("；", cluster.Details);
            var combinedCtx = string.Join("、", cluster.Contexts);
            string plainQ;
            string[] opts;
            string aiSug;
            string topicHashSeed;

            if (Regex.IsMatch(combinedDet, @"(?i)(?:報告格式|匯出格式|PDF|CSV|JSON|Excel)"))
            {
                topicHashSeed = "EXPORT_FORMAT";
                plainQ = $"測試結果需要匯出成哪些檔案格式？（涉及：{combinedDet}）";
                opts = ["CSV（方便 Excel 分析）", "CSV + PDF 摘要報告", "JSON 結構化資料", "僅畫面顯示，不匯出檔案"];
                aiSug = "CSV（最易與現有量測報表流程整合）";
            }
            else if (Regex.IsMatch(combinedDet, @"(?i)(?:超時|逾時|timeout|閾值|重試)"))
            {
                topicHashSeed = "TIMEOUT_RETRY";
                plainQ = $"設備連線或健檢逾時與重試標準應如何設定？（涉及：{combinedDet}）";
                opts = ["單次逾時 10 秒，失敗重試最多 3 次後中止", "單次逾時 10 秒，失敗立即提示人工檢查", "由操作者在測試前於畫面自行輸入秒數與次數"];
                aiSug = "單次逾時 10 秒，失敗重試最多 3 次後鎖定並提示人工介入";
            }
            else
            {
                topicHashSeed = "BIZ_MODE_" + string.Join("_", ExtractQuestionSemanticTokens(combinedDet, combinedCtx).OrderBy(x => x, StringComparer.Ordinal).Take(4));
                plainQ = $"請確認雙向／特殊測試模式的業務行為與處理方式（涉及 {combinedCtx}：{combinedDet}）：";
                opts = ["採用標準雙向參數（例如同時啟用上行與下行指令，實機規格後補）", "此工具暫不支援該模式，僅保留既有已確認模式（例如 TX / RX）", "提供既有指令範例或 SOP 後再實作"];
                aiSug = "先確認業務行為並於開發期以模擬介面隔離驗證，實機指令規格保留於外部整合缺口待補齊（不視為實機已完成）";
            }

            var qId = "biz_" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(topicHashSeed)))[..8];
            if (clarQs.Any(q => q.Id.Equals(qId, StringComparison.OrdinalIgnoreCase))) continue;

            clarQs.Add(new AiClarifyingQuestion(
                qId,
                plainQ,
                $"涉及業務測試規則（{combinedCtx}），確認業務方向後即可推進核心開發規格；實機設備指令規格仍獨立列管於外部整合缺口。",
                combinedCtx)
            {
                Category = "UserDecisionRequired",
                Options = opts,
                AiSuggestedOption = aiSug,
                BlocksConfirmation = true
            });
        }

        // -----------------------------------------------------------------
        // 9. Complete Traceable Acceptance Assertions for ALL Core Capabilities AND Confirmed Business Decisions
        // -----------------------------------------------------------------
        foreach (var cap in bp.RequiredCapabilities.Where(c => c.IsCore))
        {
            var hasAssert = assertions.Any(a =>
                a.CapabilityOrDecisionRef.Contains(cap.Id, StringComparison.OrdinalIgnoreCase) ||
                a.CapabilityOrDecisionRef.Contains(cap.Name, StringComparison.OrdinalIgnoreCase));
            if (hasAssert) continue;
            var capOp = ops.FirstOrDefault(o => o.CapabilityIds.Any(cid => cid.Equals(cap.Id, StringComparison.OrdinalIgnoreCase)));
            var whenText = capOp is not null ? $"執行 {capOp.OwnerModule}.{capOp.Name}" : $"觸發「{cap.Name}」流程";
            var thenText = !string.IsNullOrWhiteSpace(cap.AcceptanceCriteria)
                ? cap.AcceptanceCriteria.Trim()
                : (!string.IsNullOrWhiteSpace(cap.InputsAndOutputs) ? $"依契約輸出：{cap.InputsAndOutputs.Trim()}" : $"完成「{cap.Name}」且無未處理異常");
            if (cap.HasUnresolvedBusinessRule && !thenText.Contains("待確認", StringComparison.Ordinal))
                thenText += "（⚠️ 含待確認業務規則，確認前限模擬驗證）";
            var expErr = capOp?.ErrorCodes.FirstOrDefault() ?? "";
            assertions.Add(new AiAcceptanceAssertionSpec(
                $"ac_{assertions.Count + 1:D2}",
                cap.Id,
                $"已完成前置步驟且輸入符合「{cap.Name}」規格",
                whenText,
                thenText,
                expErr,
                $"AI 內部技術設計補齊（來源：{cap.Id} {cap.SourceEvidence}）"));
        }

        // 9b. Ensure every concrete confirmed business decision has a substantive Given/When/Then acceptance assertion (fixes MissingDecisionClauseAssertion)
        foreach (var (dKey, dQuestion, dAnswer) in concreteDecisions)
        {
            var keyToken = dKey.StartsWith("ai:", StringComparison.OrdinalIgnoreCase) ? dKey[3..] : dKey;
            var clauses = ExtractSubstantiveDecisionClauses(dAnswer);
            var quantTokens = ExtractQuantitativeAndProhibitiveTokens(dAnswer);
            var allAssertNorm = string.Join("\n", assertions.Select(a => $"{a.CapabilityOrDecisionRef} {a.Given} {a.When} {a.Then} {a.ExpectedErrorCode}".Replace(" ", "")));
            var hasLinked = assertions.Any(a =>
                a.CapabilityOrDecisionRef.Contains(dKey, StringComparison.OrdinalIgnoreCase) ||
                a.CapabilityOrDecisionRef.Contains(keyToken, StringComparison.OrdinalIgnoreCase));
            var missingQuant = quantTokens.Any(qt => !allAssertNorm.Contains(qt, StringComparison.OrdinalIgnoreCase));
            var missingClause = clauses.Any(cl =>
            {
                var cToks = ExtractDecisionKeywords(cl);
                return cToks.Count > 0 && !assertions.Any(a =>
                {
                    var normA = $"{a.CapabilityOrDecisionRef} {a.Given} {a.When} {a.Then} {a.ExpectedErrorCode}".Replace(" ", "");
                    return cToks.Count(t => normA.Contains(t, StringComparison.OrdinalIgnoreCase)) >= Math.Min(2, cToks.Count);
                });
            });

            if (!hasLinked || missingQuant || missingClause)
            {
                assertions.Add(new AiAcceptanceAssertionSpec(
                    $"ac_{assertions.Count + 1:D2}",
                    dKey,
                    $"系統已載入並套用已確認之業務決策 {dKey}",
                    "執行對應之功能流程、參數驗證與輸出檢查",
                    $"系統行為與驗證結果必須嚴格符合工程師已確認決策：{dAnswer.Trim()}",
                    "",
                    $"已確認業務決策追溯補齊（來源：{dKey}，未捏造額外業務規則）"));
            }
        }

        // Also enrich CapabilityMappings collaborating modules when an orchestrator depends on tool adapters for a tool-selection capability
        for (var i = 0; i < capMaps.Count; i++)
        {
            var cm = capMaps[i];
            var cap = bp.RequiredCapabilities.FirstOrDefault(c => c.Id.Equals(cm.CapabilityId, StringComparison.OrdinalIgnoreCase));
            if (cap is null) continue;
            var toolSubs = AiReadySpecBuilder.ExtractCompositeToolSubItems(cap);
            if (toolSubs.Length >= 2)
            {
                var collabs = new HashSet<string>(cm.CollaboratingModules, StringComparer.OrdinalIgnoreCase);
                foreach (var sub in toolSubs)
                {
                    var matchingAdapter = mods.FirstOrDefault(m =>
                        !m.Name.Equals(cm.PrimaryModule, StringComparison.OrdinalIgnoreCase) &&
                        MatchesExternalToolSubItem($"{m.Name} {m.Responsibility} {m.ExternalTechnology}", sub));
                    if (matchingAdapter is not null)
                        collabs.Add(matchingAdapter.Name);
                }
                var capHasOp = ops.Any(o => o.CapabilityIds.Any(cid => cid.Equals(cap.Id, StringComparison.OrdinalIgnoreCase)));
                var allSubsCovered = toolSubs.All(sub =>
                    collabs.Append(cm.PrimaryModule).Any(mn =>
                    {
                        var mm = mods.FirstOrDefault(x => x.Name.Equals(mn, StringComparison.OrdinalIgnoreCase));
                        return mm is not null && MatchesExternalToolSubItem($"{mm.Name} {mm.Responsibility} {mm.ExternalTechnology}", sub);
                    }));
                var nextStatus = (allSubsCovered && capHasOp) ? "Covered" : cm.CoverageStatus;
                var nextRem = nextStatus == "Covered" ? "" : cm.RemediationProposal;
                if (collabs.Count != cm.CollaboratingModules.Length || nextStatus != cm.CoverageStatus)
                {
                    capMaps[i] = cm with
                    {
                        CollaboratingModules = collabs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
                        CoverageStatus = nextStatus,
                        RemediationProposal = nextRem
                    };
                }
            }
        }

        var rebuiltTests = assertions.Select(a =>
            $"{a.Id}（{a.CapabilityOrDecisionRef}）：Given {a.Given} When {a.When} Then {a.Then}" +
            (string.IsNullOrWhiteSpace(a.ExpectedErrorCode) ? "" : $"（預期錯誤碼：{a.ExpectedErrorCode}）")).ToArray();

        // -----------------------------------------------------------------
        // 6a. Generic result retrieval/export contract & result dimension completeness:
        //     (1) If a DataProcessing/Recorder module declares Export/GetResult/GenerateReport in
        //         InterfaceContract and has a Record/Save op but no Export/Get op, synthesize ExportResults
        //         and sync into its SharedInterface.
        //     (2) If EnumContracts defines Band/Mode enums, ensure primary *Result/*Record model & DTO
        //         carry those identifying fields alongside Point & Angle.
        //     (3) Ensure ErrorCodeCatalog Meaning is never a bare copy of Code.
        // -----------------------------------------------------------------
        var recorderMod = mods.FirstOrDefault(m =>
            (m.ModuleRole.Equals("DataProcessing", StringComparison.OrdinalIgnoreCase) ||
             Regex.IsMatch(m.Name, @"(?:Recorder|Reporter|Exporter)", RegexOptions.IgnoreCase)) &&
            Regex.IsMatch($"{m.InterfaceContract} {m.Responsibility}", @"(?:Export|GetResult|GenerateReport|匯出|輸出|報告|取得)", RegexOptions.IgnoreCase));
        if (recorderMod is not null)
        {
            var hasSaveOp = ops.Any(o => o.OwnerModule.Equals(recorderMod.Name, StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(o.Name, @"(?:Record|Save|Append|Write)", RegexOptions.IgnoreCase));
            var hasExportOp = ops.Any(o => o.OwnerModule.Equals(recorderMod.Name, StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(o.Name, @"(?:Export|GetResult|Query|GenerateReport|Load)", RegexOptions.IgnoreCase));
            if (hasSaveOp && !hasExportOp)
            {
                var saveOp = ops.First(o => o.OwnerModule.Equals(recorderMod.Name, StringComparison.OrdinalIgnoreCase));
                if (!errs.Any(e => e.Code.Equals("EXPORT_RESULT_FAIL", StringComparison.OrdinalIgnoreCase)))
                {
                    errs.Add(new AiErrorCodeSpec(
                        "EXPORT_RESULT_FAIL",
                        "測試結果讀取或匯出失敗（如無可匯出紀錄或輸出目標不可寫入）",
                        "System",
                        false,
                        "保留記憶體中已蒐集之紀錄並提示操作者檢查輸出設定後重試匯出",
                        "AI 內部技術設計補齊（對齊模組介面之結果取得與匯出契約）"));
                }
                var expOpId = $"op_{ops.Count + 1:D2}";
                ops.Add(new AiOperationContract(
                    expOpId,
                    recorderMod.Name,
                    "ExportResults",
                    saveOp.ActorOrRole,
                    [new AiParameterSpec("sessionId", "Guid", true)],
                    "Result<String>",
                    ["EXPORT_RESULT_FAIL"],
                    "SessionId",
                    false,
                    saveOp.SourceEvidence,
                    saveOp.CapabilityIds));
                for (var siIdx = 0; siIdx < sharedIfs.Count; siIdx++)
                {
                    if (sharedIfs[siIdx].ConcreteAdapters.Any(a => a.Equals(recorderMod.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        var curOpsText = sharedIfs[siIdx].ContractOperations ?? "";
                        const string expSig = "ExportResults(sessionId: Guid) -> Result<String>";
                        if (!curOpsText.Contains("ExportResults", StringComparison.OrdinalIgnoreCase))
                            curOpsText = string.IsNullOrWhiteSpace(curOpsText) ? expSig : $"{curOpsText.TrimEnd('；', ';')}；{expSig}";
                        sharedIfs[siIdx] = sharedIfs[siIdx] with { ContractOperations = curOpsText };
                        break;
                    }
                }
            }
        }

        // Enrich primary *Result/*Record data models & DTOs with canonical Band & Mode/Direction enum dimensions when defined in EnumContracts
        var bandEnum = enums.FirstOrDefault(e => Regex.IsMatch(e.Name, @"(?:FrequencyBand|Band)$", RegexOptions.IgnoreCase));
        var modeEnum = enums.FirstOrDefault(e => Regex.IsMatch(e.Name, @"(?:TrafficMode|TestDirection|TestMode)$", RegexOptions.IgnoreCase));
        if (bandEnum is not null || modeEnum is not null)
        {
            for (var mi = 0; mi < models.Count; mi++)
            {
                var dm = models[mi];
                if (!Regex.IsMatch(dm.EntityName, @"(?:Result|Record|Measurement|Sample)$", RegexOptions.IgnoreCase)) continue;
                var kf = dm.KeyFields ?? "";
                var changed = false;
                if (bandEnum is not null && !Regex.IsMatch(kf, @"\b(?:Band|FrequencyBand)\b", RegexOptions.IgnoreCase))
                {
                    kf = $"{kf.TrimEnd(',', '，', ' ')}, Band: Enum({bandEnum.Name})";
                    changed = true;
                }
                if (modeEnum is not null && !Regex.IsMatch(kf, @"\b(?:Mode|TrafficMode|Direction|TestDirection)\b", RegexOptions.IgnoreCase))
                {
                    kf = $"{kf.TrimEnd(',', '，', ' ')}, Mode: Enum({modeEnum.Name})";
                    changed = true;
                }
                if (changed) models[mi] = dm with { KeyFields = kf };
            }
            for (var di = 0; di < dtos.Count; di++)
            {
                var dto = dtos[di];
                if (!Regex.IsMatch(dto.Name, @"(?:Result|Record|Measurement)Dto$", RegexOptions.IgnoreCase)) continue;
                var fl = dto.Fields.ToList();
                var changed = false;
                if (bandEnum is not null && !fl.Any(f => Regex.IsMatch(f.Name, @"(?:Band|FrequencyBand)", RegexOptions.IgnoreCase)))
                {
                    fl.Add(new AiFieldSpec("Band", $"Enum({bandEnum.Name})", true, "測試頻段識別"));
                    changed = true;
                }
                if (modeEnum is not null && !fl.Any(f => Regex.IsMatch(f.Name, @"(?:Mode|TrafficMode|Direction|TestDirection)", RegexOptions.IgnoreCase)))
                {
                    fl.Add(new AiFieldSpec("Mode", $"Enum({modeEnum.Name})", true, "測試模式／流量方向識別"));
                    changed = true;
                }
                if (changed) dtos[di] = dto with { Fields = fl.ToArray() };
            }
        }

        // Normalize circular ErrorCodeCatalog entries (where Meaning merely repeats Code)
        for (var ei = 0; ei < errs.Count; ei++)
        {
            var e = errs[ei];
            if (string.IsNullOrWhiteSpace(e.Meaning) || e.Meaning.Trim().Equals(e.Code.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var cat = Regex.IsMatch(e.Category ?? "", @"^\d+$") ? "Conflict" : (string.IsNullOrWhiteSpace(e.Category) ? "System" : e.Category);
                errs[ei] = e with
                {
                    Category = cat,
                    Meaning = e.Code.Equals("IDEMPOTENCY_KEY_COLLISION", StringComparison.OrdinalIgnoreCase)
                        ? "重複提交相同冪等鍵但請求參數或狀態不一致，拒絕重複執行以防重覆觸發外部設備"
                        : $"操作執行觸發錯誤碼 {e.Code}，須中止當前步驟並回傳結構化錯誤"
                };
            }
        }

        // -----------------------------------------------------------------
        // 6b. Deterministically prune redundant duplicate OperationContracts
        //     (e.g., repair-injected per-mode clones sharing same AtomicOperationId
        //      or identical OwnerModule + ParamTypes + ReturnType signature)
        // -----------------------------------------------------------------
        if (ops.Count > 1)
        {
            static string OpParamSig(AiOperationContract o) =>
                string.Join(",", o.Parameters.Select(p => p.Type.Trim().ToLowerInvariant())) + "->" + o.ReturnType.Trim().ToLowerInvariant();
            var keepOps = new List<AiOperationContract>();
            var aliasMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var byAopOwner = new Dictionary<string, AiOperationContract>(StringComparer.OrdinalIgnoreCase);
            var byModSig = new Dictionary<string, AiOperationContract>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in ops)
            {
                AiOperationContract? canonical = null;
                var aopKey = !string.IsNullOrWhiteSpace(o.AtomicOperationId)
                    ? $"{o.OwnerModule.Trim()}::{o.AtomicOperationId.Trim()}"
                    : "";
                if (!string.IsNullOrWhiteSpace(aopKey) && byAopOwner.TryGetValue(aopKey, out var exAop))
                {
                    canonical = exAop;
                }
                else
                {
                    // Same OwnerModule + identical non-empty DTO/complex parameter signature + same ReturnType + similar verb stem (e.g. Execute*TxTest vs Execute*RxTest)
                    var sigKey = $"{o.OwnerModule.Trim()}::{OpParamSig(o)}";
                    if (o.Parameters.Length > 0 && byModSig.TryGetValue(sigKey, out var exSig) &&
                        !o.Name.Equals(exSig.Name, StringComparison.OrdinalIgnoreCase) &&
                        Regex.IsMatch(o.Name, @"(?i)(?:Tx|Rx|Trx|Mode|Variant|Alt|V2)") &&
                        Regex.IsMatch(exSig.Name, @"(?i)(?:Tx|Rx|Trx|Mode|Variant|Alt|V2)"))
                    {
                        canonical = exSig;
                    }
                }
                if (canonical is not null)
                {
                    aliasMap[o.Id] = canonical.Id;
                    continue;
                }
                keepOps.Add(o);
                if (!string.IsNullOrWhiteSpace(aopKey)) byAopOwner[aopKey] = o;
                if (o.Parameters.Length > 0) byModSig[$"{o.OwnerModule.Trim()}::{OpParamSig(o)}"] = o;
            }
            if (aliasMap.Count > 0)
            {
                ops = keepOps;
                for (var ai = 0; ai < assertions.Count; ai++)
                {
                    var a = assertions[ai];
                    if (aliasMap.TryGetValue(a.CapabilityOrDecisionRef.Trim(), out var mappedId))
                        assertions[ai] = a with { CapabilityOrDecisionRef = mappedId };
                }
            }
        }

        // -----------------------------------------------------------------
        // 6c. Reconcile CapabilityMappings ONLY when concrete OperationContracts & non-placeholder module contracts exist.
        // Preserves strict Fail-Closed ReconcileBlueprintTraceability behavior when InterfaceContract is placeholder ("待補") or no concrete OperationContracts exist.
        var reconciledMappings = capMaps.ToList();
        if (bp.RequiredCapabilities.Length > 0 && mods.Count > 0 && ops.Count > 0)
        {
            static bool HasConcreteModuleContract(AiSuggestedModule m)
            {
                var ic = (m.InterfaceContract ?? "").Trim();
                if (ic.Length < 4) return false;
                if (ic.Equals("待補", StringComparison.Ordinal) || ic.Equals("待補充", StringComparison.Ordinal) ||
                    ic.Equals("無", StringComparison.Ordinal) || ic.Equals("TBD", StringComparison.OrdinalIgnoreCase) ||
                    ic.Equals("TODO", StringComparison.OrdinalIgnoreCase) || ic.Equals("N/A", StringComparison.OrdinalIgnoreCase))
                    return false;
                return true;
            }

            var modLookup = mods.ToDictionary(m => m.Name.Trim(), StringComparer.OrdinalIgnoreCase);
            var existingByCap = capMaps
                .Where(m => !string.IsNullOrWhiteSpace(m.CapabilityId))
                .GroupBy(m => m.CapabilityId.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var rebuiltMappings = new List<AiCapabilityModuleMapping>();
            foreach (var cap in bp.RequiredCapabilities)
            {
                existingByCap.TryGetValue(cap.Id.Trim(), out var prevMap);

                // Find concrete OperationContracts explicitly backing this capability
                var explicitCapOps = ops.Where(o =>
                    o.CapabilityIds.Any(cid => cid.Equals(cap.Id, StringComparison.OrdinalIgnoreCase) || cid.Equals(cap.Name, StringComparison.OrdinalIgnoreCase)) ||
                    (o.SourceEvidence ?? "").Contains(cap.Id, StringComparison.OrdinalIgnoreCase) ||
                    (o.SourceEvidence ?? "").Contains(cap.Name, StringComparison.OrdinalIgnoreCase)).ToArray();

                // If previous mapping was strictly marked Missing/Partial by ReconcileBlueprintTraceability and there are NO explicit OperationContracts for this cap, preserve prevMap untouched!
                if (prevMap is not null && explicitCapOps.Length == 0)
                {
                    rebuiltMappings.Add(prevMap);
                    continue;
                }

                var ownerCandidates = new List<string>();
                if (prevMap is not null && !string.IsNullOrWhiteSpace(prevMap.PrimaryModule) && modLookup.ContainsKey(prevMap.PrimaryModule.Trim()))
                    ownerCandidates.Add(prevMap.PrimaryModule.Trim());
                foreach (var op in explicitCapOps)
                    if (!string.IsNullOrWhiteSpace(op.OwnerModule) && modLookup.ContainsKey(op.OwnerModule.Trim())
                        && !ownerCandidates.Contains(op.OwnerModule.Trim(), StringComparer.OrdinalIgnoreCase))
                        ownerCandidates.Add(op.OwnerModule.Trim());

                var primary = ownerCandidates.FirstOrDefault() ?? (prevMap?.PrimaryModule ?? "");
                var collabs = new List<string>();
                if (prevMap is not null)
                    foreach (var cName in prevMap.CollaboratingModules)
                        if (!string.IsNullOrWhiteSpace(cName) && modLookup.ContainsKey(cName.Trim())
                            && !cName.Trim().Equals(primary, StringComparison.OrdinalIgnoreCase)
                            && !collabs.Contains(cName.Trim(), StringComparer.OrdinalIgnoreCase))
                            collabs.Add(cName.Trim());
                foreach (var oc in ownerCandidates.Skip(1))
                    if (!oc.Equals(primary, StringComparison.OrdinalIgnoreCase) && !collabs.Contains(oc, StringComparer.OrdinalIgnoreCase))
                        collabs.Add(oc);

                // If primary is an Orchestrator whose Dependencies reference SharedInterfaces, attach collaborating concrete adapters that have concrete contracts & are relevant to this capability!
                if (!string.IsNullOrWhiteSpace(primary) && modLookup.TryGetValue(primary, out var primMod) &&
                    (primMod.ModuleRole.Equals("Orchestrator", StringComparison.OrdinalIgnoreCase) || primary.Contains("Orchestrator", StringComparison.OrdinalIgnoreCase)))
                {
                    var capText = $"{cap.Name} {cap.ExternalDependency} {cap.InputsAndOutputs} {cap.SourceEvidence}";
                    foreach (var si in sharedIfs)
                    {
                        if (string.IsNullOrWhiteSpace(si.InterfaceName) ||
                            !(primMod.Dependencies ?? "").Contains(si.InterfaceName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        foreach (var adName in si.ConcreteAdapters)
                        {
                            if (!modLookup.TryGetValue(adName.Trim(), out var adMod) || !HasConcreteModuleContract(adMod)) continue;
                            var adRelevant = adMod.CoveredCapabilities.Any(cid => cid.Equals(cap.Id, StringComparison.OrdinalIgnoreCase) || cid.Equals(cap.Name, StringComparison.OrdinalIgnoreCase))
                                || Regex.Split(cap.ExternalDependency ?? "", @"[、,，/／;；]+")
                                    .Select(x => x.Trim())
                                    .Where(x => x.Length >= 2)
                                    .Any(ext => MatchesExternalToolSubItem($"{adMod.Name} {adMod.Responsibility} {si.BusinessPurpose}", ext))
                                || Regex.IsMatch(capText, @"(?:多點位|多角度|流程|排程|編排|協作)", RegexOptions.IgnoreCase);
                            if (adRelevant && !adMod.Name.Equals(primary, StringComparison.OrdinalIgnoreCase)
                                && !collabs.Contains(adMod.Name, StringComparer.OrdinalIgnoreCase))
                                collabs.Add(adMod.Name);
                        }
                    }
                }

                var allAssigned = new List<string>();
                if (!string.IsNullOrWhiteSpace(primary) && modLookup.ContainsKey(primary)) allAssigned.Add(primary);
                allAssigned.AddRange(collabs);

                var allAssignedHaveContract = allAssigned.Count > 0 && allAssigned.All(mn => modLookup.TryGetValue(mn, out var m) && HasConcreteModuleContract(m));
                var nonHardwareExtParts = Regex.Split(cap.ExternalDependency ?? "", @"[、,，/／;；+＋&＆]+")
                    .Select(x => x.Trim())
                    .Where(x => x.Length >= 2 && !x.Equals("無", StringComparison.Ordinal) && !x.Equals("None", StringComparison.OrdinalIgnoreCase) && !IsPhysicalHardwareOrEndpoint(x))
                    .ToArray();
                var hasNonOrchAdapter = allAssigned.Any(mn => modLookup.TryGetValue(mn, out var m) && !m.ModuleRole.Equals("Orchestrator", StringComparison.OrdinalIgnoreCase) && HasConcreteModuleContract(m));
                var toolSubs = AiReadySpecBuilder.ExtractCompositeToolSubItems(cap);
                var hay = string.Join(" ", allAssigned.Select(mn => modLookup.TryGetValue(mn, out var m) ? $"{m.Name} {m.Responsibility} {m.InterfaceContract} {m.ExternalTechnology}" : mn)
                    .Concat(explicitCapOps.Select(o => $"{o.OwnerModule} {o.Name} {o.SourceEvidence}")));
                var missingSubs = toolSubs.Length >= 2
                    ? toolSubs.Where(sub => !MatchesExternalToolSubItem(hay, sub)).ToArray()
                    : Array.Empty<string>();

                var opSummary = explicitCapOps.Length > 0
                    ? string.Join("；", explicitCapOps.Select(o => $"{o.OwnerModule}.{o.Name}").Distinct(StringComparer.OrdinalIgnoreCase))
                    : (prevMap?.InterfaceContract ?? "");
                var accSummary = prevMap is not null && !string.IsNullOrWhiteSpace(prevMap.AcceptanceTest)
                    ? prevMap.AcceptanceTest
                    : cap.AcceptanceCriteria;

                string covStatus;
                string remProp;
                if (allAssigned.Count == 0)
                {
                    covStatus = "Missing";
                    remProp = "尚無採納模組承接此必要功能，請補齊負責模組與操作契約。";
                }
                else if (!allAssignedHaveContract)
                {
                    covStatus = "Partial";
                    remProp = "指派模組缺少具體介面契約（InterfaceContract 仍為待補或空白）。";
                }
                else if (missingSubs.Length > 0)
                {
                    covStatus = "Partial";
                    remProp = $"缺少複合工具子項實作：{string.Join("、", missingSubs)}。";
                }
                else if (nonHardwareExtParts.Length > 0 && !hasNonOrchAdapter)
                {
                    covStatus = "Partial";
                    remProp = $"涉及外部依賴「{string.Join("、", nonHardwareExtParts)}」，需由獨立 Adapter 模組透過抽象介面承接。";
                }
                else
                {
                    covStatus = "Covered";
                    remProp = "";
                }

                rebuiltMappings.Add(new AiCapabilityModuleMapping(
                    cap.Id,
                    cap.Name,
                    primary,
                    collabs.ToArray(),
                    opSummary,
                    accSummary,
                    covStatus,
                    remProp));
            }
            reconciledMappings = rebuiltMappings;
        }

        // 6c-2: Sanitize any swapped ErrorCodeSpec (Category vs Meaning) from earlier snapshots
        var knownErrCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ExternalTool", "System", "Hardware", "Network", "Domain", "Validation", "Security", "External" };
        for (var ei = 0; ei < errs.Count; ei++)
        {
            var ec = errs[ei];
            if (knownErrCategories.Contains(ec.Meaning.Trim()) && !knownErrCategories.Contains(ec.Category.Trim()) && ec.Category.Trim().Length > 10)
            {
                errs[ei] = ec with { Meaning = ec.Category.Trim(), Category = ec.Meaning.Trim() };
            }
        }

        // 6c-3 (Task 3): Repair invalid Module.Method references in existing AcceptanceAssertions
        {
            var repairModNames = mods.Select(m => m.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var checkBpForAsrt = bp with
            {
                SuggestedModules = mods.ToArray(),
                CoreDataModels = models.ToArray(),
                DtoContracts = dtos.ToArray(),
                EnumContracts = enums.ToArray(),
                StateLifecycles = lifecycles.ToArray(),
                OperationContracts = ops.ToArray(),
                AcceptanceAssertions = assertions.ToArray()
            };
            for (var ai = 0; ai < assertions.Count; ai++)
            {
                var a = assertions[ai];
                var inv = FindInvalidModuleOperationRef(a, checkBpForAsrt, repairModNames);
                if (!inv.HasInvalidRef) continue;
                var ownerOpsForMod = ops.Where(o => o.OwnerModule.Equals(inv.ReferencedModule, StringComparison.OrdinalIgnoreCase)).ToList();
                if (ownerOpsForMod.Count == 0) continue;
                var preferredOp = ownerOpsForMod.FirstOrDefault(o =>
                    !string.IsNullOrWhiteSpace(a.ExpectedErrorCode) && o.ErrorCodes.Contains(a.ExpectedErrorCode, StringComparer.OrdinalIgnoreCase))
                    ?? ownerOpsForMod.FirstOrDefault(o => !IsSetupOrConfigOnlyOpName(o.Name))
                    ?? ownerOpsForMod[0];
                var badRef = $"{inv.ReferencedModule}.{inv.ReferencedMethod}";
                var goodRef = $"{preferredOp.OwnerModule}.{preferredOp.Name}";
                assertions[ai] = a with
                {
                    Given = a.Given.Replace(badRef, goodRef, StringComparison.OrdinalIgnoreCase),
                    When = a.When.Replace(badRef, goodRef, StringComparison.OrdinalIgnoreCase),
                    Then = a.Then.Replace(badRef, goodRef, StringComparison.OrdinalIgnoreCase)
                };
            }
        }

        // 6d. Incremental Exception & Missing Path Technical Remediation (ONLY touches genuinely missing/contradictory exception paths;
        //     NEVER alters already-complete items, NEVER fabricates missing modules or business decisions, ZERO domain hardcoding!)
        if (bp.Flowchart.MissingOrExceptionPaths.Length > 0 && mods.Count > 0)
        {
            var workingBp = bp with
            {
                SuggestedModules = mods.ToArray(),
                SharedInterfaces = sharedIfs.ToArray(),
                CapabilityMappings = reconciledMappings.ToArray(),
                CoreDataModels = models.ToArray(),
                StateLifecycles = lifecycles.ToArray(),
                EnumContracts = enums.ToArray(),
                DtoContracts = dtos.ToArray(),
                OperationContracts = ops.ToArray(),
                ErrorCodeCatalog = errs.ToArray(),
                BusinessInvariants = invariants.ToArray(),
                AcceptanceAssertions = assertions.ToArray()
            };
            RemediateMissingOrExceptionPathsIncremental(
                workingBp, mods, sharedIfs, models, lifecycles, ops, errs, invariants, assertions, confirmedDecisions);
        }

        // 6e (Task 1): Global StateLifecycle vs Continue-on-Single-Point Recovery Reconciliation
        if (lifecycles.Count > 0 && errs.Count > 0)
        {
            ReconcileContinueVsAbortStateLifecycles(lifecycles, errs, assertions, ops, "StateMachineRecoveryReconciliation");
        }

        // 6f (Task 3): Keep SharedInterface.UnverifiedCapabilities consistent with resolved internal standardization gaps
        if (bp.Flowchart.MissingOrExceptionPaths.Length > 0 && sharedIfs.Count > 0)
        {
            var postExBp = bp with
            {
                SuggestedModules = mods.ToArray(),
                SharedInterfaces = sharedIfs.ToArray(),
                CoreDataModels = models.ToArray(),
                StateLifecycles = lifecycles.ToArray(),
                OperationContracts = ops.ToArray(),
                ErrorCodeCatalog = errs.ToArray(),
                BusinessInvariants = invariants.ToArray(),
                AcceptanceAssertions = assertions.ToArray()
            };
            var postRes = EvaluateExceptionPathResolutions(postExBp, mods.Select(m => m.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase), confirmedDecisions, "CoreWithMockableExternals");
            var resolvedStdGaps = postRes.Where(r => r.StatusCode == "AiResolved" && IsStandardizationGap(r.OriginalGap)).ToArray();
            if (resolvedStdGaps.Length > 0)
            {
                var extAdapterSet = mods.Where(m => m.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase))
                    .Select(m => m.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

                for (var siIdx = 0; siIdx < sharedIfs.Count; siIdx++)
                {
                    var si = sharedIfs[siIdx];
                    var isExternalPort = si.ConcreteAdapters.Any(a => extAdapterSet.Contains(a.Trim()))
                        || mods.Any(m => extAdapterSet.Contains(m.Name.Trim()) && (m.SharedInterface ?? "").Contains(si.InterfaceName, StringComparison.OrdinalIgnoreCase));
                    if (!isExternalPort && si.UnverifiedCapabilities.Length > 0)
                    {
                        var filtered = si.UnverifiedCapabilities.Where(u => !IsStandardizationGap(u)).ToArray();
                        if (filtered.Length != si.UnverifiedCapabilities.Length)
                            sharedIfs[siIdx] = si with { UnverifiedCapabilities = filtered };
                    }
                }

                foreach (var rsg in resolvedStdGaps)
                {
                    var stdOwners = MatchOwnerModulesForExceptionGap(postExBp, mods.Select(m => m.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase), rsg.OriginalGap);
                    foreach (var extMod in stdOwners.Where(m => extAdapterSet.Contains(m.Name.Trim())))
                    {
                        var extSiIdx = sharedIfs.FindIndex(si =>
                            si.ConcreteAdapters.Any(a => a.Equals(extMod.Name, StringComparison.OrdinalIgnoreCase)) ||
                            (extMod.SharedInterface ?? "").Contains(si.InterfaceName, StringComparison.OrdinalIgnoreCase));
                        if (extSiIdx < 0) continue;
                        var si = sharedIfs[extSiIdx];
                        if (!si.UnverifiedCapabilities.Any(u => u.Contains("原始輸出", StringComparison.Ordinal) || u.Contains("解析規格", StringComparison.Ordinal)))
                        {
                            sharedIfs[extSiIdx] = si with
                            {
                                UnverifiedCapabilities = [.. si.UnverifiedCapabilities, "外部工具原始輸出格式與欄位解析規格（待實機驗證；內部統一結果模型已由標準化契約隔離）"]
                            };
                        }
                    }
                }
            }
        }

        // 6g: Sync CapabilityMappings InterfaceContract & AcceptanceTest with final remediated operations and assertions
        if (reconciledMappings.Count > 0)
        {
            for (var mi = 0; mi < reconciledMappings.Count; mi++)
            {
                var cm = reconciledMappings[mi];
                var capOps = ops.Where(o => o.CapabilityIds.Contains(cm.CapabilityId, StringComparer.OrdinalIgnoreCase)).ToArray();
                var capAsrts = assertions.Where(a => a.CapabilityOrDecisionRef.Equals(cm.CapabilityId, StringComparison.OrdinalIgnoreCase)).ToArray();
                var nextIf = cm.InterfaceContract;
                if (capOps.Length > 0)
                {
                    var opRefs = capOps.Select(o => $"{o.OwnerModule}.{o.Name}").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    nextIf = string.Join("；", opRefs);
                }
                var nextAcc = cm.AcceptanceTest;
                if (capAsrts.Length > 0)
                {
                    nextAcc = string.Join("；", capAsrts.Select(a => $"{a.When} -> {a.Then}").Distinct(StringComparer.Ordinal).Take(4));
                }
                if (nextIf != cm.InterfaceContract || nextAcc != cm.AcceptanceTest)
                    reconciledMappings[mi] = cm with { InterfaceContract = nextIf, AcceptanceTest = nextAcc };
            }
        }

        return bp with
        {
            SuggestedModules = mods.ToArray(),
            SharedInterfaces = sharedIfs.ToArray(),
            CapabilityMappings = reconciledMappings.ToArray(),
            CoreDataModels = models.ToArray(),
            StateLifecycles = lifecycles.ToArray(),
            EnumContracts = enums.ToArray(),
            DtoContracts = dtos.ToArray(),
            OperationContracts = ops.ToArray(),
            ErrorCodeCatalog = errs.ToArray(),
            BusinessInvariants = invariants.ToArray(),
            AcceptanceAssertions = assertions.ToArray(),
            AcceptanceTests = rebuiltTests.Length > 0 ? rebuiltTests : bp.AcceptanceTests,
            ClarifyingQuestions = clarQs.ToArray(),
            SecurityPermissionsAndErrors = secErr
        };
    }


    // =========================================================================
    // Single Source of Truth: Flowchart MissingOrExceptionPaths Resolution Loop
    // Shared by Step 3 UI, Quality Gate, Step 4 UI, Backend Seal, and AI-Ready MD
    // =========================================================================

    private static readonly HashSet<string> ExceptionStopTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "的", "時", "或", "與", "及", "和", "之", "於", "在", "為", "是", "須", "應", "可",
        "處理", "機制", "流程", "異常", "缺漏", "失敗", "錯誤", "問題", "情況", "系統",
        "定義", "方式", "策略", "功能", "項目", "結果", "數據", "資料", "操作", "步驟",
        "測試", "執行", "過程", "進行", "相關", "具體", "完整", "需要", "要求", "支援",
        "the", "and", "for", "with", "when", "error", "fail", "failed", "failure", "handle", "handling", "process", "system", "test"
    };

    private static string[] ExtractExceptionDomainTokens(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var tokens = new List<string>();
        foreach (Match m in Regex.Matches(text, @"[A-Za-z][A-Za-z0-9_]{1,30}"))
        {
            var t = m.Value.Trim();
            if (t.Length >= 2 && !ExceptionStopTokens.Contains(t))
                tokens.Add(t);
            foreach (var sub in Regex.Split(t, @"_+|(?<=[a-z])(?=[A-Z])"))
            {
                var st = sub.Trim();
                if (st.Length >= 3 && !ExceptionStopTokens.Contains(st))
                    tokens.Add(st);
            }
        }
        // Extract contiguous CJK phrases and split by generic filler boundaries into concrete domain terms
        foreach (Match m in Regex.Matches(text, @"[\u4e00-\u9fff]{2,12}"))
        {
            var seg = m.Value;
            var cleaned = Regex.Replace(seg, @"(?:的處理機制|處理機制|的處理|處理方式|重試機制|的格式定義|格式定義|測試結果|測試中斷|測試指令|過程中的|旋轉失敗|讀取失敗|啟動失敗|執行失敗|選擇失敗|連線中斷|數值異常|異常處理|標準化格式|標準化|或卡住時|或卡住|或數值|時的|中的)", "|");
            foreach (var part in cleaned.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = part.Trim();
                if (p.Length >= 2 && !ExceptionStopTokens.Contains(p))
                    tokens.Add(p);
                // Also add 2-char prefixes for 3-4 char compound nouns (e.g. 轉檯旋轉 -> 轉檯, 網路斷線 -> 網路)
                if (p.Length >= 3)
                {
                    var p2 = p[..2];
                    if (!ExceptionStopTokens.Contains(p2)) tokens.Add(p2);
                }
            }
        }
        return tokens.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsStandardizationGap(string gap) =>
        Regex.IsMatch(gap, @"(?:標準化|統一格式|格式定義|結果格式|輸出格式|資料格式|schema|normaliz|unif(?:y|ied)\s+format)", RegexOptions.IgnoreCase);

    private static bool IsRetryRequiredGap(string gap) =>
        Regex.IsMatch(gap, @"(?:重試|重新連線|重連|中斷|斷線|retry|reconnect|disconnect|interrupt)", RegexOptions.IgnoreCase);

    private static bool IsStuckOrTimeoutGap(string gap) =>
        Regex.IsMatch(gap, @"(?:卡住|逾時|超時|無回應|旋轉失敗|定位失敗|stuck|timeout|hang|freeze|stall)", RegexOptions.IgnoreCase);

    private static bool IsAnomalyOrSentinelValueGap(string gap) =>
        Regex.IsMatch(gap, @"(?:數值異常|無效值|超界|異常值|-999|-1\b|NaN|null|invalid\s+value|out[\s-]of[\s-]range|sentinel)", RegexOptions.IgnoreCase);

    private static (bool HasContradiction, string EntityName, string FieldName, double SentinelValue, double MinVal, double MaxVal, string Detail)
        DetectSentinelRangeContradiction(AiDesignBlueprint bp, string gap, AiErrorCodeSpec[] matchedErrors, AiAcceptanceAssertionSpec[] matchedAssertions)
    {
        var searchTexts = new List<string> { gap };
        searchTexts.AddRange(matchedErrors.Select(e => $"{e.Code} {e.Meaning} {e.RecoveryAction}"));
        searchTexts.AddRange(matchedAssertions.Select(a => $"{a.When} {a.Then}"));
        var combined = string.Join(" ", searchTexts);

        // Look for explicit negative/extreme sentinel numbers (e.g. -999, -9999, -1000) in gap/error/assertion
        var sentinelMatches = Regex.Matches(combined, @"(?<![0-9A-Za-z])(-\d{2,5})(?![0-9A-Za-z])")
            .Select(m => double.TryParse(m.Groups[1].Value, out var v) ? (double?)v : null)
            .Where(v => v.HasValue)
            .Select(v => v!.Value)
            .Distinct()
            .ToArray();
        if (sentinelMatches.Length == 0) return (false, "", "", 0, 0, 0, "");

        foreach (var dm in bp.CoreDataModels)
        {
            var vc = dm.ValidationAndConstraints ?? "";
            // Match generic numeric range constraints like "X 範圍 -100 到 0" or "X: -100..0" or "X between -100 and 0"
            var rangeMatches = Regex.Matches(vc, @"([A-Za-z][A-Za-z0-9_]*)\s*(?:範圍|介於|between|:)?\s*(-?\d+(?:\.\d+)?)\s*(?:到|至|~|\.\.|-|and)\s*(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
            foreach (Match rm in rangeMatches)
            {
                var fieldName = rm.Groups[1].Value.Trim();
                if (!double.TryParse(rm.Groups[2].Value, out var minV) || !double.TryParse(rm.Groups[3].Value, out var maxV)) continue;
                if (minV > maxV) (minV, maxV) = (maxV, minV);
                // Ensure this field relates to the gap/errors (exact name, 4-char stem in identifier/error code, or single-range-field anomaly fallback)
                var stem = fieldName.Length >= 4 ? fieldName[..4] : fieldName;
                var fieldRelated = combined.Contains(fieldName, StringComparison.OrdinalIgnoreCase)
                    || (stem.Length >= 4 && Regex.IsMatch(combined, $@"(?<![A-Za-z]){Regex.Escape(stem)}", RegexOptions.IgnoreCase))
                    || (rangeMatches.Count == 1 && IsAnomalyOrSentinelValueGap(gap));
                if (!fieldRelated) continue;
                // Already reconciled cleanly if field is nullable (e.g. "Rssi: double?" or "null") and constraints explicitly state failure sets null / invalid flag
                var keyFields = dm.KeyFields ?? "";
                var isNullableReconciled = Regex.IsMatch(keyFields, $@"\b{Regex.Escape(fieldName)}\s*:\s*[A-Za-z0-9_]+\?", RegexOptions.IgnoreCase)
                    && (vc.Contains("null", StringComparison.OrdinalIgnoreCase) || vc.Contains("Valid", StringComparison.OrdinalIgnoreCase))
                    && !matchedAssertions.Any(a => sentinelMatches.Any(sv => a.Then.Contains(sv.ToString("0"), StringComparison.Ordinal) && !a.Then.Contains("null", StringComparison.OrdinalIgnoreCase) && !a.Then.Contains("不得", StringComparison.Ordinal)));
                if (isNullableReconciled) continue;

                foreach (var sv in sentinelMatches)
                {
                    if (sv < minV || sv > maxV)
                    {
                        return (true, dm.EntityName, fieldName, sv, minV, maxV,
                            $"資料模型 `{dm.EntityName}.{fieldName}` 約束範圍為 [{minV}, {maxV}]，但錯誤處理／驗收斷言使用超界哨兵值 `{sv}`（未以可空型別或獨立有效旗標區分異常值），造成資料模型與錯誤契約矛盾。");
                    }
                }
            }
        }
        return (false, "", "", 0, 0, 0, "");
    }

    public static bool IsStandardizationGapText(string? gap) => !string.IsNullOrWhiteSpace(gap) && IsStandardizationGap(gap);

    private static readonly Regex FailureTerminalStateRx = new(@"^(?:FAILED|ERROR|FAULT_LOCKED|ABORTED|FAILED_FINAL)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FatalTriggerGuardRx = new(@"(?:Unrecoverable|Fatal|Consecutive|Exhausted|Critical|不可恢復|連續|重試耗盡|嚴重)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SinglePointContinueTriggerRx = new(@"(?:Anomaly|Missing|Invalid|Degraded|Continue|Skip|SinglePoint|異常|缺測|降級|續跑|可恢復)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BoilerplateFieldNameRx = new(@"^(?:Success|IsSuccess|Ok|Status|Message|ErrorMessage|ErrorCode|Code|Timestamp|TimestampUtc)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SetupOnlyOpRx = new(@"^(?:Init|Initialize|Config|Configure|Setup|Connect|Open|Prepare|Bootstrap|Register|Bind|Attach|StartSession|CreateClient|InitializeAndConfigure)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ExecutionVerbInOpRx = new(@"(?:Run|Execute|Measure|Test|Transfer|Send|Read|Fetch|Process|Collect|Charge|Submit|Invoke|Dispatch|Compute|Generate|Export|SetTestAngle|Rotate|Move)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SubstantiveOutputRx = new(@"(?:測試結果|量測結果|頻寬|吞吐|數據|數值|指標|金額|明細|紀錄|清單|報告|結果資料|throughput|bandwidth|metric|measurement|reading|value|amount|score|payload|records|data)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CapabilityExecRx = new(@"(?:執行.{0,12}(?:測試|任務|量測|請求|作業|操作)|測試結果|吞吐|頻寬|量測|採集|扣款|出貨|發送|execute|run\s+.*(?:test|job|task)|measure|throughput|bandwidth|collect|process|transfer|dispatch|charge|submit)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex QualifiedCallRx = new(@"\b([A-Z][A-Za-z0-9_]{1,})\.([A-Z][A-Za-z0-9_]{1,})\b", RegexOptions.Compiled);

    private static bool IsContinueOnSinglePointRecovery(string? recovery)
    {
        if (string.IsNullOrWhiteSpace(recovery)) return false;
        var hasContinue = recovery.Contains("繼續", StringComparison.Ordinal) || recovery.Contains("續跑", StringComparison.Ordinal)
            || recovery.Contains("continue", StringComparison.OrdinalIgnoreCase);
        if (!hasContinue) return false;
        if (recovery.Contains("單點", StringComparison.Ordinal) || recovery.Contains("局部", StringComparison.Ordinal) || recovery.Contains("缺測", StringComparison.Ordinal))
            return true;
        return !recovery.Contains("終止", StringComparison.Ordinal) && !recovery.Contains("中止", StringComparison.Ordinal);
    }

    private static bool IsBoilerplateOnlyResultDto(AiDtoContract dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name)) return false;
        if (!Regex.IsMatch(dto.Name, @"(?:Result|Output|Response|Measurement|Reading|Data|Summary)$", RegexOptions.IgnoreCase)) return false;
        if (Regex.IsMatch(dto.Name, @"(?:Status|Ack|Health|Ping|Unlock|Reset|ControlResult)$", RegexOptions.IgnoreCase)) return false;
        return dto.Fields.Length == 0 || dto.Fields.All(f => BoilerplateFieldNameRx.IsMatch(f.Name.Trim()));
    }

    private static bool IsSetupOrConfigOnlyOpName(string? opName)
    {
        if (string.IsNullOrWhiteSpace(opName)) return false;
        return SetupOnlyOpRx.IsMatch(opName.Trim()) && !ExecutionVerbInOpRx.IsMatch(opName.Trim());
    }

    private static bool CapabilityRequiresCoreExecution(AiRequiredCapability cap)
    {
        var hay = $"{cap.Name} {cap.InputsAndOutputs} {cap.AcceptanceCriteria}";
        if (Regex.IsMatch(cap.Name, @"^(?:參數|設定|配置|校驗|驗證|連線)(?:檢核|配置|設定)?$", RegexOptions.IgnoreCase))
            return false;
        return CapabilityExecRx.IsMatch(hay);
    }

    private static AiRequiredCapability[] FindMappedCoreCapabilitiesForModule(
        AiSuggestedModule mod,
        IReadOnlyList<AiOperationContract> modOps,
        AiDesignBlueprint bp)
    {
        var capIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var op in modOps)
            foreach (var cid in op.CapabilityIds.Where(x => !string.IsNullOrWhiteSpace(x)))
                capIds.Add(cid.Trim());
        foreach (var cm in bp.CapabilityMappings)
        {
            if (cm.PrimaryModule.Equals(mod.Name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(cm.CapabilityId))
                capIds.Add(cm.CapabilityId.Trim());
        }
        return bp.RequiredCapabilities
            .Where(c => c.IsCore && (capIds.Contains(c.Id.Trim())
                || mod.CoveredCapabilities.Any(mc => mc.Contains(c.Id, StringComparison.OrdinalIgnoreCase) || mc.Contains(c.Name, StringComparison.OrdinalIgnoreCase))))
            .ToArray();
    }

    private static bool OperationRequiresSubstantiveOutput(AiOperationContract op, AiDesignBlueprint bp)
    {
        var capTexts = new List<string>();
        foreach (var cid in op.CapabilityIds)
        {
            var cap = bp.RequiredCapabilities.FirstOrDefault(c => c.Id.Equals(cid, StringComparison.OrdinalIgnoreCase));
            if (cap is not null) capTexts.Add($"{cap.Name} {cap.InputsAndOutputs} {cap.AcceptanceCriteria}");
        }
        foreach (var cm in bp.CapabilityMappings.Where(m => m.PrimaryModule.Equals(op.OwnerModule, StringComparison.OrdinalIgnoreCase) || m.InterfaceContract.Contains(op.Name, StringComparison.OrdinalIgnoreCase)))
        {
            var cap = bp.RequiredCapabilities.FirstOrDefault(c => c.Id.Equals(cm.CapabilityId, StringComparison.OrdinalIgnoreCase));
            if (cap is not null) capTexts.Add($"{cap.Name} {cap.InputsAndOutputs} {cap.AcceptanceCriteria}");
        }
        foreach (var a in bp.AcceptanceAssertions.Where(x => x.When.Contains(op.Name, StringComparison.OrdinalIgnoreCase) || x.Then.Contains(op.Name, StringComparison.OrdinalIgnoreCase)))
            capTexts.Add($"{a.When} {a.Then}");

        var combined = string.Join(" ", capTexts);
        if (string.IsNullOrWhiteSpace(combined)) return false;
        return SubstantiveOutputRx.IsMatch(combined);
    }

    private static AiFieldSpec[] BuildSubstantiveResultDtoFields(
        AiOperationContract op,
        string dtoName,
        IReadOnlyList<AiDataModelSpec> models,
        IReadOnlyList<AiDtoContract> existingDtos,
        IReadOnlyList<AiEnumContract> enums,
        IReadOnlyList<AiRequiredCapability> caps,
        IReadOnlyList<AiAcceptanceAssertionSpec> assertions)
    {
        var fields = new List<AiFieldSpec>
        {
            new("Success", "Boolean", true, "執行是否成功")
        };
        var addedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Success" };

        void TryAddField(string name, string type, bool required, string constraint)
        {
            if (string.IsNullOrWhiteSpace(name) || addedNames.Contains(name.Trim())) return;
            addedNames.Add(name.Trim());
            fields.Add(new AiFieldSpec(name.Trim(), type.Trim(), required, constraint));
        }

        var contextParts = new List<string> { op.OwnerModule, op.Name, dtoName, op.SourceEvidence };
        foreach (var cid in op.CapabilityIds)
        {
            var c = caps.FirstOrDefault(x => x.Id.Equals(cid, StringComparison.OrdinalIgnoreCase));
            if (c is not null) contextParts.Add($"{c.Name} {c.InputsAndOutputs} {c.AcceptanceCriteria}");
        }
        foreach (var a in assertions.Where(x => x.When.Contains(op.Name, StringComparison.OrdinalIgnoreCase) || x.Then.Contains(dtoName, StringComparison.OrdinalIgnoreCase)))
            contextParts.Add($"{a.Given} {a.When} {a.Then}");
        var contextHay = string.Join(" ", contextParts);

        // 1. Project verified domain measurement/output fields from existing CoreDataModels
        var resultModel = models.FirstOrDefault(dm => Regex.IsMatch(dm.EntityName, @"(?:Result|Measurement|Reading|Record|Transaction|Sample|Output)$", RegexOptions.IgnoreCase));
        if (resultModel is not null && !string.IsNullOrWhiteSpace(resultModel.KeyFields))
        {
            var parsedFields = Regex.Matches(resultModel.KeyFields, @"([A-Za-z][A-Za-z0-9_]*)\s*:\s*([A-Za-z0-9_<>?\(\)]+)");
            foreach (Match fm in parsedFields)
            {
                var fName = fm.Groups[1].Value.Trim();
                var fType = fm.Groups[2].Value.Trim();
                if (fType.StartsWith("List<", StringComparison.OrdinalIgnoreCase)) continue;
                if (fName.Equals("Id", StringComparison.OrdinalIgnoreCase) || fName.Equals("SessionId", StringComparison.OrdinalIgnoreCase)) continue;
                if (fName.EndsWith("Valid", StringComparison.OrdinalIgnoreCase) && !fName.Equals("IsValid", StringComparison.OrdinalIgnoreCase)) continue;
                if (fName.EndsWith("ErrorCode", StringComparison.OrdinalIgnoreCase) && !fName.Equals("ErrorCode", StringComparison.OrdinalIgnoreCase)) continue;

                var enumMatch = Regex.Match(fType, @"^Enum\(([A-Za-z0-9_]+)\)$", RegexOptions.IgnoreCase);
                if (enumMatch.Success && enums.Any(e => e.Name.Equals(enumMatch.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
                    fType = enumMatch.Groups[1].Value;

                var isMetricOrUnitOrMeta = Regex.IsMatch(fName, @"^(?:Bandwidth|Throughput|Value|MeasuredValue|Amount|TotalAmount|Temperature|Humidity|Latency|Score|Quantity|Count|Rate|Unit|Direction|Band|Mode|Status|IsValid|ErrorCode|Timestamp|TimestampUtc|SourceTool|Currency)$", RegexOptions.IgnoreCase);
                var explicitlyMentioned = contextHay.Contains(fName, StringComparison.OrdinalIgnoreCase);
                if (isMetricOrUnitOrMeta || explicitlyMentioned)
                {
                    var isReq = !fType.EndsWith("?", StringComparison.Ordinal) && !fName.Equals("ErrorCode", StringComparison.OrdinalIgnoreCase);
                    TryAddField(fName, fType, isReq, $"沿用核心資料模型 {resultModel.EntityName}.{fName} 契約");
                }
            }
        }

        // 2. Also project verified fields from any existing non-boilerplate *ResultDto in DtoContracts
        var refResultDto = existingDtos.FirstOrDefault(d =>
            !d.Name.Equals(dtoName, StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(d.Name, @"(?:Result|Measurement|Reading|Output)Dto$", RegexOptions.IgnoreCase) &&
            !IsBoilerplateOnlyResultDto(d));
        if (refResultDto is not null && fields.Count <= 2)
        {
            foreach (var f in refResultDto.Fields)
                TryAddField(f.Name, f.Type, f.Required, string.IsNullOrWhiteSpace(f.Constraints) ? $"沿用 {refResultDto.Name}.{f.Name} 契約" : f.Constraints);
        }

        // 3. Fallback when blueprint has no CoreDataModel/ResultDto yet: add generic abstract payload fields
        if (fields.All(f => BoilerplateFieldNameRx.IsMatch(f.Name)))
        {
            TryAddField("MeasuredValue", "double?", false, "核心量測／執行輸出數值（失敗或無資料時為 null）");
            TryAddField("Unit", "string", true, "輸出數值單位（如 Mbps、ms、°C、TWD）");
        }

        TryAddField("IsValid", "Boolean", true, "量測／輸出結果是否有效");
        TryAddField("ErrorCode", "String?", false, "失敗或異常時之結構化錯誤碼");
        TryAddField("Message", "String?", false, "回傳說明或錯誤訊息");
        TryAddField("Timestamp", "DateTime", true, "結果產生時間（UTC）");
        return fields.ToArray();
    }

    private static (bool HasInvalidRef, string ReferencedModule, string ReferencedMethod, string Detail) FindInvalidModuleOperationRef(
        AiAcceptanceAssertionSpec a,
        AiDesignBlueprint bp,
        IReadOnlyCollection<string>? activeModuleNames = null)
    {
        var modNames = new HashSet<string>(bp.SuggestedModules.Select(m => m.Name.Trim()), StringComparer.OrdinalIgnoreCase);
        if (activeModuleNames is not null)
            foreach (var am in activeModuleNames) modNames.Add(am.Trim());

        var nonModTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dm in bp.CoreDataModels) if (!string.IsNullOrWhiteSpace(dm.EntityName)) nonModTypes.Add(dm.EntityName.Trim());
        foreach (var d in bp.DtoContracts) if (!string.IsNullOrWhiteSpace(d.Name)) nonModTypes.Add(d.Name.Trim());
        foreach (var e in bp.EnumContracts) if (!string.IsNullOrWhiteSpace(e.Name)) nonModTypes.Add(e.Name.Trim());
        foreach (var sl in bp.StateLifecycles) if (!string.IsNullOrWhiteSpace(sl.EntityName)) nonModTypes.Add(sl.EntityName.Trim());

        var opsByMod = bp.OperationContracts
            .GroupBy(o => o.OwnerModule.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var ownersByOp = bp.OperationContracts
            .GroupBy(o => o.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.OwnerModule.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), StringComparer.OrdinalIgnoreCase);

        var combined = $"{a.Given}\n{a.When}\n{a.Then}";
        foreach (Match m in QualifiedCallRx.Matches(combined))
        {
            var left = m.Groups[1].Value.Trim();
            var right = m.Groups[2].Value.Trim();
            if (!modNames.Contains(left) || nonModTypes.Contains(left)) continue;

            if (opsByMod.TryGetValue(left, out var validMethods) && validMethods.Contains(right))
                continue;

            var realOwnerNote = ownersByOp.TryGetValue(right, out var realOwners) && realOwners.Length > 0
                ? $"（方法 `{right}` 實際屬於 `{string.Join("、", realOwners)}`，不屬於 `{left}`）"
                : $"（`{left}` 之 OperationContracts 中查無 `{right}`）";
            return (true, left, right, $"驗收斷言 `{a.Id}` 引用 `{left}.{right}`，但該方法不屬於 `{left}` {realOwnerNote}。");
        }
        return (false, "", "", "");
    }

    private static (bool HasContradiction, string Detail) DetectContinueVsAbortContradiction(AiDesignBlueprint bp, AiErrorCodeSpec[] matchedErrors, string gap)
    {
        var continueErr = matchedErrors.FirstOrDefault(e => IsContinueOnSinglePointRecovery(e.RecoveryAction));
        if (continueErr is null) return (false, "");

        var errTokens = ExtractExceptionDomainTokens($"{gap} {continueErr.Code} {continueErr.Meaning}");
        foreach (var sl in bp.StateLifecycles)
        {
            foreach (var tr in sl.Transitions)
            {
                if (!FailureTerminalStateRx.IsMatch(tr.ToState.Trim()))
                    continue;
                var trHay = $"{tr.FromState} {tr.Trigger}";
                if (!errTokens.Any(t => t.Length >= 2 && trHay.Contains(t, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var hasFatalGuard = FatalTriggerGuardRx.IsMatch(tr.Trigger ?? "");
                var hasContinuePath = sl.Transitions.Any(t =>
                    t.FromState.Equals(tr.FromState, StringComparison.OrdinalIgnoreCase) &&
                    !FailureTerminalStateRx.IsMatch(t.ToState.Trim()) &&
                    SinglePointContinueTriggerRx.IsMatch(t.Trigger ?? ""));
                var allowedSynced = sl.AllowedTransitions.Length == 0 ||
                    (sl.AllowedTransitions.Any(a => a.Contains(tr.FromState, StringComparison.OrdinalIgnoreCase) && FatalTriggerGuardRx.IsMatch(a)) &&
                     sl.AllowedTransitions.Any(a => a.Contains(tr.FromState, StringComparison.OrdinalIgnoreCase) && SinglePointContinueTriggerRx.IsMatch(a)));

                if (!hasFatalGuard || !hasContinuePath || !allowedSynced)
                {
                    return (true,
                        $"錯誤碼 `{continueErr.Code}` 的恢復策略為「{continueErr.RecoveryAction}」（允許單點可恢復異常記錄後繼續），但狀態機 `{sl.EntityName}` 定義 `{tr.FromState} -> {tr.ToState}`（觸發：`{tr.Trigger}`），未於狀態轉移規則中明確區分單點可恢復續跑路徑與連續／不可恢復失敗轉移，存在語意矛盾。");
                }
            }
        }
        return (false, "");
    }

    private static void ReconcileContinueVsAbortStateLifecycles(
        List<AiStateLifecycleSpec> lifecycles,
        List<AiErrorCodeSpec> errs,
        List<AiAcceptanceAssertionSpec> assertions,
        List<AiOperationContract> ops,
        string trace)
    {
        var continueErrs = errs.Where(e => IsContinueOnSinglePointRecovery(e.RecoveryAction)).ToArray();
        if (continueErrs.Length == 0 || lifecycles.Count == 0) return;

        foreach (var continueErr in continueErrs)
        {
            var errTokens = ExtractExceptionDomainTokens($"{continueErr.Code} {continueErr.Meaning}");
            for (var si = 0; si < lifecycles.Count; si++)
            {
                var sl = lifecycles[si];
                var updatedTransitions = new List<AiStateTransition>();
                var changed = false;
                var affectedFromStates = new List<(string FromState, string NextNormalState, string FatalState)>();

                foreach (var tr in sl.Transitions)
                {
                    if (FailureTerminalStateRx.IsMatch(tr.ToState.Trim()) &&
                        errTokens.Any(t => t.Length >= 2 && $"{tr.FromState} {tr.Trigger}".Contains(t, StringComparison.OrdinalIgnoreCase)))
                    {
                        var normalNext = sl.Transitions.FirstOrDefault(t =>
                            t.FromState.Equals(tr.FromState, StringComparison.OrdinalIgnoreCase) &&
                            !FailureTerminalStateRx.IsMatch(t.ToState.Trim()))?.ToState ?? tr.FromState;

                        var baseTrig = Regex.Replace(tr.Trigger ?? "Anomaly", @"(?:Unrecoverable)?(?:Fail|Failure|Error)(?:（.*）)?$", "", RegexOptions.IgnoreCase).Trim();
                        if (string.IsNullOrWhiteSpace(baseTrig)) baseTrig = tr.FromState;

                        var hasContinueAlready = sl.Transitions.Any(t =>
                            t.FromState.Equals(tr.FromState, StringComparison.OrdinalIgnoreCase) &&
                            !FailureTerminalStateRx.IsMatch(t.ToState.Trim()) &&
                            SinglePointContinueTriggerRx.IsMatch(t.Trigger ?? ""))
                            || updatedTransitions.Any(t =>
                                t.FromState.Equals(tr.FromState, StringComparison.OrdinalIgnoreCase) &&
                                !FailureTerminalStateRx.IsMatch(t.ToState.Trim()) &&
                                SinglePointContinueTriggerRx.IsMatch(t.Trigger ?? ""));

                        if (!hasContinueAlready)
                        {
                            updatedTransitions.Add(new AiStateTransition(
                                tr.FromState,
                                normalNext,
                                $"{baseTrig}SinglePointAnomalyContinue（單點局部異常／缺測標記無效後繼續）",
                                string.IsNullOrWhiteSpace(tr.AllowedRoles) ? "系統" : tr.AllowedRoles,
                                false));
                            changed = true;
                        }

                        if (!FatalTriggerGuardRx.IsMatch(tr.Trigger ?? ""))
                        {
                            updatedTransitions.Add(tr with
                            {
                                Trigger = $"{baseTrig}UnrecoverableFail（連續或不可恢復之故障／連線中斷）",
                                IsRollback = true
                            });
                            changed = true;
                        }
                        else
                        {
                            updatedTransitions.Add(tr);
                        }
                        affectedFromStates.Add((tr.FromState, normalNext, tr.ToState));
                    }
                    else
                    {
                        updatedTransitions.Add(tr);
                    }
                }

                var rebuiltAllowed = updatedTransitions
                    .Select(t => $"{t.FromState} -> {t.ToState}（觸發：{t.Trigger}）")
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();

                var errFallback = sl.ErrorOrFallbackStates ?? "";
                if (affectedFromStates.Count > 0 && !errFallback.Contains("單點異常", StringComparison.Ordinal) && !errFallback.Contains("局部異常", StringComparison.Ordinal))
                {
                    errFallback = $"{errFallback.TrimEnd('。')}；單點局部異常若屬可恢復／可標記缺測（如欄位設為 null 與 Valid=false）則記錄錯誤並續跑後續步驟，僅於不可恢復之系統／連線中斷時轉移至 FAILED。";
                    changed = true;
                }

                if (changed || !rebuiltAllowed.SequenceEqual(sl.AllowedTransitions, StringComparer.Ordinal))
                {
                    lifecycles[si] = sl with
                    {
                        Transitions = updatedTransitions.ToArray(),
                        AllowedTransitions = rebuiltAllowed,
                        ErrorOrFallbackStates = errFallback
                    };
                }

                foreach (var (fromSt, nextSt, fatalSt) in affectedFromStates)
                {
                    var alreadyVerified = assertions.Any(a =>
                        a.ExpectedErrorCode.Equals(continueErr.Code, StringComparison.OrdinalIgnoreCase) &&
                        a.Then.Contains(nextSt, StringComparison.OrdinalIgnoreCase) &&
                        a.Then.Contains(fatalSt, StringComparison.OrdinalIgnoreCase));
                    if (!alreadyVerified)
                    {
                        var ownerOp = ops.FirstOrDefault(o => o.ErrorCodes.Contains(continueErr.Code, StringComparer.OrdinalIgnoreCase));
                        var callDesc = ownerOp is not null ? $"呼叫 {ownerOp.OwnerModule}.{ownerOp.Name} 並分別注入單點可恢復異常與連續不可恢復故障" : $"於 {sl.EntityName} 狀態 `{fromSt}` 分別注入單點可恢復異常與連續不可恢復故障";
                        assertions.Add(new AiAcceptanceAssertionSpec(
                            $"ac_sm_{assertions.Count + 1:D2}",
                            ownerOp?.CapabilityIds.FirstOrDefault() ?? $"StateMachine:{sl.EntityName}",
                            $"{sl.EntityName} 處於 `{fromSt}` 狀態且錯誤碼 `{continueErr.Code}` 定義單點異常記錄後繼續",
                            callDesc,
                            $"單點可恢復異常時記錄 `{continueErr.Code}` 並轉移 `{fromSt} -> {nextSt}` 續跑（不進入 `{fatalSt}`）；僅於連續或不可恢復故障時轉移 `{fromSt} -> {fatalSt}`",
                            continueErr.Code,
                            $"AI 狀態機與異常處理一致性補正（{trace}）"));
                    }
                }
            }
        }
    }

    private static List<AiSuggestedModule> MatchOwnerModulesForExceptionGap(
        AiDesignBlueprint bp,
        IReadOnlyCollection<string>? activeModuleNames,
        string gap)
    {
        var activeSet = activeModuleNames is { Count: > 0 }
            ? new HashSet<string>(activeModuleNames.Select(x => x.Trim()), StringComparer.OrdinalIgnoreCase)
            : bp.SuggestedModules.Select(m => m.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var activeMods = bp.SuggestedModules.Where(m => activeSet.Contains(m.Name.Trim())).ToList();
        if (activeMods.Count == 0) return [];

        var tokens = ExtractExceptionDomainTokens(gap);
        var isStdGap = IsStandardizationGap(gap);
        var scored = new List<(AiSuggestedModule Mod, int Score)>();

        foreach (var m in activeMods)
        {
            var opText = string.Join(" ", bp.OperationContracts
                .Where(o => o.OwnerModule.Equals(m.Name, StringComparison.OrdinalIgnoreCase))
                .Select(o => $"{o.Name} {string.Join(" ", o.ErrorCodes)} {o.ReturnType} {o.SourceEvidence}"));
            var hay = $"{m.Name} {m.Responsibility} {m.InterfaceContract} {m.ExternalTechnology} {string.Join(" ", m.CoveredCapabilities)} {opText}";
            var score = 0;
            foreach (var t in tokens)
            {
                if (m.Name.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 6;
                else if ((m.ExternalTechnology ?? "").Contains(t, StringComparison.OrdinalIgnoreCase)) score += 5;
                else if (hay.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 3;
            }
            if (isStdGap && (m.ModuleRole.Equals("DataProcessing", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch($"{m.Name} {m.Responsibility}", @"(?:Report|Record|Format|Normaliz|Export|Parser|報表|報告|記錄|格式)", RegexOptions.IgnoreCase)))
            {
                score += 6;
            }
            if (score > 0) scored.Add((m, score));
        }

        if (scored.Count == 0)
        {
            // Only fallback to Orchestrator when gap is explicitly workflow/session-level and NOT naming a missing external component
            var asciiTechMentions = Regex.Matches(gap, @"\b[A-Za-z][A-Za-z0-9]{2,20}\b").Select(m => m.Value).Where(t => !ExceptionStopTokens.Contains(t)).ToArray();
            if (asciiTechMentions.Length == 0)
            {
                var orch = activeMods.FirstOrDefault(m => m.ModuleRole.Equals("Orchestrator", StringComparison.OrdinalIgnoreCase) || m.ModuleRole.Equals("CoreImplementation", StringComparison.OrdinalIgnoreCase));
                if (orch is not null) return [orch];
            }
            return [];
        }

        var maxScore = scored.Max(x => x.Score);
        if (isStdGap)
        {
            // Standardization across multiple sources: ALWAYS prioritize DataProcessing / Report / Normalizer owner first (never drop it if a source tool name scored higher), followed by matched source adapters
            bool IsDataProc(AiSuggestedModule mod) =>
                mod.ModuleRole.Equals("DataProcessing", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch($"{mod.Name} {mod.Responsibility}", @"(?:Report|Record|Format|Normaliz|Export|Parser|報表|報告|記錄|格式)", RegexOptions.IgnoreCase);
            return scored.Where(x => IsDataProc(x.Mod) || (x.Mod.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) && x.Score >= 3) || x.Score >= Math.Max(3, maxScore - 4))
                .OrderByDescending(x => IsDataProc(x.Mod) ? 100 : x.Score)
                .ThenByDescending(x => x.Score)
                .Select(x => x.Mod)
                .Take(3)
                .ToList();
        }
        return scored.Where(x => x.Score >= Math.Max(3, maxScore - 2))
            .OrderByDescending(x => x.Mod.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenByDescending(x => x.Score)
            .Select(x => x.Mod)
            .Take(2)
            .ToList();
    }

    public static ExceptionPathResolution[] EvaluateExceptionPathResolutions(
        AiDesignBlueprint bp,
        IReadOnlyCollection<string>? activeModuleNames = null,
        IReadOnlyList<(string Key, string Question, string Answer)>? confirmedDecisions = null,
        string? designScope = null,
        IReadOnlyDictionary<string, string>? allAnswers = null)
    {
        ArgumentNullException.ThrowIfNull(bp);
        var rawPaths = (bp.Flowchart?.MissingOrExceptionPaths ?? [])
            .Select(x => (x ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (rawPaths.Length == 0) return [];

        var confirmed = confirmedDecisions ?? [];
        var answersMap = allAnswers ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var normDesignScope = DesignMaturityGateEvaluator.NormalizeScope(designScope);
        var isFullIntegration = string.Equals(normDesignScope, DesignMaturityGateEvaluator.ScopeFullLiveIntegrationRequired, StringComparison.OrdinalIgnoreCase)
            || string.Equals(designScope?.Trim(), "FullIntegration", StringComparison.OrdinalIgnoreCase)
            || string.Equals(designScope?.Trim(), "FullLiveIntegration", StringComparison.OrdinalIgnoreCase);

        var errByCode = bp.ErrorCodeCatalog
            .Where(e => !string.IsNullOrWhiteSpace(e.Code))
            .GroupBy(e => e.Code.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var results = new List<ExceptionPathResolution>();
        for (var idx = 0; idx < rawPaths.Length; idx++)
        {
            var exId = $"EX-{idx + 1:D2}";
            var gap = rawPaths[idx];
            var trace = $"Flowchart.MissingOrExceptionPaths[{idx + 1}]";
            var tokens = ExtractExceptionDomainTokens(gap);
            var isStdGap = IsStandardizationGap(gap);
            var isRetryGap = IsRetryRequiredGap(gap);
            var isStuckGap = IsStuckOrTimeoutGap(gap);

            var ownerMods = MatchOwnerModulesForExceptionGap(bp, activeModuleNames, gap);
            var ownerNames = ownerMods.Select(m => m.Name.Trim()).ToArray();
            var ownerDisplay = ownerNames.Length > 0 ? string.Join("、", ownerNames) : "未指派（尚無採納模組承接）";

            // 1. Check if mapped to an unresolved CORE business decision
            AiClarifyingQuestion? blockingBizQ = null;
            foreach (var q in bp.ClarifyingQuestions)
            {
                if (!BlocksStepAdvanceForScope(q, designScope, bp)) continue;
                var qTokens = ExtractExceptionDomainTokens($"{q.Question} {q.SourceReference}");
                var sharedToks = tokens.Count(t => qTokens.Any(qt => qt.Equals(t, StringComparison.OrdinalIgnoreCase)));
                var overlaps = sharedToks >= 2
                    || IsSemanticallyOverlapping(q.Question, q.SourceReference, gap, q.Id)
                    || (tokens.Length == 1 && sharedToks == 1 && q.SourceReference.Contains(tokens[0], StringComparison.OrdinalIgnoreCase));
                if (!overlaps) continue;

                var hasConcreteAns = (answersMap.TryGetValue("ai:" + q.Id, out var aVal) && !string.IsNullOrWhiteSpace(aVal) && !AiReadySpecBuilder.IsUncertainText(aVal))
                    || confirmed.Any(ca => ca.Key.Equals("ai:" + q.Id, StringComparison.OrdinalIgnoreCase)
                        || IsSemanticallyOverlapping(q.Question, q.SourceReference, $"{ca.Question} {ca.Answer}", ca.Key));
                if (!hasConcreteAns)
                {
                    blockingBizQ = q;
                    break;
                }
            }

            if (blockingBizQ is not null)
            {
                results.Add(new ExceptionPathResolution(
                    exId, gap, "CoreBusiness", "CoreBusinessPending", "核心業務待確認",
                    ownerDisplay,
                    $"此缺口涉及核心業務規則決策，須先由工程師確認處理方向（AI 建議：{blockingBizQ.AiSuggestedOption ?? blockingBizQ.SuggestedPlaceholder ?? "請於下方業務問題區選擇"}）。",
                    $"請於步驟 3 業務問題區確認：{blockingBizQ.Question}",
                    [], [], [], [], blockingBizQ.Id,
                    BlocksProgression: true,
                    BlockingReason: $"核心業務決策尚未確認：{blockingBizQ.Question}",
                    SourceTrace: trace));
                continue;
            }

            // 2. If NO adopted module owns this gap -> Fail-Closed TechnicalGapPending
            if (ownerMods.Count == 0)
            {
                results.Add(new ExceptionPathResolution(
                    exId, gap, "AiTechnical", "TechnicalGapPending", "技術設計尚未完成",
                    ownerDisplay,
                    "目前採納模組清單中尚無可承接此異常／缺漏的模組，禁止捏造模組或靜默略過。",
                    "需補齊負責模組、操作契約與驗收斷言後再進入下一步。",
                    [], [], [], [], null,
                    BlocksProgression: true,
                    BlockingReason: $"查無採納模組可承接流程圖異常缺口「{gap}」。",
                    SourceTrace: trace));
                continue;
            }

            var ownerSet = ownerNames.ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 3. Gather concrete OperationContracts owned by matched active modules
            var ownerOps = bp.OperationContracts
                .Where(o => ownerSet.Contains(o.OwnerModule.Trim()))
                .ToArray();

            // Select ops specifically relevant to this gap (never accept completely unrelated ops if specific ones exist)
            var matchedOps = ownerOps.Where(o =>
            {
                var oHay = $"{o.OwnerModule} {o.Name} {o.ReturnType} {string.Join(" ", o.ErrorCodes)} {o.SourceEvidence}";
                if (isStdGap)
                    return o.OwnerModule.Equals(ownerNames[0], StringComparison.OrdinalIgnoreCase)
                        || Regex.IsMatch(oHay, @"(?:Report|Record|Export|Normaliz|Result|Format)", RegexOptions.IgnoreCase);
                if (isStuckGap && Regex.IsMatch(o.Name, @"(?:Angle|Rotate|Move|Position|Control|Set|Timeout|Stuck)", RegexOptions.IgnoreCase))
                    return true;
                return tokens.Any(t => oHay.Contains(t, StringComparison.OrdinalIgnoreCase)) || o.ErrorCodes.Length > 0;
            }).ToArray();
            if (matchedOps.Length == 0 && ownerOps.Length > 0) matchedOps = ownerOps;

            // 4. Gather concrete ErrorCodeSpecs bound to matchedOps AND relevant to this gap
            var opErrCodes = matchedOps.SelectMany(o => o.ErrorCodes).Distinct(StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matchedErrors = bp.ErrorCodeCatalog.Where(ec =>
            {
                if (!opErrCodes.Contains(ec.Code.Trim())) return false;
                var eHay = $"{ec.Code} {ec.Meaning} {ec.RecoveryAction} {ec.SourceEvidence}";
                if (isRetryGap && (ec.Retryable || Regex.IsMatch(eHay, @"(?:INTERRUPT|RETRY|DISCONNECT|TIMEOUT|中斷|斷線|重試)", RegexOptions.IgnoreCase)))
                    return true;
                if (isStuckGap && Regex.IsMatch(eHay, @"(?:ANGLE|STUCK|TIMEOUT|ROTAT|POSITION|CONTROL|卡住|定位|旋轉|逾時)", RegexOptions.IgnoreCase))
                    return true;
                if (tokens.Any(t => eHay.Contains(t, StringComparison.OrdinalIgnoreCase)))
                    return true;
                return matchedOps.Any(o => o.ErrorCodes.Contains(ec.Code, StringComparer.OrdinalIgnoreCase));
            }).ToArray();

            // 5. Gather concrete Model / State / SharedInterface evidence
            var modelStateEv = new List<string>();
            var hasStdModelContract = false;
            if (isStdGap)
            {
                var resultModel = bp.CoreDataModels.FirstOrDefault(dm =>
                    Regex.IsMatch(dm.EntityName, @"(?:Result|Record|Report|Measurement|Output)", RegexOptions.IgnoreCase));
                if (resultModel is not null)
                {
                    var kf = $"{resultModel.KeyFields} {resultModel.ValidationAndConstraints}";
                    var hasSourceOrTool = Regex.IsMatch(kf, @"\b(?:Tool|Source|SourceTool|Adapter|Provider)\b", RegexOptions.IgnoreCase);
                    var hasUnitOrSchema = Regex.IsMatch(kf, @"\b(?:Unit|SchemaVersion|Status|IsValid)\b", RegexOptions.IgnoreCase)
                        || kf.Contains("標準化", StringComparison.Ordinal) || kf.Contains("單位", StringComparison.Ordinal);
                    if (hasSourceOrTool && hasUnitOrSchema)
                    {
                        hasStdModelContract = true;
                        modelStateEv.Add($"Model:{resultModel.EntityName}（含來源識別與標準化單位／狀態約束）");
                    }
                }
                foreach (var inv in bp.BusinessInvariants.Where(iv => iv.RuleStatement.Contains("標準化", StringComparison.Ordinal) || iv.RuleStatement.Contains("統一格式", StringComparison.Ordinal) || iv.RuleStatement.Contains("Schema", StringComparison.OrdinalIgnoreCase)))
                    modelStateEv.Add($"Invariant:{inv.Id}（{(inv.RuleStatement.Length > 55 ? inv.RuleStatement[..55] + "…" : inv.RuleStatement)}）");
            }
            else
            {
                foreach (var dm in bp.CoreDataModels)
                {
                    var dHay = $"{dm.EntityName} {dm.KeyFields} {dm.ValidationAndConstraints}";
                    if (tokens.Any(t => dHay.Contains(t, StringComparison.OrdinalIgnoreCase)))
                        modelStateEv.Add($"Model:{dm.EntityName}");
                }
                foreach (var sl in bp.StateLifecycles)
                {
                    if (sl.States.Any(st => st.Contains("FAIL", StringComparison.OrdinalIgnoreCase) || st.Contains("FAULT", StringComparison.OrdinalIgnoreCase) || st.Contains("ERROR", StringComparison.OrdinalIgnoreCase)))
                        modelStateEv.Add($"State:{sl.EntityName}");
                }
            }

            // 6. Gather concrete executable AcceptanceAssertions specifically verifying THIS exception/normalization scenario
            var matchedErrSet = matchedErrors.Select(e => e.Code.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matchedOpNames = matchedOps.Select(o => o.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matchedAssertions = bp.AcceptanceAssertions.Where(a =>
            {
                if (string.IsNullOrWhiteSpace(a.Given) || string.IsNullOrWhiteSpace(a.When) || string.IsNullOrWhiteSpace(a.Then))
                    return false;
                if (FindInvalidModuleOperationRef(a, bp, activeModuleNames).HasInvalidRef)
                    return false;
                var aHay = $"{a.CapabilityOrDecisionRef} {a.Given} {a.When} {a.Then} {a.ExpectedErrorCode} {a.SourceEvidence}";
                if (a.CapabilityOrDecisionRef.Equals($"ExceptionPath:{exId}", StringComparison.OrdinalIgnoreCase)
                    || a.SourceEvidence.Contains(gap, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (isStdGap)
                {
                    return (aHay.Contains("標準化", StringComparison.Ordinal) || aHay.Contains("統一格式", StringComparison.Ordinal) || aHay.Contains("SchemaVersion", StringComparison.OrdinalIgnoreCase) || aHay.Contains("Unit", StringComparison.OrdinalIgnoreCase))
                        && (tokens.Any(t => aHay.Contains(t, StringComparison.OrdinalIgnoreCase)) || matchedOpNames.Any(n => aHay.Contains(n, StringComparison.OrdinalIgnoreCase)));
                }
                if (isRetryGap)
                {
                    var mentionsRetry = aHay.Contains("重試", StringComparison.Ordinal) || aHay.Contains("retry", StringComparison.OrdinalIgnoreCase) || aHay.Contains("中斷", StringComparison.Ordinal) || aHay.Contains("斷線", StringComparison.Ordinal);
                    return mentionsRetry && ((!string.IsNullOrWhiteSpace(a.ExpectedErrorCode) && matchedErrSet.Contains(a.ExpectedErrorCode.Trim()))
                        || matchedOpNames.Any(n => aHay.Contains(n, StringComparison.OrdinalIgnoreCase)));
                }
                if (!string.IsNullOrWhiteSpace(a.ExpectedErrorCode) && matchedErrSet.Contains(a.ExpectedErrorCode.Trim()))
                {
                    // Must match the failure/stuck/anomaly aspect of this gap (not a totally unrelated error like COM_CONNECTION_FAILED for rotation stuck)
                    if (isStuckGap && !Regex.IsMatch(aHay, @"(?:STUCK|TIMEOUT|POSITION|POS|MOTOR|CONTROL|ACTUAT|ROTAT|FAULT|卡住|定位|逾時|旋轉|移動|故障)", RegexOptions.IgnoreCase))
                        return false;
                    return true;
                }
                return false;
            }).ToArray();

            // 7. Strict Anti-Fake-Complete & Contradiction Audit
            var missingDeficits = new List<string>();
            if (matchedOps.Length == 0)
                missingDeficits.Add($"負責模組（{ownerDisplay}）缺少對應 OperationContract");

            var validMatchedErrors = matchedErrors.Where(e => !string.IsNullOrWhiteSpace(e.RecoveryAction) && e.RecoveryAction.Trim().Length >= 4 && e.RecoveryAction.Trim() is not ("無" or "None" or "N/A")).ToArray();
            if (isStdGap)
            {
                if (!hasStdModelContract)
                    missingDeficits.Add("結果資料模型缺少統一標準化欄位（來源工具識別、明確單位／SchemaVersion／有效狀態約束）");
                if (matchedAssertions.Length == 0)
                    missingDeficits.Add("缺少驗證多來源結果轉換為一致標準化結構與單位且引用有效模組方法之可執行 AcceptanceAssertion");
            }
            else
            {
                if (validMatchedErrors.Length == 0)
                    missingDeficits.Add("ErrorCodeCatalog 缺少與負責操作綁定且具備具體恢復策略之錯誤碼");
                if (isRetryGap && !matchedErrors.Any(e => e.Retryable || (e.RecoveryAction ?? "").Contains("重試", StringComparison.Ordinal) || (e.RecoveryAction ?? "").Contains("retry", StringComparison.OrdinalIgnoreCase)))
                    missingDeficits.Add("缺少可重試（Retryable=true）之中斷／斷線錯誤碼與受控重試上限策略");
                if (matchedAssertions.Length == 0)
                    missingDeficits.Add("缺少驗證此異常觸發錯誤碼、重試或安全狀態轉移之可執行 AcceptanceAssertion");

                var sentinelCheck = DetectSentinelRangeContradiction(bp, gap, matchedErrors, matchedAssertions);
                if (sentinelCheck.HasContradiction)
                    missingDeficits.Add(sentinelCheck.Detail);

                var stateCheck = DetectContinueVsAbortContradiction(bp, matchedErrors, gap);
                if (stateCheck.HasContradiction)
                    missingDeficits.Add(stateCheck.Detail);
            }

            var linkedOpLabels = matchedOps.Select(o => $"{o.OwnerModule}.{o.Name}").Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToArray();
            var linkedErrCodes = matchedErrors.Select(e => e.Code).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToArray();
            var linkedAsrtIds = matchedAssertions.Select(a => a.Id).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToArray();

            if (missingDeficits.Count > 0)
            {
                results.Add(new ExceptionPathResolution(
                    exId, gap, "AiTechnical", "TechnicalGapPending", "技術設計尚未完成",
                    ownerDisplay,
                    $"尚缺具體技術契約或存在契約矛盾：{string.Join("；", missingDeficits)}",
                    "系統將於按下一步時嘗試自動技術補正；若仍無法自動補足，請檢視技術契約缺口。",
                    linkedOpLabels, linkedErrCodes, linkedAsrtIds, modelStateEv.Distinct().ToArray(),
                    null,
                    BlocksProgression: true,
                    BlockingReason: string.Join("；", missingDeficits),
                    SourceTrace: trace));
                continue;
            }

            // 8. All concrete internal contracts + executable assertions verified!
            //    Check whether this item is backed by an ExternalAdapter + SharedInterface whose live hardware/protocol detail is pending.
            var primaryOwner = ownerMods[0];
            var ownerPorts = bp.SharedInterfaces.Where(si =>
                si.ConcreteAdapters.Any(ad => ownerSet.Contains(ad.Trim())) ||
                ownerMods.Any(om => (om.SharedInterface ?? "").Contains(si.InterfaceName, StringComparison.OrdinalIgnoreCase))).ToArray();
            var isExternalAdapterOwned = !isStdGap && ownerMods.Any(m => m.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase)) && ownerPorts.Length > 0;
            // Any non-standardization exception owned by an ExternalAdapter isolated behind a SharedInterface (Port)
            // represents an external device/tool integration boundary: core logic is verified via Port+Mock, while live hardware/protocol detail stays tracked as ExternalSpecPending.
            var hasPendingLiveDetail = isExternalAdapterOwned;

            if (hasPendingLiveDetail)
            {
                var portNames = string.Join("、", ownerPorts.Select(p => p.InterfaceName).Distinct(StringComparer.OrdinalIgnoreCase));
                var handling = $"已透過抽象介面 `{portNames}` 與 `{ownerDisplay}` 定義內部錯誤碼（{string.Join("、", linkedErrCodes)}）與 Mock 驗收斷言（{string.Join("、", linkedAsrtIds)}）；實體設備指令／協定細節留待實機整合時補齊。";
                var blockForFull = isFullIntegration;
                results.Add(new ExceptionPathResolution(
                    exId, gap, "ExternalSpec", "ExternalSpecPending", "外部實機規格待補",
                    ownerDisplay,
                    handling,
                    blockForFull
                        ? "目前選擇「完整實機整合」，請補齊外部設備實機協定／指令規格後再進入下一步。"
                        : "無須現在填寫實機協定（本版核心模擬開發不阻擋，已自動列管於規格書第 13 節）。",
                    linkedOpLabels, linkedErrCodes, linkedAsrtIds,
                    modelStateEv.Concat(ownerPorts.Select(p => $"Port:{p.InterfaceName}")).Distinct().ToArray(),
                    null,
                    BlocksProgression: blockForFull,
                    BlockingReason: blockForFull ? $"外部實機協定規格待補（{portNames}），無法滿足完整實機整合範圍。" : "",
                    SourceTrace: trace));
            }
            else
            {
                var hasExtSources = isStdGap && ownerMods.Any(m => m.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase));
                var handling = isStdGap
                    ? (hasExtSources
                        ? $"內部統一結果模型與標準化彙整契約已於 `{primaryOwner.Name}` 完成補齊（SchemaVersion、SourceTool、Unit、IsValid/ErrorCode，驗收斷言：{string.Join("、", linkedAsrtIds)}）；各外部工具之原始輸出格式解析細節已獨立列管於外部實機規格待補，與內部標準化契約互不衝突。"
                        : $"已於 `{ownerDisplay}` 與標準化結果模型定義統一欄位、單位與有效狀態約束，並建立可執行驗收斷言（{string.Join("、", linkedAsrtIds)}）。")
                    : $"已於 `{ownerDisplay}` 補齊具體錯誤契約（{string.Join("、", linkedErrCodes)}）與可執行驗收斷言（{string.Join("、", linkedAsrtIds)}），資料模型與狀態機一致無矛盾。";
                results.Add(new ExceptionPathResolution(
                    exId, gap, "AiTechnical", "AiResolved", "AI 已補齊",
                    ownerDisplay,
                    handling,
                    "無（AI 已補齊具體契約與可執行驗收，無需工程師撰寫程式規格）。",
                    linkedOpLabels, linkedErrCodes, linkedAsrtIds, modelStateEv.Distinct().ToArray(),
                    null,
                    BlocksProgression: false,
                    BlockingReason: "",
                    SourceTrace: trace));
            }
        }

        return results.ToArray();
    }

    private static void RemediateMissingOrExceptionPathsIncremental(
        AiDesignBlueprint snapshotBp,
        List<AiSuggestedModule> mods,
        List<AiSharedInterfaceContract> sharedIfs,
        List<AiDataModelSpec> models,
        List<AiStateLifecycleSpec> lifecycles,
        List<AiOperationContract> ops,
        List<AiErrorCodeSpec> errs,
        List<AiBusinessInvariantSpec> invariants,
        List<AiAcceptanceAssertionSpec> assertions,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions)
    {
        var rawPaths = (snapshotBp.Flowchart?.MissingOrExceptionPaths ?? [])
            .Select(x => (x ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (rawPaths.Length == 0) return;

        var activeNames = mods.Select(m => m.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        static string MakeSafeCodePrefix(string name)
        {
            var cleaned = Regex.Replace(name, @"[^A-Za-z0-9]+", "_").Trim('_').ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(cleaned)) return "OP";
            return cleaned.Length > 20 ? cleaned[..20] : cleaned;
        }

        for (var idx = 0; idx < rawPaths.Length; idx++)
        {
            var exId = $"EX-{idx + 1:D2}";
            var gap = rawPaths[idx];
            var trace = $"Flowchart.MissingOrExceptionPaths[{idx + 1}]";

            // Build current view to evaluate whether this specific item is ALREADY resolved (incremental: skip if already complete!)
            var curBp = snapshotBp with
            {
                SuggestedModules = mods.ToArray(),
                SharedInterfaces = sharedIfs.ToArray(),
                CoreDataModels = models.ToArray(),
                StateLifecycles = lifecycles.ToArray(),
                OperationContracts = ops.ToArray(),
                ErrorCodeCatalog = errs.ToArray(),
                BusinessInvariants = invariants.ToArray(),
                AcceptanceAssertions = assertions.ToArray()
            };
            var curRes = EvaluateExceptionPathResolutions(curBp, activeNames, confirmedDecisions, "CoreWithMockableExternals")
                .FirstOrDefault(r => r.Id == exId);
            if (curRes is null || curRes.StatusCode is "AiResolved" or "ExternalSpecPending" or "CoreBusinessPending")
                continue;

            var ownerMods = MatchOwnerModulesForExceptionGap(curBp, activeNames, gap);
            if (ownerMods.Count == 0) continue; // NEVER fabricate missing modules!

            var ownerSet = ownerMods.Select(m => m.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var primaryOwner = ownerMods[0];
            var tokens = ExtractExceptionDomainTokens(gap);
            var isStdGap = IsStandardizationGap(gap);
            var isRetryGap = IsRetryRequiredGap(gap);
            var isStuckGap = IsStuckOrTimeoutGap(gap);

            var primaryOwnerOps = ops.Where(o => o.OwnerModule.Equals(primaryOwner.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            var ownerOps = primaryOwnerOps.Count > 0
                ? primaryOwnerOps
                : ops.Where(o => ownerSet.Contains(o.OwnerModule.Trim())).ToList();
            if (ownerOps.Count == 0) continue; // Do not fabricate operations from scratch if module has none

            var targetOp = ownerOps.FirstOrDefault(o =>
            {
                var oHay = $"{o.OwnerModule} {o.Name} {string.Join(" ", o.ErrorCodes)}";
                if (isStdGap) return Regex.IsMatch(o.Name, @"(?:Report|Record|Export|Normaliz|Format|Generate)", RegexOptions.IgnoreCase);
                if (isStuckGap && Regex.IsMatch(o.Name, @"(?:Angle|Rotate|Move|Position|Control|Set)", RegexOptions.IgnoreCase)) return true;
                return tokens.Any(t => oHay.Contains(t, StringComparison.OrdinalIgnoreCase));
            }) ?? ownerOps[0];

            // --- INCREMENTAL FIX A: Result Standardization / Unified Format ---
            if (isStdGap)
            {
                var resIdx = models.FindIndex(dm => Regex.IsMatch(dm.EntityName, @"(?:Result|Record|Report|Measurement|Output)", RegexOptions.IgnoreCase));
                if (resIdx >= 0)
                {
                    var rm = models[resIdx];
                    var kf = rm.KeyFields ?? "";
                    var vc = rm.ValidationAndConstraints ?? "";
                    var additions = new List<string>();
                    if (!Regex.IsMatch(kf, @"\b(?:Tool|Source|SourceTool|Adapter|Provider)\b", RegexOptions.IgnoreCase))
                        additions.Add("SourceTool: string");
                    if (!Regex.IsMatch(kf, @"\bUnit\b", RegexOptions.IgnoreCase))
                        additions.Add("Unit: string");
                    if (!Regex.IsMatch(kf, @"\b(?:Status|IsValid)\b", RegexOptions.IgnoreCase))
                        additions.Add("IsValid: bool, ErrorCode: string?");
                    if (!Regex.IsMatch(kf, @"\bSchemaVersion\b", RegexOptions.IgnoreCase))
                        additions.Add("SchemaVersion: string");
                    if (additions.Count > 0)
                        kf = string.IsNullOrWhiteSpace(kf) ? string.Join(", ", additions) : $"{kf.TrimEnd(';', ',', ' ')}, {string.Join(", ", additions)}";
                    if (!vc.Contains("標準化", StringComparison.Ordinal))
                        vc = $"{vc.TrimEnd('；', ';', '。')}；所有來源模組之原始輸出須先標準化為統一單位（Unit）與 SchemaVersion 結構，異常項目須標記 IsValid=false 與 ErrorCode，不得混入有效統計。";
                    models[resIdx] = rm with { KeyFields = kf, ValidationAndConstraints = vc };
                }

                var stdInvText = $"所有不同來源模組輸出皆須透過 {primaryOwner.Name} 映射為統一標準化結果模型（含來源識別、明確單位 Unit、SchemaVersion 與 IsValid/ErrorCode 狀態欄位），確保報表與統計格式一致。";
                if (!invariants.Any(iv => iv.RuleStatement.Contains("標準化結果模型", StringComparison.Ordinal)))
                    invariants.Add(new AiBusinessInvariantSpec($"inv_ex_{idx + 1:D2}", stdInvText, primaryOwner.Name, "無需額外鎖定（唯讀映射與序列化）", false, trace));

                var asrtId = $"ac_ex_{idx + 1:D2}";
                var existingStdAsrtIdx = assertions.FindIndex(a => a.CapabilityOrDecisionRef.Equals($"ExceptionPath:{exId}", StringComparison.OrdinalIgnoreCase));
                var stdWhen = $"呼叫 {targetOp.OwnerModule}.{targetOp.Name}（回傳型別 `{targetOp.ReturnType}`）執行多來源結果標準化與彙整輸出";
                var stdThen = "輸出結果完全符合統一結果模型之 SchemaVersion、SourceTool、Unit 與 IsValid/ErrorCode 欄位契約，且不同來源之數值單位與欄位結構一致";
                if (existingStdAsrtIdx < 0)
                {
                    assertions.Add(new AiAcceptanceAssertionSpec(
                        asrtId,
                        $"ExceptionPath:{exId}",
                        $"多個外部來源模組回傳各自原始格式數據（對應缺口：{gap}）",
                        stdWhen,
                        stdThen,
                        "",
                        trace));
                }
                else if (FindInvalidModuleOperationRef(assertions[existingStdAsrtIdx], curBp, activeNames).HasInvalidRef)
                {
                    assertions[existingStdAsrtIdx] = assertions[existingStdAsrtIdx] with { When = stdWhen, Then = stdThen };
                }
                continue;
            }

            // --- INCREMENTAL FIX B: Reconcile Sentinel-vs-Range & Continue-vs-Abort Contradictions ---
            var targetOpErrs = errs.Where(e => targetOp.ErrorCodes.Contains(e.Code, StringComparer.OrdinalIgnoreCase)).ToArray();
            var targetOpAsrts = assertions.Where(a => !string.IsNullOrWhiteSpace(a.ExpectedErrorCode) && targetOp.ErrorCodes.Contains(a.ExpectedErrorCode, StringComparer.OrdinalIgnoreCase)).ToArray();
            var sentinelCheck = DetectSentinelRangeContradiction(curBp, gap, targetOpErrs, targetOpAsrts);
            if (sentinelCheck.HasContradiction)
            {
                var dmIdx = models.FindIndex(dm => dm.EntityName.Equals(sentinelCheck.EntityName, StringComparison.OrdinalIgnoreCase));
                if (dmIdx >= 0)
                {
                    var dm = models[dmIdx];
                    var fn = sentinelCheck.FieldName;
                    var kf = Regex.Replace(dm.KeyFields ?? "", $@"\b({Regex.Escape(fn)})\s*:\s*([A-Za-z0-9_]+)(?!\?)", "$1: $2?", RegexOptions.IgnoreCase);
                    if (!kf.Contains($"{fn}Valid", StringComparison.OrdinalIgnoreCase))
                        kf = $"{kf.TrimEnd(',', ';', ' ')}, {fn}Valid: bool, {fn}ErrorCode: string?";
                    var vc = dm.ValidationAndConstraints ?? "";
                    if (!vc.Contains("null", StringComparison.OrdinalIgnoreCase))
                        vc = $"{vc.TrimEnd('；', ';', '。')}；有效數值須位於 [{sentinelCheck.MinVal}, {sentinelCheck.MaxVal}]，讀取失敗或異常時 {fn} 須設為 null 並標記 {fn}Valid=false 與 {fn}ErrorCode（禁止將超界哨兵值 {sentinelCheck.SentinelValue} 寫入有效數值欄位）。";
                    models[dmIdx] = dm with { KeyFields = kf, ValidationAndConstraints = vc };
                }
                for (var ei = 0; ei < errs.Count; ei++)
                {
                    if (!targetOp.ErrorCodes.Contains(errs[ei].Code, StringComparer.OrdinalIgnoreCase)) continue;
                    var ec = errs[ei];
                    if ((ec.RecoveryAction ?? "").Contains(sentinelCheck.SentinelValue.ToString("0"), StringComparison.Ordinal))
                    {
                        errs[ei] = ec with
                        {
                            RecoveryAction = $"將 {sentinelCheck.FieldName} 設為 null、標記 {sentinelCheck.FieldName}Valid=false 並記錄錯誤碼 `{ec.Code}`（禁止以超界數值 {sentinelCheck.SentinelValue} 違反模型範圍約束）；單點異常記錄後依策略續跑下一點位，連續不可恢復錯誤時再轉入 FAILED。"
                        };
                    }
                }
                for (var ai = 0; ai < assertions.Count; ai++)
                {
                    if (string.IsNullOrWhiteSpace(assertions[ai].ExpectedErrorCode) || !targetOp.ErrorCodes.Contains(assertions[ai].ExpectedErrorCode, StringComparer.OrdinalIgnoreCase)) continue;
                    var a = assertions[ai];
                    if (a.Then.Contains(sentinelCheck.SentinelValue.ToString("0"), StringComparison.Ordinal))
                    {
                        assertions[ai] = a with
                        {
                            Then = $"回傳結構化錯誤 `{a.ExpectedErrorCode}`，將 {sentinelCheck.FieldName} 設為 null（{sentinelCheck.FieldName}Valid=false），不得將超界哨兵值 {sentinelCheck.SentinelValue} 寫入有效統計欄位",
                            SourceEvidence = $"{a.SourceEvidence}｜已消弭模型範圍與哨兵值矛盾（{trace}）"
                        };
                    }
                }
            }

            // Reconcile Continue vs Abort StateLifecycle contradiction cleanly (check both pre-remediation and refreshed error actions)
            var refreshedErrs = errs.Where(e => targetOp.ErrorCodes.Contains(e.Code, StringComparer.OrdinalIgnoreCase)).ToArray();
            var stateContradiction = DetectContinueVsAbortContradiction(curBp, targetOpErrs, gap);
            if (!stateContradiction.HasContradiction)
                stateContradiction = DetectContinueVsAbortContradiction(curBp, refreshedErrs, gap);
            if (stateContradiction.HasContradiction)
            {
                ReconcileContinueVsAbortStateLifecycles(lifecycles, errs, assertions, ops, trace);
            }

            // --- INCREMENTAL FIX C: Ensure concrete ErrorCode (and Retryable=true when gap specifies retry) + Executable Assertion ---
            string? boundErrCode = null;
            if (isRetryGap)
            {
                var existingRetryErr = errs.FirstOrDefault(e =>
                    targetOp.ErrorCodes.Contains(e.Code, StringComparer.OrdinalIgnoreCase) &&
                    (e.Retryable || (e.RecoveryAction ?? "").Contains("重試", StringComparison.Ordinal)));
                if (existingRetryErr is not null)
                {
                    boundErrCode = existingRetryErr.Code;
                }
                else
                {
                    boundErrCode = $"{MakeSafeCodePrefix(primaryOwner.Name)}_INTERRUPTED_RETRY_EXHAUSTED";
                    if (!errs.Any(e => e.Code.Equals(boundErrCode, StringComparison.OrdinalIgnoreCase)))
                    {
                        var extNote = primaryOwner.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase)
                            ? "（核心重試邏輯透過抽象介面與 Mock 驗證；實機中斷訊號細節留待實機整合補齊）" : "";
                        errs.Add(new AiErrorCodeSpec(
                            boundErrCode,
                            $"執行中斷或連線中斷且受控重試耗盡（對應：{gap}）",
                            primaryOwner.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) ? "ExternalTool" : "System",
                            true,
                            $"中斷時執行受控重試（最多 3 次並記錄每次重試日誌）；若仍失敗則回傳結構化錯誤 `{boundErrCode}` 並安全收尾{extNote}",
                            $"AI 增量技術契約補正（{trace}）"));
                    }
                    var opIdx = ops.FindIndex(o => o.Id == targetOp.Id);
                    if (opIdx >= 0 && !ops[opIdx].ErrorCodes.Contains(boundErrCode, StringComparer.OrdinalIgnoreCase))
                    {
                        ops[opIdx] = ops[opIdx] with { ErrorCodes = [.. ops[opIdx].ErrorCodes, boundErrCode] };
                        targetOp = ops[opIdx];
                    }
                }
            }
            else
            {
                var existingErr = errs.FirstOrDefault(e =>
                    targetOp.ErrorCodes.Contains(e.Code, StringComparer.OrdinalIgnoreCase) &&
                    (!isStuckGap || Regex.IsMatch($"{e.Code} {e.Meaning} {e.RecoveryAction}", @"(?:ANGLE|STUCK|TIMEOUT|ROTAT|POSITION|CONTROL|卡住|定位|旋轉|逾時)", RegexOptions.IgnoreCase)));
                if (existingErr is not null)
                {
                    boundErrCode = existingErr.Code;
                }
                else
                {
                    boundErrCode = $"{MakeSafeCodePrefix(primaryOwner.Name)}_{(isStuckGap ? "OPERATION_TIMEOUT_OR_STUCK" : "EXECUTION_FAULT")}";
                    if (!errs.Any(e => e.Code.Equals(boundErrCode, StringComparison.OrdinalIgnoreCase)))
                    {
                        var extNote = primaryOwner.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase)
                            ? "（核心逾時／異常處理透過抽象介面與 Mock 驗證；實機設備回應細節留待實機整合補齊）" : "";
                        errs.Add(new AiErrorCodeSpec(
                            boundErrCode,
                            $"操作異常或未於時限內完成（對應：{gap}）",
                            primaryOwner.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) ? "ExternalTool" : "System",
                            isStuckGap,
                            $"偵測異常或逾時後記錄結構化錯誤 `{boundErrCode}`，安全停止當前步驟並維持一致狀態{extNote}",
                            $"AI 增量技術契約補正（{trace}）"));
                    }
                    var opIdx = ops.FindIndex(o => o.Id == targetOp.Id);
                    if (opIdx >= 0 && !ops[opIdx].ErrorCodes.Contains(boundErrCode, StringComparer.OrdinalIgnoreCase))
                    {
                        ops[opIdx] = ops[opIdx] with { ErrorCodes = [.. ops[opIdx].ErrorCodes, boundErrCode] };
                        targetOp = ops[opIdx];
                    }
                }
            }

            // Ensure an executable AcceptanceAssertion exists specifically for this exception path
            var hasAsrtForErr = assertions.Any(a =>
                a.CapabilityOrDecisionRef.Equals($"ExceptionPath:{exId}", StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(boundErrCode) && a.ExpectedErrorCode.Equals(boundErrCode, StringComparison.OrdinalIgnoreCase)));
            if (!hasAsrtForErr && !string.IsNullOrWhiteSpace(boundErrCode))
            {
                var asrtId = $"ac_ex_{idx + 1:D2}";
                var thenDesc = isRetryGap
                    ? $"系統自動執行受控重試（最多 3 次）；重試成功時恢復流程，重試耗盡時回傳結構化錯誤 `{boundErrCode}` 且不遺失已完成數據"
                    : $"系統於異常／逾時後回傳結構化錯誤 `{boundErrCode}`，記錄異常來源與狀態，不進入不一致狀態";
                assertions.Add(new AiAcceptanceAssertionSpec(
                    asrtId,
                    $"ExceptionPath:{exId}",
                    $"模擬觸發流程圖異常情境：{gap}",
                    $"呼叫 {targetOp.OwnerModule}.{targetOp.Name} 並注入對應之異常／中斷條件",
                    thenDesc,
                    boundErrCode,
                    trace));
            }
        }
    }

}
