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
    string ValidationAndConstraints);

public sealed record AiStateLifecycleSpec(
    string EntityName,
    string[] States,
    string[] AllowedTransitions,
    string ErrorOrFallbackStates);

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
}

public sealed record DesignMaturityEvaluation(
    string Verdict,
    string[] BlockingReasons,
    AiSpecGapFinding[] NormalizedSpecGaps,
    string MaturityScopeDisclosure,
    bool HasVerifiedBlocker);

// Pure deterministic maturity verdict policy (Rules A, B, C, D, E):
// LLM supplies structured findings & evidence; final blocking/verdict rules are enforced deterministically here.
public static class DesignMaturityGateEvaluator
{
    public const string ScopeCoreWithMockableExternals = "CoreWithMockableExternals";
    public const string ScopeFullLiveIntegrationRequired = "FullLiveIntegrationRequired";

    public static string NormalizeScope(string? scope) =>
        string.Equals(scope?.Trim(), ScopeFullLiveIntegrationRequired, StringComparison.OrdinalIgnoreCase)
            ? ScopeFullLiveIntegrationRequired
            : ScopeCoreWithMockableExternals;

    public static DesignMaturityEvaluation Evaluate(
        string? designScope,
        IReadOnlyList<AiModuleOverlapFinding> overlaps,
        IReadOnlyList<AiAnswerConsistencyFinding> consistency,
        IReadOnlyList<AiSpecGapFinding> specGaps,
        IReadOnlyList<AiCapabilityCoverageFinding> coverageFindings,
        bool hasUnbackedRawBlockers = false)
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
            // Rule A vs Rule C: External API details unverified
            else if (basis == "ExternalSpecPending")
            {
                if (scope == ScopeFullLiveIntegrationRequired || !g.HasPortAdapterIsolation)
                {
                    // Rule C: Scope demands live integration now OR lacks Port/Adapter isolation -> BLOCK!
                    isBlocking = true;
                    if (sev is "Low" or "Medium") sev = "High";
                }
                else
                {
                    // Rule A: Core design has explicit Port/Adapter isolation + Mockable contract -> non-blocking REVIEW_REQUIRED with explicit disclosure!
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

        var hasVerifiedBlocker = blockingOverlaps.Length > 0 || blockingAnswers.Length > 0 || blockingGaps.Length > 0 || blockingCoverage.Length > 0;

        string verdict;
        string disclosure = "";
        if (hasVerifiedBlocker)
        {
            verdict = "NEEDS_REVISION";
            if (scope == ScopeFullLiveIntegrationRequired && blockingGaps.Any(g => g.EvidenceBasis == "ExternalSpecPending"))
                disclosure = "本案設計範圍要求完成實際外部系統／設備整合，必要外部 API 契約尚未取得，依 Fail-Closed 原則維持 NEEDS_REVISION，不得假裝整合已就緒。";
            else if (blockingGaps.Any(g => g.InvolvesUndefinedSafetyControl))
                disclosure = "偵測到安全、門禁或實體設備控制等高風險操作之安全行為／必要規格未定義，已阻擋受影響範圍之封存。";
        }
        else
        {
            var hasAdvisoryOrPending = normalizedGaps.Count > 0 || overlaps.Count > 0 ||
                                       consistency.Any(c => c.FindingType is "Unresolved" or "Ambiguous") ||
                                       coverageFindings.Any(c => c.CoverageStatus != "Covered") ||
                                       hasUnbackedRawBlockers;
            verdict = hasAdvisoryOrPending ? "REVIEW_REQUIRED" : "PASS";
            if (verdict == "REVIEW_REQUIRED" && hasExternalPendingMockable)
                disclosure = "限定範圍之核心設計可先以明確標示之 Mock 啟動開發（外部依賴已透過共用介面與 Adapter 隔離）；未取得之外部 API 規格仍待查證，本判定不代表實際外部整合已通過。";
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
