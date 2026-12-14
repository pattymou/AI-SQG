using System.Collections.Immutable;
using AI.SQG.SharedKernel;

namespace AI.SQG.Adapters.Abstractions;

public enum AiAnalysisTask { Design, CodeReview, DesignQualityGate }
public enum AiInputKind { Requirement, DocumentText, Image, DesignBasis, SourceCode, CatalogCoverage }

// Controlled local references, never a client-supplied URL or permission to send data.
public sealed record AiInputReference(ProjectId Project,Guid Id,AiInputKind Kind,ArtifactLocation Location,
    string ContentDigest,string MediaType,string ReadStatus);
public sealed class AiAnalysisRequest
{
    public string SchemaVersion=>"ai-analysis-request/1.0";
    public Guid CorrelationId{get;}
    public ProjectId Project{get;}
    public AiAnalysisTask Task{get;}
    public ReviewScope? Scope{get;}
    public ImmutableArray<AiInputReference> Inputs{get;}
    public string InputDigest{get;}
    public AiAnalysisRequest(Guid correlation,ProjectId project,AiAnalysisTask task,
        IEnumerable<AiInputReference> inputs,ReviewScope? scope=null)
    {
        CorrelationId=Contract.Id(correlation);Project=Contract.Project(project);Task=Contract.Defined(task);Scope=scope;
        Inputs=inputs.ToImmutableArray();
        if(Inputs.IsEmpty || Inputs.Select(x=>x.Id).Distinct().Count()!=Inputs.Length)throw new ArgumentException("Distinct controlled inputs required.");
        foreach(var input in Inputs){
            if(input.Project!=project)throw new UnauthorizedAccessException("Cross-project inputs require a separately authorized catalog snapshot, not foreign raw artifacts.");
            Contract.Id(input.Id);Contract.Defined(input.Kind);Contract.Digest(input.ContentDigest);Contract.Text(input.MediaType);Contract.Text(input.ReadStatus);ArgumentNullException.ThrowIfNull(input.Location);
        }
        if(scope is not null && scope.ProjectId!=project)throw new UnauthorizedAccessException("Wrong scope project.");
        if(task is AiAnalysisTask.Design or AiAnalysisTask.DesignQualityGate && !Inputs.Any(x=>x.Kind==AiInputKind.Requirement))throw new ArgumentException("Design needs a requirement input.");
        if(task==AiAnalysisTask.CodeReview){
            if(scope is null)throw new ArgumentException("Code review needs a frozen design and source scope.");scope.RequireCode();
            if(!Inputs.Any(x=>x.Kind==AiInputKind.DesignBasis)||!Inputs.Any(x=>x.Kind==AiInputKind.SourceCode))throw new ArgumentException("Exact design and code evidence required.");
        }
        InputDigest=Contract.Hash(new[]{SchemaVersion,project.Value.ToString(),task.ToString(),scope?.Digest??""}
            .Concat(Inputs.OrderBy(x=>x.Id).Select(x=>Contract.Hash(x.Id.ToString(),x.Kind.ToString(),x.Location.StoreId,x.Location.ObjectKey,x.ContentDigest,x.MediaType,x.ReadStatus))).ToArray());
    }
}
public sealed record AiAvailability(bool Available,bool IsRealModel,string[] MissingConfiguration)
{
    public string? Provider {get;init;}
    public string? TextModel {get;init;}
    public string? VisionModel {get;init;}
    public string? CodeModel {get;init;}
    public bool LocalOnly {get;init;}
}
public interface IAiAnalysis
{
    AiAvailability Availability{get;}
    Task<AdapterResult> AnalyzeAsync(AiAnalysisRequest request,CancellationToken cancellationToken);
}

// Structured design blueprint produced by local DGX AI (proposal only; never auto-approved).
public sealed record AiFlowchartAnalysis(
    bool HasVisualInput,
    string VisualStatus,
    string[] Nodes,
    string[] ExecutionSequence,
    string[] DecisionBranches,
    string[] InputsAndOutputs,
    string[] ExternalInteractions,
    string[] MissingOrExceptionPaths,
    string[] SimplificationOpportunities,
    string[] UnclearItems)
{
    public string[] RecoveryAndLoopPaths {get;init;}=[];
}

public sealed record AiRequiredCapability(
    string Id,
    string Name,
    string SourceEvidence,
    bool IsCore,
    string InputsAndOutputs,
    string ExternalDependency,
    string ErrorAndRecoveryBehavior,
    string AcceptanceCriteria,
    bool HasUnresolvedBusinessRule);

public sealed record AiSharedInterfaceContract(
    string InterfaceName,
    string BusinessPurpose,
    string ContractOperations,
    string[] ConcreteAdapters,
    string ReplaceabilityBoundary,
    string[] UnverifiedCapabilities);

public sealed record AiDataModelSpec(
    string EntityName,
    string KeyFields,
    string Relationships,
    string ValidationAndConstraints)
{
    public string Id {get;init;}="";
    public string[] ReferencedEntities {get;init;}=[];
    public string SourceEvidence {get;init;}="";
}

public sealed record AiStateLifecycleSpec(
    string EntityName,
    string[] States,
    string[] AllowedTransitions,
    string ErrorOrFallbackStates)
{
    public string Id {get;init;}="";
    public AiStateTransition[] Transitions {get;init;}=[];
    public string SourceEvidence {get;init;}="";
}

public sealed record AiCapabilityModuleMapping(
    string CapabilityId,
    string CapabilityName,
    string PrimaryModule,
    string[] CollaboratingModules,
    string InterfaceContract,
    string AcceptanceTest,
    string CoverageStatus,
    string? RemediationProposal = null);

public sealed record AiSuggestedModule(
    string Name,
    string Responsibility,
    string InterfaceContract,
    string Dependencies,
    string SplitRationale,
    string ReuseAssessment,
    string Classification)
{
    public string ModuleRole {get;init;}="";
    public string SharedInterface {get;init;}="";
    public string Replaceability {get;init;}="";
    public string[] CoveredCapabilities {get;init;}=[];
    public string ExternalTechnology {get;init;}="";
}

public sealed record AiKnownFact(
    string Topic,
    string Fact,
    string SourceReference);

public sealed record AiResolvedTechnicalItem(
    string Topic,
    string Explanation,
    string AppliedApproach,
    string SourceReference);

public sealed record AiRecommendedDesignOption(
    string Topic,
    string RecommendedOption,
    string[] Alternatives,
    string Rationale,
    string[] BusinessAssumptions);

public sealed record AiUnresolvedRiskItem(
    string Topic,
    string ImpactAnalysis,
    bool EscalatedToUserDecision,
    string SourceReference);

public sealed record AiClarifyingQuestion(
    string Id,
    string Question,
    string WhyNeeded,
    string SourceReference,
    string? SuggestedPlaceholder = null)
{
    public string Category {get;init;}="UserDecisionRequired";
    public string[] Options {get;init;}=[];
    public string? AiSuggestedOption {get;init;}
    public bool BlocksConfirmation {get;init;}=true;
}

public sealed record AiDesignBlueprint(
    string RequirementSummary,
    string UserScenarios,
    AiFlowchartAnalysis Flowchart,
    string ProposedWorkflowAndSimplification,
    string SystemArchitectureAndDataFlow,
    AiSuggestedModule[] SuggestedModules,
    string ReuseAndModularityAssessment,
    string SecurityPermissionsAndErrors,
    string[] DevelopmentTasks,
    string[] AcceptanceTests,
    string[] OpenQuestionsAndRisks)
{
    public AiClarifyingQuestion[] ClarifyingQuestions {get;init;}=[];
    public AiKnownFact[] KnownFacts {get;init;}=[];
    public AiResolvedTechnicalItem[] ResolvedTechnicalItems {get;init;}=[];
    public AiRecommendedDesignOption[] RecommendedDesigns {get;init;}=[];
    public AiUnresolvedRiskItem[] UnresolvedItems {get;init;}=[];
    public string QuestionDecisionSummary {get;init;}="";
    public AiRequiredCapability[] RequiredCapabilities {get;init;}=[];
    public AiSharedInterfaceContract[] SharedInterfaces {get;init;}=[];
    public AiCapabilityModuleMapping[] CapabilityMappings {get;init;}=[];
    public string[] NonGoals {get;init;}=[];
    public AiDataModelSpec[] CoreDataModels {get;init;}=[];
    public AiStateLifecycleSpec[] StateLifecycles {get;init;}=[];
    public AiDtoContract[] DtoContracts {get;init;}=[];
    public AiOperationContract[] OperationContracts {get;init;}=[];
    public AiErrorCodeSpec[] ErrorCodeCatalog {get;init;}=[];
    public AiBusinessInvariantSpec[] BusinessInvariants {get;init;}=[];
    public AiAcceptanceAssertionSpec[] AcceptanceAssertions {get;init;}=[];
    public AiRequiredAtomicOperation[] RequiredAtomicOperations {get;init;}=[];
    public AiEnumContract[] EnumContracts {get;init;}=[];
    public AiContractConsistencyFinding[] ContractFindings {get;init;}=[];
    public AiContractRepairRecord[] ContractRepairHistory {get;init;}=[];
    public AiSourceRequirementItem[] SourceRequirements {get;init;}=[];
    public AiRequiredAtomicOperation[] Stage1AtomicOperations {get;init;}=[];
    public AiContractCoverageSummary? ContractCoverage {get;init;}
    public string ArchitectureAnalysisMode {get;init;}="SinglePass";
}

public sealed record AiModuleOverlapFinding(
    string Severity,
    string[] InvolvedModules,
    string OverlapType,
    string Reason,
    string EvidenceSource,
    string SuggestedAction);

public sealed record AiModuleMergeSuggestion(
    string[] SourceModules,
    string TargetModuleName,
    string PrimaryResponsibility,
    string Reason);

public sealed record AiModuleSplitSuggestion(
    string SourceModule,
    string[] TargetModules,
    string Reason);

public sealed record AiNormalizedModuleSpec(
    string Name,
    string UniqueResponsibility,
    string InterfaceContract,
    string Dependencies,
    string SplitRationale,
    string ReuseVerificationStatus,
    string Classification)
{
    public string ModuleRole {get;init;}="";
    public string SharedInterface {get;init;}="";
    public string Replaceability {get;init;}="";
    public string[] CoveredCapabilities {get;init;}=[];
}

public sealed record AiArchitectureDimensionCheck(
    string Dimension,
    string Status,
    string Summary,
    string EvidenceSource,
    string? SuggestedFix = null);

public sealed record AiModuleHandoffMapping(
    string SourceModuleName,
    string Disposition,
    string[] TargetModules,
    string CoveredResponsibilities,
    string Reason);

