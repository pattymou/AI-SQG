using AI.SQG.SharedKernel;

namespace AI.SQG.Design.Contracts;

public sealed record PreparedDesign(Guid VersionId, int Version, string Digest, string SubmittedBy);
public sealed record VersionInfo(Guid Id,int Version,string Digest,Guid? Baseline);
public sealed record DownloadedArtifact(byte[] Content,string FileName);
public sealed record GuidanceSection(string Title,string Status,string Evidence,string Advice);
public sealed record DesignGuidance(string SchemaVersion,string InputDigest,string AiStatus,Guid[] ProposalIds,
    IReadOnlyList<GuidanceSection> Sections,string[] ReusableCapabilities,string Architecture,DateTimeOffset CreatedAt);
public sealed record IntakeDetails(string Text,string Submitter,IReadOnlyList<DesignArtifactSummary> Artifacts,
    IReadOnlyList<ModuleProposalSummary> Proposals,IReadOnlyList<VersionInfo> Versions);
public interface IDesignDrafts
{
    Guid Start(IDataSession session, Guid project, string requirement);
    PreparedDesign Prepare(IDataSession session, Guid project, Guid intake, Guid[] proposalIds);
    void Freeze(IDataSession session, Guid project, Guid intake, Guid version, Guid baseline, ApprovalReceipt approval);
    EngineerDesignBasis FreezeEngineer(IDataSession session,Guid project,Guid intake,PreparedDesign version,Guid baseline,PreparationState confirmation);
    Task AnalyzeAsync(IDataSession session,Guid project,Guid intake,CancellationToken cancellationToken);
    Guid Attach(IDataSession session,Guid project,Guid intake,string kind,string extension,byte[] bytes,Guid? previous,string? originalName=null);
    void AddProposal(IDataSession session,Guid project,Guid intake,string responsibility,string contract,string reason,string reuse,string noSplit,string classification);
    IntakeDetails Read(IDataSession session,Guid project,Guid intake);
    DownloadedArtifact Download(IDataSession session,Guid project,Guid intake,Guid artifact);
    DesignGuidance Guidance(IDataSession session,Guid project,Guid intake);
    bool GuidanceIsCurrent(IDataSession session,Guid project,Guid intake);
    void ReviseText(IDataSession session,Guid project,Guid intake,string text);
    DownloadedArtifact ExportApproved(IDataSession session,Guid project,Guid intake,Guid baseline);
    Guid RecordAiAnalysis(IDataSession session,Guid project,Guid intake,string authorSubject,string digest,ArtifactLocation location);
}
