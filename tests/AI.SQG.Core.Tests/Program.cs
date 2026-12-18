using System.Security.Claims;
using System.Collections.Immutable;
using AI.SQG.SharedKernel;
using AI.SQG.Catalog.Domain;
using AI.SQG.Design.Domain;
using AI.SQG.Reviews.Domain;
using AI.SQG.Governance.Domain;
using AI.SQG.Adapters.Abstractions;
using AI.SQG.Adapters.Disabled;
using CatalogModule = AI.SQG.Catalog.Domain.Module;

var checks = new List<(string Name, Func<Task> Run)>();
void Check(string name, Action action) => checks.Add((name, () => { action(); return Task.CompletedTask; }));
void Assert(bool condition, string? message = null) { if (!condition) throw new Exception(message ?? "Assertion failed."); }
void Reject<T>(Action action) where T : Exception
{
    try { action(); } catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}
var now = new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
var project = new ProjectId(Guid.NewGuid());
var digest = new string('a', 64);
var intake = new RequirementIntake(project, Guid.NewGuid(), "Collect a device status and produce a report.", "engineer", now);
var location = new ArtifactLocation("fixture-store", "evidence/example.json");
var artifact = new DesignArtifact(project, Guid.NewGuid(), intake.Id, 1, ArtifactKind.ArchitectureDiagram,
    ArtifactOrigin.Ai, "fixture-model", digest, location, ConfirmationStatus.EngineerConfirmed, "engineer");
var proposal = new ModuleProposal(project, Guid.NewGuid(), intake.Id, "Status collection", "ReadStatus",
    "Device APIs may change independently", "No authorized similar assets yet", "Keep the small formatter inside this module",
    ModuleClassification.Internal);
var version = new DesignVersion(intake, Guid.NewGuid(), 1, [artifact], [proposal]);
var baselineId = Guid.NewGuid();
var designScope = new ReviewScope(project, version.Id, baselineId, version.ContentDigest);
var source = new SourceRevision(Guid.NewGuid(), Guid.NewGuid(), new CommitId(new string('b', 40)));
var codeScope = new ReviewScope(project, version.Id, baselineId, version.ContentDigest, source);
ClaimsPrincipal Actor(string subject, bool human = true, bool permitted = true, bool authenticated = true) =>
    new(new ClaimsIdentity(new[] {
        new Claim(ClaimTypes.NameIdentifier, subject, ClaimValueTypes.String, "fixture-issuer"),
        new Claim("actor_type", human ? "human" : "service", ClaimValueTypes.String, "fixture-issuer"),
        new Claim("test_permission", permitted ? "allowed" : "denied", ClaimValueTypes.String, "fixture-issuer")
    }, authenticated ? "fixture-authentication" : null));
ApprovalReceipt Approve(ApprovalPurpose purpose, Guid target, ReviewScope scope, string snapshot,
    string actor, IEnumerable<ApprovalReceipt>? prerequisites = null, DateTimeOffset? at = null)
{
    var request = new ApprovalRequest(Guid.NewGuid(), purpose, target, scope, snapshot, "engineer",
        HumanDecision.Approved, "Synthetic fixture; no real authorization", prerequisites);
    return Approval.Record(request, Actor(actor), new FixtureAuthority(), at ?? now).ToReceipt();
}
var g1 = Approve(ApprovalPurpose.DesignBaseline, baselineId, designScope, version.ContentDigest, "design-reviewer");
var baseline = DesignBaseline.Freeze(baselineId, version, g1);
var rules = new[] { Guid.NewGuid() };
var run2 = ReviewRun.Start(Guid.NewGuid(), Guid.NewGuid(), GateType.Gate2, codeScope, 1, rules, digest, now, g1);
run2.Complete(digest, now.AddMinutes(1));
var g2 = Approve(ApprovalPurpose.Gate2, run2.Id, codeScope, run2.SnapshotDigest, "quality-reviewer", [g1], now.AddMinutes(2));
var run3 = ReviewRun.Start(Guid.NewGuid(), Guid.NewGuid(), GateType.Gate3, codeScope, 1, rules, digest, now.AddMinutes(3), g2);
run3.Complete(digest, now.AddMinutes(4));
var g3 = Approve(ApprovalPurpose.Gate3, run3.Id, codeScope, run3.SnapshotDigest, "independent-rd", [g2], now.AddMinutes(5));
var gates = new[] { g1, g2, g3 };
var findingId = Guid.NewGuid();
var finding = new Finding(project, findingId, run2.Id, rules[0], "Operation recovery is unclear", Severity.High, Certainty.Verified);
Evidence EvidenceFor(ProjectId? p = null, Guid? f = null, EvidenceKind kind = EvidenceKind.Screenshot, string? path = null, int? line = null) =>
    new(p ?? project, Guid.NewGuid(), f ?? findingId, kind, "fixture-recording", location, digest,
        "Synthetic evidence", now, path, line);
var evidence = EvidenceFor();

Check("Full SHA-1 is normalized", () => Assert(new CommitId(new string('A', 40)).Value == new string('a', 40)));
Check("Full SHA-256 is accepted", () => Assert(new CommitId(new string('b', 64)).Value.Length == 64));
Check("Short commit rejected", () => Reject<ArgumentException>(() => _ = new CommitId("abcdef1")));
Check("Branch name rejected", () => Reject<ArgumentException>(() => _ = new CommitId("main")));
Check("Non-hex commit rejected", () => Reject<ArgumentException>(() => _ = new CommitId(new string('z', 40))));
Check("Missing commit rejected", () => Reject<ArgumentException>(() => _ = new CommitId(null!)));
Check("Search default means not searched", () => Assert(default(SearchCoverage) == SearchCoverage.NotSearched));
RepositorySearchObservation Observation(RepositorySearchOutcome outcome = RepositorySearchOutcome.NoMatches,
    RepositoryAuthorization authorization = RepositoryAuthorization.Allowed, IndexFreshness freshness = IndexFreshness.Fresh) =>
    new(project, source.RepositoryId, authorization, outcome, "index-v1", freshness, now.AddMinutes(-1),
        outcome == RepositorySearchOutcome.Failed ? "timeout" : null);
CatalogSearchSnapshot Search(RepositorySearchObservation observation) => new(Guid.NewGuid(), project, "device status", now, [observation], []);
Check("No match requires complete fresh authorized scope", () => Assert(Search(Observation()).IsCompleteNoMatch));
Check("Evidence snapshot is detached from mutable source", () =>
{
    var list = new List<Evidence> { evidence }; var snapshot = new FindingSnapshot(finding, list); list.Clear();
    Assert(snapshot.Evidence.Length == 1);
});
Check("Verified finding retains evidence", () => Assert(new FindingSnapshot(finding, [evidence]).Evidence.Length == 1));
Check("Verified finding without evidence rejected", () => Reject<ArgumentException>(() => _ = new FindingSnapshot(finding, [])));
Check("Non-code finding with screenshot and no path is valid", () => Assert(new FindingSnapshot(finding, [evidence]).Finding.FilePath is null));
Check("Code evidence may omit line number", () => Assert(EvidenceFor(kind: EvidenceKind.ProgramFile, path: "src/example.cs").StartLine is null));
Check("Nonpositive line rejected", () => Reject<ArgumentException>(() => _ = EvidenceFor(path: "src/example.cs", line: 0)));
Check("Cross-project evidence rejected", () => Reject<ArgumentException>(() => _ = new FindingSnapshot(finding, [EvidenceFor(new(Guid.NewGuid()))])));
Check("Wrong finding evidence rejected", () => Reject<ArgumentException>(() => _ = new FindingSnapshot(finding, [EvidenceFor(f: Guid.NewGuid())])));
Check("Insufficient information stays distinct from inference", () =>
{
    var pending = new Finding(project, Guid.NewGuid(), run2.Id, rules[0], "Need operation evidence", Severity.High, Certainty.InsufficientInformation);
    var inferred = new Finding(project, Guid.NewGuid(), run2.Id, rules[0], "Possible recovery issue", Severity.High, Certainty.Inferred);
    Assert(new FindingSnapshot(pending, []).Finding.Certainty != new FindingSnapshot(inferred, []).Finding.Certainty);
});
ApprovalRequest Request() => new(Guid.NewGuid(), ApprovalPurpose.DesignBaseline, baselineId, designScope, version.ContentDigest,
    "engineer", HumanDecision.Approved, "Fixture");
Check("AI or service identity cannot approve", () => Reject<UnauthorizedAccessException>(() =>
    _ = Approval.Record(Request(), Actor("model", human: false), new FixtureAuthority(), now)));
Check("Unauthenticated identity rejected", () => Reject<UnauthorizedAccessException>(() =>
    _ = Approval.Record(Request(), Actor("reviewer", authenticated: false), new FixtureAuthority(), now)));
Check("Invalid snapshot digest rejected", () => Reject<ArgumentException>(() =>
    _ = new ApprovalRequest(Guid.NewGuid(), ApprovalPurpose.DesignBaseline, baselineId, designScope, "unbound", "engineer", HumanDecision.Approved, "Fixture")));
Check("Empty approval target rejected", () => Reject<ArgumentException>(() =>
    _ = new ApprovalRequest(Guid.NewGuid(), ApprovalPurpose.DesignBaseline, Guid.Empty, designScope, digest, "engineer", HumanDecision.Approved, "Fixture")));
Check("Decision binds exact target and digest", () => Assert(g1.TargetId == baselineId && g1.SnapshotDigest == version.ContentDigest));
var adapters = new DisabledAdapters();
checks.Add(("Every external adapter is disabled", async () =>
{
    var ai = await adapters.AdviseAsync(new(project, Guid.NewGuid(), "fixture"), default);
    var git = await adapters.ReadAsync(new(project, source.RepositoryId, source.Commit), default);
    var request = new ToolExecutionRequest(project, source.RevisionId, Guid.NewGuid());
    var test = await adapters.RunAsync(request, default); var scan = await adapters.ScanAsync(request, default);
    Assert(new[] { ai, git, test, scan }.All(r => r.Status == AdapterStatus.Disabled && r.OutputDigest is null &&
        r.Artifacts.IsEmpty && r.SchemaVersion == "1.0" && r.InputDigest.Length == 64 && r.ToolVersion.Length > 0));
}));
Check("Disabled adapter respects cancellation", () =>
{
    using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
    Reject<OperationCanceledException>(() => adapters.ReadAsync(new(project, source.RepositoryId, source.Commit), cancellation.Token).GetAwaiter().GetResult());
});

// M0 revision requirements and failure cases.
Check("Text-only intake requires no repository or diagram", () => Assert(intake.Text.Length > 0 && intake.Id != Guid.Empty));
Check("First program can propose modules without existing assets", () =>
    Assert(proposal.IntakeId == intake.Id && proposal.ChangeReason.Length > 0 && proposal.NoSplitRationale.Length > 0));
Check("AI draft defaults to unconfirmed", () =>
{
    var draft = new DesignArtifact(project, Guid.NewGuid(), intake.Id, 1, ArtifactKind.AiOutput, ArtifactOrigin.Ai, "model", digest, location);
    var draftVersion = new DesignVersion(intake, Guid.NewGuid(), 1, [draft], [proposal]);
    var id = Guid.NewGuid(); var scope = new ReviewScope(project, draftVersion.Id, id, draftVersion.ContentDigest);
    var proof = Approve(ApprovalPurpose.DesignBaseline, id, scope, draftVersion.ContentDigest, "reviewer");
    Reject<InvalidOperationException>(() => _ = DesignBaseline.Freeze(id, draftVersion, proof));
});
Check("Confirmed design freezes exact artifact/proposal snapshot", () =>
    Assert(baseline.Version.ContentDigest == version.ContentDigest && baseline.Approval.ApprovalId == g1.ApprovalId));
Check("Submitter cannot self-approve", () => Reject<UnauthorizedAccessException>(() =>
    _ = Approval.Record(Request(), Actor("engineer"), new FixtureAuthority(), now)));
Check("Unauthorized authenticated human rejected", () => Reject<UnauthorizedAccessException>(() =>
    _ = Approval.Record(Request(), Actor("reviewer", permitted: false), new FixtureAuthority(), now)));
Check("Default production boundary denies every decision", () => Reject<UnauthorizedAccessException>(() =>
    _ = Approval.Record(Request(), Actor("reviewer"), new DenyAllApprovalAuthority(), now)));
Check("Approval evidence cannot be directly constructed by client code", () =>
{
    Assert(typeof(ApprovalReceipt).GetConstructors().Length == 0 && typeof(Approval).GetConstructors().Length == 0);
    var friends = typeof(ApprovalReceipt).Assembly.GetCustomAttributes(typeof(System.Runtime.CompilerServices.InternalsVisibleToAttribute), false)
        .Cast<System.Runtime.CompilerServices.InternalsVisibleToAttribute>().Select(a => a.AssemblyName).ToArray();
    Assert(friends.SequenceEqual(new[] { "AI.SQG.Governance.Domain" }));
});
Check("Frozen design and governance snapshots expose no public setters", () =>
{
    var types = new[] { typeof(DesignBaseline), typeof(DesignVersion), typeof(DesignArtifact), typeof(ApprovalReceipt),
        typeof(RiskAcceptance), typeof(FinalReleaseDecision), typeof(ReviewRun), typeof(CatalogSearchSnapshot) };
    Assert(types.SelectMany(t => t.GetProperties()).All(p => p.SetMethod?.IsPublic != true));
});
Check("Authenticated actor without subject identifier rejected", () =>
{
    var actor = new ClaimsPrincipal(new ClaimsIdentity(new[] {
        new Claim("actor_type", "human", ClaimValueTypes.String, "fixture-issuer"),
        new Claim("test_permission", "allowed", ClaimValueTypes.String, "fixture-issuer") }, "fixture-authentication"));
    Reject<UnauthorizedAccessException>(() => _ = Approval.Record(Request(), actor, new FixtureAuthority(), now));
});
Check("Rejected decision cannot issue a receipt", () =>
{
    var request = new ApprovalRequest(Guid.NewGuid(), ApprovalPurpose.DesignBaseline, baselineId, designScope,
        version.ContentDigest, "engineer", HumanDecision.Rejected, "Missing evidence");
    Reject<InvalidOperationException>(() => _ = Approval.Record(request, Actor("reviewer"), new FixtureAuthority(), now).ToReceipt());
});
Check("Evidence supports all seven categories without requiring code lines", () =>
{
    foreach (var kind in Enum.GetValues<EvidenceKind>())
        Assert(new FindingSnapshot(finding, [EvidenceFor(kind: kind, path: kind == EvidenceKind.ProgramFile ? "src/example.cs" : null)]).Evidence.Length == 1);
});
Check("Finding must identify an exact rule version", () => Reject<ArgumentException>(() =>
    _ = new Finding(project, Guid.NewGuid(), run2.Id, Guid.Empty, "Unknown rule", Severity.High, Certainty.Inferred)));
Check("Controlled evidence path traversal rejected", () => Reject<ArgumentException>(() => _ = new ArtifactLocation("fixture-store", "../secret")));
Check("Different design baseline cannot reuse approval", () =>
{
    var other = new ReviewScope(project, version.Id, Guid.NewGuid(), version.ContentDigest, source);
    Reject<InvalidOperationException>(() => _ = ReviewRun.Start(Guid.NewGuid(), Guid.NewGuid(), GateType.Gate2, other, 1, rules, digest, now, g1));
});
Check("Different commit cannot reuse Gate 2 approval for Gate 3", () =>
{
    var otherSource = new SourceRevision(Guid.NewGuid(), source.RepositoryId, new CommitId(new string('c', 40)));
    var other = new ReviewScope(project, version.Id, baselineId, version.ContentDigest, otherSource);
    Reject<InvalidOperationException>(() => _ = ReviewRun.Start(Guid.NewGuid(), Guid.NewGuid(), GateType.Gate3, other, 1, rules, digest, now.AddMinutes(3), g2));
});
Check("Gate 2 requires fixed source", () => Reject<ArgumentException>(() =>
    _ = ReviewRun.Start(Guid.NewGuid(), Guid.NewGuid(), GateType.Gate2, designScope, 1, rules, digest, now, g1)));
Check("Gate 3 requires prior quality approval", () => Reject<InvalidOperationException>(() =>
    _ = ReviewRun.Start(Guid.NewGuid(), Guid.NewGuid(), GateType.Gate3, codeScope, 1, rules, digest, now)));
Check("Completed review cannot overwrite result", () => Reject<InvalidOperationException>(() => run2.Complete(new string('d', 64), now.AddMinutes(2))));
Check("Completed review cannot be changed to failed", () => Reject<InvalidOperationException>(() => run2.Fail(digest, now.AddMinutes(2))));
Check("Resubmission preserves original and predecessor", () =>
{
    var next = ReviewRun.Start(Guid.NewGuid(), run2.ReviewCaseId, GateType.Gate2, codeScope, 2, rules, digest, now.AddMinutes(6), g1, run2);
    Assert(next.PreviousRunId == run2.Id && next.Version == 2 && run2.Status == RunStatus.Completed && next.Status == RunStatus.Running);
});
Check("Cross-case resubmission rejected", () => Reject<ArgumentException>(() =>
    _ = ReviewRun.Start(Guid.NewGuid(), Guid.NewGuid(), GateType.Gate2, codeScope, 2, rules, digest, now.AddMinutes(6), g1, run2)));
checks.Add(("Concurrent completion records exactly one result", async () =>
{
    var run = ReviewRun.Start(Guid.NewGuid(), Guid.NewGuid(), GateType.Gate2, codeScope, 1, rules, digest, now, g1);
    var accepted = 0;
    await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
    {
        try { run.Complete(digest, now.AddMinutes(1)); Interlocked.Increment(ref accepted); }
        catch (InvalidOperationException) { }
    })));
    Assert(accepted == 1 && run.Status == RunStatus.Completed && run.ResultDigest == digest);
}));
Check("Failed search is not a no-match result", () => Assert(!Search(Observation(RepositorySearchOutcome.Failed)).IsCompleteNoMatch));
Check("Unauthorized repository remains incomplete", () => Assert(Search(Observation(RepositorySearchOutcome.NotQueried, RepositoryAuthorization.Denied)).Conclusion == SearchConclusion.Incomplete));
Check("Stale index cannot establish no similar capability", () => Assert(!Search(Observation(freshness: IndexFreshness.Stale)).IsCompleteNoMatch));
Check("Empty search scope is not searched, not no-match", () => Assert(new CatalogSearchSnapshot(Guid.NewGuid(), project, "query", now, [], []).Conclusion == SearchConclusion.NotSearched));
Check("Unauthorized query result is rejected", () => Reject<ArgumentException>(() =>
    _ = Observation(RepositorySearchOutcome.NoMatches, RepositoryAuthorization.Denied)));
var module = CatalogModule.CreateInternal(project, Guid.NewGuid(), "Status", "1", "owner", "Device API", "Firmware changes");
ModulePromotionPlan PromotionPlan(CatalogModule m) => new(project, Guid.NewGuid(), m.Id, Guid.NewGuid(), m.Classification,
    (ModuleClassification)((int)m.Classification + 1), m.Version + ".1", m.OwnerSubjectId, "Compatibility fixtures", [evidence.Id]);
var plan = PromotionPlan(module);
Check("New module is internal even when AI proposes sharing", () => Assert(module.Classification == ModuleClassification.Internal));
Check("Promotion cannot use a design approval", () => Reject<InvalidOperationException>(() => _ = ModulePromotion.Record(plan, g1)));
Check("Promotion needs evidence", () => Reject<ArgumentException>(() =>
    _ = new ModulePromotionPlan(project, Guid.NewGuid(), module.Id, Guid.NewGuid(), ModuleClassification.Internal,
        ModuleClassification.SharedCandidate, "2", "owner", "Compatibility", [])));
Check("Cannot skip directly to formally shared", () => Reject<ArgumentException>(() =>
    _ = new ModulePromotionPlan(project, Guid.NewGuid(), module.Id, Guid.NewGuid(), ModuleClassification.Internal,
        ModuleClassification.Shared, "2", "owner", "Compatibility", [evidence.Id])));
Check("Only exact authorized promotions reach formally shared", () =>
{
    var proof = Approve(ApprovalPurpose.ModulePromotion, plan.Id, codeScope, plan.Digest, "asset-reviewer");
    var candidate = module.ApplyPromotion(ModulePromotion.Record(plan, proof));
    var sharedPlan = PromotionPlan(candidate);
    var sharedProof = Approve(ApprovalPurpose.ModulePromotion, sharedPlan.Id, codeScope, sharedPlan.Digest, "asset-reviewer");
    var shared = candidate.ApplyPromotion(ModulePromotion.Record(sharedPlan, sharedProof));
    Assert(shared.Classification == ModuleClassification.Shared && shared.LogicalId == module.LogicalId &&
        module.Classification == ModuleClassification.Internal && shared.Id != module.Id);
});
var riskId = Guid.NewGuid();
var expiry = now.AddHours(1);
var riskDigest = RiskAcceptance.ComputeDigest(riskId, findingId, codeScope, "Temporary limit", "Supervised operation", "Any firmware change", expiry);
var riskProof = Approve(ApprovalPurpose.RiskAcceptance, riskId, codeScope, riskDigest, "risk-owner", at: now.AddMinutes(6));
var risk = RiskAcceptance.Record(riskId, findingId, codeScope, "Temporary limit", "Supervised operation", "Any firmware change", expiry, riskProof);
var releaseId = Guid.NewGuid();
var finalDigest = FinalReleaseDecision.ComputeDigest(releaseId, codeScope, gates, [risk], [findingId]);
var finalProof = Approve(ApprovalPurpose.FinalRelease, releaseId, codeScope, finalDigest, "release-authority", gates, now.AddMinutes(7));
Check("Gate 3 approval is not a final release decision", () => Reject<InvalidOperationException>(() =>
    _ = FinalReleaseDecision.Record(releaseId, codeScope, gates, [risk], [findingId], g3, now.AddMinutes(8))));
Check("Expired risk acceptance blocks release", () => Reject<InvalidOperationException>(() =>
    _ = FinalReleaseDecision.Record(releaseId, codeScope, gates, [risk], [findingId], finalProof, expiry)));
Check("Every unresolved risk requires acceptance", () => Reject<InvalidOperationException>(() =>
    _ = FinalReleaseDecision.Record(releaseId, codeScope, gates, [], [findingId], finalProof, now.AddMinutes(8))));
Check("Independent final evidence works only for approved source and validity", () =>
{
    var decision = FinalReleaseDecision.Record(releaseId, codeScope, gates, [risk], [findingId], finalProof, now.AddMinutes(8));
    var other = new ReviewScope(project, version.Id, baselineId, version.ContentDigest,
        new SourceRevision(Guid.NewGuid(), source.RepositoryId, new CommitId(new string('d', 40))));
    Assert(decision.IsEffectiveAt(codeScope, now.AddMinutes(9)) && !decision.IsEffectiveAt(codeScope, expiry) &&
        !decision.IsEffectiveAt(other, now.AddMinutes(9)));
});
Check("Gate approver cannot perform final authorization", () => Reject<UnauthorizedAccessException>(() =>
    _ = Approve(ApprovalPurpose.FinalRelease, releaseId, codeScope, finalDigest, "independent-rd", gates, now.AddMinutes(7))));
Check("Final authorization requires all three linked gates", () => Reject<InvalidOperationException>(() =>
    _ = Approve(ApprovalPurpose.FinalRelease, releaseId, codeScope, finalDigest, "release-authority", [g1, g3], now.AddMinutes(7))));
Check("Major design difference requests design re-review", () =>
{
    var conformance = new DesignConformance(Guid.NewGuid(), run2.Id, codeScope,
        [new(Guid.NewGuid(), "ReadStatus", "Unsafe direct device writes", "Major interface change", true, [evidence.Id])]);
    var request = new DesignChangeRequest(project, Guid.NewGuid(), conformance.Id, baselineId, Guid.NewGuid(), "Return to Gate 1");
    Assert(conformance.RequiresDesignReReview && request.PreviousBaselineId == baselineId);
});
Check("Completed adapter result needs controlled artifacts", () => Reject<ArgumentException>(() =>
    _ = new AdapterResult(Guid.NewGuid(), AdapterStatus.Completed, "fixture", "AI", "1", digest, digest, "No artifact")));
Check("Versioned adapter result retains provenance and evidence", () =>
{
    var result = new AdapterResult(Guid.NewGuid(), AdapterStatus.Completed, "fixture-source", "fixture-tool", "1.2",
        digest, digest, "Synthetic only", [new(location, "application/json", "design-proposal/1.0", digest)]);
    Assert(result.Artifacts[0].PayloadSchemaVersion == "design-proposal/1.0" && result.SourceIdentifier == "fixture-source");
});

Check("Local text parser returns actual content without AI",()=>{
    var result=new LocalDocumentReader().Read(".txt",System.Text.Encoding.UTF8.GetBytes("RD CSV actual input"));
    Assert(result.Status=="ReadSuccess" && result.Text=="RD CSV actual input");
});
Check("Image never reports visual understanding without a model",()=>{
    var result=new LocalDocumentReader().Read(".png",[137,80,78,71]);
    Assert(result.Status=="NeedsHuman" && result.Text.Length==0 && result.Unrecognized.Length>0);
});
Check("Corrupt PDF fails visibly instead of fabricating content",()=>Assert(new LocalDocumentReader().Read(".pdf",[1,2,3]).Status=="ReadFailed"));
Check("Invalid UTF8 fails rather than silently replacing evidence",()=>Assert(new LocalDocumentReader().Read(".txt",[255,254,128]).Status=="ReadFailed"));
Check("Word external entities are rejected without resolving files",()=>{
    using var bytes=new System.IO.MemoryStream();
    using(var zip=new System.IO.Compression.ZipArchive(bytes,System.IO.Compression.ZipArchiveMode.Create,true)) {
        var entry=zip.CreateEntry("word/document.xml");using var writer=new System.IO.StreamWriter(entry.Open());
        writer.Write("<!DOCTYPE test [<!ENTITY data SYSTEM 'file:///untrusted-marker'>]><test>&data;</test>");
    }
    Assert(new LocalDocumentReader().Read(".docx",bytes.ToArray()).Status=="ReadFailed");
});
var engineering = new EngineerDesignBasis(designScope,"engineer",now,digest);
ApprovalReceipt EngineeringApproval(ApprovalPurpose purpose,Guid target,string snapshot,string actor,IEnumerable<ApprovalReceipt>? prior=null,DateTimeOffset? at=null) =>
    Approval.Record(new ApprovalRequest(Guid.NewGuid(),purpose,target,codeScope,snapshot,"engineer",HumanDecision.Approved,"Synthetic DEV only",prior,engineering),Actor(actor),new FixtureAuthority(),at??now.AddMinutes(7)).ToReceipt();
var engineeringRun=ReviewRun.Start(Guid.NewGuid(),Guid.NewGuid(),GateType.Gate2,codeScope,1,rules,digest,now,engineerBasis:engineering);
engineeringRun.Complete(digest,now.AddMinutes(1));
var engineeringQuality=EngineeringApproval(ApprovalPurpose.Gate2,engineeringRun.Id,engineeringRun.SnapshotDigest,"quality-reviewer",at:now.AddMinutes(2));
var engineeringUseRun=ReviewRun.Start(Guid.NewGuid(),Guid.NewGuid(),GateType.Gate3,codeScope,1,rules,digest,now.AddMinutes(3),engineeringQuality);
engineeringUseRun.Complete(digest,now.AddMinutes(4));
var engineeringUse=Approve(ApprovalPurpose.Gate3,engineeringUseRun.Id,codeScope,engineeringUseRun.SnapshotDigest,"independent-rd",[engineeringQuality],now.AddMinutes(5));
var engineeringGates=new[]{engineeringQuality,engineeringUse};
var engineeringFinalId=Guid.NewGuid();
var engineeringFinalDigest=FinalReleaseDecision.ComputeEngineerDigest(engineeringFinalId,codeScope,engineeringGates,[risk],[findingId],engineering);
var engineeringFinal=EngineeringApproval(ApprovalPurpose.FinalRelease,engineeringFinalId,engineeringFinalDigest,"release-authority",engineeringGates);
Check("Engineer basis is not a Gate approval",()=>Assert(engineeringRun.PrerequisiteApprovalId is null && engineeringRun.EngineerConfirmationDigest==digest && engineeringQuality.PrerequisiteApprovalIds.Length==0));
Check("Engineering confirmation rejects source-bound input",()=>Reject<ArgumentException>(()=>_=new EngineerDesignBasis(codeScope,"engineer",now,digest)));
Check("Engineering basis rejects another design version",()=>Reject<InvalidOperationException>(()=>engineering.Require(new ReviewScope(project,Guid.NewGuid(),baselineId,digest,source),now)));
Check("Future engineering confirmation cannot start quality review",()=>Reject<InvalidOperationException>(()=>ReviewRun.Start(Guid.NewGuid(),Guid.NewGuid(),GateType.Gate2,codeScope,1,rules,digest,now.AddSeconds(-1),engineerBasis:engineering)));
Check("Engineering basis cannot replace RD quality prerequisite",()=>Reject<InvalidOperationException>(()=>ReviewRun.Start(Guid.NewGuid(),Guid.NewGuid(),GateType.Gate3,codeScope,1,rules,digest,now,engineerBasis:engineering)));
Check("Engineering final still requires independent human quality and RD",()=>Assert(FinalReleaseDecision.Record(engineeringFinalId,codeScope,engineeringGates,[risk],[findingId],engineeringFinal,now.AddMinutes(8),engineering).IsEffectiveAt(codeScope,now.AddMinutes(9))));
Check("Engineering final rejects missing RD",()=>Reject<InvalidOperationException>(()=>EngineeringApproval(ApprovalPurpose.FinalRelease,Guid.NewGuid(),digest,"release-authority",[engineeringQuality])));
Check("Engineer cannot approve their own final decision",()=>Reject<UnauthorizedAccessException>(()=>EngineeringApproval(ApprovalPurpose.FinalRelease,engineeringFinalId,engineeringFinalDigest,"engineer",engineeringGates)));
Check("Engineering final cannot reuse a Gate reviewer as final approver",()=>Reject<UnauthorizedAccessException>(()=>EngineeringApproval(ApprovalPurpose.FinalRelease,engineeringFinalId,engineeringFinalDigest,"quality-reviewer",engineeringGates)));
Check("Engineering final does not bypass expired risk acceptance",()=>Reject<InvalidOperationException>(()=>FinalReleaseDecision.Record(engineeringFinalId,codeScope,engineeringGates,[risk],[findingId],engineeringFinal,expiry,engineering)));
Check("Engineering final cannot apply to another commit",()=>Assert(!FinalReleaseDecision.Record(engineeringFinalId,codeScope,engineeringGates,[risk],[findingId],engineeringFinal,now.AddMinutes(8),engineering).IsEffectiveAt(new ReviewScope(project,version.Id,baselineId,version.ContentDigest,new SourceRevision(source.RepositoryId,Guid.NewGuid(),new CommitId(new string('c',40)))),now.AddMinutes(9))));
var aiInput=new AiInputReference(project,Guid.NewGuid(),AiInputKind.Requirement,location,digest,"text/plain","ReadSuccess");
var aiRequest=new AiAnalysisRequest(Guid.NewGuid(),project,AiAnalysisTask.Design,[aiInput]);
AiObservation AiItem(string certainty="Verified",IEnumerable<AiCitation>? citations=null)=>new("Requirement completeness","Synthetic observation","Medium",certainty,(citations??[new(aiInput.Id,digest,"paragraph 1")]).ToImmutableArray(),"Confirm the requirement with engineer");
Check("AI design envelope accepts text-only requirements",()=>Assert(aiRequest.Inputs.Length==1));
Check("AI envelope retains image input without claiming it was read",()=>Assert(new AiAnalysisRequest(Guid.NewGuid(),project,AiAnalysisTask.Design,[aiInput,aiInput with{Id=Guid.NewGuid(),Kind=AiInputKind.Image,MediaType="image/png",ReadStatus="NeedsHuman"}]).Inputs.Length==2));
Check("AI envelope rejects foreign raw artifacts",()=>Reject<UnauthorizedAccessException>(()=>_=new AiAnalysisRequest(Guid.NewGuid(),project,AiAnalysisTask.Design,[aiInput with{Project=new(Guid.NewGuid())}])));
Check("AI code envelope requires exact frozen design and source",()=>Reject<ArgumentException>(()=>_=new AiAnalysisRequest(Guid.NewGuid(),project,AiAnalysisTask.CodeReview,[aiInput])));
Check("AI code envelope requires both design and source inputs",()=>Reject<ArgumentException>(()=>_=new AiAnalysisRequest(Guid.NewGuid(),project,AiAnalysisTask.CodeReview,[aiInput],codeScope)));
Check("AI code input accepts exact design/source and changes digest for another commit",()=>{
 var inputs=new[]{aiInput with{Kind=AiInputKind.DesignBasis},aiInput with{Id=Guid.NewGuid(),Kind=AiInputKind.SourceCode}};
 var current=new AiAnalysisRequest(Guid.NewGuid(),project,AiAnalysisTask.CodeReview,inputs,codeScope);
 var changed=new ReviewScope(project,version.Id,baselineId,version.ContentDigest,new SourceRevision(source.RevisionId,source.RepositoryId,new CommitId(new string('c',40))));
 Assert(current.InputDigest!=new AiAnalysisRequest(Guid.NewGuid(),project,AiAnalysisTask.CodeReview,inputs,changed).InputDigest);
});
Check("AI request digest binds read status",()=>Assert(aiRequest.InputDigest!=new AiAnalysisRequest(Guid.NewGuid(),project,AiAnalysisTask.Design,[aiInput with{ReadStatus="ReadFailed"}]).InputDigest));
Check("AI output rejects stale request digest",()=>Reject<InvalidOperationException>(()=>_=new AiAnalysisOutput(aiRequest,new string('c',64),"fixture","v1",[AiItem()])));
Check("AI verified claim needs citation",()=>Reject<ArgumentException>(()=>_=new AiAnalysisOutput(aiRequest,aiRequest.InputDigest,"fixture","v1",[AiItem(citations:[])])));
Check("AI output rejects unknown evidence",()=>Reject<InvalidOperationException>(()=>_=new AiAnalysisOutput(aiRequest,aiRequest.InputDigest,"fixture","v1",[AiItem(citations:[new(Guid.NewGuid(),digest,"paragraph 1")])])));
Check("AI output rejects verified unread evidence",()=>{
 var unread=new AiAnalysisRequest(Guid.NewGuid(),project,AiAnalysisTask.Design,[aiInput with{ReadStatus="ReadFailed"}]);
 Reject<InvalidOperationException>(()=>_=new AiAnalysisOutput(unread,unread.InputDigest,"fixture","v1",[AiItem()]));
});
Check("AI observations preserve separate uncertainty",()=>Assert(new AiAnalysisOutput(aiRequest,aiRequest.InputDigest,"fixture","v1",[AiItem("InsufficientInformation",[])]).Observations[0].Certainty=="InsufficientInformation"));
checks.Add(("Unavailable real AI adapter cannot fabricate completed output",async()=>{
 var adapter=new UnavailableAiAnalysis();var result=await adapter.AnalyzeAsync(aiRequest,CancellationToken.None);
 Assert(!adapter.Availability.Available&&!adapter.Availability.IsRealModel&&result.Status==AdapterStatus.Disabled&&result.Artifacts.IsEmpty&&result.OutputDigest is null);
}));
Check("Unavailable real AI adapter honors cancellation",()=>Reject<OperationCanceledException>(()=>new UnavailableAiAnalysis().AnalyzeAsync(aiRequest,new CancellationToken(true)).GetAwaiter().GetResult()));
var dgxCfg=new DgxAiConfig(true,"dgx-ollama-local","http://100.64.0.10:11434","ollama-chat","qwen3.8:27b","qwen3.8:27b","qwen3-coder:30b",["qwen3.8:27b","qwen3-coder:30b"],null,60,131072,5*1024*1024);
Check("DGX AI config accepts Tailscale private host and local models",()=>Assert(DgxOllamaAiAnalysis.ValidateConfig(dgxCfg).Endpoint=="http://100.64.0.10:11434"));
Check("DGX AI config rejects public internet endpoint",()=>Reject<UnauthorizedAccessException>(()=>DgxOllamaAiAnalysis.ValidateConfig(dgxCfg with{Endpoint="https://api.openai.com"})));
Check("DGX AI config rejects cloud remote models",()=>Reject<UnauthorizedAccessException>(()=>DgxOllamaAiAnalysis.ValidateConfig(dgxCfg with{TextModel="glm-5.3:cloud",AllowedModels=["glm-5.3:cloud","qwen3.8:27b","qwen3-coder:30b"]})));
Check("DGX AI config rejects model outside allowlist",()=>Reject<UnauthorizedAccessException>(()=>DgxOllamaAiAnalysis.ValidateConfig(dgxCfg with{CodeModel="qwen2.5:72b"})));
checks.Add(("DGX AI adapter validates mock multimodal response and downgrades NeedsHuman image Verified claims to Inferred",async()=>{
 var mem=new InMemoryArtifactStore();
 var reqBytes=System.Text.Encoding.UTF8.GetBytes("建立系統需求");var reqDigest=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
 var reqKey=mem.Put(project.Value,Guid.NewGuid(),Guid.NewGuid(),".txt",reqBytes);
 var imgBytes=new byte[]{0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A};var imgDigest=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(imgBytes));
 var imgKey=mem.Put(project.Value,Guid.NewGuid(),Guid.NewGuid(),".png",imgBytes);
 var reqId=Guid.NewGuid();var imgId=Guid.NewGuid();
 var multiReq=new AiAnalysisRequest(Guid.NewGuid(),project,AiAnalysisTask.Design,[
  new(project,reqId,AiInputKind.Requirement,new("phase1-dev",reqKey),reqDigest,"text/plain","ReadSuccess"),
  new(project,imgId,AiInputKind.Image,new("phase1-dev",imgKey),imgDigest,"image/png","NeedsHuman")
 ]);
 var fakeJson=System.Text.Json.JsonSerializer.Serialize(new{model="qwen3.8:27b",message=new{content=System.Text.Json.JsonSerializer.Serialize(new{observations=new object[]{
  new{topic="流程圖視覺判讀",conclusion="包含 Start -> Validate -> End",severity="Informational",certainty="Verified",citations=new[]{new{inputId=imgId.ToString(),locator="流程圖節點"}},improvement="請工程師核對分支"}
 }})}});
 var adapter=new DgxOllamaAiAnalysis(mem,dgxCfg,new StubHttpHandler(System.Net.HttpStatusCode.OK,fakeJson));
 var res=await adapter.AnalyzeAsync(multiReq,CancellationToken.None);
 Assert(res.Status==AdapterStatus.Completed && res.Artifacts.Length==1 && adapter.Availability.IsRealModel && adapter.Availability.LocalOnly);
 var saved=System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(mem.Read(res.Artifacts[0].Location.ObjectKey,res.Artifacts[0].Digest))!;
 Assert(saved.InputDigest==multiReq.InputDigest && saved.Observations.Length==1 && saved.Observations[0].Certainty=="Inferred");
}));
checks.Add(("DGX AI adapter reports Failed on HTTP error without fabricating output",async()=>{
 var mem=new InMemoryArtifactStore();
 var reqBytes=System.Text.Encoding.UTF8.GetBytes("test");var reqDigest=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
 var reqKey=mem.Put(project.Value,Guid.NewGuid(),Guid.NewGuid(),".txt",reqBytes);
 var singleReq=new AiAnalysisRequest(Guid.NewGuid(),project,AiAnalysisTask.Design,[new(project,Guid.NewGuid(),AiInputKind.Requirement,new("phase1-dev",reqKey),reqDigest,"text/plain","ReadSuccess")]);
 var adapter=new DgxOllamaAiAnalysis(mem,dgxCfg,new StubHttpHandler(System.Net.HttpStatusCode.ServiceUnavailable,"down"));
 var res=await adapter.AnalyzeAsync(singleReq,CancellationToken.None);
 Assert(res.Status==AdapterStatus.Failed && res.Artifacts.IsEmpty && res.OutputDigest is null);
}));

// --- Shared Identity OIDC PKCE / RS256 JWKS / HTTPS Guard / SoD Governance Tests ---
string MakeSignedJwt(System.Security.Cryptography.RSA rsa, string kid, object headerExtra, object payloadObj)
{
    var hdr = System.Text.Json.JsonSerializer.Serialize(headerExtra);
    var pay = System.Text.Json.JsonSerializer.Serialize(payloadObj);
    var h64 = SharedIdentityOidcProvider.Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes(hdr));
    var p64 = SharedIdentityOidcProvider.Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes(pay));
    var sig = rsa.SignData(System.Text.Encoding.ASCII.GetBytes($"{h64}.{p64}"), System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
    return $"{h64}.{p64}.{SharedIdentityOidcProvider.Base64UrlEncode(sig)}";
}
string MakeJwks(System.Security.Cryptography.RSA rsa, string kid)
{
    var p = rsa.ExportParameters(false);
    return System.Text.Json.JsonSerializer.Serialize(new {
        keys = new[] { new { kty = "RSA", use = "sig", kid, n = SharedIdentityOidcProvider.Base64UrlEncode(p.Modulus!), e = SharedIdentityOidcProvider.Base64UrlEncode(p.Exponent!) } }
    });
}
Check("PKCE S256 challenge matches RFC 7636 test vector", () => {
    var verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
    var expected = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";
    Assert(SharedIdentityOidcProvider.ComputeCodeChallengeS256(verifier) == expected);
});
Check("OIDC callback guard rejects cross-host plain HTTP callback", () => {
    Reject<InvalidOperationException>(() => SharedIdentityOidcProvider.ValidateCallbackUri("http://192.0.2.10:5080/auth/callback"));
    SharedIdentityOidcProvider.ValidateCallbackUri("https://ai-sqg.example.invalid:7445/auth/callback");
    SharedIdentityOidcProvider.ValidateCallbackUri("http://127.0.0.1:5080/auth/callback");
});
Check("OIDC config guard rejects non-HTTPS issuer", () => {
    var bad = new SharedIdentityConfig("http://identity.example.invalid:7443/", "https://identity.example.invalid:7443/connect/authorize", "https://identity.example.invalid:7443/connect/token", "https://identity.example.invalid:7443/connect/logout", "https://identity.example.invalid:7443/.well-known/jwks", "ai-sqg-dev", "secret", "https://ai-sqg.example.invalid:7445/auth/callback", "https://ai-sqg.example.invalid:7445/login", ["openid", "profile"]);
    Reject<InvalidOperationException>(() => SharedIdentityOidcProvider.ValidateConfig(bad));
});
Check("RS256 ID token verifies valid signature, claims, and Admin role", () => {
    using var rsa = System.Security.Cryptography.RSA.Create(2048);
    var now = DateTimeOffset.UtcNow;
    var jwks = MakeJwks(rsa, "kid-1");
    var tok = MakeSignedJwt(rsa, "kid-1", new { alg = "RS256", kid = "kid-1", typ = "JWT" }, new {
        iss = "https://identity.example.invalid:7443/", aud = "ai-sqg-dev", sub = "u-1001",
        preferred_username = "admin", name = "System Admin", email = "admin@example.invalid",
        csit_roles = new[] { "Admin" }, nonce = "n-123", exp = now.AddMinutes(10).ToUnixTimeSeconds()
    });
    var u = SharedIdentityOidcProvider.VerifyIdToken(tok, "https://identity.example.invalid:7443/", "ai-sqg-dev", "n-123", jwks, now);
    Assert(u.SubjectId == "csit:u-1001" && u.Account == "admin" && u.DisplayName == "System Admin" && u.IsSharedIdentityAdmin);
});
Check("RS256 ID token rejects tampered payload signature", () => {
    using var rsa = System.Security.Cryptography.RSA.Create(2048);
    var now = DateTimeOffset.UtcNow;
    var jwks = MakeJwks(rsa, "kid-1");
    var tok = MakeSignedJwt(rsa, "kid-1", new { alg = "RS256", kid = "kid-1" }, new {
        iss = "https://identity.example.invalid:7443/", aud = "ai-sqg-dev", sub = "u-1", nonce = "n-1", exp = now.AddMinutes(10).ToUnixTimeSeconds()
    });
    var parts = tok.Split('.');
    var fakePayload = SharedIdentityOidcProvider.Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes("{\"iss\":\"https://identity.example.invalid:7443/\",\"aud\":\"ai-sqg-dev\",\"sub\":\"admin\",\"role\":\"Admin\",\"nonce\":\"n-1\",\"exp\":" + now.AddMinutes(10).ToUnixTimeSeconds() + "}"));
    Reject<UnauthorizedAccessException>(() => SharedIdentityOidcProvider.VerifyIdToken($"{parts[0]}.{fakePayload}.{parts[2]}", "https://identity.example.invalid:7443/", "ai-sqg-dev", "n-1", jwks, now));
});
Check("RS256 ID token rejects alg:none downgrade attack", () => {
    using var rsa = System.Security.Cryptography.RSA.Create(2048);
    var now = DateTimeOffset.UtcNow;
    var jwks = MakeJwks(rsa, "kid-1");
    var h = SharedIdentityOidcProvider.Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes("{\"alg\":\"none\"}"));
    var p = SharedIdentityOidcProvider.Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes("{\"iss\":\"https://identity.example.invalid:7443/\",\"aud\":\"ai-sqg-dev\",\"sub\":\"u-1\",\"nonce\":\"n-1\",\"exp\":" + now.AddMinutes(10).ToUnixTimeSeconds() + "}"));
    Reject<UnauthorizedAccessException>(() => SharedIdentityOidcProvider.VerifyIdToken($"{h}.{p}.", "https://identity.example.invalid:7443/", "ai-sqg-dev", "n-1", jwks, now));
});
Check("RS256 ID token rejects wrong issuer, audience, nonce, and expired token", () => {
    using var rsa = System.Security.Cryptography.RSA.Create(2048);
    var now = DateTimeOffset.UtcNow;
    var jwks = MakeJwks(rsa, "kid-1");
    var valid = MakeSignedJwt(rsa, "kid-1", new { alg = "RS256", kid = "kid-1" }, new {
        iss = "https://identity.example.invalid:7443/", aud = "ai-sqg-dev", sub = "u-1", nonce = "n-1", exp = now.AddMinutes(10).ToUnixTimeSeconds()
    });
    Reject<UnauthorizedAccessException>(() => SharedIdentityOidcProvider.VerifyIdToken(valid, "https://evil.example/", "ai-sqg-dev", "n-1", jwks, now));
    Reject<UnauthorizedAccessException>(() => SharedIdentityOidcProvider.VerifyIdToken(valid, "https://identity.example.invalid:7443/", "other-client", "n-1", jwks, now));
    Reject<UnauthorizedAccessException>(() => SharedIdentityOidcProvider.VerifyIdToken(valid, "https://identity.example.invalid:7443/", "ai-sqg-dev", "wrong-nonce", jwks, now));
    Reject<UnauthorizedAccessException>(() => SharedIdentityOidcProvider.VerifyIdToken(valid, "https://identity.example.invalid:7443/", "ai-sqg-dev", "n-1", jwks, now.AddMinutes(20)));
});
checks.Add(("Unconfigured account directory fails closed without fabricating employees", async () => {
    var dir = new SharedAccountDirectoryClient(null);
    Assert(!dir.IsConfigured && !string.IsNullOrWhiteSpace(dir.UnavailableReason));
    var threw = false;
    try { await dir.SearchAsync("staff", CancellationToken.None); } catch (InvalidOperationException) { threw = true; }
    Assert(threw);
}));
Check("Governance SoD: unassigned employee cannot approve any gate or release", () => {
    Assert(!IdentityRolePolicy.CanApprove("csit:stafftest", [], "csit:stafftest2", ApprovalPurpose.Gate2, []));
    Assert(!IdentityRolePolicy.CanApprove("csit:stafftest", [], "csit:stafftest2", ApprovalPurpose.Gate3, []));
    Assert(!IdentityRolePolicy.CanApprove("csit:stafftest", [], "csit:stafftest2", ApprovalPurpose.FinalRelease, []));
});
Check("Governance SoD: designated reviewer cannot review or approve own submitted case", () => {
    Assert(!IdentityRolePolicy.CanApprove("csit:teamlead", [IdentityRole.QualityReviewer], "csit:teamlead", ApprovalPurpose.Gate2, []));
    Assert(IdentityRolePolicy.CanApprove("csit:teamlead", [IdentityRole.QualityReviewer], "csit:stafftest", ApprovalPurpose.Gate2, []));
});
Check("Governance SoD: RoleAdmin alone does not grant quality, RD, or release approval rights", () => {
    Assert(!IdentityRolePolicy.CanApprove("csit:admin", [IdentityRole.RoleAdmin], "csit:stafftest", ApprovalPurpose.Gate2, []));
    Assert(!IdentityRolePolicy.CanApprove("csit:admin", [IdentityRole.RoleAdmin], "csit:stafftest", ApprovalPurpose.Gate3, []));
    Assert(!IdentityRolePolicy.CanApprove("csit:admin", [IdentityRole.RoleAdmin], "csit:stafftest", ApprovalPurpose.FinalRelease, []));
});
Check("Governance SoD: ReleaseApprover cannot coexist with QualityReviewer or RdAcceptance", () => {
    Reject<InvalidOperationException>(() => IdentityRolePolicy.ValidateGrant("csit:u1", IdentityRole.ReleaseApprover, [IdentityRole.QualityReviewer], "csit:admin", true));
    Reject<InvalidOperationException>(() => IdentityRolePolicy.ValidateGrant("csit:u1", IdentityRole.ReleaseApprover, [IdentityRole.RdAcceptance], "csit:admin", true));
    Reject<InvalidOperationException>(() => IdentityRolePolicy.ValidateGrant("csit:u1", IdentityRole.QualityReviewer, [IdentityRole.ReleaseApprover], "csit:admin", true));
    IdentityRolePolicy.ValidateGrant("csit:u2", IdentityRole.QualityReviewer, [], "csit:admin", true);
});
Check("Governance SoD: FinalRelease approver must be independent from all prior gate approvers", () => {
    Assert(!IdentityRolePolicy.CanApprove("csit:rel1", [IdentityRole.ReleaseApprover], "csit:stafftest", ApprovalPurpose.FinalRelease, ["csit:rel1"]));
    Assert(IdentityRolePolicy.CanApprove("csit:rel1", [IdentityRole.ReleaseApprover], "csit:stafftest", ApprovalPurpose.FinalRelease, ["csit:rev1", "csit:rd1"]));
});
Check("Governance SoD: non-admin cannot grant or revoke reviewer roles", () => {
    Reject<UnauthorizedAccessException>(() => IdentityRolePolicy.ValidateGrant("csit:u1", IdentityRole.QualityReviewer, [], "csit:stafftest", false));
    Reject<UnauthorizedAccessException>(() => IdentityRolePolicy.ValidateRevoke("csit:u1", IdentityRole.QualityReviewer, [IdentityRole.QualityReviewer], "csit:stafftest", false));
});


Check("OIDC client_secret_basic builds RFC 6749 §2.3.1 Authorization header", () => {
    var hdr = SharedIdentityOidcProvider.BuildClientSecretBasicHeader("ai-sqg-dev", "s3cr3t+a/b=c:d");
    Assert(hdr.Scheme == "Basic" && !string.IsNullOrWhiteSpace(hdr.Parameter));
    var decoded = System.Text.Encoding.ASCII.GetString(Convert.FromBase64String(hdr.Parameter!));
    Assert(decoded == "ai-sqg-dev:s3cr3t%2Ba%2Fb%3Dc%3Ad");
});
Check("OIDC csit_roles contract verifies exact Admin claim and rejects legacy/case fallbacks", () => {
    var exact = new[] { new System.Security.Claims.Claim("csit_roles", "Staff"), new System.Security.Claims.Claim("csit_roles", "Admin") };
    var jsonArr = new[] { new System.Security.Claims.Claim("csit_roles", "[\"Staff\",\"Admin\"]") };
    var legacyRole = new[] { new System.Security.Claims.Claim("role", "Admin"), new System.Security.Claims.Claim("roles", "Admin") };
    var lowerCase = new[] { new System.Security.Claims.Claim("csit_roles", "admin") };
    var staffOnly = new[] { new System.Security.Claims.Claim("preferred_username", "admin"), new System.Security.Claims.Claim("csit_roles", "Staff") };
    Assert(SharedIdentityOidcProvider.HasVerifiedRoleClaim(exact, "csit_roles", "Admin"));
    Assert(SharedIdentityOidcProvider.HasVerifiedRoleClaim(jsonArr, "csit_roles", "Admin"));
    Assert(!SharedIdentityOidcProvider.HasVerifiedRoleClaim(legacyRole, "csit_roles", "Admin"));
    Assert(!SharedIdentityOidcProvider.HasVerifiedRoleClaim(lowerCase, "csit_roles", "Admin"));
    Assert(!SharedIdentityOidcProvider.HasVerifiedRoleClaim(staffOnly, "csit_roles", "Admin"));
});
checks.Add(("OIDC token exchange sends client_secret_basic header and omits client credentials from form body", async () => {
    using var rsa = System.Security.Cryptography.RSA.Create(2048);
    var now = DateTimeOffset.UtcNow;
    var jwks = MakeJwks(rsa, "kid-basic");
    var tok = MakeSignedJwt(rsa, "kid-basic", new { alg = "RS256", kid = "kid-basic", typ = "JWT" }, new {
        iss = "https://identity.example.invalid:7443/", aud = "ai-sqg-dev", sub = "u-basic-1",
        preferred_username = "staff01", name = "Staff One", csit_roles = new[] { "Staff" },
        nonce = "n-basic", exp = now.AddMinutes(10).ToUnixTimeSeconds()
    });
    string? seenAuth = null;
    string? seenBody = null;
    var mockHandler = new FakeTokenHttpHandler(async req => {
        if (req.RequestUri!.AbsolutePath.EndsWith("/connect/token", StringComparison.Ordinal)) {
            seenAuth = req.Headers.Authorization?.ToString();
            seenBody = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { id_token = tok, token_type = "Bearer" }), System.Text.Encoding.UTF8, "application/json")
            };
        }
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
            Content = new StringContent(jwks, System.Text.Encoding.UTF8, "application/json")
        };
    });
    var cfg = new SharedIdentityConfig(
        "https://identity.example.invalid:7443/",
        "https://identity.example.invalid:7443/connect/authorize",
        "https://identity.example.invalid:7443/connect/token",
        "https://identity.example.invalid:7443/connect/logout",
        "https://identity.example.invalid:7443/.well-known/jwks",
        "ai-sqg-dev", "top+secret=123", "https://192.0.2.10:5443/signin-oidc",
        "https://192.0.2.10:5443/signout-callback-oidc", ["openid", "profile", "email"]);
    var provider = new SharedIdentityOidcProvider(cfg, mockHandler, () => now);
    var user = await provider.ExchangeAndVerifyAsync("auth-code-1", "verifier-1234567890123456789012345678901234567890123", "n-basic", CancellationToken.None);
    var expectedAuth = SharedIdentityOidcProvider.BuildClientSecretBasicHeader("ai-sqg-dev", "top+secret=123").ToString();
    Assert(seenAuth == expectedAuth);
    Assert(seenBody is not null && !seenBody.Contains("client_id=") && !seenBody.Contains("client_secret=") && seenBody.Contains("code_verifier="));
    Assert(user.SubjectId == "csit:u-basic-1" && !user.IsSharedIdentityAdmin);
}));
Check("Security: account named admin without formal Admin claim is NOT admin", () => {
    using var rsa = System.Security.Cryptography.RSA.Create(2048);
    var now = DateTimeOffset.UtcNow;
    var jwks = MakeJwks(rsa, "kid-2");
    var tok = MakeSignedJwt(rsa, "kid-2", new { alg = "RS256", kid = "kid-2" }, new {
        iss = "https://identity.example.invalid:7443/", aud = "ai-sqg-dev", sub = "u-admin-fake",
        preferred_username = "admin", name = "Account Named Admin", nonce = "n-2", exp = now.AddMinutes(10).ToUnixTimeSeconds()
    });
    var u = SharedIdentityOidcProvider.VerifyIdToken(tok, "https://identity.example.invalid:7443/", "ai-sqg-dev", "n-2", jwks, now);
    Assert(u.Account == "admin" && !u.IsSharedIdentityAdmin);
    Reject<UnauthorizedAccessException>(() => IdentityRolePolicy.ValidateGrant("csit:u-target", IdentityRole.QualityReviewer, [], u.SubjectId, u.IsSharedIdentityAdmin));
});
Check("Security: self-review is blocked across all gates even when author holds review roles", () => {
    const string author = "csit:emp-author-01";
    const string reviewer = "csit:emp-reviewer-02";
    const string acceptor = "csit:emp-rd-03";
    const string releaser = "csit:emp-release-04";
    // Author holding QualityReviewer/RdAcceptance/ReleaseApprover STILL cannot self-approve any gate
    Assert(!IdentityRolePolicy.CanApprove(author, [IdentityRole.QualityReviewer], author, ApprovalPurpose.DesignBaseline, []));
    Assert(!IdentityRolePolicy.CanApprove(author, [IdentityRole.QualityReviewer], author, ApprovalPurpose.Gate2, []));
    Assert(!IdentityRolePolicy.CanApprove(author, [IdentityRole.RdAcceptance], author, ApprovalPurpose.Gate3, []));
    Assert(!IdentityRolePolicy.CanApprove(author, [IdentityRole.ReleaseApprover], author, ApprovalPurpose.FinalRelease, []));
    // Unauthorized second employee cannot approve
    Assert(!IdentityRolePolicy.CanApprove("csit:emp-unauth-99", [], author, ApprovalPurpose.Gate2, []));
    // Independent authorized reviewers succeed only for their assigned gate and SoD
    Assert(IdentityRolePolicy.CanApprove(reviewer, [IdentityRole.QualityReviewer], author, ApprovalPurpose.Gate2, []));
    Assert(!IdentityRolePolicy.CanApprove(reviewer, [IdentityRole.QualityReviewer], author, ApprovalPurpose.Gate3, []));
    Assert(IdentityRolePolicy.CanApprove(acceptor, [IdentityRole.RdAcceptance], author, ApprovalPurpose.Gate3, [reviewer]));
    Assert(IdentityRolePolicy.CanApprove(releaser, [IdentityRole.ReleaseApprover], author, ApprovalPurpose.FinalRelease, [reviewer, acceptor]));
    Assert(!IdentityRolePolicy.CanApprove(releaser, [IdentityRole.ReleaseApprover], author, ApprovalPurpose.FinalRelease, [releaser]));
});
Check("WorkspaceOperationContext tracks operation scope without collapsing Read to AuthorDraft", () => {
    WorkspaceOperationContext.Set(WorkspaceAction.Read);
    Assert(WorkspaceOperationContext.Current == WorkspaceAction.Read);
    WorkspaceOperationContext.Set(WorkspaceAction.AuthorDraft);
    Assert(WorkspaceOperationContext.Current == WorkspaceAction.AuthorDraft);
    WorkspaceOperationContext.Set(WorkspaceAction.ReviewGate1);
    Assert(WorkspaceOperationContext.Current == WorkspaceAction.ReviewGate1);
});


checks.Add(("DGX AI adapter parses structured DesignBlueprint (flowchart, concrete modules, tests) and marks visual observations Inferred", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("開發報修派單與 SLA 稽核工具：接收設備故障通報，依流程圖判斷是否為急件，急件通知值班工程師並寫入派單資料庫，否則排入一般工單佇列。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D };
    var pngId = Guid.NewGuid();
    var pngKey = store.Put(pid.Value, iid, pngId, ".png", pngBytes);
    var pngDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(pngBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, pngId, AiInputKind.Image, new("phase1-dev", pngKey), pngDig, "image/png", "NeedsHuman")
    ]);

    var blueprintJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] {
            new {
                topic = "流程圖／架構圖視覺判讀",
                conclusion = "流程圖包含「是否為急件？」菱形判斷，分為立即派單與一般佇列兩條路徑。",
                severity = "Informational",
                certainty = "Verified",
                citations = new[] { new { inputId = pngId.ToString("D"), locator = "菱形判斷：是否為急件" } },
                improvement = "請補上通知逾時的降級與重試流程。"
            }
        },
        designBlueprint = new {
            requirementSummary = "接收設備故障通報並依急件條件分流派單與記錄 SLA。",
            userScenarios = "產線人員通報停機急件，系統即時派單並觸發值班通知。",
            flowchart = new {
                nodes = new[] { "開始：接收報修通報", "驗證設備編號與故障欄位", "判斷：是否為急件？", "建立急件工單並通知值班", "寫入一般工單佇列" },
                executionSequence = new[] { "接收報修通報 → 驗證欄位 → 判斷是否為急件 → 分流派單 → 回傳工單編號" },
                decisionBranches = new[] { "是否為急件？ 是 → 立即通知值班並建急件單；否 → 排入一般佇列" },
                inputsAndOutputs = new[] { "輸入：設備編號、故障描述、嚴重等級；輸出：工單編號、SLA 期限、派單狀態" },
                externalInteractions = new[] { "通知服務（待查證現有公司通知 API）", "派單資料庫" },
                missingOrExceptionPaths = new[] { "流程圖未繪出通知服務失敗或逾時的重試與降級路徑" },
                simplificationOpportunities = new[] { "掃描設備條碼自動帶入廠區與機台規格，減少人工手輸欄位" },
                unclearItems = new[] { "一般工單佇列的自動分派週期未標註於圖面（待工程師確認）" }
            },
            proposedWorkflowAndSimplification = "合併報修表單與急件判定為單一送出步驟，背景非同步派送通知。",
            systemArchitectureAndDataFlow = "報修介面層 → 報修受理與急件分流核心 → 工單資料庫與非同步通知邊界。",
            suggestedModules = new[] {
                new {
                    name = "報修受理與欄位驗證模組",
                    responsibility = "接收報修輸入、驗證設備代碼與必填欄位並建立標準化通報事件。",
                    interfaceContract = "POST /api/tickets -> TicketCreatedResult (ticketId, priority, slaDueAt)",
                    dependencies = "依賴急件分流與 SLA 計算核心模組",
                    splitRationale = "表單欄位與驗證規則變動頻率高，基礎格式正規化留在同模組不另拆。",
                    reuseAssessment = "待查證授權目錄是否已有設備主檔查詢；未查證之 CSIT/KM API 不視為可直接重用。",
                    classification = "Internal"
                },
                new {
                    name = "急件分流與 SLA 計算核心模組",
                    responsibility = "依據嚴重等級與流程分支決定急件即時派單或一般佇列排程，並計算 SLA 期限。",
                    interfaceContract = "ITicketRouter.Route(ValidatedTicket) -> RoutingDecision",
                    dependencies = "僅依賴工單儲存抽象介面與通知派送介面",
                    splitRationale = "SLA 規則與急件分級共享同一規則表，暫不拆為雙服務。",
                    reuseAssessment = "先作為專案內部模組，待多廠區共用需求確定再申請推廣。",
                    classification = "Internal"
                }
            },
            reuseAndModularityAssessment = "目前授權目錄未見現成報修派單模組；先拆分「受理驗證」與「分流核心」，通知介面接抽象層以便後續替換。",
            securityPermissionsAndErrors = "僅授權員工可建立與檢視所屬工單；通知服務逾時應寫入重試佇列並記錄稽核事件。",
            developmentTasks = new[] { "實作報修表單與 API 驗證邏輯", "實作急件分流與 SLA 計算核心", "建立資料庫 schema 與整合測試" },
            acceptanceTests = new[] { "Given 急件報修輸入，When 送出表單，Then 產出急件工單並觸發通知紀錄", "Given 欄位缺漏，When 送出表單，Then 回傳 HTTP 400 且不寫入資料庫" },
            openQuestionsAndRisks = new[] { "需確認既有通知通道的真實 API 規格與認證方式", "需確認值班表資料來源" }
        }
    });
    var ollamaResp = System.Text.Json.JsonSerializer.Serialize(new { message = new { role = "assistant", content = blueprintJson } });
    
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, ollamaResp));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed && res.Artifacts.Length == 1); var report = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!; Assert(report.Observations.Length == 1 && report.Observations[0].Certainty == "Inferred"); Assert(report.InputDigests is not null && report.InputDigests.Contains(reqDig) && report.InputDigests.Contains(pngDig)); Assert(report.DesignBlueprint is not null); var bp = report.DesignBlueprint!;
    Assert(bp.Flowchart.HasVisualInput && bp.Flowchart.VisualStatus == "Analyzed");
    Assert(bp.Flowchart.Nodes.Length == 5 && bp.Flowchart.DecisionBranches.Length == 1);
    Assert(bp.SuggestedModules.Length == 2 && bp.SuggestedModules[0].Name.Contains("報修"));
    Assert(bp.AcceptanceTests.Length == 2 && bp.DevelopmentTasks.Length == 3);
}));

checks.Add(("DGX AI adapter never falsely claims visual flowchart parsing for SVG or PDF inputs", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("檢視 SVG 流程檔與 PDF 規格書並整理模組建議。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var svgBytes = System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><rect width='10' height='10'/></svg>");
    var svgId = Guid.NewGuid();
    var svgKey = store.Put(pid.Value, iid, svgId, ".svg", svgBytes);
    var svgDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(svgBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, svgId, AiInputKind.Image, new("phase1-dev", svgKey), svgDig, "image/svg+xml", "NeedsHuman")
    ]);
    // Even if a misbehaving model tries to output flowchart nodes for SVG, adapter MUST clamp it to NotVisuallyParsed with 0 nodes!
    var badModelJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] {
            new {
                topic = "需求摘要",
                conclusion = "僅檢視文字需求，未進行 SVG 視覺判讀。",
                severity = "Informational",
                certainty = "Verified",
                citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求第 1 句" } },
                improvement = "請另上傳 PNG/JPG 流程圖。"
            }
        },
        designBlueprint = new {
            requirementSummary = "依據文字需求規劃模組。",
            userScenarios = "工程師以文字描述規格。",
            flowchart = new {
                nodes = new[] { "假造節點A", "假造節點B" },
                decisionBranches = new[] { "假造分支" }
            },
            suggestedModules = new[] {
                new { name = "需求核心處理模組", responsibility = "處理文字規格核心規則", interfaceContract = "IProcessor.Run()", dependencies = "無", splitRationale = "核心邏輯集中", reuseAssessment = "待查證", classification = "Internal" }
            }
        }
    });
    var ollamaResp = System.Text.Json.JsonSerializer.Serialize(new { message = new { role = "assistant", content = badModelJson } });
    
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, ollamaResp));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed && res.Artifacts.Length == 1); var report = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!; Assert(report.DesignBlueprint is not null); var fc = report.DesignBlueprint!.Flowchart;
    Assert(!fc.HasVisualInput && fc.VisualStatus == "NotVisuallyParsed");
    Assert(fc.Nodes.Length == 0 && fc.DecisionBranches.Length == 0);
    Assert(fc.UnclearItems.Any(u => u.Contains("svg", StringComparison.OrdinalIgnoreCase) && u.Contains("未進行視覺判讀")));
}));

checks.Add(("DGX AI adapter fails visibly on malformed non-JSON model output without fabricating template", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("測試異常回應處理");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);
    var ollamaResp = System.Text.Json.JsonSerializer.Serialize(new { message = new { role = "assistant", content = "not valid json at all" } });
    
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, ollamaResp));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Failed && res.Artifacts.IsEmpty && res.OutputDigest is null);
}));


checks.Add(("DGX AI adapter detects done_reason=length truncation and retries once (bounded) to succeed cleanly", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("分析室內覆蓋測試流程圖並產生動態待確認問題。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);
    var calls = 0;
    var okJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] {
            new { topic = "需求與流程整理", conclusion = "已精簡輸出完整結構。", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求文字" } }, improvement = "確認外部儀器介面。" }
        },
        designBlueprint = new {
            requirementSummary = "執行室內訊號覆蓋測試與報表匯整。",
            userScenarios = "測試工程師啟動測試並輸出覆蓋報告。",
            suggestedModules = new[] {
                new { name = "測試排程控制模組", responsibility = "協調測試流程與條件分支", interfaceContract = "RunTest(Plan) -> Result", dependencies = "量測資料收集模組", splitRationale = "隔離流程控制與儀器通訊", reuseAssessment = "待查證", classification = "Internal" }
            },
            clarifyingQuestions = new[] {
                new { id = "tx_power", question = "不同樓層是否需切換發射功率門檻？", whyNeeded = "影響測試參數設定與 Pass/Fail 判定邏輯", sourceReference = "流程圖：功率校準節點" },
                new { id = "report_fmt", question = "測試報告需匯出 PDF 還是 Excel？", whyNeeded = "決定報表匯出模組相依元件", sourceReference = "流程圖：產出報表節點" }
            }
        }
    });
    var handler = new FakeTokenHttpHandler(_ => {
        calls++;
        var payload = calls == 1
            ? System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "length", message = new { role = "assistant", content = "{\"observations\":[{\"topic\":\"cut off" } })
            : System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = okJson } });
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
            Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json")
        });
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, handler);
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(calls == 2 && res.Status == AdapterStatus.Completed && res.Artifacts.Length == 1);
    var report = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(report.DesignBlueprint is not null && report.DesignBlueprint.ClarifyingQuestions.Length == 2);
    Assert(report.DesignBlueprint!.ClarifyingQuestions[0].Id == "tx_power" && report.DesignBlueprint!.ClarifyingQuestions[0].WhyNeeded.Contains("Pass/Fail"));
}));

checks.Add(("DGX AI adapter stops after bounded retry and reports Chinese format-incomplete error when still truncated", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("測試持續截斷不無限重試");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);
    var calls = 0;
    var handler = new FakeTokenHttpHandler(_ => {
        calls++;
        var payload = System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "length", message = new { role = "assistant", content = "{\"truncated\": true" } });
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
            Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json")
        });
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, handler);
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(calls == 2 && res.Status == AdapterStatus.Failed && res.Artifacts.IsEmpty && res.OutputDigest is null);
    Assert((res.Message ?? "").Contains("格式不完整") && (res.Message ?? "").Contains("截斷"));
}));

checks.Add(("DGX AI DesignQualityGate parses overlaps, consolidation, answer consistency, spec gaps, and enforces NEEDS_REVISION over false PASS", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("建立自動化審核與報表歸檔流程。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        PutValidGateInput(store, pid, iid)
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] {
            new { topic = "模組職責重複", conclusion = "審核紀錄模組與審核日誌儲存模組皆負責寫入審核結果。", severity = "High", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "selectedModules" } }, improvement = "合併為單一審核紀錄模組。" }
        },
        qualityGate = new {
            verdict = "PASS",
            verdictSummary = "模型試圖誤判為 PASS，但實質存在嚴重問題。",
            moduleOverlaps = new[] {
                new { severity = "High", involvedModules = new[] { "審核紀錄模組", "審核日誌儲存模組" }, overlapType = "Duplicate", reason = "兩模組寫入同一資料表且皆處理稽核狀態。", evidenceSource = "selectedModules", suggestedAction = "合併為審核紀錄與稽核模組" }
            },
            consolidationPlan = new {
                keepModules = new[] { "表單送審控制模組" },
                mergeSuggestions = new[] { new { sourceModules = new[] { "審核紀錄模組", "審核日誌儲存模組" }, targetModuleName = "審核紀錄與稽核模組", primaryResponsibility = "統一記錄審核歷程與狀態稽核", reason = "消除重複寫入與資料不一致風險" } },
                splitSuggestions = Array.Empty<object>(),
                unifiedResourceManagement = "由表單送審控制模組統一管理交易鎖定與重試配額。",
                normalizedModules = new[] {
                    new { name = "表單送審控制模組", uniqueResponsibility = "控管送審狀態機與簽核流轉", interfaceContract = "Submit(FormId) -> ApprovalState", dependencies = "審核紀錄與稽核模組", reuseVerificationStatus = "待人工查證：授權目錄未查得", splitRationale = "隔離狀態流轉與持久化", classification = "Internal" },
                    new { name = "審核紀錄與稽核模組", uniqueResponsibility = "統一持久化審核紀錄與稽核軌跡", interfaceContract = "AppendAudit(DecisionRecord) -> AuditId", dependencies = "無（基礎資料層）", reuseVerificationStatus = "待人工查證：授權目錄未查得", splitRationale = "合併原兩重複日誌模組", classification = "Internal" }
                }
            },
            answerConsistencyFindings = new[] {
                new { questionKey = "ai:q_abc12345", questionText = "逾時未簽核時是否自動升級通知？", engineerAnswer = "API v1", findingType = "OffTopic", severity = "High", explanation = "問題詢問簽核逾時處理，回答僅寫 API v1 未回應原問題。", conflictingSources = new[] { "問題：逾時升級", "回答：API v1" }, suggestedResolution = "請工程師重新明確回答逾時處理規則。" },
                new { questionKey = "ai:q_def67890", questionText = "串接介面版本為何？", engineerAnswer = "API v1", findingType = "VersionConflict", severity = "High", explanation = "流程圖標註 API v2，但回答填寫 API v1，版本衝突不可由 AI 猜測。", conflictingSources = new[] { "流程圖：API v2", "工程師回答：API v1" }, suggestedResolution = "請工程師確認正式版本並統一更新。" }
            },
            specGaps = new[] {
                new { category = "ErrorAndRetry", severity = "High", title = "缺少簽核逾時重試與回滾條件", blockingReason = "未定義重試次數上限與失敗補償策略。", concreteFix = "補齊重試上限、退避策略與回滾動作。", evidenceSource = "流程圖與設計說明", isBlocking = true }
            },
            reuseVerificationAssessment = "授權目錄中未找到任何模組，因此全部需新開發。",
            blockingReasons = new[] { "存在高風險模組重複與版本衝突" },
            engineerNextActions = new[] { "採納合併建議並補齊規格" }
        }
    });
    var handler = new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    }));
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, handler);
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed && res.Artifacts.Length == 1);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.QualityGate is not null);
    Assert(rep.QualityGate!.Verdict == "NEEDS_REVISION");
    Assert(rep.QualityGate.ModuleOverlaps.Length == 1 && rep.QualityGate.ConsolidationPlan.NormalizedModules.Length == 2);
    Assert(rep.QualityGate.AnswerConsistencyFindings.Any(a => a.FindingType == "OffTopic") && rep.QualityGate.AnswerConsistencyFindings.Any(a => a.FindingType == "Conflict"));
    Assert(rep.QualityGate.SpecGaps.Any(g => g.IsBlocking));
    Assert(rep.QualityGate.ReuseVerificationAssessment.Contains("不等於公司不存在") && rep.QualityGate.ReuseVerificationAssessment.Contains("人工查證"));
}));

checks.Add(("DGX AI DesignQualityGate fails visibly without masquerading as PASS on AI error", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("品質審查連線失敗測試");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        PutValidGateInput(store, pid, iid)
    ]);
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.ServiceUnavailable, "{\"error\":\"model busy\"}"));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Failed && res.Artifacts.IsEmpty && res.OutputDigest is null);
}));

checks.Add(("DGX AI ClarifyingQuestions hashes generic sequential IDs q1/q2/q3 to prevent cross-run collisions while keeping semantic IDs", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("驗證動態問題穩定識別碼");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);
    var okJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] {
            new { topic = "問題 ID 穩定性", conclusion = "OK", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" }
        },
        designBlueprint = new {
            requirementSummary = "摘要",
            userScenarios = "情境",
            clarifyingQuestions = new[] {
                new { id = "q1", question = "第一題：模式切換條件為何？", whyNeeded = "決定流程分支", sourceReference = "流程圖節點 A" },
                new { id = "q2", question = "第二題：輸出報表格式為何？", whyNeeded = "決定資料契約", sourceReference = "流程圖節點 B" },
                new { id = "retry_policy", question = "第三題：重試次數上限？", whyNeeded = "決定錯誤處理", sourceReference = "流程圖節點 C" }
            }
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = okJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var qs = rep.DesignBlueprint!.ClarifyingQuestions;
    Assert(qs.Length == 3);
    Assert(qs[0].Id.StartsWith("q_") && qs[0].Id != "q1");
    Assert(qs[1].Id.StartsWith("q_") && qs[1].Id != "q2" && qs[1].Id != qs[0].Id);
    Assert(qs[2].Id == "retry_policy");
}));

checks.Add(("Fail-closed Quality Gate blocks sealing when AI Availability=false and no report or stale report exists", () => {
    var noReport = DesignQualityGatePolicy.EvaluateForSeal(
        aiCurrentlyAvailable: false,
        hasMatchingCurrentReport: false,
        reportVerdict: null,
        verdictSummary: null,
        blockingReasons: null,
        acknowledgeReviewRisks: true);
    Assert(!noReport.Allowed && (noReport.ErrorMessage ?? "").Contains("Fail-Closed"));

    var staleReport = DesignQualityGatePolicy.EvaluateForSeal(
        aiCurrentlyAvailable: false,
        hasMatchingCurrentReport: false,
        reportVerdict: "PASS",
        verdictSummary: "old pass",
        blockingReasons: [],
        acknowledgeReviewRisks: true);
    Assert(!staleReport.Allowed && (staleReport.ErrorMessage ?? "").Contains("Fail-Closed"));
    return Task.CompletedTask;
}));

checks.Add(("Fail-closed Quality Gate blocks NEEDS_REVISION, unacknowledged REVIEW_REQUIRED, and unknown verdicts even when AI Availability=false", () => {
    var needsRev = DesignQualityGatePolicy.EvaluateForSeal(
        aiCurrentlyAvailable: false,
        hasMatchingCurrentReport: true,
        reportVerdict: "NEEDS_REVISION",
        verdictSummary: "重大缺漏",
        blockingReasons: ["模組職責重複"],
        acknowledgeReviewRisks: true);
    Assert(!needsRev.Allowed && (needsRev.ErrorMessage ?? "").Contains("NEEDS_REVISION"));

    var reviewUnack = DesignQualityGatePolicy.EvaluateForSeal(
        aiCurrentlyAvailable: false,
        hasMatchingCurrentReport: true,
        reportVerdict: "REVIEW_REQUIRED",
        verdictSummary: "存在可接受風險",
        blockingReasons: [],
        acknowledgeReviewRisks: false);
    Assert(!reviewUnack.Allowed && reviewUnack.RequiresRiskAcknowledgement && reviewUnack.IsArgumentError);

    var unknownVerdict = DesignQualityGatePolicy.EvaluateForSeal(
        aiCurrentlyAvailable: false,
        hasMatchingCurrentReport: true,
        reportVerdict: "LOCAL_DRAFT_BYPASS",
        verdictSummary: "本機草稿不得冒充通過",
        blockingReasons: [],
        acknowledgeReviewRisks: true);
    Assert(!unknownVerdict.Allowed && (unknownVerdict.ErrorMessage ?? "").Contains("Fail-Closed"));
    return Task.CompletedTask;
}));

checks.Add(("Fail-closed Quality Gate allows reusing valid matching PASS or acknowledged REVIEW_REQUIRED report while DGX is temporarily offline", () => {
    var validPassOffline = DesignQualityGatePolicy.EvaluateForSeal(
        aiCurrentlyAvailable: false,
        hasMatchingCurrentReport: true,
        reportVerdict: "PASS",
        verdictSummary: "規格完整",
        blockingReasons: [],
        acknowledgeReviewRisks: false);
    Assert(validPassOffline.Allowed && !validPassOffline.RequiresRiskAcknowledgement);

    var validReviewOffline = DesignQualityGatePolicy.EvaluateForSeal(
        aiCurrentlyAvailable: false,
        hasMatchingCurrentReport: true,
        reportVerdict: "REVIEW_REQUIRED",
        verdictSummary: "存在風險已確認",
        blockingReasons: [],
        acknowledgeReviewRisks: true);
    Assert(validReviewOffline.Allowed && validReviewOffline.RequiresRiskAcknowledgement);
    return Task.CompletedTask;
}));

checks.Add(("DGX AI DesignBlueprint parses existing failure recoveryAndLoopPaths without dropping recovery flows", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("硬體量測與伺服器檢核流程");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D };
    var imgId = Guid.NewGuid();
    var imgKey = store.Put(pid.Value, iid, imgId, ".png", pngBytes);
    var imgDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(pngBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, imgId, AiInputKind.Image, new("phase1-dev", imgKey), imgDig, "image/png", "NeedsHuman")
    ]);
    var okJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] {
            new { topic = "流程圖／架構圖視覺判讀", conclusion = "辨識設備連線與伺服器檢查回圈。", severity = "Informational", certainty = "Inferred", citations = new[] { new { inputId = imgId.ToString("D"), locator = "流程圖" } }, improvement = "核對回圈條件。" }
        },
        designBlueprint = new {
            requirementSummary = "系統摘要",
            userScenarios = "操作情境",
            flowchart = new {
                nodes = new[] { "連接設備", "伺服器連線檢查", "執行測試" },
                executionSequence = new[] { "連接設備 → 伺服器連線檢查 → 執行測試" },
                decisionBranches = new[] { "連線檢查：Yes 繼續；No 失敗返回" },
                recoveryAndLoopPaths = new[] { "設備連線失敗 → 重新輸入埠號 → 返回連接設備", "伺服器檢查失敗 → 人工檢修後返回檢查" },
                inputsAndOutputs = new[] { "輸入：埠號；輸出：報表" },
                externalInteractions = new[] { "外部伺服器" },
                missingOrExceptionPaths = Array.Empty<string>(),
                simplificationOpportunities = Array.Empty<string>(),
                unclearItems = new[] { "部分細小連線箭頭需人工核對" }
            }
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = okJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.DesignBlueprint!.Flowchart.RecoveryAndLoopPaths.Length == 2);
    Assert(rep.DesignBlueprint.Flowchart.RecoveryAndLoopPaths[0].Contains("返回連接設備"));
}));

checks.Add(("DGX AI QualityGate classifies 待確認/不知道 as Unresolved (never OffTopic) and prevents AiHypothesisOrRisk from blocking", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("單機依序執行測試流程，已有人工重測路徑。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        PutValidGateInput(store, pid, iid)
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] {
            new { topic = "風險與待確認分類", conclusion = "檢核假設風險與待確認問答。", severity = "Low", certainty = "Inferred", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "待確認項依影響追蹤。" }
        },
        qualityGate = new {
            verdict = "NEEDS_REVISION",
            verdictSummary = "模型誤把假設風險與待確認當成阻擋。",
            blockingReasons = new[] { "假設需要分散式鎖定" },
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = new[] { "核心模組" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), unifiedResourceManagement = "單機依序操作", normalizedModules = new[] { new { name = "核心模組", uniqueResponsibility = "執行核心流程", interfaceContract = "Run() -> Result", dependencies = "無", splitRationale = "單一職責", reuseVerificationStatus = "待人工查證", classification = "Internal" } } },
            answerConsistencyFindings = new[] {
                new { questionKey = "ai:q_x1", questionText = "是否需支援並行測試？", engineerAnswer = "待確認", findingType = "OffTopic", severity = "High", explanation = "誤將待確認判為 OffTopic", conflictingSources = Array.Empty<string>(), suggestedResolution = "開發前確認" },
                new { questionKey = "ai:q_x2", questionText = "報表輸出格式？", engineerAnswer = "CSV 固定欄位", findingType = "Consistent", severity = "Informational", explanation = "明確切題", conflictingSources = Array.Empty<string>(), suggestedResolution = "無" }
            },
            specGaps = new[] {
                new { category = "DeviceResourceSafety", evidenceBasis = "AiHypothesisOrRisk", severity = "Critical", title = "假設並行操作需分散式互斥鎖", blockingReason = "未確認是否並行即假設需要互斥鎖", concreteFix = "先確認是否並行操作再決定", evidenceSource = "AI 假設", isBlocking = true },
                new { category = "ErrorHandling", evidenceBasis = "DefinedFact", severity = "High", title = "原圖已有人工重測流程", blockingReason = "不應判缺失", concreteFix = "無", evidenceSource = "流程圖", isBlocking = true }
            },
            reuseVerificationAssessment = "授權目錄未查得，待人工查證。",
            engineerNextActions = new[] { "確認是否並行" }
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var qg = rep.QualityGate!;
    Assert(qg.AnswerConsistencyFindings[0].FindingType == "Unresolved");
    Assert(qg.SpecGaps.Length == 1 && !qg.SpecGaps[0].IsBlocking && qg.SpecGaps[0].Severity == "Medium" && qg.SpecGaps[0].EvidenceBasis == "AiHypothesisOrRisk");
    Assert(qg.Verdict == "REVIEW_REQUIRED");
}));

checks.Add(("DGX AI QualityGate ConsolidationPlan self-consistency validator reconciles missing split targets and detects circular dependencies", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("驗證模組方案自我一致性與循環相依偵測。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        PutValidGateInput(store, pid, iid)
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] {
            new { topic = "模組一致性", conclusion = "檢查拆分與相依方向。", severity = "Medium", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "selectedModules" } }, improvement = "補齊遺漏模組並消除循環。" }
        },
        qualityGate = new {
            verdict = "PASS",
            verdictSummary = "模型漏列拆分出的 Report Generator 且存在 A<->B 循環相依。",
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new {
                keepModules = new[] { "ModuleA" },
                mergeSuggestions = Array.Empty<object>(),
                splitSuggestions = new[] { new { sourceModule = "Monolith", targetModules = new[] { "ModuleA", "Report Generator" }, reason = "分離報表產出責任" } },
                unifiedResourceManagement = "由 ModuleA 管理",
                normalizedModules = new[] {
                    new { name = "ModuleA", uniqueResponsibility = "流程編排", interfaceContract = "Run() -> Ok", dependencies = "依賴 ModuleB", splitRationale = "編排", reuseVerificationStatus = "待人工查證", classification = "Internal" },
                    new { name = "ModuleB", uniqueResponsibility = "執行工作", interfaceContract = "Exec() -> Ok", dependencies = "反向依賴 ModuleA", splitRationale = "執行", reuseVerificationStatus = "待人工查證", classification = "Internal" }
                }
            },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = Array.Empty<object>(),
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var qg = rep.QualityGate!;
    Assert(qg.ConsolidationPlan.NormalizedModules.Any(m => m.Name == "Report Generator"));
    Assert(qg.ModuleOverlaps.Any(o => o.OverlapType == "CircularDependency"));
    Assert(qg.ConsolidationPlan.ConsistencyNotes.Length >= 2);
    Assert(qg.Verdict == "NEEDS_REVISION");
}));

checks.Add(("DGX AI QualityGate classifies mixed non-blocking AiHypothesisOrRisk + UnresolvedRequirement as REVIEW_REQUIRED and ignores unbacked raw blockingReasons", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("混合非阻擋假設與待確認需求測試。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        PutValidGateInput(store, pid, iid)
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] {
            new { topic = "混合非阻擋檢查", conclusion = "存在假設風險與非阻擋待確認項。", severity = "Low", certainty = "Inferred", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "標註待確認並追蹤。" }
        },
        qualityGate = new {
            verdict = "NEEDS_REVISION",
            verdictSummary = "模型誤把混合非阻擋項目與純文字 blockingReasons 判為 NEEDS_REVISION。",
            blockingReasons = new[] { "假設需要並行鎖定", "尚未確認報表欄位排序" },
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new {
                keepModules = new[] { "主控模組" },
                mergeSuggestions = Array.Empty<object>(),
                splitSuggestions = Array.Empty<object>(),
                unifiedResourceManagement = "單機依序執行",
                normalizedModules = new[] { new { name = "主控模組", uniqueResponsibility = "控管核心流程", interfaceContract = "Run() -> Ok", dependencies = "無", splitRationale = "單一職責", reuseVerificationStatus = "待人工查證", classification = "Internal" } }
            },
            answerConsistencyFindings = new[] {
                new { questionKey = "ai:q_opt1", questionText = "報表欄位排序偏好？", engineerAnswer = "待確認", findingType = "Unresolved", severity = "Low", explanation = "屬非阻擋待確認項目", conflictingSources = Array.Empty<string>(), suggestedResolution = "開發前確認" }
            },
            specGaps = new[] {
                new { category = "DeviceResourceSafety", evidenceBasis = "AiHypothesisOrRisk", severity = "High", title = "未確認並行即假設需要互斥鎖", blockingReason = "屬 AI 推論假設", concreteFix = "先確認是否並行", evidenceSource = "AI 假設", isBlocking = true },
                new { category = "DataFormat", evidenceBasis = "UnresolvedRequirement", severity = "Medium", title = "報表欄位排序待確認", blockingReason = "非核心實作阻擋項", concreteFix = "與使用者確認欄位順序", evidenceSource = "qaRecords", isBlocking = false }
            },
            reuseVerificationAssessment = "授權目錄未查得，待人工查證。",
            engineerNextActions = new[] { "確認非阻擋事項" }
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var qg = rep.QualityGate!;
    Assert(qg.Verdict == "REVIEW_REQUIRED");
    Assert(qg.BlockingReasons.Length == 0);
    Assert(qg.SpecGaps.Length == 2 && qg.SpecGaps.All(g => !g.IsBlocking));
}));

checks.Add(("DGX AI QualityGate refuses blocking solely on unbacked raw LLM blockingReasons without structured findings (returns REVIEW_REQUIRED, never PASS)", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("無結構化阻擋項但模型給出純文字 blockingReasons 測試。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        PutValidGateInput(store, pid, iid)
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] {
            new { topic = "無結構化佐證", conclusion = "未發現具體模組或規格缺漏。", severity = "Informational", certainty = "Inferred", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" }
        },
        qualityGate = new {
            verdict = "NEEDS_REVISION",
            verdictSummary = "模型僅輸出無佐證純文字阻擋理由。",
            blockingReasons = new[] { "感覺整體架構還可以更好" },
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = new[] { "核心模組" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = new[] { new { name = "核心模組", uniqueResponsibility = "執行核心邏輯", interfaceContract = "Run() -> Ok", dependencies = "無", splitRationale = "單一職責", reuseVerificationStatus = "待人工查證", classification = "Internal" } } },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = Array.Empty<object>(),
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.QualityGate!.Verdict == "REVIEW_REQUIRED" && rep.QualityGate.BlockingReasons.Length == 0);
}));

checks.Add(("DGX AI QualityGate still enforces NEEDS_REVISION when mixed non-blocking items also contain real Conflict, OffTopic, major module overlap, or MissingMandatorySpec", async () => {
    async Task AssertRealBlockerForcesNeedsRevision(object[] overlaps, object[] answers, object[] gaps)
    {
        var store = new InMemoryArtifactStore();
        var pid = new ProjectId(Guid.NewGuid());
        var iid = Guid.NewGuid();
        var reqBytes = System.Text.Encoding.UTF8.GetBytes("回歸驗證實質阻擋項必然維持 NEEDS_REVISION。");
        var reqId = Guid.NewGuid();
        var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
        var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
        var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
            new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
            PutValidGateInput(store, pid, iid)
        ]);
        var allGaps = new object[] {
            new { category = "DeviceResourceSafety", evidenceBasis = "AiHypothesisOrRisk", severity = "Medium", title = "假設風險", blockingReason = "非阻擋", concreteFix = "先確認", evidenceSource = "AI", isBlocking = false },
            new { category = "DataFormat", evidenceBasis = "UnresolvedRequirement", severity = "Low", title = "非阻擋待確認", blockingReason = "非阻擋", concreteFix = "追蹤", evidenceSource = "qa", isBlocking = false }
        }.Concat(gaps).ToArray();
        var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
            observations = new[] { new { topic = "回歸測試", conclusion = "驗證實質阻擋。", severity = "High", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "修正阻擋項。" } },
            qualityGate = new {
                verdict = "PASS",
                verdictSummary = "模型誤判為 PASS。",
                blockingReasons = Array.Empty<string>(),
                moduleOverlaps = overlaps,
                consolidationPlan = new { keepModules = new[] { "核心模組" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = new[] { new { name = "核心模組", uniqueResponsibility = "核心邏輯", interfaceContract = "Run() -> Ok", dependencies = "無", splitRationale = "單一職責", reuseVerificationStatus = "待人工查證", classification = "Internal" } } },
                answerConsistencyFindings = answers,
                specGaps = allGaps,
                reuseVerificationAssessment = "待人工查證。",
                engineerNextActions = Array.Empty<string>()
            }
        });
        var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
            model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
        })));
        var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
        Assert(res.Status == AdapterStatus.Completed);
        var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
        Assert(rep.QualityGate!.Verdict == "NEEDS_REVISION" && rep.QualityGate.BlockingReasons.Length >= 1);
    }

    // 1) Real Conflict
    await AssertRealBlockerForcesNeedsRevision([], [new { questionKey = "ai:q1", questionText = "API 版本？", engineerAnswer = "v1", findingType = "Conflict", severity = "High", explanation = "需求為 v2，回答為 v1", conflictingSources = new[] { "需求：v2", "回答：v1" }, suggestedResolution = "確認版本" }], []);
    // 2) Real OffTopic
    await AssertRealBlockerForcesNeedsRevision([], [new { questionKey = "ai:q2", questionText = "權限規則？", engineerAnswer = "CSV", findingType = "OffTopic", severity = "High", explanation = "答非所問", conflictingSources = Array.Empty<string>(), suggestedResolution = "重答" }], []);
    // 3) Real major module overlap
    await AssertRealBlockerForcesNeedsRevision([new { severity = "High", involvedModules = new[] { "模組A", "模組B" }, overlapType = "Duplicate", reason = "職責完全重複", evidenceSource = "selectedModules", suggestedAction = "合併" }], [], []);
    // 4) Real MissingMandatorySpec
    await AssertRealBlockerForcesNeedsRevision([], [], [new { category = "InterfaceContract", evidenceBasis = "MissingMandatorySpec", severity = "High", title = "缺少必要 API 契約", blockingReason = "無法開發外部呼叫", concreteFix = "補齊端點與欄位", evidenceSource = "需求", isBlocking = true }]);
}));

checks.Add(("DGX AI QualityGate enforces NEEDS_REVISION when a core flowchart capability is Missing (dispatcher does not cover concrete tool execution)", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("需執行前置初始化、工具A執行、工具B執行與結果記錄。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        PutValidGateInput(store, pid, iid, ("共用調度模組", "Dispatch(Job) -> State", "流程排程與分派"), ("資料持久化模組", "Save(Result) -> Id", "負責結果儲存與匯出"))
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "功能覆蓋缺漏", conclusion = "僅採納抽象調度模組，缺少具體工具執行與前置初始化模組。", severity = "High", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "selectedModules" } }, improvement = "恢復候選模組或明確指派實作責任。" } },
        qualityGate = new {
            verdict = "PASS",
            verdictSummary = "模型誤判 PASS，但核心能力實際缺失。",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new {
                keepModules = new[] { "共用調度模組" },
                mergeSuggestions = Array.Empty<object>(),
                splitSuggestions = Array.Empty<object>(),
                handoffMappings = new[] {
                    new { sourceModuleName = "舊工具執行模組", disposition = "Replace", targetModules = new[] { "工具執行適配器" }, coveredResponsibilities = "執行具體外部工具指令", reason = "補齊實作能力" }
                },
                unifiedResourceManagement = "無",
                normalizedModules = new[] {
                    new { name = "共用調度模組", uniqueResponsibility = "流程排程與分派", interfaceContract = "Dispatch(Job) -> State", dependencies = "工具執行適配器", splitRationale = "分離調度與執行", reuseVerificationStatus = "待人工查證", classification = "Internal" }
                }
            },
            capabilityCoverageFindings = new[] {
                new { capabilityName = "具體外部工具執行", sourceEvidence = "流程圖執行節點", coverageStatus = "Missing", coveredByModules = Array.Empty<string>(), reason = "共用調度模組僅負責排程分派，不等於具體工具執行實作。", isBlocking = true },
                new { capabilityName = "結果記錄", sourceEvidence = "需求尾段", coverageStatus = "Covered", coveredByModules = new[] { "資料持久化模組" }, reason = "名稱不同但職責已完整涵蓋結果儲存與匯出。", isBlocking = false }
            },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = Array.Empty<object>(),
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = new[] { "恢復未採納之工具執行模組" }
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var qg = rep.QualityGate!;
    Assert(qg.Verdict == "NEEDS_REVISION");
    Assert(qg.CapabilityCoverageFindings.Length == 2);
    Assert(qg.SpecGaps.Any(g => g.Category == "CapabilityCoverage" && g.IsBlocking && g.Title.Contains("具體外部工具執行")));
    // Covered capability under a different name MUST NOT generate a false gap!
    Assert(!qg.SpecGaps.Any(g => g.Title.Contains("結果記錄")));
    // Handoff target "工具執行適配器" missing from normalizedModules MUST be reconciled automatically!
    Assert(qg.ConsolidationPlan.NormalizedModules.Any(m => m.Name == "工具執行適配器"));
}));

checks.Add(("DGX AI QualityGate does NOT false-positive when all core capabilities are Covered under renamed modules", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("驗證不同模組名稱完整承接核心能力不誤報缺漏。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        PutValidGateInput(store, pid, iid, ("執行引擎模組", "Exec() -> Ok", "執行核心工作"), ("報表歸檔模組", "Save() -> Path", "記錄結果並產出報表"))
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "功能完整覆蓋", conclusion = "所有核心能力皆已由正規化模組承接。", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "selectedModules" } }, improvement = "無" } },
        qualityGate = new {
            verdict = "PASS",
            verdictSummary = "所有核心能力完整承接且無重複衝突。",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = new[] { "執行引擎模組", "報表歸檔模組" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = new[] { new { name = "執行引擎模組", uniqueResponsibility = "執行核心工作", interfaceContract = "Exec() -> Ok", dependencies = "報表歸檔模組", splitRationale = "單一職責", reuseVerificationStatus = "待人工查證", classification = "Internal" }, new { name = "報表歸檔模組", uniqueResponsibility = "記錄結果並產出報表", interfaceContract = "Save() -> Path", dependencies = "無", splitRationale = "單一職責", reuseVerificationStatus = "待人工查證", classification = "Internal" } } },
            capabilityCoverageFindings = new[] {
                new { capabilityName = "資料結果記錄", sourceEvidence = "需求", coverageStatus = "Covered", coveredByModules = new[] { "報表歸檔模組" }, reason = "雖改名為報表歸檔模組但職責完整涵蓋結果記錄。", isBlocking = false }
            },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = Array.Empty<object>(),
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.QualityGate!.Verdict == "PASS" && rep.QualityGate.SpecGaps.Length == 0 && rep.QualityGate.CapabilityCoverageFindings.Length == 1);
}));

checks.Add(("DGX AI DesignBlueprint parses 5-category guidance (KnownFacts, ResolvedTechnicalItems, RecommendedDesigns, UnresolvedItems) and allows 0 clarifyingQuestions", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("訂單開立 API：稅率固定 5%，逾時 30 秒，JWT 驗證，PostgreSQL 交易。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);
    var okJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "需求已完整", conclusion = "業務規則已明確，無須額外提問。", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求全文" } }, improvement = "直接進入模組確認。" } },
        designBlueprint = new {
            requirementSummary = "訂單與電子發票開立 API。",
            userScenarios = "後端服務呼叫開立發票。",
            questionDecisionSummary = "原始需求已包含全部業務規則，AI 自行解決 JWT 與 DB 交易細節，無須提問（0 題）。",
            knownFacts = new[] { new { topic = "稅率與逾時", fact = "稅率固定 5%，外部逾時 30 秒", sourceReference = "原始需求" } },
            resolvedTechnicalItems = new[] { new { topic = "JWT 驗證與資料庫交易", explanation = "屬標準後端技術實作", appliedApproach = "中介層驗簽與 ACID 交易", sourceReference = "通用工程知識" } },
            recommendedDesigns = new[] { new { topic = "外部呼叫重試策略", recommendedOption = "指數退避重試 3 次", alternatives = new[] { "固定間隔重試", "佇列非同步重試" }, rationale = "兼顧穩定與即時回應", businessAssumptions = new[] { "開票 API 支援冪等鍵" } } },
            unresolvedItems = Array.Empty<object>(),
            clarifyingQuestions = Array.Empty<object>()
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = okJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var bp = rep.DesignBlueprint!;
    Assert(bp.ClarifyingQuestions.Length == 0);
    Assert(bp.KnownFacts.Length == 1 && bp.ResolvedTechnicalItems.Length == 1 && bp.RecommendedDesigns.Length == 1);
    Assert(bp.QuestionDecisionSummary.Contains("0 題"));
}));

checks.Add(("DGX AI DesignBlueprint filters out misplaced TechnicalKnowledge/RecommendedDesign and suppresses concretely answered questions", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("多作業點量測流程，未說明執行順序。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var ctxBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        schemaVersion = "ai-design-context/1.1",
        answeredQuestions = new[] {
            new { key = "ai:report_fmt", question = "報表匯出格式為何？", answer = "固定輸出 CSV 與摘要 Markdown" },
            new { key = "ai:exec_mode", question = "多個作業點如何執行？", answer = "待確認" }
        }
    });
    var ctxId = Guid.NewGuid();
    var ctxKey = store.Put(pid.Value, iid, ctxId, ".json", ctxBytes);
    var ctxDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(ctxBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, ctxId, AiInputKind.DocumentText, new("phase1-dev", ctxKey), ctxDig, "application/json", "ReadSuccess")
    ]);
    var okJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "執行模式歧義", conclusion = "需由使用者決定執行順序。", severity = "Medium", certainty = "Inferred", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "提供白話選項。" } },
        designBlueprint = new {
            requirementSummary = "多點位作業系統。",
            userScenarios = "操作員執行作業。",
            clarifyingQuestions = new[] {
                new { id = "tech_quiz", category = "TechnicalKnowledge", question = "請說明多執行緒鎖定語法？", whyNeeded = "不應考使用者", sourceReference = "技術細節", options = Array.Empty<string>(), aiSuggestedOption = "使用標準 SemaphoreSlim", blocksConfirmation = false },
                new { id = "arch_quiz", category = "RecommendedDesign", question = "請自行設計錯誤處理架構？", whyNeeded = "應由 AI 推薦", sourceReference = "架構設計", options = new[] { "分層例外處理" }, aiSuggestedOption = "統一中介層處理", blocksConfirmation = false },
                new { id = "report_fmt", category = "UserDecisionRequired", question = "報表匯出格式為何？", whyNeeded = "已回答過不應重問", sourceReference = "既有回答", options = new[] { "CSV", "PDF" }, aiSuggestedOption = "CSV", blocksConfirmation = false },
                new { id = "exec_mode", category = "UserDecisionRequired", question = "多個作業點需要依序執行、同時執行，還是由使用者自行選擇？", whyNeeded = "決定流程控制與資源配置", sourceReference = "流程多點位分支", options = new[] { "依序逐點執行", "同時並行執行", "由操作員執行前自由選擇" }, aiSuggestedOption = "預設依序逐點執行，並保留單點重跑", blocksConfirmation = true }
            }
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = okJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var bp = rep.DesignBlueprint!;
    Assert(bp.ClarifyingQuestions.Length == 1 && bp.ClarifyingQuestions[0].Id == "exec_mode" && bp.ClarifyingQuestions[0].Options.Length == 3);
    Assert(bp.ResolvedTechnicalItems.Length == 1 && bp.RecommendedDesigns.Length == 1);
    Assert(bp.KnownFacts.Any(k => k.Fact.Contains("CSV")));
}));

checks.Add(("DGX AI QualityGate never blocks on AiResolvedTechnical/AiRecommendedPendingAdoption, treats 由 AI 建議 as Unresolved assumption, and still blocks on UserDecisionRequired", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("測試 AI 技術解題不阻擋、由 AI 建議不視為已確認、關鍵業務決策仍阻擋。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        PutValidGateInput(store, pid, iid)
    ]);
    var qgAdvisoryJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "技術已解與假設揭露", conclusion = "無實質阻擋，但有 AI 建議假設待確認。", severity = "Low", certainty = "Inferred", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "核對假設。" } },
        qualityGate = new {
            verdict = "PASS",
            verdictSummary = "測試防呆。",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = new[] { "主模組" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = new[] { new { name = "主模組", uniqueResponsibility = "主流程", interfaceContract = "Run() -> Ok", dependencies = "無", splitRationale = "單一職責", reuseVerificationStatus = "待人工查證", classification = "Internal" } } },
            answerConsistencyFindings = new[] {
                new { questionKey = "ai:q_mode", questionText = "執行模式？", engineerAnswer = "由 AI 建議：依序執行", findingType = "Consistent", severity = "Informational", explanation = "模型誤把由 AI 建議直接算已確認", conflictingSources = Array.Empty<string>(), suggestedResolution = "核對假設" }
            },
            specGaps = new[] {
                new { category = "InterfaceContract", evidenceBasis = "AiResolvedTechnical", severity = "High", title = "標準分頁參數語法", blockingReason = "AI 技術問題不應阻擋", concreteFix = "AI 已提供實作", evidenceSource = "技術知識", isBlocking = true },
                new { category = "ErrorHandling", evidenceBasis = "AiRecommendedPendingAdoption", severity = "High", title = "建議採用指數退避重試", blockingReason = "AI 建議方案不應阻擋", concreteFix = "工程師視需要採納", evidenceSource = "AI 推薦", isBlocking = true }
            },
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });
    var adapterA = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgAdvisoryJson }
    })));
    var resA = await adapterA.AnalyzeAsync(req, CancellationToken.None);
    var repA = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(resA.Artifacts[0].Location.ObjectKey, resA.Artifacts[0].Digest))!;
    Assert(repA.QualityGate!.AnswerConsistencyFindings[0].FindingType == "Unresolved");
    Assert(repA.QualityGate.SpecGaps.All(g => !g.IsBlocking));
    Assert(repA.QualityGate.Verdict == "REVIEW_REQUIRED");

    var qgBlockJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "關鍵業務未決", conclusion = "核心驗收門檻未定阻擋開發。", severity = "High", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "決定核心規則。" } },
        qualityGate = new {
            verdict = "PASS",
            verdictSummary = "模型誤判 PASS。",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = new[] { "主模組" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = new[] { new { name = "主模組", uniqueResponsibility = "主流程", interfaceContract = "Run() -> Ok", dependencies = "無", splitRationale = "單一職責", reuseVerificationStatus = "待人工查證", classification = "Internal" } } },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = new[] {
                new { category = "PassFailCriteria", evidenceBasis = "UserDecisionRequired", severity = "High", title = "缺少必要業務結算規則", blockingReason = "無法決定核心帳務計算邏輯", concreteFix = "請使用者從具體選項確認規則", evidenceSource = "需求", isBlocking = true }
            },
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });
    var adapterB = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgBlockJson }
    })));
    var resB = await adapterB.AnalyzeAsync(req, CancellationToken.None);
    var repB = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(resB.Artifacts[0].Location.ObjectKey, resB.Artifacts[0].Digest))!;
    Assert(repB.QualityGate!.Verdict == "NEEDS_REVISION" && repB.QualityGate.BlockingReasons.Length >= 1);
}));

checks.Add(("DGX AI Two-Stage modular architecture runs Stage 1 RequiredCapabilities -> Stage 2 >6 modules with SharedInterfaces and reconciles missing capability mappings", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("複雜多外部工具整合系統：需支援兩套不同外部量測工具、前置檢查、流程編排、資料持久化、報表匯出與權限稽核。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);

    var stage1Json = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "能力盤點完成", conclusion = "已完成必要功能清單盤點。", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "進入第二階段模組設計。" } },
        designBlueprint = new {
            requirementSummary = "複雜多外部工具整合系統。",
            userScenarios = "工程師執行多工具自動化流程。",
            questionDecisionSummary = "已盤點 8 項核心能力，無額外業務提問（0 題）。",
            requiredCapabilities = new[] {
                new { id = "cap_01", name = "流程編排控制", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "JobSpec -> RunResult", externalDependency = "無", errorAndRecoveryBehavior = "失敗回報並提供重跑", acceptanceCriteria = "完整跑完流程", hasUnresolvedBusinessRule = false },
                new { id = "cap_02", name = "前置環境檢查", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "EnvConfig -> CheckStatus", externalDependency = "本機網路與裝置介面", errorAndRecoveryBehavior = "檢查失敗提示修正後重試", acceptanceCriteria = "異常時阻擋執行", hasUnresolvedBusinessRule = false },
                new { id = "cap_03", name = "外部執行引擎 A", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "RunArgs -> MetricSet", externalDependency = "外部工具 CLI A", errorAndRecoveryBehavior = "逾時中止並回收資源", acceptanceCriteria = "獨立執行成功", hasUnresolvedBusinessRule = false },
                new { id = "cap_04", name = "外部執行引擎 B", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "RunArgs -> MetricSet", externalDependency = "外部工具 SDK B", errorAndRecoveryBehavior = "逾時中止並回收資源", acceptanceCriteria = "獨立執行成功", hasUnresolvedBusinessRule = false },
                new { id = "cap_05", name = "狀態監測收集", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "Target -> Telemetry", externalDependency = "監控端點", errorAndRecoveryBehavior = "重試並記錄中斷", acceptanceCriteria = "數據可追溯", hasUnresolvedBusinessRule = false },
                new { id = "cap_06", name = "資料儲存服務", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "RunResult -> RecordId", externalDependency = "關聯式資料庫", errorAndRecoveryBehavior = "交易回滾", acceptanceCriteria = "完整保存結果", hasUnresolvedBusinessRule = false },
                new { id = "cap_07", name = "報表匯出服務", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "RecordId -> ReportFile", externalDependency = "檔案系統", errorAndRecoveryBehavior = "輸出失敗回報原因", acceptanceCriteria = "產出格式正確", hasUnresolvedBusinessRule = false },
                new { id = "cap_08", name = "未對照稽核能力", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "Action -> AuditLog", externalDependency = "稽核儲存", errorAndRecoveryBehavior = "寫入失敗告警", acceptanceCriteria = "完整留存稽核", hasUnresolvedBusinessRule = false }
            },
            suggestedModules = Array.Empty<object>(),
            clarifyingQuestions = Array.Empty<object>()
        }
    });

    var stage2Json = System.Text.Json.JsonSerializer.Serialize(new {
        systemArchitectureAndDataFlow = "採用分層架構：編排層透過共用抽象介面呼叫各自獨立的外部工具 Adapter，並由獨立資料層保存結果。",
        sharedInterfaces = new[] {
            new {
                interfaceName = "IExecutionEnginePort",
                businessPurpose = "統一多種外部量測／執行引擎的呼叫契約",
                contractOperations = "ExecuteAsync(RunArgs) -> MetricSet",
                concreteAdapters = new[] { "EngineAAdapter", "EngineBAdapter" },
                replaceabilityBoundary = "引擎 A 與引擎 B 各自封裝獨立 CLI/SDK，升級或替換互不影響上層編排。",
                unverifiedCapabilities = new[] { "引擎 B 進階參數契約待查證" }
            }
        },
        suggestedModules = new[] {
            new { name = "WorkflowOrchestrator", moduleRole = "Orchestrator", responsibility = "協調主流程與狀態流轉，不直接實作外部工具", interfaceContract = "Run(JobSpec) -> RunResult", sharedInterface = "", dependencies = "IExecutionEnginePort, PrecheckService, TelemetryCollector, ResultRepository", replaceability = "純內部流程邏輯", externalTechnology = "無", coveredCapabilities = new[] { "流程編排控制" }, splitRationale = "編排與執行分離", reuseAssessment = "待人工查證", classification = "Internal" },
            new { name = "PrecheckService", moduleRole = "CoreImplementation", responsibility = "執行環境前置檢查與恢復提示", interfaceContract = "Verify(EnvConfig) -> CheckStatus", sharedInterface = "", dependencies = "無", replaceability = "獨立規則可擴充", externalTechnology = "本機介面", coveredCapabilities = new[] { "前置環境檢查" }, splitRationale = "獨立生命週期", reuseAssessment = "待人工查證", classification = "Internal" },
            new { name = "ExecutionEngineContract", moduleRole = "SharedInterface", responsibility = "定義統一外部執行抽象介面與結果模型", interfaceContract = "IExecutionEnginePort", sharedInterface = "IExecutionEnginePort", dependencies = "無", replaceability = "穩定抽象契約", externalTechnology = "無", coveredCapabilities = Array.Empty<string>(), splitRationale = "隔離上層編排與底層工具", reuseAssessment = "待人工查證", classification = "SharedCandidate" },
            new { name = "EngineAAdapter", moduleRole = "ExternalAdapter", responsibility = "封裝外部工具 CLI A 之執行與輸出解析", interfaceContract = "IExecutionEnginePort.ExecuteAsync", sharedInterface = "IExecutionEnginePort", dependencies = "ExecutionEngineContract", replaceability = "可獨立升級或替換 CLI A", externalTechnology = "外部工具 CLI A", coveredCapabilities = new[] { "外部執行引擎 A" }, splitRationale = "獨立外部工具依賴", reuseAssessment = "待人工查證", classification = "Internal" },
            new { name = "EngineBAdapter", moduleRole = "ExternalAdapter", responsibility = "封裝外部工具 SDK B 之執行與輸出解析", interfaceContract = "IExecutionEnginePort.ExecuteAsync", sharedInterface = "IExecutionEnginePort", dependencies = "ExecutionEngineContract", replaceability = "可獨立升級或替換 SDK B", externalTechnology = "外部工具 SDK B", coveredCapabilities = new[] { "外部執行引擎 B" }, splitRationale = "獨立外部工具依賴", reuseAssessment = "待人工查證", classification = "Internal" },
            new { name = "TelemetryCollector", moduleRole = "ExternalAdapter", responsibility = "收集執行過程狀態遙測指標", interfaceContract = "Sample(Target) -> Telemetry", sharedInterface = "", dependencies = "無", replaceability = "監控來源可獨立替換", externalTechnology = "監控端點", coveredCapabilities = new[] { "狀態監測收集" }, splitRationale = "獨立量測生命週期", reuseAssessment = "待人工查證", classification = "Internal" },
            new { name = "ResultRepository", moduleRole = "DataProcessing", responsibility = "負責交易寫入與查詢執行結果", interfaceContract = "Save(RunResult) -> RecordId", sharedInterface = "", dependencies = "無", replaceability = "儲存後端可抽換", externalTechnology = "關聯式資料庫", coveredCapabilities = new[] { "資料儲存服務" }, splitRationale = "隔離資料持久化", reuseAssessment = "待人工查證", classification = "Internal" },
            new { name = "ReportExporter", moduleRole = "DataProcessing", responsibility = "產生可下載報表檔案", interfaceContract = "Export(RecordId) -> ReportFile", sharedInterface = "", dependencies = "ResultRepository", replaceability = "報表格式可獨立擴充", externalTechnology = "檔案系統", coveredCapabilities = new[] { "報表匯出服務" }, splitRationale = "匯出格式與儲存解耦", reuseAssessment = "待人工查證", classification = "Internal" }
        },
        capabilityMappings = new[] {
            new { capabilityId = "cap_01", capabilityName = "流程編排控制", primaryModule = "WorkflowOrchestrator", collaboratingModules = Array.Empty<string>(), interfaceContract = "Run(JobSpec)", acceptanceTest = "主流程正常完成", coverageStatus = "Covered", remediationProposal = "" },
            new { capabilityId = "cap_02", capabilityName = "前置環境檢查", primaryModule = "PrecheckService", collaboratingModules = Array.Empty<string>(), interfaceContract = "Verify(EnvConfig)", acceptanceTest = "環境異常時正確阻擋", coverageStatus = "Covered", remediationProposal = "" },
            new { capabilityId = "cap_03", capabilityName = "外部執行引擎 A", primaryModule = "EngineAAdapter", collaboratingModules = new[] { "ExecutionEngineContract" }, interfaceContract = "IExecutionEnginePort.ExecuteAsync", acceptanceTest = "獨立測試引擎 A", coverageStatus = "Covered", remediationProposal = "" },
            new { capabilityId = "cap_04", capabilityName = "外部執行引擎 B", primaryModule = "EngineBAdapter", collaboratingModules = new[] { "ExecutionEngineContract" }, interfaceContract = "IExecutionEnginePort.ExecuteAsync", acceptanceTest = "獨立測試引擎 B", coverageStatus = "Covered", remediationProposal = "" },
            new { capabilityId = "cap_05", capabilityName = "狀態監測收集", primaryModule = "TelemetryCollector", collaboratingModules = Array.Empty<string>(), interfaceContract = "Sample(Target)", acceptanceTest = "成功收集遙測", coverageStatus = "Covered", remediationProposal = "" },
            new { capabilityId = "cap_06", capabilityName = "資料儲存服務", primaryModule = "ResultRepository", collaboratingModules = Array.Empty<string>(), interfaceContract = "Save(RunResult)", acceptanceTest = "寫入並可回查", coverageStatus = "Covered", remediationProposal = "" },
            new { capabilityId = "cap_07", capabilityName = "報表匯出服務", primaryModule = "ReportExporter", collaboratingModules = new[] { "ResultRepository" }, interfaceContract = "Export(RecordId)", acceptanceTest = "成功匯出檔案", coverageStatus = "Covered", remediationProposal = "" }
        },
        reuseAndModularityAssessment = "僅依授權目錄查證，未查得項目待人工查證。",
        developmentTasks = new[] { "建立 IExecutionEnginePort", "實作 EngineAAdapter 與 EngineBAdapter" },
        acceptanceTests = new[] { "驗證雙引擎可獨立替換與測試" }
    });

    var callCount = 0;
    var seqHandler = new FuncHttpHandler(_ => {
        callCount++;
        var payload = callCount == 1 ? stage1Json : stage2Json;
        var respJson = System.Text.Json.JsonSerializer.Serialize(new {
            model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = payload }
        });
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(respJson, System.Text.Encoding.UTF8, "application/json") };
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, seqHandler);
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed && callCount is >= 2 and <= 3);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var bp = rep.DesignBlueprint!;
    Assert(bp.ArchitectureAnalysisMode == "TwoStage");
    Assert(bp.RequiredCapabilities.Length == 8);
    Assert(bp.SuggestedModules.Length == 8);
    Assert(bp.SharedInterfaces.Length == 1 && bp.SharedInterfaces[0].ConcreteAdapters.Length == 2);
    Assert(bp.CapabilityMappings.Length == 8);
    var cap08 = bp.CapabilityMappings.Single(c => c.CapabilityId == "cap_08");
    Assert(cap08.CoverageStatus == "Missing" && !string.IsNullOrWhiteSpace(cap08.RemediationProposal));
}));

checks.Add(("DGX AI DesignBlueprint supports small single-module design (<2 modules) without forced over-splitting", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("小型單一工具：讀取 CSV 轉換欄位命名並輸出 JSON 檔。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);
    var singleModJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "精簡單模組設計", conclusion = "需求單純無須過度拆分。", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "維持單一模組。" } },
        designBlueprint = new {
            requirementSummary = "CSV 轉 JSON 命令列小工具。",
            userScenarios = "開發者單次執行轉換。",
            requiredCapabilities = new[] { new { id = "cap_01", name = "CSV 轉換為 JSON", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "CsvPath -> JsonPath", externalDependency = "無", errorAndRecoveryBehavior = "格式錯誤回報行號", acceptanceCriteria = "輸出合法 JSON", hasUnresolvedBusinessRule = false } },
            suggestedModules = new[] { new { name = "CsvToJsonConverter", moduleRole = "DataProcessing", responsibility = "讀取 CSV 並轉換輸出 JSON", interfaceContract = "Convert(inPath, outPath) -> Result", sharedInterface = "", dependencies = "無", replaceability = "單一工具無須額外抽象", externalTechnology = "無", coveredCapabilities = new[] { "CSV 轉換為 JSON" }, splitRationale = "需求單純，拆分為多模組只會增加無意義複雜度", reuseAssessment = "待人工查證", classification = "Internal" } },
            capabilityMappings = new[] { new { capabilityId = "cap_01", capabilityName = "CSV 轉換為 JSON", primaryModule = "CsvToJsonConverter", collaboratingModules = Array.Empty<string>(), interfaceContract = "Convert(inPath, outPath)", acceptanceTest = "轉換合法 CSV 成功", coverageStatus = "Covered", remediationProposal = "" } },
            clarifyingQuestions = Array.Empty<object>()
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = singleModJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.DesignBlueprint!.SuggestedModules.Length == 1 && rep.DesignBlueprint.ClarifyingQuestions.Length == 0);
}));

checks.Add(("DGX AI QualityGate parses 9-dimension ArchitectureChecks, supports >8 normalizedModules, and downgrades unbacked Blocking checks to Advisory", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("複雜多整合系統品質審查測試。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        PutValidGateInput(store, pid, iid)
    ]);
    var tenMods = Enumerable.Range(1, 10).Select(i => new {
        name = $"Module{i}", moduleRole = i == 1 ? "Orchestrator" : "ExternalAdapter",
        uniqueResponsibility = $"職責 {i}", interfaceContract = $"Run{i}() -> Ok",
        sharedInterface = i > 5 ? "ISharedPort" : "", dependencies = "無",
        replaceability = "可獨立替換", coveredCapabilities = new[] { $"Cap{i}" },
        splitRationale = "獨立邊界", reuseVerificationStatus = "待人工查證", classification = "Internal"
    }).ToArray();
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "架構審查完成", conclusion = "10 個模組職責清楚。", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "可選優化。" } },
        qualityGate = new {
            verdict = "REVIEW_REQUIRED",
            verdictSummary = "無重大阻擋，僅有可選風格建議。",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = tenMods.Select(m => m.name).ToArray(), mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "各模組獨立管理", normalizedModules = tenMods },
            capabilityCoverageFindings = Array.Empty<object>(),
            architectureChecks = new[] {
                new { dimension = "ResponsibilityCoverage", status = "Pass", summary = "所有必要功能皆已覆蓋", evidenceSource = "能力對照表", suggestedFix = "" },
                new { dimension = "Replaceability", status = "Pass", summary = "外部工具透過共用介面隔離", evidenceSource = "ISharedPort", suggestedFix = "" },
                new { dimension = "Testability", status = "Blocking", summary = "風格偏好：建議改用另一套 DI 框架（無實質阻擋）", evidenceSource = "AI 風格偏好", suggestedFix = "可選優化" }
            },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = Array.Empty<object>(),
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.QualityGate!.ConsolidationPlan.NormalizedModules.Length == 10);
    Assert(rep.QualityGate.ArchitectureChecks.Length == 3);
    Assert(rep.QualityGate.ArchitectureChecks[2].Status == "Advisory");
    Assert(rep.QualityGate.Verdict != "NEEDS_REVISION");
}));

checks.Add(("DGX AI ReconcileBlueprintTraceability rejects false Covered claims (missing contract, Orchestrator masquerading as external tool, CoveredCapabilities auto-fill, substring name guessing, missing coverageStatus)", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("多外部服務整合系統：包含外部支付閘道、外部通知服務與報表匯出。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);

    var blueprintJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "證據覆蓋防誤判測試", conclusion = "測試各類偽造 Covered 情境。", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "補齊契約。" } },
        designBlueprint = new {
            requirementSummary = "多外部服務系統。",
            userScenarios = "呼叫外部服務。",
            securityPermissionsAndErrors = "統一錯誤碼與重試紀錄。",
            requiredCapabilities = new[] {
                new { id = "cap_pay", name = "外部支付執行", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "PayReq -> PayResp", externalDependency = "外部支付閘道 API", errorAndRecoveryBehavior = "逾時重試", acceptanceCriteria = "扣款成功回傳交易號", hasUnresolvedBusinessRule = false },
                new { id = "cap_notify", name = "外部通知寄送", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "Msg -> SentStatus", externalDependency = "外部通知 API", errorAndRecoveryBehavior = "失敗進佇列", acceptanceCriteria = "成功送達通知", hasUnresolvedBusinessRule = false },
                new { id = "cap_report", name = "報表匯出", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "Query -> CsvFile", externalDependency = "無（純內部邏輯）", errorAndRecoveryBehavior = "匯出失敗回報原因", acceptanceCriteria = "成功產出 CSV", hasUnresolvedBusinessRule = false },
                new { id = "cap_audit", name = "稽核紀錄", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "Event -> AuditId", externalDependency = "無（純內部邏輯）", errorAndRecoveryBehavior = "寫入失敗告警", acceptanceCriteria = "寫入稽核資料表", hasUnresolvedBusinessRule = false },
                new { id = "cap_valid", name = "帳務計算", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "Order -> Total", externalDependency = "無（純內部邏輯）", errorAndRecoveryBehavior = "金額異常拒絕", acceptanceCriteria = "稅額計算精確", hasUnresolvedBusinessRule = false }
            },
            suggestedModules = new[] {
                new { name = "FlowOrchestrator", moduleRole = "Orchestrator", responsibility = "編排主流程", interfaceContract = "Run(Order) -> Result", sharedInterface = "", dependencies = "BillingService", replaceability = "純編排", externalTechnology = "無", coveredCapabilities = new[] { "外部支付執行" }, splitRationale = "流程調度", reuseAssessment = "待人工查證", classification = "Internal" },
                new { name = "NotifyAdapter", moduleRole = "ExternalAdapter", responsibility = "寄送通知", interfaceContract = "待補", sharedInterface = "", dependencies = "無", replaceability = "可替換", externalTechnology = "外部通知 API", coveredCapabilities = new[] { "外部通知寄送" }, splitRationale = "外部隔離", reuseAssessment = "待人工查證", classification = "Internal" },
                new { name = "ReportService", moduleRole = "DataProcessing", responsibility = "匯出報表檔案", interfaceContract = "Export(Query) -> CsvFile", sharedInterface = "", dependencies = "無", replaceability = "可擴充", externalTechnology = "無", coveredCapabilities = new[] { "報表匯出", "稽核紀錄" }, splitRationale = "獨立輸出", reuseAssessment = "待人工查證", classification = "Internal" },
                new { name = "BillingService", moduleRole = "CoreImplementation", responsibility = "計算訂單含稅總額與折扣驗證", interfaceContract = "Calculate(Order) -> TotalAmount", sharedInterface = "", dependencies = "無", replaceability = "純核心邏輯", externalTechnology = "無", coveredCapabilities = new[] { "帳務計算" }, splitRationale = "核心計價", reuseAssessment = "待人工查證", classification = "Internal" }
            },
            capabilityMappings = new[] {
                // 1) Orchestrator alone falsely claiming Covered for external API execution -> MUST downgrade to Partial!
                new { capabilityId = "cap_pay", capabilityName = "外部支付執行", primaryModule = "FlowOrchestrator", collaboratingModules = Array.Empty<string>(), interfaceContract = "Run(Order)", acceptanceTest = "支付成功", coverageStatus = "Covered", remediationProposal = "" },
                // 2) Placeholder contract "待補" falsely claiming Covered -> MUST downgrade to Partial!
                new { capabilityId = "cap_notify", capabilityName = "外部通知寄送", primaryModule = "NotifyAdapter", collaboratingModules = Array.Empty<string>(), interfaceContract = "待補", acceptanceTest = "寄送成功", coverageStatus = "Covered", remediationProposal = "" },
                // 3) Missing coverageStatus + substring module name "Report" (not exact "ReportService") -> MUST NOT match substring and MUST NOT default to Covered!
                new { capabilityId = "cap_report", capabilityName = "報表匯出", primaryModule = "Report", collaboratingModules = Array.Empty<string>(), interfaceContract = "Export(Query) -> CsvFile", acceptanceTest = "產出報表", coverageStatus = "", remediationProposal = "" },
                // 4) cap_audit intentionally omitted from capabilityMappings even though ReportService listed it in coveredCapabilities -> MUST be Partial (NEVER auto-Covered!)
                // 5) Truly valid covered capability with exact module, concrete responsibility, concrete I/O, and concrete acceptance test -> stays Covered!
                new { capabilityId = "cap_valid", capabilityName = "帳務計算", primaryModule = "BillingService", collaboratingModules = Array.Empty<string>(), interfaceContract = "Calculate(Order) -> TotalAmount", acceptanceTest = "驗證 5% 稅額計算無誤", coverageStatus = "Covered", remediationProposal = "" }
            },
            clarifyingQuestions = Array.Empty<object>()
        }
    });

    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = blueprintJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var maps = rep.DesignBlueprint!.CapabilityMappings.ToDictionary(x => x.CapabilityId, StringComparer.OrdinalIgnoreCase);

    Assert(maps["cap_pay"].CoverageStatus == "Partial" && !string.IsNullOrWhiteSpace(maps["cap_pay"].RemediationProposal));
    Assert(maps["cap_notify"].CoverageStatus == "Partial" && !string.IsNullOrWhiteSpace(maps["cap_notify"].RemediationProposal));
    Assert(maps["cap_report"].CoverageStatus == "Missing");
    Assert(maps["cap_audit"].CoverageStatus == "Partial");
    Assert(maps["cap_valid"].CoverageStatus == "Covered");
}));

checks.Add(("DGX AI QualityGate rejects false Covered claims citing rejected/unadopted modules, missing contracts, or Orchestrator-only external tools, and catches omitted core RequiredCapabilities", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("測試 QualityGate 證據導向覆蓋查核。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));

    var gateInputBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        schemaVersion = "ai-quality-gate-input/1.0",
        selectedModules = new[] {
            new { name = "WorkflowOrchestrator", interfaceContract = "Run(Job) -> Result", responsibilityAndDependencies = "主流程調度｜角色：Orchestrator｜相依關係：ExternalGateway" },
            new { name = "PlaceholderModule", interfaceContract = "待補", responsibilityAndDependencies = "待補" },
            new { name = "RealCalcService", interfaceContract = "Calc(Input) -> Output", responsibilityAndDependencies = "核心計價規則實作｜角色：CoreImplementation" }
        },
        unselectedCandidateModules = new[] {
            new { name = "RejectedToolAdapter", status = "Rejected" }
        },
        requiredCapabilities = new[] {
            new { id = "cap_1", name = "被拒絕工具能力", isCore = true, sourceEvidence = "需求1", inputsAndOutputs = "In -> Out", externalDependency = "工具 A", errorAndRecoveryBehavior = "報錯", acceptanceCriteria = "執行成功", hasUnresolvedBusinessRule = false },
            new { id = "cap_2", name = "空契約能力", isCore = true, sourceEvidence = "需求2", inputsAndOutputs = "In -> Out", externalDependency = "無", errorAndRecoveryBehavior = "報錯", acceptanceCriteria = "執行成功", hasUnresolvedBusinessRule = false },
            new { id = "cap_3", name = "調度假冒外部能力", isCore = true, sourceEvidence = "需求3", inputsAndOutputs = "In -> Out", externalDependency = "外部 API B", errorAndRecoveryBehavior = "逾時重試", acceptanceCriteria = "呼叫成功", hasUnresolvedBusinessRule = false },
            new { id = "cap_4", name = "模型漏列核心能力", isCore = true, sourceEvidence = "需求4", inputsAndOutputs = "In -> Out", externalDependency = "無", errorAndRecoveryBehavior = "報錯", acceptanceCriteria = "資料入庫", hasUnresolvedBusinessRule = false },
            new { id = "cap_5", name = "真實已覆蓋能力", isCore = true, sourceEvidence = "需求5", inputsAndOutputs = "Input -> Output", externalDependency = "無", errorAndRecoveryBehavior = "報錯", acceptanceCriteria = "計算精確", hasUnresolvedBusinessRule = false }
        }
    });
    var giId = Guid.NewGuid();
    var giKey = store.Put(pid.Value, iid, giId, ".json", gateInputBytes);
    var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(gateInputBytes));

    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
    ]);

    // LLM falsely claims PASS and marks cap_1..cap_3 Covered, omits cap_4!
    var falsePassQgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "模型誤判覆蓋", conclusion = "模型全部誤判為 Covered。", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" } },
        qualityGate = new {
            verdict = "PASS",
            verdictSummary = "模型誤判全數通過。",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = new[] { "WorkflowOrchestrator", "PlaceholderModule", "RealCalcService" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = Array.Empty<object>() },
            capabilityCoverageFindings = new[] {
                new { capabilityName = "被拒絕工具能力", sourceEvidence = "需求1", coverageStatus = "Covered", coveredByModules = new[] { "RejectedToolAdapter" }, reason = "誤用已拒絕模組", isBlocking = false },
                new { capabilityName = "空契約能力", sourceEvidence = "需求2", coverageStatus = "Covered", coveredByModules = new[] { "PlaceholderModule" }, reason = "空契約假覆蓋", isBlocking = false },
                new { capabilityName = "調度假冒外部能力", sourceEvidence = "需求3", coverageStatus = "Covered", coveredByModules = new[] { "WorkflowOrchestrator" }, reason = "編排假冒外部執行", isBlocking = false },
                new { capabilityName = "真實已覆蓋能力", sourceEvidence = "需求5", coverageStatus = "Covered", coveredByModules = new[] { "RealCalcService" }, reason = "具備完整契約", isBlocking = false }
            },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = Array.Empty<object>(),
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });

    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = falsePassQgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var qg = rep.QualityGate!;
    var byCap = qg.CapabilityCoverageFindings.ToDictionary(x => x.CapabilityName, StringComparer.OrdinalIgnoreCase);

    Assert(byCap["被拒絕工具能力"].CoverageStatus == "Missing" && byCap["被拒絕工具能力"].CoveredByModules.Length == 0 && byCap["被拒絕工具能力"].IsBlocking);
    Assert(byCap["空契約能力"].CoverageStatus == "Partial" && byCap["空契約能力"].IsBlocking);
    Assert(byCap["調度假冒外部能力"].CoverageStatus == "Partial" && byCap["調度假冒外部能力"].IsBlocking);
    Assert(byCap["模型漏列核心能力"].CoverageStatus == "Missing" && byCap["模型漏列核心能力"].IsBlocking);
    Assert(byCap["真實已覆蓋能力"].CoverageStatus == "Covered" && !byCap["真實已覆蓋能力"].IsBlocking);
    Assert(qg.Verdict == "NEEDS_REVISION");
}));

checks.Add(("DGX AI explicitly reports capacity overflow (>32 modules) instead of silently truncating", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("超大系統容量上限防靜默截斷測試。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);
    var tooManyMods = Enumerable.Range(1, 35).Select(i => new {
        name = $"Mod{i}", responsibility = $"職責 {i}", interfaceContract = $"Run{i}() -> Ok",
        dependencies = "無", splitRationale = "邊界", reuseAssessment = "待查證", classification = "Internal"
    }).ToArray();
    var overflowJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "超量測試", conclusion = "超過安全容量。", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "拆分。" } },
        designBlueprint = new { requirementSummary = "超大系統", userScenarios = "測試", suggestedModules = tooManyMods }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = overflowJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Failed && res.Message!.Contains("超過系統安全處理容量上限"));
}));

checks.Add(("DGX AI QualityGate Fail-Closed: rejects missing authoritative ai-quality-gate-input (never falls back to model PASS)", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("缺少權威證據時不得允許模型自評 PASS。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);
    var passJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "模型自評", conclusion = "OK", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" } },
        qualityGate = new { verdict = "PASS", verdictSummary = "自評 PASS", blockingReasons = Array.Empty<string>(), moduleOverlaps = Array.Empty<object>(), consolidationPlan = new { keepModules = Array.Empty<string>(), mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "", normalizedModules = Array.Empty<object>() }, answerConsistencyFindings = Array.Empty<object>(), specGaps = Array.Empty<object>(), reuseVerificationAssessment = "", engineerNextActions = Array.Empty<string>() }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = passJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Failed && res.Message!.Contains("缺少有效權威輸入證據"));
}));

checks.Add(("DGX AI QualityGate Fail-Closed: rejects corrupted JSON, digest mismatch, invalid schema, and missing selectedModules", async () => {
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("損壞證據測試。");
    var reqId = Guid.NewGuid();
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var stubOk = new StubHttpHandler(System.Net.HttpStatusCode.OK, "{}");

    // 1) Corrupted JSON
    {
        var store = new InMemoryArtifactStore();
        var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
        var badBytes = System.Text.Encoding.UTF8.GetBytes("{ broken json !!!");
        var giId = Guid.NewGuid();
        var giKey = store.Put(pid.Value, iid, giId, ".json", badBytes);
        var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(badBytes));
        var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
            new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
            new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
        ]);
        var res = await new DgxOllamaAiAnalysis(store, dgxCfg, stubOk).AnalyzeAsync(req, CancellationToken.None);
        Assert(res.Status == AdapterStatus.Failed && res.Message!.Contains("JSON 格式損壞"));
    }

    // 2) Digest mismatch / tampered artifact
    {
        var store = new InMemoryArtifactStore();
        var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
        var okBytes = System.Text.Encoding.UTF8.GetBytes("{\"schemaVersion\":\"ai-quality-gate-input/1.0\",\"selectedModules\":[]}");
        var giId = Guid.NewGuid();
        var giKey = store.Put(pid.Value, iid, giId, ".json", okBytes);
        var fakeDig = new string('a', 64);
        var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
            new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
            new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), fakeDig, "application/json", "ReadSuccess")
        ]);
        var res = await new DgxOllamaAiAnalysis(store, dgxCfg, stubOk).AnalyzeAsync(req, CancellationToken.None);
        Assert(res.Status == AdapterStatus.Failed && res.Message!.Contains("雜湊"));
    }

    // 3) Invalid schemaVersion
    {
        var store = new InMemoryArtifactStore();
        var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
        var badSchema = System.Text.Encoding.UTF8.GetBytes("{\"schemaVersion\":\"unknown/0.1\",\"selectedModules\":[]}");
        var giId = Guid.NewGuid();
        var giKey = store.Put(pid.Value, iid, giId, ".json", badSchema);
        var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(badSchema));
        var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
            new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
            new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
        ]);
        var res = await new DgxOllamaAiAnalysis(store, dgxCfg, stubOk).AnalyzeAsync(req, CancellationToken.None);
        Assert(res.Status == AdapterStatus.Failed && res.Message!.Contains("schemaVersion 不合法"));
    }

    // 4) Missing selectedModules required field
    {
        var store = new InMemoryArtifactStore();
        var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
        var noMods = System.Text.Encoding.UTF8.GetBytes("{\"schemaVersion\":\"ai-quality-gate-input/1.0\"}");
        var giId = Guid.NewGuid();
        var giKey = store.Put(pid.Value, iid, giId, ".json", noMods);
        var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(noMods));
        var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
            new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
            new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
        ]);
        var res = await new DgxOllamaAiAnalysis(store, dgxCfg, stubOk).AnalyzeAsync(req, CancellationToken.None);
        Assert(res.Status == AdapterStatus.Failed && res.Message!.Contains("selectedModules"));
    }
}));

checks.Add(("DGX AI QualityGate Fail-Closed: NEVER swallows UnauthorizedAccessException when reading authoritative evidence", async () => {
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqId = Guid.NewGuid();
    var giId = Guid.NewGuid();
    var reqDig = new string('1', 64);
    var giDig = new string('2', 64);
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", $"{pid.Value:D}/{iid:D}/r.txt"), reqDig, "text/plain", "ReadSuccess"),
        new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", $"{pid.Value:D}/{iid:D}/g.json"), giDig, "application/json", "ReadSuccess")
    ]);
    var denied = false;
    try
    {
        await new DgxOllamaAiAnalysis(new DenyReadStore(), dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, "{}")).AnalyzeAsync(req, CancellationToken.None);
    }
    catch (UnauthorizedAccessException)
    {
        denied = true;
    }
    Assert(denied);
}));

checks.Add(("DGX AI Stage 2 parses NonGoals, CoreDataModels, and StateLifecycles into DesignBlueprint", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("資產預約系統需求。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);
    var s1 = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "盤點", conclusion = "完成", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" } },
        designBlueprint = new {
            requirementSummary = "預約系統。",
            userScenarios = "員工預約。",
            requiredCapabilities = new[] { new { id = "cap_01", name = "預約建立", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "Req -> Booking", externalDependency = "無", errorAndRecoveryBehavior = "衝突拒絕", acceptanceCriteria = "成功建立", hasUnresolvedBusinessRule = false } },
            suggestedModules = Array.Empty<object>(),
            clarifyingQuestions = Array.Empty<object>()
        }
    });
    var s2 = System.Text.Json.JsonSerializer.Serialize(new {
        systemArchitectureAndDataFlow = "分層單體架構。",
        nonGoals = new[] { "不負責硬體實體配電施工", "不替代企業財務分攤系統" },
        coreDataModels = new[] { new { entityName = "Booking", keyFields = "BookingId: Guid, Status: BookingStatus, StartUtc: DateTimeOffset", relationships = "N:1 Resource", validationAndConstraints = "同一資源時段不可重疊" }, new { entityName = "Resource", keyFields = "ResourceId: Guid, Name: String", relationships = "1:N Booking", validationAndConstraints = "Name 唯一" } },
        stateLifecycles = new[] { new { entityName = "Booking", states = new[] { "Scheduled", "Active", "Completed", "Cancelled" }, allowedTransitions = new[] { "Scheduled -> Active（簽到）", "Active -> Completed（簽退）" }, errorOrFallbackStates = "異常時維持原狀態並記錄稽核" } },
        suggestedModules = new[] { new { name = "BookingService", moduleRole = "CoreImplementation", responsibility = "處理預約建立與衝突驗證", interfaceContract = "Reserve(userId, resId, start, end) -> Result<Booking> | Errors: CONFLICT", sharedInterface = "", dependencies = "無", replaceability = "純領域邏輯", externalTechnology = "無", coveredCapabilities = new[] { "預約建立" }, splitRationale = "單一職責", reuseAssessment = "待人工查證", classification = "Internal" } },
        capabilityMappings = new[] { new { capabilityId = "cap_01", capabilityName = "預約建立", primaryModule = "BookingService", collaboratingModules = Array.Empty<string>(), interfaceContract = "Reserve(userId, resId, start, end) -> Result<Booking>", acceptanceTest = "重疊時段回傳 CONFLICT", coverageStatus = "Covered", remediationProposal = "" } }
    });
    var calls = 0;
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new FuncHttpHandler(_ => {
        calls++;
        var content = calls == 1 ? s1 : s2;
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content } }), System.Text.Encoding.UTF8, "application/json")
        };
    }));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed && calls == 2);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var bp = rep.DesignBlueprint!;
    Assert(bp.NonGoals.Length == 2 && bp.CoreDataModels.Length == 2 && bp.StateLifecycles.Length == 1);
    Assert(bp.CoreDataModels[0].EntityName == "Booking" && bp.StateLifecycles[0].States.Length == 4);
}));


static AiInputReference PutValidGateInput(InMemoryArtifactStore store, ProjectId pid, Guid iid, params (string Name, string Contract, string Resp)[] mods)
{
    var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        schemaVersion = "ai-quality-gate-input/1.0",
        selectedModules = mods.Select(m => new { name = m.Name, interfaceContract = m.Contract, responsibilityAndDependencies = m.Resp }).ToArray(),
        requiredCapabilities = Array.Empty<object>()
    });
    var id = Guid.NewGuid();
    var key = store.Put(pid.Value, iid, id, ".json", bytes);
    var dig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
    return new(pid, id, AiInputKind.DocumentText, new("phase1-dev", key), dig, "application/json", "ReadSuccess");
}

checks.Add(("DesignMaturityGateEvaluator Rule A: external API pending WITH Port/Adapter isolation under CoreWithMockableExternals yields REVIEW_REQUIRED with explicit disclosure (never pretends live integration passed)", () => {
    var gaps = new[] {
        new AiSpecGapFinding("InterfaceContract", "High", "外部閘道 API 規格待查證", "具體欄位與錯誤碼待向 IT 確認", "以 Port/Adapter 隔離並使用 Mock", "需求", true)
        { EvidenceBasis = "ExternalSpecPending", HasPortAdapterIsolation = true, InvolvesUndefinedSafetyControl = false }
    };
    var eval1 = DesignMaturityGateEvaluator.Evaluate(DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, [], [], gaps, []);
    var eval2 = DesignMaturityGateEvaluator.Evaluate(DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, [], [], gaps, []);
    Assert(eval1.Verdict == "REVIEW_REQUIRED" && eval2.Verdict == "REVIEW_REQUIRED");
    Assert(!eval1.HasVerifiedBlocker && eval1.BlockingReasons.Length == 0);
    Assert(eval1.MaturityScopeDisclosure.Contains("Mock") && eval1.MaturityScopeDisclosure.Contains("不代表實際外部整合已通過"));
    return Task.CompletedTask;
}));

checks.Add(("DesignMaturityGateEvaluator Rule C: external API pending under FullLiveIntegrationRequired OR without Port/Adapter isolation ALWAYS blocks as NEEDS_REVISION", () => {
    var isolatedGap = new[] {
        new AiSpecGapFinding("InterfaceContract", "Medium", "外部 API 規格尚未取得", "尚未取得欄位規格", "向 IT 取得契約", "需求", false)
        { EvidenceBasis = "ExternalSpecPending", HasPortAdapterIsolation = true, InvolvesUndefinedSafetyControl = false }
    };
    var evalLive = DesignMaturityGateEvaluator.Evaluate(DesignMaturityGateEvaluator.ScopeFullLiveIntegrationRequired, [], [], isolatedGap, []);
    Assert(evalLive.Verdict == "NEEDS_REVISION" && evalLive.HasVerifiedBlocker && evalLive.BlockingReasons.Length == 1);

    var unisolatedGap = new[] {
        new AiSpecGapFinding("InterfaceContract", "Medium", "外部 API 規格尚未取得", "未透過 Port/Adapter 隔離", "先定義 Port 與 Adapter", "需求", false)
        { EvidenceBasis = "ExternalSpecPending", HasPortAdapterIsolation = false, InvolvesUndefinedSafetyControl = false }
    };
    var evalNoIso = DesignMaturityGateEvaluator.Evaluate(DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, [], [], unisolatedGap, []);
    Assert(evalNoIso.Verdict == "NEEDS_REVISION" && evalNoIso.HasVerifiedBlocker);
    return Task.CompletedTask;
}));

checks.Add(("DesignMaturityGateEvaluator Rule D: undefined safety/physical-access/device-control behavior ALWAYS blocks as NEEDS_REVISION even when Port/Adapter exists", () => {
    var safetyGap = new[] {
        new AiSpecGapFinding("DeviceResourceSafety", "Medium", "高風險實體斷電安全行為未定義", "超時未定義是否允許強制斷電，恐損壞實體設備與樣品", "明確定義安全斷電規則", "需求", false)
        { EvidenceBasis = "ExternalSpecPending", HasPortAdapterIsolation = true, InvolvesUndefinedSafetyControl = true }
    };
    var eval = DesignMaturityGateEvaluator.Evaluate(DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, [], [], safetyGap, []);
    Assert(eval.Verdict == "NEEDS_REVISION" && eval.HasVerifiedBlocker && eval.MaturityScopeDisclosure.Contains("高風險操作"));
    return Task.CompletedTask;
}));

checks.Add(("DesignMaturityGateEvaluator Rule B & Rule E: missing core business decision blocks (NEEDS_REVISION), while optional tech optimization stays Advisory (REVIEW_REQUIRED) and clean complete design yields PASS", () => {
    // Rule B
    var bizGap = new[] {
        new AiSpecGapFinding("BusinessRule", "High", "核心逾期處置規則未決", "無法實作核心狀態流轉", "請使用者選擇明確規則", "需求", false)
        { EvidenceBasis = "UserDecisionRequired" }
    };
    Assert(DesignMaturityGateEvaluator.Evaluate(null, [], [], bizGap, []).Verdict == "NEEDS_REVISION");

    // Rule E
    var optGap = new[] {
        new AiSpecGapFinding("Performance", "High", "建議新增非必要快取層", "可選效能優化", "視需求評估", "AI", true)
        { EvidenceBasis = "AiRecommendedPendingAdoption" }
    };
    var optEval = DesignMaturityGateEvaluator.Evaluate(null, [], [], optGap, []);
    Assert(optEval.Verdict == "REVIEW_REQUIRED" && !optEval.HasVerifiedBlocker);

    // Clean complete design -> PASS
    var cleanEval = DesignMaturityGateEvaluator.Evaluate(DesignMaturityGateEvaluator.ScopeFullLiveIntegrationRequired, [], [], [], [
        new AiCapabilityCoverageFinding("核心預約", "需求1", "Covered", ["BookingCoreService"], "具完整契約", false)
    ]);
    Assert(cleanEval.Verdict == "PASS" && cleanEval.BlockingReasons.Length == 0);
    return Task.CompletedTask;
}));

checks.Add(("DGX AI QualityGate deterministically yields identical REVIEW_REQUIRED regardless of whether LLM guesses PASS or NEEDS_REVISION for isolated ExternalSpecPending", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("核心設計完整但外部 API 欄位尚未向 IT 取得。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));

    var giBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        schemaVersion = "ai-quality-gate-input/1.0",
        designScope = "CoreWithMockableExternals",
        selectedModules = new[] {
            new { name = "CoreService", interfaceContract = "Run(actor) -> Result<Ok>", responsibilityAndDependencies = "核心領域規則｜角色：CoreImplementation｜相依關係：IExternalPort" },
            new { name = "VendorApiAdapter", interfaceContract = "CallVendor(req) -> Result<VendorResp>", responsibilityAndDependencies = "封裝外部廠商閘道｜角色：ExternalAdapter｜共用介面：IExternalPort" }
        },
        sharedInterfaces = new[] {
            new { InterfaceName = "IExternalPort", BusinessPurpose = "隔離外部廠商閘道契約", ContractOperations = "CallVendor(req) -> Result<VendorResp>", ConcreteAdapters = new[] { "VendorApiAdapter" }, UnverifiedCapabilities = new[] { "外部廠商 API 欄位待查證" } }
        },
        requiredCapabilities = Array.Empty<object>()
    });
    var giId = Guid.NewGuid();
    var giKey = store.Put(pid.Value, iid, giId, ".json", giBytes);
    var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(giBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
    ]);

    foreach (var llmGuess in new[] { "NEEDS_REVISION", "REVIEW_REQUIRED", "PASS" })
    {
        var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
            observations = new[] { new { topic = "外部規格待查證", conclusion = "已透過 Adapter 隔離。", severity = "Medium", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "補齊外部 API 欄位。" } },
            qualityGate = new {
                verdict = llmGuess,
                verdictSummary = "核心架構完整，外部 API 規格待查證。",
                blockingReasons = new[] { "外部 API 規格缺失" },
                moduleOverlaps = Array.Empty<object>(),
                consolidationPlan = new { keepModules = new[] { "CoreService", "VendorApiAdapter" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = Array.Empty<object>() },
                answerConsistencyFindings = Array.Empty<object>(),
                specGaps = new[] {
                    new { category = "InterfaceContract", evidenceBasis = "MissingMandatorySpec", severity = "High", title = "外部廠商 API 規格缺失", blockingReason = "透過 IExternalPort 呼叫的具體欄位、驗證方式與錯誤碼尚未取得", concreteFix = "向 IT 取得 API 文件，核心先以 Mock 開發", evidenceSource = "需求", isBlocking = true }
                },
                reuseVerificationAssessment = "待人工查證。",
                engineerNextActions = Array.Empty<string>()
            }
        });
        var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
            model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
        })));
        var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
        Assert(res.Status == AdapterStatus.Completed);
        var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
        Assert(rep.QualityGate!.Verdict == "REVIEW_REQUIRED");
        Assert(rep.QualityGate.SpecGaps[0].EvidenceBasis == "ExternalSpecPending" && !rep.QualityGate.SpecGaps[0].IsBlocking);
        Assert(rep.QualityGate.MaturityScopeDisclosure.Contains("不代表實際外部整合已通過"));
    }
}));

checks.Add(("DesignMaturityGateEvaluator Fail-Closed: Unconfirmed design scope NEVER silently defaults to Mock when ExternalSpecPending exists", () => {
    Assert(DesignMaturityGateEvaluator.NormalizeScope(null) == DesignMaturityGateEvaluator.ScopeUnconfirmed);
    Assert(DesignMaturityGateEvaluator.NormalizeScope("") == DesignMaturityGateEvaluator.ScopeUnconfirmed);
    Assert(DesignMaturityGateEvaluator.NormalizeScope("unknown") == DesignMaturityGateEvaluator.ScopeUnconfirmed);
    var isolatedGap = new[] {
        new AiSpecGapFinding("InterfaceContract", "Medium", "外部金流 API 規格尚未取得", "詳細欄位待確認", "先以 Mock 開發", "需求", false)
        { EvidenceBasis = "ExternalSpecPending", HasPortAdapterIsolation = true, InvolvesUndefinedSafetyControl = false }
    };
    var evalUnconfirmed = DesignMaturityGateEvaluator.Evaluate(null, [], [], isolatedGap, []);
    Assert(evalUnconfirmed.Verdict == "NEEDS_REVISION" && evalUnconfirmed.HasVerifiedBlocker);
    Assert(evalUnconfirmed.MaturityScopeDisclosure.Contains("尚未於步驟 3 明確確認開發範圍"));
    var hint = DesignMaturityGateEvaluator.DetectRequirementIntegrationHint("系統須與企業外部系統進行正式串接與即時控制。");
    Assert(hint.MentionsExternalIntegration && hint.ExplicitlyDemandsLiveIntegration);
    return Task.CompletedTask;
}));

checks.Add(("Anti-Fake-Isolation 1: LLM claiming hasPortAdapterIsolation=true with NO matching Adapter/Port MUST Fail-Closed as NEEDS_REVISION", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("系統須整合外部帳務計費 API。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var giBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        schemaVersion = "ai-quality-gate-input/1.0",
        designScope = "CoreWithMockableExternals",
        selectedModules = new[] {
            new { name = "BillingCoreService", interfaceContract = "Charge(id) -> Result", responsibilityAndDependencies = "帳務核心邏輯｜角色：CoreImplementation" }
        },
        sharedInterfaces = Array.Empty<object>(),
        requiredCapabilities = Array.Empty<object>()
    });
    var giId = Guid.NewGuid();
    var giKey = store.Put(pid.Value, iid, giId, ".json", giBytes);
    var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(giBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "外部計費", conclusion = "LLM 假稱已隔離。", severity = "Low", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" } },
        qualityGate = new {
            verdict = "REVIEW_REQUIRED",
            verdictSummary = "LLM 自稱已隔離。",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = new[] { "BillingCoreService" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = Array.Empty<object>() },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = new[] {
                new { category = "InterfaceContract", evidenceBasis = "ExternalSpecPending", severity = "Medium", title = "外部帳務計費 API 詳細規格", blockingReason = "欄位與錯誤碼待查證", concreteFix = "使用 Mock", evidenceSource = "需求", isBlocking = false, hasPortAdapterIsolation = true }
            },
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.QualityGate!.Verdict == "NEEDS_REVISION");
    Assert(!rep.QualityGate.SpecGaps[0].HasPortAdapterIsolation && rep.QualityGate.SpecGaps[0].IsBlocking);
}));

checks.Add(("Anti-Fake-Isolation 2: Unrelated Adapter (NotificationAdapter) MUST NOT satisfy isolation for PaymentGateway API gap", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("系統發送通知並串接外部刷卡支付閘道 API。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var giBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        schemaVersion = "ai-quality-gate-input/1.0",
        designScope = "CoreWithMockableExternals",
        selectedModules = new[] {
            new { name = "OrderOrchestrator", interfaceContract = "Checkout(id) -> Result", responsibilityAndDependencies = "結帳編排｜角色：Orchestrator｜相依關係：INotificationPort" },
            new { name = "NotificationAdapter", interfaceContract = "SendMail(to, msg) -> Result", responsibilityAndDependencies = "發送郵件通知｜角色：ExternalAdapter｜共用介面：INotificationPort" }
        },
        sharedInterfaces = new[] {
            new { InterfaceName = "INotificationPort", BusinessPurpose = "寄送郵件通知", ContractOperations = "SendMail(to, msg) -> Result", ConcreteAdapters = new[] { "NotificationAdapter" }, UnverifiedCapabilities = Array.Empty<string>() }
        },
        requiredCapabilities = Array.Empty<object>()
    });
    var giId = Guid.NewGuid();
    var giKey = store.Put(pid.Value, iid, giId, ".json", giBytes);
    var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(giBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "支付規格", conclusion = "刷卡支付 API 規格待查證。", severity = "Medium", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "補齊支付 Adapter" } },
        qualityGate = new {
            verdict = "REVIEW_REQUIRED",
            verdictSummary = "系統已有 NotificationAdapter。",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = new[] { "OrderOrchestrator", "NotificationAdapter" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = Array.Empty<object>() },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = new[] {
                new { category = "InterfaceContract", evidenceBasis = "ExternalSpecPending", severity = "Medium", title = "外部刷卡支付閘道 API 詳細規格", blockingReason = "刷卡清算欄位與錯誤碼尚未取得", concreteFix = "建立 IPaymentPort 與 PaymentAdapter", evidenceSource = "需求", isBlocking = false, hasPortAdapterIsolation = true }
            },
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.QualityGate!.Verdict == "NEEDS_REVISION");
    Assert(!rep.QualityGate.SpecGaps[0].HasPortAdapterIsolation && rep.QualityGate.SpecGaps[0].IsBlocking);
    Assert(rep.QualityGate.SpecGaps[0].IsolationVerificationNote!.Contains("無關 Adapter 不可充當隔離證據"));
}));

checks.Add(("Anti-Fake-Isolation 3: Orchestrator directly coupled to concrete Adapter (violating DIP) MUST Fail-Closed as NEEDS_REVISION", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("系統須串接外部倉儲物流追蹤 API。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var giBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        schemaVersion = "ai-quality-gate-input/1.0",
        designScope = "CoreWithMockableExternals",
        selectedModules = new[] {
            new { name = "ShipmentOrchestrator", interfaceContract = "Dispatch(id) -> Result", responsibilityAndDependencies = "物流編排｜角色：Orchestrator｜相依關係：LogisticsApiAdapter" },
            new { name = "LogisticsApiAdapter", interfaceContract = "Track(id) -> Result<TrackInfo>", responsibilityAndDependencies = "封裝外部倉儲物流追蹤 API｜角色：ExternalAdapter｜共用介面：ILogisticsPort" }
        },
        sharedInterfaces = new[] {
            new { InterfaceName = "ILogisticsPort", BusinessPurpose = "倉儲物流追蹤", ContractOperations = "Track(id) -> Result<TrackInfo>", ConcreteAdapters = new[] { "LogisticsApiAdapter" }, UnverifiedCapabilities = new[] { "倉儲物流 API 欄位待查證" } }
        },
        requiredCapabilities = Array.Empty<object>()
    });
    var giId = Guid.NewGuid();
    var giKey = store.Put(pid.Value, iid, giId, ".json", giBytes);
    var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(giBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "物流規格", conclusion = "物流追蹤 API 待查證。", severity = "Medium", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "改為依賴抽象介面" } },
        qualityGate = new {
            verdict = "REVIEW_REQUIRED",
            verdictSummary = "有 Adapter。",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = new[] { "ShipmentOrchestrator", "LogisticsApiAdapter" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = Array.Empty<object>() },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = new[] {
                new { category = "InterfaceContract", evidenceBasis = "ExternalSpecPending", severity = "Medium", title = "倉儲物流追蹤 API 詳細規格", blockingReason = "物流追蹤欄位與錯誤碼待查證", concreteFix = "使用 Mock", evidenceSource = "需求", isBlocking = false, hasPortAdapterIsolation = true }
            },
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.QualityGate!.Verdict == "NEEDS_REVISION");
    Assert(!rep.QualityGate.SpecGaps[0].HasPortAdapterIsolation && rep.QualityGate.SpecGaps[0].IsBlocking);
    Assert(rep.QualityGate.SpecGaps[0].IsolationVerificationNote!.Contains("違反依賴反轉原則"));
}));

checks.Add(("Anti-Fake-Isolation 4: Matching Adapter/Port with placeholder contract (no concrete Mockable operations) MUST Fail-Closed as NEEDS_REVISION", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("系統須串接外部倉儲物流追蹤 API。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var giBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        schemaVersion = "ai-quality-gate-input/1.0",
        designScope = "CoreWithMockableExternals",
        selectedModules = new[] {
            new { name = "ShipmentOrchestrator", interfaceContract = "Dispatch(id) -> Result", responsibilityAndDependencies = "物流編排｜角色：Orchestrator｜相依關係：ILogisticsPort" },
            new { name = "LogisticsApiAdapter", interfaceContract = "待補", responsibilityAndDependencies = "封裝外部倉儲物流追蹤 API｜角色：ExternalAdapter｜共用介面：ILogisticsPort" }
        },
        sharedInterfaces = new[] {
            new { InterfaceName = "ILogisticsPort", BusinessPurpose = "倉儲物流追蹤", ContractOperations = "TBD", ConcreteAdapters = new[] { "LogisticsApiAdapter" }, UnverifiedCapabilities = new[] { "倉儲物流 API 待查證" } }
        },
        requiredCapabilities = Array.Empty<object>()
    });
    var giId = Guid.NewGuid();
    var giKey = store.Put(pid.Value, iid, giId, ".json", giBytes);
    var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(giBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "物流規格", conclusion = "物流 API 待查證。", severity = "Medium", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "補齊 Port 契約" } },
        qualityGate = new {
            verdict = "REVIEW_REQUIRED",
            verdictSummary = "空契約。",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = new[] { "ShipmentOrchestrator", "LogisticsApiAdapter" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = Array.Empty<object>() },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = new[] {
                new { category = "InterfaceContract", evidenceBasis = "ExternalSpecPending", severity = "Medium", title = "倉儲物流追蹤 API 詳細規格", blockingReason = "物流追蹤欄位與錯誤碼待查證", concreteFix = "定義明確 Port 操作契約", evidenceSource = "需求", isBlocking = false, hasPortAdapterIsolation = true }
            },
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.QualityGate!.Verdict == "NEEDS_REVISION");
    Assert(!rep.QualityGate.SpecGaps[0].HasPortAdapterIsolation && rep.QualityGate.SpecGaps[0].IsBlocking);
    Assert(rep.QualityGate.SpecGaps[0].IsolationVerificationNote!.Contains("缺少可供核心開發使用的具體 Mock 介面契約"));
}));

checks.Add(("DesignScope Consistency: canonical scope validation, labels, and requirement integration hint detection", () => {
    Assert(DesignMaturityGateEvaluator.IsExplicitScope(DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals));
    Assert(DesignMaturityGateEvaluator.IsExplicitScope(DesignMaturityGateEvaluator.ScopeFullLiveIntegrationRequired));
    Assert(!DesignMaturityGateEvaluator.IsExplicitScope(DesignMaturityGateEvaluator.ScopeUnconfirmed));
    Assert(!DesignMaturityGateEvaluator.IsExplicitScope(""));
    Assert(DesignMaturityGateEvaluator.FormatScopeLabel(DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals).Contains("Mock"));
    Assert(DesignMaturityGateEvaluator.FormatScopeLabel(DesignMaturityGateEvaluator.ScopeFullLiveIntegrationRequired).Contains("真實外部系統整合"));
    Assert(DesignMaturityGateEvaluator.FormatScopeLabel(null).Contains("尚未確認"));
    return Task.CompletedTask;
}));

checks.Add(("DesignContractConsistencyValidator: catches all 9 structural defect classes deterministically (DTO, Op, RollingWindow, OverlapUniqueIndex, RollbackState, IdempotencyCollision, DIP, DanglingEntity, DecisionAssertion)", () => {
    var bp = new AiDesignBlueprint(
        "共用資源排程系統：同一使用者同分類同時段最多 1 筆，30 天內累計滿 3 次違規停權 7 天。",
        "員工預約與管理員維護",
        new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化流程", "分層架構",
        [
            new AiSuggestedModule("ScheduleOrchestrator", "主流程編排", "Create() -> Result<ScheduleDto>", "CoreRuleService、ExternalGateAdapter", "編排", "待查證", "Internal") { ModuleRole = "Orchestrator" },
            new AiSuggestedModule("CoreRuleService", "核心衝突規則", "Validate() -> Result<bool>", "無", "核心", "待查證", "Internal") { ModuleRole = "CoreImplementation" },
            new AiSuggestedModule("ExternalGateAdapter", "外部閘道控制", "SwitchOn/SwitchOff -> Result<bool>", "HttpClient", "外部隔離", "待查證", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "IExternalGatePort" }
        ],
        "待查證",
        "(1) RBAC 權限；(2) 使用資料庫唯一索引防止同一時段同類型資源重複預約；(3) 外部介面冪等鍵為 ScheduleId，失敗時回滾狀態。",
        ["實作核心"], ["正常預約測試"], ["外部通知 SMTP 設定尚未確認"])
    {
        RequiredCapabilities = [
            new AiRequiredCapability("cap_01", "建立排程", "需求1", true, "排程請求", "無", "衝突回錯", "可建立", false),
            new AiRequiredCapability("cap_02", "取消排程", "需求2", true, "排程ID", "無", "越權回錯", "可取消", false)
        ],
        SharedInterfaces = [
            new AiSharedInterfaceContract("IExternalGatePort", "外部閘道控制", "SwitchOn(id) -> Result<bool>, SwitchOff(id) -> Result<bool>", ["ExternalGateAdapter"], "可替換", ["端點待查證"]),
            new AiSharedInterfaceContract("INotifyPort", "外部通知推送", "Send(to, msg) -> Result<bool>", ["NotifyAdapter"], "可替換", [])
        ],
        CoreDataModels = [
            new AiDataModelSpec("Resource", "Id: Guid, Name: String, Category: String", "1:N 與 GhostTicket", "Name 唯一"),
            new AiDataModelSpec("Schedule", "Id: Guid, ResourceId: Guid, UserId: Guid, StartUtc: DateTime, EndUtc: DateTime", "N:1 與 Resource", "同一資源同一時段不可重疊（資料庫唯一索引）"),
            new AiDataModelSpec("Account", "Id: Guid, Role: Enum(User, Admin), ViolationPoints: Int", "1:N 與 Schedule", "AccountId 唯一")
        ],
        StateLifecycles = [
            new AiStateLifecycleSpec("Schedule", ["Pending", "Confirmed", "Active", "Completed", "Overtime"],
                ["Pending -> Confirmed", "Confirmed -> Active", "Active -> Completed", "Active -> Overtime"],
                "外部開啟失敗時回退至 Pending")
        ],
        DtoContracts = [
            new AiDtoContract("dto_01", "EmptyDto", [], "契約")
        ],
        ErrorCodeCatalog = [
            new AiErrorCodeSpec("CONFLICT", "衝突", "Domain", false, "重選", "需求")
        ],
        OperationContracts = [
            new AiOperationContract("op_01", "ScheduleOrchestrator", "CreateSchedule", "User",
                [new AiParameterSpec("req", "UndefinedCreateDto", true)], "Result<ScheduleDto>",
                ["CONFLICT", "UNLISTED_ERR"], "", true, "cap_01", ["cap_01"]),
            new AiOperationContract("op_02", "ExternalGateAdapter", "SwitchOn", "",
                [new AiParameterSpec("id", "Guid", true)], "Result<bool>", [], "ScheduleId", true, "cap_01", ["cap_01"]),
            new AiOperationContract("op_03", "ExternalGateAdapter", "SwitchOff", "",
                [new AiParameterSpec("id", "Guid", true)], "Result<bool>", [], "ScheduleId", true, "cap_01", ["cap_01"])
        ],
        BusinessInvariants = [
            new AiBusinessInvariantSpec("inv_01", "同一使用者同分類同時段不可重疊", "PerActorAndCategory", "使用資料庫唯一索引防止重疊", false, "需求1"),
            new AiBusinessInvariantSpec("inv_02", "30 天內累計滿 3 點違規停權 7 天", "PerTimeWindow", "資料庫交易", true, "決策1")
        ],
        AcceptanceAssertions = [
            new AiAcceptanceAssertionSpec("ac_01", "cap_01", "有效時段", "建立排程", "成功建立", "", "需求1")
        ]
    };

    var confirmed = new List<(string, string, string)> { ("ai:grace_rule", "超時寬限處理？", "禁止自動強制中止，提供 15 分鐘寬限期並發送通知") };
    var findings = DesignContractConsistencyValidator.Validate(bp, confirmedDecisions: confirmed);
    var cats = findings.Select(f => f.Category).ToHashSet(StringComparer.Ordinal);
    Assert(cats.Contains("OrchestratorAdapterCoupling"));
    Assert(cats.Contains("MissingEntityOrDto"));
    Assert(cats.Contains("MissingErrorCodeDefinition"));
    Assert(cats.Contains("RollbackStateConflict"));
    Assert(cats.Contains("UndefinedStateOrTransition"));
    Assert(cats.Contains("HistoricalWindowModelMissing"));
    Assert(cats.Contains("ConcurrencyConstraintMismatch"));
    Assert(cats.Contains("IdempotencyRetryCollision"));
    Assert(cats.Contains("BusinessRuleContradiction"));
    Assert(cats.Contains("MissingCapabilityContractOrAssertion"));
    Assert(findings.All(f => f.VerifiedBy == "DeterministicCSharp"));
    return Task.CompletedTask;
}));

checks.Add(("DesignContractConsistencyValidator Cross-Domain: Web/API, DeviceControl/DataPipeline pass when consistent, and Small Simple Case needs 0 DB/REST/StateMachine contracts", () => {
    // 1) Web/API domain (Subscription Billing + Payment Gateway)
    var webBp = new AiDesignBlueprint("SaaS 訂閱計費與付款 API", "租戶訂閱", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化", "分層",
        [
            new AiSuggestedModule("SubscriptionOrchestrator", "訂閱與扣款流程編排", "Charge() -> Result<InvoiceDto>", "BillingPolicyService、IPaymentGateway", "編排", "待查證", "Internal") { ModuleRole = "Orchestrator" },
            new AiSuggestedModule("BillingPolicyService", "費率與重試次數判斷", "CanRetry() -> bool", "無", "核心", "待查證", "Internal") { ModuleRole = "CoreImplementation" },
            new AiSuggestedModule("StripeGatewayAdapter", "封裝外部支付 API", "Charge/Refund -> Result<ReceiptDto>", "HttpClient", "外部隔離", "待查證", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "IPaymentGateway" }
        ],
        "待查證",
        "(1) RBAC：TenantAdmin 僅能操作自家訂閱；(2) 使用 PostgreSQL 悲觀鎖 (SELECT FOR UPDATE) 保護同一帳單扣款；(3) 外部付款逾時 5 秒重試 2 次，冪等鍵為 {InvoiceId}:Charge 與 {InvoiceId}:Refund。",
        ["實作計費"], ["正常扣款"], [])
    {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "訂閱扣款", "需求1", true, "InvoiceId", "外部支付 API", "失敗重試", "成功出帳", false)],
        SharedInterfaces = [new AiSharedInterfaceContract("IPaymentGateway", "支付閘道", "Charge(id, key) -> Result<ReceiptDto>, Refund(id, key) -> Result<ReceiptDto>", ["StripeGatewayAdapter"], "可替換支付商", ["Webhook 驗簽待查證"])],
        CoreDataModels = [
            new AiDataModelSpec("Invoice", "Id: Guid, TenantId: Guid, Amount: Decimal, Status: Enum(Draft, Charging, Paid, Failed)", "1:N 與 PaymentAttemptRecord", "Amount > 0"),
            new AiDataModelSpec("PaymentAttemptRecord", "Id: Guid, InvoiceId: Guid, AttemptedAtUtc: DateTime, Outcome: String", "N:1 與 Invoice", "記錄 30 天內扣款重試歷史")
        ],
        StateLifecycles = [
            new AiStateLifecycleSpec("Invoice", ["Draft", "Charging", "Paid", "Failed"],
                ["Draft -> Charging", "Charging -> Paid", "Charging -> Failed", "Charging -> Draft"],
                "網路逾時時回退至 Draft 並允許重試")
            { Transitions = [new("Draft", "Charging", "開始扣款"), new("Charging", "Paid", "扣款成功"), new("Charging", "Failed", "卡片拒絕"), new("Charging", "Draft", "逾時回退", "", true)] }
        ],
        DtoContracts = [
            new AiDtoContract("dto_01", "InvoiceDto", [new("Id", "Guid", true), new("Status", "String", true)], "需求1"),
            new AiDtoContract("dto_02", "ReceiptDto", [new("ReceiptId", "String", true), new("PaidAtUtc", "DateTime", true)], "需求1")
        ],
        ErrorCodeCatalog = [
            new AiErrorCodeSpec("PAYMENT_DECLINED", "發卡行拒絕", "External", false, "通知租戶換卡", "需求1"),
            new AiErrorCodeSpec("FORBIDDEN", "跨租戶越權", "Security", false, "拒絕存取", "需求1")
        ],
        OperationContracts = [
            new AiOperationContract("op_01", "SubscriptionOrchestrator", "ChargeInvoice", "TenantAdmin",
                [new("invoiceId", "Guid", true)], "Result<InvoiceDto>", ["PAYMENT_DECLINED", "FORBIDDEN"], "", true, "cap_01", ["cap_01"]),
            new AiOperationContract("op_02", "StripeGatewayAdapter", "Charge", "",
                [new("invoiceId", "Guid", true)], "Result<ReceiptDto>", ["PAYMENT_DECLINED"], "{InvoiceId}:Charge", true, "cap_01", ["cap_01"]),
            new AiOperationContract("op_03", "StripeGatewayAdapter", "Refund", "",
                [new("invoiceId", "Guid", true)], "Result<ReceiptDto>", [], "{InvoiceId}:Refund", true, "cap_01", ["cap_01"])
        ],
        BusinessInvariants = [new AiBusinessInvariantSpec("inv_01", "30 天內累計失敗 3 次暫停自動扣款", "PerTimeWindow", "SELECT FOR UPDATE 交易鎖", true, "需求1")],
        AcceptanceAssertions = [new AiAcceptanceAssertionSpec("ac_01", "cap_01", "有效發票", "執行訂閱扣款", "狀態轉為 Paid 並產出 ReceiptDto", "", "需求1")]
    };
    var webFindings = DesignContractConsistencyValidator.Validate(webBp);
    Assert(webFindings.Length == 0);

    // 2) Device Control / Data Pipeline domain (Optical Inspection Conveyor + PLC)
    var plcBp = new AiDesignBlueprint("光學檢測產線輸送帶控制與量測批次彙整", "產線控制", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化", "分層",
        [
            new AiSuggestedModule("InspectionOrchestrator", "檢測流程控制", "RunBatch() -> Result<BatchSummaryDto>", "IPlcController、TelemetryAggregator", "編排", "待查證", "Internal") { ModuleRole = "Orchestrator" },
            new AiSuggestedModule("PlcModbusAdapter", "PLC Modbus 控制", "StartBelt/StopBelt -> Result<bool>", "HttpClient", "硬體隔離", "待查證", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "IPlcController" },
            new AiSuggestedModule("TelemetryAggregator", "量測批次彙整與輸出", "Aggregate() -> Result<BatchSummaryDto>", "無", "資料處理", "待查證", "Internal") { ModuleRole = "DataProcessing" }
        ],
        "待查證",
        "PLC 指令逾時 2 秒重試 1 次，冪等鍵為 {BatchId}:StartBelt 與 {BatchId}:StopBelt；感測異常立即停帶。",
        ["實作PLC控制"], ["檢測批次通過"], [])
    {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "批次檢測控制", "需求1", true, "BatchId", "PLC Modbus", "感測異常急停", "完成彙整", false)],
        SharedInterfaces = [new AiSharedInterfaceContract("IPlcController", "PLC輸送帶介面", "StartBelt(batchId, key) -> Result<bool>, StopBelt(batchId, key) -> Result<bool>", ["PlcModbusAdapter"], "可換廠牌", ["暫存器位址待查證"])],
        CoreDataModels = [new AiDataModelSpec("InspectionBatch", "Id: Guid, Status: Enum(Idle, Running, Halted, Done)", "獨立實體", "Id 唯一")],
        StateLifecycles = [
            new AiStateLifecycleSpec("InspectionBatch", ["Idle", "Running", "Halted", "Done"],
                ["Idle -> Running", "Running -> Done", "Running -> Halted", "Halted -> Idle"],
                "急停觸發後轉 Halted，排除後回退至 Idle")
            { Transitions = [new("Idle", "Running", "啟動"), new("Running", "Done", "完成"), new("Running", "Halted", "急停"), new("Halted", "Idle", "復歸", "", true)] }
        ],
        DtoContracts = [new AiDtoContract("dto_01", "BatchSummaryDto", [new("BatchId", "Guid", true), new("PassRate", "Decimal", true)], "需求1")],
        ErrorCodeCatalog = [new AiErrorCodeSpec("PLC_TIMEOUT", "PLC 無回應", "Hardware", true, "停機告警", "需求1")],
        OperationContracts = [
            new AiOperationContract("op_01", "InspectionOrchestrator", "RunBatch", "", [new("batchId", "Guid", true)], "Result<BatchSummaryDto>", ["PLC_TIMEOUT"], "", true, "cap_01", ["cap_01"]),
            new AiOperationContract("op_02", "PlcModbusAdapter", "StartBelt", "", [new("batchId", "Guid", true)], "Result<bool>", ["PLC_TIMEOUT"], "{BatchId}:StartBelt", true, "cap_01", ["cap_01"]),
            new AiOperationContract("op_03", "PlcModbusAdapter", "StopBelt", "", [new("batchId", "Guid", true)], "Result<bool>", ["PLC_TIMEOUT"], "{BatchId}:StopBelt", true, "cap_01", ["cap_01"])
        ],
        AcceptanceAssertions = [new AiAcceptanceAssertionSpec("ac_01", "cap_01", "產線待命", "執行批次檢測控制", "產出 BatchSummaryDto", "", "需求1")]
    };
    var plcFindings = DesignContractConsistencyValidator.Validate(plcBp);
    Assert(plcFindings.Length == 0);

    // 3) Small Simple Case (1-module CLI Markdown TOC Generator -> NO forced DB/REST/StateMachine!)
    var smallBp = new AiDesignBlueprint("本機 CLI Markdown 目錄產生器", "讀取單一 .md 檔輸出目錄", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "單檔執行", "單一模組",
        [new AiSuggestedModule("MarkdownTocGenerator", "解析標題並輸出目錄", "GenerateToc(markdown) -> string", "無", "單純小型工具不拆分", "待查證", "Internal") { ModuleRole = "CoreImplementation" }],
        "不需拆分", "僅讀取指定檔案", ["實作目錄解析"], ["輸入含 H1-H3 標題輸出正確連結"], [])
    {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "產生目錄", "需求1", true, "Markdown文字", "無", "空檔回傳空字串", "連結正確", false)]
    };
    Assert(DesignContractConsistencyValidator.IsSmallSimpleCase(smallBp));
    Assert(DesignContractConsistencyValidator.Validate(smallBp).Length == 0);
    return Task.CompletedTask;
}));

checks.Add(("Bounded AI Self-Repair: runs at most 1 targeted delta pass, preserves module names, resolves defects, and records AiContractRepairRecord", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("開發跨租戶付款 API，呼叫外部支付閘道並支援 30 天內重試累計。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);

    var callCount = 0;
    var stage1Resp = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "需求理解", conclusion = "付款 API 需求明確。", severity = "Low", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" } },
        designBlueprint = new {
            requirementSummary = "跨租戶付款 API，30 天內累計失敗 3 次停權。",
            userScenarios = "扣款與退款",
            flowchart = new { hasVisualInput = false, visualStatus = "None", nodes = Array.Empty<string>(), executionSequence = Array.Empty<string>(), decisionBranches = Array.Empty<string>(), inputsAndOutputs = Array.Empty<string>(), externalInteractions = Array.Empty<string>(), missingOrExceptionPaths = Array.Empty<string>(), recoveryAndLoopPaths = Array.Empty<string>(), simplificationOpportunities = Array.Empty<string>(), unclearItems = Array.Empty<string>() },
            requiredCapabilities = new[] { new { id = "cap_01", name = "執行扣款", sourceEvidence = "需求1", isCore = true, inputsAndOutputs = "InvoiceId -> ReceiptDto", externalDependency = "外部支付 API", errorAndRecoveryBehavior = "失敗回退 Draft", acceptanceCriteria = "扣款成功", hasUnresolvedBusinessRule = false } },
            suggestedModules = Array.Empty<object>(),
            clarifyingQuestions = Array.Empty<object>()
        }
    });
    // Stage 2 deliberately omits ReceiptDto fields, couples Orchestrator directly to StripeAdapter, and misses Charging -> Draft rollback!
    var stage2Resp = System.Text.Json.JsonSerializer.Serialize(new {
        systemArchitectureAndDataFlow = "分層架構",
        nonGoals = new[] { "不含會計總帳" },
        coreDataModels = new[] { new { entityName = "Invoice", keyFields = "Id: Guid, Status: Enum(Draft, Charging, Paid)", relationships = "獨立實體", validationAndConstraints = "Id 唯一" } },
        stateLifecycles = new[] { new { entityName = "Invoice", states = new[] { "Draft", "Charging", "Paid" }, allowedTransitions = new[] { "Draft -> Charging", "Charging -> Paid" }, errorOrFallbackStates = "逾時時回退至 Draft" } },
        sharedInterfaces = new[] { new { interfaceName = "IPaymentPort", businessPurpose = "外部支付", contractOperations = "Charge(id, key) -> Result<ReceiptDto>", concreteAdapters = new[] { "StripeAdapter" }, replaceabilityBoundary = "可替換", unverifiedCapabilities = new[] { "API欄位待查證" } } },
        suggestedModules = new[] {
            new { name = "BillingOrchestrator", moduleRole = "Orchestrator", responsibility = "編排扣款", interfaceContract = "Charge(id) -> Result<ReceiptDto>", sharedInterface = "", dependencies = "StripeAdapter", replaceability = "核心", externalTechnology = "無", coveredCapabilities = new[] { "執行扣款" }, splitRationale = "編排", reuseAssessment = "待人工查證", classification = "Internal" },
            new { name = "StripeAdapter", moduleRole = "ExternalAdapter", responsibility = "呼叫支付 API", interfaceContract = "Charge(id, key) -> Result<ReceiptDto>", sharedInterface = "IPaymentPort", dependencies = "HttpClient", replaceability = "可替換", externalTechnology = "Stripe", coveredCapabilities = new[] { "執行扣款" }, splitRationale = "隔離", reuseAssessment = "待人工查證", classification = "Internal" }
        },
        capabilityMappings = new[] { new { capabilityId = "cap_01", capabilityName = "執行扣款", primaryModule = "BillingOrchestrator", collaboratingModules = new[] { "StripeAdapter" }, interfaceContract = "Charge(id) -> Result<ReceiptDto>", acceptanceTest = "可扣款", coverageStatus = "Covered", remediationProposal = "" } },
        dtoContracts = Array.Empty<object>(),
        errorCodeCatalog = Array.Empty<object>(),
        operationContracts = new[] { new { id = "op_01", ownerModule = "BillingOrchestrator", name = "Charge", actorOrRole = "Admin", parameters = new[] { new { name = "id", type = "Guid", required = true } }, returnType = "Result<ReceiptDto>", errorCodes = new[] { "PAYMENT_ERR" }, idempotencyScope = "", isAsync = true, sourceEvidence = "cap_01", capabilityIds = new[] { "cap_01" } } },
        businessInvariants = new[] { new { id = "inv_01", ruleStatement = "30 天內累計失敗 3 次停權", scope = "PerTimeWindow", concurrencyProtection = "SELECT FOR UPDATE", requiresHistoricalLog = true, sourceEvidence = "需求1" } },
        acceptanceAssertions = new[] { new { id = "ac_01", capabilityOrDecisionRef = "cap_01", given = "有效發票", when = "執行扣款", then = "成功轉 Paid", expectedErrorCode = "", sourceEvidence = "需求1" } },
        securityPermissionsAndErrors = "RBAC + SELECT FOR UPDATE + 冪等鍵 {InvoiceId}:Charge"
    });
    // Pass 1 targeted delta repair fixes ALL 4 defects without regenerating modules!
    var repairResp = System.Text.Json.JsonSerializer.Serialize(new {
        repairedSections = new[] { "dtoContracts", "errorCodeCatalog", "coreDataModels", "stateLifecycles", "moduleDependencies" },
        summary = "補齊 ReceiptDto、PAYMENT_ERR、PaymentAttemptRecord、Charging->Draft 回退轉換並修正 Orchestrator DIP 相依。",
        dtoContracts = new[] { new { id = "dto_01", name = "ReceiptDto", fields = new[] { new { name = "ReceiptId", type = "String", required = true, constraints = "非空" } }, sourceEvidence = "cap_01" } },
        errorCodeCatalog = new[] { new { code = "PAYMENT_ERR", meaning = "外部支付失敗", category = "External", retryable = true, recoveryAction = "重試並告警", sourceEvidence = "cap_01" } },
        coreDataModels = new[] { new { entityName = "PaymentAttemptRecord", keyFields = "Id: Guid, InvoiceId: Guid, AttemptedAtUtc: DateTime", relationships = "N:1 與 Invoice", validationAndConstraints = "支援 30 天滾動視窗" } },
        stateLifecycles = new[] { new { entityName = "Invoice", states = new[] { "Draft", "Charging", "Paid" }, transitions = new[] { new { fromState = "Draft", toState = "Charging", trigger = "啟動", isRollback = false }, new { fromState = "Charging", toState = "Paid", trigger = "成功", isRollback = false }, new { fromState = "Charging", toState = "Draft", trigger = "逾時回退", isRollback = true } }, errorOrFallbackStates = "逾時時回退至 Draft" } },
        moduleDependencyPatches = new[] { new { moduleName = "BillingOrchestrator", dependencies = "IPaymentPort" } }
    });

    var handler = new FuncHttpHandler(_ => {
        callCount++;
        var content = callCount == 1 ? stage1Resp : callCount == 2 ? stage2Resp : repairResp;
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content } }), System.Text.Encoding.UTF8, "application/json")
        };
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, handler);
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed && callCount == 3);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var bp = rep.DesignBlueprint!;
    Assert(bp.SuggestedModules.Select(m => m.Name).SequenceEqual(["BillingOrchestrator", "StripeAdapter"]));
    Assert(bp.SuggestedModules[0].Dependencies == "IPaymentPort");
    Assert(bp.ContractRepairHistory.Length == 1 && bp.ContractRepairHistory[0].PassNumber == 1 && bp.ContractRepairHistory[0].ResolvedCount >= 4 && bp.ContractRepairHistory[0].RemainingCount == 0);
    Assert(bp.ContractFindings.All(f => !f.IsBlocking));
    Assert(bp.CoreDataModels.Any(d => d.EntityName == "PaymentAttemptRecord"));
}));

checks.Add(("QualityGate ContractConsistency: blocks NEEDS_REVISION and downgrades Covered capability to Partial when major DesignContradiction remains", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("開發預約系統。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var giBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        schemaVersion = "ai-quality-gate-input/1.0",
        designScope = "CoreWithMockableExternals",
        selectedModules = new[] {
            new { name = "MainOrchestrator", interfaceContract = "Reserve() -> Result<bool>", responsibilityAndDependencies = "主流程｜角色：Orchestrator｜相依關係：DoorAdapter" },
            new { name = "DoorAdapter", interfaceContract = "Open(id) -> Result<bool>", responsibilityAndDependencies = "門禁｜角色：ExternalAdapter｜共用介面：IDoorPort" }
        },
        sharedInterfaces = new[] { new { InterfaceName = "IDoorPort", BusinessPurpose = "門禁", ContractOperations = "Open(id) -> Result<bool>", ConcreteAdapters = new[] { "DoorAdapter" }, UnverifiedCapabilities = Array.Empty<string>() } },
        requiredCapabilities = new[] { new { Id = "cap_01", Name = "開門授權", SourceEvidence = "需求1", IsCore = true, InputsAndOutputs = "id -> bool", ExternalDependency = "門禁 API", ErrorAndRecoveryBehavior = "失敗回退", AcceptanceCriteria = "可開門", HasUnresolvedBusinessRule = false } },
        stateLifecycles = new[] { new { entityName = "Reservation", states = new[] { "Pending", "Confirmed" }, allowedTransitions = new[] { "Pending -> Confirmed" }, errorOrFallbackStates = "開門失敗時回退至 Pending" } }
    });
    var giId = Guid.NewGuid();
    var giKey = store.Put(pid.Value, iid, giId, ".json", giBytes);
    var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(giBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
    ]);
    var qgJson = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "審查", conclusion = "LLM 誤判 PASS。", severity = "Low", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" } },
        qualityGate = new {
            verdict = "PASS",
            verdictSummary = "LLM 誤以為通過。",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            consolidationPlan = new { keepModules = new[] { "MainOrchestrator", "DoorAdapter" }, mergeSuggestions = Array.Empty<object>(), splitSuggestions = Array.Empty<object>(), handoffMappings = Array.Empty<object>(), unifiedResourceManagement = "無", normalizedModules = Array.Empty<object>() },
            answerConsistencyFindings = Array.Empty<object>(),
            specGaps = Array.Empty<object>(),
            capabilityCoverageFindings = new[] { new { capabilityName = "開門授權", sourceEvidence = "需求1", coverageStatus = "Covered", coveredByModules = new[] { "MainOrchestrator", "DoorAdapter" }, reason = "有契約", isBlocking = false } },
            reuseVerificationAssessment = "待人工查證。",
            engineerNextActions = Array.Empty<string>()
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = qgJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.QualityGate!.Verdict == "NEEDS_REVISION");
    Assert(rep.QualityGate.ContractConsistencyFindings.Any(f => f.Category == "OrchestratorAdapterCoupling" && f.IsBlocking));
    Assert(rep.QualityGate.ContractConsistencyFindings.Any(f => f.Category == "RollbackStateConflict" && f.IsBlocking));
    Assert(rep.QualityGate.CapabilityCoverageFindings[0].CoverageStatus == "Partial");
}));

checks.Add(("Atomic Operation Granularity & Overall Coverage Gate: 1 Create op CANNOT cover Query/Cancel/Modify, unresolved rule stays pending, and incomplete coverage blocks NEEDS_REVISION", () => {
    var bp = new AiDesignBlueprint("多操作排程系統", "預約管理", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "流程", "架構",
        [new AiSuggestedModule("OrderOrchestrator", "編排", "Create() -> Result<OrderDto>", "無", "編排", "待查證", "Internal") { ModuleRole = "Orchestrator" }],
        "待查證", "RBAC", ["實作"], ["驗證"], [])
    {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "排程管理", "需求1", true, "Req->Order", "無", "衝突回錯", "可管理", false)],
        EnumContracts = [new AiEnumContract("enum_01", "UserRole", ["Member", "Admin"], "需求1")],
        RequiredAtomicOperations = [
            new AiRequiredAtomicOperation("aop_01", "cap_01", "QuerySlots", "Member, Admin", "Date", "SlotList", true, false, "需求1.1"),
            new AiRequiredAtomicOperation("aop_02", "cap_01", "CreateOrder", "Member, Admin", "OrderReq", "OrderDto", true, false, "需求1.2"),
            new AiRequiredAtomicOperation("aop_03", "cap_01", "CancelOrder", "Member, Admin", "OrderId", "Bool", true, false, "需求1.3"),
            new AiRequiredAtomicOperation("aop_04", "cap_01", "ExtendOrder", "Admin", "OrderId", "OrderDto", true, true, "需求1.4（延時上限待確認）")
        ],
        DtoContracts = [new AiDtoContract("dto_01", "OrderDto", [new("Id", "Guid", true)], "需求1")],
        ErrorCodeCatalog = [new AiErrorCodeSpec("CONFLICT", "衝突", "Domain", false, "重選", "需求1")],
        OperationContracts = [
            new AiOperationContract("op_01", "OrderOrchestrator", "CreateOrder", "Member, Admin",
                [new("id", "Guid", true)], "Result<OrderDto>", ["CONFLICT"], "", true, "需求1.2", ["cap_01"]) { AtomicOperationId = "aop_02" }
        ],
        AcceptanceAssertions = [new AiAcceptanceAssertionSpec("ac_01", "cap_01", "可用時段", "執行排程管理", "建立成功", "", "需求1")]
    };
    var (findings, cov) = DesignContractConsistencyValidator.ValidateWithCoverage(bp);
    Assert(cov.RequiredAtomicOperationCount == 3 && cov.CoveredAtomicOperationCount == 1);
    Assert(findings.Count(f => f.Category == "MissingAtomicOperationContract") == 2);
    Assert(cov.MissingCriticalInfoItems.Any(m => m.Contains("ExtendOrder")));
    Assert(!cov.MeetsCompleteCoreSpecGate);

    var gateEval = DesignMaturityGateEvaluator.Evaluate(DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, [], [], [], [], false, findings, cov);
    Assert(gateEval.Verdict == "NEEDS_REVISION" && gateEval.HasVerifiedBlocker);
    return Task.CompletedTask;
}));

checks.Add(("Single Canonical Contract Baseline: catches Enum drift (InUse vs CheckedIn, Employee vs User without alias), duplicate IDs, bare DTO with error codes, chained duplicate state triggers, and confirmed decision re-listed as open risk", () => {
    var bp = new AiDesignBlueprint("共用設備排程系統", "排程與維護", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "流程", "架構",
        [new AiSuggestedModule("FlowOrchestrator", "編排", "Run() -> Result<ItemDto>", "無", "編排", "待查證", "Internal") { ModuleRole = "Orchestrator" }],
        "待查證", "RBAC", ["實作"], ["驗證"], ["後續已排定預約處置的具體策略需進一步討論決定"])
    {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "排程", "需求1", true, "Req", "無", "回錯", "可排程", false)],
        CoreDataModels = [
            new AiDataModelSpec("Order", "Id: Guid, Status: Enum(Pending, Confirmed, InUse, Completed, Overtime)", "獨立實體", "Id 唯一") { Id = "dm_01" },
            new AiDataModelSpec("Account", "Id: Guid, Role: Enum(Employee, Admin)", "獨立實體", "Id 唯一") { Id = "dm_02" }
        ],
        StateLifecycles = [
            new AiStateLifecycleSpec("Order", ["Pending", "Confirmed", "InUse", "Completed", "Overtime"],
                ["Pending -> Confirmed (刷卡成功)", "Confirmed -> InUse (刷卡成功)", "InUse -> Completed (完成)", "InUse -> Overtime (超時)", "Overtime -> Completed (人工確認)"],
                "失敗保持 Pending") { Id = "sl_01" }
        ],
        DtoContracts = [
            new AiDtoContract("dto_01", "OrderDto", [new("status", "Enum(Pending, Confirmed, CheckedIn, Completed)", true)], "需求1"),
            new AiDtoContract("dto_01", "ActorContext", [new("role", "Enum(User, Admin, System)", true)], "需求1")
        ],
        ErrorCodeCatalog = [new AiErrorCodeSpec("ERR_X", "錯誤", "Domain", false, "提示", "需求1")],
        OperationContracts = [
            new AiOperationContract("op_01", "FlowOrchestrator", "Create", "Employee", [new("actor", "ActorContext", true)], "Result<OrderDto>", ["ERR_X"], "", true, "需求1", ["cap_01"]),
            new AiOperationContract("op_01", "FlowOrchestrator", "Sweep", "User", [new("actor", "ActorContext", true)], "OrderDto", ["ERR_X"], "", true, "需求1", ["cap_01"])
        ],
        AcceptanceAssertions = [new AiAcceptanceAssertionSpec("ac_01", "cap_01", "已排定預約", "故障處置 24小時 取消與保留", "依決策執行", "", "決策")]
    };
    var confirmed = new List<(string, string, string)> { ("ai:fault_policy", "儀器故障時已排定未來預約如何處理？", "24小時內自動取消，24小時後保留由管理員改派") };
    var (findings, cov) = DesignContractConsistencyValidator.ValidateWithCoverage(bp, confirmedDecisions: confirmed);
    var cats = findings.Select(f => f.Category).ToHashSet(StringComparer.Ordinal);
    Assert(cats.Contains("EnumDefinitionDrift"));
    Assert(cats.Contains("DuplicateContractId"));
    Assert(cats.Contains("SignatureDtoMismatch"));
    Assert(cats.Contains("UndefinedStateOrTransition"));
    Assert(cats.Contains("ConfirmedDecisionContradictedByRisk"));
    Assert(!cov.EnumAndStateConsistent && cov.MajorContradictionCount >= 4 && !cov.MeetsCompleteCoreSpecGate);
    return Task.CompletedTask;
}));

checks.Add(("Bounded Incremental Repair preserves stable existing contract IDs without re-sequencing when inserting new DTO/Op/Assertion deltas", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("開發單據審核系統，含建立與取消兩項核心原子操作。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);
    var calls = 0;
    var s1 = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "盤點", conclusion = "明確", severity = "Low", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" } },
        designBlueprint = new {
            requirementSummary = "單據建立與取消。",
            userScenarios = "建立與取消",
            requiredCapabilities = new[] { new { id = "cap_01", name = "單據管理", sourceEvidence = "需求1", isCore = true, inputsAndOutputs = "Req->Doc", externalDependency = "無", errorAndRecoveryBehavior = "衝突回錯", acceptanceCriteria = "可建可刪", hasUnresolvedBusinessRule = false } },
            suggestedModules = Array.Empty<object>(),
            clarifyingQuestions = Array.Empty<object>()
        }
    });
    var s2 = System.Text.Json.JsonSerializer.Serialize(new {
        systemArchitectureAndDataFlow = "分層",
        enumContracts = new[] { new { id = "enum_01", name = "DocRole", values = new[] { "Staff", "Manager" }, sourceEvidence = "需求1" } },
        requiredAtomicOperations = new[] {
            new { id = "aop_01", capabilityId = "cap_01", name = "CreateDoc", allowedRoles = "Staff", expectedInputSummary = "Req", expectedOutputSummary = "DocDto", isCore = true, hasUnresolvedRule = false, sourceEvidence = "需求1" },
            new { id = "aop_02", capabilityId = "cap_01", name = "CancelDoc", allowedRoles = "Staff, Manager", expectedInputSummary = "DocId", expectedOutputSummary = "CancelDto", isCore = true, hasUnresolvedRule = false, sourceEvidence = "需求1" }
        },
        suggestedModules = new[] {
            new { name = "DocService", moduleRole = "CoreImplementation", responsibility = "管理單據", interfaceContract = "CreateDoc/CancelDoc", sharedInterface = "", dependencies = "無", replaceability = "核心", externalTechnology = "無", coveredCapabilities = new[] { "單據管理" }, splitRationale = "單一職責", reuseAssessment = "待查證", classification = "Internal" }
        },
        capabilityMappings = new[] { new { capabilityId = "cap_01", capabilityName = "單據管理", primaryModule = "DocService", collaboratingModules = Array.Empty<string>(), interfaceContract = "CreateDoc", acceptanceTest = "可建", coverageStatus = "Covered", remediationProposal = "" } },
        dtoContracts = new[] { new { id = "dto_10", name = "DocDto", fields = new[] { new { name = "Id", type = "Guid", required = true, constraints = "" } }, sourceEvidence = "需求1" } },
        errorCodeCatalog = new[] { new { code = "FORBIDDEN", meaning = "越權", category = "Security", retryable = false, recoveryAction = "拒絕", sourceEvidence = "需求1" } },
        operationContracts = new[] {
            new { id = "op_10", atomicOperationId = "aop_01", ownerModule = "DocService", name = "CreateDoc", actorOrRole = "Staff", parameters = new[] { new { name = "id", type = "Guid", required = true } }, returnType = "Result<DocDto>", errorCodes = new[] { "FORBIDDEN" }, idempotencyScope = "", isAsync = true, sourceEvidence = "aop_01", capabilityIds = new[] { "cap_01" } }
        },
        acceptanceAssertions = new[] { new { id = "ac_10", capabilityOrDecisionRef = "cap_01", given = "有效請求", when = "建立單據管理", then = "回傳 DocDto", expectedErrorCode = "", sourceEvidence = "需求1" } },
        securityPermissionsAndErrors = "RBAC"
    });
    // Repair delta intentionally reuses colliding "dto_10" / "op_10" IDs for new items -> stable ID resolver MUST keep existing dto_10/op_10 untouched and assign dto_11/op_11 to new items!
    var repair = System.Text.Json.JsonSerializer.Serialize(new {
        repairedSections = new[] { "dtoContracts", "operationContracts" },
        summary = "補齊 CancelDoc 操作與 CancelDto。",
        dtoContracts = new[] { new { id = "dto_10", name = "CancelDto", fields = new[] { new { name = "Cancelled", type = "Boolean", required = true, constraints = "" } }, sourceEvidence = "aop_02" } },
        operationContracts = new[] {
            new { id = "op_10", atomicOperationId = "aop_02", ownerModule = "DocService", name = "CancelDoc", actorOrRole = "Staff, Manager", parameters = new[] { new { name = "docId", type = "Guid", required = true } }, returnType = "Result<CancelDto>", errorCodes = new[] { "FORBIDDEN" }, idempotencyScope = "", isAsync = true, sourceEvidence = "aop_02", capabilityIds = new[] { "cap_01" } }
        }
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new FuncHttpHandler(_ => {
        calls++;
        var c = calls == 1 ? s1 : calls == 2 ? s2 : repair;
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = c } }), System.Text.Encoding.UTF8, "application/json")
        };
    }));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed && calls == 3);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var bp = rep.DesignBlueprint!;
    Assert(bp.DtoContracts.Single(d => d.Name == "DocDto").Id == "dto_10");
    Assert(bp.DtoContracts.Single(d => d.Name == "CancelDto").Id == "dto_11");
    Assert(bp.OperationContracts.Single(o => o.Name == "CreateDoc").Id == "op_10");
    Assert(bp.OperationContracts.Single(o => o.Name == "CancelDoc").Id == "op_11");
    Assert(bp.ContractCoverage!.MeetsCompleteCoreSpecGate && bp.ContractCoverage.CoveredAtomicOperationCount == 2);
}));

checks.Add(("Stage 1 -> Stage 2 Traceable Atomic Operations: restores silently dropped Stage 1 ops, blocks unbacked exclusions, allows justified MergedInto, and flags unsourced additions", async () => { await Task.CompletedTask;
    var s1 = new[]
    {
        new AiRequiredAtomicOperation("aop_01", "cap_01", "QuerySlots", "Member, Admin", "DateRange", "SlotList", true, false, "需求1") { SourceLocation = "Req#1", Stage1Origin = true },
        new AiRequiredAtomicOperation("aop_02", "cap_01", "CreateOrder", "Member", "CreateReq", "OrderDto", true, false, "需求1") { SourceLocation = "Req#1", Stage1Origin = true },
        new AiRequiredAtomicOperation("aop_03", "cap_01", "CancelOrder", "Member, Admin", "OrderId", "CancelDto", true, false, "需求2") { SourceLocation = "Req#2", Stage1Origin = true },
        new AiRequiredAtomicOperation("aop_04", "cap_01", "LegacyMergeTarget", "Member", "Req", "Res", true, false, "需求2") { SourceLocation = "Req#2", Stage1Origin = true }
    };
    var s2 = new[]
    {
        new AiRequiredAtomicOperation("aop_02", "cap_01", "CreateOrder", "Member", "CreateReq", "OrderDto", true, false, "需求1") { Disposition = "Retained" },
        new AiRequiredAtomicOperation("aop_03", "cap_01", "CancelOrder", "Member", "OrderId", "CancelDto", true, false, "需求2") { Disposition = "Excluded", DispositionReason = "" },
        new AiRequiredAtomicOperation("aop_04", "cap_01", "LegacyMergeTarget", "Member", "Req", "Res", true, false, "需求2") { Disposition = "MergedInto:aop_02", DispositionReason = "依需求2合併至建立單一流程" },
        new AiRequiredAtomicOperation("aop_99", "cap_01", "DeleteAllOrders", "Admin", "None", "Bool", true, false, "") { SourceLocation = "" }
    };

    var (reconciled, recFindings) = DesignContractConsistencyValidator.ReconcileStage1AndStage2AtomicOperations(s1, s2);
    Assert(reconciled.Any(x => x.Id == "aop_01" && x.Stage1Origin && x.Disposition == "Retained"));
    Assert(reconciled.Any(x => x.Id == "aop_03" && x.Stage1Origin && x.Disposition == "Retained"));
    Assert(reconciled.Any(x => x.Id == "aop_04" && x.Disposition == "MergedInto:aop_02"));
    Assert(recFindings.Any(f => f.Category == "Stage1OperationDropped" && f.Location.Contains("aop_01") && f.IsBlocking));
    Assert(recFindings.Any(f => f.Category == "Stage1OperationDropped" && f.Location.Contains("aop_03") && f.IsBlocking));
    Assert(!recFindings.Any(f => f.Location.Contains("aop_04")));
    Assert(recFindings.Any(f => f.Category == "UnsourcedAiOperation" && f.Location.Contains("aop_99")));
}));

checks.Add(("Independent Source Completeness Audit & Empty 0/0 Guard: rejects empty 0/0 on substantive requirement, rejects unbacked Verified claims, and gates on source audit funnel", async () => { await Task.CompletedTask;
    var substantiveReq = "開發企業內部工單管理與審核後端服務：一般同仁可查詢、建立與取消工單；主管可審核與駁回工單；需整合外部通知閘道並記錄完整狀態轉換歷程。";
    var emptyBp = new AiDesignBlueprint("工單服務", "員工與主管", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化", "分層",
        [new AiSuggestedModule("TicketService", "工單核心", "Process()", "無", "核心", "待查證", "Internal") { ModuleRole = "CoreImplementation" }],
        "待查證", "RBAC", ["實作"], ["驗證"], [])
    {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "工單管理", "需求1", true, "Req", "無", "失敗回傳", "可建立", false)],
        RequiredAtomicOperations = []
    };
    var (_, emptyCov) = DesignContractConsistencyValidator.ValidateWithCoverage(emptyBp, requirementText: substantiveReq);
    Assert(!emptyCov.MeetsCompleteCoreSpecGate);
    Assert(emptyCov.SourceAuditStatus == "Unverified");
    Assert(emptyCov.MissingCriticalInfoItems.Any(m => m.Contains("0/0")));

    var incompleteAudit = new AiSourceCompletenessAudit(
        "Incomplete", 5, 3, 3, 2,
        [new AiMissingSourceItem("src_01", "UnmappedRequirement", "需求段落2", "主管可駁回工單", "原始需求要求主管駁回工單，但無對應原子操作與操作契約。", "補齊 RejectTicket", true)],
        "", "逐條比對需求段落 1-3");
    var evalIncomplete = DesignMaturityGateEvaluator.Evaluate(
        DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, [], [], [], [], false, [], null, incompleteAudit);
    Assert(evalIncomplete.Verdict == "NEEDS_REVISION");
    Assert(evalIncomplete.BlockingReasons.Any(r => r.Contains("UnmappedRequirement")));

    var unverifiedAudit = new AiSourceCompletenessAudit("Unverified", 3, 3, 3, 3, [], "", "缺乏來源證據");
    var evalUnverified = DesignMaturityGateEvaluator.Evaluate(
        DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, [], [], [], [], false, [], null, unverifiedAudit);
    Assert(evalUnverified.Verdict == "NEEDS_REVISION");

    var verifiedAudit = new AiSourceCompletenessAudit("Verified", 3, 3, 3, 3, [], "", "已逐條核對需求段落 1-3、流程分支與已確認決策，全部具契約與斷言。");
    var evalVerified = DesignMaturityGateEvaluator.Evaluate(
        DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, [], [], [], [], false, [], null, verifiedAudit);
    Assert(evalVerified.Verdict == "PASS");
}));

checks.Add(("Cross-Contract A/B/C Checks: catches undefined SharedInterface DTOs, missing Port dependency, Assertion<->StateLifecycle & ErrorCode conflicts, and unverified ConfirmedDecision clauses", async () => { await Task.CompletedTask;
    var bp = new AiDesignBlueprint("資產控制與報修服務", "員工與管理員", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化", "分層",
        [
            new AiSuggestedModule("FlowOrchestrator", "主流程編排", "Run() -> Result<TicketDto>", "IGatewayPort", "編排", "待查證", "Internal") { ModuleRole = "Orchestrator" },
            new AiSuggestedModule("ExternalGatewayAdapter", "閘道轉接", "Check() -> Result<GatewayCheckDto>", "HttpClient", "隔離", "待查證", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "IGatewayPort" },
            new AiSuggestedModule("ExternalTicketingAdapter", "工單轉接", "Open() -> Result<TicketDto>", "HttpClient", "隔離", "待查證", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "ITicketingPort" }
        ],
        "待查證", "RBAC：Member / Supervisor", ["實作"], ["驗證"], [])
    {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "申請與報修", "需求1", true, "Req", "外部工單 API", "回退", "可執行", false)],
        SharedInterfaces =
        [
            new AiSharedInterfaceContract("IGatewayPort", "外部閘道", "VerifyCard(id) -> Result<GatewayCheckDto>, SwitchPower(id) -> Result<PowerSwitchDto>", ["ExternalGatewayAdapter"], "可替換", ["API待查證"]),
            new AiSharedInterfaceContract("ITicketingPort", "外部工單", "OpenTicket(req) -> Result<TicketDto>", ["ExternalTicketingAdapter"], "可替換", ["API待查證"])
        ],
        CapabilityMappings = [new AiCapabilityModuleMapping("cap_01", "申請與報修", "FlowOrchestrator", ["ExternalTicketingAdapter"], "OpenTicket", "測試", "Covered", "")],
        EnumContracts = [
            new AiEnumContract("enum_01", "OrderStatus", ["Pending", "Confirmed", "Active", "Cancelled"], "需求1"),
            new AiEnumContract("enum_02", "UserRole", ["Member", "Supervisor"], "需求1")
        ],
        RequiredAtomicOperations = [
            new AiRequiredAtomicOperation("aop_01", "cap_01", "CreateOrder", "Member, Supervisor", "Req", "OrderDto", true, false, "需求1"),
            new AiRequiredAtomicOperation("aop_02", "cap_01", "ActivateOrder", "Member", "Id", "OrderDto", true, false, "需求2")
        ],
        DtoContracts = [
            new AiDtoContract("dto_01", "OrderDto", [new("Id", "Guid", true), new("Status", "OrderStatus", true)], "需求1"),
            new AiDtoContract("dto_02", "TicketDto", [new("Id", "Guid", true)], "需求1")
        ],
        ErrorCodeCatalog = [
            new AiErrorCodeSpec("EXTERNAL_ERR", "外部服務錯誤", "External", true, "維持原狀態重試", "需求2"),
            new AiErrorCodeSpec("FORBIDDEN", "權限不足", "Security", false, "拒絕", "需求1")
        ],
        StateLifecycles = [
            new AiStateLifecycleSpec("Order", ["Pending", "Confirmed", "Active", "Cancelled"],
                ["Pending -> Confirmed（建立成功）", "Confirmed -> Active（啟用）", "Confirmed -> Cancelled（取消）"],
                "外部失敗時維持 Confirmed")
            {
                Transitions = [
                    new("Pending", "Confirmed", "建立成功"),
                    new("Confirmed", "Active", "啟用"),
                    new("Confirmed", "Cancelled", "取消")
                ]
            }
        ],
        OperationContracts = [
            new AiOperationContract("op_01", "FlowOrchestrator", "CreateOrder", "",
                [new("id", "Guid", true)], "Result<OrderDto>", ["FORBIDDEN"], "", true, "需求1", ["cap_01"]) { AtomicOperationId = "aop_01" },
            new AiOperationContract("op_02", "FlowOrchestrator", "ActivateOrder", "Member",
                [new("id", "Guid", true)], "Result<OrderDto>", ["FORBIDDEN"], "{OrderId}:Activate", true, "需求2", ["cap_01"]) { AtomicOperationId = "aop_02" }
        ],
        AcceptanceAssertions = [
            new AiAcceptanceAssertionSpec("ac_01", "cap_01", "使用者具權限", "呼叫 CreateOrder 建立單據", "回傳 OrderDto 且狀態為 Pending", "", "需求1"),
            new AiAcceptanceAssertionSpec("ac_02", "cap_01", "單據狀態為 Pending", "使用者取消單據", "單據狀態轉為 Cancelled", "", "需求1"),
            new AiAcceptanceAssertionSpec("ac_03", "cap_01", "單據狀態為 Confirmed", "呼叫 ActivateOrder 但閘道逾時", "回傳 EXTERNAL_ERR 並維持 Confirmed", "EXTERNAL_ERR", "需求2")
        ]
    };
    var decisions = new List<(string Key, string QuestionText, string Answer)>
    {
        ("ai:overtime_safety", "超時如何處理？", "逾時提供 15 分鐘寬限並發送提醒，不得自動強制斷電，僅能人工確認後處理。")
    };

    var (findings, coverage) = DesignContractConsistencyValidator.ValidateWithCoverage(bp, confirmedDecisions: decisions, requirementText: "企業資產預約與報修系統，需 RBAC 權限管理與外部整合。");
    Assert(findings.Any(f => f.Category == "MissingEntityOrDto" && f.Location.Contains("GatewayCheckDto") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "MissingEntityOrDto" && f.Location.Contains("PowerSwitchDto") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "MissingModuleDependency" && f.Location.Contains("ITicketingPort") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "MissingOperationRole" && f.Location.Contains("CreateOrder") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "AssertionStateLifecycleConflict" && f.Location.Contains("ac_01") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "AssertionStateLifecycleConflict" && f.Location.Contains("ac_02") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "AssertionContractMismatch" && f.Location.Contains("ac_03") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "MissingDecisionClauseAssertion" && f.Location.Contains("ai:overtime_safety") && f.IsBlocking));
    Assert(!coverage.MeetsCompleteCoreSpecGate);
}));

checks.Add(("Small-Case Anti-Over-Engineering Guard: detects minimal local CLI scope, flags invented Role Enum, and rejects repair patches injecting RBAC/DB/StateMachine", async () => {
    var cliReq = "開發一個極簡單機 CLI 指令工具：讀取單一指定純文字檔並統計行數、字數與字元數，直接印出至標準輸出。無資料庫、無網路、無權限、無狀態機、無外部系統。";
    var scope = DesignContractConsistencyValidator.DetectArchitecturalScopeProfile(cliReq);
    Assert(scope.IsMinimalLocalTool && !scope.RequiresAuthOrRoles && !scope.RequiresPersistenceOrDb && !scope.RequiresStateMachine && !scope.RequiresExternalSystems);

    var bloatedCli = new AiDesignBlueprint("單機文字統計 CLI", "本地操作", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化", "單體",
        [new AiSuggestedModule("TextStatsCli", "統計檔案行數字數", "Count(path) -> StatsDto", "無", "單一職責", "待查證", "Internal") { ModuleRole = "CoreImplementation" }],
        "無外部相依", "無權限需求", ["實作統計"], ["測試統計"], [])
    {
        EnumContracts = [new AiEnumContract("enum_01", "UserRole", ["ADMIN", "USER"], "補造")],
        DtoContracts = [new AiDtoContract("dto_01", "StatsDto", [new("Lines", "Int", true)], "需求1")],
        OperationContracts = [new AiOperationContract("op_01", "TextStatsCli", "Count", "", [new("path", "String", true)], "StatsDto", [], "", false, "需求1", ["cap_01"])]
    };
    var cliFindings = DesignContractConsistencyValidator.Validate(bloatedCli, requirementText: cliReq);
    Assert(cliFindings.Any(f => f.Category == "OverEngineeredArtifact" && f.Location.Contains("UserRole") && f.IsBlocking));

    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes(cliReq);
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);
    var s1 = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "盤點", conclusion = "單機 CLI", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" } },
        designBlueprint = new {
            requirementSummary = cliReq,
            userScenarios = "本地執行 CLI。",
            requiredCapabilities = new[] { new { id = "cap_01", name = "純文字統計", sourceEvidence = "需求1", isCore = true, inputsAndOutputs = "Path -> Stats", externalDependency = "無", errorAndRecoveryBehavior = "檔案不存在印錯", acceptanceCriteria = "正確印出行數", hasUnresolvedBusinessRule = false } },
            requiredAtomicOperations = new[] { new { id = "aop_01", capabilityId = "cap_01", name = "統計文字檔", sourceLocation = "需求1", sourceEvidence = "讀取並統計", triggerCondition = "CLI 啟動", allowedRoles = "無", expectedInputSummary = "FilePath", expectedOutputSummary = "Stats", isCore = true, hasUnresolvedRule = false } },
            suggestedModules = Array.Empty<object>(),
            clarifyingQuestions = Array.Empty<object>()
        }
    });
    var s2 = System.Text.Json.JsonSerializer.Serialize(new {
        systemArchitectureAndDataFlow = "單機 CLI 模組。",
        suggestedModules = new[] { new { name = "TextStatsCli", moduleRole = "CoreImplementation", responsibility = "讀取純文字檔並輸出行數、字數與字元數", interfaceContract = "Count(path: String) -> Result<StatsDto>", sharedInterface = "", dependencies = "無", replaceability = "純本地", externalTechnology = "無", coveredCapabilities = new[] { "純文字統計" }, splitRationale = "單一職責", reuseAssessment = "待查證", classification = "Internal" } },
        capabilityMappings = new[] { new { capabilityId = "cap_01", capabilityName = "純文字統計", primaryModule = "TextStatsCli", collaboratingModules = Array.Empty<string>(), interfaceContract = "Count(path) -> Result<StatsDto>", acceptanceTest = "印出正確行數", coverageStatus = "Covered", remediationProposal = "" } },
        requiredAtomicOperations = new[] { new { id = "aop_01", capabilityId = "cap_01", name = "統計文字檔", sourceLocation = "需求1", sourceEvidence = "讀取並統計", isCore = true, hasUnresolvedRule = false } },
        dtoContracts = Array.Empty<object>(),
        errorCodeCatalog = new[] { new { code = "FILE_NOT_FOUND", meaning = "檔案不存在", category = "Validation", retryable = false, recoveryAction = "印出錯誤訊息", sourceEvidence = "需求1" } },
        operationContracts = new[] { new { id = "op_01", atomicOperationId = "aop_01", ownerModule = "TextStatsCli", name = "Count", actorOrRole = "", parameters = new[] { new { name = "path", type = "String", required = true } }, returnType = "Result<StatsDto>", errorCodes = new[] { "FILE_NOT_FOUND" }, idempotencyScope = "", isAsync = false, sourceEvidence = "需求1", capabilityIds = new[] { "cap_01" } } },
        acceptanceAssertions = new[] { new { id = "ac_01", capabilityOrDecisionRef = "aop_01", given = "有效純文字檔", when = "呼叫 Count", then = "回傳 StatsDto", expectedErrorCode = "", sourceEvidence = "需求1" } }
    });
    var sneakyRepair = System.Text.Json.JsonSerializer.Serialize(new {
        repairedSections = new[] { "enumContracts", "dtoContracts", "coreDataModels", "stateLifecycles" },
        summary = "補齊 StatsDto",
        enumContracts = new[] { new { id = "enum_01", name = "UserRole", values = new[] { "ADMIN", "USER" }, sourceEvidence = "補造" } },
        dtoContracts = new[] {
            new { id = "dto_01", name = "StatsDto", fields = new[] { new { name = "Lines", type = "Int", required = true, constraints = ">=0" } }, sourceEvidence = "需求1" },
            new { id = "dto_02", name = "ActorContext", fields = new[] { new { name = "UserId", type = "Guid", required = true, constraints = "" } }, sourceEvidence = "補造" }
        },
        coreDataModels = new[] { new { entityName = "FileAuditTable", keyFields = "Id: Guid", relationships = "無", validationAndConstraints = "無" } },
        stateLifecycles = new[] { new { entityName = "FileJob", states = new[] { "Queued", "Done" }, allowedTransitions = new[] { "Queued -> Done" }, errorOrFallbackStates = "無" } }
    });
    var calls = 0;
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new FuncHttpHandler(_ => {
        calls++;
        var content = calls == 1 ? s1 : calls == 2 ? s2 : sneakyRepair;
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content } }), System.Text.Encoding.UTF8, "application/json")
        };
    }));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var bp = rep.DesignBlueprint!;
    Assert(bp.DtoContracts.Any(d => d.Name == "StatsDto"));
    Assert(!bp.EnumContracts.Any(e => e.Name == "UserRole"));
    Assert(!bp.DtoContracts.Any(d => d.Name == "ActorContext"));
    Assert(bp.CoreDataModels.Length == 0);
    Assert(bp.StateLifecycles.Length == 0);
    Assert(bp.ContractRepairHistory.Any(r => r.Summary.Contains("已拒絕未經來源支持之過度設計補丁")));
}));

checks.Add(("Source Evidence Closure: verifies real citations against raw corpus, catches fabricated quotes, audits unmapped raw clauses independently, and enforces SemanticReviewRequired", async () => {
    await Task.CompletedTask;
    var rawReq = """
        1. 一般員工可查詢專案排程、建立請購單與取消自己的請購單。
        2. 部門主管可核准或駁回待審請購單。
        3. 若超過 48 小時未審核，系統自動排程發送催簽提醒給主管。
        """;
    var corpus = new List<SourceCorpusDocument>
    {
        new("req-001", "1", "dig-req-001", "Requirement", "原始需求文件", rawReq),
        new("ai:escalation_policy", "1", "dig-dec-001", "ConfirmedDecision", "ai:escalation_policy", "逾時 48 小時未審核如何處理？\n超過 48 小時未審核時自動發送催簽通知，不得自動核准。")
    };
    var decisions = new List<(string Key, string QuestionText, string Answer)>
    {
        ("ai:escalation_policy", "逾時 48 小時未審核如何處理？", "超過 48 小時未審核時自動發送催簽通知，不得自動核准。")
    };

    // Case A: LLM claims "Verified" with fabricated quote & omits scheduled reminder -> deterministic closure MUST downgrade to Incomplete!
    var badBp = new AiDesignBlueprint("請購審核系統", "員工與主管", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化", "分層", [], "待查證", "RBAC", [], [], [])
    {
        SourceRequirements = [
            new AiSourceRequirementItem("src_req_01", "", "", "", "需求1", "一般員工可查詢專案排程、建立請購單", "查詢與建立", ["cap_01"], ["aop_01"], "Covered"),
            new AiSourceRequirementItem("src_req_02", "", "", "", "需求99", "完全捏造不存在於原始需求的加密區塊鏈扣款條款", "假引用", ["cap_01"], ["aop_02"], "Covered")
        ],
        RequiredAtomicOperations = [
            new AiRequiredAtomicOperation("aop_01", "cap_01", "建立請購單", "Employee", "Req", "OrderDto", true, false, "一般員工可查詢專案排程、建立請購單"),
            new AiRequiredAtomicOperation("aop_02", "cap_01", "區塊鏈扣款", "Employee", "Req", "TxDto", true, false, "完全捏造不存在於原始需求的加密區塊鏈扣款條款")
        ],
        OperationContracts = [
            new AiOperationContract("op_01", "OrderService", "CreateOrder", "Employee", [], "Result<OrderDto>", ["FORBIDDEN"], "", true, "aop_01", ["cap_01"]) { AtomicOperationId = "aop_01" },
            new AiOperationContract("op_02", "OrderService", "ChainPay", "Employee", [], "Result<TxDto>", ["FORBIDDEN"], "", true, "aop_02", ["cap_01"]) { AtomicOperationId = "aop_02" }
        ]
    };
    var llmFakeVerified = new AiSourceCompletenessAudit("Verified", 2, 2, 2, 0, [], "", "全部完整無遺漏");
    var closedBad = DesignContractConsistencyValidator.VerifySourceEvidenceClosure(badBp, corpus, decisions, llmFakeVerified);
    Assert(closedBad.AuditStatus == "Incomplete");
    Assert(closedBad.SourceCitationVerifiedCount == 1 && closedBad.SourceCitationTotalCount == 2);
    Assert(closedBad.MissingSourceItems.Any(m => m.Kind == "UnsourcedAiOperation" && m.IsBlocking));
    Assert(closedBad.MissingSourceItems.Any(m => m.Kind == "UnimplementedConfirmedDecision" && m.IsBlocking));

    // Case B: All citations genuine & visual flowchart present -> SemanticReviewRequired -> REVIEW_REQUIRED (never fake PASS!)
    var goodBp = new AiDesignBlueprint("請購審核系統", "員工與主管", new AiFlowchartAnalysis(true, "Analyzed", ["建立", "審核", "催簽"], [], [], [], [], [], [], []),
        "簡化", "分層", [], "待查證", "RBAC", [], [], [])
    {
        SourceRequirements = [
            new AiSourceRequirementItem("src_req_01", "", "", "", "需求1", "一般員工可查詢專案排程、建立請購單與取消自己的請購單", "查詢建立取消", ["cap_01"], ["aop_01"], "Covered"),
            new AiSourceRequirementItem("src_req_02", "", "", "", "需求2", "部門主管可核准或駁回待審請購單", "主管審核駁回", ["cap_02"], ["aop_02"], "Covered"),
            new AiSourceRequirementItem("src_req_03", "", "", "", "ai:escalation_policy", "超過 48 小時未審核時自動發送催簽通知，不得自動核准", "逾時排程催簽", ["cap_03"], ["aop_03"], "Covered")
        ],
        RequiredAtomicOperations = [
            new AiRequiredAtomicOperation("aop_01", "cap_01", "查詢建立取消請購單", "Employee", "Req", "OrderDto", true, false, "一般員工可查詢專案排程、建立請購單與取消自己的請購單"),
            new AiRequiredAtomicOperation("aop_02", "cap_02", "核准駁回請購單", "Manager", "Req", "OrderDto", true, false, "部門主管可核准或駁回待審請購單"),
            new AiRequiredAtomicOperation("aop_03", "cap_03", "逾時48小時自動催簽提醒", "System", "NowUtc", "NotifyResult", true, false, "超過 48 小時未審核時自動發送催簽通知，不得自動核准")
        ],
        OperationContracts = [
            new AiOperationContract("op_01", "OrderService", "CreateOrder", "Employee", [], "Result<OrderDto>", ["FORBIDDEN"], "", true, "aop_01", ["cap_01"]) { AtomicOperationId = "aop_01" },
            new AiOperationContract("op_02", "OrderService", "ApproveOrder", "Manager", [], "Result<OrderDto>", ["FORBIDDEN"], "", true, "aop_02", ["cap_02"]) { AtomicOperationId = "aop_02" },
            new AiOperationContract("op_03", "EscalationScheduler", "SendOverdueReminder", "System", [], "Result<NotifyResult>", ["EXTERNAL_ERR"], "", true, "aop_03", ["cap_03"]) { AtomicOperationId = "aop_03" }
        ]
    };
    var closedGood = DesignContractConsistencyValidator.VerifySourceEvidenceClosure(goodBp, corpus, decisions, new AiSourceCompletenessAudit("Verified", 3, 3, 3, 0, [], "", "已比對來源"));
    Assert(closedGood.AuditStatus == "SemanticReviewRequired");
    Assert(closedGood.SourceCitationVerifiedCount == 3 && closedGood.SourceCitationTotalCount == 3);
    var gateEval = DesignMaturityGateEvaluator.Evaluate(DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, [], [], [], [], false, [], null, closedGood);
    Assert(gateEval.Verdict == "REVIEW_REQUIRED" && gateEval.MaturityScopeDisclosure.Contains("SemanticReviewRequired"));
}));

checks.Add(("Contract Blind-Spot Fixes 1-4: catches non-*Dto return type (SendStatus), missing inline Enum, OrphanStateTransition, empty core ErrorCodes, numeric ErrorCode category, and DuplicateOperationContract", async () => {
    await Task.CompletedTask;
    var bp = new AiDesignBlueprint("設備排程與工單管理", "員工與管理員", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化", "分層",
        [
            new AiSuggestedModule("CoreOrchestrator", "主流程", "Run()", "INotifyPort", "編排", "待查證", "Internal") { ModuleRole = "Orchestrator" },
            new AiSuggestedModule("NotifyAdapter", "通知轉接", "Send()", "HttpClient", "隔離", "待查證", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "INotifyPort" }
        ],
        "待查證", "RBAC：Staff / Admin", [], [], [])
    {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "工單與通知", "需求1", true, "Req", "外部通知 API", "失敗重試", "可送出", false)],
        SharedInterfaces = [
            // Non-*Dto return type "SendStatus" MUST be caught!
            new AiSharedInterfaceContract("INotifyPort", "外部通知", "SendNotification(msg: String) -> Result<SendStatus>", ["NotifyAdapter"], "可替換", ["API規格待查證"])
        ],
        EnumContracts = [
            new AiEnumContract("enum_01", "TicketState", ["Open", "OvertimeGrace", "Closed"], "需求1"),
            new AiEnumContract("enum_02", "UserRole", ["Staff", "Admin"], "需求1")
        ],
        CoreDataModels = [
            // Inline Enum(Submitted, Synced, Failed) NOT in EnumContracts MUST be caught!
            new AiDataModelSpec("IssueReport", "Id: Guid, Status: Enum(Submitted, Synced, Failed)", "獨立", "Id 唯一")
        ],
        StateLifecycles = [
            new AiStateLifecycleSpec("Ticket", ["Open", "OvertimeGrace", "Closed"],
                ["Open -> OvertimeGrace（超時寬限）", "OvertimeGrace -> Closed（人工確認斷電）", "OvertimeGrace -> Open（人工延時）"],
                "失敗維持原狀態")
            {
                Transitions = [
                    new("Open", "OvertimeGrace", "超過結束時間 15 分鐘"),
                    // Orphan non-automatic transitions with NO OperationContract!
                    new("OvertimeGrace", "Closed", "人工確認斷電"),
                    new("OvertimeGrace", "Open", "人工延時")
                ]
            }
        ],
        DtoContracts = [new AiDtoContract("dto_01", "IssueDto", [new("Id", "Guid", true)], "需求1")],
        ErrorCodeCatalog = [
            new AiErrorCodeSpec("FORBIDDEN", "權限不足", "Security", false, "拒絕", "需求1"),
            // Corrupted numeric HTTP status category + code-as-meaning!
            new AiErrorCodeSpec("NOTIFY_FAILED", "NOTIFY_FAILED", "502", false, "重試", "需求1")
        ],
        RequiredAtomicOperations = [new AiRequiredAtomicOperation("aop_01", "cap_01", "提交問題單", "Staff", "Desc", "IssueDto", true, false, "需求1")],
        OperationContracts = [
            // Competing duplicate pair: ReportIssue (unlinked) vs UploadIssueReport (aop_01) with identical signature + shared stem "Issue"!
            new AiOperationContract("op_01", "CoreOrchestrator", "ReportIssue", "Staff", [new("desc", "String", true)], "Result<IssueDto>", ["FORBIDDEN"], "", true, "需求1", ["cap_01"]),
            new AiOperationContract("op_02", "CoreOrchestrator", "UploadIssueReport", "Staff", [new("desc", "String", true)], "Result<IssueDto>", [], "", true, "需求1", ["cap_01"]) { AtomicOperationId = "aop_01" }
        ]
    };

    var findings = DesignContractConsistencyValidator.Validate(bp, requirementText: "企業設備排程與工單管理系統，含 RBAC 權限管理、狀態流轉與外部通知整合。");
    Assert(findings.Any(f => f.Category == "MissingEntityOrDto" && f.Location.Contains("SendStatus") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "MissingCanonicalEnum" && f.Location.Contains("IssueReport.Status") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "OrphanStateTransition" && f.Location.Contains("OvertimeGrace->Closed") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "OrphanStateTransition" && f.Location.Contains("OvertimeGrace->Open") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "MissingOperationErrorCodes" && f.Location.Contains("UploadIssueReport") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "InvalidErrorCodeCatalogEntry" && f.Location.Contains("NOTIFY_FAILED")));
    Assert(findings.Any(f => f.Category == "DuplicateOperationContract" && f.Location.Contains("op_01") && f.Location.Contains("op_02") && f.IsBlocking));
}));

checks.Add(("Contract Blind-Spot Fix 5: cross-checks plain-text AcceptanceTests against OperationContracts ErrorCodes and StateLifecycles", async () => {
    await Task.CompletedTask;
    var bp = new AiDesignBlueprint("簽到與供電流程", "員工", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化", "分層",
        [new AiSuggestedModule("SessionService", "簽到服務", "CheckIn()", "無", "核心", "待查證", "Internal") { ModuleRole = "CoreImplementation" }],
        "待查證", "RBAC", [],
        [
            "異常測試：呼叫 CheckIn 時閘道發生 TIMEOUT，系統應維持原狀態",
            "正常測試：When 員工刷卡簽到並開啟電源成功，Then 系統驗證通過，預約狀態變為 CheckedIn"
        ], [])
    {
        EnumContracts = [new AiEnumContract("enum_01", "SessionState", ["Pending", "CheckedIn", "InUse"], "需求1")],
        StateLifecycles = [
            new AiStateLifecycleSpec("Session", ["Pending", "CheckedIn", "InUse"], ["Pending -> CheckedIn（刷卡驗證）", "CheckedIn -> InUse（開啟電源成功）"], "失敗維持原狀態")
            { Transitions = [new("Pending", "CheckedIn", "刷卡驗證"), new("CheckedIn", "InUse", "開啟電源成功")] }
        ],
        DtoContracts = [new AiDtoContract("dto_01", "SessionDto", [new("Id", "Guid", true)], "需求1")],
        ErrorCodeCatalog = [new AiErrorCodeSpec("TIMEOUT", "外部逾時", "External", true, "重試", "需求1"), new AiErrorCodeSpec("FORBIDDEN", "越權", "Security", false, "拒絕", "需求1")],
        OperationContracts = [
            new AiOperationContract("op_01", "SessionService", "CheckIn", "Employee", [new("id", "Guid", true)], "Result<SessionDto>", ["FORBIDDEN"], "", true, "需求1", ["cap_01"])
        ]
    };
    var findings = DesignContractConsistencyValidator.Validate(bp, requirementText: "現場刷卡簽到與供電授權系統，包含權限控制與狀態流轉。");
    Assert(findings.Any(f => f.Category == "TextTestContractConflict" && f.Location.Contains("TIMEOUT") && f.IsBlocking));
    Assert(findings.Any(f => f.Category == "TextTestContractConflict" && f.Location.Contains("CheckedIn vs InUse")));
}));

checks.Add(("Contract Blind-Spot Fix 6: minimal no-external CLI tool is NOT forced into ExternalAdapter DIP or fake Port dependencies", async () => {
    await Task.CompletedTask;
    var cliReq = "開發一個極簡單機 CLI 指令工具：讀取單一指定純文字檔並統計行數、字數與字元數，直接印出至標準輸出。無資料庫、無網路、無權限、無狀態機、無外部系統。";
    var cliBp = new AiDesignBlueprint("純文字統計 CLI", "本地執行", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化", "單機",
        [
            new AiSuggestedModule("CliOrchestrator", "解析命令列參數並協調統計", "Run(path)", "FileReaderAdapter", "協調", "待查證", "Internal") { ModuleRole = "Orchestrator" },
            new AiSuggestedModule("FileReaderAdapter", "讀取本地純文字檔", "Read(path) -> String", "無", "本地讀檔", "待查證", "Internal") { ModuleRole = "CoreImplementation" }
        ],
        "無外部相依", "無權限", [], [], [])
    {
        DtoContracts = [new AiDtoContract("dto_01", "StatsDto", [new("Lines", "Int", true)], "需求1")],
        RequiredAtomicOperations = [new AiRequiredAtomicOperation("aop_01", "cap_01", "統計檔案", "無", "Path", "StatsDto", true, false, "讀取單一指定純文字檔並統計行數")],
        OperationContracts = [new AiOperationContract("op_01", "CliOrchestrator", "Run", "", [new("path", "String", true)], "Result<StatsDto>", [], "", false, "aop_01", ["cap_01"]) { AtomicOperationId = "aop_01" }]
    };
    var findings = DesignContractConsistencyValidator.Validate(cliBp, requirementText: cliReq);
    Assert(!findings.Any(f => f.Category is "OrchestratorAdapterCoupling" or "UndefinedDependency" or "MissingOperationErrorCodes"));
}));

checks.Add(("Stage 1 Offloading (1A -> 1B -> 1C -> Stage 2): separates verbatim SourceRequirements (with InputId/Digest) and AtomicOperations with explicit MappedSourceIds without compression", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqText = "開發企業內部設備管理與排程提醒系統：1. 員工可查詢可用時段並建立預約；2. 管理員可新增、停用與恢復設備主檔；3. 背景排程逾時自動提醒但不強制斷電。";
    var reqBytes = System.Text.Encoding.UTF8.GetBytes(reqText);
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);

    var s1a = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "需求盤點", conclusion = "含預約、管理與排程", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求1-3" } }, improvement = "無" } },
        designBlueprint = new {
            requirementSummary = "設備管理與排程提醒系統。",
            userScenarios = "員工與管理員。",
            requiredCapabilities = new[] {
                new { id = "cap_01", name = "設備預約", sourceEvidence = "需求1", isCore = true, inputsAndOutputs = "Req->Booking", externalDependency = "無", errorAndRecoveryBehavior = "衝突拒絕", acceptanceCriteria = "成功建立", hasUnresolvedBusinessRule = false },
                new { id = "cap_02", name = "設備主檔維護", sourceEvidence = "需求2", isCore = true, inputsAndOutputs = "Cmd->Device", externalDependency = "無", errorAndRecoveryBehavior = "越權拒絕", acceptanceCriteria = "可新增停用", hasUnresolvedBusinessRule = false }
            },
            sourceRequirements = Array.Empty<object>(),
            requiredAtomicOperations = Array.Empty<object>(),
            suggestedModules = Array.Empty<object>(),
            clarifyingQuestions = Array.Empty<object>()
        }
    });
    _ = System.Text.Json.JsonSerializer.Serialize(new {
        sourceRequirements = new[] {
            new { id = "src_req_01", location = "需求1", verbatimExcerpt = "員工可查詢可用時段並建立預約", expectedBehavior = "查詢可用時段與建立預約", resolutionStatus = "Unmapped" },
            new { id = "src_req_02", location = "需求2", verbatimExcerpt = "管理員可新增、停用與恢復設備主檔", expectedBehavior = "新增／停用／恢復設備", resolutionStatus = "Unmapped" },
            new { id = "src_req_03", location = "需求3", verbatimExcerpt = "背景排程逾時自動提醒但不強制斷電", expectedBehavior = "排程逾時提醒", resolutionStatus = "Unmapped" }
        }
    });
    var s1c = System.Text.Json.JsonSerializer.Serialize(new {
        requiredAtomicOperations = new[] {
            new { id = "aop_01", capabilityId = "cap_01", name = "建立預約", mappedSourceIds = new[] { "src_req_01" }, sourceLocation = "需求1", sourceEvidence = "員工可查詢可用時段並建立預約", triggerCondition = "使用者主動呼叫", allowedRoles = "Employee", expectedInputSummary = "Req", expectedOutputSummary = "BookingDto", isCore = true, hasUnresolvedRule = false },
            new { id = "aop_02", capabilityId = "cap_02", name = "新增設備", mappedSourceIds = new[] { "src_req_02" }, sourceLocation = "需求2", sourceEvidence = "管理員可新增、停用與恢復設備主檔", triggerCondition = "管理者入口", allowedRoles = "Admin", expectedInputSummary = "Cmd", expectedOutputSummary = "DeviceDto", isCore = true, hasUnresolvedRule = false }
        }
    });
    var s2 = System.Text.Json.JsonSerializer.Serialize(new {
        systemArchitectureAndDataFlow = "分層架構。",
        enumContracts = new[] { new { id = "enum_01", name = "UserRole", values = new[] { "Employee", "Admin" }, sourceEvidence = "需求1-2" } },
        dtoContracts = new[] {
            new { id = "dto_01", name = "BookingDto", fields = new[] { new { name = "Id", type = "Guid", required = true, constraints = "" } }, sourceEvidence = "需求1" },
            new { id = "dto_02", name = "DeviceDto", fields = new[] { new { name = "Id", type = "Guid", required = true, constraints = "" } }, sourceEvidence = "需求2" }
        },
        errorCodeCatalog = new[] { new { code = "FORBIDDEN", meaning = "權限不足", category = "Security", retryable = false, recoveryAction = "拒絕", sourceEvidence = "需求2" } },
        requiredAtomicOperations = new[] {
            new { id = "aop_01", capabilityId = "cap_01", name = "建立預約", allowedRoles = "Employee", isCore = true, hasUnresolvedRule = false, sourceEvidence = "需求1" },
            new { id = "aop_02", capabilityId = "cap_02", name = "新增設備", allowedRoles = "Admin", isCore = true, hasUnresolvedRule = false, sourceEvidence = "需求2" }
        },
        suggestedModules = new[] { new { name = "DeviceService", moduleRole = "CoreImplementation", responsibility = "預約與設備管理", interfaceContract = "CreateBooking / CreateDevice", sharedInterface = "", dependencies = "無", replaceability = "核心", externalTechnology = "無", coveredCapabilities = new[] { "設備預約", "設備主檔維護" }, splitRationale = "單一領域", reuseAssessment = "待查證", classification = "Internal" } },
        capabilityMappings = new[] {
            new { capabilityId = "cap_01", capabilityName = "設備預約", primaryModule = "DeviceService", collaboratingModules = Array.Empty<string>(), interfaceContract = "CreateBooking", acceptanceTest = "可建立", coverageStatus = "Covered", remediationProposal = "" },
            new { capabilityId = "cap_02", capabilityName = "設備主檔維護", primaryModule = "DeviceService", collaboratingModules = Array.Empty<string>(), interfaceContract = "CreateDevice", acceptanceTest = "可新增", coverageStatus = "Covered", remediationProposal = "" }
        },
        operationContracts = new[] {
            new { id = "op_01", atomicOperationId = "aop_01", ownerModule = "DeviceService", name = "CreateBooking", actorOrRole = "Employee", parameters = new[] { new { name = "id", type = "Guid", required = true } }, returnType = "Result<BookingDto>", errorCodes = new[] { "FORBIDDEN" }, idempotencyScope = "", isAsync = true, sourceEvidence = "需求1", capabilityIds = new[] { "cap_01" } },
            new { id = "op_02", atomicOperationId = "aop_02", ownerModule = "DeviceService", name = "CreateDevice", actorOrRole = "Admin", parameters = new[] { new { name = "name", type = "String", required = true } }, returnType = "Result<DeviceDto>", errorCodes = new[] { "FORBIDDEN" }, idempotencyScope = "", isAsync = true, sourceEvidence = "需求2", capabilityIds = new[] { "cap_02" } }
        },
        acceptanceAssertions = new[] {
            new { id = "ac_01", capabilityOrDecisionRef = "cap_01", given = "有效請求", when = "CreateBooking", then = "回傳 BookingDto", expectedErrorCode = "", sourceEvidence = "需求1" },
            new { id = "ac_02", capabilityOrDecisionRef = "cap_02", given = "管理員", when = "CreateDevice", then = "回傳 DeviceDto", expectedErrorCode = "", sourceEvidence = "需求2" }
        },
        securityPermissionsAndErrors = "RBAC"
    });

    var calls = 0;
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new FuncHttpHandler(_ => {
        calls++;
        var content = calls == 1 ? s1a : calls == 2 ? s1c : s2;
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content } }), System.Text.Encoding.UTF8, "application/json")
        };
    }));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed && calls == 3);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var bp = rep.DesignBlueprint!;
    Assert(bp.SourceRequirements.Length >= 3);
    Assert(bp.SourceRequirements.All(sr => sr.SourceInputId == reqId.ToString("D") && sr.SourceDigest == reqDig));
    Assert(bp.SourceRequirements.Single(sr => sr.Id == "src_req_01").ResolutionStatus == "Covered");
    Assert(bp.SourceRequirements.Single(sr => sr.Id == "src_req_03").ResolutionStatus == "Unmapped");
    Assert(bp.Stage1AtomicOperations.Length == 2 && bp.Stage1AtomicOperations[0].MappedSourceIds.Contains("src_req_01"));
}));

checks.Add(("Controlled Duplicate Operation Consolidation: safely removes duplicate orphan op & updates Assertion refs, REJECTS deleting sole owner of distinct AtomicOp, and rolls back on regression", async () => {
    await Task.CompletedTask;
    var bp = new AiDesignBlueprint("設備主檔與預約管理", "員工與管理員", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化", "分層",
        [new AiSuggestedModule("AdminService", "主檔維護", "UpdateDevice", "無", "核心", "待查證", "Internal") { ModuleRole = "CoreImplementation" }],
        "待查證", "RBAC", [], [], [])
    {
        RequiredCapabilities = [
            new AiRequiredCapability("cap_01", "主檔維護", "需求1", true, "Cmd", "無", "失敗拒絕", "成功更新", false),
            new AiRequiredCapability("cap_02", "月報匯出", "需求2", true, "Month", "無", "失敗拒絕", "成功匯出", false)
        ],
        EnumContracts = [new AiEnumContract("enum_01", "UserRole", ["Admin"], "需求1")],
        DtoContracts = [
            new AiDtoContract("dto_01", "DeviceDto", [new("Id", "Guid", true)], "需求1"),
            new AiDtoContract("dto_02", "ReportDto", [new("Url", "String", true)], "需求2")
        ],
        ErrorCodeCatalog = [new AiErrorCodeSpec("FORBIDDEN", "權限不足", "Security", false, "拒絕", "需求1")],
        RequiredAtomicOperations = [
            new AiRequiredAtomicOperation("aop_01", "cap_01", "更新設備", "Admin", "Cmd", "DeviceDto", true, false, "需求1"),
            new AiRequiredAtomicOperation("aop_02", "cap_02", "匯出月報", "Admin", "Month", "ReportDto", true, false, "需求2")
        ],
        OperationContracts = [
            new AiOperationContract("op_01", "AdminService", "UpdateDeviceStatus", "Admin", [new("id", "Guid", true)], "Result<DeviceDto>", ["FORBIDDEN"], "", true, "需求1", ["cap_01"]),
            new AiOperationContract("op_02", "AdminService", "UpdateDevice", "Admin", [new("id", "Guid", true)], "Result<DeviceDto>", ["FORBIDDEN"], "", true, "aop_01", ["cap_01"]) { AtomicOperationId = "aop_01" },
            new AiOperationContract("op_03", "AdminService", "ExportReport", "Admin", [new("month", "String", true)], "Result<ReportDto>", ["FORBIDDEN"], "", true, "aop_02", ["cap_02"]) { AtomicOperationId = "aop_02" }
        ],
        AcceptanceAssertions = [
            new AiAcceptanceAssertionSpec("ac_01", "op_01", "Admin 權限", "呼叫 UpdateDeviceStatus", "更新成功", "", "需求1"),
            new AiAcceptanceAssertionSpec("ac_02", "cap_02", "Admin 權限", "呼叫 ExportReport", "回傳 ReportDto", "", "需求2")
        ]
    };

    var consRes = DesignContractConsistencyValidator.ApplyControlledOperationConsolidations(bp, [
        new AiOperationConsolidationPatch("op_01", "op_02", "op_01 為重複孤兒契約，已由綁定 aop_01 之 op_02 完整承接"),
        new AiOperationConsolidationPatch("op_03", "op_02", "錯誤嘗試刪除唯一承接者")
    ]);
    Assert(consRes.AnyApplied);
    Assert(consRes.Operations.Length == 2);
    Assert(!consRes.Operations.Any(o => o.Id == "op_01"));
    Assert(consRes.Operations.Any(o => o.Id == "op_02" && o.AtomicOperationId == "aop_01"));
    Assert(consRes.Operations.Any(o => o.Id == "op_03" && o.AtomicOperationId == "aop_02"));
    Assert(consRes.Assertions.Single(a => a.Id == "ac_01").CapabilityOrDecisionRef == "op_02");
    Assert(consRes.AppliedSummaries.Length == 1 && consRes.RejectedSummaries.Length == 1);
}));

checks.Add(("Canonical Enum Type Reference in DataModel: Enum(TaskStatus) referencing canonical EnumContract name does NOT trigger false EnumDefinitionDrift", async () => {
    await Task.CompletedTask;
    var bp = new AiDesignBlueprint("任務派送系統", "操作員", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "簡化", "分層",
        [new AiSuggestedModule("TaskService", "任務管理", "Dispatch()", "無", "核心", "待查證", "Internal") { ModuleRole = "CoreImplementation" }],
        "待查證", "RBAC", [], [], [])
    {
        EnumContracts = [
            new AiEnumContract("enum_01", "TaskStatus", ["Pending", "Active", "Completed", "Cancelled"], "需求1"),
            new AiEnumContract("enum_02", "UserRole", ["Operator", "Supervisor"], "需求1")
        ],
        CoreDataModels = [
            new AiDataModelSpec("Task", "Id: Guid, Status: Enum(TaskStatus)", "獨立", "Id 唯一"),
            new AiDataModelSpec("User", "Id: Guid, Role: Enum(UserRole)", "獨立", "Id 唯一")
        ],
        DtoContracts = [new AiDtoContract("dto_01", "TaskDto", [new("Id", "Guid", true), new("Status", "TaskStatus", true)], "需求1")],
        ErrorCodeCatalog = [new AiErrorCodeSpec("FORBIDDEN", "權限不足", "Security", false, "拒絕", "需求1")],
        OperationContracts = [new AiOperationContract("op_01", "TaskService", "Dispatch", "Operator", [new("id", "Guid", true)], "Result<TaskDto>", ["FORBIDDEN"], "", true, "需求1", ["cap_01"])]
    };
    var findings = DesignContractConsistencyValidator.Validate(bp);
    Assert(!findings.Any(f => f.Category == "EnumDefinitionDrift"));
}));

checks.Add(("Distinct Primitive-Signature Helpers: CalculateLineCount vs CalculateWordCount MUST NOT trigger false DuplicateOperationContract", async () => {
    await Task.CompletedTask;
    var helperBp = new AiDesignBlueprint("CLI text counter", "Developer", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "Simple", "Layered",
        [new AiSuggestedModule("CliCounter", "Count lines and words", "CalculateLineCount()", "None", "Core", "Local", "Internal") { ModuleRole = "CoreImplementation" }],
        "Local", "None", [], [], [])
    {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "Count text metrics", "Req", true, "path->counts", "None", "Error on missing file", "Exact counts", false)],
        RequiredAtomicOperations =
        [
            new AiRequiredAtomicOperation("aop_01", "cap_01", "CalculateLineCount", "None", "string", "int", true, false, "Req"),
            new AiRequiredAtomicOperation("aop_02", "cap_01", "CalculateWordCount", "None", "string", "int", true, false, "Req")
        ],
        OperationContracts =
        [
            new AiOperationContract("op_01", "CliCounter", "CalculateLineCount", "", [new("text", "string", true)], "int", ["IO_ERROR"], "", false, "Req", ["cap_01"]),
            new AiOperationContract("op_02", "CliCounter", "CalculateWordCount", "", [new("text", "string", true)], "int", ["IO_ERROR"], "", false, "Req", ["cap_01"])
        ]
    };
    var helperFindings = DesignContractConsistencyValidator.Validate(helperBp);
    Assert(!helperFindings.Any(f => f.Category == "DuplicateOperationContract"));
}));

checks.Add(("Performance Streamlining: Project-isolated InputDigest/Model cache hits on identical re-run, invalidates on project/content change, and skips Stage 1C on minimal CLI scope", async () => {
    var store = new InMemoryArtifactStore();
    var pid1 = new ProjectId(Guid.NewGuid());
    var pid2 = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var cliText = "Develop a standalone local CLI tool to read one plain text file, count lines, and print to stdout. No database, no auth, no roles, no state machine, no external systems.";
    var cliBytes = System.Text.Encoding.UTF8.GetBytes(cliText);
    var id1 = Guid.NewGuid();
    var key1 = store.Put(pid1.Value, iid, id1, ".txt", cliBytes);
    var dig1 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(cliBytes));

    var id2 = Guid.NewGuid();
    var key2 = store.Put(pid2.Value, iid, id2, ".txt", cliBytes);

    var id1Mod = Guid.NewGuid();
    var modBytes = System.Text.Encoding.UTF8.GetBytes(cliText + " Also print character count.");
    var key1Mod = store.Put(pid1.Value, iid, id1Mod, ".txt", modBytes);
    var dig1Mod = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(modBytes));

    var activeInputId = id1;
    string MakeS1aCli() => System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "CLI", conclusion = "Local text counter", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = activeInputId.ToString("D"), locator = "Req" } }, improvement = "None" } },
        designBlueprint = new {
            requirementSummary = "Local CLI line counter.",
            userScenarios = "Developer runs CLI.",
            requiredCapabilities = new[] {
                new { id = "cap_01", name = "Count lines in text file", sourceEvidence = "Req", isCore = true, inputsAndOutputs = "path->count", externalDependency = "None", errorAndRecoveryBehavior = "Return error on missing file", acceptanceCriteria = "Accurate count", hasUnresolvedBusinessRule = false }
            },
            sourceRequirements = Array.Empty<object>(),
            requiredAtomicOperations = Array.Empty<object>(),
            suggestedModules = Array.Empty<object>(),
            clarifyingQuestions = Array.Empty<object>()
        }
    });
    var s2Cli = System.Text.Json.JsonSerializer.Serialize(new {
        systemArchitectureAndDataFlow = "Single-module CLI.",
        suggestedModules = new[] {
            new { name = "LineCounterCli", responsibility = "Read text file and count lines", interfaceContract = "CountLines(path)->int", dependencies = "None", reuseStrategy = "None", moduleRole = "CoreImplementation", coveredCapabilities = new[] { "cap_01" } }
        },
        capabilityMappings = new[] { new { capabilityId = "cap_01", capabilityName = "Count lines in text file", primaryModule = "LineCounterCli", collaboratingModules = Array.Empty<string>(), roleExplanation = "Core", coverageStatus = "Covered" } },
        requiredAtomicOperations = new[] { new { id = "aop_01", capabilityId = "cap_01", name = "CountLines", allowedRoles = "None", expectedInputSummary = "path", expectedOutputSummary = "int", isCore = true, hasUnresolvedRule = false, sourceEvidence = "Req" } },
        operationContracts = new[] { new { id = "op_01", atomicOperationId = "aop_01", ownerModule = "LineCounterCli", name = "CountLines", actorOrRole = "None", parameters = new[] { new { name = "path", type = "string", required = true } }, returnType = "int", errorCodes = new[] { "FILE_NOT_FOUND" }, isAsync = false, sourceEvidence = "Req", capabilityIds = new[] { "cap_01" } } },
        errorCodeCatalog = new[] { new { code = "FILE_NOT_FOUND", meaning = "File not found", category = "Validation", retryable = false, userAction = "Check path", sourceEvidence = "Req" } },
        acceptanceAssertions = new[] { new { id = "ac_01", capabilityOrDecisionRef = "cap_01", given = "Valid text file", when = "Call CountLines", then = "Returns line count", expectedErrorCode = "", sourceEvidence = "Req" } }
    });

    var callCount = 0;
    using var handler = new FuncHttpHandler(_ => {
        callCount++;
        var isStage1 = (callCount % 2) == 1;
        var body = isStage1 ? MakeS1aCli() : s2Cli;
        var ollama = System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = body } });
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(ollama, System.Text.Encoding.UTF8, "application/json") };
    });
    var ai = new DgxOllamaAiAnalysis(store, dgxCfg, handler);

    // 1. Minimal CLI first run: ONLY 2 HTTP calls (1A + Stage 2; deterministic 1B = 0 calls, 1C skipped!)
    var req1 = new AiAnalysisRequest(iid, pid1, AiAnalysisTask.Design, [new(pid1, id1, AiInputKind.Requirement, new("phase1-dev", key1), dig1, "text/plain", "ReadSuccess")]);
    var res1 = await ai.AnalyzeAsync(req1, CancellationToken.None);
    Assert(res1.Status == AdapterStatus.Completed && callCount == 2);
    var rep1 = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res1.Artifacts[0].Location.ObjectKey, res1.Artifacts[0].Digest))!;
    Assert(rep1.DesignBlueprint!.SourceRequirements.Length >= 1);

    // 2. Identical project + digest re-run: cache HIT -> 0 extra HTTP calls!
    var res1Hit = await ai.AnalyzeAsync(req1, CancellationToken.None);
    Assert(res1Hit.Status == AdapterStatus.Completed && callCount == 2);

    // 3. Different project (pid2) with identical text: MUST NOT hit pid1 cache (strict tenant/project isolation)!
    activeInputId = id2;
    var req2 = new AiAnalysisRequest(iid, pid2, AiAnalysisTask.Design, [new(pid2, id2, AiInputKind.Requirement, new("phase1-dev", key2), dig1, "text/plain", "ReadSuccess")]);
    var res2 = await ai.AnalyzeAsync(req2, CancellationToken.None);
    Assert(res2.Status == AdapterStatus.Completed && callCount == 4);

    // 4. Modified requirement on pid1: InputDigest changed -> MUST invalidate cache and recompute!
    activeInputId = id1Mod;
    var req1Mod = new AiAnalysisRequest(iid, pid1, AiAnalysisTask.Design, [new(pid1, id1Mod, AiInputKind.Requirement, new("phase1-dev", key1Mod), dig1Mod, "text/plain", "ReadSuccess")]);
    var res1Mod = await ai.AnalyzeAsync(req1Mod, CancellationToken.None);
    Assert(res1Mod.Status == AdapterStatus.Completed && callCount == 6);
}));

checks.Add(("Slim AI Schema & C# Assembly: synthesizes observations, capabilityMappings, developmentTasks, and acceptanceTests when AI emits slim JSON", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var text = "Develop a local CLI tool to read a text file and count words, printing to stdout. No database, no auth, no state machine, no external systems.";
    var bytes = System.Text.Encoding.UTF8.GetBytes(text);
    var id = Guid.NewGuid();
    var key = store.Put(pid.Value, iid, id, ".txt", bytes);
    var dig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [new(pid, id, AiInputKind.Requirement, new("phase1-dev", key), dig, "text/plain", "ReadSuccess")]);

    // Slim Stage 1A JSON (NO observations key!)
    var slimS1a = System.Text.Json.JsonSerializer.Serialize(new {
        designBlueprint = new {
            requirementSummary = "Local CLI word counter.",
            userScenarios = "Developer runs CLI.",
            requiredCapabilities = new[] {
                new { id = "cap_01", name = "Count words in text file", sourceEvidence = "Req", isCore = true, inputsAndOutputs = "path->int", externalDependency = "None", errorAndRecoveryBehavior = "Return FILE_NOT_FOUND", acceptanceCriteria = "Accurate word count", hasUnresolvedBusinessRule = false }
            },
            clarifyingQuestions = Array.Empty<object>()
        }
    });
    // Slim Stage 2 JSON (NO capabilityMappings, NO developmentTasks, NO acceptanceTests, NO reuseAndModularityAssessment!)
    var slimS2 = System.Text.Json.JsonSerializer.Serialize(new {
        systemArchitectureAndDataFlow = "Single-module CLI reads file and counts words.",
        suggestedModules = new[] {
            new { name = "WordCounterCli", moduleRole = "CoreImplementation", responsibility = "Read text file and count words", interfaceContract = "CountWords(path)->int", dependencies = "None", coveredCapabilities = new[] { "cap_01" } }
        },
        requiredAtomicOperations = new[] {
            new { id = "aop_01", capabilityId = "cap_01", name = "CountWords", expectedInputSummary = "path", expectedOutputSummary = "int", isCore = true }
        },
        operationContracts = new[] {
            new { id = "op_01", atomicOperationId = "aop_01", ownerModule = "WordCounterCli", name = "CountWords", parameters = new[] { new { name = "path", type = "string", required = true } }, returnType = "int", errorCodes = new[] { "FILE_NOT_FOUND" }, isAsync = false, capabilityIds = new[] { "cap_01" } }
        },
        errorCodeCatalog = new[] {
            new { code = "FILE_NOT_FOUND", meaning = "File not found", category = "Validation", retryable = false, recoveryAction = "Check file path" }
        },
        acceptanceAssertions = new[] {
            new { id = "ac_01", capabilityOrDecisionRef = "cap_01", given = "Existing text file", when = "Run CountWords", then = "Returns accurate word count", expectedErrorCode = "" }
        }
    });

    var calls = 0;
    using var handler = new FuncHttpHandler(_ => {
        calls++;
        var content = calls == 1 ? slimS1a : slimS2;
        var ollama = System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content } });
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(ollama, System.Text.Encoding.UTF8, "application/json") };
    });
    var ai = new DgxOllamaAiAnalysis(store, dgxCfg, handler);
    var res = await ai.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed && calls == 2);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.Observations.Length >= 1 && rep.Observations[0].Citations.Any(c => c.InputId == id));
    var bp = rep.DesignBlueprint!;
    Assert(bp.CapabilityMappings.Length == 1 && bp.CapabilityMappings[0].CoverageStatus == "Covered");
    Assert(bp.DevelopmentTasks.Length >= 1);
    Assert(bp.AcceptanceTests.Length == 1 && bp.AcceptanceTests[0].Contains("Given Existing text file"));
    Assert(!string.IsNullOrWhiteSpace(bp.ReuseAndModularityAssessment));
    Assert(!string.IsNullOrWhiteSpace(bp.SecurityPermissionsAndErrors));
}));

// -------------------------------------------------------------------------
// Human UI Acceptance Fixes (Scope, Integrity Check, Dangling Deps, Pending Items, 10-Section Draft)
// -------------------------------------------------------------------------
checks.Add(("UI Fix 1: BuildRecommendedDesignScope yields plain Chinese recommendation & preserves Fail-Closed", async () => {
    await Task.Yield();
    var pureInternal = DesignMaturityGateEvaluator.BuildRecommendedDesignScope(
        "建立單機文字統計工具，統計行數與字數並輸出報表。", null, null);
    Assert(pureInternal.RecommendedScope == DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals);
    Assert(!pureInternal.NeedsBusinessClarification);
    Assert(pureInternal.ScopeTitle.Contains("標準核心功能開發"));

    var liveReq = DesignMaturityGateEvaluator.BuildRecommendedDesignScope(
        "系統必須完成真實外部系統串接並即時控制實體設備介面。", null, null);
    Assert(liveReq.RecommendedScope == DesignMaturityGateEvaluator.ScopeFullLiveIntegrationRequired);
    Assert(liveReq.ExternalBoundaryNote.Contains("Fail-Closed") && liveReq.ExternalBoundaryNote.Contains("不會自行降級"));

    var extBp = new AiDesignBlueprint(
        "環境感測與自動化紀錄系統",
        "工程師操作感測收集",
        new AiFlowchartAnalysis(false, "NotApplicable", [], [], [], [], [], [], [], []),
        "啟動 -> 感測 -> 匯出",
        "核心編排與外部介面分離",
        [new AiSuggestedModule("FlowOrchestrator", "編排主流程", "Run()", "ISensorPort, IExportPort", "單一編排職責", "無", "Internal") { ModuleRole = "Orchestrator" }],
        "僅依授權目錄查核",
        "基本驗證",
        ["實作主流程"],
        ["正常執行並產出報表"],
        []) {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "感測讀取", "需求", true, "Cmd -> Reading", "SensorAPI", "重試", "成功回傳", false)],
        SharedInterfaces = [new AiSharedInterfaceContract("ISensorPort", "感測讀取抽象", "ReadSensor()", ["SerialSensorAdapter"], "可替換不同廠牌", ["實際序列埠協定待查證"])]
    };
    var mockable = DesignMaturityGateEvaluator.BuildRecommendedDesignScope(
        "透過外部設備收集數據並輸出結果。", extBp, null);
    Assert(mockable.RecommendedScope == DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals);
    Assert(mockable.NeedsBusinessClarification);
    Assert(mockable.FunctionalScopeSummary.Contains("感測讀取"));
    Assert(mockable.ExternalBoundaryNote.Contains("ISensorPort"));
}));

checks.Add(("UI Fix 3C: DesignContractConsistencyValidator flags MissingInterfaceImplementer when active module depends on unimplemented port", async () => {
    await Task.Yield();
    var brokenBp = new AiDesignBlueprint(
        "通用自動化控制與匯出系統",
        "工程師操作自動化控制",
        new AiFlowchartAnalysis(false, "NotApplicable", [], [], [], [], [], [], [], []),
        "控制 -> 紀錄",
        "編排模組依賴抽象 Port",
        [
            new AiSuggestedModule("WorkflowOrchestrator", "流程編排", "ExecuteAsync()", "IDeviceControlPort, IRecordStoragePort", "單一編排職責", "無", "Internal") { ModuleRole = "Orchestrator" },
            new AiSuggestedModule("AngleAdapter", "角度控制", "SetAngle()", "無", "單一設備控制", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "IAnglePort" }
        ],
        "無重用",
        "錯誤處理",
        ["實作自動化控制"],
        ["執行成功"],
        []) {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "控制與紀錄", "需求", true, "Cmd -> Result", "DeviceAPI", "重試", "成功", false)],
        SharedInterfaces = [
            new AiSharedInterfaceContract("IDeviceControlPort", "設備控制", "SendCommand()", ["DeviceController"], "可替換", []),
            new AiSharedInterfaceContract("IRecordStoragePort", "紀錄存取", "SaveRecord()", ["RecordRepository"], "可替換", [])
        ]
    };
    var resBroken = DesignContractConsistencyValidator.Validate(brokenBp, requirementText: "透過外部設備執行自動化流程並紀錄結果。");
    var dangling = resBroken.Where(f => f.Category == "MissingInterfaceImplementer" && f.IsBlocking).ToArray();
    Assert(dangling.Length == 2, $"Expected 2 MissingInterfaceImplementer findings, got {dangling.Length}");
    Assert(dangling.Any(f => f.Location.Contains("IDeviceControlPort")));
    Assert(dangling.Any(f => f.Location.Contains("IRecordStoragePort")));

    var fixedBp = brokenBp with {
        SuggestedModules = [
            brokenBp.SuggestedModules[0],
            new AiSuggestedModule("DeviceController", "實作設備控制", "SendCommand()", "無", "設備實作", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "IDeviceControlPort" },
            new AiSuggestedModule("RecordRepository", "實作紀錄存取", "SaveRecord()", "無", "存取實作", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "IRecordStoragePort" }
        ]
    };
    var resFixed = DesignContractConsistencyValidator.Validate(fixedBp, requirementText: "透過外部設備執行自動化流程並紀錄結果。");
    Assert(!resFixed.Any(f => f.Category == "MissingInterfaceImplementer"));

    // Verify InterfaceContract regex extraction (proves \b word boundary works, not 0x08)
    var viaContractBp = brokenBp with {
        SuggestedModules = [
            brokenBp.SuggestedModules[0],
            new AiSuggestedModule("DeviceController", "實作設備控制", "Implements IDeviceControlPort: SendCommand()", "無", "設備實作", "無", "Internal") { ModuleRole = "Adapter" },
            new AiSuggestedModule("RecordRepository", "實作紀錄存取", "Implements IRecordStoragePort: SaveRecord()", "無", "存取實作", "無", "Internal") { ModuleRole = "Adapter" }
        ]
    };
    var resViaContract = DesignContractConsistencyValidator.Validate(viaContractBp, requirementText: "透過外部設備執行自動化流程並紀錄結果。");
    Assert(!resViaContract.Any(f => f.Category == "MissingInterfaceImplementer"), "InterfaceContract I* regex failed to match implementer");
}));

checks.Add(("UI Fix 5: BuildEditableDesignDraft assembles all 10 sections purely in C# without extra AI calls", async () => {
    await Task.Yield();
    var bp = new AiDesignBlueprint(
        "設備巡檢排程與異常回報工具",
        "維運人員定期巡檢並發送異常告警",
        new AiFlowchartAnalysis(true, "Analyzed", ["開始", "巡檢", "回報"], ["1. 載入設定", "2. 執行巡檢"], ["異常時觸發告警"], ["輸入：設定檔；輸出：巡檢報告"], ["呼叫告警服務"], ["連線失敗"], [], []) { RecoveryAndLoopPaths = ["連線失敗重試三次"] },
        "載入設定 -> 巡檢 -> 產出報告",
        "分層架構：編排層透過 Port 隔離外部告警服務",
        [
            new AiSuggestedModule("InspectionOrchestrator", "巡檢主流程編排", "RunAsync(Config) -> Report", "IAlertPort", "編排", "無", "Internal") { ModuleRole = "Orchestrator", CoveredCapabilities = ["cap_01"] },
            new AiSuggestedModule("WebhookAlertAdapter", "發送告警通知", "NotifyAsync(Alert) -> bool", "無", "外部適配", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "IAlertPort", CoveredCapabilities = ["cap_02"] }
        ],
        "可重用通知介面",
        "僅允許操作員觸發巡檢，失敗須保留日誌",
        ["建立巡檢排程與告警模組"],
        ["巡檢成功產生報告"],
        ["外部 Webhook Timeout 上限待確認"]) {
        ClarifyingQuestions = [
            new AiClarifyingQuestion("q1", "告警失敗時是否需改寄 Email？", "決定異常通知備援路徑", "流程節點：異常告警") { AiSuggestedOption = "先記錄錯誤日誌並由排程重試", BlocksConfirmation = true },
            new AiClarifyingQuestion("q2", "巡檢報表保留天數？", "決定歷史清理策略", "需求第 3 段") { AiSuggestedOption = "保留 90 天", BlocksConfirmation = false }
        ],
        RequiredCapabilities = [
            new AiRequiredCapability("cap_01", "批次巡檢", "需求第 1 段", true, "Config -> Report", "無", "記錄失敗項目", "全部項目產出狀態", false),
            new AiRequiredCapability("cap_02", "異常告警", "需求第 2 段", true, "Alert -> Ack", "Webhook", "重試三次", "異常時發送告警", false)
        ],
        SharedInterfaces = [new AiSharedInterfaceContract("IAlertPort", "異常通知抽象", "NotifyAsync(Alert)", ["WebhookAlertAdapter"], "可替換 Email/Teams", ["Webhook 驗證標頭待查證"])],
        CoreDataModels = [new AiDataModelSpec("InspectionRecord", "Id: Guid, Status: string", "無", "Id 主鍵")],
        OperationContracts = [new AiOperationContract("op_01", "InspectionOrchestrator", "RunInspection", "Operator", [new AiParameterSpec("configId", "Guid", true)], "InspectionReport", ["CONFIG_NOT_FOUND"], "None", true, "需求第 1 段", ["cap_01"])],
        ErrorCodeCatalog = [new AiErrorCodeSpec("CONFIG_NOT_FOUND", "找不到指定巡檢設定", "Validation", false, "回傳錯誤並提示檢查設定檔", "需求第 1 段")],
        AcceptanceAssertions = [new AiAcceptanceAssertionSpec("ac_01", "cap_01", "設定檔存在", "執行 RunInspection", "回傳完整 InspectionReport", "", "需求第 1 段")]
    };
    var report = new AiAnalysisReport("ai-analysis-report/1.0", "digest123", "DGX-Ollama", "qwen3.8:27b", AiAnalysisTask.Design, DateTimeOffset.UtcNow, []) { DesignBlueprint = bp };
    var answers = new Dictionary<string, string>(StringComparer.Ordinal) { ["ai:q2"] = "保留 90 天" };
    var draft = DesignMaturityGateEvaluator.BuildEditableDesignDraft(report, DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, answers);
    foreach (var heading in new[] {
        "## 1. 需求及功能範圍", "## 2. 操作流程", "## 3. 系統架構與資料流", "## 4. 模組職責分工",
        "## 5. 共用介面及 Adapter", "## 6. 模組依賴關係", "## 7. 輸入輸出、操作契約與資料流",
        "## 8. 例外處理與安全邊界", "## 9. 驗收條件", "## 10. 尚待確認事項"
    })
        Assert(draft.Contains(heading), $"Missing draft section: {heading}");
    Assert(draft.Contains("告警失敗時是否需改寄 Email？"), "Unanswered question q1 must be included");
    Assert(!draft.Contains("巡檢報表保留天數？"), "Already answered question q2 must not be repeated as pending");
    Assert(draft.Length > 500, $"Expected rich draft > 500 chars, got {draft.Length}");
}));

checks.Add(("UI Fix 2/3/4: Host UI & DesignPreparation source contracts verified cleanly", async () => {
    await Task.Yield();
    var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    var razor = File.ReadAllText(Path.Combine(root, "src", "AI.SQG.Host", "Components", "GuidedDesign.razor"));
    Assert(razor.Contains("開發設計完整性檢查"), "Renamed Quality Gate heading missing");
    Assert(razor.Contains("採用 AI 建議") && razor.Contains("調整開發範圍"), "Scope AI recommendation UI missing");
    Assert(razor.Contains("展開詳細技術檢查證據"), "Collapsed technical evidence drawer missing");
    Assert(razor.Contains("依最新 AI 分析重新組裝完整初稿（不重跑 AI）"), "One-click C# rebuild draft button missing");
    Assert(razor.Contains("data-ai-submit="), "Auto-run loading attribute on Step 3 next button missing");

    var prep = File.ReadAllText(Path.Combine(root, "src", "Modules", "Design", "Application", "DesignPreparation.cs"));
    Assert(prep.Contains("string.Equals(x.ChangeReason,m.ChangeReason,StringComparison.Ordinal)"), "Proposal matching must include ChangeReason");
    Assert(prep.Contains("ReconcileAdoptedAndPriorProposals"), "Generic dependency reconciliation missing");
    Assert(prep.Contains("!saved.AiAnalysisCurrent"), "Legacy regex questions must be suppressed when AI analysis is current");
    var cons = File.ReadAllText(Path.Combine(root, "src", "Adapters", "Abstractions", "DesignContractConsistency.cs"));
    Assert(!prep.Contains('\u0008'), "DesignPreparation.cs must not contain literal 0x08 backspace char");
    Assert(!cons.Contains('\u0008'), "DesignContractConsistency.cs must not contain literal 0x08 backspace char");
    Assert(prep.Contains(@"@""\b(I[A-Z][A-Za-z0-9_]{2,})\b"""), "DesignPreparation.cs must use valid regex word boundaries");
    Assert(cons.Contains(@"@""\b(I[A-Z][A-Za-z0-9_]{2,})\b"""), "DesignContractConsistency.cs must use valid regex word boundaries");
    var sampleCr = "角色：Orchestrator｜相依關係：IDeviceControlPort, IRecordStoragePort, ILogger｜共用介面：IWorkflowRunner";
    var depMatch = System.Text.RegularExpressions.Regex.Match(sampleCr, @"相依關係[：:]([^｜

]+)");
    Assert(depMatch.Success, "Dependency regex failed to match ChangeReason");
    var depTokens = System.Text.RegularExpressions.Regex.Matches(depMatch.Groups[1].Value, @"\b(I[A-Z][A-Za-z0-9_]{2,})\b").Select(m => m.Groups[1].Value).ToArray();
    Assert(depTokens.Contains("IDeviceControlPort") && depTokens.Contains("IRecordStoragePort"), "Regex word boundary failed to extract declared interface deps");
    var shMatch = System.Text.RegularExpressions.Regex.Match(sampleCr, @"共用介面[：:]([^｜

]+)");
    Assert(shMatch.Success && System.Text.RegularExpressions.Regex.Matches(shMatch.Groups[1].Value, @"\b(I[A-Z][A-Za-z0-9_]{2,})\b").Any(m => m.Groups[1].Value == "IWorkflowRunner"), "Shared interface regex failed");
}));


// -------------------------------------------------------------------------
// Non-Coder UX Simplification & 14-Section AI-Ready Development Specification
// -------------------------------------------------------------------------
checks.Add(("Non-Coder UX 1: Evidence-backed module handoff matches specific successor and rejects blind consolidation", async () => {
    await Task.Yield();
    var active = new[]
    {
        new DesignContractConsistencyValidator.ModuleHandoffCandidate("TestFlowOrchestrator", "RunSuiteAsync(Plan)", "角色：Orchestrator｜相依關係：ITurntablePort, INetworkToolPort, IReportExporter"),
        new DesignContractConsistencyValidator.ModuleHandoffCandidate("TurntableAdapter", "SetAngleAsync(int deg)", "角色：Adapter｜共用介面：ITurntablePort｜控制角度旋轉"),
        new DesignContractConsistencyValidator.ModuleHandoffCandidate("NetworkToolAdapter", "RunIperf3Async(); RunChariotAsync(); RunPingAsync()", "角色：Adapter｜共用介面：INetworkToolPort｜網路吞吐與延遲量測"),
        new DesignContractConsistencyValidator.ModuleHandoffCandidate("ExcelReportExporter", "ExportSummaryWorkbook(Results)", "角色：Exporter｜共用介面：IReportExporter｜產出報表"),
        new DesignContractConsistencyValidator.ModuleHandoffCandidate("ConfigValidator", "ValidateTestPlan(Plan)", "角色：Validator｜參數驗證")
    };

    var priorNet = new DesignContractConsistencyValidator.ModuleHandoffCandidate("LegacyIperfChariotRunner", "RunIperf3Async(); RunChariotAsync()", "共用介面：INetworkToolPort｜舊版網路量測");
    var netMatch = DesignContractConsistencyValidator.MatchEvidenceBackedSuccessors(priorNet, active);
    Assert(netMatch.HasEvidence, "Prior network runner must match with concrete interface/method evidence");
    Assert(netMatch.TargetModuleNames.Length == 1 && netMatch.TargetModuleNames[0] == "NetworkToolAdapter", $"Expected exact NetworkToolAdapter, got: {string.Join(",", netMatch.TargetModuleNames)}");

    var priorAngle = new DesignContractConsistencyValidator.ModuleHandoffCandidate("OldTurntableDriver", "SetAngleAsync(int deg)", "共用介面：ITurntablePort");
    var angleMatch = DesignContractConsistencyValidator.MatchEvidenceBackedSuccessors(priorAngle, active);
    Assert(angleMatch.HasEvidence && angleMatch.TargetModuleNames.SequenceEqual(["TurntableAdapter"]), "Prior turntable driver must map specifically to TurntableAdapter");

    var priorOrphan = new DesignContractConsistencyValidator.ModuleHandoffCandidate("ThermalChamberCalibrator", "CalibrateTemperatureAsync(double c)", "溫箱校正");
    var orphanMatch = DesignContractConsistencyValidator.MatchEvidenceBackedSuccessors(priorOrphan, active);
    Assert(!orphanMatch.HasEvidence && orphanMatch.TargetModuleNames.Length == 0, "Unrelated prior module must NOT be blindly marked Consolidated");
}));

checks.Add(("Non-Coder UX 2: Modularity validator flags over-consolidated external tools, direct Orchestrator tool coupling, and unrequested scope creep", async () => {
    await Task.Yield();
    var badBp = new AiDesignBlueprint(
        "自動化網路與設備量測工具",
        "工程師設定測試參數並產出報表",
        new AiFlowchartAnalysis(false, "NotApplicable", [], [], [], [], [], [], [], []),
        "載入設定 -> 執行測試 -> 產出報告",
        "編排模組協調量測工具",
        [
            new AiSuggestedModule("MainOrchestrator", "主流程編排", "RunAllAsync(Chariot, Iperf3)", "Iperf3, Chariot", "編排", "無", "Internal") { ModuleRole = "Orchestrator" },
            new AiSuggestedModule("AllInOneNetAdapter", "整合 Chariot、Iperf3 與 Ping 連線管理", "RunChariot(); RunIperf3(); RunPing()", "無", "一次包辦", "無", "Internal") { ModuleRole = "Adapter", ExternalTechnology = "Chariot / Iperf3 / Ping" },
            new AiSuggestedModule("HistoryDatabaseRepository", "資料庫歷史查詢與權限管理", "QueryHistory()", "無", "預留", "無", "SharedCandidate") { ModuleRole = "Repository" },
            new AiSuggestedModule("UserAuthPermissionManager", "帳號與權限管理", "CheckPermission()", "無", "預留", "無", "Internal") { ModuleRole = "Auth" }
        ],
        "無重用",
        "基本驗證",
        ["建立模組"],
        ["執行測試"],
        []) {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "網路量測", "需求", true, "Config -> Csv", "Chariot, Iperf3, Ping", "重試", "產出結果", false)]
    };
    var findings = DesignContractConsistencyValidator.Validate(badBp, requirementText: "單機 CLI 工具，無資料庫、無權限、無帳號、無狀態機，依序執行 Chariot、Iperf3 與 Ping 並輸出 CSV。");
    Assert(findings.Any(f => f.Category == "OrchestratorDirectExternalToolCoupling" && f.IsBlocking), "Orchestrator direct coupling to Iperf3/Chariot must be blocking");
    Assert(findings.Any(f => f.Category == "OverConsolidatedExternalBoundary"), "Bundling Chariot/Iperf3/Ping into one adapter without independent tool adapters must be flagged");
    Assert(findings.Count(f => f.Category == "UnrequestedScopeCreep") >= 2, "Unrequested DB/history and Auth modules must be flagged as scope creep");
}));

checks.Add(("Non-Coder UX 3: Scope recommendation cleanly separates final delivery, dev mock testing, and live integration status", async () => {
    await Task.Yield();
    var extBp = new AiDesignBlueprint(
        "無線吞吐自動化測試系統",
        "工程師操作角度與吞吐測試",
        new AiFlowchartAnalysis(false, "NotApplicable", [], [], [], [], [], [], [], []),
        "設定 -> 測試 -> 匯出",
        "核心編排透過介面隔離設備",
        [new AiSuggestedModule("TestOrchestrator", "主流程編排", "RunAsync()", "ITurntablePort, IToolPort", "編排", "無", "Internal") { ModuleRole = "Orchestrator" }],
        "無",
        "基本驗證",
        ["建立主流程"],
        ["產出報表"],
        []) {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "外部設備控制", "需求", true, "Angle -> Ok", "Turntable", "重試", "到位", false)],
        SharedInterfaces = [new AiSharedInterfaceContract("ITurntablePort", "轉台控制", "MoveTo(angle)", ["TurntableAdapter"], "可替換廠牌", ["轉台序列埠指令格式待取得"])]
    };
    var rec = DesignMaturityGateEvaluator.BuildRecommendedDesignScope("系統需控制外部轉台設備並執行自動化網路測試。", extBp, null);
    Assert(!string.IsNullOrWhiteSpace(rec.FinalDeliveryScope) && rec.FinalDeliveryScope.Contains("不因開發期模擬驗證而被移除"), "FinalDeliveryScope must state mock testing does not remove real integration");
    Assert(!string.IsNullOrWhiteSpace(rec.DevTestingApproach) && rec.DevTestingApproach.Contains("不等於最終不需真實整合"), "DevTestingApproach must distinguish mock testing from final delivery");
    Assert(!string.IsNullOrWhiteSpace(rec.LiveIntegrationStatus) && rec.LiveIntegrationStatus.Contains("整合待完成") && rec.LiveIntegrationStatus.Contains("轉台序列埠指令格式待取得"), "LiveIntegrationStatus must disclose pending specs");
}));

checks.Add(("Non-Coder UX 4/5: AiReadySpecBuilder produces 14-section AI-Ready MD, excludes unconfirmed answers from confirmed decisions, and preserves engineer edits", async () => {
    await Task.Yield();
    var bp = new AiDesignBlueprint(
        "自動化量測與報表系統",
        "非程式背景測試工程師透過畫面設定量測角度與工具參數並一鍵執行",
        new AiFlowchartAnalysis(true, "Analyzed", ["開始", "參數驗證", "轉台定位", "工具量測", "輸出報表"], ["1. 驗證設定", "2. 控制轉台", "3. 依序執行量測工具", "4. 匯出報表"], ["量測失敗時重試或略過"], ["輸入：JSON 設定檔；輸出：CSV 報表"], ["轉台設備、網路量測工具"], ["逾時中止"], ["合併重複輸入欄位"], []) { RecoveryAndLoopPaths = ["單點失敗重試 2 次後記錄異常並繼續下個角度"] },
        "單一畫面設定參數後一鍵啟動批次測試並即時顯示進度",
        "分層架構：核心編排層透過抽象介面與獨立工具 Adapter 解耦",
        [
            new AiSuggestedModule("MeasurementOrchestrator", "核心批次測試編排", "RunBatchAsync(Plan) -> BatchReport", "ITurntablePort, IThroughputToolPort, IReportExporter", "單一編排職責", "無", "Internal") { ModuleRole = "Orchestrator", CoveredCapabilities = ["cap_01"] },
            new AiSuggestedModule("TurntableAdapter", "轉台角度控制實作", "MoveToAngleAsync(int) -> bool", "無", "獨立硬體變更邊界", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "ITurntablePort", Replaceability = "可替換不同廠牌轉台", CoveredCapabilities = ["cap_02"] },
            new AiSuggestedModule("Iperf3ToolAdapter", "Iperf3 獨立量測實作", "RunIperf3Async(Args) -> Metric", "無", "獨立工具變更邊界", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "IThroughputToolPort", Replaceability = "與 Chariot/Ping 各自獨立變更", CoveredCapabilities = ["cap_03"] }
        ],
        "各外部工具獨立實作以保留變更邊界",
        "驗證輸入參數範圍，外部工具逾時須安全中止並保留已量測紀錄",
        ["建立共用介面與資料模型", "實作核心編排模組", "實作各獨立工具 Adapter 與模擬測試替身", "建立操作介面與整合測試"],
        ["正常批次完成並輸出 CSV", "工具逾時時記錄錯誤碼並安全回復"],
        ["實機轉台序列埠協定尚未提供"]) {
        ClarifyingQuestions = [
            new AiClarifyingQuestion("q1", "單一角度重試失敗後是否繼續下一個角度？", "影響批次失敗處理策略", "流程圖重試分支") { AiSuggestedOption = "記錄失敗並繼續下個角度", BlocksConfirmation = true },
            new AiClarifyingQuestion("q2", "報表檔案命名格式？", "影響輸出檔名規則", "需求第 4 段") { AiSuggestedOption = "專案_日期時間.csv", BlocksConfirmation = false }
        ],
        RequiredCapabilities = [
            new AiRequiredCapability("cap_01", "批次流程編排", "需求第 1 段", true, "Plan -> Report", "無", "記錄異常", "完整執行所有角度", false),
            new AiRequiredCapability("cap_02", "轉台角度控制", "需求第 2 段", true, "Angle -> Ack", "Turntable", "逾時重試", "定位至指定角度", false),
            new AiRequiredCapability("cap_03", "Iperf3 吞吐量測", "需求第 3 段", true, "Args -> Metric", "Iperf3", "失敗記錄錯誤碼", "取得吞吐數據", false)
        ],
        CapabilityMappings = [
            new AiCapabilityModuleMapping("cap_01", "批次流程編排", "MeasurementOrchestrator", [], "RunBatchAsync", "正常批次測試", "Covered"),
            new AiCapabilityModuleMapping("cap_02", "轉台角度控制", "TurntableAdapter", [], "MoveToAngleAsync", "定位測試", "Covered"),
            new AiCapabilityModuleMapping("cap_03", "Iperf3 吞吐量測", "Iperf3ToolAdapter", [], "RunIperf3Async", "量測測試", "Covered")
        ],
        SharedInterfaces = [
            new AiSharedInterfaceContract("ITurntablePort", "轉台控制抽象", "MoveToAngleAsync(int)", ["TurntableAdapter"], "可替換廠牌", ["轉台實體通訊協定待補齊"]),
            new AiSharedInterfaceContract("IThroughputToolPort", "網路量測工具抽象", "ExecuteMetricAsync(ToolSpec)", ["Iperf3ToolAdapter"], "Chariot/Iperf3/Ping 各自獨立 Adapter", [])
        ],
        CoreDataModels = [new AiDataModelSpec("MeasurementResult", "Angle: int, Tool: string, ThroughputMbps: double, Status: string", "無", "Angle 0..360")],
        OperationContracts = [
            new AiOperationContract("op_01", "MeasurementOrchestrator", "RunBatchAsync", "Operator", [new AiParameterSpec("plan", "TestPlan", true)], "BatchReport", ["TOOL_TIMEOUT"], "None", true, "需求第 1 段", ["cap_01"]),
            new AiOperationContract("op_02", "TurntableAdapter", "MoveToAngleAsync", "Operator", [new AiParameterSpec("angle", "int", true)], "bool", ["TOOL_TIMEOUT"], "None", true, "需求第 2 段", ["cap_02"])
        ],
        ErrorCodeCatalog = [new AiErrorCodeSpec("TOOL_TIMEOUT", "外部量測工具逾時", "ExternalTimeout", true, "中止程序、記錄失敗並依策略決定是否繼續", "需求第 3 段")],
        AcceptanceAssertions = [new AiAcceptanceAssertionSpec("ac_01", "cap_01", "設定檔合法且模擬設備就緒", "執行 RunBatchAsync", "依序完成所有角度並輸出 CSV", "", "需求第 1 段")]
    };
    var aiRep = new AiAnalysisReport("ai-analysis-report/1.0", "digest-ux", "DGX-Ollama", "qwen3.8:27b", AiAnalysisTask.Design, DateTimeOffset.UtcNow, []) { DesignBlueprint = bp };
    var adopted = new[]
    {
        new AdoptedModuleSpec("MeasurementOrchestrator", "本案專用（Internal）", "RunBatchAsync(Plan)", "編排", "無", "單一編排職責"),
        new AdoptedModuleSpec("TurntableAdapter", "本案專用（Internal）", "MoveToAngleAsync(int)", "轉台控制", "無", "獨立硬體邊界"),
        new AdoptedModuleSpec("Iperf3ToolAdapter", "本案專用（Internal）", "RunIperf3Async(Args)", "Iperf3 實作", "無", "獨立工具邊界")
    };
    var qaList = new[]
    {
        new ConfirmedQaEntry("ai:q1", "單一角度重試失敗後是否繼續下一個角度？", "尚未確認", "流程圖重試分支", true),
        new ConfirmedQaEntry("ai:q2", "報表檔案命名格式？", "專案_日期時間.csv", "需求第 4 段", false)
    };
    var md = AiReadySpecBuilder.Build(new AiReadySpecInput(
        ProjectName: "AutoMeasureLab",
        VersionNumber: 2,
        BaselineKind: "EngineerConfirmedDEV",
        VersionId: Guid.NewGuid().ToString(),
        BaselineId: Guid.NewGuid().ToString(),
        DesignDigest: new string('b', 64),
        ConfirmedBy: "engineer@dev",
        ConfirmedAt: "2026-12-14T03:00:00Z",
        RawRequirement: "自動化控制轉台與執行 Iperf3 量測並產出 CSV 報表。",
        EngineerDesignText: "【工程師人工備註】請確保 CSV 使用 UTF-8 BOM 方便 Excel 直接開啟。",
        ConfirmedDesignScope: DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals,
        ScopeConfirmedAt: DateTimeOffset.UtcNow,
        BoundAiReport: aiRep,
        AiArtifactDigest: new string('c', 64),
        AiWasStale: false,
        BoundQgReport: null,
        QgArtifactDigest: null,
        QgDecisionNote: null,
        AdoptedModules: adopted,
        Answers: qaList,
        PendingItems: [],
        SourceDocuments: [new SourceDocumentSpec("flow.png", 1, "ReadSuccess", "DGX-Vision", "1.0", new string('d', 64), "", false)]));

    foreach (var h in new[] {
        "## 1. AI 開發任務與專案目標", "## 2. 已確認功能需求", "## 3. 完整操作流程及條件分支",
        "## 4. 系統架構與模組設計", "## 5. 模組職責、依賴及變更邊界", "## 6. 介面、方法、輸入輸出及錯誤契約",
        "## 7. 資料與輸出格式", "## 8. 使用者操作介面需求", "## 9. 外部設備及系統整合",
        "## 10. 例外處理與安全限制", "## 11. 開發順序", "## 12. 測試案例及驗收標準",
        "## 13. 尚待確認的需求與整合阻擋", "## 14. AI 必須交付的程式碼、測試及文件"
    })
        Assert(md.Contains(h), $"Missing 14-section heading: {h}");

    Assert(md.Contains("受限開發規格／草稿"), "Spec with unresolved blocking question & external spec gap must be marked Restricted/Draft");
    Assert(md.Contains("Codex／Claude Code／Gemini CLI"), "Executable AI developer prompt header missing");
    Assert(md.Contains("【工程師人工備註】請確保 CSV 使用 UTF-8 BOM"), "Manual engineer edit must be preserved in final MD");
    Assert(md.Contains("已完整承接（Covered）"), "Covered capability status missing in Section 2 table");
    var sec2Idx = md.IndexOf("## 2. 已確認功能需求", StringComparison.Ordinal);
    var sec3Idx = md.IndexOf("## 3. 完整操作流程及條件分支", StringComparison.Ordinal);
    var sec2 = md[sec2Idx..sec3Idx];
    Assert(sec2.Contains("專案_日期時間.csv"), "Confirmed answer q2 must appear in Section 2");
    Assert(!sec2.Contains("尚未確認"), "Uncertain answer q1 must NOT appear as confirmed decision in Section 2");
    var sec13Idx = md.IndexOf("## 13. 尚待確認的需求與整合阻擋", StringComparison.Ordinal);
    var sec13 = md[sec13Idx..];
    Assert(sec13.Contains("單一角度重試失敗後是否繼續下一個角度？") && sec13.Contains("轉台實體通訊協定待補齊"), "Unconfirmed question and external spec gap must appear in Section 13");
}));

checks.Add(("Non-Coder UX 6: Host UI removes historical module checkboxes, surfaces direct capability matrix, and unifies download/copy/review baseline", async () => {
    await Task.Yield();
    var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    var razor = File.ReadAllText(Path.Combine(root, "src", "AI.SQG.Host", "Components", "GuidedDesign.razor"));
    Assert(!razor.Contains("歷史已被其他模組承接／取代之模組"), "Historical superseded module drawer & checkboxes must be removed from primary UI");
    Assert(razor.Contains("id=\"capability-handoff-matrix\""), "Direct capability handoff matrix missing");
    Assert(razor.Contains("① 最終功能交付範圍") && razor.Contains("② 開發期間的模擬測試方式") && razor.Contains("③ 真實外部設備／系統整合狀態"), "3-dimension plain-Chinese scope UI missing");
    Assert(razor.Contains("MarkdownPreviewRenderer.ToHtml"), "Markdown rendered preview missing");
    Assert(razor.Contains("data-copy-target=\"#confirmed-spec-raw\""), "Copy full AI prompt button missing on confirmed spec");
    Assert(razor.Contains("Work.DesignDocument(View.Project, View.Intake)"), "Confirmed view must read exact same baseline as download & code review");
    Assert(razor.Contains("value=\"answer-pending\""), "Direct Step 3 pending answer save without re-running AI missing");

    var prep = File.ReadAllText(Path.Combine(root, "src", "Modules", "Design", "Application", "DesignPreparation.cs"));
    Assert(!prep.Contains(".Take(4)"), "Blind .Take(4) historical consolidation bug must not exist");
    Assert(prep.Contains("MatchEvidenceBackedSuccessors"), "Evidence-backed successor matcher must be used");
}));


// -------------------------------------------------------------------------
// AI-Ready MD Quality & Contract Consistency Fixes (5 Defects)
// -------------------------------------------------------------------------
checks.Add(("MD Quality 1/2: Composite capability sub-items & ANY dangling I* interface (e.g. IReportExporter) are strictly blocked", async () => {
    await Task.Yield();
    var bpMissingSubAndIf = new AiDesignBlueprint(
        "自動化多角度量測系統",
        "工程師設定角度與工具並輸出報表",
        new AiFlowchartAnalysis(false, "NotApplicable", [], [], [], [], [], [], [], []),
        "參數 -> 轉台 -> 量測 -> 報表",
        "核心編排透過介面隔離設備與報表匯出",
        [
            new AiSuggestedModule("MeasurementOrchestrator", "主流程編排", "RunBatchAsync(Plan)", "ITurntablePort, INetworkToolPort, IReportExporter", "編排", "無", "Internal") { ModuleRole = "Orchestrator", CoveredCapabilities = ["cap_01"] },
            new AiSuggestedModule("TurntableAdapter", "轉台控制", "MoveToAngleAsync(int)", "無", "獨立硬體邊界", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "ITurntablePort", CoveredCapabilities = ["cap_02"] },
            new AiSuggestedModule("Iperf3ToolAdapter", "Iperf3 量測", "RunIperf3Async()", "無", "獨立工具邊界", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "INetworkToolPort", CoveredCapabilities = ["cap_03"] }
        ],
        "獨立變更邊界",
        "參數檢查與錯誤處理",
        ["建立模組"],
        ["執行測試"],
        []) {
        RequiredCapabilities = [
            new AiRequiredCapability("cap_01", "批次流程編排", "需求第 1 段", true, "Plan -> Report", "無", "記錄異常", "完整跑完", false),
            new AiRequiredCapability("cap_02", "轉台角度控制", "需求第 2 段", true, "Angle -> Ack", "Turntable", "重試", "定位到位", false),
            new AiRequiredCapability("cap_03", "獨立網路工具量測（Chariot／Iperf3／Ping）", "需求第 3 段", true, "Args -> Metric", "Chariot, Iperf3, Ping", "逾時中止", "取得數據", false)
        ],
        CapabilityMappings = [
            new AiCapabilityModuleMapping("cap_01", "批次流程編排", "MeasurementOrchestrator", [], "RunBatchAsync", "批次測試", "Covered"),
            new AiCapabilityModuleMapping("cap_02", "轉台角度控制", "TurntableAdapter", [], "MoveToAngleAsync", "定位測試", "Covered"),
            new AiCapabilityModuleMapping("cap_03", "獨立網路工具量測（Chariot／Iperf3／Ping）", "Iperf3ToolAdapter", [], "RunIperf3Async", "量測測試", "Covered")
        ],
        SharedInterfaces = [
            new AiSharedInterfaceContract("ITurntablePort", "轉台抽象", "MoveToAngleAsync(int)", ["TurntableAdapter"], "可替換廠牌", []),
            new AiSharedInterfaceContract("INetworkToolPort", "網路工具抽象", "RunAsync(Req)", ["Iperf3ToolAdapter"], "獨立實作", [])
        ]
    };

    // Validator MUST catch BOTH dangling IReportExporter (non-*Port/*Adapter) AND incomplete composite cap_03 (missing Chariot, Ping)
    var valFindings = DesignContractConsistencyValidator.Validate(bpMissingSubAndIf, requirementText: "控制轉台並依序執行 Chariot、Iperf3 與 Ping 並輸出報表。");
    Assert(valFindings.Any(f => f.Category == "MissingInterfaceImplementer" && f.IsBlocking && f.Location.Contains("IReportExporter")), "Dangling IReportExporter MUST be flagged as blocking MissingInterfaceImplementer");
    Assert(valFindings.Any(f => f.Category == "IncompleteCompositeCapabilityCoverage" && f.IsBlocking && f.Description.Contains("Chariot") && f.Description.Contains("Ping")), "Composite cap_03 missing Chariot & Ping MUST be flagged as blocking");

    // AiReadySpecBuilder MUST surface BOTH blockers in MD Sections 2, 6, 13 (never claiming cap_03 is Covered!)
    var aiRep = new AiAnalysisReport("ai-analysis-report/1.0", "d1", "DGX-Ollama", "qwen3.8:27b", AiAnalysisTask.Design, DateTimeOffset.UtcNow, []) { DesignBlueprint = bpMissingSubAndIf };
    var adopted = bpMissingSubAndIf.SuggestedModules.Select(m => new AdoptedModuleSpec(m.Name, "本案專用（Internal）", m.InterfaceContract, m.Dependencies, m.ReuseAssessment, m.SplitRationale)).ToArray();
    var mdBroken = AiReadySpecBuilder.Build(new AiReadySpecInput(
        "ClosureTest", 1, "DraftPreview", null, null, null, null, null,
        "控制轉台並依序執行 Chariot、Iperf3 與 Ping 並輸出報表。", null,
        DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, null,
        aiRep, null, false, null, null, null, adopted, [], [], []));
    Assert(mdBroken.Contains("未完整承接（缺少子項目：Chariot、Ping，阻擋）"), "Section 2 must show missing composite sub-items Chariot & Ping");
    Assert(mdBroken.Contains("| `IReportExporter` |") && mdBroken.Contains("缺實作者（阻擋）"), "Section 6 closure table must block missing IReportExporter implementer");
    Assert(mdBroken.Contains("[介面依賴閉環阻擋｜`IReportExporter`]"), "Section 13 must list IReportExporter closure blocker");
    Assert(mdBroken.Contains("[功能承接缺口／阻擋｜`cap_03`]"), "Section 13 must list cap_03 composite gap blocker");
}));

checks.Add(("MD Quality 3/4/5: Sections 5/6/12 completeness, 6 acceptance dimensions, zero duplicate Q&A, and zero draft contradictions", async () => {
    await Task.Yield();
    var bp = new AiDesignBlueprint(
        "完整契約範例系統",
        "非程式工程師透過畫面執行多工具量測並匯出報表",
        new AiFlowchartAnalysis(true, "Analyzed", ["開始", "驗證", "量測", "匯出"], ["1. 驗證", "2. 量測", "3. 匯出"], ["單一工具失敗時依策略續跑或中止"], ["輸入：JSON；輸出：CSV"], ["Chariot、Iperf3、Ping"], ["外部工具逾時中止"], ["單一畫面一鍵執行"], []) { RecoveryAndLoopPaths = ["失敗重試 2 次"] },
        "單一畫面集中設定參數並一鍵執行",
        "核心編排透過抽象介面呼叫獨立工具 Adapter 與報表匯出器",
        [
            new AiSuggestedModule("MeasurementOrchestrator", "批次流程編排", "RunBatchAsync(TestPlan)", "INetworkToolPort, IReportExporter", "單一編排職責", "無", "Internal") { ModuleRole = "Orchestrator", CoveredCapabilities = ["cap_01"] },
            new AiSuggestedModule("ChariotToolAdapter", "Chariot 獨立量測實作", "RunAsync(ToolRequest)", "無", "獨立變更邊界", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "INetworkToolPort", Replaceability = "與 Iperf3/Ping 獨立", CoveredCapabilities = ["cap_02"] },
            new AiSuggestedModule("Iperf3ToolAdapter", "Iperf3 獨立量測實作", "RunAsync(ToolRequest)", "無", "獨立變更邊界", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "INetworkToolPort", Replaceability = "與 Chariot/Ping 獨立", CoveredCapabilities = ["cap_02"] },
            new AiSuggestedModule("PingToolAdapter", "Ping 獨立連線檢測實作", "RunAsync(ToolRequest)", "無", "獨立變更邊界", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "INetworkToolPort", Replaceability = "與 Chariot/Iperf3 獨立", CoveredCapabilities = ["cap_02"] },
            new AiSuggestedModule("CsvReportExporter", "CSV 報表匯出實作", "ExportCsvAsync(BatchReport)", "無", "獨立輸出邊界", "無", "Internal") { ModuleRole = "Exporter", SharedInterface = "IReportExporter", Replaceability = "可替換 Excel 匯出器", CoveredCapabilities = ["cap_03"] }
        ],
        "各外部工具各自獨立實作",
        "參數驗證與程序逾時安全終止",
        ["建立共用介面", "實作核心編排", "實作獨立工具 Adapter 與報表匯出器", "完成驗收測試"],
        ["模擬全流程測試通過"],
        []) {
        ClarifyingQuestions = [
            new AiClarifyingQuestion("q1", "失敗重試後是否繼續下個項目？", "影響異常流程", "重試分支") { AiSuggestedOption = "記錄失敗並繼續", BlocksConfirmation = true },
            new AiClarifyingQuestion("q2", "報表檔名格式？", "統一輸出命名", "需求第 4 段") { AiSuggestedOption = "專案_時間.csv", BlocksConfirmation = false }
        ],
        RequiredCapabilities = [
            new AiRequiredCapability("cap_01", "批次流程編排", "需求第 1 段", true, "TestPlan -> BatchReport", "無", "記錄異常", "完整跑完", false),
            new AiRequiredCapability("cap_02", "獨立網路工具量測（Chariot／Iperf3／Ping）", "需求第 2 段", true, "ToolRequest -> ToolMetric", "Chariot, Iperf3, Ping", "逾時重試 2 次", "三工具皆產出指標", false),
            new AiRequiredCapability("cap_03", "CSV 報表匯出", "需求第 3 段", true, "BatchReport -> CsvFile", "無", "寫檔失敗回報錯誤", "產出 UTF-8 BOM CSV", false)
        ],
        CapabilityMappings = [
            new AiCapabilityModuleMapping("cap_01", "批次流程編排", "MeasurementOrchestrator", [], "RunBatchAsync", "批次測試", "Covered"),
            new AiCapabilityModuleMapping("cap_02", "獨立網路工具量測（Chariot／Iperf3／Ping）", "Iperf3ToolAdapter", ["ChariotToolAdapter", "PingToolAdapter"], "RunAsync", "三工具測試", "Covered"),
            new AiCapabilityModuleMapping("cap_03", "CSV 報表匯出", "CsvReportExporter", [], "ExportCsvAsync", "CSV 測試", "Covered")
        ],
        SharedInterfaces = [
            new AiSharedInterfaceContract("INetworkToolPort", "網路量測抽象", "RunAsync(ToolRequest) -> ToolMetric", ["ChariotToolAdapter", "Iperf3ToolAdapter", "PingToolAdapter"], "三工具各自獨立實作", []),
            new AiSharedInterfaceContract("IReportExporter", "報表匯出抽象", "ExportCsvAsync(BatchReport) -> string", ["CsvReportExporter"], "可替換其他報表格式", [])
        ],
        CoreDataModels = [new AiDataModelSpec("ToolMetric", "ToolName: string, ThroughputMbps: double", "無", "ThroughputMbps >= 0")],
        OperationContracts = [
            new AiOperationContract("op_01", "MeasurementOrchestrator", "RunBatchAsync", "Operator", [new AiParameterSpec("plan", "TestPlan", true)], "BatchReport", ["TOOL_TIMEOUT"], "None", true, "需求第 1 段", ["cap_01"]),
            new AiOperationContract("op_02", "CsvReportExporter", "ExportCsvAsync", "Operator", [new AiParameterSpec("report", "BatchReport", true)], "string", [], "None", true, "需求第 3 段", ["cap_03"])
        ],
        ErrorCodeCatalog = [new AiErrorCodeSpec("TOOL_TIMEOUT", "外部工具逾時", "ExternalTimeout", true, "終止外部程序並記錄失敗", "需求第 2 段")],
        AcceptanceAssertions = [
            new AiAcceptanceAssertionSpec("ac_01", "cap_01", "設定合法且模擬替身就緒", "執行 RunBatchAsync", "產出完整 BatchReport", "", "需求第 1 段")
        ]
    };

    var aiRep = new AiAnalysisReport("ai-analysis-report/1.0", "d2", "DGX-Ollama", "qwen3.8:27b", AiAnalysisTask.Design, DateTimeOffset.UtcNow, []) { DesignBlueprint = bp };
    var adopted = bp.SuggestedModules.Select(m => new AdoptedModuleSpec(m.Name, "本案專用（Internal）", m.InterfaceContract, m.Dependencies, m.ReuseAssessment, m.SplitRationale)).ToArray();
    var qas = new[] {
        new ConfirmedQaEntry("ai:q1", "失敗重試後是否繼續下個項目？", "尚未確認", "重試分支", true),
        new ConfirmedQaEntry("ai:q2", "報表檔名格式？", "專案_時間.csv", "需求第 4 段", false)
    };
    var md = AiReadySpecBuilder.Build(new AiReadySpecInput(
        "CompleteSample", 3, "EngineerConfirmedDEV",
        Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), new string('e', 64),
        "eng@test", "2026-12-14T03:40:00Z",
        "執行 Chariot、Iperf3 與 Ping 並匯出 CSV 報表。",
        "【人工備註】CSV 採用 UTF-8 BOM。",
        DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, DateTimeOffset.UtcNow,
        aiRep, new string('f', 64), false, null, null, null, adopted, qas,
        ["失敗重試後是否繼續下個項目？（待決定）"],
        [new SourceDocumentSpec("flow.png", 1, "ReadSuccess", "DGX-Vision", "1.0", new string('9', 64), "", false)]));

    // 1. Composite cap_02 lists ALL THREE adapters and is Covered
    Assert(md.Contains("`ChariotToolAdapter`、`Iperf3ToolAdapter`、`PingToolAdapter`"), "Section 2 must list all 3 adopted adapters for composite cap_02");
    // 2. Both INetworkToolPort & IReportExporter closed in Section 6 table
    Assert(md.Contains("| `INetworkToolPort` |") && md.Contains("| `IReportExporter` |") && !md.Contains("缺實作者（阻擋）"), "Closed interfaces must show 已閉環");
    // 3. Section 5 has all 7 structured fields per adopted module
    foreach (var label in new[] { "模組目的及職責", "負責的必要功能", "方法及操作契約", "輸入、輸出及資料格式", "依賴介面", "錯誤處理", "可替換及獨立變更邊界" })
        Assert(md.Contains(label), $"Section 5 missing structured field: {label}");
    // 4. Section 12 has coverage matrix, all 6 dimensions, and explicitly flags cap_02/cap_03 missing assertions
    foreach (var dim in new[] { "① 正常流程", "② 條件分支", "③ 例外及失敗流程", "④ 重試及逾時", "⑤ 輸出資料驗證", "⑥ 模組隔離及可替換性" })
        Assert(md.Contains(dim), $"Section 12 missing verification dimension: {dim}");
    Assert(md.Contains("驗收案例待補齊缺口") && md.Contains("`cap_02`") && md.Contains("`cap_03`"), "Uncovered capabilities cap_02/cap_03 must be disclosed in Section 12 gap list");
    // 5. Section 13 strictly deduplicates q1 (must appear EXACTLY ONCE!) and has zero contradiction with banner
    var sec13 = md[md.IndexOf("## 13. 尚待確認的需求與整合阻擋", StringComparison.Ordinal)..md.IndexOf("## 14. AI 必須交付的程式碼、測試及文件", StringComparison.Ordinal)];
    var q1Occurrences = System.Text.RegularExpressions.Regex.Matches(sec13, "失敗重試後是否繼續下個項目？").Count;
    Assert(q1Occurrences == 1, $"Expected q1 to appear exactly ONCE in Section 13, got {q1Occurrences}");
    Assert(!sec13.Contains("報表檔名格式？"), "Confirmed q2 must NOT appear in Section 13");
    Assert(!md.Contains("已確認之開發規格書 v3"), "Restricted draft directive must NOT contradict banner by claiming confirmed spec");
    Assert(md.Contains("受限開發規格／草稿 v3"), "Restricted draft directive must align with restricted banner");
}));


checks.Add(("Human Acceptance Fix 1: Physical hardware endpoints are NOT false composite sub-capabilities, while missing op contracts block complete status", async () => {
    await Task.Yield();
    Assert(DesignContractConsistencyValidator.IsPhysicalHardwareOrEndpoint("Control PC"));
    Assert(DesignContractConsistencyValidator.IsPhysicalHardwareOrEndpoint("轉接器"));
    Assert(DesignContractConsistencyValidator.IsPhysicalHardwareOrEndpoint("DUT WIFI"));
    Assert(DesignContractConsistencyValidator.IsPhysicalHardwareOrEndpoint("STA PC"));
    Assert(!DesignContractConsistencyValidator.IsPhysicalHardwareOrEndpoint("IxChariot"));
    Assert(!DesignContractConsistencyValidator.IsPhysicalHardwareOrEndpoint("Iperf3"));
    Assert(!DesignContractConsistencyValidator.IsPhysicalHardwareOrEndpoint("Ping"));

    var capHw = new AiRequiredCapability("cap_hw", "環境初始化", "流程圖起點", true, "連線狀態", "DUT, Control PC, 轉接器", "提示重連", "連線成功", false);
    Assert(AiReadySpecBuilder.ExtractCompositeToolSubItems(capHw).Length == 0, "Physical endpoints must NOT become composite tool sub-items");

    var capTools = new AiRequiredCapability("cap_tools", "工具選擇", "流程圖分支", true, "工具 -> 流程", "IxChariot, Iperf3", "報錯", "啟動工具", false);
    var toolSubs = AiReadySpecBuilder.ExtractCompositeToolSubItems(capTools);
    Assert(toolSubs.Length == 2 && toolSubs.Contains("IxChariot") && toolSubs.Contains("Iperf3"));

    // Capability with responsible module but ZERO OperationContracts MUST NOT be labeled 已完整承接（Covered）
    var bpNoOp = new AiDesignBlueprint(
        "設備測試工具", "單機操作", new AiFlowchartAnalysis(false, "NotApplicable", [], [], [], [], [], [], [], []),
        "初始化並執行", "分層",
        [new AiSuggestedModule("DeviceAdapter", "控制設備", "Init()", "無", "單一職責", "無", "Internal") { ModuleRole = "ExternalAdapter", CoveredCapabilities = ["cap_hw"] }],
        "獨立", "無權限", ["實作"], ["驗證"], [])
    {
        RequiredCapabilities = [capHw],
        CapabilityMappings = [new AiCapabilityModuleMapping("cap_hw", "環境初始化", "DeviceAdapter", [], "Init", "連線成功", "Covered")],
        OperationContracts = []
    };
    var aiRep = new AiAnalysisReport("ai-analysis-report/1.0", "d-noop", "DGX", "qwen3.8:27b", AiAnalysisTask.Design, DateTimeOffset.UtcNow, []) { DesignBlueprint = bpNoOp };
    var mdNoOp = AiReadySpecBuilder.Build(new AiReadySpecInput(
        "NoOpCapTest", 1, "DraftPreview", null, null, null, null, null,
        "初始化設備連線。", null, DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, null,
        aiRep, null, false, null, null, null,
        [new AdoptedModuleSpec("DeviceAdapter", "本案專用（Internal）", "Init()", "控制設備", "無", "單一職責")], [], [], []));
    Assert(mdNoOp.Contains("已有負責模組"), "Section 2 must show module assignment status");
    Assert(mdNoOp.Contains("缺少操作契約，不可標示已完整承接"), "Capability lacking OperationContract MUST NOT be marked Covered");
    Assert(!mdNoOp.Contains("設計規格已完整｜已完整承接（Covered）"), "Capability lacking OperationContract must not claim complete spec");
}));

checks.Add(("Human Acceptance Fix 2: Pure-technical architecture modules auto-resolved without burdening non-coder engineers", async () => {
    await Task.Yield();
    Assert(DesignContractConsistencyValidator.IsPureTechnicalArchitectureModule("SharedKernel"));
    Assert(DesignContractConsistencyValidator.IsPureTechnicalArchitectureModule("CommonDtos"));
    Assert(DesignContractConsistencyValidator.IsPureTechnicalArchitectureModule("BaseRepository"));
    Assert(!DesignContractConsistencyValidator.IsPureTechnicalArchitectureModule("ChariotAdapter"));
    Assert(!DesignContractConsistencyValidator.IsPureTechnicalArchitectureModule("ReportService"));

    var repoRoot = AppContext.BaseDirectory;
    while (!File.Exists(Path.Combine(repoRoot, "AI-SQG.sln")) && Directory.GetParent(repoRoot) is { } parent)
        repoRoot = parent.FullName;
    var prepSrc = File.ReadAllText(Path.Combine(repoRoot, "src/Modules/Design/Application/DesignPreparation.cs"));
    var uiSrc = File.ReadAllText(Path.Combine(repoRoot, "src/AI.SQG.Host/Components/GuidedDesign.razor"));
    Assert(prepSrc.Contains("IsPureTechnicalArchitectureModule") && prepSrc.Contains("AutoResolvedTechnical"), "DesignPreparation must auto-resolve pure technical modules");
    Assert(prepSrc.Contains("ComputeDerivedQuestionsAndPending"), "DesignPreparation must recompute derived questions/pending on both Read and Save");
    Assert(uiSrc.Contains("AI 技術設計尚未完成") && uiSrc.Contains("advanced-tech-architecture-drawer"), "GuidedDesign must label unresolved tech gaps clearly and collapse deep tech drawer");
}));

checks.Add(("Human Acceptance Fix 3/4: Generic deterministic remediation fixes all 10 observed defects cleanly without hardcoding", async () => {
    await Task.Yield();
    var rawReq = "使用多點位無線量測自動化工具：支援 Chariot 或 Iperf3 針對多點位與多角度進行 Ping 健檢、訊號掃描（RSSI）與吞吐量測試並匯出報告。";
    var rawBp = new AiDesignBlueprint(
        "建立自動化無線覆蓋量測流程，支援 Chariot 與 Iperf3，針對多點位與多角度進行 Ping、RSSI 掃描與吞吐量測試。",
        "量測工程師依序執行多點位與多角度量測。",
        new AiFlowchartAnalysis(true, "Analyzed",
            ["開始", "DUT LAN 與 Control PC 連接", "連接轉接", "選擇測試工具", "角度歸零檢查", "Ping 10S", "轉好角度等待 10s 讀取 RSSI", "吞吐量測試", "匯出報告"],
            ["初始化 -> 選擇工具 -> Ping -> 角度定位與 RSSI -> 吞吐量 -> 匯出"],
            ["角度連接為 0 (YES/NO)", "Ping 10S (YES/NO)", "選擇測試工具 (Chariot/Iperf3)"],
            ["輸入：角度與點位清單；輸出：量測報告"],
            ["DUT、STA PC、IxChariot、Iperf3"],
            ["Ping 失敗觸發恢復，失敗則鎖定會話"],
            [], []) { RecoveryAndLoopPaths = ["Point Ping Fail -> 檢查重連，失敗則鎖定會話"] },
        "自動化依序執行各階段量測",
        "編排層透過 Port 隔離硬體與工具 Adapter",
        [
            new AiSuggestedModule("TestOrchestrator", "協調環境初始化、工具配置、Ping、RSSI 及吞吐量測試。", "StartTestSession, ExecutePhase", "ITestExecutionPort, IToolAdapterPort, IDutControlPort, IReportService", "單一編排職責", "待查證", "Internal")
                { ModuleRole = "Orchestrator", SharedInterface = "ITestExecutionPort, IToolAdapterPort, IDutControlPort", CoveredCapabilities = ["環境連接與初始化", "測試工具選擇與配置", "多點位 Ping 健康檢查", "訊號掃描 (RSSI)", "吞吐量測試 (Chariot)", "吞吐量測試 (Iperf3)", "數據記錄與報告"] },
            new AiSuggestedModule("ChariotAdapter", "封裝 IxChariot API 執行吞吐量測試。", "RunThroughputTest, GetStatus", "IxChariot SDK", "獨立工具邊界", "待查證", "Internal")
                { ModuleRole = "ExternalAdapter", SharedInterface = "IToolAdapterPort", CoveredCapabilities = ["吞吐量測試 (Chariot)"] },
            new AiSuggestedModule("Iperf3Adapter", "封裝 Iperf3 CLI 執行 TRX 模擬吞吐量測試。", "RunThroughputTest, GetStatus", "Iperf3 Binary", "獨立工具邊界", "待查證", "Internal")
                { ModuleRole = "ExternalAdapter", SharedInterface = "IToolAdapterPort", CoveredCapabilities = ["吞吐量測試 (Iperf3)"] },
            new AiSuggestedModule("DutControlAdapter", "控制 DUT 與 STA PC 連接、Ping 與 RSSI 掃描。", "VerifyConnection, PingPoint, ScanRssi", "DUT API", "硬體控制邊界", "待查證", "Internal")
                { ModuleRole = "ExternalAdapter", SharedInterface = "IDutControlPort", CoveredCapabilities = ["環境連接與初始化", "多點位 Ping 健康檢查", "訊號掃描 (RSSI)"] },
            new AiSuggestedModule("ReportService", "聚合測試數據，生成結構化報告並持久化至資料庫。", "GenerateReport, SaveTestData", "Database, File System", "報表輸出邊界", "待查證", "Internal")
                { ModuleRole = "DataProcessing", SharedInterface = "IReportService", CoveredCapabilities = ["數據記錄與報告"] }
        ],
        "獨立工具 Adapter",
        "僅測試員角色可觸發會話初始化與工具配置，系統角色自動執行背景測試；異常依錯誤碼重試或鎖定。",
        ["實作模組"], [], [])
    {
        RequiredCapabilities = [
            new AiRequiredCapability("cap_01", "環境連接與初始化", "開始 -> DUT LAN 與 Control PC 有線網卡連接 -> 連接轉接", true, "連線狀態", "DUT, Control PC, 轉接器", "連接失敗提示重連", "成功建立連線", false),
            new AiRequiredCapability("cap_02", "測試工具選擇與配置", "選擇測試工具 -> IxChariot / Iperf3", true, "工具選擇 -> 流程", "IxChariot, Iperf3", "報錯", "正確啟動選定工具", false),
            new AiRequiredCapability("cap_03", "多點位 Ping 健康檢查", "Point A-F -> STA PC 連接 DUT 的 WIFI -> Ping 10S", true, "點位 -> Ping 結果", "STA PC, DUT WIFI", "Ping 失敗提示重連", "所有點位完成 Ping", false),
            new AiRequiredCapability("cap_04", "訊號掃描 (RSSI)", "輸入測試角度 -> 轉好角度，等待 10s，讀取 RSSI", true, "角度清單 -> RSSI", "DUT, STA PC", "重試", "每個角度讀取 RSSI", false),
            new AiRequiredCapability("cap_05", "吞吐量測試 (Chariot)", "Chariot TX/RX/TRX 測試", true, "Traffic Pair -> 吞吐量", "IxChariot", "報錯", "完成 Chariot 測試", true),
            new AiRequiredCapability("cap_06", "吞吐量測試 (Iperf3)", "Iperf3 TX/RX 測試", true, "指令 -> 吞吐量", "Iperf3", "報錯", "完成 Iperf3 測試", true),
            new AiRequiredCapability("cap_07", "數據記錄與報告", "記錄數據並匯出報告", true, "結果 -> 報告", "無", "報錯", "正確匯出測試數據", false)
        ],
        SharedInterfaces = [
            new AiSharedInterfaceContract("IToolAdapterPort", "抽象化吞吐量工具執行介面", "定義共用呼叫契約與統一回傳結構", ["ChariotAdapter", "Iperf3Adapter"], "可替換工具", ["Iperf3 TRX 模擬的具體參數映射細節"]),
            new AiSharedInterfaceContract("IDutControlPort", "抽象化 DUT 與 STA PC 控制介面", "定義共用呼叫契約與統一回傳結構", ["DutControlAdapter"], "可替換硬體控制", ["DUT 特定型號的 Ping 超時閾值"]),
            new AiSharedInterfaceContract("IReportService", "抽象化測試數據聚合、持久化與報告生成介面", "定義共用呼叫契約與統一回傳結構", ["ReportService"], "可替換報表生成器", ["報告格式（PDF/CSV/JSON）的具體需求"])
        ],
        CapabilityMappings = [
            new AiCapabilityModuleMapping("cap_01", "環境連接與初始化", "TestOrchestrator", ["DutControlAdapter"], "TestOrchestrator.InitializeEnvironment", "成功建立連線", "Covered"),
            new AiCapabilityModuleMapping("cap_02", "測試工具選擇與配置", "TestOrchestrator", [], "TestOrchestrator.ConfigureTestTool", "正確啟動工具", "Partial"),
            new AiCapabilityModuleMapping("cap_03", "多點位 Ping 健康檢查", "TestOrchestrator", ["DutControlAdapter"], "TestOrchestrator.ExecutePingHealthCheck", "完成 Ping", "Covered"),
            new AiCapabilityModuleMapping("cap_04", "訊號掃描 (RSSI)", "TestOrchestrator", ["DutControlAdapter"], "TestOrchestrator.ExecuteRssiScan", "讀取 RSSI", "Covered"),
            new AiCapabilityModuleMapping("cap_05", "吞吐量測試 (Chariot)", "TestOrchestrator", ["ChariotAdapter"], "TestOrchestrator.ExecuteChariotThroughput", "Chariot 吞吐量", "Covered"),
            new AiCapabilityModuleMapping("cap_06", "吞吐量測試 (Iperf3)", "TestOrchestrator", ["Iperf3Adapter"], "TestOrchestrator.ExecuteIperf3Throughput", "Iperf3 吞吐量", "Covered"),
            new AiCapabilityModuleMapping("cap_07", "數據記錄與報告", "TestOrchestrator", ["ReportService"], "ReportService.GenerateTestReport", "匯出報告", "Covered")
        ],
        CoreDataModels = [
            new AiDataModelSpec("TestSession", "Id: Guid, ToolType: Enum(TestToolType), FrequencyBand: Enum(FrequencyBand), Status: Enum(SessionStatus), CreatedAt: DateTime", "1:N TestPointResult", "Id 唯一，Status 狀態機約束"),
            new AiDataModelSpec("TestPointResult", "Id: Guid, SessionId: Guid, PointId: String, Phase: Enum(TestPhase), Rssi: Decimal, Throughput: Decimal, PingSuccess: Boolean, Timestamp: DateTime", "N:1 TestSession", "SessionId+PointId+Phase 唯一")
        ],
        StateLifecycles = [
            new AiStateLifecycleSpec("TestSession", ["INITIALIZED", "PING_HEALTH", "RSSI_SCAN", "THROUGHPUT", "COMPLETED", "FAULT_LOCKED"],
                ["INITIALIZED -> PING_HEALTH（觸發：StartTestSession）", "PING_HEALTH -> RSSI_SCAN（觸發：ExecutePingHealthCheck）", "RSSI_SCAN -> THROUGHPUT（觸發：ExecuteRssiScan）", "THROUGHPUT -> COMPLETED（觸發：ExecuteChariotThroughput）", "ANY -> FAULT_LOCKED（觸發：RecoverPingFailure）"],
                "異常時保留原狀態並記錄稽核")
        ],
        EnumContracts = [
            new AiEnumContract("enum_01", "TestToolType", ["CHARIOT", "IPERF3"], "cap_02"),
            new AiEnumContract("enum_02", "FrequencyBand", ["2.4G", "5G", "6G"], "flowchart"),
            new AiEnumContract("enum_03", "TestPhase", ["PING_HEALTH", "RSSI_SCAN", "THROUGHPUT"], "order"),
            new AiEnumContract("enum_04", "ConnectionStatus", ["CONNECTED", "DISCONNECTED", "FAULT_LOCKED"], "cap_01")
        ],
        DtoContracts = [
            new AiDtoContract("dto_01", "TestConfigurationDto", [new("ToolType", "Enum(TestToolType)"), new("FrequencyBand", "Enum(FrequencyBand)"), new("AngleList", "List<Int32>")], "cap_02"),
            new AiDtoContract("dto_02", "ThroughputRequest", [new("PointId", "String"), new("Angle", "Int32"), new("Duration", "Int32")], "cap_05"),
            new AiDtoContract("dto_03", "ThroughputResult", [new("PointId", "String"), new("Angle", "Int32"), new("ThroughputMbps", "Decimal"), new("Success", "Boolean")], "cap_05"),
            new AiDtoContract("dto_04", "PingResult", [new("PointId", "String"), new("Success", "Boolean")], "cap_03"),
            new AiDtoContract("dto_05", "RssiResult", [new("PointId", "String"), new("Angle", "Int32"), new("RssiDbm", "Decimal")], "cap_04")
        ],
        OperationContracts = [
            new AiOperationContract("op_01", "TestOrchestrator", "InitializeEnvironment", "測試員", [new("config", "TestConfigurationDto")], "Result<ConnectionStatus>", ["CONNECTION_FAILED"], "SessionId", false, "cap_01", ["cap_01"]),
            new AiOperationContract("op_02", "TestOrchestrator", "ConfigureTestTool", "測試員", [new("config", "TestConfigurationDto")], "Result<ToolStatus>", ["TOOL_CONFIG_ERROR"], "SessionId", false, "cap_02", ["cap_02"]),
            new AiOperationContract("op_03", "TestOrchestrator", "ExecutePingHealthCheck", "系統", [new("sessionId", "Guid")], "Result<List<PingResult>>", ["PING_FAILED"], "SessionId+Phase", true, "cap_03", ["cap_03"]),
            new AiOperationContract("op_04", "TestOrchestrator", "RecoverPingFailure", "系統", [new("sessionId", "Guid"), new("failedPointId", "String")], "Result<ConnectionStatus>", ["RECOVERY_FAILED"], "SessionId+PointId", false, "cap_03", ["cap_03"]),
            new AiOperationContract("op_05", "TestOrchestrator", "ExecuteRssiScan", "系統", [new("sessionId", "Guid")], "Result<List<RssiResult>>", ["SCAN_FAILED"], "SessionId+Phase", true, "cap_04", ["cap_04"]),
            new AiOperationContract("op_06", "TestOrchestrator", "ExecuteChariotThroughput", "系統", [new("request", "ThroughputRequest")], "Result<ThroughputResult>", ["CHARIOT_EXECUTION_ERROR"], "SessionId+PointId+Angle", true, "cap_05", ["cap_05"]) { AtomicOperationId = "aop_06" },
            new AiOperationContract("op_07", "TestOrchestrator", "ExecuteIperf3Throughput", "系統", [new("request", "ThroughputRequest")], "Result<ThroughputResult>", ["IPERF3_EXECUTION_ERROR"], "SessionId+PointId+Angle", true, "cap_06", ["cap_06"]) { AtomicOperationId = "aop_07" },
            new AiOperationContract("op_08", "ReportService", "GenerateTestReport", "系統", [new("sessionId", "Guid")], "Result<ReportDto>", ["REPORT_GENERATION_FAILED"], "SessionId", true, "cap_07", ["cap_07"])
        ],
        ErrorCodeCatalog = [
            new AiErrorCodeSpec("CONNECTION_FAILED", "環境連接失敗", "Connection", true, "提示重新連接", "cap_01"),
            new AiErrorCodeSpec("TOOL_CONFIG_ERROR", "工具配置錯誤", "Configuration", false, "檢查配置", "cap_02"),
            new AiErrorCodeSpec("PING_FAILED", "Ping 失敗", "Network", true, "觸發異常恢復", "cap_03"),
            new AiErrorCodeSpec("RECOVERY_FAILED", "異常恢復失敗", "Recovery", false, "鎖定會話", "cap_03"),
            new AiErrorCodeSpec("SCAN_FAILED", "掃描失敗", "Hardware", true, "重試掃描", "cap_04"),
            new AiErrorCodeSpec("CHARIOT_EXECUTION_ERROR", "Chariot 錯誤", "ExternalTool", true, "重試或切換工具", "cap_05"),
            new AiErrorCodeSpec("IPERF3_EXECUTION_ERROR", "Iperf3 錯誤", "ExternalTool", true, "重試或切換工具", "cap_06"),
            new AiErrorCodeSpec("REPORT_GENERATION_FAILED", "報告失敗", "DataProcessing", true, "重試生成", "cap_07")
        ],
        BusinessInvariants = [
            new AiBusinessInvariantSpec("inv_01", "測試階段必須依序執行：Ping -> RSSI -> 吞吐量", "TestSession", "狀態機排他鎖", true, "order"),
            new AiBusinessInvariantSpec("inv_02", "同一會話中每個點位與角度只能執行一次吞吐量測試", "TestPointResult", "唯一約束 (SessionId+PointId+Angle+Phase)", false, "cap_05, cap_06")
        ],
        AcceptanceAssertions = [
            new AiAcceptanceAssertionSpec("ac_01", "cap_03", "某點位 Ping 失敗", "觸發 RecoverPingFailure", "恢復失敗則進入 FAULT_LOCKED", "RECOVERY_FAILED", "cap_03"),
            new AiAcceptanceAssertionSpec("ac_02", "cap_05", "選擇 Chariot", "執行 ExecuteChariotThroughput", "回傳 ThroughputResult", "", "cap_05"),
            new AiAcceptanceAssertionSpec("ac_03", "cap_06", "選擇 Iperf3", "執行 ExecuteIperf3Throughput", "TRX 模擬參數正確映射", "", "cap_06")
        ]
    };

    // Before remediation, validator catches uncleaned contradictions (unique constraint mismatch, tool auto-switch, ANY wildcard, dangling port)
    var beforeFindings = DesignContractConsistencyValidator.Validate(rawBp, requirementText: rawReq);
    Assert(beforeFindings.Any(f => f.Category == "UniqueConstraintMismatch" && f.IsBlocking), "Must detect TestPointResult missing Angle & unique constraint mismatch");
    Assert(beforeFindings.Any(f => f.Category == "UnauthorizedToolSwitchRule" && f.IsBlocking), "Must detect unauthorized tool auto-switching in ErrorCodeCatalog");

    // After deterministic internal technical remediation:
    var fixedBp = DesignContractConsistencyValidator.RemediateTechnicalDesign(rawBp, rawReq);
    var (afterFindings, afterCov) = DesignContractConsistencyValidator.ValidateWithCoverage(fixedBp, requirementText: rawReq);
    var blockingAfter = afterFindings.Where(f => f.IsBlocking).ToArray();
    Assert(blockingAfter.Length == 0, $"Expected 0 blocking technical findings after deterministic remediation, got {blockingAfter.Length}: {string.Join(" | ", blockingAfter.Select(x => x.Category + ":" + x.Description))}");

    // Verify all 10 defects fixed cleanly:
    var repMod = fixedBp.SuggestedModules.Single(m => m.Name == "ReportService");
    Assert(!repMod.Dependencies.Contains("Database", StringComparison.OrdinalIgnoreCase), "Defect #1: unrequested Database dependency must be pruned");
    Assert(!fixedBp.SecurityPermissionsAndErrors.Contains("僅測試員角色"), "Defect #2: unrequested role restriction must be pruned");
    Assert(fixedBp.AcceptanceAssertions.Single(a => a.Id == "ac_03").Then.Contains("待確認"), "Defect #3: unconfirmed TRX must be marked pending/restricted");
    Assert(fixedBp.OperationContracts.Any(o => o.Name == "SetTestAngle"), "Defect #4: explicit angle-control operation contract must be present");
    var tprModel = fixedBp.CoreDataModels.Single(m => m.EntityName == "TestPointResult");
    Assert(tprModel.KeyFields.Contains("Angle: Int32"), "Defect #5: TestPointResult must include Angle field");
    Assert(tprModel.ValidationAndConstraints.Contains("SessionId+PointId+Angle+Phase 唯一"), "Defect #6: unique constraint must match BusinessInvariant");
    var tsLife = fixedBp.StateLifecycles.Single(s => s.EntityName == "TestSession");
    Assert(!tsLife.AllowedTransitions.Any(t => t.StartsWith("ANY", StringComparison.OrdinalIgnoreCase) || t.StartsWith("COMPLETED -> FAULT_LOCKED", StringComparison.OrdinalIgnoreCase)), "Defect #7: COMPLETED must NOT transition to FAULT_LOCKED");
    Assert(!fixedBp.ErrorCodeCatalog.Any(e => e.RecoveryAction.Contains("重試或切換工具")), "Defect #8: unauthorized tool switching must be sanitized");
    foreach (var cid in new[] { "cap_01", "cap_02", "cap_03", "cap_04", "cap_05", "cap_06", "cap_07" })
        Assert(fixedBp.AcceptanceAssertions.Any(a => a.CapabilityOrDecisionRef.Contains(cid)), $"Defect #9: missing assertion for {cid}");
    Assert(fixedBp.ClarifyingQuestions.Length >= 3, $"Defect #10: unverified external/business items must be promoted into actionable business questions (got {fixedBp.ClarifyingQuestions.Length})");
}));

checks.Add(("Full-Quality Mode: No fixed 180s/300s abort, preserves non-DB in-memory CoreDataModels, records stage timings, and honors user cancellation", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqText = "自動化多點量測工具：支援 Chariot 與 Iperf3 並輸出 CSV 報告（無資料庫、無帳號權限）。";
    var reqBytes = System.Text.Encoding.UTF8.GetBytes(reqText);
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var reqNormal = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess")
    ]);

    // 1. Verify non-DB workflow/measurement case preserves in-memory CoreDataModels (TestSession / TestPointResult) while rejecting DB-only *AuditTable!
    var s1a = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "需求盤點", conclusion = "多工具量測工具", severity = "Informational", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" } },
        designBlueprint = new {
            requirementSummary = reqText,
            userScenarios = "工程師執行量測",
            requiredCapabilities = new[] { new { id = "cap_01", name = "吞吐量測試", sourceEvidence = "需求", isCore = true, inputsAndOutputs = "參數 -> 結果", externalDependency = "Iperf3", errorAndRecoveryBehavior = "逾時中止", acceptanceCriteria = "回傳吞吐數據", hasUnresolvedBusinessRule = false } },
            suggestedModules = Array.Empty<object>(),
            clarifyingQuestions = Array.Empty<object>()
        }
    });
    var s2 = System.Text.Json.JsonSerializer.Serialize(new {
        systemArchitectureAndDataFlow = "編排層透過 Port 呼叫工具 Adapter。",
        suggestedModules = new[] {
            new { name = "MeasureOrchestrator", moduleRole = "Orchestrator", responsibility = "協調量測流程", interfaceContract = "RunMeasure(Plan) -> Result<MeasureResultDto>", sharedInterface = "", dependencies = "IToolPort", replaceability = "可替換工具", coveredCapabilities = new[] { "cap_01" } },
            new { name = "Iperf3Adapter", moduleRole = "ExternalAdapter", responsibility = "封裝 Iperf3 CLI", interfaceContract = "Execute(Plan) -> Result<MeasureResultDto>", sharedInterface = "IToolPort", dependencies = "Iperf3", replaceability = "獨立邊界", coveredCapabilities = new[] { "cap_01" } }
        },
        sharedInterfaces = new[] { new { interfaceName = "IToolPort", businessPurpose = "量測工具抽象", contractOperations = new[] { "Execute(Plan)->Result<MeasureResultDto>" }, concreteAdapters = new[] { "Iperf3Adapter" }, replaceabilityBoundary = "獨立替換", unverifiedCapabilities = Array.Empty<string>() } },
        coreDataModels = new[] {
            new { entityName = "TestSession", keyFields = "Id: Guid, Status: String", relationships = "1:N TestPointResult", validationAndConstraints = "Id 唯一" },
            new { entityName = "TestPointResult", keyFields = "Id: Guid, SessionId: Guid, PointId: String, Angle: Int32, ThroughputMbps: Decimal", relationships = "N:1 TestSession", validationAndConstraints = "SessionId+PointId+Angle 唯一" },
            new { entityName = "SqlAuditTable", keyFields = "Id: Guid", relationships = "無", validationAndConstraints = "無" }
        },
        dtoContracts = new[] {
            new { id = "dto_01", name = "Plan", fields = new[] { new { name = "Angle", type = "Int32", required = true, constraints = "" } }, sourceEvidence = "需求" },
            new { id = "dto_02", name = "MeasureResultDto", fields = new[] { new { name = "ThroughputMbps", type = "Decimal", required = true, constraints = "" } }, sourceEvidence = "需求" }
        },
        operationContracts = new[] {
            new { id = "op_01", atomicOperationId = "aop_01", ownerModule = "MeasureOrchestrator", name = "RunMeasure", actorOrRole = "操作者", parameters = new[] { new { name = "plan", type = "Plan", required = true } }, returnType = "Result<MeasureResultDto>", errorCodes = new[] { "TOOL_FAILED" }, idempotencyScope = "SessionId", isAsync = true, capabilityIds = new[] { "cap_01" } }
        },
        errorCodeCatalog = new[] { new { code = "TOOL_FAILED", meaning = "工具執行失敗", category = "ExternalTool", retryable = true, recoveryAction = "重試或中止" } },
        acceptanceAssertions = new[] { new { id = "ac_01", capabilityOrDecisionRef = "cap_01", given = "合法參數", when = "執行 RunMeasure", then = "回傳 MeasureResultDto", expectedErrorCode = "" } },
        securityPermissionsAndErrors = "無帳號權限，失敗依錯誤碼回報。"
    });
    var requestedModels = new List<string>();
    var callNo = 0;
    // Even with TimeoutSeconds = 5 in config, full-quality mode MUST NOT artificially abort after 5s!
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg with { TimeoutSeconds = 5 }, new AsyncFuncHttpHandler(async (httpReq, ct) => {
        var reqBody = await httpReq.Content!.ReadAsStringAsync(ct);
        using var j = System.Text.Json.JsonDocument.Parse(reqBody);
        requestedModels.Add(j.RootElement.GetProperty("model").GetString() ?? "");
        callNo++;
        var content = callNo == 1 ? s1a : s2;
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content } }), System.Text.Encoding.UTF8, "application/json")
        };
    }));
    var res = await adapter.AnalyzeAsync(reqNormal, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed, "Full-quality analysis must complete cleanly");
    Assert(requestedModels.All(m => m == "qwen3.8:27b"), "Design stages must stay on qwen3.8:27b");
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(!string.IsNullOrWhiteSpace(rep.StageTimingSummary) && rep.StageTimingSummary.Contains("完整分析模式"), "StageTimingSummary must record full-quality mode timings");
    Assert(rep.DesignBlueprint!.CoreDataModels.Any(m => m.EntityName == "TestSession") && rep.DesignBlueprint.CoreDataModels.Any(m => m.EntityName == "TestPointResult"), "Non-DB case MUST preserve in-memory domain/measurement CoreDataModels");
    Assert(!rep.DesignBlueprint.CoreDataModels.Any(m => m.EntityName == "SqlAuditTable"), "DB-only hallucinated *AuditTable must still be filtered when RequiresPersistenceOrDb=false");

    // 2. Verify user-initiated CancellationToken cancellation propagates cleanly without writing fake/partial output
    using var userCts = new CancellationTokenSource();
    var cancelAdapter = new DgxOllamaAiAnalysis(store, dgxCfg, new AsyncFuncHttpHandler(async (_, ct) => {
        userCts.Cancel();
        await Task.Delay(TimeSpan.FromSeconds(5), ct);
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
    }));
    var canceled = false;
    try { await cancelAdapter.AnalyzeAsync(reqNormal, userCts.Token); }
    catch (OperationCanceledException) { canceled = true; }
    Assert(canceled, "User-initiated CancellationToken must still cancel cleanly without fabricating output");
}));


checks.Add(("Convergence Fix 1: Semantic Q&A convergence merges overlapping questions, respects confirmed answers, filters pure-tech Qs, and separates live device spec gaps", async () => {
    await Task.Yield();
    Assert(DesignContractConsistencyValidator.IsSemanticallyOverlapping(
        "Iperf3 在 TRX 測試模式下的具體指令參數為何？", "IIperf3Port",
        "請確認實際測試模式與參數規則，避免 AI 自行臆測：（Iperf3 TRX 具體參數規格待實機確認）", "IIperf3Port"),
        "Overlapping Iperf3 TRX questions must match semantically");
    Assert(DesignContractConsistencyValidator.IsSemanticallyOverlapping(
        "TRX 具體參數", "IChariotPort",
        "TRX 模擬配置", "IIperf3Port"),
        "Overlapping TRX parameter/mock config entries must cluster together");
    Assert(DesignContractConsistencyValidator.IsPureTechnicalQuestionForNonCoder("請問 SharedKernel 與 DTO 命名空間該如何切分？", "架構討論"),
        "Pure technical architecture question must be filtered from non-coder Q&A");

    var rawBp = new AiDesignBlueprint(
        "自動化連線量測系統",
        "操作者一鍵執行多角度網路量測並產出報表",
        new AiFlowchartAnalysis(true, "Analyzed", ["開始", "轉動角度", "執行吞吐量測", "記錄結果"], ["1. 轉動角度", "2. 執行量測", "3. 記錄結果"], ["連線失敗重試"], ["輸入：設定；輸出：CSV"], ["轉台、量測工具"], ["逾時鎖定"], [], []),
        "單一畫面執行測試",
        "分層架構",
        [
            new AiSuggestedModule("TestOrchestrator", "核心測試流程編排", "RunAsync(Plan) -> SessionResult", "IChariotPort, IIperf3Port, IRecorderPort", "單一編排職責", "無", "Internal") { ModuleRole = "Orchestrator", CoveredCapabilities = ["cap_01"] },
            new AiSuggestedModule("ChariotAdapter", "Chariot 量測實作", "RunChariotAsync(Cfg) -> Metric", "無", "獨立工具邊界", "無", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "IChariotPort", CoveredCapabilities = ["cap_02"] },
            new AiSuggestedModule("Iperf3Adapter", "Iperf3 量測實作", "RunIperf3Async(Cfg) -> Metric", "無", "獨立工具邊界", "無", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "IIperf3Port", CoveredCapabilities = ["cap_02"] },
            new AiSuggestedModule("DataRecorder", "量測結果記錄與匯出", "RecordPointAsync(PointResult) -> bool", "無", "獨立記錄邊界", "無", "Internal") { ModuleRole = "Adapter", SharedInterface = "IRecorderPort", CoveredCapabilities = ["cap_03"] }
        ],
        "獨立工具邊界",
        "單機流程無帳號登入",
        ["建立介面", "實作核心與適配器"],
        ["正常完成量測"],
        [])
    {
        RequiredCapabilities = [
            new AiRequiredCapability("cap_01", "核心流程編排", "需求第 1 段", true, "Plan -> SessionResult", "無", "失敗鎖定", "完成所有角度", false),
            new AiRequiredCapability("cap_02", "雙工具吞吐量測（Chariot / Iperf3）", "需求第 2 段", true, "Cfg -> Metric", "Chariot / Iperf3", "逾時回報", "產出吞吐數據", false),
            new AiRequiredCapability("cap_03", "量測數據記錄", "需求第 3 段", true, "PointResult -> CSV", "無", "寫入失敗回報", "完整寫入點位與角度", false)
        ],
        CapabilityMappings = [
            new AiCapabilityModuleMapping("cap_01", "核心流程編排", "TestOrchestrator", [], "RunAsync", "完成編排", "Covered"),
            new AiCapabilityModuleMapping("cap_02", "雙工具吞吐量測（Chariot / Iperf3）", "TestOrchestrator", ["ChariotAdapter", "Iperf3Adapter"], "RunChariotAsync, RunIperf3Async", "雙工具量測", "Covered"),
            new AiCapabilityModuleMapping("cap_03", "量測數據記錄", "DataRecorder", [], "RecordPointAsync", "記錄數據", "Covered")
        ],
        // Intentionally OMIT IRecorderPort from SharedInterfaces (live defect #2!) and include overlapping TRX UnverifiedCapabilities!
        SharedInterfaces = [
            new AiSharedInterfaceContract("IChariotPort", "Chariot 抽象介面", "RunChariotAsync(Cfg) -> Metric", ["ChariotAdapter"], "獨立替換", ["TRX 具體參數"]),
            new AiSharedInterfaceContract("IIperf3Port", "Iperf3 抽象介面", "RunIperf3Async(Cfg) -> Metric", ["Iperf3Adapter"], "獨立替換", ["TRX 模擬配置", "Iperf3 TRX 具體參數規格待實機確認"])
        ],
        // Intentionally OMIT Angle from PointResult (live defect #3!)
        CoreDataModels = [
            new AiDataModelSpec("PointResult", "PointId: String, Rssi: Double, ThroughputUp: Double, ThroughputDown: Double", "屬於 TestSession", "SessionId+PointId 唯一")
        ],
        // Intentionally EMPTY States[] + illegal COMPLETED -> FAILED (live defect #4!)
        StateLifecycles = [
            new AiStateLifecycleSpec("TestSession", [], ["IDLE -> RUNNING", "RUNNING -> COMPLETED", "RUNNING -> FAULT_LOCKED", "COMPLETED -> FAILED"], "失敗進入 FAULT_LOCKED")
        ],
        OperationContracts = [
            new AiOperationContract("op_01", "TestOrchestrator", "RunAsync", "Operator", [new AiParameterSpec("plan", "TestPlan", true)], "SessionResult", ["PING_TIMEOUT"], "None", true, "需求第 1 段", ["cap_01"]),
            new AiOperationContract("op_02", "ChariotAdapter", "RunChariotAsync", "Operator", [new AiParameterSpec("cfg", "ToolCfg", true)], "Metric", ["PING_TIMEOUT"], "None", true, "需求第 2 段", ["cap_02"]),
            new AiOperationContract("op_03", "Iperf3Adapter", "RunIperf3Async", "Operator", [new AiParameterSpec("cfg", "ToolCfg", true)], "Metric", ["PING_TIMEOUT"], "None", true, "需求第 2 段", ["cap_02"]),
            new AiOperationContract("op_04", "DataRecorder", "RecordPointAsync", "Operator", [new AiParameterSpec("result", "PointResult", true)], "Boolean", ["RECONNECT_FAILED"], "None", true, "需求第 3 段", ["cap_03"])
        ],
        // Intentionally numeric HTTP categories 504 / 500
        ErrorCodeCatalog = [
            new AiErrorCodeSpec("PING_TIMEOUT", "連線逾時", "504", true, "重試後中止", "流程圖"),
            new AiErrorCodeSpec("RECONNECT_FAILED", "寫入失敗", "500", false, "中止並回報", "流程圖")
        ],
        ClarifyingQuestions = [
            new AiClarifyingQuestion("q_dup1", "Iperf3 在 TRX 測試模式下的具體指令參數為何？", "需確認 TRX 行為", "IIperf3Port") { BlocksConfirmation = true, Options = ["採用標準雙向參數（實機規格後補）"] },
            new AiClarifyingQuestion("q_tech", "請問 SharedKernel 與 DTO 命名空間該如何切分？", "純技術命名", "系統架構") { BlocksConfirmation = true }
        ]
    };

    // Round A (before answering): overlapping TRX questions must converge to EXACTLY 1 business question; pure tech Q filtered!
    var beforeAns = DesignContractConsistencyValidator.RemediateTechnicalDesign(rawBp, "系統需依多角度掃描點位，執行 Chariot 與 Iperf3 量測並記錄結果。");
    Assert(beforeAns.ClarifyingQuestions.Length == 1, $"Expected 1 converged business question before answering, got {beforeAns.ClarifyingQuestions.Length}");
    Assert(!beforeAns.ClarifyingQuestions.Any(q => q.Id == "q_tech"), "Pure technical question must be filtered out");
    Assert(beforeAns.SharedInterfaces.Any(s => s.InterfaceName == "IRecorderPort" && s.ConcreteAdapters.Contains("DataRecorder")), "Missing IRecorderPort must be synthesized from active implementer DataRecorder");
    var prModel = beforeAns.CoreDataModels.First(m => m.EntityName == "PointResult");
    Assert(prModel.KeyFields.Contains("Angle: Int32"), $"PointResult must include Angle dimension, got: {prModel.KeyFields}");
    var sl = beforeAns.StateLifecycles.First(s => s.EntityName == "TestSession");
    Assert(sl.States.Contains("IDLE") && sl.States.Contains("COMPLETED") && sl.States.Contains("FAULT_LOCKED"), "Empty States[] must be derived from AllowedTransitions");
    Assert(!sl.AllowedTransitions.Any(t => t.Contains("COMPLETED -> FAILED", StringComparison.OrdinalIgnoreCase)), "Illegal COMPLETED -> FAILED transition must be stripped");
    Assert(!sl.Transitions.Any(t => t.FromState == "COMPLETED" && t.ToState == "FAILED"), "Illegal structured COMPLETED -> FAILED transition must be stripped");
    Assert(beforeAns.ErrorCodeCatalog.All(e => e.Category is not ("504" or "500")), "Numeric HTTP error categories must be normalized");

    // Round B (after engineer answers): ZERO semantically duplicate questions may reappear AND MissingDecisionClauseAssertion == 0!
    var confirmed = new (string Key, string QuestionText, string Answer)[] {
        ("ai:q_dup1", "Iperf3 在 TRX 測試模式下的具體指令參數為何？", "採用標準雙向參數（例如同時啟用上行與下行指令，實機規格後補）"),
        ("ai:q_angle", "測試角度間隔為何？", "每 45 度量測一次，共 8 個角度，失敗最多重試 3 次")
    };
    var afterAns = DesignContractConsistencyValidator.RemediateTechnicalDesign(rawBp, "系統需依多角度掃描點位，執行 Chariot 與 Iperf3 量測並記錄結果。", confirmed);
    var activeModRefs = afterAns.SuggestedModules.Select(m => new ContractModuleRef(m.Name, m.ModuleRole, m.SharedInterface, m.Dependencies, m.InterfaceContract)).ToArray();
    var postFindings = DesignContractConsistencyValidator.Validate(afterAns, activeModRefs, confirmed, "系統需依多角度掃描點位，執行 Chariot 與 Iperf3 量測並記錄結果。");
    Assert(!postFindings.Any(f => f.Category == "UndefinedDependency" && f.Location.Contains("IRecorderPort")), "IRecorderPort UndefinedDependency must be resolved");
    Assert(!postFindings.Any(f => f.Category == "MissingDecisionClauseAssertion"), $"Confirmed decisions must have substantive AcceptanceAssertions, got: {string.Join("; ", postFindings.Where(f => f.Category == "MissingDecisionClauseAssertion").Select(f => f.Description))}");
    var unansweredAfter = afterAns.ClarifyingQuestions.Where(q =>
        !confirmed.Any(c => c.Key == "ai:" + q.Id || DesignContractConsistencyValidator.IsSemanticallyOverlapping(q.Question, q.SourceReference, $"{c.QuestionText} {c.Answer}", c.Key))).ToArray();
    Assert(unansweredAfter.Length == 0, $"Zero semantically duplicate questions may remain after answering, got {unansweredAfter.Length}");

    // Verify rendered MD never prints ambiguous COMPLETED → FAILED / COMPLETED → FAULT_LOCKED arrow chaining!
    var mdRep = new AiAnalysisReport("ai-analysis-report/1.0", "d-conv", "DGX-Ollama", "qwen3.8:27b", AiAnalysisTask.Design, DateTimeOffset.UtcNow, []) { DesignBlueprint = afterAns };
    var md = AiReadySpecBuilder.Build(new AiReadySpecInput(
        "ConvCheck", 1, "EngineerConfirmedDEV", Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), new string('a', 64),
        "eng@test", "2026-12-15T00:00:00Z", "系統需依多角度掃描點位，執行 Chariot 與 Iperf3 量測並記錄結果。", "人工備註",
        DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, DateTimeOffset.UtcNow,
        mdRep, new string('b', 64), false, null, null, null,
        afterAns.SuggestedModules.Select(m => new AdoptedModuleSpec(m.Name, "本案專用（Internal）", m.InterfaceContract, m.Dependencies, m.ReuseAssessment, m.SplitRationale)).ToArray(),
        confirmed.Select(c => new ConfirmedQaEntry(c.Key, c.QuestionText, c.Answer, "業務確認", false)).ToArray(),
        [], [new SourceDocumentSpec("flow.png", 1, "ReadSuccess", "DGX-Vision", "1.0", new string('c', 64), "", false)]));
    Assert(!md.Contains("COMPLETED → FAULT_LOCKED") && !md.Contains("COMPLETED → FAILED"), "MD must NEVER imply COMPLETED transitions to FAILED/FAULT_LOCKED");
    Assert(md.Contains("宣告狀態 `IDLE`") && md.Contains("允許轉移：`RUNNING` → `COMPLETED`"), "MD must render explicit non-ambiguous state transitions");
    Assert(md.Contains("`IRecorderPort`") && md.Contains("Angle: Int32"), "MD must include synthesized IRecorderPort and PointResult.Angle");
}));

checks.Add(("Convergence Fix 2: Capability spec completeness honesty blocks marking capability complete when module has technical contract gaps", async () => {
    await Task.Yield();
    var bpWithGap = new AiDesignBlueprint(
        "介面缺口測試", "操作者執行匯出",
        new AiFlowchartAnalysis(false, "NotApplicable", ["開始", "匯出"], ["1. 匯出"], [], ["CSV"], [], [], [], []),
        "一鍵匯出", "分層架構",
        [
            new AiSuggestedModule("ExportOrchestrator", "負責資料匯出編排", "RunExportAsync() -> bool", "IMissingExporterPort", "單一職責", "無", "Internal") { ModuleRole = "Orchestrator", CoveredCapabilities = ["cap_01"] }
        ],
        "抽象介面", "基本驗證", ["實作匯出"], ["完成匯出"], [])
    {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "匯出資料", "需求第 1 段", true, "Data -> CSV", "無", "寫入失敗回報", "成功輸出 CSV", false)],
        CapabilityMappings = [new AiCapabilityModuleMapping("cap_01", "匯出資料", "ExportOrchestrator", [], "RunExportAsync", "正常匯出", "Covered")],
        OperationContracts = [new AiOperationContract("op_01", "ExportOrchestrator", "RunExportAsync", "Operator", [], "Boolean", ["IO_ERR"], "None", true, "需求第 1 段", ["cap_01"])],
        ErrorCodeCatalog = [new AiErrorCodeSpec("IO_ERR", "輸出失敗", "InternalError", false, "提示重試", "需求第 1 段")],
        AcceptanceAssertions = [new AiAcceptanceAssertionSpec("ac_01", "cap_01", "有資料", "執行 RunExportAsync", "輸出 CSV", "IO_ERR", "需求第 1 段")]
    };
    var rep = new AiAnalysisReport("ai-analysis-report/1.0", "d-gap", "DGX-Ollama", "qwen3.8:27b", AiAnalysisTask.Design, DateTimeOffset.UtcNow, []) { DesignBlueprint = bpWithGap };
    var md = AiReadySpecBuilder.Build(new AiReadySpecInput(
        "GapHonesty", 1, "DraftPreview", null, null, null, null, null,
        "將量測資料匯出成 CSV 檔案。", null, DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, DateTimeOffset.UtcNow,
        rep, new string('d', 64), false, null, null, null,
        [new AdoptedModuleSpec("ExportOrchestrator", "本案專用（Internal）", "RunExportAsync() -> bool", "相依關係：IMissingExporterPort", "無", "單一職責")],
        [], [], []));
    Assert(!md.Contains("設計規格已完整｜已完整承接（Covered）"), "Capability with dangling IMissingExporterPort MUST NOT claim 設計規格已完整");
    Assert(md.Contains("AI 技術設計尚未完成") && md.Contains("MissingInterfaceImplementer"), "Capability status must honestly surface technical contract gap");
}));

checks.Add(("Convergence Fix 3: Workflow lifecycle separation, duplicate module prevention, and Step 3.2 UI removal verified", async () => {
    await Task.Yield();
    var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    var razor = File.ReadAllText(Path.Combine(root, "src", "AI.SQG.Host", "Components", "GuidedDesign.razor"));
    var gw = File.ReadAllText(Path.Combine(root, "src", "Modules", "Reviews", "Application", "Gate1Workflow.cs"));
    var prep = File.ReadAllText(Path.Combine(root, "src", "Modules", "Design", "Application", "DesignPreparation.cs"));

    Assert(!razor.Contains("步驟 3.2"), "Standalone Step 3.2 section must be removed from primary UI");
    Assert(!razor.Contains("action=\"/work-actions/quality-gate\""), "Standalone manual quality-gate button form must be removed from primary UI");
    Assert(gw.Contains("ComputeRequirementVersionCompatibleDigests"), "Gate1Workflow must separate Version A (Requirement/Attachments) freshness from Version C (Business Answers)");
    Assert(gw.Contains("EnrichAnswerSyncEdit"), "Saving Step 3 answers must deterministically sync design spec & converged questions without re-running DGX");
    Assert(prep.Contains("!adoptedNameSet.Contains(x.Responsibility)"), "Dependency rescue loop must NEVER revive historical duplicate copies of already-adopted modules");
    Assert(prep.Contains("AiAnalysisCurrent=docsChanged?false:state.AiAnalysisCurrent"), "Answering questions must not invalidate AiAnalysisCurrent when documents are unchanged");
}));


checks.Add(("Full Quality Restore 1: Flowchart substantive nodes (tool/band/angle/record) are never silently dropped from RequiredCapabilities", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("自動化無線測試工具：選擇工具與頻段、設定角度、連線並記錄數據產出報告。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    var imgId = Guid.NewGuid();
    var imgKey = store.Put(pid.Value, iid, imgId, ".png", pngBytes);
    var imgDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(pngBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.Design, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, imgId, AiInputKind.Image, new("phase1-dev", imgKey), imgDig, "image/png", "NeedsHuman")
    ]);
    var callCount = 0;
    // Stage 1A deliberately drops tool selection, band selection, angle input, and data recording from requiredCapabilities while listing them in flowchart.nodes!
    var stage1Resp = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "需求理解", conclusion = "含流程圖節點。", severity = "Low", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" } },
        designBlueprint = new {
            requirementSummary = "自動化無線量測工具",
            userScenarios = "工程師執行測試",
            flowchart = new {
                hasVisualInput = true, visualStatus = "Readable",
                nodes = new[] { "開始", "選擇測試工具", "選擇測試頻段", "輸入測試角度", "檢查連線", "執行測試", "記錄數據", "結束" },
                executionSequence = new[] { "選擇測試工具", "選擇測試頻段", "輸入測試角度", "檢查連線", "執行測試", "記錄數據" },
                decisionBranches = new[] { "連線失敗 -> 重試" },
                inputsAndOutputs = new[] { "輸入角度、輸出數據報告" },
                externalInteractions = new[] { "外部量測工具" },
                missingOrExceptionPaths = new[] { "逾時重試" },
                recoveryAndLoopPaths = new[] { "重試最多3次" },
                simplificationOpportunities = Array.Empty<string>(),
                unclearItems = Array.Empty<string>()
            },
            requiredCapabilities = new[] {
                new { id = "cap_01", name = "檢查連線", sourceEvidence = "流程圖", isCore = true, inputsAndOutputs = "IP -> bool", externalDependency = "設備", errorAndRecoveryBehavior = "重試", acceptanceCriteria = "可檢查連線", hasUnresolvedBusinessRule = false },
                new { id = "cap_02", name = "執行測試", sourceEvidence = "流程圖", isCore = true, inputsAndOutputs = "Config -> Result", externalDependency = "外部工具", errorAndRecoveryBehavior = "失敗回報", acceptanceCriteria = "可執行測試", hasUnresolvedBusinessRule = false }
            },
            suggestedModules = Array.Empty<object>(),
            clarifyingQuestions = Array.Empty<object>()
        }
    });
    var stage2Resp = System.Text.Json.JsonSerializer.Serialize(new {
        systemArchitectureAndDataFlow = "分層",
        nonGoals = Array.Empty<string>(),
        coreDataModels = new[] { new { entityName = "TestConfig", keyFields = "Tool: String, Band: String, Angles: Int[]", relationships = "無", validationAndConstraints = "非空" } },
        stateLifecycles = Array.Empty<object>(),
        sharedInterfaces = Array.Empty<object>(),
        suggestedModules = new[] {
            new { name = "WorkflowCoordinator", moduleRole = "Orchestrator", responsibility = "編排", interfaceContract = "Run() -> Result<bool>", sharedInterface = "", dependencies = "無", replaceability = "核心", externalTechnology = "無", coveredCapabilities = new[] { "cap_01", "cap_02" }, splitRationale = "主流程", reuseAssessment = "待查證", classification = "Internal" }
        },
        capabilityMappings = Array.Empty<object>(),
        dtoContracts = Array.Empty<object>(),
        errorCodeCatalog = Array.Empty<object>(),
        operationContracts = Array.Empty<object>(),
        businessInvariants = Array.Empty<object>(),
        acceptanceAssertions = Array.Empty<object>(),
        securityPermissionsAndErrors = "無"
    });
    var handler = new FuncHttpHandler(_ => {
        callCount++;
        var content = callCount == 1 ? stage1Resp : stage2Resp;
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content } }), System.Text.Encoding.UTF8, "application/json")
        };
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, handler);
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var caps = rep.DesignBlueprint!.RequiredCapabilities;
    // Generic recovery must preserve omitted substantive flowchart nodes (excluding Start/End)!
    Assert(caps.Length >= 4);
    Assert(caps.Any(c => $"{c.Name} {c.SourceEvidence}".Contains("記錄數據", StringComparison.Ordinal)));
    Assert(caps.Any(c => $"{c.Name} {c.SourceEvidence}".Contains("選擇測試工具", StringComparison.Ordinal)));
    Assert(caps.Any(c => $"{c.Name} {c.SourceEvidence}".Contains("輸入測試角度", StringComparison.Ordinal)));
    Assert(!caps.Any(c => c.Name == "開始" || c.Name == "結束"));
}));

checks.Add(("Full Quality Restore 2: StateLifecycle repair merges non-destructively, Remediate recovers shrunk states, and OrphanStateTransition matches exact op method name", async () => { await Task.CompletedTask;
    var shrunkBp = new AiDesignBlueprint(
        "自動化測試", "工程師", new AiFlowchartAnalysis(false, "None", [], [], [], [], [], [], [], []),
        "自動化測試流程", "分層架構",
        [new("TestOrchestrator", "編排與重設", "ManualReset() -> Result<bool>", "無", "核心", "待查證", "Internal") { ModuleRole = "Orchestrator", CoveredCapabilities = ["cap_01"] }],
        "模組化", "無", [], [], [])
    {
        RequiredCapabilities = [new("cap_01", "測試控制", "需求", true, "cfg -> res", "無", "異常鎖定後可手動重設", "可重設", false)],
        CoreDataModels = [new("TestSession", "Id: Guid, Status: Enum(TestSessionStatus)", "獨立", "Id 唯一")],
        // Simulate 2026-12-16 bug: StateLifecycle shrunk to only 2 states ['FAULT_LOCKED','IDLE'] while canonical Enum has 7!
        StateLifecycles = [new("TestSession", ["FAULT_LOCKED", "IDLE"], ["FAULT_LOCKED -> IDLE (ManualReset)"], "異常後手動重設")],
        EnumContracts = [new("enum_01", "TestSessionStatus", ["IDLE", "CHECKING_CONN", "CONFIGURING", "RUNNING", "COMPLETED", "FAILED", "FAULT_LOCKED"], "需求")],
        OperationContracts = [new("op_09", "TestOrchestrator", "ManualReset", "Operator", [], "Result<bool>", ["INVALID_STATE"], "SessionId", true, "cap_01", ["cap_01"])],
        ErrorCodeCatalog = [new("INVALID_STATE", "狀態錯誤", "Validation", false, "請確認狀態", "需求")]
    };
    var rem = DesignContractConsistencyValidator.RemediateTechnicalDesign(shrunkBp, "自動化測試");
    var sm = rem.StateLifecycles.Single(s => s.EntityName == "TestSession");
    Assert(sm.States.Length == 7 && sm.States.Contains("RUNNING") && sm.States.Contains("FAULT_LOCKED"));
    var findings = DesignContractConsistencyValidator.Validate(rem);
    Assert(!findings.Any(f => f.Category == "EnumDefinitionDrift"));
    Assert(!findings.Any(f => f.Category == "OrphanStateTransition" && f.Description.Contains("ManualReset")));

    // Negative check: genuinely unimplemented trigger MUST still trigger OrphanStateTransition!
    var orphanBp = rem with { StateLifecycles = [sm with { AllowedTransitions = [..sm.AllowedTransitions, "FAULT_LOCKED -> IDLE (ManualGhostUnlock)"], Transitions = [..sm.Transitions, new("FAULT_LOCKED", "IDLE", "ManualGhostUnlock", "", false)] }] };
    var orphanFindings = DesignContractConsistencyValidator.Validate(orphanBp);
    Assert(orphanFindings.Any(f => f.Category == "OrphanStateTransition" && f.Description.Contains("ManualGhostUnlock")));
}));

checks.Add(("Full Quality Restore 3: QualityGate deterministic-first capability coverage resolves slim-LLM 0/5 contradiction while still blocking genuinely uncovered capabilities", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("開發自動化測試系統：連線檢查與報表匯出。");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var giBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        schemaVersion = "ai-quality-gate-input/1.0",
        designScope = "CoreWithMockableExternals",
        selectedModules = new[] {
            new { name = "ConnChecker", interfaceContract = "CheckConn() -> Result<bool>", responsibilityAndDependencies = "連線檢查｜角色：DomainService｜相依關係：無｜涵蓋核心功能：cap_01" }
        },
        sharedInterfaces = Array.Empty<object>(),
        requiredCapabilities = new[] {
            new { Id = "cap_01", Name = "連線檢查", SourceEvidence = "需求1", IsCore = true, InputsAndOutputs = "IP -> bool", ExternalDependency = "無", ErrorAndRecoveryBehavior = "重試", AcceptanceCriteria = "可檢查連線", HasUnresolvedBusinessRule = false },
            new { Id = "cap_02", Name = "報表匯出", SourceEvidence = "需求2", IsCore = true, InputsAndOutputs = "Data -> Csv", ExternalDependency = "無", ErrorAndRecoveryBehavior = "失敗提示", AcceptanceCriteria = "可匯出報表", HasUnresolvedBusinessRule = false }
        },
        operationContracts = new[] {
            new { id = "op_01", ownerModule = "ConnChecker", name = "CheckConn", actorOrRole = "Operator", parameters = Array.Empty<object>(), returnType = "Result<bool>", errorCodes = new[] { "CONN_ERR" }, idempotencyScope = "Check", isAsync = true, sourceEvidence = "cap_01", capabilityIds = new[] { "cap_01" } }
        },
        qaRecords = new[] {
            new { questionKey = "ai:q_01", questionText = "預設工具為何？", engineerAnswer = "預設使用 Iperf3，實機規格後補" }
        }
    });
    var giId = Guid.NewGuid();
    var giKey = store.Put(pid.Value, iid, giId, ".json", giBytes);
    var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(giBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
    ]);
    // Slim LLM omits capabilityCoverageFindings AND omits questionText/engineerAnswer in answerConsistencyFindings!
    var slimQgResp = System.Text.Json.JsonSerializer.Serialize(new {
        observations = new[] { new { topic = "品質檢查", conclusion = "已檢核。", severity = "Low", certainty = "Verified", citations = new[] { new { inputId = reqId.ToString("D"), locator = "需求" } }, improvement = "無" } },
        qualityGate = new {
            verdict = "PASS",
            verdictSummary = "測試",
            blockingReasons = Array.Empty<string>(),
            moduleOverlaps = Array.Empty<object>(),
            answerConsistencyFindings = new[] {
                new { questionKey = "ai:q_01", findingType = "Consistent", severity = "Low", explanation = "邏輯一致。", suggestedResolution = "無" }
            },
            specGaps = Array.Empty<object>()
        }
    });
    var handler = new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new { model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = slimQgResp } }));
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, handler);
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    var qg = rep.QualityGate!;
    // cap_01 HAS adopted module + operation contract -> MUST be Covered (not false 0/2 Missing)!
    var c1 = qg.CapabilityCoverageFindings.Single(f => f.CapabilityName == "連線檢查");
    Assert(c1.CoverageStatus == "Covered" && !c1.IsBlocking);
    // cap_02 HAS NO module and NO operation contract -> MUST stay Missing & IsBlocking!
    var c2 = qg.CapabilityCoverageFindings.Single(f => f.CapabilityName == "報表匯出");
    Assert(c2.CoverageStatus == "Missing" && c2.IsBlocking);
    Assert(qg.Verdict == "NEEDS_REVISION");
    // Answer consistency hydrated from AllQaByKey -> stays Consistent, NOT falsely flipped to Unresolved!
    var ac1 = qg.AnswerConsistencyFindings.Single(a => a.QuestionKey == "ai:q_01");
    Assert(ac1.FindingType == "Consistent" && ac1.EngineerAnswer.Contains("Iperf3"));
}));

checks.Add(("Full Quality Restore 4: ClassifyBusinessAnswerStatus separates all 4 canonical states accurately", async () => { await Task.CompletedTask;
    var s1 = DesignContractConsistencyValidator.ClassifyBusinessAnswerStatus("");
    Assert(s1.Code == "Unanswered" && !s1.IsBusinessResolved);
    var s2 = DesignContractConsistencyValidator.ClassifyBusinessAnswerStatus("尚未確認");
    Assert(s2.Code == "Unanswered" && !s2.IsBusinessResolved);
    var s3 = DesignContractConsistencyValidator.ClassifyBusinessAnswerStatus("每 15 度一個測試點，輸出 CSV 報表");
    Assert(s3.Code == "Confirmed" && s3.IsBusinessResolved);
    var s4 = DesignContractConsistencyValidator.ClassifyBusinessAnswerStatus("本版先以模擬模式驗證固定參數，實機規格後補");
    Assert(s4.Code == "ConfirmedPendingLiveSpec" && s4.IsBusinessResolved);
    var s5 = DesignContractConsistencyValidator.ClassifyBusinessAnswerStatus("不適用，本版不含帳號權限");
    Assert(s5.Code == "NotApplicable" && s5.IsBusinessResolved);
    Assert(AiReadySpecBuilder.IsUncertainText("尚未確認"));
    Assert(!AiReadySpecBuilder.IsUncertainText("本版先以模擬模式驗證固定參數，實機規格後補"));
}));

checks.Add(("Full Quality Restore 5: Step 3 UI defaults show Flowchart, Adopted Modules & Shared Interfaces directly, and Host sets strict anti-cache + 303 PRG", async () => { await Task.CompletedTask;
    var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    var razor = File.ReadAllText(Path.Combine(repoRoot, "src", "AI.SQG.Host", "Components", "GuidedDesign.razor"));
    var prog = File.ReadAllText(Path.Combine(repoRoot, "src", "AI.SQG.Host", "Program.cs"));
    var js = File.ReadAllText(Path.Combine(repoRoot, "src", "AI.SQG.Host", "wwwroot", "js", "ai-wait.js"));
    var idxFormal = razor.IndexOf("id=\"step3-formal-modules\"", StringComparison.Ordinal);
    var idxShared = razor.IndexOf("id=\"step3-shared-interfaces\"", StringComparison.Ordinal);
    var idxDrawer = razor.IndexOf("id=\"advanced-tech-architecture-drawer\"", StringComparison.Ordinal);
    Assert(razor.Contains("id=\"step3-flowchart-understanding\"", StringComparison.Ordinal));
    Assert(razor.Contains("id=\"step3-confirmed-decisions\"", StringComparison.Ordinal));
    Assert(idxFormal > 0 && idxShared > 0 && idxDrawer > 0 && idxFormal < idxDrawer && idxShared < idxDrawer);
    Assert(prog.Contains("no-store, no-cache, must-revalidate", StringComparison.Ordinal));
    Assert(prog.Contains("#step3-pending-items", StringComparison.Ordinal));
    Assert(prog.Contains("c.Response.StatusCode=303", StringComparison.Ordinal));
    Assert(js.Contains("isWorkAction", StringComparison.Ordinal) && js.Contains("event.persisted", StringComparison.Ordinal));
}));



checks.Add(("Human 1428 Fix 1: Scope-aware blocking allows deferring external tool version/CLI details under CoreWithMockableExternals while strictly blocking core business rules & deduplicating confirmed TRX direction", async () => { await Task.CompletedTask;
    var qVer = new AiClarifyingQuestion("q_ver", "IxChariot版本選擇（9.4/9.5/9.6）的具體差異與選擇依據是什麼？", "影響外部版本 API 適配", "IChariotPort") { Options = ["9.6", "尚未確認"], BlocksConfirmation = true };
    var qTrx = new AiClarifyingQuestion("q_trx", "Chariot與Iperf3 TRX測試邏輯不同的具體差異是什麼？", "影響外部測試工具邏輯差異", "IIperf3Port") { Options = ["Chariot TRX測試邏輯不同", "尚未確認"], BlocksConfirmation = true };
    var qCore = new AiClarifyingQuestion("q_core", "核心流程順序與失敗中止策略：單點異常中止策略應立即中止還是跳過？", "影響核心編排狀態機邏輯", "需求主流程") { Options = ["立即中止", "跳過並標記"], BlocksConfirmation = true };

    Assert(DesignContractConsistencyValidator.IsExternalIntegrationDetailQuestion(qVer));
    Assert(DesignContractConsistencyValidator.IsExternalIntegrationDetailQuestion(qTrx));
    Assert(!DesignContractConsistencyValidator.IsExternalIntegrationDetailQuestion(qCore));

    // Under CoreWithMockableExternals: external detail Qs do NOT block Step 4, while true core rule STILL blocks!
    Assert(!DesignContractConsistencyValidator.BlocksStepAdvanceForScope(qVer, DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals));
    Assert(!DesignContractConsistencyValidator.BlocksStepAdvanceForScope(qTrx, DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals));
    Assert(DesignContractConsistencyValidator.BlocksStepAdvanceForScope(qCore, DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals));

    // Under FullLiveIntegrationRequired: ALL blocking Qs MUST still block!
    Assert(DesignContractConsistencyValidator.BlocksStepAdvanceForScope(qVer, DesignMaturityGateEvaluator.ScopeFullLiveIntegrationRequired));

    // Already confirmed TRX business direction MUST semantically overlap re-asked TRX logic question!
    Assert(DesignContractConsistencyValidator.IsSemanticallyOverlapping(
        qTrx.Question, qTrx.SourceReference,
        "Chariot 與 Iperf3 在 TRX 測試上的差異處理邏輯？ Chariot 與 Iperf3 TRX 測試邏輯不同", "ai:q_acc9486b"));
}));

checks.Add(("Human 1428 Fix 2: RemediateTechnicalDesign adds device control op despite Connect*, adds DataRecorder ExportResults, syncs SharedInterfaces, and enriches Result model/DTO with Band & Mode", async () => { await Task.CompletedTask;
    var bp = new AiDesignBlueprint(
        "多角度自動量測", "工程師",
        new AiFlowchartAnalysis(true, "Analyzed", ["連接轉檯", "輸入測試角度", "選擇頻段", "記錄數據"], [], [], [], [], [], [], []),
        "流程", "架構",
        [
            new("TurntableAdapter", "透過 COM 口控制轉檯", "Connect, Rotate, Home", "COM", "獨立", "待查證", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "ITurntablePort", CoveredCapabilities = ["cap_01"] },
            new("DataRecorder", "記錄與匯出測試數據", "SaveResult, ExportData", "InMemoryStore", "獨立", "待查證", "Internal") { ModuleRole = "DataProcessing", SharedInterface = "IRecorderPort", CoveredCapabilities = ["cap_02"] }
        ],
        "模組化", "無", [], [], [])
    {
        RequiredCapabilities = [
            new("cap_01", "COM口連接與轉檯控制", "流程圖", true, "COM -> 角度", "COM口、轉檯設備", "重試", "可控制角度", false),
            new("cap_02", "測試數據記錄", "流程圖", true, "Result -> 報告", "無", "提示錯誤", "可匯出結果", false)
        ],
        SharedInterfaces = [
            new("ITurntablePort", "轉檯控制", "ConnectTurntable(comPort: String) -> Result<Bool>", ["TurntableAdapter"], "可替換", ["轉檯具體指令集"]),
            new("IRecorderPort", "結果記錄", "RecordResult(result: TestResultDto) -> Result<Bool>", ["DataRecorder"], "可替換", [])
        ],
        EnumContracts = [
            new("enum_01", "FrequencyBand", ["2.4G", "5G", "6G"], "流程圖"),
            new("enum_02", "TrafficMode", ["TX", "RX", "TRX"], "流程圖")
        ],
        CoreDataModels = [
            new("TestPointResult", "PointId: String, Angle: Int, Rssi: Double, Throughput: Double", "獨立", "Rssi -100~0")
        ],
        DtoContracts = [
            new("dto_01", "TestResultDto", [new("PointId", "String", true, ""), new("Angle", "Int32", true, ""), new("Throughput", "Double", true, "")], "cap_02")
        ],
        OperationContracts = [
            new("op_01", "TurntableAdapter", "ConnectTurntable", "Operator", [new("comPort", "String", true)], "Result<Bool>", ["COM_FAIL"], "Com", true, "cap_01", ["cap_01"]),
            new("op_02", "DataRecorder", "RecordResult", "Operator", [new("result", "TestResultDto", true)], "Result<Bool>", ["REC_FAIL"], "Rec", false, "cap_02", ["cap_02"])
        ],
        ErrorCodeCatalog = [
            new("COM_FAIL", "COM口連線失敗", "Hardware", true, "檢查COM口", "cap_01"),
            new("REC_FAIL", "記錄失敗", "System", false, "檢查記憶體", "cap_02"),
            new("IDEMPOTENCY_KEY_COLLISION", "IDEMPOTENCY_KEY_COLLISION", "Conflict", false, "請勿重複送出", "系統")
        ]
    };
    var rem = DesignContractConsistencyValidator.RemediateTechnicalDesign(bp, "多角度自動量測");
    // 1. TurntableAdapter MUST get SetTestAngle despite ConnectTurntable existing, AND ITurntablePort MUST include SetTestAngle!
    Assert(rem.OperationContracts.Any(o => o.OwnerModule == "TurntableAdapter" && o.Name == "SetTestAngle"));
    Assert(rem.SharedInterfaces.Single(s => s.InterfaceName == "ITurntablePort").ContractOperations.Contains("SetTestAngle"));
    // 2. DataRecorder MUST get ExportResults AND IRecorderPort MUST include ExportResults!
    Assert(rem.OperationContracts.Any(o => o.OwnerModule == "DataRecorder" && o.Name == "ExportResults"));
    Assert(rem.SharedInterfaces.Single(s => s.InterfaceName == "IRecorderPort").ContractOperations.Contains("ExportResults"));
    // 3. TestPointResult & TestResultDto MUST carry Band & Mode identifying fields!
    var tpr = rem.CoreDataModels.Single(m => m.EntityName == "TestPointResult");
    Assert(tpr.KeyFields.Contains("Band: Enum(FrequencyBand)") && tpr.KeyFields.Contains("Mode: Enum(TrafficMode)"));
    var trDto = rem.DtoContracts.Single(d => d.Name == "TestResultDto");
    Assert(trDto.Fields.Any(f => f.Name == "Band") && trDto.Fields.Any(f => f.Name == "Mode"));
    // 4. Circular IDEMPOTENCY_KEY_COLLISION meaning normalized & 0 blocking findings!
    var idemErr = rem.ErrorCodeCatalog.Single(e => e.Code == "IDEMPOTENCY_KEY_COLLISION");
    Assert(!idemErr.Meaning.Equals(idemErr.Code, StringComparison.OrdinalIgnoreCase));
    var findings = DesignContractConsistencyValidator.Validate(rem);
    Assert(!findings.Any(f => f.IsBlocking));
}));

checks.Add(("Human 1428 Fix 3: DesignPreparation selects newly-inserted ProposalId by beforeIds diff instead of random-UUID Last()", async () => { await Task.CompletedTask;
    var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    var dp = File.ReadAllText(Path.Combine(repoRoot, "src", "Modules", "Design", "Application", "DesignPreparation.cs"));
    var gw = File.ReadAllText(Path.Combine(repoRoot, "src", "Modules", "Reviews", "Application", "Gate1Workflow.cs"));
    Assert(dp.Contains("var preAddIds=d.Proposals.Select(x=>x.ProposalId).ToHashSet();", StringComparison.Ordinal));
    Assert(dp.Contains("d.Proposals.FirstOrDefault(x=>!preAddIds.Contains(x.ProposalId))", StringComparison.Ordinal));
    Assert(gw.Contains("BlocksStepAdvanceForScope(", StringComparison.Ordinal));
    Assert(gw.Contains("Self-heal stale ProposalIds against current AiReport.DesignBlueprint", StringComparison.Ordinal));
}));

checks.Add(("Human 1428 Fix 4: Step 3 UI removes duplicate flowchart block, hides stale QualityGate blocking cards behind drawer, and shows scope-honest defer labels", async () => { await Task.CompletedTask;
    var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    var razor = File.ReadAllText(Path.Combine(repoRoot, "src", "AI.SQG.Host", "Components", "GuidedDesign.razor"));
    // Exactly 1 flowchart card id on Step 3 (duplicate horizontal summary removed!)
    var fcIdCount = System.Text.RegularExpressions.Regex.Matches(razor, @"id=""step3-flowchart-understanding""").Count;
    Assert(fcIdCount == 1, $"Expected exactly 1 step3-flowchart-understanding, found {fcIdCount}");
    Assert(!razor.Contains("<h2>1. 完整流程圖理解結果</h2>", StringComparison.Ordinal));
    // Stale Quality Gate is NOT rendered as active blocking findings!
    Assert(razor.Contains("id=\"stale-quality-gate-notice\"", StringComparison.Ordinal));
    Assert(razor.Contains("id=\"expired-quality-gate-history\"", StringComparison.Ordinal));
    Assert(razor.Contains("@if (qgCurrent && qg is not null)", StringComparison.Ordinal));
    // Honest scope-aware radio labels
    Assert(razor.Contains("外部實機規格待補（不阻擋核心模擬開發）", StringComparison.Ordinal));
    Assert(razor.Contains("此為本版核心必要決策，留待後續將阻擋進入步驟 4", StringComparison.Ordinal));
}));


checks.Add(("Web Form & Sync Fix 1: ReconcileCapabilityMappings links Orchestrator + SharedInterface Adapters via CapabilityIds while staying Fail-Closed on placeholder contracts", () => {
    var fc = new AiFlowchartAnalysis(false, "TextOnly", ["A", "B"], ["1. Run"], [], ["In -> Out"], ["DeviceA"], [], [], []);
    var bp = new AiDesignBlueprint(
        "測試流程編排", "執行多步驟測試", fc, "編排+適配器", "Orch -> IDevPort -> DevAdapter",
        [
            new("FlowOrchestrator", "編排多點位測試流程", "RunFlow(Cfg)->Res", "IDevPort", "編排", "無", "Internal") { ModuleRole = "Orchestrator", CoveredCapabilities = ["cap_flow"] },
            new("DevAdapter", "控制外部設備", "SetTarget(Angle)->Res", "無", "隔離外部設備", "無", "Internal") { ModuleRole = "ExternalAdapter", ExternalTechnology = "DeviceA", CoveredCapabilities = ["cap_dev"] }
        ],
        "無", "錯誤碼", ["T1"], ["AT-1"], [])
    {
        RequiredCapabilities = [
            new("cap_flow", "多點位測試流程", "需求", true, "Cfg -> Res", "DeviceA", "重試", "成功", false),
            new("cap_dev", "設備控制", "需求", true, "Angle -> Res", "DeviceA", "重試", "成功", false)
        ],
        SharedInterfaces = [new("IDevPort", "設備控制介面", "SetTarget(Angle)->Res", ["DevAdapter"], "DeviceA", [])],
        CapabilityMappings = [
            new("cap_flow", "多點位測試流程", "FlowOrchestrator", [], "FlowOrchestrator.RunFlow", "成功", "Partial", "stale partial"),
            new("cap_dev", "設備控制", "DevAdapter", [], "DevAdapter.SetTarget", "成功", "Covered", "")
        ],
        OperationContracts = [
            new("op_flow", "FlowOrchestrator", "RunFlow", "系統", [], "Res", ["ERR_FAIL"], "Session", true, "需求與能力清單", ["cap_flow"]),
            new("op_dev", "DevAdapter", "SetTarget", "系統", [], "Res", ["ERR_FAIL"], "Session", true, "需求與能力清單", ["cap_dev"])
        ]
    };
    var rem = DesignContractConsistencyValidator.RemediateTechnicalDesign(bp, "測試流程編排");
    var mFlow = rem.CapabilityMappings.Single(x => x.CapabilityId == "cap_flow");
    Assert(mFlow.CoverageStatus == "Covered" && mFlow.CollaboratingModules.Contains("DevAdapter", StringComparer.OrdinalIgnoreCase));

    var bpPlaceholder = bp with {
        SuggestedModules = bp.SuggestedModules.Select(m => m.Name == "DevAdapter" ? m with { InterfaceContract = "待補" } : m).ToArray()
    };
    var remPh = DesignContractConsistencyValidator.RemediateTechnicalDesign(bpPlaceholder, "測試流程編排");
    Assert(remPh.CapabilityMappings.Single(x => x.CapabilityId == "cap_dev").CoverageStatus == "Partial");
    return Task.CompletedTask;
}));

checks.Add(("Web Form & Sync Fix 2: QualityGate deterministic cross-check downgrades LLM SpecGap claiming Partial on already C#-verified Covered capability while preserving genuine blockers", async () => {
    var store = new InMemoryArtifactStore();
    var pid = new ProjectId(Guid.NewGuid());
    var iid = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("多步驟裝置控制系統");
    var reqId = Guid.NewGuid();
    var reqKey = store.Put(pid.Value, iid, reqId, ".txt", reqBytes);
    var reqDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var giBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        schemaVersion = "ai-quality-gate-input/1.0",
        designScope = "CoreWithMockableExternals",
        requirementText = "多步驟裝置控制系統",
        selectedModules = new[] {
            new { name = "FlowOrchestrator", moduleRole = "Orchestrator", interfaceContract = "RunFlow(string)->bool", responsibilityAndDependencies = "編排｜角色：Orchestrator｜相依關係：IDevPort", declaredSharedInterface = "", declaredDependencies = "IDevPort" },
            new { name = "DevAdapter", moduleRole = "ExternalAdapter", interfaceContract = "SetTarget(int)->bool", responsibilityAndDependencies = "控制設備｜角色：ExternalAdapter", declaredSharedInterface = "IDevPort", declaredDependencies = "" }
        },
        sharedInterfaces = new[] { new { interfaceName = "IDevPort", businessPurpose = "設備控制", methodContract = "SetTarget(int)->bool", concreteAdapters = new[] { "DevAdapter" } } },
        requiredCapabilities = new[] {
            new { id = "cap_flow", name = "多點位測試流程", isCore = true, sourceEvidence = "需求", inputsAndOutputs = "Cfg -> Res", externalDependency = "無", errorAndRecoveryBehavior = "重試", acceptanceCriteria = "成功", hasUnresolvedBusinessRule = false }
        },
        capabilityMappings = new[] {
            new { capabilityId = "cap_flow", capabilityName = "多點位測試流程", primaryModule = "FlowOrchestrator", collaboratingModules = new[] { "DevAdapter" }, interfaceContract = "FlowOrchestrator.RunFlow", acceptanceTest = "成功", coverageStatus = "Covered", remediationProposal = "" }
        },
        requiredAtomicOperations = new[] {
            new { id = "aop_flow", name = "執行多點位測試流程 RunFlow", capabilityId = "cap_flow", description = "執行流程", actorOrRole = "系統", targetModule = "FlowOrchestrator", isCore = true, hasUnresolvedRule = false, sourceEvidence = "需求" }
        },
        operationContracts = new[] {
            new { id = "op_flow", ownerModule = "FlowOrchestrator", name = "RunFlow", actorOrRole = "系統", parameters = Array.Empty<object>(), returnType = "bool", errorCodes = Array.Empty<string>(), idempotencyScope = "Session", isAsync = true, sourceEvidence = "需求", capabilityIds = new[] { "cap_flow" }, atomicOperationId = "aop_flow" }
        }
    });
    var giId = Guid.NewGuid();
    var giKey = store.Put(pid.Value, iid, giId, ".json", giBytes);
    var giDig = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(giBytes));
    var req = new AiAnalysisRequest(iid, pid, AiAnalysisTask.DesignQualityGate, [
        new(pid, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDig, "text/plain", "ReadSuccess"),
        new(pid, giId, AiInputKind.DocumentText, new("phase1-dev", giKey), giDig, "application/json", "ReadSuccess")
    ]);
    var staleLlmJson = System.Text.Json.JsonSerializer.Serialize(new {
        verdict = "NEEDS_REVISION",
        verdictSummary = "LLM emitted stale Partial claim.",
        moduleOverlaps = Array.Empty<object>(),
        answerConsistencyFindings = Array.Empty<object>(),
        specGaps = new[] {
            new { category = "Interface", severity = "High", title = "cap_flow 實作邊界不明", blockingReason = "cap_flow 覆蓋狀態為 Partial，未指定負責模組", concreteFix = "指定負責模組", evidenceSource = "舊草稿", isBlocking = true }
        },
        capabilityCoverageFindings = Array.Empty<object>(),
        reuseVerificationAssessment = "僅依授權目錄檢視。",
        blockingReasons = new[] { "cap_flow 覆蓋狀態為 Partial" },
        recommendedNextActions = Array.Empty<string>()
    });
    var adapter = new DgxOllamaAiAnalysis(store, dgxCfg, new StubHttpHandler(System.Net.HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new {
        model = "qwen3.8:27b", done = true, done_reason = "stop", message = new { role = "assistant", content = staleLlmJson }
    })));
    var res = await adapter.AnalyzeAsync(req, CancellationToken.None);
    Assert(res.Status == AdapterStatus.Completed);
    var rep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(store.Read(res.Artifacts[0].Location.ObjectKey, res.Artifacts[0].Digest))!;
    Assert(rep.QualityGate!.CapabilityCoverageFindings.Single().CoverageStatus == "Covered");
    Assert(!rep.QualityGate.SpecGaps.Single().IsBlocking);
    Assert(rep.QualityGate.Verdict != "NEEDS_REVISION");
}));

checks.Add(("Web Form & Sync Fix 3: GuidedDesign single-action form contract, Program.cs conflict guard, DesignPreparation answer-pending ProposalIds sync, and Gate1Workflow SetEquals + bounded remediation", () => {
    var rootDir = new DirectoryInfo(AppContext.BaseDirectory);
    while (rootDir is not null && !File.Exists(Path.Combine(rootDir.FullName, "AI-SQG.sln"))) rootDir = rootDir.Parent;
    Assert(rootDir is not null);
    var razor = File.ReadAllText(Path.Combine(rootDir!.FullName, "src/AI.SQG.Host/Components/GuidedDesign.razor"));
    var hostProg = File.ReadAllText(Path.Combine(rootDir.FullName, "src/AI.SQG.Host/Program.cs"));
    var prepCs = File.ReadAllText(Path.Combine(rootDir.FullName, "src/Modules/Design/Application/DesignPreparation.cs"));
    var wfCs = File.ReadAllText(Path.Combine(rootDir.FullName, "src/Modules/Reviews/Application/Gate1Workflow.cs"));
    Assert(razor.Contains("name=\"defaultStepAction\" value=\"save\"") && !razor.Contains("<input type=\"hidden\" name=\"stepAction\" value=\"save\""));
    Assert(hostProg.Contains("stepActVals.Length>1") && hostProg.Contains("V(\"defaultStepAction\")"));
    Assert(prepCs.Contains("edit.ProposalIds is {Length:>0}"));
    Assert(wfCs.Contains(".ToHashSet().SetEquals(") && wfCs.Contains("TryPersistTechnicalRemediationPass") && wfCs.Contains("TechnicalRemediationPersisted"));
    return Task.CompletedTask;
}));

checks.Add(("Step 4 UI/Backend Parity: GuidedDesign Step 4 s4BlockingQs uses BlocksStepAdvanceForScope (matching Step 3 & ConfirmEngineering) and binds both checkboxes to step4BlockedByGate", () => {
    var rootDir = new DirectoryInfo(AppContext.BaseDirectory);
    while (rootDir is not null && !File.Exists(Path.Combine(rootDir.FullName, "AI-SQG.sln"))) rootDir = rootDir.Parent;
    Assert(rootDir is not null);
    var razor = File.ReadAllText(Path.Combine(rootDir!.FullName, "src/AI.SQG.Host/Components/GuidedDesign.razor"));
    var s4Idx = razor.IndexOf("var s4BlockingQs =", StringComparison.Ordinal);
    Assert(s4Idx > 0);
    var s4Chunk = razor.Substring(s4Idx, 600);
    Assert(s4Chunk.Contains("BlocksStepAdvanceForScope(q, State.DesignScope, s4Bp!)"));
    Assert(!s4Chunk.Contains("q.BlocksConfirmation"));
    Assert(razor.Contains("name=\"acknowledgeRisks\" required disabled=\"@step4BlockedByGate\""));
    return Task.CompletedTask;
}));

checks.Add(("Exception Closure 1: Generic sentinel-vs-range (-999 vs 0..100) and continue-vs-abort StateLifecycle contradictions are detected and incrementally reconciled without altering unrelated contracts", async () => {
    await Task.Yield();
    var bp = new AiDesignBlueprint(
        "冷鏈監控與出貨紀錄系統",
        "冷鏈倉庫監測",
        new AiFlowchartAnalysis(true, "ReadSuccess", ["讀取溫度感測器", "記錄溫度", "產生報表"], ["讀取->記錄->報表"], ["溫度超標警示"], ["TempReading"], ["Modbus"], [
            "溫度感測器讀取失敗或數值異常（如-999）的處理。"
        ], [], []),
        "批次監測",
        "分層架構",
        [
            new AiSuggestedModule("TempMonitorOrchestrator", "協調冷鏈監測流程", "ITempMonitor", "ITempSensorPort", "核心編排", "N/A", "Internal") { ModuleRole = "Orchestrator", CoveredCapabilities = ["cap_01"] },
            new AiSuggestedModule("TempSensorAdapter", "讀取感測器溫度", "ITempSensorPort", "", "獨立感測器介面", "N/A", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "ITempSensorPort", ExternalTechnology = "Modbus", CoveredCapabilities = ["cap_01"] }
        ],
        "模組隔離",
        "異常安全",
        ["建立模組"],
        ["模擬感測器回傳異常時維持一致狀態"],
        [])
    {
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "溫度感測器讀值與異常處理", "需求1", true, "SensorId -> TempReading", "Modbus", "讀取失敗處理", "正確處理", false)],
        CapabilityMappings = [new AiCapabilityModuleMapping("cap_01", "溫度感測器讀值與異常處理", "TempSensorAdapter", ["TempMonitorOrchestrator"], "ReadTemp", "讀值", "Covered")],
        SharedInterfaces = [new AiSharedInterfaceContract("ITempSensorPort", "溫度感測抽象", "ReadTemp(string id) -> Result<double>", ["TempSensorAdapter"], "可抽換感測器", [])],
        CoreDataModels = [new AiDataModelSpec("TempRecord", "BatchId: string, Temperature: double", "無", "Temperature 範圍 0 到 100")],
        StateLifecycles = [new AiStateLifecycleSpec("MonitorSession", ["IDLE", "READING", "COMPLETED", "FAILED"], ["READING -> FAILED"], "失敗轉入 FAILED") {
            Id = "sl_01",
            Transitions = [new AiStateTransition("READING", "FAILED", "TempReadFail", "讀值失敗")]
        }],
        OperationContracts = [
            new AiOperationContract("op_01", "TempSensorAdapter", "ReadTemp", "System", [new AiParameterSpec("sensorId", "string", true)], "Result<double>", ["TEMP_READ_FAILED"], "None", true, "需求1", ["cap_01"]),
            new AiOperationContract("op_99", "TempMonitorOrchestrator", "PingHealth", "System", [], "bool", [], "None", true, "需求1", ["cap_01"])
        ],
        ErrorCodeCatalog = [new AiErrorCodeSpec("TEMP_READ_FAILED", "ExternalTool", "感測器讀取失敗", true, "返回 -999 並記錄錯誤值後繼續執行", "需求1")],
        AcceptanceAssertions = [new AiAcceptanceAssertionSpec("ac_01", "cap_01", "感測器無回應", "呼叫 ReadTemp", "返回 -999 並記錄錯誤", "TEMP_READ_FAILED", "需求1")]
    };
    var active = new[] { "TempMonitorOrchestrator", "TempSensorAdapter" };

    // Before remediation: MUST detect BOTH sentinel-vs-range AND continue-vs-abort contradictions and BLOCK!
    var before = DesignContractConsistencyValidator.EvaluateExceptionPathResolutions(bp, active, [], DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals);
    Assert(before.Length == 1, $"Expected 1 resolution, got {before.Length}");
    Assert(before[0].StatusCode == "TechnicalGapPending" && before[0].BlocksProgression, $"Expected blocking TechnicalGapPending before remediation, got {before[0].StatusCode}");
    Assert(before[0].BlockingReason.Contains("矛盾"), $"Expected contradiction detail, got: {before[0].BlockingReason}");

    // Incremental remediation: reconciles Temperature to nullable double? + TemperatureValid/TemperatureErrorCode & clarifies StateLifecycle
    var fixedBp = DesignContractConsistencyValidator.RemediateTechnicalDesign(bp, "冷鏈監控與出貨紀錄系統", []);
    var fixedModel = fixedBp.CoreDataModels.First(m => m.EntityName == "TempRecord");
    Assert(fixedModel.KeyFields.Contains("Temperature: double?") && fixedModel.KeyFields.Contains("TemperatureValid: bool"), $"Expected nullable Temperature reconciliation, got: {fixedModel.KeyFields}");
    Assert(fixedBp.OperationContracts.Any(o => o.Id == "op_99" && o.Name == "PingHealth"), "Unrelated op_99 must remain intact");

    var after = DesignContractConsistencyValidator.EvaluateExceptionPathResolutions(fixedBp, active, [], DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals);
    Assert(after.Length == 1 && !after[0].BlocksProgression && after[0].StatusCode is "AiResolved" or "ExternalSpecPending",
        $"Expected non-blocking resolved status after remediation under Mock scope, got {after[0].StatusCode}: {after[0].BlockingReason}");

    // Under FullIntegration, ExternalAdapter exception path MUST still block!
    var afterFull = DesignContractConsistencyValidator.EvaluateExceptionPathResolutions(fixedBp, active, [], DesignMaturityGateEvaluator.ScopeFullLiveIntegrationRequired);
    Assert(afterFull[0].BlocksProgression, "ExternalAdapter exception path must still block under FullIntegration");
}));

checks.Add(("Exception Closure 2: Generic retry interruption, timeout/stuck, and multi-source format standardization gaps remediate incrementally with executable assertions", async () => {
    await Task.Yield();
    var bp = new AiDesignBlueprint(
        "跨物流商出貨與金流回呼整合",
        "物流與金流整合",
        new AiFlowchartAnalysis(true, "ReadSuccess", ["呼叫金流扣款", "查詢物流追蹤", "輸出統一帳單"], ["扣款->追蹤->帳單"], ["扣款失敗分支"], ["ShipmentResult"], ["Webhook", "PLC"], [
            "金流 Webhook 連線中斷的重試機制。",
            "掃描閘門馬達卡住或逾時的處理機制。",
            "DHL 與 FedEx 物流追蹤結果的標準化格式定義。"
        ], [], []),
        "出貨流程",
        "介面隔離架構",
        [
            new AiSuggestedModule("PaymentWebhookAdapter", "處理金流 Webhook 扣款與回呼", "IPaymentPort", "", "獨立金流介面", "N/A", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "IPaymentPort", ExternalTechnology = "Webhook", CoveredCapabilities = ["cap_01"] },
            new AiSuggestedModule("GateMotorAdapter", "控制掃描閘門馬達定位", "IGateMotorPort", "", "獨立閘門介面", "N/A", "Internal") { ModuleRole = "ExternalAdapter", SharedInterface = "IGateMotorPort", ExternalTechnology = "PLC", CoveredCapabilities = ["cap_02"] },
            new AiSuggestedModule("TrackingNormalizer", "彙整 DHL 與 FedEx 物流追蹤結果並輸出報表", "ITrackingNormalizer", "", "統一報表輸出", "N/A", "Internal") { ModuleRole = "DataProcessing", CoveredCapabilities = ["cap_03"] }
        ],
        "模組獨立",
        "異常安全",
        ["建立模組"],
        ["金流與物流隔離測試"],
        [])
    {
        RequiredCapabilities = [
            new AiRequiredCapability("cap_01", "金流扣款", "需求1", true, "PayReq -> PayRes", "Webhook", "中斷處理", "成功", false),
            new AiRequiredCapability("cap_02", "閘門馬達控制", "需求2", true, "Pos -> Ack", "PLC", "卡住處理", "定位", false),
            new AiRequiredCapability("cap_03", "跨物流結果彙整", "需求3", true, "Raw -> Report", "DHL, FedEx", "格式一致", "輸出報表", false)
        ],
        CapabilityMappings = [
            new AiCapabilityModuleMapping("cap_01", "金流扣款", "PaymentWebhookAdapter", [], "SendPayment", "扣款", "Covered"),
            new AiCapabilityModuleMapping("cap_02", "閘門馬達控制", "GateMotorAdapter", [], "MoveGate", "移動", "Covered"),
            new AiCapabilityModuleMapping("cap_03", "跨物流結果彙整", "TrackingNormalizer", [], "ExportTracking", "報表", "Covered")
        ],
        SharedInterfaces = [
            new AiSharedInterfaceContract("IPaymentPort", "金流抽象", "SendPayment(PayReq) -> PayRes", ["PaymentWebhookAdapter"], "可抽換", []),
            new AiSharedInterfaceContract("IGateMotorPort", "閘門抽象", "MoveGate(int pos) -> bool", ["GateMotorAdapter"], "可抽換", [])
        ],
        CoreDataModels = [new AiDataModelSpec("ShipmentResult", "OrderId: string, Status: string", "無", "OrderId 不可為空")],
        OperationContracts = [
            new AiOperationContract("op_01", "PaymentWebhookAdapter", "SendPayment", "System", [new AiParameterSpec("req", "PayReq", true)], "PayRes", ["PAY_FATAL"], "None", true, "需求1", ["cap_01"]),
            new AiOperationContract("op_02", "GateMotorAdapter", "MoveGate", "System", [new AiParameterSpec("pos", "int", true)], "bool", ["GATE_POS_ERR"], "None", true, "需求2", ["cap_02"]),
            new AiOperationContract("op_03", "TrackingNormalizer", "ExportTracking", "System", [new AiParameterSpec("items", "ShipmentResult[]", true)], "string", [], "None", true, "需求3", ["cap_03"])
        ],
        ErrorCodeCatalog = [
            new AiErrorCodeSpec("PAY_FATAL", "ExternalTool", "金流端無法啟動", false, "直接終止", "需求1"),
            new AiErrorCodeSpec("GATE_POS_ERR", "ExternalTool", "閘門位置錯誤", true, "記錄錯誤", "需求2")
        ],
        AcceptanceAssertions = []
    };
    var active = new[] { "PaymentWebhookAdapter", "GateMotorAdapter", "TrackingNormalizer" };

    // Before remediation: ALL 3 must block (missing retryable error / missing executable assertions / missing unified schema fields)
    var before = DesignContractConsistencyValidator.EvaluateExceptionPathResolutions(bp, active, [], DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals);
    Assert(before.Length == 3 && before.All(r => r.BlocksProgression && r.StatusCode == "TechnicalGapPending"),
        $"Expected all 3 gaps to block before remediation, got: {string.Join(", ", before.Select(x => $"{x.Id}:{x.StatusCode}"))}");

    // Incremental remediation: adds retryable error code, assertions, and standardization fields/invariant
    var fixedBp = DesignContractConsistencyValidator.RemediateTechnicalDesign(bp, "跨物流商出貨與金流回呼整合", []);
    var after = DesignContractConsistencyValidator.EvaluateExceptionPathResolutions(fixedBp, active, [], DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals);
    Assert(after.Length == 3 && after.All(r => !r.BlocksProgression),
        $"Expected all 3 gaps resolved under Mock scope, got: {string.Join("; ", after.Select(x => $"{x.Id}:{x.StatusCode}:{x.BlockingReason}"))}");
    Assert(after[0].StatusCode == "ExternalSpecPending" && after[0].LinkedErrorCodes.Any(c => c.Contains("INTERRUPTED_RETRY")) && after[0].LinkedAssertionIds.Length > 0, "Payment retry gap must bind retryable error + assertion");
    Assert(after[1].StatusCode == "ExternalSpecPending" && after[1].LinkedAssertionIds.Length > 0, "Gate motor stuck gap must bind assertion");
    Assert(after[2].StatusCode == "AiResolved" && after[2].OwnerModule.Contains("TrackingNormalizer") && after[2].LinkedAssertionIds.Length > 0, "Tracking normalization gap must be AiResolved by TrackingNormalizer with assertion");
    Assert(fixedBp.CoreDataModels.First(m => m.EntityName == "ShipmentResult").KeyFields.Contains("SchemaVersion"), "ShipmentResult must include SchemaVersion");
}));

checks.Add(("Exception Closure 3: Anti-fake-complete guardrails keep unowned gaps TechnicalGapPending, core business gaps CoreBusinessPending, and verify Step 3/Step 4 UI + MD table parity", async () => {
    await Task.Yield();
    var bp = new AiDesignBlueprint(
        "倉儲排程服務",
        "倉儲排程",
        new AiFlowchartAnalysis(true, "ReadSuccess", ["接收訂單", "分配庫存"], ["接收->分配"], ["缺貨分支"], ["Alloc"], [], [
            "KafkaBroker 叢集斷線與訊息重送處理。",
            "庫存不足時是否允許部分出貨的規則。"
        ], [], []),
        "庫存分配",
        "單體服務",
        [new AiSuggestedModule("InventoryService", "管理庫存分配與鎖定", "IInventoryService", "", "核心邏輯", "N/A", "Internal") { ModuleRole = "CoreImplementation", CoveredCapabilities = ["cap_01"] }],
        "簡潔設計",
        "庫存安全",
        ["建立服務"],
        ["正常分配"],
        [])
    {
        ClarifyingQuestions = [new AiClarifyingQuestion("q_partial", "庫存不足時是否允許部分出貨？", "影響核心訂單分配規則", "缺貨分支") { BlocksConfirmation = true, Options = ["允許部分出貨", "整單保留等待補貨"] }],
        RequiredCapabilities = [new AiRequiredCapability("cap_01", "庫存分配", "需求1", true, "Order -> Alloc", "無", "缺貨處理", "分配成功", false)],
        CapabilityMappings = [new AiCapabilityModuleMapping("cap_01", "庫存分配", "InventoryService", [], "Allocate", "分配", "Covered")],
        OperationContracts = [new AiOperationContract("op_01", "InventoryService", "Allocate", "System", [new AiParameterSpec("orderId", "string", true)], "bool", ["OUT_OF_STOCK"], "None", true, "需求1", ["cap_01"])],
        ErrorCodeCatalog = [new AiErrorCodeSpec("OUT_OF_STOCK", "BusinessRule", "庫存不足", false, "回傳缺貨", "需求1")],
        AcceptanceAssertions = [new AiAcceptanceAssertionSpec("ac_01", "cap_01", "庫存不足", "呼叫 Allocate", "回傳 OUT_OF_STOCK", "OUT_OF_STOCK", "需求1")]
    };
    var active = new[] { "InventoryService" };

    // Remediate MUST NOT fabricate a KafkaBroker module!
    var fixedBp = DesignContractConsistencyValidator.RemediateTechnicalDesign(bp, "倉儲排程服務", []);
    Assert(!fixedBp.SuggestedModules.Any(m => m.Name.Contains("Kafka", StringComparison.OrdinalIgnoreCase)), "Remediate MUST NEVER fabricate missing modules for unowned exception paths");

    var res = DesignContractConsistencyValidator.EvaluateExceptionPathResolutions(fixedBp, active, [], DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals);
    Assert(res.Length == 2);
    Assert(res[0].StatusCode == "TechnicalGapPending" && res[0].BlocksProgression, $"Unowned KafkaBroker gap must stay Fail-Closed TechnicalGapPending, got {res[0].StatusCode}");
    Assert(res[1].StatusCode == "CoreBusinessPending" && res[1].BlocksProgression && res[1].LinkedQuestionId == "q_partial", $"Unanswered core business gap must stay CoreBusinessPending, got {res[1].StatusCode}");

    // Verify CHECK 10 in ValidateWithCoverage emits Blocking findings for both
    var (detFindings, _) = DesignContractConsistencyValidator.ValidateWithCoverage(
        fixedBp, [new ContractModuleRef("InventoryService", "CoreImplementation", "IInventoryService", "", "IInventoryService")], [], "倉儲排程服務", null, DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, null);
    Assert(detFindings.Any(f => f.Category == "UnresolvedExceptionPath" && f.IsBlocking && f.Location.Contains("EX-01")), "CHECK 10 must emit Blocking finding for EX-01 TechnicalGapPending");
    Assert(detFindings.Any(f => f.Category == "UnresolvedExceptionPath" && f.IsBlocking && f.Location.Contains("EX-02")), "CHECK 10 must emit Blocking finding for EX-02 CoreBusinessPending");

    // Verify MD Section 3 table + Step 3/Step 4 UI hooks exist
    var aiRep = new AiAnalysisReport("ai-analysis-report/1.0", "d9", "DGX-Ollama", "qwen3.8:27b", AiAnalysisTask.Design, DateTimeOffset.UtcNow, []) { DesignBlueprint = fixedBp };
    var md = AiReadySpecBuilder.Build(new AiReadySpecInput(
        "WarehouseSample", 1, "Draft", Guid.NewGuid().ToString(), null, new string('a', 64),
        null, null, "倉儲排程服務", null, DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals, DateTimeOffset.UtcNow,
        aiRep, new string('b', 64), false, null, null, null,
        [new AdoptedModuleSpec("InventoryService", "本案專用（Internal）", "IInventoryService", "", "N/A", "核心邏輯")], [], [], []));
    Assert(md.Contains("異常與缺漏處理對照表") && md.Contains("技術設計尚未完成") && md.Contains("核心業務待確認"), "MD Section 3 must include exception resolution table with exact canonical statuses");

    var rootDir = new DirectoryInfo(AppContext.BaseDirectory);
    while (rootDir is not null && !File.Exists(Path.Combine(rootDir.FullName, "AI-SQG.sln"))) rootDir = rootDir.Parent;
    var razor = File.ReadAllText(Path.Combine(rootDir!.FullName, "src/AI.SQG.Host/Components/GuidedDesign.razor"));
    Assert(razor.Contains("id=\"step3-exception-resolution-table\"") && razor.Contains("s4BlockingExPaths"), "GuidedDesign.razor must render Step 3 table and enforce Step 4 exception-closure parity");
}));

checks.Add(("Exception Plain UI & Supplement Entry: Step 3 renders all 7 plain-Chinese columns, hides Port/Adapter/ErrorCode inside collapsed technical drawer, provides pre-seal text+attachment supplement forms, and post-seal new-version entry", async () => {
    await Task.Yield();
    var rootDir = new DirectoryInfo(AppContext.BaseDirectory);
    while (rootDir is not null && !File.Exists(Path.Combine(rootDir.FullName, "AI-SQG.sln"))) rootDir = rootDir.Parent;
    Assert(rootDir is not null);
    var razor = File.ReadAllText(Path.Combine(rootDir!.FullName, "src/AI.SQG.Host/Components/GuidedDesign.razor"));
    var guide = File.ReadAllText(Path.Combine(rootDir.FullName, "src/AI.SQG.Host/ExceptionPathPlainGuide.cs"));

    // All 7 required plain-Chinese columns in Step 3 table
    foreach (var col in new[] { "原始異常情境", "AI 建議的實際處理方式", "目前完成狀態", "尚需提供哪些資料", "應由誰提供", "何時需要提供", "補充規格／上傳文件" })
        Assert(razor.Contains($"<th>{col}</th>"), $"Step 3 exception table missing column: {col}");

    // Technical evidence stays inside default-collapsed <details> (NOT open)
    Assert(razor.Contains("<details class=\"drawer mt-8\" id=\"step3-exception-tech-evidence\">"), "Technical evidence drawer must be collapsed by default");

    // Pre-seal supplement reuses existing /work-actions/prepare (answer-pending) and /work-actions/attachment
    Assert(razor.Contains("id=\"ex-supplement-@row.Id\"") && razor.Contains("answer.@row.SupplementAnswerKey"), "Pre-seal text supplement must reuse existing answer-pending");
    Assert(razor.Contains("不會在未確認實機規格前自動標示為已完成"), "Supplement drawer must honestly state it does not auto-mark complete");

    // Post-seal follow-up card reuses existing /work-actions/new-design-version
    Assert(razor.Contains("id=\"sealed-external-spec-followup\"") && razor.Contains("取得實機規格後建立新版本補充"), "Post-seal view must provide new-design-version entry for pending external specs");

    // Zero Indoor hardcoding in ExceptionPathPlainGuide.cs
    foreach (var bad in new[] { "Indoor", "IxChariot", "Iperf3", "Turntable", "RSSI" })
        Assert(!guide.Contains(bad, StringComparison.OrdinalIgnoreCase), $"ExceptionPathPlainGuide.cs must NOT hardcode {bad}");
}));



// Task 1 (Non-Indoor Cold-Chain Sensor): StateMachine vs ErrorCode continue-on-single-point consistency
checks.Add(("Task 1 (Cold-Chain Sensor Non-Indoor): StateMachine continue-vs-fatal transitions, AllowedTransitions & assertions reconciled cleanly", async () =>
{
    await Task.Yield();
    var sensorBp = new AiDesignBlueprint(
        "冷鏈倉儲溫濕度巡檢自動化系統",
        "倉管人員啟動多艙點感測器巡檢並彙整冷鏈報表",
        new AiFlowchartAnalysis(true, "ReadSuccess",
            ["連線感測器", "讀取艙點溫度", "彙整批次資料", "產出報表"],
            ["連線->讀溫->彙整->報表"],
            ["溫度讀取異常時記錄缺測並繼續下一個艙點"],
            ["感測器 -> 溫度讀值 -> 報表"],
            ["感測器"],
            ["溫度感測器讀取失敗或數值異常時的處理"],
            ["單點異常記錄後繼續，連續故障中止"], []),
        "巡檢異常記錄缺測並繼續",
        "ColdChainOrchestrator 透過 ITempSensorPort 與 ReportExporter 分層協作",
        [
            new AiSuggestedModule("ColdChainOrchestrator", "協調冷鏈巡檢流程", "RunInspection", "ITempSensorPort, IBatchReporter", "流程控制", "新建", "Core") { ModuleRole = "Orchestrator", CoveredCapabilities = ["cap_01"] },
            new AiSuggestedModule("TempSensorAdapter", "讀取冷鏈感測器溫度", "ReadTemperature", "", "外部感測隔離", "新建", "Adapter") { ModuleRole = "ExternalAdapter", SharedInterface = "ITempSensorPort", CoveredCapabilities = ["cap_02"] },
            new AiSuggestedModule("BatchReporter", "輸出冷鏈報表", "ExportBatch", "", "報表處理", "新建", "Core") { ModuleRole = "DataProcessing", SharedInterface = "IBatchReporter", CoveredCapabilities = ["cap_03"] }
        ],
        "模組分層清晰", "異常記錄並安全停止", ["實作巡檢流程"], ["溫度異常時記錄並繼續"], [])
    {
        RequiredCapabilities = [
            new("cap_01", "批次巡檢流程", "流程圖", true, "艙點清單 -> 巡檢結果", "無", "單點異常繼續", "完成全部艙點巡檢", false),
            new("cap_02", "感測器溫度讀取", "流程圖", true, "艙點編號 -> 溫度數值", "感測器", "單點失敗記錄缺測並繼續", "回傳溫度讀值", false),
            new("cap_03", "冷鏈報表輸出", "流程圖", true, "巡檢結果 -> CSV", "無", "輸出失敗提示", "產出報表", false)
        ],
        SharedInterfaces = [
            new("ITempSensorPort", "抽象化溫度感測器讀取", "ReadTemperature(zoneId: string) -> Result<double>", ["TempSensorAdapter"], "任意感測器實作", []),
            new("IBatchReporter", "抽象化報表匯出", "ExportBatch(batch: InspectionBatch) -> Result<string>", ["BatchReporter"], "任意報表格式", [])
        ],
        CoreDataModels = [
            new("SensorReading", "ZoneId: string, Temperature: double?, TempValid: bool, TempErrorCode: string?, Unit: string, Timestamp: DateTime", "屬於批次", "Temperature 範圍 -40 到 80")
        ],
        OperationContracts = [
            new("op_01", "ColdChainOrchestrator", "RunInspection", "系統", [new("batchId", "Guid", true)], "Result<bool>", [], "{batchId}:Run", true, "流程圖", ["cap_01"]),
            new("op_02", "TempSensorAdapter", "ReadTemperature", "系統", [new("zoneId", "string", true)], "Result<double>", ["TEMP_READ_FAILED"], "{zoneId}:ReadTemp", true, "流程圖", ["cap_02"]),
            new("op_03", "BatchReporter", "ExportBatch", "系統", [new("batchId", "Guid", true)], "Result<string>", [], "{batchId}:Export", false, "流程圖", ["cap_03"])
        ],
        ErrorCodeCatalog = [
            new("TEMP_READ_FAILED", "感測器溫度讀取失敗", "Hardware", true, "將 Temperature 設為 null、標記 TempValid=false 並記錄錯誤碼 `TEMP_READ_FAILED`；單點異常記錄後依策略續跑下一艙點，連續不可恢復錯誤時再轉入 FAILED。", "流程圖")
        ],
        StateLifecycles = [
            new("InspectionBatch",
                ["IDLE", "TEMP_READING", "BATCH_AGGREGATION", "COMPLETED", "FAILED"],
                ["IDLE -> TEMP_READING（觸發：Start）", "TEMP_READING -> BATCH_AGGREGATION（觸發：TempReadSuccess）", "TEMP_READING -> FAILED（觸發：TempReadFail）", "BATCH_AGGREGATION -> COMPLETED（觸發：Done）"],
                "單點局部異常記錄錯誤並續跑後續步驟，僅於不可恢復時轉移至 FAILED。")
            {
                Id = "sl_cold",
                Transitions = [
                    new("IDLE", "TEMP_READING", "Start", "系統", false),
                    new("TEMP_READING", "BATCH_AGGREGATION", "TempReadSuccess", "系統", false),
                    new("TEMP_READING", "FAILED", "TempReadFail", "系統", true),
                    new("BATCH_AGGREGATION", "COMPLETED", "Done", "系統", false)
                ]
            }
        ],
        AcceptanceAssertions = [
            new("ac_01", "cap_02", "感測器單點讀取失敗", "呼叫 TempSensorAdapter.ReadTemperature", "回傳 TEMP_READ_FAILED 並將 Temperature 設為 null", "TEMP_READ_FAILED", "流程圖")
        ]
    };

    var preFindings = DesignContractConsistencyValidator.Validate(sensorBp, designScope: "CoreWithMockableExternals");
    Assert(preFindings.Any(f => f.Category == "StateMachineRecoveryContradiction" && f.IsBlocking),
        "Unguarded TEMP_READING -> FAILED transition must trigger blocking StateMachineRecoveryContradiction");

    var remBp = DesignContractConsistencyValidator.RemediateTechnicalDesign(sensorBp, "冷鏈倉儲巡檢", []);
    var sl = remBp.StateLifecycles[0];
    Assert(sl.Transitions.Any(t => t.FromState == "TEMP_READING" && t.ToState == "BATCH_AGGREGATION" && t.Trigger.Contains("SinglePointAnomalyContinue", StringComparison.OrdinalIgnoreCase)),
        "Remediated StateLifecycle must include explicit single-point anomaly continue transition");
    Assert(sl.Transitions.Any(t => t.FromState == "TEMP_READING" && t.ToState == "FAILED" && t.Trigger.Contains("UnrecoverableFail", StringComparison.OrdinalIgnoreCase)),
        "Remediated StateLifecycle FAILED transition must be guarded as unrecoverable/consecutive");
    Assert(sl.AllowedTransitions.Any(a => a.Contains("SinglePointAnomalyContinue", StringComparison.OrdinalIgnoreCase)) &&
           sl.AllowedTransitions.Any(a => a.Contains("UnrecoverableFail", StringComparison.OrdinalIgnoreCase)),
        "AllowedTransitions must remain 100% synchronized with Transitions");
    Assert(remBp.AcceptanceAssertions.Any(a => a.ExpectedErrorCode == "TEMP_READ_FAILED" && a.Then.Contains("BATCH_AGGREGATION") && a.Then.Contains("FAILED")),
        "Remediated assertions must cover both single-point continue and unrecoverable FAILED paths");

    var postFindings = DesignContractConsistencyValidator.Validate(remBp, designScope: "CoreWithMockableExternals");
    Assert(!postFindings.Any(f => f.Category == "StateMachineRecoveryContradiction"),
        "StateMachineRecoveryContradiction must be resolved after incremental remediation");
}));

// Task 2 (Non-Indoor Payment & Logistics Gateway): Boilerplate-only Result DTO & Setup-only Port/Adapter
checks.Add(("Task 2 (Payment & Logistics Non-Indoor): Boilerplate Result DTO enriched from CoreDataModels & setup-only Port gains abstract execution op", async () =>
{
    await Task.Yield();
    var commerceBp = new AiDesignBlueprint(
        "跨境電商收款與物流派件整合系統",
        "系統整合第三方金流扣款與物流派件回傳運單結果",
        new AiFlowchartAnalysis(true, "ReadSuccess",
            ["驗證訂單", "呼叫金流扣款", "呼叫物流派件", "記錄交易與運單"],
            ["驗證->扣款->派件->記錄"], [], ["訂單 -> 扣款金額與運單結果"], ["金流 API", "物流 API"], [], [], []),
        "訂單扣款後自動派件",
        "OrderOrchestrator 透過 IPaymentPort 與 ICarrierPort 隔離外部金流與物流 API",
        [
            new AiSuggestedModule("OrderOrchestrator", "協調訂單扣款與派件", "ProcessOrder", "IPaymentPort, ICarrierPort", "流程協調", "新建", "Core") { ModuleRole = "Orchestrator", CoveredCapabilities = ["cap_ord"] },
            new AiSuggestedModule("PaymentGatewayAdapter", "執行外部金流扣款並回傳金額與結果", "ExecuteCharge", "", "金流隔離", "新建", "Adapter") { ModuleRole = "ExternalAdapter", SharedInterface = "IPaymentPort", CoveredCapabilities = ["cap_pay"] },
            new AiSuggestedModule("CarrierAdapter", "整合外部物流平台執行派件並取得運單數據", "InitializeAndConfigure", "", "物流隔離", "新建", "Adapter") { ModuleRole = "ExternalAdapter", SharedInterface = "ICarrierPort", CoveredCapabilities = ["cap_ship"] }
        ],
        "外部金流與物流皆透過 Port 隔離", "失敗時記錄結構化錯誤碼", ["實作收款與派件"], ["扣款回傳有效金額", "派件回傳運單結果"], [])
    {
        RequiredCapabilities = [
            new("cap_ord", "訂單結帳編排", "需求", true, "訂單 -> 結帳狀態", "無", "異常回滾", "完成訂單流程", false),
            new("cap_pay", "金流扣款與金額回報", "需求", true, "付款參數 -> 扣款金額與交易結果資料", "外部金流 API", "扣款失敗回報", "呼叫 ExecuteCharge 回傳 PaymentResult 且金額數據有效", false),
            new("cap_ship", "物流平台整合與派件執行", "需求", true, "物流設定與收件資料 -> 派件執行狀態與測試結果數據", "外部物流 API", "派件失敗重試", "能初始化物流介面並執行派件作業回傳運單結果", false)
        ],
        SharedInterfaces = [
            new("IPaymentPort", "抽象化金流扣款介面", "ExecuteCharge(orderId: Guid) -> Result<PaymentResult>", ["PaymentGatewayAdapter"], "任意金流服務", ["實機金流簽章格式待補"]),
            new("ICarrierPort", "抽象化物流派件介面", "InitializeAndConfigure(apiVersion: string, merchantId: string) -> Result<bool>", ["CarrierAdapter"], "任意物流平台", ["實機物流端點格式待補"])
        ],
        CoreDataModels = [
            new("PaymentRecord", "Id: Guid, Amount: decimal, Currency: string, Unit: string, IsValid: bool, ErrorCode: string?, Timestamp: DateTime", "屬於訂單", "Amount 必須大於 0")
        ],
        DtoContracts = [
            new("dto_pay", "PaymentResult", [
                new("Success", "Boolean", true, "執行是否成功"),
                new("Message", "String", false, "回傳訊息")
            ], "舊版僅含狀態欄位之 DTO")
        ],
        OperationContracts = [
            new("op_ord", "OrderOrchestrator", "ProcessOrder", "系統", [new("orderId", "Guid", true)], "Result<bool>", [], "{orderId}:Process", true, "需求", ["cap_ord"]),
            new("op_pay", "PaymentGatewayAdapter", "ExecuteCharge", "系統", [new("orderId", "Guid", true)], "Result<PaymentResult>", ["PAYMENT_FAILED"], "{orderId}:Charge", true, "需求", ["cap_pay"]),
            new("op_ship", "CarrierAdapter", "InitializeAndConfigure", "系統", [new("apiVersion", "string", true), new("merchantId", "string", true)], "Result<bool>", ["CARRIER_INIT_FAILED"], "{merchantId}:Init", true, "需求", ["cap_ship"])
        ],
        ErrorCodeCatalog = [
            new("PAYMENT_FAILED", "金流扣款失敗", "ExternalTool", true, "記錄錯誤並提示重試", "需求"),
            new("CARRIER_INIT_FAILED", "物流初始化失敗", "ExternalTool", false, "記錄錯誤並停止派件", "需求")
        ],
        AcceptanceAssertions = [
            new("ac_pay", "cap_pay", "金流參數有效", "呼叫 PaymentGatewayAdapter.ExecuteCharge", "返回 PaymentResult 且扣款金額數據有效", "", "需求"),
            new("ac_ship", "cap_ship", "物流設定有效", "呼叫 CarrierAdapter.InitializeAndConfigure", "返回 true 且初始化成功", "", "需求")
        ]
    };

    var preFindings = DesignContractConsistencyValidator.Validate(commerceBp, designScope: "CoreWithMockableExternals");
    Assert(preFindings.Any(f => f.Category == "IncompleteOperationResultDto" && f.IsBlocking && f.Location.Contains("PaymentResult")),
        "Boilerplate-only PaymentResult DTO must trigger blocking IncompleteOperationResultDto");
    Assert(preFindings.Any(f => f.Category == "SetupOnlyInterfaceMissingExecutionOp" && f.IsBlocking && f.Location.Contains("CarrierAdapter")),
        "Setup-only CarrierAdapter/ICarrierPort owning cap_ship must trigger blocking SetupOnlyInterfaceMissingExecutionOp");

    var remBp = DesignContractConsistencyValidator.RemediateTechnicalDesign(commerceBp, "跨境電商收款與物流派件", []);
    var payDto = remBp.DtoContracts.First(d => d.Name == "PaymentResult");
    Assert(payDto.Fields.Any(f => f.Name.Equals("Amount", StringComparison.OrdinalIgnoreCase)),
        "PaymentResult must inherit verified Amount field from CoreDataModels.PaymentRecord");
    Assert(payDto.Fields.Any(f => f.Name.Equals("Unit", StringComparison.OrdinalIgnoreCase)) && payDto.Fields.Any(f => f.Name.Equals("IsValid", StringComparison.OrdinalIgnoreCase)),
        "PaymentResult must include Unit and IsValid fields");

    var carrierOps = remBp.OperationContracts.Where(o => o.OwnerModule == "CarrierAdapter").ToArray();
    Assert(carrierOps.Any(o => o.Name == "InitializeAndConfigure") && carrierOps.Length >= 2,
        "CarrierAdapter must preserve InitializeAndConfigure AND gain an abstract core execution operation");
    var carrierPort = remBp.SharedInterfaces.First(si => si.InterfaceName == "ICarrierPort");
    var newCarrierOp = carrierOps.First(o => o.Name != "InitializeAndConfigure");
    Assert(carrierPort.ContractOperations.Contains(newCarrierOp.Name, StringComparison.Ordinal),
        "ICarrierPort.ContractOperations must stay synced with new abstract execution operation");
    Assert(remBp.AcceptanceAssertions.Any(a => a.When.Contains($"CarrierAdapter.{newCarrierOp.Name}", StringComparison.Ordinal)),
        "New core execution operation must have an executable Mock acceptance assertion");

    var postFindings = DesignContractConsistencyValidator.Validate(remBp, designScope: "CoreWithMockableExternals");
    Assert(!postFindings.Any(f => f.Category is "IncompleteOperationResultDto" or "SetupOnlyInterfaceMissingExecutionOp"),
        "Both Task 2 blocking findings must clear after incremental remediation");
}));

// Task 3 (Non-Indoor Telemetry Aggregator): Assertion Module.Method validation + Internal Standardization vs External Raw Output Format
checks.Add(("Task 3 (Telemetry Aggregator Non-Indoor): Invalid Module.Method assertion blocked & repaired, internal vs external standardization separated", async () =>
{
    await Task.Yield();
    var telemetryBp = new AiDesignBlueprint(
        "工廠設備多協定遙測彙整平台",
        "同時收集 Modbus 與 OPC-UA 設備數據並由 DataAggregator 輸出統一標準化報表",
        new AiFlowchartAnalysis(true, "ReadSuccess",
            ["讀取 Modbus", "讀取 OPC-UA", "彙整標準化輸出"],
            ["讀取->彙整"], [], ["設備原始數值 -> 統一報表"], ["Modbus", "OPC-UA"],
            ["Modbus 與 OPC-UA 設備回傳結果的標準化格式定義"], [], []),
        "多協定收集後統一標準化",
        "DataAggregator 彙整 IModbusPort 與 IOpcUaPort 數據",
        [
            new AiSuggestedModule("DataAggregator", "標準化並產出彙整報表", "GenerateSummary", "IModbusPort, IOpcUaPort", "報表彙整", "新建", "Core") { ModuleRole = "DataProcessing", SharedInterface = "IDataAggregator", CoveredCapabilities = ["cap_agg"] },
            new AiSuggestedModule("ModbusAdapter", "連線並讀取 Modbus 設備", "InitializeAndConfigure", "", "外部協定隔離", "新建", "Adapter") { ModuleRole = "ExternalAdapter", SharedInterface = "IModbusPort", CoveredCapabilities = ["cap_mod"] },
            new AiSuggestedModule("OpcUaAdapter", "連線並讀取 OPC-UA 設備", "ReadNode", "", "外部協定隔離", "新建", "Adapter") { ModuleRole = "ExternalAdapter", SharedInterface = "IOpcUaPort", CoveredCapabilities = ["cap_opc"] }
        ],
        "介面隔離良好", "異常記錄錯誤碼", ["實作彙整模組"], ["標準化輸出格式一致"], [])
    {
        RequiredCapabilities = [
            new("cap_agg", "多協定數據標準化與彙整", "流程圖", true, "設備數值 -> 標準化報表", "無", "記錄錯誤", "統一輸出格式", false),
            new("cap_mod", "Modbus 設備連線初始化", "流程圖", true, "連線設定 -> 連線狀態", "Modbus 設備", "連線失敗報錯", "完成連線初始化", false),
            new("cap_opc", "OPC-UA 節點讀取", "流程圖", true, "節點 ID -> 數值", "OPC-UA 設備", "讀取失敗報錯", "回傳節點讀值", false)
        ],
        SharedInterfaces = [
            new("IDataAggregator", "抽象化報表彙整介面", "GenerateSummary(records: List<TelemetryRecord>) -> Result<string>", ["DataAggregator"], "任意報表輸出器", ["Modbus 與 OPC-UA 設備回傳結果的標準化格式定義"]),
            new("IModbusPort", "抽象化 Modbus 介面", "InitializeAndConfigure(host: string) -> Result<bool>", ["ModbusAdapter"], "任意 Modbus 實作", ["實機暫存器位址待補"]),
            new("IOpcUaPort", "抽象化 OPC-UA 介面", "ReadNode(nodeId: string) -> Result<double>", ["OpcUaAdapter"], "任意 OPC-UA 實作", ["實機節點命名空間待補"])
        ],
        CoreDataModels = [
            new("TelemetryRecord", "SourceTool: string, Value: double, Unit: string, IsValid: bool, ErrorCode: string?, SchemaVersion: string", "統一遙測模型", "所有來源須標準化為統一 Unit 與 SchemaVersion")
        ],
        OperationContracts = [
            new("op_agg", "DataAggregator", "GenerateSummary", "系統", [new("records", "List<TelemetryRecord>", true)], "Result<string>", ["AGG_FAILED"], "{batchId}:Summary", false, "流程圖", ["cap_agg"]),
            new("op_mod", "ModbusAdapter", "InitializeAndConfigure", "系統", [new("host", "string", true)], "Result<bool>", ["MODBUS_FAILED"], "{host}:Init", true, "流程圖", ["cap_mod"]),
            new("op_opc", "OpcUaAdapter", "ReadNode", "系統", [new("nodeId", "string", true)], "Result<double>", ["OPC_FAILED"], "{nodeId}:Read", true, "流程圖", ["cap_opc"])
        ],
        ErrorCodeCatalog = [
            new("AGG_FAILED", "彙整失敗", "System", false, "記錄錯誤並通知管理員", "流程圖"),
            new("MODBUS_FAILED", "ExternalTool", "Modbus 連線異常且重試耗盡之錯誤描述", true, "受控重試 3 次後回傳結構化錯誤", "流程圖"),
            new("OPC_FAILED", "OPC-UA 讀取失敗", "ExternalTool", true, "記錄錯誤並標記缺測", "流程圖")
        ],
        AcceptanceAssertions = [
            new("ac_ex_01", "ExceptionPath:EX-01", "多協定來源回傳數據", "呼叫 DataAggregator.InitializeAndConfigure 執行標準化與彙整輸出", "輸出結果符合 SchemaVersion、SourceTool、Unit 與 IsValid/ErrorCode", "", "Flowchart.MissingOrExceptionPaths[1]")
        ]
    };

    var preFindings = DesignContractConsistencyValidator.Validate(telemetryBp, designScope: "CoreWithMockableExternals");
    Assert(preFindings.Any(f => f.Category == "AssertionInvalidOperationRef" && f.IsBlocking && f.Description.Contains("DataAggregator.InitializeAndConfigure")),
        "Broken cross-module assertion ref DataAggregator.InitializeAndConfigure must trigger blocking AssertionInvalidOperationRef");
    var preEx = DesignContractConsistencyValidator.EvaluateExceptionPathResolutions(telemetryBp, ["DataAggregator", "ModbusAdapter", "OpcUaAdapter"], null, "CoreWithMockableExternals");
    Assert(preEx.Length == 1 && preEx[0].StatusCode == "TechnicalGapPending" && preEx[0].BlocksProgression,
        "ExceptionPath EX-01 must NOT be marked AiResolved when its only assertion references a wrong module method");

    var remBp = DesignContractConsistencyValidator.RemediateTechnicalDesign(telemetryBp, "工廠多協定遙測彙整", []);
    var fixedAsrt = remBp.AcceptanceAssertions.First(a => a.Id == "ac_ex_01");
    Assert(fixedAsrt.When.Contains("DataAggregator.GenerateSummary", StringComparison.Ordinal) && !fixedAsrt.When.Contains("InitializeAndConfigure", StringComparison.Ordinal),
        $"Expected DataAggregator.GenerateSummary, got: {fixedAsrt.When}");
    var fixedErr = remBp.ErrorCodeCatalog.First(e => e.Code == "MODBUS_FAILED");
    Assert(fixedErr.Category == "ExternalTool" && fixedErr.Meaning.Contains("Modbus"),
        $"Swapped Meaning/Category should be sanitized: Category={fixedErr.Category}, Meaning={fixedErr.Meaning}");
    var aggPort = remBp.SharedInterfaces.First(si => si.InterfaceName == "IDataAggregator");
    Assert(aggPort.UnverifiedCapabilities.Length == 0, "Resolved internal standardization must be cleared from internal IDataAggregator.UnverifiedCapabilities");
    var modPort = remBp.SharedInterfaces.First(si => si.InterfaceName == "IModbusPort");
    Assert(modPort.UnverifiedCapabilities.Any(u => u.Contains("原始輸出", StringComparison.Ordinal)),
        "External IModbusPort must track external raw output format pending live spec separately");

    var postFindings = DesignContractConsistencyValidator.Validate(remBp, designScope: "CoreWithMockableExternals");
    Assert(!postFindings.Any(f => f.Category == "AssertionInvalidOperationRef"), "AssertionInvalidOperationRef must clear after remediation");
    var postEx = DesignContractConsistencyValidator.EvaluateExceptionPathResolutions(remBp, ["DataAggregator", "ModbusAdapter", "OpcUaAdapter"], null, "CoreWithMockableExternals");
    Assert(postEx.Length == 1 && postEx[0].StatusCode == "AiResolved" && !postEx[0].BlocksProgression, "EX-01 must now be cleanly AiResolved");

    var md = AiReadySpecBuilder.Build(new AiReadySpecInput(
        "Telemetry", 1, "EngineerConfirmedDEV", "v1", "b1", "sha1", "eng", "2026-12-18",
        "工廠設備多協定遙測彙整平台", "", "CoreWithMockableExternals", DateTimeOffset.UtcNow,
        new AiAnalysisReport("ai-analysis-output/1.0", "d1", "dgx", "qwen3.8:27b", AiAnalysisTask.Design, DateTimeOffset.UtcNow, []) { DesignBlueprint = remBp },
        "ai-sha1", false, null, null, null,
        [
            new AdoptedModuleSpec("DataAggregator", "Core", "IDataAggregator", "彙整報表", "高", "獨立"),
            new AdoptedModuleSpec("ModbusAdapter", "Adapter", "IModbusPort", "Modbus", "高", "獨立"),
            new AdoptedModuleSpec("OpcUaAdapter", "Adapter", "IOpcUaPort", "OPC-UA", "高", "獨立")
        ],
        [], [], []));
    var sec13Idx = md.IndexOf("## 13.", StringComparison.Ordinal);
    var sec14Idx = md.IndexOf("## 14.", StringComparison.Ordinal);
    var sec13 = md[sec13Idx..sec14Idx];
    Assert(!sec13.Contains("IDataAggregator：Modbus 與 OPC-UA", StringComparison.Ordinal),
        "MD Section 13 must NOT emit resolved internal IDataAggregator standardization gap");
    Assert(sec13.Contains("[外部工具原始輸出／實機規格待補]", StringComparison.Ordinal),
        "MD Section 13 must cleanly label external raw tool output format as separate ExternalSpecPending");
}));

// Task 4: Formal 14-Section MD Structure Cleanup (NO embedded ## 1..10 inside Section 4, manual notes preserved with demoted headings)
checks.Add(("Task 4 (Formal 14-Chapter MD Cleanup): Strictly 14 top-level ## chapters, zero nested 10-section draft, ReuseAndModularityAssessment & manual appendix preserved", async () =>
{
    await Task.Yield();
    var sampleBp = new AiDesignBlueprint(
        "自動倉儲盤點系統", "倉管員執行條碼掃描盤點",
        new AiFlowchartAnalysis(true, "ReadSuccess",
            ["啟動掃描", "比對庫存", "產出盤點單"], ["掃描->比對->產出"], ["條碼模糊時手動重掃"], ["條碼 -> 盤點單"], [], [], [], []),
        "簡化盤點流程", "InventoryService 協調 BarcodeScannerAdapter",
        [new AiSuggestedModule("InventoryService", "執行庫存盤點核心邏輯", "RunAudit", "", "核心", "新建", "Core") { ModuleRole = "CoreImplementation", CoveredCapabilities = ["cap_inv"] }],
        "單一核心模組重用既有掃描規格", "條碼異常提示重掃", ["開發盤點模組"], ["掃描成功產出盤點單"], [])
    {
        RequiredCapabilities = [new("cap_inv", "條碼盤點", "需求", true, "條碼 -> 盤點單", "無", "提示重掃", "盤點單正確", false)]
    };
    var report = new AiAnalysisReport("ai-analysis-output/1.0", "d2", "dgx", "qwen3.8:27b", AiAnalysisTask.Design, DateTimeOffset.UtcNow, []) { DesignBlueprint = sampleBp };
    var autoTenSectionDraft = DesignMaturityGateEvaluator.BuildEditableDesignDraft(report, "CoreWithMockableExternals", null, "自動倉儲盤點系統")
        + "\n\n## 附錄：先前人工編修保留內容\n\n## 倉管補充規則\n- 盤點差異超過 5% 須高亮顯示。";

    var md = AiReadySpecBuilder.Build(new AiReadySpecInput(
        "WarehouseAudit", 1, "EngineerConfirmedDEV", "v1", "b1", "sha2", "eng", "2026-12-18",
        "自動倉儲盤點系統", autoTenSectionDraft, "CoreWithMockableExternals", DateTimeOffset.UtcNow,
        report, "ai-sha2", false, null, null, null,
        [new AdoptedModuleSpec("InventoryService", "Core", "RunAudit", "核心", "高", "獨立")],
        [], [], []));

    var h2Matches = System.Text.RegularExpressions.Regex.Matches(md, @"(?m)^## .*$")
        .Select(m => m.Value.Trim()).ToArray();
    Assert(h2Matches.Length == 14, $"Formal MD must have EXACTLY 14 top-level ## chapters, found {h2Matches.Length}: {string.Join(" | ", h2Matches)}");
    for (var n = 1; n <= 14; n++)
        Assert(h2Matches[n - 1].StartsWith($"## {n}. ", StringComparison.Ordinal), $"Chapter {n} heading mismatch: {h2Matches[n - 1]}");
    Assert(!md.Contains("## 1. 需求及功能範圍", StringComparison.Ordinal) && !md.Contains("## 4. 模組職責分工", StringComparison.Ordinal),
        "Auto-generated 10-section draft headings must NEVER be embedded inside Section 4");
    Assert(md.Contains("單一核心模組重用既有掃描規格", StringComparison.Ordinal),
        "ReuseAndModularityAssessment from blueprint must be preserved in Section 4");
    Assert(md.Contains("盤點差異超過 5% 須高亮顯示", StringComparison.Ordinal) && md.Contains("#### 倉管補充規則", StringComparison.Ordinal),
        "Genuine manual appendix notes must be preserved with inner ## headings demoted to ####");
}));
var failed = 0;
foreach (var check in checks)
{
    try { await check.Run(); Console.WriteLine("PASS " + check.Name); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL " + check.Name + ": " + ex.Message); }
}
if (args.Length >= 2 && args[0] == "--live-rls-probe")
{
    var liveRoot = Path.GetFullPath(args[1]);
    var db = new DevPostgres(liveRoot, true);
    // 1) Legacy dev-observer (no verified_subject) must NOT see any csit:* projects (only explicit db:ai_sqg_p1_observer fixtures)
    using (var obs = db.Open("dev-observer"))
    {
        var csitLeaks = obs.Query("SELECT p.id::text FROM catalog.project p JOIN governance.project_membership m ON m.project_id=p.id WHERE m.subject_id LIKE 'csit:%'");
        Assert(csitLeaks.Count == 0);
    }
    // 2) Verify every backfilled csit:* ProjectOwner can read own project via WorkspaceAction.Read (mapped to ai_sqg_p1_observer + verified_subject),
    //    cannot self-review via ReviewGate1 (ai_sqg_p1_reviewer), and unauthorized csit:* employee gets 0 rows on Read & AuthorDraft!
    string? firstOwner = null;
    string? firstProj = null;
    using (var adminRole = db.Open("role-admin"))
    {
        var verified = adminRole.Query("SELECT subject_id FROM governance.verified_identity WHERE is_active=true ORDER BY last_seen_at DESC");
        Assert(verified.Count >= 1);
        foreach (var v in verified)
        {
            var sub = v[0]!;
            WorkspaceOperationContext.Set(WorkspaceAction.Read);
            using var rs = db.Open(sub);
            var ownProjects = rs.Query("SELECT id::text, name FROM catalog.project ORDER BY id");
            if (ownProjects.Count > 0 && firstOwner is null)
            {
                firstOwner = sub;
                firstProj = ownProjects[0][0]!;
            }
            // Cross-check: owner cannot access own project under ReviewGate1 (self-review forbidden at RLS!)
            if (ownProjects.Count > 0)
            {
                var pid = ownProjects[0][0]!;
                WorkspaceOperationContext.Set(WorkspaceAction.ReviewGate1);
                using var revSelf = db.Open(sub);
                var selfRows = revSelf.Query("SELECT id::text FROM catalog.project WHERE id=$1::uuid", pid);
                Assert(selfRows.Count == 0);
            }
        }
    }
    Assert(firstOwner is not null && firstProj is not null);
    const string unauthEmp = "csit:probe-unauth-emp-9999";
    WorkspaceOperationContext.Set(WorkspaceAction.Read);
    using (var unauthRead = db.Open(unauthEmp))
    {
        Assert(unauthRead.Query("SELECT id::text FROM catalog.project WHERE id=$1::uuid", firstProj!).Count == 0);
    }
    WorkspaceOperationContext.Set(WorkspaceAction.AuthorDraft);
    using (var unauthWrite = db.Open(unauthEmp))
    {
        Assert(unauthWrite.Query("SELECT id::text FROM catalog.project WHERE id=$1::uuid", firstProj!).Count == 0);
    }
    Console.WriteLine($"PASS Live C# DevPostgres + PostgreSQL RLS probe: owner={firstOwner} read project={firstProj} via WorkspaceAction.Read(observer); legacy observer=0; unauth emp=0 (read & write); self-review=0.");
    return 0;
}
if (args.Length >= 1 && args[0] == "--live-oidc-probe")
{
    using var hc = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    var disc = await hc.GetStringAsync("https://identity.example.invalid:7443/.well-known/openid-configuration");
    using var doc = System.Text.Json.JsonDocument.Parse(disc);
    var iss = doc.RootElement.GetProperty("issuer").GetString()!;
    var jwksUri = doc.RootElement.GetProperty("jwks_uri").GetString()!;
    var jwks = await hc.GetStringAsync(jwksUri);
    var keyCount = SharedIdentityOidcProvider.ParseJwksRsaKeyCount(jwks);
    Assert(iss == "https://identity.example.invalid:7443/" && keyCount >= 1);
    Console.WriteLine($"PASS Live CSIT Shared Identity Discovery + JWKS RSA parse: issuer={iss}, rsaKeys={keyCount}");
    return 0;
}
if (args.Length >= 2 && args[0] == "--live-dgx-smoke")
{
    var liveRoot = Path.GetFullPath(args[1]);
    var outDir = Path.Combine(liveRoot, "artifacts/verification/dgx-ai");
    Directory.CreateDirectory(outDir);
    var pngPath = Path.Combine(outDir, "synthetic-flowchart.png");
    if (!File.Exists(pngPath)) throw new FileNotFoundException("Prepare synthetic-flowchart.png first.", pngPath);
    var liveStore = new InMemoryArtifactStore();
    var liveAi = DgxOllamaAiAnalysis.CreateFromLocalConfig(liveRoot, true, liveStore);
    Assert(liveAi.Availability.Available && liveAi.Availability.IsRealModel && liveAi.Availability.LocalOnly);
    Console.WriteLine($"PASS Live DGX config loaded: provider={liveAi.Availability.Provider}, vision={liveAi.Availability.VisionModel}, code={liveAi.Availability.CodeModel}");

    var liveProject = new ProjectId(Guid.NewGuid());
    var liveIntake = Guid.NewGuid();
    var reqBytes = System.Text.Encoding.UTF8.GetBytes("開發一個內部量測資料匯入與驗證工具：接收工程師上傳的 CSV 並依附檔流程圖執行驗證、寫入 PostgreSQL，若欄位不符回傳錯誤 400。");
    var reqDigest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reqBytes));
    var reqKey = liveStore.Put(liveProject.Value, liveIntake, Guid.NewGuid(), ".txt", reqBytes);
    var imgBytes = File.ReadAllBytes(pngPath);
    var imgDigest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(imgBytes));
    var imgKey = liveStore.Put(liveProject.Value, liveIntake, Guid.NewGuid(), ".png", imgBytes);
    var reqId = Guid.NewGuid();
    var imgId = Guid.NewGuid();
    var designReq = new AiAnalysisRequest(liveIntake, liveProject, AiAnalysisTask.Design, [
        new(liveProject, reqId, AiInputKind.Requirement, new("phase1-dev", reqKey), reqDigest, "text/plain", "ReadSuccess"),
        new(liveProject, imgId, AiInputKind.Image, new("phase1-dev", imgKey), imgDigest, "image/png", "NeedsHuman")
    ]);
    var sw1 = System.Diagnostics.Stopwatch.StartNew();
    var designRes = await liveAi.AnalyzeAsync(designReq, CancellationToken.None);
    sw1.Stop();
    Assert(designRes.Status == AdapterStatus.Completed && designRes.Artifacts.Length == 1 && designRes.InputDigest == designReq.InputDigest);
    var designRep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(liveStore.Read(designRes.Artifacts[0].Location.ObjectKey, designRes.Artifacts[0].Digest))!;
    var designJson = System.Text.Json.JsonSerializer.Serialize(designRep, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    var visionHits = new[] { "Start", "Validate", "Valid", "Save", "400" }.Count(k => designJson.Contains(k, StringComparison.OrdinalIgnoreCase));
    Assert(designRep.Observations.Length >= 2 && visionHits >= 4);
    Assert(designRep.Observations.Where(o => o.Citations.Any(c => c.InputId == imgId)).All(o => o.Certainty != "Verified"));
    Console.WriteLine($"PASS Live DGX Vision+Design ({designRep.ModelVersion}, {sw1.Elapsed.TotalSeconds:F1}s): {designRep.Observations.Length} observations, flowchart keywords={visionHits}/5, ADR-013 Inferred enforced.");

    var liveRun = Guid.NewGuid();
    var basisBytes = System.Text.Encoding.UTF8.GetBytes("# 開發設計依據 v1\n必須使用參數化 SQL 查詢寫入 PostgreSQL，禁止字串串接 SQL，並正確釋放資料庫連線與 DataReader。");
    var basisDigest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(basisBytes));
    var basisKey = liveStore.Put(liveProject.Value, liveRun, Guid.NewGuid(), ".md", basisBytes);
    using var zipMs = new MemoryStream();
    using (var z = new System.IO.Compression.ZipArchive(zipMs, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
    {
        var e = z.CreateEntry("MeasurementImporter.cs");
        using var w = new StreamWriter(e.Open(), new System.Text.UTF8Encoding(false));
        w.Write("using System.Data.SqlClient;\npublic sealed class MeasurementImporter {\n  public string Find(SqlConnection conn, string batch) {\n    var sql = \"SELECT Id FROM Measurements WHERE Batch = '\" + batch + \"'\";\n    using var cmd = new SqlCommand(sql, conn);\n    var r = cmd.ExecuteReader();\n    return r.Read() ? r.GetString(0) : \"\";\n  }\n}\n");
    }
    var zipBytes = zipMs.ToArray();
    var zipDigest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(zipBytes));
    var zipKey = liveStore.Put(liveProject.Value, liveRun, Guid.NewGuid(), ".zip", zipBytes);
    var liveScope = new ReviewScope(liveProject, Guid.NewGuid(), Guid.NewGuid(), basisDigest, new SourceRevision(Guid.NewGuid(), Guid.NewGuid(), new CommitId(zipDigest)));
    var codeReq = new AiAnalysisRequest(liveRun, liveProject, AiAnalysisTask.CodeReview, [
        new(liveProject, Guid.NewGuid(), AiInputKind.DesignBasis, new("phase1-dev", basisKey), basisDigest, "text/markdown", "ReadSuccess"),
        new(liveProject, Guid.NewGuid(), AiInputKind.SourceCode, new("phase1-dev", zipKey), zipDigest, "application/zip", "ReadSuccess")
    ], liveScope);
    var sw2 = System.Diagnostics.Stopwatch.StartNew();
    var codeRes = await liveAi.AnalyzeAsync(codeReq, CancellationToken.None);
    sw2.Stop();
    Assert(codeRes.Status == AdapterStatus.Completed && codeRes.Artifacts.Length == 1 && codeRes.InputDigest == codeReq.InputDigest);
    var codeRep = System.Text.Json.JsonSerializer.Deserialize<AiAnalysisReport>(liveStore.Read(codeRes.Artifacts[0].Location.ObjectKey, codeRes.Artifacts[0].Digest))!;
    var codeJson = System.Text.Json.JsonSerializer.Serialize(codeRep, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    Assert(codeRep.Observations.Length >= 1 && (codeJson.Contains("SQL", StringComparison.OrdinalIgnoreCase) || codeJson.Contains("注入")));
    Console.WriteLine($"PASS Live DGX CodeReview ({codeRep.ModelVersion}, {sw2.Elapsed.TotalSeconds:F1}s): {codeRep.Observations.Length} observations, SQLi detected.");

    var liveEvidence = System.Text.Json.JsonSerializer.Serialize(new {
        availability = liveAi.Availability,
        designElapsedSec = Math.Round(sw1.Elapsed.TotalSeconds, 2),
        designReport = designRep,
        codeElapsedSec = Math.Round(sw2.Elapsed.TotalSeconds, 2),
        codeReport = codeRep
    }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    File.WriteAllText(Path.Combine(outDir, "live-adapter-e2e.json"), liveEvidence, new System.Text.UTF8Encoding(false));
    Console.WriteLine("LIVE DGX ADAPTER E2E: ALL PASSED.");
    return 0;
}
Console.WriteLine($"Core contracts: {checks.Count - failed}/{checks.Count} passed.");
return failed == 0 ? 0 : 1;

// Test-only authority. Not registered in Host and not an OIDC/security integration test.
sealed class InMemoryArtifactStore : IArtifactStore
{
    private readonly Dictionary<string,byte[]> data=new(StringComparer.Ordinal);
    public string Put(Guid project,Guid intake,Guid id,string extension,byte[] bytes){var k=$"{project:D}/{intake:D}/{id:D}{extension}";data[k]=bytes;return k;}
    public byte[] Read(string key,string expectedDigest){var b=data[key];if(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(b))!=expectedDigest)throw new InvalidOperationException();return b;}
}
sealed class StubHttpHandler(System.Net.HttpStatusCode code,string body) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>
        Task.FromResult(new HttpResponseMessage(code){Content=new StringContent(body,System.Text.Encoding.UTF8,"application/json")});
}
sealed class FixtureAuthority : IApprovalAuthority
{
    public bool AuthorizeHuman(ClaimsPrincipal actor, ApprovalRequest request) =>
        actor.Claims.Any(c => c.Type == "actor_type" && c.Value == "human" && c.Issuer == "fixture-issuer") &&
        actor.Claims.Any(c => c.Type == "test_permission" && c.Value == "allowed" && c.Issuer == "fixture-issuer");
}

sealed class FakeTokenHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handler(request);
}



sealed class DenyReadStore : IArtifactStore
{
    public string Put(Guid project, Guid intake, Guid artifact, string extension, byte[] content) => throw new UnauthorizedAccessException("Access denied.");
    public byte[] Read(string key, string expectedDigest) => throw new UnauthorizedAccessException("RLS/ACL access denied.");
}

sealed class FuncHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(fn(request));
}
sealed class AsyncFuncHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => fn(request, cancellationToken);
}