public sealed record AiCapabilityCoverageFinding(
    string CapabilityName,
    string SourceEvidence,
    string CoverageStatus,
    string[] CoveredByModules,
    string Reason,
    bool IsBlocking);

public sealed record AiModuleConsolidationPlan(
    string[] KeepModules,
    AiModuleMergeSuggestion[] MergeSuggestions,
    AiModuleSplitSuggestion[] SplitSuggestions,
    AiNormalizedModuleSpec[] NormalizedModules,
    string UnifiedResourceManagement)
{
    public string[] ConsistencyNotes {get;init;}=[];
    public AiModuleHandoffMapping[] HandoffMappings {get;init;}=[];
}

public sealed record AiAnswerConsistencyFinding(
    string QuestionKey,
    string QuestionText,
    string EngineerAnswer,
    string FindingType,
    string Severity,
    string Explanation,
    string[] ConflictingSources,
    string SuggestedResolution);

public sealed record AiSpecGapFinding(
    string Category,
    string Severity,
    string Title,
    string BlockingReason,
    string ConcreteFix,
    string EvidenceSource,
    bool IsBlocking)
{
    // DefinedFact | AiResolvedTechnical | AiRecommendedPendingAdoption | AiHypothesisOrRisk | UnresolvedRequirement | ExternalSpecPending | UserDecisionRequired | MissingMandatorySpec
    public string EvidenceBasis {get;init;}="MissingMandatorySpec";
    public bool HasPortAdapterIsolation {get;init;}
    public bool InvolvesUndefinedSafetyControl {get;init;}
    public string? IsolationVerificationNote {get;init;}
}

public sealed record AiDesignQualityReport(
    string Verdict,
    string VerdictSummary,
    string[] BlockingReasons,
    AiModuleOverlapFinding[] ModuleOverlaps,
    AiModuleConsolidationPlan ConsolidationPlan,
    AiAnswerConsistencyFinding[] AnswerConsistencyFindings,
    AiSpecGapFinding[] SpecGaps,
    string ReuseVerificationAssessment,
    string[] EngineerNextActions)
{
    public AiCapabilityCoverageFinding[] CapabilityCoverageFindings {get;init;}=[];
    public AiArchitectureDimensionCheck[] ArchitectureChecks {get;init;}=[];
    // CoreWithMockableExternals | FullLiveIntegrationRequired
    public string DesignScope {get;init;}="CoreWithMockableExternals";
    public string MaturityScopeDisclosure {get;init;}="";
    public AiContractConsistencyFinding[] ContractConsistencyFindings {get;init;}=[];
    public AiContractCoverageSummary? ContractCoverage {get;init;}
    public AiSourceCompletenessAudit? SourceCompletenessAudit {get;init;}
}

public sealed record DesignMaturityEvaluation(
    string Verdict,
    string[] BlockingReasons,
    AiSpecGapFinding[] NormalizedSpecGaps,
    string MaturityScopeDisclosure,
    bool HasVerifiedBlocker);

// Pure deterministic maturity verdict policy (Rules A, B, C, D, E):
// LLM supplies structured findings & evidence; final blocking/verdict rules are enforced deterministically here.
public sealed record RequirementIntegrationHint(bool MentionsExternalIntegration, bool ExplicitlyDemandsLiveIntegration, string Summary);

public static class DesignMaturityGateEvaluator
{
    public const string ScopeUnconfirmed = "Unconfirmed";
    public const string ScopeCoreWithMockableExternals = "CoreWithMockableExternals";
    public const string ScopeFullLiveIntegrationRequired = "FullLiveIntegrationRequired";

    public static bool IsExplicitScope(string? scope) =>
        string.Equals(scope?.Trim(), ScopeCoreWithMockableExternals, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scope?.Trim(), ScopeFullLiveIntegrationRequired, StringComparison.OrdinalIgnoreCase);

    public static string NormalizeScope(string? scope)
    {
        var s = (scope ?? "").Trim();
        if (string.Equals(s, ScopeFullLiveIntegrationRequired, StringComparison.OrdinalIgnoreCase))
            return ScopeFullLiveIntegrationRequired;
        if (string.Equals(s, ScopeCoreWithMockableExternals, StringComparison.OrdinalIgnoreCase))
            return ScopeCoreWithMockableExternals;
        return ScopeUnconfirmed;
    }

    public static string FormatScopeLabel(string? scope) => NormalizeScope(scope) switch
    {
        ScopeCoreWithMockableExternals => "僅限核心開發，外部系統使用 Mock",
        ScopeFullLiveIntegrationRequired => "包含真實外部系統整合",
        _ => "尚未確認開發範圍"
    };

    public static string FormatPlainScopeLabel(string? scope) => NormalizeScope(scope) switch
    {
        ScopeCoreWithMockableExternals => "核心功能先行開發（開發期採模擬測試，真實外部整合待補齊）",
        ScopeFullLiveIntegrationRequired => "完整功能交付（含真實外部設備／系統整合）",
        _ => "尚未確認開發範圍"
    };

    public sealed record RecommendedDesignScope(
        string RecommendedScope,
        string ScopeTitle,
        string FunctionalScopeSummary,
        string ExternalBoundaryNote,
        bool NeedsBusinessClarification,
        string ClarificationPrompt)
    {
        public string FinalDeliveryScope { get; init; } = "";
        public string DevTestingApproach { get; init; } = "";
        public string LiveIntegrationStatus { get; init; } = "";
    }

