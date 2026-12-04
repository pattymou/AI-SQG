using System.Text.Json;
using System.Security.Cryptography;
using AI.SQG.SharedKernel;
using AI.SQG.Adapters.Abstractions;
using AI.SQG.Catalog.Contracts;
using AI.SQG.Design.Contracts;
using AI.SQG.Governance.Contracts;
using AI.SQG.Reviews.Domain;
namespace AI.SQG.Reviews.Application;

public sealed record DevelopmentCard(Guid Project,Guid Intake,string Name,string Requirement,string Progress,string Next,string Owner,bool Closed);
public sealed record CodeReport(string SchemaVersion,Guid Run,Guid Baseline,Guid DesignVersion,string DesignDigest,
    Guid Revision,string Commit,string SourceKind,string? RepositoryUri,string? DeclaredCommit,string? PackageKey,
    string? PackageDigest,string Instructions,string TestRecord,SourceInspection Inspection,DateTimeOffset CapturedAt);
public sealed record DevelopmentView(string Name,CaseDetails Design,DesignGuidance Guidance,bool GuidanceCurrent,
    Guid? Baseline,string Progress,string Next,CodeReport? Report,long? CodeCounter,Guid? QualityApproval,
    Guid? AcceptanceApproval,Guid? Closure,IReadOnlyList<string?[]> History,IReadOnlyList<string?[]> Decisions,
    AiAnalysisSnapshot? AiCodeReview=null);

