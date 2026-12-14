using AI.SQG.SharedKernel;
namespace AI.SQG.Design.Contracts;

public sealed record PreparationDocument(Guid Id,string FileName,int Version,string Digest,string Status,string Text,string[] Unrecognized,string Tool,string ToolVersion,string? HumanSummary,string? ConfirmedBy)
{
    public bool IsSystemGenerated {get;init;}
}
public sealed record SavedQuestionMetadata(string QuestionText,string WhyNeeded,string SourceReference,string? AskedByModel=null,string? AiSuggestedOption=null,string? ImpactSummary=null);
public sealed record PreparationQuestion(string Id,string Prompt,string Reason,string Answer);
public sealed record ProposedModuleInput(string Responsibility,string InterfaceContract,string ChangeReason,string ReusePotential,string NoSplitRationale,string Classification);
public sealed record ModuleDispositionRecord(Guid ProposalId,string ModuleName,string Status,string Action,string[] TargetModuleNames,string Reason,DateTimeOffset UpdatedAt);
public sealed record PreparationState(string SchemaVersion,string InputDigest,DateTimeOffset RecordedAt,bool ReadCompleted,
    PreparationDocument[] Documents,Dictionary<string,string> Answers,PreparationQuestion[] Questions,
    string DesignText,Guid[] ProposalIds,string ProposalDigest,bool Confirmed,string? ConfirmedBy,bool Ready,int Step,string Next)
{
    public string[] PendingItems {get;init;}=[];
    public string[] ApprovalBlockers {get;init;}=[];
    public string? EngineerAcknowledgedBy {get;init;}
    public DateTimeOffset? EngineerAcknowledgedAt {get;init;}
    public string? AiProvider {get;init;}
    public string? AiModelVersion {get;init;}
    public string? AiInputDigest {get;init;}
    public string? AiArtifactKey {get;init;}
    public bool AiAnalysisCurrent {get;init;}
    public bool HasVisualFlowchart {get;init;}
    public string? FlowchartVisualStatus {get;init;}
    public Dictionary<string,SavedQuestionMetadata> QuestionCatalog {get;init;}=[];
    public string? QualityGateVerdict {get;init;}
    public string? QualityGateInputDigest {get;init;}
    public string? QualityGateArtifactKey {get;init;}
    public bool QualityGateCurrent {get;init;}
    public string? QualityGateDecisionNote {get;init;}
    public ModuleDispositionRecord[] ModuleDispositions {get;init;}=[];
    public string[] OriginalAiModuleSnapshot {get;init;}=[];
    public string? DesignScope {get;init;}
    public string? DesignScopeConfirmedBy {get;init;}
    public DateTimeOffset? DesignScopeConfirmedAt {get;init;}
    public string[] ActiveAiQuestionIds {get;init;}=[];
}
public sealed record PreparationEdit(string Action,Dictionary<string,string>? Answers=null,Dictionary<string,string>? DocumentNotes=null,string? DesignText=null,Guid[]? ProposalIds=null,bool Confirm=false,int? Step=null,string[]? ReviewedDocuments=null)
{
    public ProposedModuleInput[]? SeedModules {get;init;}
    public string? AiProvider {get;init;}
    public string? AiModelVersion {get;init;}
    public string? AiInputDigest {get;init;}
    public string? AiArtifactKey {get;init;}
    public bool AiAnalysisCurrent {get;init;}
    public bool HasVisualFlowchart {get;init;}
    public string? FlowchartVisualStatus {get;init;}
    public bool AllowLocalFallback {get;init;}
    public Guid? ReplaceProposalId {get;init;}
    public ProposedModuleInput? ReplacementModule {get;init;}
    public Dictionary<string,SavedQuestionMetadata>? QuestionCatalogUpdates {get;init;}
    public string? QualityGateVerdict {get;init;}
    public string? QualityGateInputDigest {get;init;}
    public string? QualityGateArtifactKey {get;init;}
    public bool QualityGateCurrent {get;init;}
    public string? QualityGateDecisionNote {get;init;}
    public ModuleDispositionRecord[]? ModuleDispositionUpdates {get;init;}
    public string[]? OriginalAiModuleSnapshotUpdate {get;init;}
    public string? DesignScope {get;init;}
    public string[]? ActiveAiQuestionIdsUpdate {get;init;}
}
public interface IDesignPreparation
{
    PreparationState Read(IDataSession session,Guid project,Guid intake);
    void Edit(IDataSession session,Guid project,Guid intake,PreparationEdit edit);
    void RequireReady(IDataSession session,Guid project,Guid intake,Guid[] proposals);
}
