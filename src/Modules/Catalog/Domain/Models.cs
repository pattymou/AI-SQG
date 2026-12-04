using System.Collections.Immutable;
using AI.SQG.SharedKernel;

namespace AI.SQG.Catalog.Domain;

public sealed record Project(ProjectId Id, string Name);
public sealed record Repository(ProjectId ProjectId, Guid Id, string Name, Uri RemoteUri);
public sealed record Revision(ProjectId ProjectId, Guid Id, Guid RepositoryId, CommitId Commit, DateTimeOffset CapturedAt);
public sealed record Capability(ProjectId ProjectId, Guid Id, Guid ModuleId, string Name, string Version, string ContractDigest);
public sealed record ReuseCandidate(ProjectId ProjectId, Guid Id, Guid SearchId, ProjectId SourceProjectId, Guid SourceModuleId,
    Guid? CapabilityId, string Rationale);

public sealed class Module
{
    public ProjectId ProjectId { get; }
    public Guid Id { get; }
    public Guid LogicalId { get; }
    public string Name { get; }
    public string Version { get; }
    public ModuleClassification Classification { get; }
    public string OwnerSubjectId { get; }
    public string ExternalInterfaces { get; }
    public string MaintenanceRisks { get; }
    private Module(ProjectId project, Guid id, Guid logicalId, string name, string version,
        ModuleClassification classification, string owner, string interfaces, string risks)
    { ProjectId = project; Id = id; LogicalId = logicalId; Name = name; Version = version;
      Classification = classification; OwnerSubjectId = owner; ExternalInterfaces = interfaces; MaintenanceRisks = risks; }
    public static Module CreateInternal(ProjectId project, Guid id, string name, string version, string owner,
        string interfaces, string risks) => new(Contract.Project(project), Contract.Id(id), id, Contract.Text(name),
            Contract.Text(version), ModuleClassification.Internal, Contract.Text(owner), Contract.Text(interfaces), Contract.Text(risks));
    public Module ApplyPromotion(ModulePromotion promotion)
    {
        var p = promotion.Plan;
        if (p.ProjectId != ProjectId || p.ModuleVersionId != Id || p.From != Classification || p.Owner != OwnerSubjectId ||
            p.NewVersion == Version)
            throw new InvalidOperationException("Promotion does not cover this module version and owner.");
        return new(ProjectId, p.NewModuleVersionId, LogicalId, Name, p.NewVersion, p.To, OwnerSubjectId, ExternalInterfaces, MaintenanceRisks);
    }
}
public sealed class ModulePromotionPlan
{
    public ProjectId ProjectId { get; }
    public Guid Id { get; }
    public Guid ModuleVersionId { get; }
    public Guid NewModuleVersionId { get; }
    public ModuleClassification From { get; }
    public ModuleClassification To { get; }
    public string NewVersion { get; }
    public string Owner { get; }
    public string CompatibilityEvidence { get; }
    public ImmutableArray<Guid> EvidenceIds { get; }
    public string Digest { get; }
    public ModulePromotionPlan(ProjectId projectId, Guid id, Guid moduleVersionId, Guid newModuleVersionId,
        ModuleClassification from, ModuleClassification to, string newVersion, string owner,
        string compatibilityEvidence, IEnumerable<Guid> evidenceIds)
    {
        ProjectId = Contract.Project(projectId); Id = Contract.Id(id); ModuleVersionId = Contract.Id(moduleVersionId);
        NewModuleVersionId = Contract.Id(newModuleVersionId); From = Contract.Defined(from); To = Contract.Defined(to);
        NewVersion = Contract.Text(newVersion); Owner = Contract.Text(owner); CompatibilityEvidence = Contract.Text(compatibilityEvidence);
        EvidenceIds = evidenceIds.ToImmutableArray();
        if (newModuleVersionId == moduleVersionId || (int)to != (int)from + 1 || EvidenceIds.IsEmpty ||
            EvidenceIds.Any(x => x == Guid.Empty) || EvidenceIds.Distinct().Count() != EvidenceIds.Length)
            throw new ArgumentException("Promotions are sequential, evidenced, and create a new module version.");
        Digest = Contract.Hash(new[] { ProjectId.Value.ToString(), Id.ToString(), ModuleVersionId.ToString(), NewModuleVersionId.ToString(),
            From.ToString(), To.ToString(), NewVersion, Owner, CompatibilityEvidence }.Concat(EvidenceIds.Order().Select(x => x.ToString())).ToArray());
    }
}
public sealed class ModulePromotion
{
    public ModulePromotionPlan Plan { get; }
    public ApprovalReceipt Approval { get; }
    private ModulePromotion(ModulePromotionPlan plan, ApprovalReceipt approval) { Plan = plan; Approval = approval; }
    public static ModulePromotion Record(ModulePromotionPlan plan, ApprovalReceipt approval)
    {
        if (approval.Scope.ProjectId != plan.ProjectId) throw new InvalidOperationException("Cross-project promotion is forbidden.");
        approval.Require(ApprovalPurpose.ModulePromotion, plan.Id, approval.Scope, plan.Digest);
        return new(plan, approval);
    }
}
public enum RepositoryAuthorization { NotEvaluated, Allowed, Denied }
public enum IndexFreshness { Unknown, Fresh, Stale }
public enum RepositorySearchOutcome { NotQueried, NoMatches, Matches, Failed }
public enum SearchConclusion { NotSearched, NoMatches, MatchesFound, Incomplete, Failed }

