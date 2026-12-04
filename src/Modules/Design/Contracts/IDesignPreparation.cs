using AI.SQG.SharedKernel;
namespace AI.SQG.Design.Contracts;

public sealed record PreparationDocument(Guid Id,string FileName,int Version,string Digest,string Status,string Text,string[] Unrecognized,string Tool,string ToolVersion,string? HumanSummary,string? ConfirmedBy);
public sealed record PreparationQuestion(string Id,string Prompt,string Reason,string Answer);
public sealed record PreparationState(string SchemaVersion,string InputDigest,DateTimeOffset RecordedAt,bool ReadCompleted,
    PreparationDocument[] Documents,Dictionary<string,string> Answers,PreparationQuestion[] Questions,
    string DesignText,Guid[] ProposalIds,string ProposalDigest,bool Confirmed,string? ConfirmedBy,bool Ready,int Step,string Next)
{
    public string[] PendingItems {get;init;}=[];
    public string[] ApprovalBlockers {get;init;}=[];
    public string? EngineerAcknowledgedBy {get;init;}
    public DateTimeOffset? EngineerAcknowledgedAt {get;init;}
}
public sealed record PreparationEdit(string Action,Dictionary<string,string>? Answers=null,Dictionary<string,string>? DocumentNotes=null,string? DesignText=null,Guid[]? ProposalIds=null,bool Confirm=false,int? Step=null,string[]? ReviewedDocuments=null);
public interface IDesignPreparation
{
    PreparationState Read(IDataSession session,Guid project,Guid intake);
    void Edit(IDataSession session,Guid project,Guid intake,PreparationEdit edit);
    void RequireReady(IDataSession session,Guid project,Guid intake,Guid[] proposals);
}