public sealed class DevelopmentWorkbench(IDataSessions sessions,ICurrentActor actor,IWorkspaceAuthorization access,
    IProjectProvisioner projects,IDesignDrafts designs,Gate1Workflow gate1,IWorkflowDecisions governance,
    IControlledSourceInspector inspector,IArtifactStore files,IAiAnalysis ai)
{
    public static readonly Guid[] StaticRules=[Guid.Parse("33333333-3333-4333-8333-333333333331"),Guid.Parse("33333333-3333-4333-8333-333333333332"),Guid.Parse("33333333-3333-4333-8333-333333333333")];
    public IReadOnlyList<DevelopmentCard> List()
    {
        using var s=Open();var rows=s.Query("SELECT c.project_id::text,c.intake_id::text,p.name,coalesce((SELECT content FROM design.requirement q WHERE q.project_id=i.project_id AND q.intake_id=i.id AND q.logical_key='main' ORDER BY q.version DESC LIMIT 1),i.text),i.submitted_by,c.state,c.wizard_step::text FROM reviews.review_case c JOIN design.requirement_intake i ON (i.project_id,i.id)=(c.project_id,c.intake_id) JOIN catalog.project p ON p.id=c.project_id WHERE c.gate='Gate1' ORDER BY i.created_at DESC");
        return rows.Where(r=>actor.Subject!="dev-engineer" || r[4]==actor.Subject).Select(r=>{
            var p=Guid.Parse(r[0]!);var i=Guid.Parse(r[1]!);var b=Baseline(s,p,i);var latest=Latest(s,p,i,"Gate2");var report=latest is null?null:Report(s,p,Guid.Parse(latest[0]!));
            var q=latest is null || latest[2]!="Approved"?null:Approval(s,p,"Gate2",Guid.Parse(latest[0]!));var a=q is null || latest is null?null:Accepted(s,p,i,Guid.Parse(latest[0]!),Guid.Parse(q));
            var closed=report is null?null:s.Query("SELECT id::text FROM governance.final_release_decision WHERE project_id=$1::uuid AND baseline_id=$2::uuid AND revision_id=$3::uuid LIMIT 1",p.ToString(),report.Baseline.ToString(),report.Revision.ToString()).FirstOrDefault()?[0];
            if(b is null || report?.Baseline!=Guid.Parse(b[0]!)){q=null;a=null;closed=null;}
            var returned=report is not null && FinalReturned(s,p,report);if(returned){q=null;a=null;}
            var state=Status(r[5]!,b is null?null:Guid.Parse(b[0]!),report,returned?"ChangesRequested":latest?[2],q,a,closed,int.Parse(r[6]!));
            return new DevelopmentCard(p,i,r[2]!,r[3]!,state.Progress,state.Next,r[4]!,closed is not null);
        }).ToArray();
    }
    public (Guid Project,Guid Intake) Start(string text,string? name)
    {
        if(string.IsNullOrWhiteSpace(text))throw new ArgumentException("請填寫功能需求說明。");
        Contract.Text(text);using var s=Open(WorkspaceAction.AuthorDraft);
        var project=projects.Create(s,string.IsNullOrWhiteSpace(name)?new string(text.Take(36).ToArray()).Replace('\n',' '):name);
        var intake=designs.Start(s,project,text);s.Query("INSERT INTO reviews.review_case(project_id,id,intake_id,gate,state) VALUES($1::uuid,$2::uuid,$3::uuid,'Gate1','Draft')",project.ToString(),Guid.NewGuid().ToString(),intake.ToString());
        designs.Attach(s,project,intake,"Requirement",".txt",System.Text.Encoding.UTF8.GetBytes(text),null);
        Event(s,project,intake,"RequirementCreated",Contract.Hash(text));s.Commit();return(project,intake);
    }
    public void Revise(Guid p,Guid i,long expected,string text,int? step=null)
    {
        using var s=Open(WorkspaceAction.AuthorDraft);Lock(s,p);var c=DesignCase(s,p,i);
        if(c[1] is not("Draft" or "ChangesRequested") || long.Parse(c[2]!)!=expected)throw new StaleVersionException();
        if(step is not(null or 1 or 2))throw new ArgumentException("Invalid requirement step.");
        if(designs.Read(s,p,i).Text!=text)designs.ReviseText(s,p,i,text);s.Query("UPDATE reviews.review_case SET row_version=row_version+1,wizard_step=coalesce($3::int,wizard_step) WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0],step?.ToString());Event(s,p,i,"RequirementRevised",Contract.Hash(text));s.Commit();
    }
    public Guid SubmitDesign(Guid p,Guid i,long expected)
    {
        var selected=gate1.Preparation(p,i).ProposalIds;
        return gate1.Submit(p,i,expected,selected);
    }
    public DevelopmentView Read(Guid p,Guid i)
    {
        var d=gate1.Read(p,i);using var s=Open();var baseline=Baseline(s,p,i);var latest=Latest(s,p,i,"Gate2");CodeReport? report=null;
        if(latest is not null)report=Report(s,p,Guid.Parse(latest[0]!));
        var quality=latest is null || latest[2]!="Approved"?null:Approval(s,p,"Gate2",Guid.Parse(latest[0]!));
        var acceptance=quality is null || latest is null?null:Accepted(s,p,i,Guid.Parse(latest[0]!),Guid.Parse(quality));
        var closed=report is null?null:s.Query("SELECT id::text FROM governance.final_release_decision WHERE project_id=$1::uuid AND baseline_id=$2::uuid AND revision_id=$3::uuid ORDER BY decided_at DESC LIMIT 1",p.ToString(),report.Baseline.ToString(),report.Revision.ToString()).FirstOrDefault()?[0];
        if(baseline is null || report?.Baseline!=Guid.Parse(baseline[0]!)) {quality=null;acceptance=null;closed=null;}
        var returned=report is not null && FinalReturned(s,p,report);if(returned){quality=null;acceptance=null;}
        var (progress,next)=Status(d.State,baseline is null?null:Guid.Parse(baseline[0]!),report,returned?"ChangesRequested":latest?[2],quality,acceptance,closed,d.WizardStep);
        if(returned)next="最終人工審核已退件；依紀錄修正、提交新程式版本，重新完成品質與使用驗收。";
        if(d.State is "Draft" or "ChangesRequested")next=gate1.Preparation(p,i).Next;
        var history=s.Query("SELECT r.id::text,r.version::text,r.gate,r.started_at::text,r.design_digest,r.revision_id::text FROM reviews.review_run r JOIN reviews.review_case c ON (c.project_id,c.id)=(r.project_id,r.review_case_id) WHERE c.project_id=$1::uuid AND c.intake_id=$2::uuid ORDER BY r.started_at",p.ToString(),i.ToString());
        var decisions=s.Query("SELECT a.purpose,a.decision,a.reason,a.human_subject_id,a.decided_at::text,a.target_id::text FROM governance.approval a JOIN design.design_version v ON (v.project_id,v.id)=(a.project_id,a.design_version_id) WHERE v.project_id=$1::uuid AND v.intake_id=$2::uuid ORDER BY a.decided_at",p.ToString(),i.ToString());
        var aiCodeReview=report is null?null:ReadAiCodeReviewInternal(s,p,report.Run);
        return new(s.Query("SELECT name FROM catalog.project WHERE id=$1::uuid",p.ToString())[0][0]!,d,designs.Guidance(s,p,i),designs.GuidanceIsCurrent(s,p,i),baseline is null?null:Guid.Parse(baseline[0]!),progress,next,report,latest is null?null:long.Parse(latest[3]!),quality is null?null:Guid.Parse(quality),acceptance is null?null:Guid.Parse(acceptance),closed is null?null:Guid.Parse(closed),history,decisions,aiCodeReview);
    }
    private static (string Progress,string Next) Status(string design,Guid? baseline,CodeReport? report,string? codeState,string? quality,string? acceptance,string? closure,int wizardStep=1)
    {
        if(closure is not null)return("已結案（DEV）","查看審核報告及結案證據");
        if(design=="ChangesRequested")return("需求待補充","依人工意見修訂需求，重新整理並送確認");
        if(design=="EngineerConfirmed")return("設計已確認（DEV）","下載開發規格，開始開發");
        if(design=="AwaitingHuman")return("設計待確認","等待獨立審核者確認設計");
        if(design=="Draft")return wizardStep switch {2=>("需求待補充","讀取文件或保存回答，前往設計草案"),3=>("設計草案待確認","編修設計分工，前往確認與下載"),4=>("設計待工程師確認","確認此版設計與未驗證事項；開發前無須等待獨立人工審核"),_=>("需求整理中","保存需求及附件，前往讀取與補充")};
        if(design is not("Approved" or "Developing"))return("需求整理中","查看案件狀態與下一步");
        if(report is null || baseline is null || report.Baseline!=baseline)return("開發中","取得開發規格，完成開發後提交程式碼");
        if(report.Inspection.Category=="MustFix")return("程式需要修正","依問題證據修正後重新提交程式");
        if(report.Inspection.Category=="InsufficientInformation")return("程式資料待補充","補交可讀原始碼ZIP、測試紀錄及執行說明");
        if(quality is null)return codeState=="ChangesRequested"?("程式需要修正","依人工意見修正並重新送審"):("品質待人工確認","等待人工對照開發前確認設計與靜態檢查結果");
        return acceptance is null?("等待使用驗收","由獨立RD記錄實際操作與驗收結果"):("等待授權結案","由獨立授權人核對設計、品質與使用驗收後結案");
    }
    public DownloadedArtifact DesignDocument(Guid p,Guid i)
    {
        using var s=Open();var b=Baseline(s,p,i)??throw new ArgumentException("設計尚未經人工確認。");return designs.ExportApproved(s,p,i,Guid.Parse(b[0]!));
    }
    public Guid SubmitCode(Guid p,Guid i,Guid expectedBaseline,byte[]? package,string? repositoryUri,string? commit,string instructions,string testRecord)
    {
        Contract.Text(instructions);Contract.Text(testRecord);
        if(!string.IsNullOrWhiteSpace(repositoryUri)){
            if(!Uri.TryCreate(repositoryUri,UriKind.Absolute,out var uri) || uri.Scheme!="https" || uri.UserInfo.Length>0 || uri.Query.Length>0 || uri.Fragment.Length>0)throw new ArgumentException("請提供不含帳密、查詢參數或片段的HTTPS Git來源網址。");
            _=new CommitId(commit!);
        }else if(!string.IsNullOrWhiteSpace(commit))throw new ArgumentException("有Commit時也需提供Git來源網址。");
        if(package is null && string.IsNullOrWhiteSpace(repositoryUri))throw new ArgumentException("請上傳程式ZIP，或提供Git來源與完整Commit。");
        var inspection=package is null?new SourceInspection("source-inspection/1.0","Git source unavailable","1.0","InsufficientInformation","Git授權擷取尚未接入，未讀取此Commit",[],[],["請補交對應原始碼ZIP；平台沒有查詢或執行該Repository。"]):inspector.Inspect(package);
        using var s=Open(WorkspaceAction.AuthorDraft);Lock(s,p);var c=DesignCase(s,p,i);var b=Baseline(s,p,i);
        if(c[1] is not("Approved" or "Developing") || b is null || Guid.Parse(b[0]!)!=expectedBaseline)throw new StaleVersionException();
        if(CurrentClosure(s,p,i))throw new InvalidOperationException("此版本已結案；請建立新的開發案件。");
        var codeCase=EnsureCase(s,p,i,"Gate2");if(codeCase[1]=="AwaitingHuman")throw new InvalidOperationException("此版程式仍等待人工處理，請先取得審核結果再重送。");
        if(codeCase[1]=="Approved")SetState(s,p,Guid.Parse(codeCase[0]!),"ChangesRequested");
        var runId=Guid.NewGuid();string? key=null;string? packageDigest=null;
        if(package is not null){packageDigest=Convert.ToHexStringLower(SHA256.HashData(package));key=files.Put(p,runId,Guid.NewGuid(),".zip",package);}
        var sourceCommit=packageDigest??new CommitId(commit!).Value;
        var repo=s.Query("SELECT id::text FROM catalog.repository WHERE project_id=$1::uuid AND remote_uri=$2",p.ToString(),"urn:ai-sqg:submission:"+i).FirstOrDefault()?[0];
        if(repo is null){repo=Guid.NewGuid().ToString();s.Query("INSERT INTO catalog.repository(project_id,id,name,remote_uri) VALUES($1::uuid,$2::uuid,'受控程式提交',$3)",p.ToString(),repo,"urn:ai-sqg:submission:"+i);}
        var revision=s.Query("SELECT id::text FROM catalog.revision WHERE project_id=$1::uuid AND repository_id=$2::uuid AND commit_sha=$3",p.ToString(),repo,sourceCommit).FirstOrDefault()?[0];
        if(revision is null){revision=Guid.NewGuid().ToString();s.Query("INSERT INTO catalog.revision(project_id,id,repository_id,commit_sha,captured_at) VALUES($1::uuid,$2::uuid,$3::uuid,$4,clock_timestamp())",p.ToString(),revision,repo,sourceCommit);}
        var scope=new ReviewScope(new(p),Guid.Parse(b[1]!),expectedBaseline,b[2]!,new(Guid.Parse(revision),Guid.Parse(repo),new(sourceCommit)));
        var body=new CodeReport("development-report/1.0",runId,expectedBaseline,scope.DesignVersionId,scope.DesignDigest,Guid.Parse(revision),sourceCommit,package is null?"GitReference":"ControlledZip",repositoryUri,commit,key,packageDigest,instructions,testRecord,inspection,DateTimeOffset.UtcNow);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(body);var result=Convert.ToHexStringLower(SHA256.HashData(bytes));files.Put(p,runId,runId,".json",bytes);
        var run=NewRun(s,p,Guid.Parse(codeCase[0]!),GateType.Gate2,scope,b[3] is null?null:Guid.Parse(b[3]!),result,runId);
        var use=s.Query("SELECT id::text,state FROM reviews.review_case WHERE project_id=$1::uuid AND intake_id=$2::uuid AND gate='Gate3'",p.ToString(),i.ToString()).FirstOrDefault();
        if(use is not null && use[1]!="Draft")SetState(s,p,Guid.Parse(use[0]!),"ChangesRequested");
        foreach(var finding in inspection.Issues){
            s.Query("INSERT INTO reviews.finding(project_id,id,review_run_id,rule_version_id,summary,severity,certainty,file_path,start_line) VALUES($1::uuid,$2::uuid,$3::uuid,$4::uuid,$5,$6,$7,$8,$9::int)",p.ToString(),finding.Id.ToString(),run.Id.ToString(),StaticRules[finding.Rule-1].ToString(),finding.Summary,finding.Severity,finding.Certainty,finding.File,finding.Line.ToString());
            s.Query("INSERT INTO reviews.evidence(project_id,id,finding_id,kind,source,store_id,object_key,content_digest,excerpt,captured_at,file_path,start_line) VALUES($1::uuid,$2::uuid,$3::uuid,'ProgramFile','受控ZIP靜態讀取','phase1-dev',$4,$5,$6,clock_timestamp(),$7,$8::int)",p.ToString(),Guid.NewGuid().ToString(),finding.Id.ToString(),key,packageDigest,finding.Evidence,finding.File,finding.Line.ToString());
        }
        SetState(s,p,Guid.Parse(codeCase[0]!),inspection.Category is "MustFix" or "InsufficientInformation"?"ChangesRequested":"AwaitingHuman");Event(s,p,i,"CodeSubmitted",result);Event(s,p,i,"StaticReviewCompleted",result);s.Commit();return run.Id;
    }
    public void Quality(Guid p,Guid i,Guid expectedRun,long expectedCounter,bool approve,bool checkedDesign,string reason,bool majorChange)
    {
        Contract.Text(reason);using var s=Open(WorkspaceAction.ReviewGate1);Lock(s,p);
        var latest=Latest(s,p,i,"Gate2")??throw new StaleVersionException();
        if(Guid.Parse(latest[0]!)!=expectedRun || latest[2]!="AwaitingHuman" || long.Parse(latest[3]!)!=expectedCounter)throw new StaleVersionException();
        var report=Report(s,p,expectedRun);RequireCurrent(s,p,i,report);
        if(approve && (!checkedDesign || majorChange || report.Inspection.Category is "MustFix" or "InsufficientInformation"))throw new InvalidOperationException("必修／資訊不足／重大設計變更不可核准；請退回補正。");
        var run=RestoreRuns(s,p,Guid.Parse(latest[1]!),GateType.Gate2).Last();
        governance.Record(s,ApprovalPurpose.Gate2,run.Id,run.Scope,run.SnapshotDigest,IntakeOwner(s,p,i),approve?HumanDecision.Approved:HumanDecision.ChangesRequested,JsonSerializer.Serialize(new{reason,manualDesignQualitySecurityReview=checkedDesign,majorChange,realAiEnabled=false}),run.PrerequisiteApprovalId is null?[]:[run.PrerequisiteApprovalId.Value]);
        if(approve)foreach(var issue in report.Inspection.Issues)s.Query("INSERT INTO reviews.correction_record(project_id,id,finding_id,original_revision_id,corrected_revision_id,verification_run_id,description,recorded_at) VALUES($1::uuid,$2::uuid,$3::uuid,$4::uuid,$4::uuid,$5::uuid,$6,clock_timestamp())",p.ToString(),Guid.NewGuid().ToString(),issue.Id.ToString(),report.Revision.ToString(),run.Id.ToString(),"人工確認此建議不構成阻擋；未聲稱原始碼已修改："+reason);
        SetState(s,p,Guid.Parse(latest[1]!),approve?"Approved":"ChangesRequested");
        if(majorChange){var conformance=Guid.NewGuid();s.Query("INSERT INTO reviews.design_conformance(project_id,id,review_run_id) VALUES($1::uuid,$2::uuid,$3::uuid)",p.ToString(),conformance.ToString(),run.Id.ToString());
            s.Query("INSERT INTO reviews.conformance_difference(project_id,id,conformance_id,design_element,actual_behavior,reason,is_major) VALUES($1::uuid,$2::uuid,$3::uuid,'核准設計與程式差異','人工確認需要重新審查設計',$4,true)",p.ToString(),Guid.NewGuid().ToString(),conformance.ToString(),reason);
            var design=DesignCase(s,p,i);SetState(s,p,Guid.Parse(design[0]!),"ChangesRequested");Event(s,p,i,"DesignReReviewRequired",run.Scope.DesignDigest);}
        Event(s,p,i,approve?"QualityApproved":"QualityReturned",run.SnapshotDigest);s.Commit();
    }
    public void Accept(Guid p,Guid i,Guid expectedRun,bool accepted,string scenario,string observations,int manual,int repeats,int switches)
    {
        Contract.Text(scenario);Contract.Text(observations);if(manual<0 || repeats<0 || switches<0)throw new ArgumentException("操作次數不可為負值。");
        using var s=Open(WorkspaceAction.AcceptUse);Lock(s,p);var latest=Latest(s,p,i,"Gate2")??throw new StaleVersionException();
        if(Guid.Parse(latest[0]!)!=expectedRun || latest[2]!="Approved")throw new StaleVersionException();var report=Report(s,p,expectedRun);RequireCurrent(s,p,i,report);
        var proof=Approval(s,p,"Gate2",expectedRun)??throw new InvalidOperationException("程式品質尚未人工確認。");
        var quality=RestoreRuns(s,p,Guid.Parse(latest[1]!),GateType.Gate2).Last();var use=EnsureCase(s,p,i,"Gate3");
        if(use[1]=="Approved")throw new InvalidOperationException("此版本已完成使用驗收。");
        SetState(s,p,Guid.Parse(use[0]!),"AwaitingHuman");
        var digest=Contract.Hash(scenario,observations,accepted.ToString(),manual.ToString(),repeats.ToString(),switches.ToString());
        var run=NewRun(s,p,Guid.Parse(use[0]!),GateType.Gate3,quality.Scope,Guid.Parse(proof),digest,Guid.NewGuid());var session=Guid.NewGuid();
        s.Query("INSERT INTO reviews.acceptance_session(project_id,id,review_run_id,rd_subject_id,scenario,outcome,captured_at) VALUES($1::uuid,$2::uuid,$3::uuid,$4,$5,$6,clock_timestamp())",p.ToString(),session.ToString(),run.Id.ToString(),actor.Subject,scenario,accepted?"Accepted":"ChangesRequested");
        s.Query("INSERT INTO reviews.acceptance_step(project_id,id,session_id,sequence,expected,actual,manual_actions,repeated_inputs,page_switches,safety_step_required,pain_point) VALUES($1::uuid,$2::uuid,$3::uuid,1,$4,$5,$6::int,$7::int,$8::int,true,$5)",p.ToString(),Guid.NewGuid().ToString(),session.ToString(),scenario,observations,manual.ToString(),repeats.ToString(),switches.ToString());
        governance.Record(s,ApprovalPurpose.Gate3,run.Id,run.Scope,run.SnapshotDigest,IntakeOwner(s,p,i),accepted?HumanDecision.Approved:HumanDecision.ChangesRequested,observations,[Guid.Parse(proof)]);
        SetState(s,p,Guid.Parse(use[0]!),accepted?"Approved":"ChangesRequested");
        if(!accepted)SetState(s,p,Guid.Parse(latest[1]!),"ChangesRequested");Event(s,p,i,accepted?"UseAccepted":"UseChangesRequested",digest);s.Commit();
    }
    public Guid Close(Guid p,Guid i,Guid expectedRun,string reason,bool returnForRevision=false)
    {
        Contract.Text(reason);using var s=Open(WorkspaceAction.CloseCase);Lock(s,p);
        var latest=Latest(s,p,i,"Gate2")??throw new StaleVersionException();if(Guid.Parse(latest[0]!)!=expectedRun || latest[2]!="Approved")throw new StaleVersionException();
        var report=Report(s,p,expectedRun);RequireCurrent(s,p,i,report);
        if(FinalReturned(s,p,report))throw new StaleVersionException("最終審核已退件；請提交新程式版本並重新完成品質與使用驗收。");
        if(report.Inspection.Category is "MustFix" or "InsufficientInformation" || CurrentClosure(s,p,i))throw new InvalidOperationException("此案件有阻擋項目或已結案。");
        var g2=Approval(s,p,"Gate2",expectedRun)??throw new InvalidOperationException("缺少品質確認。");var g3=Accepted(s,p,i,expectedRun,Guid.Parse(g2))??throw new InvalidOperationException("尚未完成必要的RD使用驗收。");
        var b=Baseline(s,p,i)!;var run=RestoreRuns(s,p,Guid.Parse(latest[1]!),GateType.Gate2).Last();
        if(returnForRevision){governance.ReturnFinal(s,run.Scope,b[3] is null?[Guid.Parse(g2),Guid.Parse(g3)]:[Guid.Parse(b[3]!),Guid.Parse(g2),Guid.Parse(g3)],reason);Event(s,p,i,"FinalReleaseReturned",Contract.Hash(run.Scope.Digest,reason));s.Commit();return Guid.Empty;}
        var id=governance.Close(s,run.Scope,b[3] is null?[Guid.Parse(g2),Guid.Parse(g3)]:[Guid.Parse(b[3]!),Guid.Parse(g2),Guid.Parse(g3)],reason);Event(s,p,i,"DevelopmentCaseClosed",Contract.Hash(id.ToString(),run.Scope.Digest));s.Commit();return id;
    }
    public CodeReport Report(Guid p,Guid i,Guid run)
    {
        using var s=Open();DesignCase(s,p,i);
        if(s.Query("SELECT r.id FROM reviews.review_run r JOIN reviews.review_case c ON (c.project_id,c.id)=(r.project_id,r.review_case_id) WHERE c.project_id=$1::uuid AND c.intake_id=$2::uuid AND r.id=$3::uuid AND r.gate='Gate2'",p.ToString(),i.ToString(),run.ToString()).Count!=1)throw new UnauthorizedAccessException();return Report(s,p,run);
    }
    private const string RealCodeReviewPrefix="RealAiCodeReview:";
    private AiAnalysisSnapshot? ReadAiCodeReviewInternal(IDataSession s,Guid p,Guid run)
    {
        var rows=s.Query("SELECT action,after_digest FROM governance.audit_log WHERE project_id=$1::uuid AND target_id=$2::uuid AND action LIKE 'RealAiCodeReview:%' ORDER BY recorded_at DESC LIMIT 1",p.ToString(),run.ToString());
        if(rows.Count==0)return null;
        var action=rows[0][0]!;var digest=rows[0][1]!;
        var idPart=action.Length>RealCodeReviewPrefix.Length?action[RealCodeReviewPrefix.Length..]:"";
        if(!Guid.TryParse(idPart,out var artifactId))return null;
        var key=$"{p:D}/{run:D}/{artifactId:D}.json";
        var rep=JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(key,digest))??throw new InvalidOperationException("AI 程式碼審查報告完整性驗證失敗。");
        return new AiAnalysisSnapshot(rep,key,digest,true);
    }
    public AiAnalysisSnapshot? ReadAiCodeReview(Guid p,Guid i,Guid run)
    {
        using var s=Open();DesignCase(s,p,i);
        if(s.Query("SELECT r.id FROM reviews.review_run r JOIN reviews.review_case c ON (c.project_id,c.id)=(r.project_id,r.review_case_id) WHERE c.project_id=$1::uuid AND c.intake_id=$2::uuid AND r.id=$3::uuid AND r.gate='Gate2'",p.ToString(),i.ToString(),run.ToString()).Count!=1)throw new UnauthorizedAccessException();
        return ReadAiCodeReviewInternal(s,p,run);
    }
    public async Task<AiAnalysisSnapshot> RunAiCodeReviewAsync(Guid p,Guid i,Guid run,CancellationToken ct)
    {
        WorkspaceAction op;
        if(actor.Subject=="dev-engineer")op=WorkspaceAction.AuthorDraft;
        else if(actor.Subject=="dev-reviewer")op=WorkspaceAction.ReviewGate1;
        else if(actor.Subject.StartsWith("csit:",StringComparison.Ordinal))
        {
            using var rs=Open(WorkspaceAction.Read);
            op=string.Equals(IntakeOwner(rs,p,i),actor.Subject,StringComparison.OrdinalIgnoreCase)?WorkspaceAction.AuthorDraft:WorkspaceAction.ReviewGate1;
        }
        else throw new UnauthorizedAccessException("僅開發工程師或品質審核者可執行 AI 程式碼審查。");
        access.Require(actor,op);
        if(!ai.Availability.Available || !ai.Availability.IsRealModel)
            throw new InvalidOperationException("DGX 真實 AI 服務尚未啟用。");
        AiAnalysisRequest request;
        using(var s=Open(op))
        {
            DesignCase(s,p,i);
            var runRows=s.Query("SELECT r.design_version_id::text,r.baseline_id::text,r.design_digest,r.revision_id::text,v.repository_id::text,v.commit_sha FROM reviews.review_run r JOIN reviews.review_case c ON (c.project_id,c.id)=(r.project_id,r.review_case_id) JOIN catalog.revision v ON (v.project_id,v.id)=(r.project_id,r.revision_id) WHERE c.project_id=$1::uuid AND c.intake_id=$2::uuid AND r.id=$3::uuid AND r.gate='Gate2'",p.ToString(),i.ToString(),run.ToString());
            if(runRows.Count!=1)throw new UnauthorizedAccessException("找不到對應的程式審查版本。");
            var report=Report(s,p,run);
            if(report.PackageKey is null || report.PackageDigest is null)
                throw new ArgumentException("請先提交受控原始碼 ZIP，才能執行 DGX AI 程式碼審查。");
            var rr=runRows[0];
            var scope=new ReviewScope(new(p),Guid.Parse(rr[0]!),Guid.Parse(rr[1]!),rr[2]!,new(Guid.Parse(rr[3]!),Guid.Parse(rr[4]!),new(rr[5]!)));
            var designDoc=designs.ExportApproved(s,p,i,report.Baseline);
            var designSnapId=Guid.NewGuid();
            var designKey=files.Put(p,run,designSnapId,".md",designDoc.Content);
            var designDigest=Convert.ToHexStringLower(SHA256.HashData(designDoc.Content));
            var inputs=new AiInputReference[]{
                new(new(p),designSnapId,AiInputKind.DesignBasis,new("phase1-dev",designKey),designDigest,"text/markdown","ReadSuccess"),
                new(new(p),report.Revision,AiInputKind.SourceCode,new("phase1-dev",report.PackageKey),report.PackageDigest,"application/zip","ReadSuccess")
            };
            request=new AiAnalysisRequest(run,new(p),AiAnalysisTask.CodeReview,inputs,scope);
        }
        var result=await ai.AnalyzeAsync(request,ct);
        if(result.Status!=AdapterStatus.Completed || result.Artifacts.Length!=1 || result.InputDigest!=request.InputDigest)
            throw new InvalidOperationException(result.Message);
        var artifact=result.Artifacts[0];
        var parsed=JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(artifact.Location.ObjectKey,artifact.Digest))
            ?? throw new InvalidOperationException("AI 程式碼審查結果無法驗證。");
        var artifactId=Path.GetFileNameWithoutExtension(artifact.Location.ObjectKey);
        using(var s=Open(op))
        {
            Lock(s,p);DesignCase(s,p,i);
            Event(s,p,run,RealCodeReviewPrefix+artifactId,artifact.Digest);
            s.Commit();
        }
        return new AiAnalysisSnapshot(parsed,artifact.Location.ObjectKey,artifact.Digest,true);
    }
    public DownloadedArtifact SourcePackage(Guid p,Guid i,Guid run)
    {
        var report=Report(p,i,run);if(report.PackageKey is null || report.PackageDigest is null || !report.PackageKey.StartsWith($"{p:D}/{run:D}/",StringComparison.Ordinal))throw new ArgumentException("此來源尚未有可取得的程式ZIP。");
        return new(files.Read(report.PackageKey,report.PackageDigest),$"程式來源-{run.ToString()[..8]}.zip");
    }
    private CodeReport Report(IDataSession s,Guid p,Guid run)
    {
        var rows=s.Query("SELECT result_digest FROM reviews.review_run WHERE project_id=$1::uuid AND id=$2::uuid AND gate='Gate2'",p.ToString(),run.ToString());if(rows.Count!=1)throw new UnauthorizedAccessException();
        return JsonSerializer.Deserialize<CodeReport>(files.Read($"{p:D}/{run:D}/{run:D}.json",rows[0][0]!))??throw new InvalidOperationException("報告完整性驗證失敗。");
    }
    private ReviewRun NewRun(IDataSession s,Guid p,Guid caseId,GateType gate,ReviewScope scope,Guid? prior,string result,Guid id)
    {
        var history=RestoreRuns(s,p,caseId,gate);var previous=history.LastOrDefault();var at=Now();
        Guid[] rules=gate==GateType.Gate3?[Guid.Parse("33333333-3333-4333-8333-333333333334")]:StaticRules;
        var basis=gate==GateType.Gate2?governance.EngineerBasis(s,scope):null;
        var run=ReviewRun.Start(id,caseId,gate,scope,previous is null?1:previous.Version+1,rules,Contract.Hash(gate==GateType.Gate3?"manual-rd-acceptance/1.0":"controlled-static/1.0","manual-confirmation-required"),at,prior is null?null:governance.Read(s,p,prior.Value),previous,basis);
        run.Complete(result,Now());
        s.Query("INSERT INTO reviews.review_run(project_id,id,review_case_id,gate,design_version_id,baseline_id,design_digest,revision_id,tool_manifest_digest,version,previous_run_id,prerequisite_approval_id,status,result_digest,completed_snapshot_digest,started_at,completed_at,engineer_confirmation_digest) VALUES($1::uuid,$2::uuid,$3::uuid,$4,$5::uuid,$6::uuid,$7,$8::uuid,$9,$10::int,$11::uuid,$12::uuid,'Completed',$13,$14,$15::timestamptz,$16::timestamptz,$17)",p.ToString(),id.ToString(),caseId.ToString(),gate.ToString(),scope.DesignVersionId.ToString(),scope.DesignBaselineId.ToString(),scope.DesignDigest,scope.Source!.RevisionId.ToString(),run.ToolManifestDigest,run.Version.ToString(),run.PreviousRunId?.ToString(),prior?.ToString(),result,run.SnapshotDigest,run.StartedAt.ToString("O"),run.CompletedAt!.Value.ToString("O"),run.EngineerConfirmationDigest);
        foreach(var rule in rules)s.Query("INSERT INTO reviews.run_rule_version(project_id,id,review_run_id,rule_version_id) VALUES($1::uuid,$2::uuid,$3::uuid,$4::uuid)",p.ToString(),Guid.NewGuid().ToString(),id.ToString(),rule.ToString());return run;
    }
    private List<ReviewRun> RestoreRuns(IDataSession s,Guid p,Guid caseId,GateType gate)
    {
        var rows=s.Query("SELECT r.id::text,r.design_version_id::text,r.baseline_id::text,r.design_digest,r.revision_id::text,r.tool_manifest_digest,r.version::text,r.prerequisite_approval_id::text,r.result_digest,r.started_at::text,r.completed_at::text,r.completed_snapshot_digest,v.repository_id::text,v.commit_sha,r.engineer_confirmation_digest FROM reviews.review_run r JOIN catalog.revision v ON (v.project_id,v.id)=(r.project_id,r.revision_id) WHERE r.project_id=$1::uuid AND r.review_case_id=$2::uuid ORDER BY r.version",p.ToString(),caseId.ToString());
        var result=new List<ReviewRun>();foreach(var r in rows){
            var rules=s.Query("SELECT rule_version_id::text FROM reviews.run_rule_version WHERE project_id=$1::uuid AND review_run_id=$2::uuid",p.ToString(),r[0]).Select(x=>Guid.Parse(x[0]!));
            var scope=new ReviewScope(new(p),Guid.Parse(r[1]!),Guid.Parse(r[2]!),r[3]!,new(Guid.Parse(r[4]!),Guid.Parse(r[12]!),new(r[13]!)));
            var run=ReviewRun.Start(Guid.Parse(r[0]!),caseId,gate,scope,int.Parse(r[6]!),rules,r[5]!,DateTimeOffset.Parse(r[9]!),r[7] is null?null:governance.Read(s,p,Guid.Parse(r[7]!)),result.LastOrDefault(),r[14] is null?null:governance.EngineerBasis(s,scope));
            run.Complete(r[8]!,DateTimeOffset.Parse(r[10]!));if(run.SnapshotDigest!=r[11])throw new InvalidOperationException("審核版本快照不一致。");result.Add(run);
        }return result;
    }
    private static DateTimeOffset Now()=>new(DateTimeOffset.UtcNow.Ticks/10*10,TimeSpan.Zero);
    private IDataSession Open(WorkspaceAction action=WorkspaceAction.Read)=>sessions.Open(access.Require(actor,action));
    private static string IntakeOwner(IDataSession s,Guid p,Guid i)=>s.Query("SELECT submitted_by FROM design.requirement_intake WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),i.ToString()).SingleOrDefault()?[0]??throw new UnauthorizedAccessException("案件不存在或未獲授權。");
    private static void Lock(IDataSession s,Guid p)=>s.Query("SELECT pg_advisory_xact_lock(hashtextextended($1,0))",p.ToString());
    private static void Event(IDataSession s,Guid p,Guid i,string action,string digest)=>s.Query("SELECT governance.record_dev_event($1::uuid,$2,$3::uuid,$4)",p.ToString(),action,i.ToString(),digest);
    private static string?[] DesignCase(IDataSession s,Guid p,Guid i)=>s.Query("SELECT id::text,state,row_version::text FROM reviews.review_case WHERE project_id=$1::uuid AND intake_id=$2::uuid AND gate='Gate1'",p.ToString(),i.ToString()).SingleOrDefault()??throw new UnauthorizedAccessException("案件不存在或未獲授權。");
    private static string?[]? Baseline(IDataSession s,Guid p,Guid i)=>s.Query("SELECT b.id::text,b.design_version_id::text,b.design_digest,b.approval_id::text FROM design.design_baseline b JOIN design.design_version v ON (v.project_id,v.id)=(b.project_id,b.design_version_id) WHERE b.project_id=$1::uuid AND v.intake_id=$2::uuid ORDER BY v.version DESC LIMIT 1",p.ToString(),i.ToString()).FirstOrDefault();
    private static string?[]? Latest(IDataSession s,Guid p,Guid i,string gate)=>s.Query("SELECT r.id::text,c.id::text,c.state,c.row_version::text FROM reviews.review_case c JOIN reviews.review_run r ON (r.project_id,r.review_case_id)=(c.project_id,c.id) WHERE c.project_id=$1::uuid AND c.intake_id=$2::uuid AND c.gate=$3 ORDER BY r.version DESC LIMIT 1",p.ToString(),i.ToString(),gate).FirstOrDefault();
    private static string? Approval(IDataSession s,Guid p,string purpose,Guid target)=>s.Query("SELECT id::text FROM governance.approval WHERE project_id=$1::uuid AND purpose=$2 AND target_id=$3::uuid AND decision='Approved' ORDER BY decided_at DESC LIMIT 1",p.ToString(),purpose,target.ToString()).FirstOrDefault()?[0];
    private static string? Accepted(IDataSession s,Guid p,Guid i,Guid qualityRun,Guid qualityProof)=>s.Query("SELECT a.id::text FROM reviews.review_case c JOIN reviews.review_run r ON (r.project_id,r.review_case_id)=(c.project_id,c.id) JOIN governance.approval a ON a.project_id=r.project_id AND a.target_id=r.id AND a.purpose='Gate3' AND a.decision='Approved' JOIN reviews.acceptance_session x ON (x.project_id,x.review_run_id)=(r.project_id,r.id) WHERE c.project_id=$1::uuid AND c.intake_id=$2::uuid AND c.gate='Gate3' AND c.state='Approved' AND r.prerequisite_approval_id=$3::uuid AND x.outcome='Accepted' ORDER BY r.version DESC LIMIT 1",p.ToString(),i.ToString(),qualityProof.ToString()).FirstOrDefault()?[0];
    private static string?[] EnsureCase(IDataSession s,Guid p,Guid i,string gate)
    {
        var rows=s.Query("SELECT id::text,state,row_version::text FROM reviews.review_case WHERE project_id=$1::uuid AND intake_id=$2::uuid AND gate=$3",p.ToString(),i.ToString(),gate);if(rows.Count>0)return rows.Single();
        var id=Guid.NewGuid();s.Query("INSERT INTO reviews.review_case(project_id,id,intake_id,gate,state) VALUES($1::uuid,$2::uuid,$3::uuid,$4,'Draft')",p.ToString(),id.ToString(),i.ToString(),gate);return[id.ToString(),"Draft","1"];
    }
    private static void SetState(IDataSession s,Guid p,Guid id,string state)=>s.Query("UPDATE reviews.review_case SET state=$3,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),id.ToString(),state);
    private static void RequireCurrent(IDataSession s,Guid p,Guid i,CodeReport report){var b=Baseline(s,p,i);if(DesignCase(s,p,i)[1] is not("Approved" or "Developing") || b is null || Guid.Parse(b[0]!)!=report.Baseline)throw new StaleVersionException();}
    private static bool FinalReturned(IDataSession s,Guid p,CodeReport report)=>s.Query("SELECT 1 FROM governance.approval WHERE project_id=$1::uuid AND purpose='FinalRelease' AND decision='ChangesRequested' AND baseline_id=$2::uuid AND revision_id=$3::uuid",p.ToString(),report.Baseline.ToString(),report.Revision.ToString()).Count>0;
    private static bool CurrentClosure(IDataSession s,Guid p,Guid i)=>s.Query("SELECT d.id FROM governance.final_release_decision d JOIN design.design_baseline b ON (b.project_id,b.id)=(d.project_id,d.baseline_id) JOIN design.design_version v ON (v.project_id,v.id)=(b.project_id,b.design_version_id) WHERE v.project_id=$1::uuid AND v.intake_id=$2::uuid AND b.id=(SELECT x.id FROM design.design_baseline x JOIN design.design_version y ON (y.project_id,y.id)=(x.project_id,x.design_version_id) WHERE y.project_id=$1::uuid AND y.intake_id=$2::uuid ORDER BY y.version DESC LIMIT 1)",p.ToString(),i.ToString()).Count>0;
}