    public static RecommendedDesignScope BuildRecommendedDesignScope(
        string? requirementText,
        AiDesignBlueprint? blueprint,
        string? currentScope)
    {
        var hint = DetectRequirementIntegrationHint(requirementText);
        var capNames = blueprint?.RequiredCapabilities?
            .Where(c => !string.IsNullOrWhiteSpace(c.Name))
            .Select(c => c.Name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .ToArray() ?? [];
        var modNames = blueprint?.SuggestedModules?
            .Where(m => !string.IsNullOrWhiteSpace(m.Name))
            .Select(m => m.Name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .ToArray() ?? [];
        var funcList = capNames.Length > 0 ? capNames : modNames;
        var summaryLead = !string.IsNullOrWhiteSpace(blueprint?.RequirementSummary)
            ? blueprint!.RequirementSummary.Trim()
            : (!string.IsNullOrWhiteSpace(requirementText)
                ? (requirementText!.Trim().Length > 140 ? requirementText.Trim()[..140] + "…" : requirementText.Trim())
                : "依目前輸入之需求與流程進行核心功能設計");
        var funcSummary = funcList.Length > 0
            ? $"{summaryLead}（涵蓋核心項目：{string.Join("、", funcList)}）"
            : summaryLead;

        var extIfs = blueprint?.SharedInterfaces?
            .Where(s => !string.IsNullOrWhiteSpace(s.InterfaceName))
            .Select(s => string.IsNullOrWhiteSpace(s.BusinessPurpose) ? s.InterfaceName.Trim() : $"{s.InterfaceName.Trim()}（{s.BusinessPurpose.Trim()}）")
            .Take(4)
            .ToArray() ?? [];
        var extDeps = blueprint?.RequiredCapabilities?
            .Select(c => c.ExternalDependency?.Trim() ?? "")
            .Where(d => !string.IsNullOrWhiteSpace(d) &&
                        !d.Equals("無", StringComparison.OrdinalIgnoreCase) &&
                        !d.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                        !d.Equals("N/A", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToArray() ?? [];
        var hasExternal = hint.MentionsExternalIntegration || extIfs.Length > 0 || extDeps.Length > 0;
        var extDesc = extIfs.Length > 0
            ? string.Join("；", extIfs)
            : (extDeps.Length > 0 ? string.Join("、", extDeps) : "外部系統／設備介面");

        if (!hasExternal)
        {
            return new RecommendedDesignScope(
                ScopeCoreWithMockableExternals,
                "建議範圍：標準核心功能開發（無外部系統串接）",
                funcSummary,
                "目前需求與流程圖未涉及外部系統、第三方 API 或實體設備串接，建議以核心內部功能範圍進行完整性檢查與開發。",
                false,
                "")
            {
                FinalDeliveryScope = $"完成完整核心功能交付：{funcSummary}（不涉及外部設備或第三方系統串接）。",
                DevTestingApproach = "開發與驗證均直接以本機單元測試及整合測試完成，無須額外模擬外部設備。",
                LiveIntegrationStatus = "不涉及外部設備／系統整合（無外部整合待辦）。"
            };
        }

        var unverifiedList = blueprint?.SharedInterfaces?
            .SelectMany(s => s.UnverifiedCapabilities ?? [])
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToArray() ?? [];
        var missingSpecNote = unverifiedList.Length > 0
            ? $"尚未取得外部規格／通訊細節（{string.Join("；", unverifiedList)}），"
            : "若外部設備 API 或通訊規格尚未齊備，";

        if (hint.ExplicitlyDemandsLiveIntegration)
        {
            return new RecommendedDesignScope(
                ScopeFullLiveIntegrationRequired,
                "建議範圍：完整功能交付（含真實外部設備／系統整合）",
                funcSummary,
                $"原始需求明確要求控制或串接真實外部系統／設備（涉及：{extDesc}）。系統不會自行降級為模擬（Mock）；外部通訊或 API 規格尚未確認前，將依 Fail-Closed 原則保留真實整合驗收門檻，標記為「整合待完成」而不擅自縮減需求。",
                true,
                "開發期間仍可先以模擬測試驗證核心邏輯，但不等同最終交付免除真實整合；僅當您確認「本版交付目標本身不需要真實連線」時，才展開下方調整範圍。")
            {
                FinalDeliveryScope = $"最終交付目標必須包含完整核心功能與真實外部設備／系統控制整合（涉及：{extDesc}），不縮減原始需求。",
                DevTestingApproach = "開發期間可先透過隔離的模擬測試環境驗證核心操作流程與異常處理，但「開發期模擬測試」不等於「最終交付免除真實設備整合」。",
                LiveIntegrationStatus = $"整合待完成（須真實整合驗收）：{missingSpecNote}未取得並核對完整外部規格前，系統保留真實整合阻擋門檻，不得宣稱已完成真實整合。"
            };
        }

        return new RecommendedDesignScope(
            ScopeCoreWithMockableExternals,
            "建議範圍：先完成核心功能開發與模擬驗證（外部真實整合標記為待完成）",
            funcSummary,
            $"本案涉及外部介面或設備互動（{extDesc}）。最終交付目標仍涵蓋完整業務流程；開發期間建議先完成核心功能並以模擬環境隔離驗證，待外部實際規格與連線環境齊備後再補齊真實整合（不會假設真實外部整合已完成，亦不縮減最終需求）。",
            true,
            "若本版即須完成真實外部系統／設備實測才允許進入開發封存，請展開下方「調整開發範圍」改選完整真實整合門檻。")
        {
            FinalDeliveryScope = $"最終功能交付涵蓋：{funcSummary}；其中外部設備／系統互動（{extDesc}）仍屬系統目標，不因開發期模擬驗證而被移除。",
            DevTestingApproach = "開發期間使用模擬測試替身驗證核心流程與錯誤處理；待外部設備／工具規格齊備後再切換真實實作（模擬測試僅為開發手段，不等於最終不需真實整合）。",
            LiveIntegrationStatus = $"整合待完成：{missingSpecNote}目前僅能先進行核心功能開發與模擬測試，真實外部整合標記為待完成項目。"
        };
    }

    public static string BuildEditableDesignDraft(
        AiAnalysisReport report,
        string? confirmedScope = null,
        IReadOnlyDictionary<string, string>? answers = null)
    {
        var sb = new System.Text.StringBuilder();
        var bp = report.DesignBlueprint;
        if (bp is not null)
        {
            sb.AppendLine("## 1. 需求及功能範圍");
            if (!string.IsNullOrWhiteSpace(bp.RequirementSummary))
                sb.AppendLine(bp.RequirementSummary.Trim());
            if (IsExplicitScope(confirmedScope))
                sb.AppendLine($"- 已確認開發範圍：{FormatScopeLabel(confirmedScope)}");
            if (bp.RequiredCapabilities.Length > 0)
            {
                sb.AppendLine("- 核心與選用能力盤點：");
                foreach (var cap in bp.RequiredCapabilities)
                {
                    var tier = cap.IsCore ? "核心" : "選用";
                    var ext = string.IsNullOrWhiteSpace(cap.ExternalDependency) ? "" : $"｜外部依賴：{cap.ExternalDependency}";
                    sb.AppendLine($"  - [{tier}] {cap.Id} {cap.Name}（來源：{cap.SourceEvidence}{ext}）");
                }
            }
            sb.AppendLine();

            sb.AppendLine("## 2. 操作流程");
            if (bp.Flowchart.ExecutionSequence.Length > 0)
            {
                sb.AppendLine("- 執行順序：");
                foreach (var step in bp.Flowchart.ExecutionSequence) sb.AppendLine($"  - {step}");
            }
            if (bp.Flowchart.DecisionBranches.Length > 0)
            {
                sb.AppendLine("- 條件分支：");
                foreach (var br in bp.Flowchart.DecisionBranches) sb.AppendLine($"  - {br}");
            }
            if (bp.Flowchart.RecoveryAndLoopPaths.Length > 0)
            {
                sb.AppendLine("- 失敗恢復與重試回圈：");
                foreach (var rec in bp.Flowchart.RecoveryAndLoopPaths) sb.AppendLine($"  - {rec}");
            }
            if (!string.IsNullOrWhiteSpace(bp.ProposedWorkflowAndSimplification))
                sb.AppendLine("- 簡化作業流程：" + bp.ProposedWorkflowAndSimplification.Trim());
            if (bp.Flowchart.ExecutionSequence.Length == 0 && string.IsNullOrWhiteSpace(bp.ProposedWorkflowAndSimplification))
                sb.AppendLine("- （依需求文字執行主流程，無額外分支流程圖）");
            sb.AppendLine();

            sb.AppendLine("## 3. 系統架構與資料流");
            if (!string.IsNullOrWhiteSpace(bp.SystemArchitectureAndDataFlow))
                sb.AppendLine(bp.SystemArchitectureAndDataFlow.Trim());
            if (!string.IsNullOrWhiteSpace(bp.ReuseAndModularityAssessment))
                sb.AppendLine("- 重用與模組化評估：" + bp.ReuseAndModularityAssessment.Trim());
            sb.AppendLine();

            sb.AppendLine("## 4. 模組職責分工");
            if (bp.SuggestedModules.Length > 0)
            {
                foreach (var m in bp.SuggestedModules)
                {
                    var role = string.IsNullOrWhiteSpace(m.ModuleRole) ? "" : $"（{m.ModuleRole}）";
                    var caps = m.CoveredCapabilities.Length > 0 ? $"｜承接能力：{string.Join("、", m.CoveredCapabilities)}" : "";
                    sb.AppendLine($"- **{m.Name}**{role}：{m.Responsibility}{caps}");
                }
            }
            else
            {
                sb.AppendLine("- （尚未產生模組建議）");
            }
            sb.AppendLine();

            sb.AppendLine("## 5. 共用介面及 Adapter");
            if (bp.SharedInterfaces.Length > 0)
            {
                foreach (var si in bp.SharedInterfaces)
                {
                    var adapters = si.ConcreteAdapters.Length > 0 ? string.Join(" / ", si.ConcreteAdapters) : "待實作";
                    sb.AppendLine($"- `{si.InterfaceName}` → {adapters}：{si.BusinessPurpose}｜契約：{si.ContractOperations}");
                    if (si.UnverifiedCapabilities.Length > 0)
                        sb.AppendLine($"  - 待查證外部能力：{string.Join("；", si.UnverifiedCapabilities)}");
                }
            }
            else
            {
                sb.AppendLine("- 本案無獨立外部抽象介面或可替換 Adapter 需求。");
            }
            sb.AppendLine();

            sb.AppendLine("## 6. 模組依賴關係");
            if (bp.SuggestedModules.Length > 0)
            {
                foreach (var m in bp.SuggestedModules)
                {
                    var deps = string.IsNullOrWhiteSpace(m.Dependencies) ? "無外部模組依賴" : m.Dependencies.Trim();
                    var sharedIf = string.IsNullOrWhiteSpace(m.SharedInterface) ? "" : $"（實作／提供介面：{m.SharedInterface}）";
                    sb.AppendLine($"- {m.Name}{sharedIf} → {deps}");
                }
            }
            sb.AppendLine();

            sb.AppendLine("## 7. 輸入輸出、操作契約與資料流");
            if (bp.Flowchart.InputsAndOutputs.Length > 0)
            {
                sb.AppendLine("- 流程輸入輸出：");
                foreach (var io in bp.Flowchart.InputsAndOutputs) sb.AppendLine($"  - {io}");
            }
            if (bp.CoreDataModels.Length > 0)
            {
                sb.AppendLine("- 核心資料模型：");
                foreach (var dm in bp.CoreDataModels)
                    sb.AppendLine($"  - {dm.EntityName}：欄位 {dm.KeyFields}｜關聯：{dm.Relationships}｜約束：{dm.ValidationAndConstraints}");
            }
            if (bp.OperationContracts.Length > 0)
            {
                sb.AppendLine("- 主要操作契約：");
                foreach (var op in bp.OperationContracts.Take(16))
                {
                    var ps = string.Join(", ", op.Parameters.Select(p => $"{p.Name}:{p.Type}"));
                    var errs = op.ErrorCodes.Length > 0 ? $"｜錯誤碼：{string.Join(", ", op.ErrorCodes)}" : "";
                    sb.AppendLine($"  - [{op.OwnerModule}] `{op.Name}({ps}) -> {op.ReturnType}`{errs}");
                }
            }
            else if (bp.SuggestedModules.Length > 0)
            {
                foreach (var m in bp.SuggestedModules)
                    sb.AppendLine($"- {m.Name} 介面契約：{m.InterfaceContract}");
            }
            if (bp.StateLifecycles.Length > 0)
            {
                sb.AppendLine("- 狀態生命週期：");
                foreach (var sl in bp.StateLifecycles)
                    sb.AppendLine($"  - {sl.EntityName}：{string.Join(" → ", sl.States)}");
            }
            sb.AppendLine();

            sb.AppendLine("## 8. 例外處理與安全邊界");
            if (!string.IsNullOrWhiteSpace(bp.SecurityPermissionsAndErrors))
                sb.AppendLine(bp.SecurityPermissionsAndErrors.Trim());
            if (bp.ErrorCodeCatalog.Length > 0)
            {
                sb.AppendLine("- 錯誤碼與失敗語意：");
                foreach (var ec in bp.ErrorCodeCatalog.Take(12))
                    sb.AppendLine($"  - `{ec.Code}`（{ec.Category}）：{ec.Meaning}｜處理：{ec.RecoveryAction}");
            }
            if (bp.BusinessInvariants.Length > 0)
            {
                sb.AppendLine("- 業務不變條件與並發約束：");
                foreach (var inv in bp.BusinessInvariants.Take(10))
                    sb.AppendLine($"  - {inv.RuleStatement}（保護策略：{inv.ConcurrencyProtection}）");
            }
            if (string.IsNullOrWhiteSpace(bp.SecurityPermissionsAndErrors) && bp.ErrorCodeCatalog.Length == 0 && bp.BusinessInvariants.Length == 0)
                sb.AppendLine("- 依核心需求處理輸入驗證與執行失敗回復。");
            sb.AppendLine();

            sb.AppendLine("## 9. 驗收條件");
            if (bp.AcceptanceAssertions.Length > 0)
            {
                foreach (var a in bp.AcceptanceAssertions.Take(16))
                    sb.AppendLine($"- [{a.Id}]（{a.CapabilityOrDecisionRef}）Given {a.Given} / When {a.When} / Then {a.Then}");
            }
            else if (bp.AcceptanceTests.Length > 0)
            {
                foreach (var t in bp.AcceptanceTests.Take(16)) sb.AppendLine($"- {t}");
            }
            else
            {
                sb.AppendLine("- 請於確認前補齊正常與異常情境之可執行驗收標準。");
            }
            sb.AppendLine();

            sb.AppendLine("## 10. 尚待確認事項");
            var answeredKeys = answers?.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal) ?? [];
            var openQs = bp.ClarifyingQuestions.Where(q => !answeredKeys.Contains("ai:" + q.Id)).ToArray();
            var hasOpen = false;
            foreach (var q in openQs)
            {
                hasOpen = true;
                var sug = string.IsNullOrWhiteSpace(q.AiSuggestedOption) ? "" : $"｜AI 建議：{q.AiSuggestedOption}";
                sb.AppendLine($"- [待決定] {q.Question}（原因：{q.WhyNeeded}{sug}）");
            }
            foreach (var risk in bp.OpenQuestionsAndRisks.Take(10))
            {
                if (string.IsNullOrWhiteSpace(risk)) continue;
                hasOpen = true;
                sb.AppendLine($"- [風險／待查證] {risk.Trim()}");
            }
            if (!hasOpen)
                sb.AppendLine("- 目前無額外未決業務問題；外部介面實測細節仍依開發範圍設定於後續階段核對。");
        }
        else
        {
            sb.AppendLine($"DGX AI（{report.ModelVersion}）分析重點：");
            foreach (var o in report.Observations)
                sb.AppendLine($"- {o.Topic}（{o.Certainty}）：{o.Conclusion}｜建議：{o.Improvement}");
        }
        var text = sb.ToString().Trim();
        if (text.Length > 48000) text = text[..48000] + "\n…（已達編輯區上限，完整契約請見步驟 4 匯出文件）";
        return text.Length >= 30 ? text : $"DGX AI（{report.ModelVersion}）已完成分析，請工程師於此補充系統架構、資料流與實作決策後確認。";
    }

    public static RequirementIntegrationHint DetectRequirementIntegrationHint(string? requirementText)
    {
        var text = requirementText ?? "";
        if (string.IsNullOrWhiteSpace(text))
            return new(false, false, "");

        string[] liveSignals = ["真實整合", "實際整合", "正式串接", "上線整合", "實體設備控制", "真實外部系統", "實際呼叫", "即時串接", "live integration", "production api"];
        string[] externalSignals = ["外部系統", "外部 API", "外部服務", "第三方", "閘道", "控制器", "REST API", "Webhook", "串接", "硬體", "設備", "external api", "gateway"];

        var explicitlyLive = liveSignals.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
        var mentionsExt = explicitlyLive || externalSignals.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
        if (!mentionsExt)
            return new(false, false, "");

        var summary = explicitlyLive
            ? "原始需求明確提及真實外部系統／設備整合，請工程師核對本版設計範圍，系統不會自行將真實整合需求降級為 Mock。"
            : "原始需求提及外部系統、API 或設備互動，請工程師於步驟 3 明確確認本版屬於「僅限核心開發（外部使用 Mock）」或「包含真實外部系統整合」，未確認前不會默默以 Mock 放行。";
        return new(true, explicitlyLive, summary);
    }

    public static DesignMaturityEvaluation Evaluate(
        string? designScope,
        IReadOnlyList<AiModuleOverlapFinding> overlaps,
        IReadOnlyList<AiAnswerConsistencyFinding> consistency,
        IReadOnlyList<AiSpecGapFinding> specGaps,
        IReadOnlyList<AiCapabilityCoverageFinding> coverageFindings,
        bool hasUnbackedRawBlockers = false,
        IReadOnlyList<AiContractConsistencyFinding>? contractFindings = null,
        AiContractCoverageSummary? contractCoverage = null,
        AiSourceCompletenessAudit? sourceAudit = null)
    {
        var scope = NormalizeScope(designScope);
        var normalizedGaps = new List<AiSpecGapFinding>(specGaps.Count);
        var hasExternalPendingMockable = false;

        foreach (var g in specGaps)
        {
            var basis = (g.EvidenceBasis ?? "MissingMandatorySpec").Trim();
            var sev = (g.Severity ?? "Medium").Trim();
            var isBlocking = g.IsBlocking;

            // Rule D: Undefined high-risk safety / physical access / physical device control behavior ALWAYS blocks!
            if (g.InvolvesUndefinedSafetyControl)
            {
                isBlocking = true;
                if (sev is "Low" or "Medium") sev = "High";
            }
            // Rule E: Optional technical optimization, style preference, AI-resolved tech, or unconfirmed risk hypothesis NEVER blocks!
            else if (basis is "AiResolvedTechnical" or "AiRecommendedPendingAdoption" or "AiHypothesisOrRisk")
            {
                isBlocking = false;
                if (sev is "Critical" or "High") sev = "Medium";
            }
            // Rule A vs Rule C vs Unconfirmed Scope: External API details unverified
            else if (basis == "ExternalSpecPending")
            {
                if (scope == ScopeUnconfirmed || scope == ScopeFullLiveIntegrationRequired || !g.HasPortAdapterIsolation)
                {
                    // Fail-Closed: Unconfirmed scope NEVER silently defaults to Mock; FullLiveIntegrationRequired or failed per-dependency isolation ALWAYS blocks!
                    isBlocking = true;
                    if (sev is "Low" or "Medium") sev = "High";
                }
                else
                {
                    // Rule A: Engineer explicitly confirmed CoreWithMockableExternals AND strict per-dependency Port/Adapter isolation verified!
                    isBlocking = false;
                    hasExternalPendingMockable = true;
                    if (sev is "Critical" or "High") sev = "Medium";
                }
            }
            // Rule B: Missing business decision affecting core logic or missing mandatory core spec -> BLOCK when High/Critical or marked blocking!
            else if (basis is "UserDecisionRequired" or "MissingMandatorySpec")
            {
                if (sev is "Critical" or "High")
                    isBlocking = true;
            }
            // Non-blocking pending details
            else if (basis == "UnresolvedRequirement")
            {
                isBlocking = false;
            }

            normalizedGaps.Add(g with { Severity = sev, IsBlocking = isBlocking });
        }

        var blockingOverlaps = overlaps
            .Where(o => o.Severity is "High" or "Critical" && o.OverlapType is "Duplicate" or "Overlap" or "BoundaryCrossover" or "CircularDependency")
            .ToArray();
        var blockingAnswers = consistency
            .Where(c => c.FindingType is "OffTopic" or "Conflict" or "VersionConflict" or "Contradiction")
            .ToArray();
        var blockingGaps = normalizedGaps.Where(g => g.IsBlocking).ToArray();
        var blockingCoverage = coverageFindings.Where(c => c.IsBlocking).ToArray();

        var blockingReasons = new List<string>();
        void AddReason(string text)
        {
            var t = text.Trim();
            if (t.Length > 400) t = t[..400];
            if (!string.IsNullOrWhiteSpace(t) && !blockingReasons.Any(r => r.Equals(t, StringComparison.OrdinalIgnoreCase)))
                blockingReasons.Add(t);
        }

        foreach (var o in blockingOverlaps.Take(6))
            AddReason($"模組化問題（{o.OverlapType}）：{string.Join("／", o.InvolvedModules)} — {o.Reason}");
        foreach (var c in blockingAnswers.Take(6))
            AddReason($"回答審查（{c.FindingType}）：{c.QuestionText} — {c.Explanation}");
        foreach (var g in blockingGaps.Take(8))
            AddReason($"必要規格缺漏（{g.Category}）：{g.Title} — {g.BlockingReason}");
        foreach (var cov in blockingCoverage.Take(6))
        {
            if (!blockingReasons.Any(r => r.Contains(cov.CapabilityName, StringComparison.OrdinalIgnoreCase)))
                AddReason($"核心能力覆蓋缺漏（{cov.CoverageStatus}）：{cov.CapabilityName} — {cov.Reason}");
        }

        var blockingContracts = (contractFindings ?? [])
            .Where(c => c.IsBlocking && c.Severity is "High" or "Critical")
            .ToArray();
        foreach (var cf in blockingContracts)
        {
            if (!blockingReasons.Any(r => r.Contains(cf.Location, StringComparison.OrdinalIgnoreCase)))
                AddReason($"契約一致性問題（{cf.Category}／{cf.IssueKind} @ {cf.Location}）：{cf.Description}");
        }

        var blockingSourceItems = (sourceAudit?.MissingSourceItems ?? []).Where(x => x.IsBlocking).ToArray();
        foreach (var ms in blockingSourceItems.Take(8))
            AddReason($"原始來源反向稽核遺漏（{ms.Kind} @ {ms.SourceLocation}）：{ms.Description}");
        var unverifiedSourceAudit = sourceAudit is not null && sourceAudit.AuditStatus is "Incomplete" or "Unverified";
        if (unverifiedSourceAudit && blockingSourceItems.Length == 0)
            AddReason($"原始來源完整性反向稽核狀態為 {sourceAudit!.AuditStatus}（未取得充分來源覆蓋證據，不可宣稱完整通過）：{sourceAudit.EvidenceSummary}");

        var incompleteCoreCoverage = contractCoverage is not null && !contractCoverage.MeetsCompleteCoreSpecGate;
        if (incompleteCoreCoverage && blockingContracts.Length == 0 && blockingSourceItems.Length == 0 && !unverifiedSourceAudit)
            AddReason($"整體契約覆蓋未達完整門檻：{contractCoverage!.Summary}");

        var hasVerifiedBlocker = blockingOverlaps.Length > 0 || blockingAnswers.Length > 0 || blockingGaps.Length > 0 || blockingCoverage.Length > 0 || blockingContracts.Length > 0 || blockingSourceItems.Length > 0 || unverifiedSourceAudit || incompleteCoreCoverage;

        string verdict;
        string disclosure = "";
        if (hasVerifiedBlocker)
        {
            verdict = "NEEDS_REVISION";
            if (scope == ScopeUnconfirmed && blockingGaps.Any(g => g.EvidenceBasis == "ExternalSpecPending"))
            {
                AddReason("開發範圍尚未確認（Unconfirmed）— 本案存在待查證之外部系統規格，不得默默以 Mock 範圍放行；請於步驟 3 明確選擇「僅限核心開發（外部使用 Mock）」或「包含真實外部系統整合」後重新檢查。");
                disclosure = "本案存在待查證之外部系統規格，但工程師尚未於步驟 3 明確確認開發範圍；依 Fail-Closed 原則不得默默降級為 Mock 放行，請先確認開發範圍後重檢。";
            }
            else if (scope == ScopeFullLiveIntegrationRequired && blockingGaps.Any(g => g.EvidenceBasis == "ExternalSpecPending"))
                disclosure = "本案設計範圍要求完成實際外部系統／設備整合，必要外部 API 契約尚未取得，依 Fail-Closed 原則維持 NEEDS_REVISION，不得假裝整合已就緒。";
            else if (blockingGaps.Any(g => g.InvolvesUndefinedSafetyControl))
                disclosure = "偵測到安全、門禁或實體設備控制等高風險操作之安全行為／必要規格未定義，已阻擋受影響範圍之封存。";
            else if (blockingGaps.Any(g => g.EvidenceBasis == "ExternalSpecPending" && !g.HasPortAdapterIsolation))
                disclosure = "待查證之外部依賴未通過逐一 Port／Adapter 隔離驗證（缺少對應有效 Adapter、抽象 Port、Mock 契約，或上層仍直接相依具體 Adapter），依 Fail-Closed 原則維持 NEEDS_REVISION。";
        }
        else
        {
            var requiresSemanticReview = sourceAudit is not null && (sourceAudit.AuditStatus == "SemanticReviewRequired" || sourceAudit.SemanticReviewRequiredCount > 0);
            var hasAdvisoryOrPending = normalizedGaps.Count > 0 || overlaps.Count > 0 ||
                                       consistency.Any(c => c.FindingType is "Unresolved" or "Ambiguous") ||
                                       coverageFindings.Any(c => c.CoverageStatus != "Covered") ||
                                       (contractFindings is { Count: > 0 }) ||
                                       requiresSemanticReview ||
                                       hasUnbackedRawBlockers;
            verdict = hasAdvisoryOrPending ? "REVIEW_REQUIRED" : "PASS";
            if (verdict == "REVIEW_REQUIRED" && hasExternalPendingMockable)
                disclosure = "限定範圍之核心設計可先以明確標示之 Mock 啟動開發（外部依賴已透過共用介面與 Adapter 隔離）；未取得之外部 API 規格仍待查證，本判定不代表實際外部整合已通過。";
            if (verdict == "REVIEW_REQUIRED" && requiresSemanticReview)
                disclosure = (string.IsNullOrWhiteSpace(disclosure) ? "" : disclosure + "｜") + "來源證據閉環存在需人工覆核之自然語言／流程語意項目（SemanticReviewRequired），不可視為 100% 確定性驗證通過，請工程師確認後再封存。";
        }

        return new DesignMaturityEvaluation(
            verdict,
            blockingReasons.Distinct(StringComparer.Ordinal).Take(16).ToArray(),
            normalizedGaps.ToArray(),
            disclosure,
            hasVerifiedBlocker);
    }
}

// Model output is a proposal, never an ApprovalReceipt. Citations must resolve to exact inputs.
public sealed record AiCitation(Guid InputId,string ContentDigest,string Locator);
public sealed record AiObservation(string Topic,string Conclusion,string Severity,string Certainty,
    ImmutableArray<AiCitation> Citations,string Improvement);
public sealed record AiAnalysisReport(string SchemaVersion,string InputDigest,string Provider,string ModelVersion,
    AiAnalysisTask Task,DateTimeOffset CapturedAt,AiObservation[] Observations)
{
    public AiDesignBlueprint? DesignBlueprint {get;init;}
    public AiDesignQualityReport? QualityGate {get;init;}
    public string[]? InputDigests {get;init;}
}
public sealed class AiAnalysisOutput
{
    public string SchemaVersion=>"ai-analysis-output/1.0";
    public string InputDigest{get;}
    public string Provider{get;}
    public string ModelVersion{get;}
    public ImmutableArray<AiObservation> Observations{get;}
    public AiAnalysisOutput(AiAnalysisRequest request,string inputDigest,string provider,string modelVersion,IEnumerable<AiObservation> observations)
    {
        if(inputDigest!=request.InputDigest)throw new InvalidOperationException("Stale AI input snapshot.");
        InputDigest=Contract.Digest(inputDigest);Provider=Contract.Text(provider);ModelVersion=Contract.Text(modelVersion);Observations=observations.ToImmutableArray();
        if(Observations.IsEmpty)throw new ArgumentException("An empty answer is not completed analysis.");
        foreach(var item in Observations){
            if(item.Citations.IsDefault)throw new ArgumentException("An explicit citation array is required, even when information is insufficient.");
            Contract.Text(item.Topic);Contract.Text(item.Conclusion);Contract.Text(item.Improvement);
            if(item.Severity is not("Informational" or "Low" or "Medium" or "High" or "Critical")||item.Certainty is not("Verified" or "Inferred" or "InsufficientInformation"))throw new ArgumentException("Separate severity from certainty.");
            if(item.Certainty=="Verified" && item.Citations.IsEmpty)throw new ArgumentException("Verified observations need source citations.");
            foreach(var citation in item.Citations){
                var input=request.Inputs.SingleOrDefault(x=>x.Id==citation.InputId);
                if(input is null || input.ContentDigest!=citation.ContentDigest)throw new InvalidOperationException("Unknown or stale citation.");
                Contract.Text(citation.Locator);
                if(item.Certainty=="Verified" && input.ReadStatus!="ReadSuccess")throw new InvalidOperationException("Unread evidence cannot support a verified claim.");
            }
        }
    }
}

// =========================================================================
// AI-Ready Development Specification Builder (14-Section Deterministic C# Assembler)
// Used identically by Download, Copy, Preview, and Gate 2 Code Review (0 extra DGX calls).
// =========================================================================
public sealed record AdoptedModuleSpec(
    string Name,
    string ClassificationLabel,
    string InterfaceContract,
    string ChangeReason,
    string ReusePotential,
    string NoSplitRationale);

public sealed record ConfirmedQaEntry(
    string Key,
    string QuestionText,
    string Answer,
    string SourceReference,
    bool IsUncertain);

public sealed record SourceDocumentSpec(
    string FileName,
    int Version,
    string Status,
    string Tool,
    string ToolVersion,
    string Digest,
    string Note,
    bool IsSystemGenerated);

public sealed record AiReadySpecInput(
    string ProjectName,
    int VersionNumber,
    string BaselineKind,
    string? VersionId,
    string? BaselineId,
    string? DesignDigest,
    string? ConfirmedBy,
    string? ConfirmedAt,
    string RawRequirement,
    string? EngineerDesignText,
    string? ConfirmedDesignScope,
    DateTimeOffset? ScopeConfirmedAt,
    AiAnalysisReport? BoundAiReport,
    string? AiArtifactDigest,
    bool AiWasStale,
    AiAnalysisReport? BoundQgReport,
    string? QgArtifactDigest,
    string? QgDecisionNote,
    IReadOnlyList<AdoptedModuleSpec> AdoptedModules,
    IReadOnlyList<ConfirmedQaEntry> Answers,
    IReadOnlyList<string> PendingItems,
    IReadOnlyList<SourceDocumentSpec> SourceDocuments);

public static class AiReadySpecBuilder
{
    private static readonly System.Text.RegularExpressions.Regex UncertainAnswerRx = new(
        "不知道|不曉得|不晓得|不清楚|不確定|不确定|尚未決定|尚未决定|尚未確認|尚未确认|未定|待定|待確認|待确认|由\\s*AI\\s*建議|由\\s*AI\\s*建议|讓\\s*AI\\s*決定|让\\s*AI\\s*决定",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public static bool IsUncertainText(string? s) =>
        string.IsNullOrWhiteSpace(s) || UncertainAnswerRx.IsMatch(s);

    public static string Build(AiReadySpecInput input)
    {
        var sb = new System.Text.StringBuilder();
        var bp = input.BoundAiReport?.DesignBlueprint;
        var qg = input.BoundQgReport?.QualityGate;
        var normScope = DesignMaturityGateEvaluator.NormalizeScope(input.ConfirmedDesignScope);
        var recScope = DesignMaturityGateEvaluator.BuildRecommendedDesignScope(input.RawRequirement, bp, normScope);
        var activeModNames = input.AdoptedModules.Select(m => m.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Compute confirmed vs uncertain Q&A and open blockers
        var confirmedQas = input.Answers.Where(a => !a.IsUncertain && !IsUncertainText(a.Answer)).ToArray();
        var uncertainQas = input.Answers.Where(a => a.IsUncertain || IsUncertainText(a.Answer)).ToArray();
        var confirmedKeys = confirmedQas.Select(a => a.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var openBlockingQs = (bp?.ClarifyingQuestions ?? [])
            .Where(q => !confirmedKeys.Contains("ai:" + q.Id))
            .ToArray();

        var uncoveredCapabilities = (bp?.CapabilityMappings ?? [])
            .Where(cm => !string.Equals(cm.CoverageStatus, "Covered", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(cm.PrimaryModule)
                || !activeModNames.Contains(cm.PrimaryModule.Trim()))
            .ToArray();

        var unverifiedExternals = (bp?.SharedInterfaces ?? [])
            .SelectMany(si => (si.UnverifiedCapabilities ?? []).Select(u => $"{si.InterfaceName}：{u}"))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var qgBlockingGaps = (qg?.SpecGaps ?? []).Where(g => g.IsBlocking).ToArray();
        var hasExternalNeed = !recScope.LiveIntegrationStatus.StartsWith("不涉及", StringComparison.Ordinal);
        var integrationRestricted = hasExternalNeed && (normScope != DesignMaturityGateEvaluator.ScopeFullLiveIntegrationRequired || unverifiedExternals.Length > 0);
        var hasBlockers = input.AiWasStale
            || qg?.Verdict is "NEEDS_REVISION" or "REVIEW_REQUIRED"
            || openBlockingQs.Any(q => q.BlocksConfirmation)
            || uncertainQas.Length > 0
            || uncoveredCapabilities.Length > 0
            || qgBlockingGaps.Length > 0
            || integrationRestricted
            || input.PendingItems.Count > 0;

        // Title & Maturity Banner
        sb.AppendLine($"# AI-Ready 開發規格書 v{input.VersionNumber}｜{input.ProjectName}");
        sb.AppendLine();
        if (hasBlockers)
        {
            sb.AppendLine("> **⚠️ 受限開發規格／草稿（Restricted / Draft Specification）**：本規格目前仍含尚待確認之業務決策、未完成之外部系統／設備規格或待處理檢查項目。**嚴禁宣稱可完成全部真實外部整合**；AI 開發時僅能就已確認核心模組與介面契約進行實作，外部未就緒介面須以契約隔離之測試替身實作並明確標記待補齊整合點。");
        }
        else if (input.BaselineKind == "EngineerConfirmedDEV")
        {
            sb.AppendLine("> **ENGINEER-CONFIRMED DEV DESIGN: NOT COMPANY QUALITY APPROVAL.**（工程師開發前確認版 AI-Ready 開發規格書，可供 AI 開發與後續程式審查對照，非正式人工品質核准或發布授權。）");
        }
        else
        {
            sb.AppendLine("> **DEV 設計基準版 AI-Ready 開發規格書**（供程式開發 AI 與後續程式審查對照，非正式發布授權。）");
        }
        sb.AppendLine();

        // -----------------------------------------------------------------
        // 1. AI 開發任務與專案目標
        // -----------------------------------------------------------------
        sb.AppendLine("## 1. AI 開發任務與專案目標");
        sb.AppendLine();
        sb.AppendLine("### 專案目標");
        sb.AppendLine(!string.IsNullOrWhiteSpace(bp?.RequirementSummary)
            ? bp!.RequirementSummary.Trim()
            : input.RawRequirement.Trim());
        sb.AppendLine();
        sb.AppendLine("### 給程式開發 AI（Codex／Claude Code／Gemini CLI）之直接執行指令");
        sb.AppendLine("```text");
        sb.AppendLine($"你正在依據「{input.ProjectName}」已確認之開發規格書 v{input.VersionNumber}（基線：{input.BaselineId ?? "草稿預覽"}）進行程式開發。請嚴格遵守以下規則：");
        sb.AppendLine("1. 嚴格遵循第 4～6 節已確認之系統架構、模組職責、依賴方向、共用介面與操作契約，不得私自變更架構或合併不同外部工具之變更邊界。");
        sb.AppendLine("2. 核心流程編排模組不得直接相依特定外部工具、CLI 或硬體實作，必須透過抽象介面（Port / Adapter）隔離。");
        sb.AppendLine("3. 不得自行變更已確認需求，不得無依據新增本規格未要求之資料庫、歷史查詢、帳號權限或複雜框架。");
        sb.AppendLine("4. 嚴禁捏造未提供之外部 API、SDK、硬體通訊協定、設備指令或未確認之業務規則；遇第 13 節標示之缺口或整合阻擋，僅能以抽象介面與模擬測試替身實作，並明確留存 TODO 與契約驗證。");
        sb.AppendLine("5. 依第 11 節開發順序實作，並完成第 12 節所有單元測試、整合測試與驗收案例，且交付第 14 節規定之完整程式碼、測試與執行說明。");
        if (hasBlockers)
            sb.AppendLine("6. 【重要限制】本規格為受限開發規格，開發完成後不得宣稱已完成全部真實外部設備／系統整合，須在交付報告中明確列出未完成整合項與模擬測試覆蓋範圍。");
        sb.AppendLine("```");
        sb.AppendLine();

        // -----------------------------------------------------------------
        // 2. 已確認功能需求
        // -----------------------------------------------------------------
        sb.AppendLine("## 2. 已確認功能需求");
        sb.AppendLine();
        sb.AppendLine("### 開發範圍與外部整合邊界（三維區分）");
        sb.AppendLine($"- **1. 最終功能交付範圍**：{recScope.FinalDeliveryScope}");
        sb.AppendLine($"- **2. 開發期間模擬測試方式**：{recScope.DevTestingApproach}");
        sb.AppendLine($"- **3. 真實外部設備／系統整合狀態**：{recScope.LiveIntegrationStatus}");
        if (DesignMaturityGateEvaluator.IsExplicitScope(normScope))
        {
            var scopeTime = input.ScopeConfirmedAt is not null ? $"（確認時間：{input.ScopeConfirmedAt.Value:yyyy-MM-dd HH:mm} UTC）" : "";
            sb.AppendLine($"- **本版已確認模式**：{DesignMaturityGateEvaluator.FormatPlainScopeLabel(normScope)}（`{normScope}`）{scopeTime}");
        }
        else
        {
            sb.AppendLine("- **本版已確認模式**：尚未由工程師確認開發範圍（缺口：確認前不得正式封存）。");
        }
        sb.AppendLine();

        if (bp?.RequiredCapabilities is { Length: > 0 })
        {
            sb.AppendLine("### 原始必要功能 → 目前負責模組 → 承接狀態");
            sb.AppendLine("| 功能識別 | 必要功能名稱 | 性質 | 目前負責模組 | 承接狀態 | 外部依賴 | 來源證據 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
            var mapByCap = (bp.CapabilityMappings ?? []).ToDictionary(m => m.CapabilityId, StringComparer.OrdinalIgnoreCase);
            foreach (var cap in bp.RequiredCapabilities)
            {
                mapByCap.TryGetValue(cap.Id, out var cm);
                var owner = cm is not null && !string.IsNullOrWhiteSpace(cm.PrimaryModule) ? cm.PrimaryModule.Trim() : "";
                var ownerActive = !string.IsNullOrWhiteSpace(owner) && activeModNames.Contains(owner);
                var status = ownerActive && string.Equals(cm?.CoverageStatus, "Covered", StringComparison.OrdinalIgnoreCase)
                    ? "已承接（Covered）"
                    : (!string.IsNullOrWhiteSpace(owner) && !ownerActive ? $"未承接（模組 `{owner}` 未採納，阻擋）" : $"未承接（{cm?.CoverageStatus ?? "Missing"}，阻擋）");
                var ownerDisp = string.IsNullOrWhiteSpace(owner) ? "未指派" : $"`{owner}`";
                sb.AppendLine($"| `{cap.Id}` | {cap.Name} | {(cap.IsCore ? "核心" : "選用")} | {ownerDisp} | {status} | {cap.ExternalDependency} | {cap.SourceEvidence} |");
            }
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("### 原始需求摘要（尚未經結構化能力盤點）");
            sb.AppendLine(input.RawRequirement.Trim());
            sb.AppendLine();
        }

        if (bp?.NonGoals is { Length: > 0 })
        {
            sb.AppendLine("### 非本版範圍（Non-Goals）");
            foreach (var ng in bp.NonGoals) sb.AppendLine($"- {ng}");
            sb.AppendLine();
        }

        if (confirmedQas.Length > 0)
        {
            sb.AppendLine("### 工程師已確認之業務決策（僅列明確確認答案；未確認項目另列第 13 節）");
            foreach (var qa in confirmedQas)
            {
                sb.AppendLine($"- **問題（`{qa.Key}`）**：{qa.QuestionText}");
                sb.AppendLine($"  - **已確認答案**：{qa.Answer}");
                if (!string.IsNullOrWhiteSpace(qa.SourceReference))
                    sb.AppendLine($"  - **業務來源**：{qa.SourceReference}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("<details>");
        sb.AppendLine("<summary>原始需求文字存證（工程師輸入）</summary>");
        sb.AppendLine();
        sb.AppendLine(input.RawRequirement.Trim());
        sb.AppendLine("</details>");
        sb.AppendLine();

        // -----------------------------------------------------------------
        // 3. 完整操作流程及條件分支
        // -----------------------------------------------------------------
        sb.AppendLine("## 3. 完整操作流程及條件分支");
        sb.AppendLine();
        if (input.AiWasStale)
        {
            sb.AppendLine("> **注意**：需求或附件於前次 AI 分析後已異動，舊版流程判讀已過期未納入本版。");
            sb.AppendLine();
        }
        else if (bp?.Flowchart is { } fc && (fc.HasVisualInput || fc.ExecutionSequence.Length > 0 || fc.DecisionBranches.Length > 0))
        {
            if (fc.HasVisualInput && input.BoundAiReport is not null)
            {
                sb.AppendLine($"> 流程圖來源：DGX Vision `{input.BoundAiReport.ModelVersion}` 視覺推論（`Inferred`，已由工程師核對）。");
                sb.AppendLine();
            }
            AppendBullets(sb, "流程節點", fc.Nodes);
            AppendBullets(sb, "主要執行順序", fc.ExecutionSequence);
            AppendBullets(sb, "判斷條件與分支", fc.DecisionBranches);
            AppendBullets(sb, "失敗恢復與重試回圈", fc.RecoveryAndLoopPaths);
            AppendBullets(sb, "異常與缺漏路徑", fc.MissingOrExceptionPaths);
            AppendBullets(sb, "辨識不清待核對節點", fc.UnclearItems);
        }
        else
        {
            sb.AppendLine("- 本案未提供獨立視覺流程圖，請依第 2 節原始需求與第 4 節架構設計實作主流程。");
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(bp?.ProposedWorkflowAndSimplification))
        {
            sb.AppendLine("### 建議操作流程與簡化原則");
            sb.AppendLine(bp!.ProposedWorkflowAndSimplification.Trim());
            sb.AppendLine();
        }

        // -----------------------------------------------------------------
        // 4. 系統架構與模組設計
        // -----------------------------------------------------------------
        sb.AppendLine("## 4. 系統架構與模組設計");
        sb.AppendLine();
        var aiArch = bp?.SystemArchitectureAndDataFlow?.Trim() ?? "";
        var engDesign = input.EngineerDesignText?.Trim() ?? "";
        if (!string.IsNullOrWhiteSpace(aiArch) && !engDesign.Contains(aiArch, StringComparison.Ordinal))
        {
            sb.AppendLine("### 系統架構與資料流");
            sb.AppendLine(aiArch);
            sb.AppendLine();
        }
        if (bp?.ResolvedTechnicalItems is { Length: > 0 })
        {
            sb.AppendLine("### 技術實作決策（已確認採用作法）");
            foreach (var rt in bp.ResolvedTechnicalItems)
                sb.AppendLine($"- **{rt.Topic}**：{rt.AppliedApproach}（說明：{rt.Explanation}；來源：{rt.SourceReference}）");
            sb.AppendLine();
        }
        if (bp?.RecommendedDesigns is { Length: > 0 })
        {
            sb.AppendLine("### 架構方案比較與採用方向");
            foreach (var rd in bp.RecommendedDesigns)
            {
                var assump = rd.BusinessAssumptions.Length > 0 ? $"｜業務前提：{string.Join("；", rd.BusinessAssumptions)}" : "";
                sb.AppendLine($"- **{rd.Topic}**：採用「{rd.RecommendedOption}」（理由：{rd.Rationale}{assump}）");
            }
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(engDesign))
        {
            sb.AppendLine("### 工程師確認與人工編修之設計說明（完整保留）");
            sb.AppendLine(engDesign);
            sb.AppendLine();
        }

        // -----------------------------------------------------------------
        // 5. 模組職責、依賴及變更邊界（僅列本次正式採納有效模組）
        // -----------------------------------------------------------------
        sb.AppendLine("## 5. 模組職責、依賴及變更邊界");
        sb.AppendLine();
        sb.AppendLine("> 本節僅列出**目前正式採納之有效模組**；歷史已取代或未採納提案均保留於資料庫稽核紀錄，不混入本正式開發規格。");
        sb.AppendLine();
        var aiModByName = (bp?.SuggestedModules ?? []).ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        for (var idx = 0; idx < input.AdoptedModules.Count; idx++)
        {
            var m = input.AdoptedModules[idx];
            sb.AppendLine($"### 5.{idx + 1} `{m.Name}`");
            sb.AppendLine($"- **歸屬分類**：{m.ClassificationLabel}");
            if (aiModByName.TryGetValue(m.Name, out var matchedMod))
            {
                if (!string.IsNullOrWhiteSpace(matchedMod.ModuleRole)) sb.AppendLine($"- **架構角色**：`{matchedMod.ModuleRole}`");
                if (!string.IsNullOrWhiteSpace(matchedMod.Responsibility)) sb.AppendLine($"- **單一核心職責**：{matchedMod.Responsibility}");
                if (!string.IsNullOrWhiteSpace(matchedMod.SharedInterface)) sb.AppendLine($"- **實作／提供之抽象介面**：`{matchedMod.SharedInterface}`");
                if (!string.IsNullOrWhiteSpace(matchedMod.Dependencies)) sb.AppendLine($"- **模組相依方向**：{matchedMod.Dependencies}");
                if (!string.IsNullOrWhiteSpace(matchedMod.Replaceability)) sb.AppendLine($"- **獨立變更與可替換邊界**：{matchedMod.Replaceability}");
                if (matchedMod.CoveredCapabilities.Length > 0) sb.AppendLine($"- **承接必要功能**：{string.Join("、", matchedMod.CoveredCapabilities)}");
            }
            sb.AppendLine($"- **設計考量與依賴說明**：{m.ChangeReason}");
            sb.AppendLine($"- **拆分／不拆分邊界**：{m.NoSplitRationale}");
            sb.AppendLine($"- **重用評估**：{m.ReusePotential}");
            sb.AppendLine();
        }
        sb.AppendLine("- **既有能力查證邊界**：僅比對授權登錄目錄；目錄未查得項目不等於公司不存在，實作前須確認不得重複造輪或誤用未查證外部 API。");
        sb.AppendLine();

        // -----------------------------------------------------------------
        // 6. 介面、方法、輸入輸出及錯誤契約
        // -----------------------------------------------------------------
        sb.AppendLine("## 6. 介面、方法、輸入輸出及錯誤契約");
        sb.AppendLine();
        var hasContracts = false;
        if (bp?.SharedInterfaces is { Length: > 0 })
        {
            hasContracts = true;
            sb.AppendLine("### 共用抽象介面與可替換 Adapter 契約");
            foreach (var sif in bp.SharedInterfaces)
            {
                var adapters = sif.ConcreteAdapters.Length > 0 ? string.Join("、", sif.ConcreteAdapters) : "待實作";
                sb.AppendLine($"- **`{sif.InterfaceName}`**（目的：{sif.BusinessPurpose}）");
                sb.AppendLine($"  - **介面操作**：{sif.ContractOperations}");
                sb.AppendLine($"  - **具體實作模組**：{adapters}");
                sb.AppendLine($"  - **替換邊界**：{sif.ReplaceabilityBoundary}");
                if (sif.UnverifiedCapabilities.Length > 0)
                    sb.AppendLine($"  - **⚠️ 尚待查證外部能力（禁止捏造）**：{string.Join("；", sif.UnverifiedCapabilities)}");
            }
            sb.AppendLine();
        }
        if (bp?.EnumContracts is { Length: > 0 })
        {
            hasContracts = true;
            sb.AppendLine("### 權威列舉定義（Canonical Enums）");
            sb.AppendLine("| 識別 | 列舉名稱 | 權威成員 | 來源 |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var ec in bp.EnumContracts)
                sb.AppendLine($"| `{ec.Id}` | `{ec.Name}` | `{string.Join(" | ", ec.Values)}` | {ec.SourceEvidence} |");
            sb.AppendLine();
        }
        if (bp?.OperationContracts is { Length: > 0 })
        {
            hasContracts = true;
            sb.AppendLine("### 方法／API 操作契約總表（權威契約基準）");
            sb.AppendLine("| 識別 | 所屬模組 | 操作與參數 | 回傳型別 | 允許角色 | 錯誤碼 | 冪等範圍 | 對應能力 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (var op in bp.OperationContracts.Where(o => activeModNames.Count == 0 || activeModNames.Contains(o.OwnerModule)))
            {
                var ps = string.Join(", ", op.Parameters.Select(p => $"{p.Name}: {p.Type}{(p.Required ? "" : "?")}"));
                var asyncPrefix = op.IsAsync ? "async " : "";
                var errs = op.ErrorCodes.Length > 0 ? string.Join(", ", op.ErrorCodes) : "—";
                var idem = string.IsNullOrWhiteSpace(op.IdempotencyScope) ? "—" : $"`{op.IdempotencyScope}`";
                var caps = op.CapabilityIds.Length > 0 ? string.Join(", ", op.CapabilityIds) : "—";
                var role = string.IsNullOrWhiteSpace(op.ActorOrRole) ? "—" : op.ActorOrRole;
                sb.AppendLine($"| `{op.Id}` | `{op.OwnerModule}` | `{asyncPrefix}{op.Name}({ps})` | `{op.ReturnType}` | {role} | `{errs}` | {idem} | {caps} |");
            }
            sb.AppendLine();
        }
        else if (input.AdoptedModules.Count > 0)
        {
            hasContracts = true;
            sb.AppendLine("### 模組介面契約摘要");
            foreach (var m in input.AdoptedModules)
                sb.AppendLine($"- **`{m.Name}`**：{m.InterfaceContract}");
            sb.AppendLine();
        }
        if (bp?.ErrorCodeCatalog is { Length: > 0 })
        {
            hasContracts = true;
            sb.AppendLine("### 統一錯誤碼契約（Error Code Catalog）");
            sb.AppendLine("| 錯誤碼 | 分類 | 可重試 | 語意說明 | 恢復動作 | 來源 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (var ec in bp.ErrorCodeCatalog)
                sb.AppendLine($"| `{ec.Code}` | `{ec.Category}` | {(ec.Retryable ? "是" : "否")} | {ec.Meaning} | {ec.RecoveryAction} | {ec.SourceEvidence} |");
            sb.AppendLine();
        }
        if (!hasContracts)
        {
            sb.AppendLine("- **規格缺口**：目前尚未提供結構化操作契約或錯誤碼定義；AI 開發前須依第 2 節需求補齊明確介面，禁止自行捏造外部 API 簽章。");
            sb.AppendLine();
        }

        // -----------------------------------------------------------------
        // 7. 資料與輸出格式
        // -----------------------------------------------------------------
        sb.AppendLine("## 7. 資料與輸出格式");
        sb.AppendLine();
        var hasDataSection = false;
        if (bp?.Flowchart.InputsAndOutputs is { Length: > 0 })
        {
            hasDataSection = true;
            AppendBullets(sb, "輸入與輸出格式", bp.Flowchart.InputsAndOutputs);
        }
        if (bp?.CoreDataModels is { Length: > 0 })
        {
            hasDataSection = true;
            sb.AppendLine("### 核心資料模型與欄位約束");
            sb.AppendLine("| 實體名稱 | 關鍵欄位與型別 | 關聯 | 檢核與並發約束 |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var dm in bp.CoreDataModels)
                sb.AppendLine($"| `{dm.EntityName}` | {dm.KeyFields} | {dm.Relationships} | {dm.ValidationAndConstraints} |");
            sb.AppendLine();
        }
        if (bp?.DtoContracts is { Length: > 0 })
        {
            hasDataSection = true;
            sb.AppendLine("### 核心 DTO 欄位契約");
            foreach (var dto in bp.DtoContracts)
            {
                sb.AppendLine($"- **`{dto.Name}`**（來源：{dto.SourceEvidence}）");
                if (dto.Fields.Length > 0)
                {
                    sb.AppendLine("  | 欄位 | 型別 | 必填 | 約束 |");
                    sb.AppendLine("  | --- | --- | --- | --- |");
                    foreach (var f in dto.Fields)
                        sb.AppendLine($"  | `{f.Name}` | `{f.Type}` | {(f.Required ? "是" : "否")} | {(string.IsNullOrWhiteSpace(f.Constraints) ? "—" : f.Constraints)} |");
                }
            }
            sb.AppendLine();
        }
        if (bp?.StateLifecycles is { Length: > 0 })
        {
            hasDataSection = true;
            sb.AppendLine("### 狀態生命週期與轉換");
            foreach (var sl in bp.StateLifecycles)
            {
                sb.AppendLine($"- **`{sl.EntityName}`**：`{string.Join(" → ", sl.States)}`（異常回退：{sl.ErrorOrFallbackStates}）");
                foreach (var tr in sl.Transitions)
                    sb.AppendLine($"  - `{tr.FromState}` → `{tr.ToState}`（觸發：{tr.Trigger}{(tr.IsRollback ? "｜失敗回退" : "")}）");
            }
            sb.AppendLine();
        }
        if (!hasDataSection)
        {
            sb.AppendLine("- **規格缺口**：需求未指定額外資料表或固定檔案欄位結構；請依第 2 節需求與第 6 節操作契約定義精簡資料結構，禁止無依據自行引入資料庫或複雜持久化框架。");
            sb.AppendLine();
        }

        // -----------------------------------------------------------------
        // 8. 使用者操作介面需求
        // -----------------------------------------------------------------
        sb.AppendLine("## 8. 使用者操作介面需求");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(bp?.UserScenarios))
        {
            sb.AppendLine("### 使用角色與操作情境");
            sb.AppendLine(bp!.UserScenarios.Trim());
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(bp?.ProposedWorkflowAndSimplification))
        {
            sb.AppendLine("### 操作介面互動與防呆要求");
            sb.AppendLine($"- {bp!.ProposedWorkflowAndSimplification.Trim()}");
            sb.AppendLine("- 操作介面應以使用者易懂之白話標籤呈現參數設定、執行進度、結果摘要與錯誤提示，不應將底層技術術語直接暴露為操作門檻。");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("- **規格缺口**：原始需求未細定畫面版面與欄位細節；請依第 2 節與第 3 節流程提供單純易操作之介面，不得自行捏造未需求之管理後台或複雜權限畫面。");
            sb.AppendLine();
        }

        // -----------------------------------------------------------------
        // 9. 外部設備及系統整合
        // -----------------------------------------------------------------
        sb.AppendLine("## 9. 外部設備及系統整合");
        sb.AppendLine();
        sb.AppendLine($"- **最終交付目標**：{recScope.FinalDeliveryScope}");
        sb.AppendLine($"- **開發期模擬策略**：{recScope.DevTestingApproach}");
        sb.AppendLine($"- **目前整合狀態**：{recScope.LiveIntegrationStatus}");
        if (bp?.Flowchart.ExternalInteractions is { Length: > 0 })
            AppendBullets(sb, "流程圖標示之外部互動", bp.Flowchart.ExternalInteractions);
        if (bp?.SharedInterfaces is { Length: > 0 })
        {
            sb.AppendLine("### 外部設備／工具抽象邊界與待查證規格");
            foreach (var sif in bp.SharedInterfaces)
            {
                var adapters = sif.ConcreteAdapters.Length > 0 ? string.Join("、", sif.ConcreteAdapters) : "待建立獨立實作";
                sb.AppendLine($"- **`{sif.InterfaceName}`**（實作：{adapters}）— {sif.BusinessPurpose}");
                if (sif.UnverifiedCapabilities.Length > 0)
                    sb.AppendLine($"  - **整合規格缺口（禁止捏造指令／API）**：{string.Join("；", sif.UnverifiedCapabilities)}");
            }
            sb.AppendLine();
        }
        else if (!hasExternalNeed)
        {
            sb.AppendLine("- 本案無外部設備、第三方 API 或硬體通訊整合需求。");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("- **規格缺口**：需求涉及外部設備／工具，但尚未取得完整 API／通訊協定／指令手冊；AI 僅能建立抽象介面與模擬測試替身，禁止捏造實際硬體指令或連線參數。");
            sb.AppendLine();
        }

        // -----------------------------------------------------------------
        // 10. 例外處理與安全限制
        // -----------------------------------------------------------------
        sb.AppendLine("## 10. 例外處理與安全限制");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(bp?.SecurityPermissionsAndErrors))
            sb.AppendLine(bp!.SecurityPermissionsAndErrors.Trim());
        else
            sb.AppendLine("- 開發時須落實輸入參數驗證、安全錯誤回報、逾時與斷線復原處理，嚴禁硬編碼帳密、金鑰或跳過授權邊界。");
        sb.AppendLine();
        if (bp?.BusinessInvariants is { Length: > 0 })
        {
            sb.AppendLine("### 業務不變條件與並發保護");
            sb.AppendLine("| 識別 | 作用域 | 規則 | 並發保護 | 需留歷程 | 來源 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (var inv in bp.BusinessInvariants)
                sb.AppendLine($"| `{inv.Id}` | `{inv.Scope}` | {inv.RuleStatement} | {inv.ConcurrencyProtection} | {(inv.RequiresHistoricalLog ? "是" : "否")} | {inv.SourceEvidence} |");
            sb.AppendLine();
        }

        // -----------------------------------------------------------------
        // 11. 開發順序
        // -----------------------------------------------------------------
        sb.AppendLine("## 11. 開發順序");
        sb.AppendLine();
        if (bp?.DevelopmentTasks is { Length: > 0 })
        {
            for (var i = 0; i < bp.DevelopmentTasks.Length; i++)
                sb.AppendLine($"{i + 1}. {bp.DevelopmentTasks[i]}");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("1. 建立第 6、7 節共用抽象介面、資料模型、列舉與錯誤碼契約。");
            sb.AppendLine("2. 依第 5 節建立核心流程編排與領域邏輯模組（僅相依抽象介面）。");
            sb.AppendLine("3. 為各外部設備／工具建立獨立 Adapter 實作與開發期模擬測試替身（Mock／Fake）。");
            sb.AppendLine("4. 建置第 8 節使用者操作介面並串接核心流程。");
            sb.AppendLine("5. 依第 12 節執行完整單元測試、模擬整合測試與異常路徑驗證。");
            sb.AppendLine();
        }

        // -----------------------------------------------------------------
        // 12. 測試案例及驗收標準
        // -----------------------------------------------------------------
        sb.AppendLine("## 12. 測試案例及驗收標準");
        sb.AppendLine();
        if (bp?.AcceptanceAssertions is { Length: > 0 })
        {
            sb.AppendLine("### 結構化驗收測試案例（Given / When / Then）");
            sb.AppendLine("| 識別 | 對應功能／決策 | Given（前置條件） | When（操作觸發） | Then（預期結果） | 預期錯誤碼 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (var a in bp.AcceptanceAssertions)
                sb.AppendLine($"| `{a.Id}` | {a.CapabilityOrDecisionRef} | {a.Given} | {a.When} | {a.Then} | {(string.IsNullOrWhiteSpace(a.ExpectedErrorCode) ? "—" : $"`{a.ExpectedErrorCode}`")} |");
            sb.AppendLine();
        }
        if (bp?.AcceptanceTests is { Length: > 0 })
        {
            AppendBullets(sb, "可執行驗收標準", bp.AcceptanceTests);
        }
        else
        {
            sb.AppendLine("- 正常路徑測試：依第 2、3 節驗證核心功能端對端執行與輸出格式。");
            sb.AppendLine("- 異常與邊界測試：驗證無效參數、外部工具逾時／斷線失敗、錯誤碼回傳與安全復原行為。");
            sb.AppendLine("- 隔離性測試：核心編排模組須可完全透過模擬測試替身完成自動化驗證，不依賴實體硬體連線。");
            sb.AppendLine();
        }

        // -----------------------------------------------------------------
        // 13. 尚待確認的需求與整合阻擋
        // -----------------------------------------------------------------
        sb.AppendLine("## 13. 尚待確認的需求與整合阻擋");
        sb.AppendLine();
        var blockers = new List<string>();
        foreach (var uq in openBlockingQs)
        {
            var tag = uq.BlocksConfirmation ? "[關鍵業務決策未定]" : "[待確認業務項目]";
            var sug = string.IsNullOrWhiteSpace(uq.AiSuggestedOption) ? "" : $"（AI 參考建議：{uq.AiSuggestedOption} — 未經工程師確認，不得視為已定案）";
            blockers.Add($"{tag} {uq.Question}{sug}");
        }
        foreach (var uqa in uncertainQas)
            blockers.Add($"[尚未確認回答] {uqa.QuestionText}（目前狀態：{uqa.Answer} — 不得視為已定案）");
        foreach (var uc in uncoveredCapabilities)
            blockers.Add($"[功能承接缺口／阻擋] `{uc.CapabilityId}` {uc.CapabilityName} 目前無已採納有效模組承接（原對應：{uc.PrimaryModule}，狀態：{uc.CoverageStatus}）。");
        foreach (var ue in unverifiedExternals)
            blockers.Add($"[外部整合規格缺口] {ue}（未取得實際 API／通訊規格前，禁止捏造真實設備指令）。");
        if (qg is not null)
        {
            foreach (var gap in qg.SpecGaps)
            {
                var tier = gap.IsBlocking ? "必須修正" : (gap.EvidenceBasis == "UnresolvedRequirement" ? "待確認" : "建議改善");
                var item = $"[{tier}/{gap.Category}] {gap.Title}：{gap.BlockingReason}（建議：{gap.ConcreteFix}）";
                if (!blockers.Contains(item, StringComparer.Ordinal)) blockers.Add(item);
            }
        }
        foreach (var pItem in input.PendingItems)
        {
            if (!blockers.Any(b => b.Contains(pItem, StringComparison.Ordinal) || pItem.Contains(b, StringComparison.Ordinal)))
                blockers.Add($"[待確認事項] {pItem}");
        }
        if (input.AiWasStale)
            blockers.Add("[分析過期] 需求或附件已變更但尚未重新執行 AI 分析。");

        if (blockers.Count == 0)
            sb.AppendLine("- 目前無未決阻擋項；若後續進入實體設備現場整合，仍須另行核對現場連線環境與實機參數。");
        else
            foreach (var b in blockers.Distinct(StringComparer.Ordinal)) sb.AppendLine($"- {b}");
        sb.AppendLine();

        // -----------------------------------------------------------------
        // 14. AI 必須交付的程式碼、測試及文件
        // -----------------------------------------------------------------
        sb.AppendLine("## 14. AI 必須交付的程式碼、測試及文件");
        sb.AppendLine();
        sb.AppendLine("1. **完整原始碼**：依第 5 節採納模組結構實作所有核心模組、抽象介面與外部 Adapter（每個獨立外部工具維持各自獨立變更邊界）。");
        sb.AppendLine("2. **自動化測試與執行報告**：涵蓋第 12 節所有正常路徑、異常恢復、邊界條件與模擬隔離測試，並附上實際執行通過紀錄。");
        sb.AppendLine("3. **設定與操作說明文件（README）**：含環境需求、建置／執行方式、設定參數說明與模擬模式切換指引。");
        sb.AppendLine("4. **規格對照與缺口揭露清單**：逐項對照第 2 節必要功能與第 13 節尚待確認／整合阻擋項目，誠實揭露已完成與待實機整合範圍。");
        sb.AppendLine();

        // Appendix: Immutable Baseline, AI Model, and SHA-256 Provenance
        sb.AppendLine("### 附錄：版本基線、AI 模型與來源 SHA-256 追溯紀錄");
        sb.AppendLine();
        sb.AppendLine($"- **設計版本**：v{input.VersionNumber}" + (string.IsNullOrWhiteSpace(input.VersionId) ? "" : $"（Version ID: `{input.VersionId}`）"));
        if (!string.IsNullOrWhiteSpace(input.BaselineId))
            sb.AppendLine($"- **設計基準 ID**：`{input.BaselineId}`（類型：`{input.BaselineKind}`）");
        if (!string.IsNullOrWhiteSpace(input.DesignDigest))
            sb.AppendLine($"- **設計快照摘要（SHA-256）**：`{input.DesignDigest}`");
        if (!string.IsNullOrWhiteSpace(input.ConfirmedBy))
            sb.AppendLine($"- **確認者與時間**：`{input.ConfirmedBy}` · `{input.ConfirmedAt}`");
        if (input.BoundAiReport is not null)
        {
            sb.AppendLine($"- **DGX AI 服務與模型**：`{input.BoundAiReport.Provider}` / `{input.BoundAiReport.ModelVersion}`（時間：`{input.BoundAiReport.CapturedAt:O}`）");
            sb.AppendLine($"- **DGX AI 輸入快照摘要**：`{input.BoundAiReport.InputDigest}`");
            if (!string.IsNullOrWhiteSpace(input.AiArtifactDigest))
                sb.AppendLine($"- **DGX AI 報告存證 SHA-256**：`{input.AiArtifactDigest}`");
        }
        if (input.BoundQgReport is not null && qg is not null)
        {
            sb.AppendLine($"- **完整性檢查判定**：`{qg.Verdict}`（模型：`{input.BoundQgReport.ModelVersion}` · 時間：`{input.BoundQgReport.CapturedAt:O}`）");
            if (!string.IsNullOrWhiteSpace(input.QgArtifactDigest))
                sb.AppendLine($"- **檢查報告存證 SHA-256**：`{input.QgArtifactDigest}`");
            if (!string.IsNullOrWhiteSpace(input.QgDecisionNote))
                sb.AppendLine($"- **工程師決策紀錄**：{input.QgDecisionNote}");
        }
        if (input.SourceDocuments.Count > 0)
        {
            sb.AppendLine("- **來源文件與附件清冊**：");
            foreach (var doc in input.SourceDocuments.Where(d => !d.IsSystemGenerated))
                sb.AppendLine($"  - `{doc.FileName}`（v{doc.Version}）｜狀態：`{doc.Status}`｜SHA-256：`{doc.Digest}`");
            foreach (var doc in input.SourceDocuments.Where(d => d.IsSystemGenerated))
                sb.AppendLine($"  - [需求快照] `{doc.FileName}`（v{doc.Version}）｜SHA-256：`{doc.Digest}`");
        }
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine("完成開發後，請提交受控原始碼 ZIP 或 Git 來源與完整 Commit，並附執行說明與自測紀錄進行 AI 程式碼品質審查與獨立人工核准。本平台不會自動部署正式環境。");
        return sb.ToString();
    }

    private static void AppendBullets(System.Text.StringBuilder sb, string heading, string[] items)
    {
        if (items.Length == 0) return;
        sb.AppendLine($"### {heading}");
        foreach (var item in items) sb.AppendLine($"- {item}");
        sb.AppendLine();
    }
}
