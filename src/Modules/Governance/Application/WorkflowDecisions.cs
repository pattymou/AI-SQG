using AI.SQG.SharedKernel;
using AI.SQG.Governance.Contracts;
using AI.SQG.Governance.Domain;
namespace AI.SQG.Governance.Application;

public sealed class WorkflowDecisions(ICurrentActor actor,IWorkspaceAuthorization authorization,IApprovalAuthority authority) : IWorkflowDecisions
{
    public ApprovalReceipt Read(IDataSession s,Guid p,Guid id)
    {
        var rows=s.Query("SELECT purpose,target_id::text,design_version_id::text,baseline_id::text,design_digest,revision_id::text,snapshot_digest,human_subject_id,decided_at::text FROM governance.approval WHERE project_id=$1::uuid AND id=$2::uuid AND decision='Approved'",p.ToString(),id.ToString());
        if(rows.Count!=1) throw new UnauthorizedAccessException("找不到此版本的核准證據。");var r=rows[0];
        SourceRevision? source=null;
        if(r[5] is not null){var revision=s.Query("SELECT repository_id::text,commit_sha FROM catalog.revision WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),r[5]).Single();source=new(Guid.Parse(r[5]!),Guid.Parse(revision[0]!),new CommitId(revision[1]!));}
        var prior=s.Query("SELECT prerequisite_id::text FROM governance.approval_prerequisite WHERE project_id=$1::uuid AND approval_id=$2::uuid",p.ToString(),id.ToString()).Select(x=>Guid.Parse(x[0]!));
        return ApprovalMaterializer.Restore(id,Enum.Parse<ApprovalPurpose>(r[0]!),Guid.Parse(r[1]!),new(new(p),Guid.Parse(r[2]!),Guid.Parse(r[3]!),r[4]!,source),r[6]!,r[7]!,DateTimeOffset.Parse(r[8]!),prior);
    }
    public EngineerDesignBasis? EngineerBasis(IDataSession s,ReviewScope scope)
    {
        var rows=s.Query("SELECT baseline_kind,confirmed_by,confirmed_at::text,confirmation_digest,design_version_id::text,design_digest FROM design.design_baseline WHERE project_id=$1::uuid AND id=$2::uuid",scope.ProjectId.Value.ToString(),scope.DesignBaselineId.ToString());
        if(rows.Count!=1)throw new UnauthorizedAccessException("Design input unavailable.");var r=rows[0];if(r[0]!="EngineerConfirmedDEV")return null;
        var basis=new EngineerDesignBasis(new(scope.ProjectId,Guid.Parse(r[4]!),scope.DesignBaselineId,r[5]!),r[1]!,DateTimeOffset.Parse(r[2]!),r[3]!);basis.Require(scope,DateTimeOffset.UtcNow);return basis;
    }
    public ApprovalReceipt? Record(IDataSession s,ApprovalPurpose purpose,Guid target,ReviewScope scope,string snapshot,
        string submittedBy,HumanDecision decision,string reason,Guid[] prerequisites)
    {
        authorization.Require(actor,purpose==ApprovalPurpose.Gate3?WorkspaceAction.AcceptUse:purpose==ApprovalPurpose.FinalRelease?WorkspaceAction.CloseCase:WorkspaceAction.ReviewGate1);
        var prior=prerequisites.Select(id=>Read(s,scope.ProjectId.Value,id)).ToArray();
        var basis=purpose is ApprovalPurpose.Gate2 or ApprovalPurpose.FinalRelease?EngineerBasis(s,scope):null;
        var request=new ApprovalRequest(Guid.NewGuid(),purpose,target,scope,snapshot,submittedBy,decision,reason,prior,basis);
        var approval=Approval.Record(request,actor.Principal,authority,DateTimeOffset.UtcNow);
        s.Query("INSERT INTO governance.approval(project_id,id,purpose,target_id,design_version_id,baseline_id,design_digest,revision_id,snapshot_digest,submitted_by,human_subject_id,decision,reason,decided_at,engineer_confirmation_digest) VALUES($1::uuid,$2::uuid,$3,$4::uuid,$5::uuid,$6::uuid,$7,$8::uuid,$9,$10,$11,$12,$13,$14::timestamptz,$15)",scope.ProjectId.Value.ToString(),request.Id.ToString(),purpose.ToString(),target.ToString(),scope.DesignVersionId.ToString(),scope.DesignBaselineId.ToString(),scope.DesignDigest,scope.Source?.RevisionId.ToString(),snapshot,submittedBy,approval.HumanSubjectId,decision.ToString(),reason,approval.DecidedAt.ToString("O"),basis?.ConfirmationDigest);
        foreach(var id in prerequisites)s.Query("INSERT INTO governance.approval_prerequisite(project_id,id,approval_id,prerequisite_id) VALUES($1::uuid,$2::uuid,$3::uuid,$4::uuid)",scope.ProjectId.Value.ToString(),Guid.NewGuid().ToString(),request.Id.ToString(),id.ToString());
        return decision==HumanDecision.Approved?approval.ToReceipt():null;
    }
    public Guid Close(IDataSession s,ReviewScope scope,Guid[] gates,string reason)
    {
        authorization.Require(actor,WorkspaceAction.CloseCase);
        var receipts=gates.Select(id=>Read(s,scope.ProjectId.Value,id)).ToArray();var id=Guid.NewGuid();
        var basis=EngineerBasis(s,scope);
        var digest=basis is null?FinalReleaseDecision.ComputeDigest(id,scope,receipts,[],[]):FinalReleaseDecision.ComputeEngineerDigest(id,scope,receipts,[],[],basis);
        var proof=Record(s,ApprovalPurpose.FinalRelease,id,scope,digest,SubmittedBy(s,scope),HumanDecision.Approved,reason,gates)!;
        var decision=FinalReleaseDecision.Record(id,scope,receipts,[],[],proof,DateTimeOffset.UtcNow,basis);
        s.Query("INSERT INTO governance.final_release_decision(project_id,id,design_version_id,baseline_id,design_digest,revision_id,approval_id,decided_at,snapshot_digest) VALUES($1::uuid,$2::uuid,$3::uuid,$4::uuid,$5,$6::uuid,$7::uuid,$8::timestamptz,$9)",scope.ProjectId.Value.ToString(),id.ToString(),scope.DesignVersionId.ToString(),scope.DesignBaselineId.ToString(),scope.DesignDigest,scope.Source!.RevisionId.ToString(),proof.ApprovalId.ToString(),decision.DecidedAt.ToString("O"),digest);
        foreach(var gate in gates)s.Query("INSERT INTO governance.release_gate(project_id,id,decision_id,approval_id) VALUES($1::uuid,$2::uuid,$3::uuid,$4::uuid)",scope.ProjectId.Value.ToString(),Guid.NewGuid().ToString(),id.ToString(),gate.ToString());
        return id;
    }
    public void ReturnFinal(IDataSession s,ReviewScope scope,Guid[] gates,string reason)
    {
        authorization.Require(actor,WorkspaceAction.CloseCase);
        var receipts=gates.Select(id=>Read(s,scope.ProjectId.Value,id)).ToArray();var target=Guid.NewGuid();var basis=EngineerBasis(s,scope);
        var digest=basis is null?FinalReleaseDecision.ComputeDigest(target,scope,receipts,[],[]):FinalReleaseDecision.ComputeEngineerDigest(target,scope,receipts,[],[],basis);
        Record(s,ApprovalPurpose.FinalRelease,target,scope,digest,SubmittedBy(s,scope),HumanDecision.ChangesRequested,reason,gates);
        // A returned decision never creates a FinalReleaseDecision or ApprovalReceipt.
    }
    private static string SubmittedBy(IDataSession s,ReviewScope scope)=>s.Query("SELECT i.submitted_by FROM design.design_version v JOIN design.requirement_intake i ON (i.project_id,i.id)=(v.project_id,v.intake_id) WHERE v.project_id=$1::uuid AND v.id=$2::uuid",scope.ProjectId.Value.ToString(),scope.DesignVersionId.ToString()).FirstOrDefault()?[0]??"dev-engineer";
}
