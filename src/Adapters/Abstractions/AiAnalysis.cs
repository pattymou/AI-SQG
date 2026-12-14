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

    public sealed record RecommendedDesignScope(
        string RecommendedScope,
        string ScopeTitle,
        string FunctionalScopeSummary,
        string ExternalBoundaryNote,
        bool NeedsBusinessClarification,
        string ClarificationPrompt);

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
                "");
        }

        if (hint.ExplicitlyDemandsLiveIntegration)
        {
            return new RecommendedDesignScope(
                ScopeFullLiveIntegrationRequired,
                "建議範圍：包含真實外部系統／設備整合",
                funcSummary,
                $"原始需求明確要求與真實外部系統／設備串接（涉及：{extDesc}）。系統不會自行降級為模擬（Mock）；外部通訊或 API 規格尚未確認前，將依 Fail-Closed 原則保留真實整合驗收門檻。",
                true,
                "若本版實際僅需先完成核心程式並以模擬介面（Mock）先行驗證，請展開下方「調整開發範圍」改選核心開發範圍。");
        }

        return new RecommendedDesignScope(
            ScopeCoreWithMockableExternals,
            "建議範圍：先完成核心功能開發，外部介面以模擬器（Mock）隔離驗證",
            funcSummary,
            $"本案涉及外部介面或設備互動（{extDesc}）。建議本版先以標準抽象介面隔離外部依賴並完成核心功能與模擬驗證，待外部實際規格與連線環境齊備後再進行真實整合驗收（不會假設真實外部整合已完成）。",
            true,
            "若本版交付即必須完成真實外部系統／設備連線實測，請展開下方「調整開發範圍」切換為「包含真實外部系統整合」。");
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
