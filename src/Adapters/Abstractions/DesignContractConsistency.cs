using System.Text.RegularExpressions;

namespace AI.SQG.Adapters.Abstractions;

// Minimal, verifiable structured development contracts (optional for small simple cases).
public sealed record AiFieldSpec(
    string Name,
    string Type,
    bool Required = true,
    string Constraints = "");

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
    string[] CapabilityIds);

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

public sealed record ContractModuleRef(
    string Name,
    string ModuleRole,
    string SharedInterface,
    string Dependencies,
    string InterfaceContract);

// Pure deterministic cross-section contract consistency validator (100% domain-agnostic).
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
            && !hasExternalCap;
    }

    public static AiContractConsistencyFinding[] Validate(
        AiDesignBlueprint bp,
        IReadOnlyList<ContractModuleRef>? activeModules = null,
        IReadOnlyList<(string Key, string QuestionText, string Answer)>? confirmedDecisions = null)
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

        var isSmall = IsSmallSimpleCase(bp, modules);

        // Build known type registry: CoreDataModels + DtoContracts + StateLifecycles + inline Enum names
        var dataModelNames = new HashSet<string>(bp.CoreDataModels.Select(m => m.EntityName.Trim()), StringComparer.OrdinalIgnoreCase);
        var dtoByName = new Dictionary<string, AiDtoContract>(StringComparer.OrdinalIgnoreCase);
        foreach (var dto in bp.DtoContracts)
        {
            if (string.IsNullOrWhiteSpace(dto.Name)) continue;
            dtoByName[dto.Name.Trim()] = dto;
        }
        var knownTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in dataModelNames) knownTypes.Add(n);
        foreach (var n in dtoByName.Keys) knownTypes.Add(n);
        foreach (var sl in bp.StateLifecycles) knownTypes.Add(sl.EntityName.Trim());
        // Extract inline enum names from CoreDataModels / DtoContracts / SharedInterfaces (e.g., PowerStatus, TicketStatus, UserRole)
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
        // CHECK 2: DTO definitions (empty fields) & CoreDataModels dangling entity references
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
            // Parse relationship prose like "1:N 與 MaintenanceTicket, N:1 與 User"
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
        // CHECK 3: OperationContracts vs DTOs / ErrorCodes / OwnerModules / RBAC ActorContext
        // ---------------------------------------------------------------------
        var hasRbacModel = bp.CoreDataModels.Any(m => m.KeyFields.Contains("Role", StringComparison.OrdinalIgnoreCase)) ||
                           bp.SecurityPermissionsAndErrors.Contains("RBAC", StringComparison.OrdinalIgnoreCase) ||
                           bp.SecurityPermissionsAndErrors.Contains("角色", StringComparison.Ordinal);

        // Also detect DTO names mentioned in module/sharedInterface text signatures when OperationContracts wasn't populated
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

            // Verify all custom parameter & return types resolve to known DTO/Entity/Enum types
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

            // Verify referenced error codes exist in ErrorCodeCatalog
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

            // Verify RBAC actor/role context on non-adapter application operations when RBAC exists
            var isExternalAdapterOp = adapterNames.Contains(op.OwnerModule) || sharedIfNames.Contains(op.OwnerModule);
            if (hasRbacModel && !isExternalAdapterOp && string.IsNullOrWhiteSpace(op.ActorOrRole) &&
                !op.Parameters.Any(p => p.Name.Contains("actor", StringComparison.OrdinalIgnoreCase) ||
                                        p.Name.Contains("user", StringComparison.OrdinalIgnoreCase) ||
                                        p.Name.Contains("role", StringComparison.OrdinalIgnoreCase) ||
                                        p.Name.Contains("caller", StringComparison.OrdinalIgnoreCase) ||
                                        p.Type.Contains("Actor", StringComparison.OrdinalIgnoreCase)))
            {
                Add("SignatureDtoMismatch", "MissingContract", "Medium",
                    loc, op.SourceEvidence,
                    $"系統已啟用 RBAC 權限控制，但操作「{op.OwnerModule}.{op.Name}」未指定允許角色（actorOrRole）或操作者上下文參數。",
                    $"於操作契約明確標註 actorOrRole 或加入操作者身分上下文參數（如 ActorContext）。",
                    isBlocking: false);
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 4: StateLifecycles — undefined states, dead-end non-terminal states, rollback transition conflicts
        // ---------------------------------------------------------------------
        foreach (var sl in bp.StateLifecycles)
        {
            var declaredStates = new HashSet<string>(sl.States.Select(s => s.Trim()).Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
            var transitions = new List<(string From, string To, bool IsRollback)>();
            foreach (var t in sl.Transitions)
            {
                if (!string.IsNullOrWhiteSpace(t.FromState) && !string.IsNullOrWhiteSpace(t.ToState))
                    transitions.Add((t.FromState.Trim(), t.ToState.Trim(), t.IsRollback));
            }
            foreach (var raw in sl.AllowedTransitions)
            {
                foreach (Match tm in Regex.Matches(raw ?? "", @"([A-Za-z][A-Za-z0-9_]*)\s*(?:->|→)\s*([A-Za-z][A-Za-z0-9_]*)"))
                    transitions.Add((tm.Groups[1].Value.Trim(), tm.Groups[2].Value.Trim(), false));
            }

            // 4a. Undefined state referenced in transition
            foreach (var (from, to, _) in transitions)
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

            // 4b. Rollback target cited in ErrorOrFallbackStates MUST have a matching rollback transition in AllowedTransitions/Transitions!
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
                            $"於「{sl.EntityName}」的 transitions／allowedTransitions 明確補齊失敗回退轉換（例如 <InProgress/ConfirmedState> -> {targetState}，標記 isRollback=true）。",
                            isBlocking: true);
                    }
                }
            }

            // 4c. Non-terminal intermediate/abnormal states with zero outgoing transitions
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
        // CHECK 5: Rolling time-window invariants require a timestamped historical record entity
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
        // CHECK 6: Concurrency protection vs time-overlap & actor-scoped business invariants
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

        // Check actor-scoped invariant contradicted by global non-actor-scoped lock wording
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
                    "第 7 節並發規則寫成「防止同一時段同類型重複」，漏掉「同一使用者／操作者」作用域限制，與 PerActorAndCategory 業務不變條件矛盾（將錯誤阻擋不同使用者同時使用同類型不同資源）。",
                    "明確區分兩條獨立並發保護：(1) 同一資源實體同一時段不可重疊；(2) 同一操作者於同一時段同分類最多佔用上限。",
                    isBlocking: true);
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 7: External operation idempotency key collision across distinct mutating actions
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

        // Also detect bare single-ID idempotency key in SecurityPermissionsAndErrors when multiple external actions exist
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
                    $"第 7 節將所有外部介面冪等鍵籠統設為單一裸識別碼「{bareKey}」，但同一共用介面包含多個不同狀態變更操作（如開啟／關閉或建立／取消），將導致不同操作間冪等鍵碰撞。",
                    $"改為操作作用域複合冪等鍵（如 `{{{bareKey}}}:<operation>`），避免不同外部操作互相覆蓋或誤判重複。",
                    isBlocking: true);
            }
        }

        // ---------------------------------------------------------------------
        // CHECK 8: Cross-section external verification & failure compensation contradictions
        // ---------------------------------------------------------------------
        var openRisksText = string.Join(" ", bp.OpenQuestionsAndRisks);
        foreach (var si in bp.SharedInterfaces)
        {
            var claimsNoneUnverified = si.UnverifiedCapabilities.Length == 0 ||
                si.UnverifiedCapabilities.All(u => string.IsNullOrWhiteSpace(u) || u.Trim() is "無" or "None" or "N/A");
            if (claimsNoneUnverified && !string.IsNullOrWhiteSpace(openRisksText))
            {
                // Extract non-generic words from BusinessPurpose to check if OpenQuestionsAndRisks flags it as unverified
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

        // ---------------------------------------------------------------------
        // CHECK 9: Core capabilities & confirmed decisions must have operation contracts and acceptance assertions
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

                foreach (var a in bp.AcceptanceAssertions.Where(x => !string.IsNullOrWhiteSpace(x.ExpectedErrorCode)))
                {
                    var ec = a.ExpectedErrorCode.Trim();
                    if (ec is not ("NONE" or "無" or "N/A" or "-") && errorCodesDefined.Count > 0 && !errorCodesDefined.Contains(ec))
                    {
                        Add("MissingErrorCodeDefinition", "MissingContract", "Medium",
                            $"AcceptanceAssertion:{a.Id} (ErrorCode:{ec})",
                            a.SourceEvidence,
                            $"驗收斷言「{a.Id}」預期錯誤碼「{ec}」，但 errorCodeCatalog 中尚未定義該錯誤碼。",
                            $"於 errorCodeCatalog 補齊錯誤碼「{ec}」的定義。",
                            isBlocking: false);
                    }
                }
            }
        }

        // Verify confirmed business decisions have acceptance assertion coverage
        if (!isSmall && confirmedDecisions is { Count: > 0 })
        {
            var allAssertionsText = string.Join("\n",
                bp.AcceptanceAssertions.Select(a => $"{a.CapabilityOrDecisionRef} {a.Given} {a.When} {a.Then}")
                  .Concat(bp.AcceptanceTests));
            foreach (var (key, qText, ans) in confirmedDecisions)
            {
                if (string.IsNullOrWhiteSpace(ans)) continue;
                var keyToken = key.StartsWith("ai:", StringComparison.OrdinalIgnoreCase) ? key[3..] : key;
                var decisionTokens = ExtractDecisionKeywords($"{ans} {keyToken}");
                var normAssert = allAssertionsText.Replace(" ", "");
                var covered = !string.IsNullOrWhiteSpace(normAssert) &&
                              (normAssert.Contains(key, StringComparison.OrdinalIgnoreCase) ||
                               normAssert.Contains(keyToken, StringComparison.OrdinalIgnoreCase) ||
                               decisionTokens.Count(t => normAssert.Contains(t, StringComparison.OrdinalIgnoreCase)) >= Math.Min(2, Math.Max(1, decisionTokens.Count)));
                if (!covered)
                {
                    Add("MissingCapabilityContractOrAssertion", "MissingContract", "High",
                        $"ConfirmedDecision:{key}",
                        $"已確認決策 {key}（{qText}）",
                        $"已確認的關鍵業務決策「{key}」在驗收斷言／驗收測試中完全沒有對應的驗證案例。",
                        $"於 acceptanceAssertions 新增驗證「{key}」具體規則與邊界條件的 Given/When/Then 驗收斷言。",
                        isBlocking: true);
                }
            }
        }

        return findings.ToArray();
    }

    private static IEnumerable<string> ExtractCustomTypeNames(string? typeExpr)
    {
        if (string.IsNullOrWhiteSpace(typeExpr)) yield break;
        foreach (Match m in Regex.Matches(typeExpr, @"\b([A-Z][A-Za-z0-9_]{2,})\b"))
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
        string[] genericSkip = ["系統應該", "如何處理", "原本已排定", "如果使用者", "未決事項", "尚未決定", "自動取消", "預約開始", "預約結束", "通知使用者", "人工確認"];
        foreach (Match m in Regex.Matches(text, @"[\u4e00-\u9fff]{2,4}"))
        {
            var w = m.Value;
            if (w.Length >= 2 && !genericSkip.Any(g => g.Contains(w, StringComparison.Ordinal)))
                set.Add(w);
        }
        return set.Take(12).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
