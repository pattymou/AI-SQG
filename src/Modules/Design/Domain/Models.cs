using System.Collections.Immutable;
using AI.SQG.SharedKernel;

namespace AI.SQG.Design.Domain;

public enum ArtifactKind { Requirement, FlowDiagram, ArchitectureDiagram, UiSketch, AiOutput, Other }
public enum ArtifactOrigin { Human, Ai, Imported }
public enum ConfirmationStatus { Draft, EngineerConfirmed, Rejected }

public sealed class RequirementIntake
{
    public ProjectId ProjectId { get; }
    public Guid Id { get; }
    public string Text { get; }
    public string SubmittedBy { get; }
    public DateTimeOffset CreatedAt { get; }
    public RequirementIntake(ProjectId projectId, Guid id, string text, string submittedBy, DateTimeOffset createdAt)
    { ProjectId = Contract.Project(projectId); Id = Contract.Id(id); Text = Contract.Text(text); SubmittedBy = Contract.Text(submittedBy); CreatedAt = createdAt; }
}
public sealed record Requirement(ProjectId ProjectId, Guid Id, Guid IntakeId, string LogicalKey, int Version, string Content,
    string ContentDigest, DateTimeOffset CreatedAt);

public sealed class DesignArtifact
{
    public ProjectId ProjectId { get; }
    public Guid Id { get; }
    public Guid IntakeId { get; }
    public Guid? PreviousArtifactId { get; }
    public int Version { get; }
    public ArtifactKind Kind { get; }
    public ArtifactOrigin Origin { get; }
    public string AuthorSubject { get; }
    public string ContentDigest { get; }
    public ArtifactLocation Location { get; }
    public ConfirmationStatus Confirmation { get; }
    public string? ConfirmedBy { get; }
    public DesignArtifact(ProjectId projectId, Guid id, Guid intakeId, int version, ArtifactKind kind, ArtifactOrigin origin,
        string authorSubject, string contentDigest, ArtifactLocation location, ConfirmationStatus confirmation = ConfirmationStatus.Draft,
        string? confirmedBy = null, Guid? previousArtifactId = null)
    {
        ProjectId = Contract.Project(projectId); Id = Contract.Id(id); IntakeId = Contract.Id(intakeId);
        Version = Contract.Version(version); Kind = Contract.Defined(kind); Origin = Contract.Defined(origin);
        AuthorSubject = Contract.Text(authorSubject); ContentDigest = Contract.Digest(contentDigest);
        Location = location ?? throw new ArgumentNullException(nameof(location)); Confirmation = Contract.Defined(confirmation);
        if (confirmation == ConfirmationStatus.EngineerConfirmed) Contract.Text(confirmedBy!);
        if ((version == 1) != (previousArtifactId is null)) throw new ArgumentException("Artifact revisions require a predecessor.");
        if (previousArtifactId is not null) Contract.Id(previousArtifactId.Value);
        PreviousArtifactId = previousArtifactId; ConfirmedBy = confirmedBy;
    }
}
public sealed class ModuleProposal
{
    public ProjectId ProjectId { get; }
    public Guid Id { get; }
    public Guid IntakeId { get; }
    public string Responsibility { get; }
    public string InterfaceContract { get; }
    public string ChangeReason { get; }
    public string ReusePotential { get; }
    public string NoSplitRationale { get; }
    public ModuleClassification ProposedClassification { get; }
    public ModuleProposal(ProjectId projectId, Guid id, Guid intakeId, string responsibility, string interfaceContract,
        string changeReason, string reusePotential, string noSplitRationale, ModuleClassification proposedClassification)
    {
        ProjectId = Contract.Project(projectId); Id = Contract.Id(id); IntakeId = Contract.Id(intakeId);
        Responsibility = Contract.Text(responsibility); InterfaceContract = Contract.Text(interfaceContract);
        ChangeReason = Contract.Text(changeReason); ReusePotential = Contract.Text(reusePotential);
        NoSplitRationale = Contract.Text(noSplitRationale); ProposedClassification = Contract.Defined(proposedClassification);
    }
}
public sealed class DesignVersion
{
    public ProjectId ProjectId { get; }
    public Guid Id { get; }
    public Guid IntakeId { get; }
    public int Version { get; }
    public Guid? PreviousVersionId { get; }
    public ImmutableArray<DesignArtifact> Artifacts { get; }
    public ImmutableArray<ModuleProposal> Proposals { get; }
    public string ContentDigest { get; }
    public DesignVersion(RequirementIntake intake, Guid id, int version, IEnumerable<DesignArtifact> artifacts,
        IEnumerable<ModuleProposal> proposals, Guid? previousVersionId = null)
    {
        ProjectId = intake.ProjectId; IntakeId = intake.Id; Id = Contract.Id(id); Version = Contract.Version(version);
        if ((version == 1) != (previousVersionId is null)) throw new ArgumentException("Design revisions require a predecessor.");
        if (previousVersionId is not null) Contract.Id(previousVersionId.Value);
        PreviousVersionId = previousVersionId; Artifacts = artifacts.ToImmutableArray(); Proposals = proposals.ToImmutableArray();
        if (Artifacts.IsEmpty || Proposals.IsEmpty || Artifacts.Any(a => a.ProjectId != ProjectId || a.IntakeId != IntakeId) ||
            Proposals.Any(p => p.ProjectId != ProjectId || p.IntakeId != IntakeId) ||
            Artifacts.Select(a => a.Id).Distinct().Count() != Artifacts.Length || Proposals.Select(p => p.Id).Distinct().Count() != Proposals.Length)
            throw new ArgumentException("A design snapshot requires distinct artifacts and module proposals from the same intake.");
        ContentDigest = Contract.Hash(new[] { Id.ToString(), IntakeId.ToString(), Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            PreviousVersionId?.ToString() ?? "" }.Concat(Artifacts.OrderBy(a => a.Id).Select(a => Contract.Hash(a.Id.ToString(),
                a.ContentDigest, a.Kind.ToString(), a.Origin.ToString(), a.AuthorSubject, a.Confirmation.ToString(), a.ConfirmedBy ?? "",
                a.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), a.PreviousArtifactId?.ToString() ?? "",
                a.Location.StoreId, a.Location.ObjectKey)))
            .Concat(Proposals.OrderBy(p => p.Id).Select(p => Contract.Hash(p.Id.ToString(), p.Responsibility, p.InterfaceContract,
                p.ChangeReason, p.ReusePotential, p.NoSplitRationale, p.ProposedClassification.ToString()))).ToArray());
    }
}
public sealed class DesignBaseline
{
    public Guid Id { get; }
    public DesignVersion Version { get; }
    public ApprovalReceipt Approval { get; }
    public ReviewScope Scope => Approval.Scope;
    private DesignBaseline(Guid id, DesignVersion version, ApprovalReceipt approval) { Id = id; Version = version; Approval = approval; }
    public static DesignBaseline Freeze(Guid id, DesignVersion version, ApprovalReceipt approval)
    {
        var scope = new ReviewScope(version.ProjectId, version.Id, id, version.ContentDigest);
        approval.Require(ApprovalPurpose.DesignBaseline, id, scope, version.ContentDigest);
        if (approval.Scope.Source is not null || version.Artifacts.Any(a => a.Confirmation != ConfirmationStatus.EngineerConfirmed))
            throw new InvalidOperationException("Human-confirmed artifacts and a design-only human authorization are required.");
        return new(id, version, approval);
    }
}
public sealed class DesignChangeRequest
{
    public ProjectId ProjectId { get; }
    public Guid Id { get; }
    public Guid ConformanceId { get; }
    public Guid PreviousBaselineId { get; }
    public Guid ProposedDesignVersionId { get; }
    public string Reason { get; }
    public Guid? SupersedesRequestId { get; }
    public DesignChangeRequest(ProjectId projectId, Guid id, Guid conformanceId, Guid previousBaselineId,
        Guid proposedDesignVersionId, string reason, Guid? supersedesRequestId = null)
    { ProjectId = Contract.Project(projectId); Id = Contract.Id(id); ConformanceId = Contract.Id(conformanceId);
      PreviousBaselineId = Contract.Id(previousBaselineId); ProposedDesignVersionId = Contract.Id(proposedDesignVersionId);
      Reason = Contract.Text(reason); SupersedesRequestId = supersedesRequestId; }
}