public sealed class RepositorySearchObservation
{
    public ProjectId SourceProjectId { get; }
    public Guid RepositoryId { get; }
    public RepositoryAuthorization Authorization { get; }
    public RepositorySearchOutcome Outcome { get; }
    public string? IndexVersion { get; }
    public IndexFreshness Freshness { get; }
    public DateTimeOffset? IndexedAt { get; }
    public string? FailureCode { get; }
    public RepositorySearchObservation(ProjectId sourceProjectId, Guid repositoryId, RepositoryAuthorization authorization,
        RepositorySearchOutcome outcome, string? indexVersion, IndexFreshness freshness, DateTimeOffset? indexedAt, string? failureCode = null)
    {
        SourceProjectId = Contract.Project(sourceProjectId); RepositoryId = Contract.Id(repositoryId);
        Authorization = Contract.Defined(authorization); Outcome = Contract.Defined(outcome); Freshness = Contract.Defined(freshness);
        IndexVersion = indexVersion; IndexedAt = indexedAt; FailureCode = failureCode;
        if (authorization != RepositoryAuthorization.Allowed && outcome != RepositorySearchOutcome.NotQueried)
            throw new ArgumentException("Unauthorized repositories must not be queried.");
        if (outcome == RepositorySearchOutcome.Failed && string.IsNullOrWhiteSpace(failureCode))
            throw new ArgumentException("Failed searches require an explicit failure code.");
        if (outcome is RepositorySearchOutcome.NoMatches or RepositorySearchOutcome.Matches &&
            (string.IsNullOrWhiteSpace(indexVersion) || indexedAt is null))
            throw new ArgumentException("Completed repository searches require an index version and timestamp.");
    }
}
public sealed record CapabilityMatch(ProjectId SourceProjectId, Guid RepositoryId, Guid CapabilityId, string Version, string ContractDigest);
public sealed class CatalogSearchSnapshot
{
    public Guid Id { get; }
    public ProjectId RequestingProjectId { get; }
    public string Query { get; }
    public DateTimeOffset SearchedAt { get; }
    public ImmutableArray<RepositorySearchObservation> Scope { get; }
    public ImmutableArray<CapabilityMatch> Matches { get; }
    public SearchConclusion Conclusion { get; }
    public bool IsCompleteNoMatch => Conclusion == SearchConclusion.NoMatches;
    public CatalogSearchSnapshot(Guid id, ProjectId requestingProjectId, string query, DateTimeOffset at,
        IEnumerable<RepositorySearchObservation> scope, IEnumerable<CapabilityMatch> matches)
    {
        Id = Contract.Id(id); RequestingProjectId = Contract.Project(requestingProjectId); Query = Contract.Text(query); SearchedAt = at;
        Scope = scope.ToImmutableArray(); Matches = matches.ToImmutableArray();
        if (Scope.Select(s => (s.SourceProjectId, s.RepositoryId)).Distinct().Count() != Scope.Length ||
            Scope.Any(s => s.IndexedAt > at))
            throw new ArgumentException("Scope must be distinct and index timestamps cannot be in the future.");
        if (Matches.Any(m => !Scope.Any(s => s.SourceProjectId == m.SourceProjectId && s.RepositoryId == m.RepositoryId &&
                s.Authorization == RepositoryAuthorization.Allowed && s.Outcome == RepositorySearchOutcome.Matches)) ||
            Scope.Any(s => s.Outcome == RepositorySearchOutcome.Matches &&
                !Matches.Any(m => m.SourceProjectId == s.SourceProjectId && m.RepositoryId == s.RepositoryId)))
            throw new ArgumentException("Matches must correspond to successfully queried, authorized scope.");
        Conclusion = Scope.IsEmpty ? SearchConclusion.NotSearched :
            Scope.Any(s => s.Outcome == RepositorySearchOutcome.Failed) ? SearchConclusion.Failed :
            Scope.Any(s => s.Authorization != RepositoryAuthorization.Allowed || s.Outcome == RepositorySearchOutcome.NotQueried ||
                s.Freshness != IndexFreshness.Fresh) ? SearchConclusion.Incomplete :
            Matches.IsEmpty ? SearchConclusion.NoMatches : SearchConclusion.MatchesFound;
    }
}
