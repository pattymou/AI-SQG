using System.Text.Json;
using AI.SQG.SharedKernel;
using AI.SQG.Adapters.Abstractions;
using AI.SQG.Design.Contracts;
using AI.SQG.Governance.Contracts;

namespace AI.SQG.Reviews.Application;

public sealed record CaseSummary(Guid Intake,string Text,string State,long RowVersion);
public sealed record AiAnalysisSnapshot(AiAnalysisReport Report,string ArtifactKey,string ArtifactDigest,bool IsCurrent);
public sealed record CaseDetails(Guid Project,Guid Intake,Guid CaseId,string State,long RowVersion,
    Guid? SubmittedVersion,IntakeDetails Draft,IReadOnlyList<string?[]> Decisions,IReadOnlyList<string?[]> Events,int WizardStep=1);
public sealed class Gate1Workflow(IDataSessions sessions,ICurrentActor actor,IDesignDrafts design,IGateDecisions decisions,IWorkspaceAuthorization authorization,IDesignPreparation preparation,IAiAnalysis ai,IArtifactStore files)
{
    public IReadOnlyList<CaseSummary> List(Guid project)
    {
        using var s=sessions.Open(authorization.Require(actor,WorkspaceAction.Read));RequireProject(s,project);
        return s.Query("SELECT c.intake_id::text,i.text,c.state,c.row_version::text FROM reviews.review_case c JOIN design.requirement_intake i ON (i.project_id,i.id)=(c.project_id,c.intake_id) WHERE c.project_id=$1::uuid AND c.gate='Gate1' ORDER BY i.created_at DESC",project.ToString())
            .Select(r=>new CaseSummary(Guid.Parse(r[0]!),r[1]!,r[2]!,long.Parse(r[3]!))).ToArray();
    }
    public Guid Start(Guid project,string text)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);RequireProject(s,project);Lock(s,project);
        var id=design.Start(s,project,text);
        s.Query("INSERT INTO reviews.review_case(project_id,id,intake_id,gate,state) VALUES($1::uuid,$2::uuid,$3::uuid,'Gate1','Draft')",project.ToString(),Guid.NewGuid().ToString(),id.ToString());
        design.Attach(s,project,id,"Requirement",".txt",System.Text.Encoding.UTF8.GetBytes(text),null);
        Event(s,project,id,"RequirementCreated",Contract.Hash(text));s.Commit();return id;
    }
    public CaseDetails Read(Guid p,Guid i)
    {
        using var s=sessions.Open(authorization.Require(actor,WorkspaceAction.Read));var c=Case(s,p,i);var draft=design.Read(s,p,i);
        var history=s.Query("SELECT a.id::text,a.decision,a.human_subject_id,a.reason,a.decided_at::text,a.design_version_id::text FROM governance.approval a JOIN design.design_version v ON (v.project_id,v.id)=(a.project_id,a.design_version_id) WHERE v.project_id=$1::uuid AND v.intake_id=$2::uuid AND a.purpose='DesignBaseline' ORDER BY a.decided_at",p.ToString(),i.ToString());
        var events=s.Query("SELECT action,actor_subject_id,recorded_at::text,after_digest FROM governance.audit_log WHERE project_id=$1::uuid AND target_id=$2::uuid ORDER BY recorded_at",p.ToString(),i.ToString());
        return new(p,i,Guid.Parse(c[0]!),c[1]!,long.Parse(c[2]!),draft.Versions.FirstOrDefault()?.Id,draft,history,events,int.Parse(c[3]!));
    }
    public DownloadedArtifact Download(Guid p,Guid i,Guid artifact)
    { using var s=sessions.Open(authorization.Require(actor,WorkspaceAction.Read));Case(s,p,i);return design.Download(s,p,i,artifact); }
    public async Task Analyze(Guid p,Guid i,long expected,CancellationToken ct)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);var c=Mutable(s,p,i,expected);
        await design.AnalyzeAsync(s,p,i,ct);Bump(s,p,i,c[1]!,expected);s.Commit();
    }
    private const string RealDesignAiAuthor="DGX-AI-DESIGN/1.0";
    private AiAnalysisRequest BuildDesignAiRequest(IDataSession s,Guid p,Guid i)
    {
        var draft=design.Read(s,p,i);
        var inputs=new List<AiInputReference>();
        var req=draft.Artifacts.LastOrDefault(a=>a.Kind=="Requirement" && a.Location.ObjectKey.EndsWith(".txt",StringComparison.OrdinalIgnoreCase));
        if(req is not null)
            inputs.Add(new(new(p),req.ArtifactId,AiInputKind.Requirement,req.Location,req.Digest,"text/plain","ReadSuccess"));
        var prepRow=s.Query("SELECT id::text,object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject='LOCAL-GUIDED/1.0（非AI）'",p.ToString(),i.ToString())
            .Select(r=>new{Id=Guid.Parse(r[0]!),Key=r[1]!,Digest=r[2]!,State=JsonSerializer.Deserialize<PreparationState>(files.Read(r[1]!,r[2]!))!})
            .OrderByDescending(x=>x.State.RecordedAt).FirstOrDefault();
        if(prepRow is not null)
            inputs.Add(new(new(p),prepRow.Id,AiInputKind.DocumentText,new("phase1-dev",prepRow.Key),prepRow.Digest,"application/json","ReadSuccess"));
        foreach(var a in draft.Artifacts.Where(x=>x.Kind!="AiOutput" && x.ArtifactId!=req?.ArtifactId))
        {
            var ext=Path.GetExtension(a.Location.ObjectKey).ToLowerInvariant();
            if(ext is ".png" or ".jpg" or ".jpeg" or ".svg")
            {
                var media=ext switch{".png"=>"image/png",".svg"=>"image/svg+xml",_=>"image/jpeg"};
                inputs.Add(new(new(p),a.ArtifactId,AiInputKind.Image,a.Location,a.Digest,media,"NeedsHuman"));
            }
            else if(prepRow is null && ext is ".txt" or ".md" or ".mmd")
            {
                inputs.Add(new(new(p),a.ArtifactId,AiInputKind.DocumentText,a.Location,a.Digest,"text/plain","ReadSuccess"));
            }
        }
        if(!inputs.Any(x=>x.Kind==AiInputKind.Requirement))
            throw new InvalidOperationException("找不到受控需求文字附件，無法建立 AI 分析請求。");
        return new AiAnalysisRequest(i,new(p),AiAnalysisTask.Design,inputs);
    }
    public AiAnalysisSnapshot? ReadAiDesignAnalysis(Guid p,Guid i)
    {
        using var s=sessions.Open(authorization.Require(actor,WorkspaceAction.Read));Case(s,p,i);
        var currentDigest=BuildDesignAiRequest(s,p,i).InputDigest;
        var rows=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),RealDesignAiAuthor);
        if(rows.Count==0)return null;
        var latest=rows.Select(r=>{
            var key=r[0]!;var dig=r[1]!;
            var rep=JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(key,dig))!;
            return new AiAnalysisSnapshot(rep,key,dig,rep.InputDigest==currentDigest);
        }).OrderByDescending(x=>x.Report.CapturedAt).First();
        return latest;
    }
    public async Task<AiAnalysisSnapshot> RunAiDesignAnalysisAsync(Guid p,Guid i,CancellationToken ct)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        if(!ai.Availability.Available || !ai.Availability.IsRealModel)
            throw new InvalidOperationException("DGX 真實 AI 服務尚未啟用。");
        AiAnalysisRequest request;
        using(var s=sessions.Open(actor.Subject))
        {
            var c=Case(s,p,i);
            if(c[1] is not("Draft" or "ChangesRequested"))throw new StaleVersionException("案件目前不可更新設計分析。");
            request=BuildDesignAiRequest(s,p,i);
        }
        var result=await ai.AnalyzeAsync(request,ct);
        if(result.Status!=AdapterStatus.Completed || result.Artifacts.Length!=1 || result.InputDigest!=request.InputDigest)
            throw new InvalidOperationException(result.Message);
        var artifact=result.Artifacts[0];
        var report=JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(artifact.Location.ObjectKey,artifact.Digest))
            ?? throw new InvalidOperationException("AI 分析結果無法驗證。");
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        using(var s=sessions.Open(actor.Subject))
        {
            Lock(s,p);var c=Case(s,p,i);
            if(c[1] is not("Draft" or "ChangesRequested"))throw new StaleVersionException("分析期間案件狀態已變更。");
            design.RecordAiAnalysis(s,p,i,RealDesignAiAuthor,artifact.Digest,artifact.Location);
            Event(s,p,i,"RealAiDesignAnalysisCompleted",artifact.Digest);
            s.Commit();
        }
        return new AiAnalysisSnapshot(report,artifact.Location.ObjectKey,artifact.Digest,true);
    }
    public Guid Attach(Guid p,Guid i,long expected,string kind,string extension,byte[] bytes,Guid? previous,string? originalName=null)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);var c=Mutable(s,p,i,expected);
        var id=design.Attach(s,p,i,kind,extension,bytes,previous,originalName);Bump(s,p,i,c[1]!,expected);
        Event(s,p,i,"AttachmentAdded",Contract.Hash(id.ToString()));s.Commit();return id;
    }
    public void Propose(Guid p,Guid i,long expected,string responsibility,string contract,string reason,string reuse,string noSplit,string classification)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);var c=Mutable(s,p,i,expected);
        design.AddProposal(s,p,i,responsibility,contract,reason,reuse,noSplit,classification);Bump(s,p,i,c[1]!,expected);
        Event(s,p,i,"ModuleProposed",Contract.Hash(responsibility,contract,reason,reuse,noSplit,classification));s.Commit();
    }
    public PreparationState Preparation(Guid p,Guid i){using var s=sessions.Open(authorization.Require(actor,WorkspaceAction.Read));var c=Case(s,p,i);return preparation.Read(s,p,i) with{Step=int.Parse(c[3]!),Next=WizardNext(int.Parse(c[3]!),c[1]!)};}
    public PreparationState PrepareStep(Guid p,Guid i,long expected,PreparationEdit edit){
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);var c=Mutable(s,p,i,expected);
        if(edit.Action!="navigate")preparation.Edit(s,p,i,edit);
        var state=preparation.Read(s,p,i);var step=edit.Step??(edit.Action switch{"read" or "answers"=>2,"draft" or "save"=>3,"confirm"=>4,_=>int.Parse(c[3]!)});
        if(step is <1 or >4 || step>=3 && state.DesignText.Length==0 || step==4 && !state.ReadCompleted)throw new ArgumentException("Complete the prior input/draft before this step.");
        s.Query("UPDATE reviews.review_case SET wizard_step=$3::int,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0],step.ToString());Event(s,p,i,"WizardStepSaved",Contract.Hash(step.ToString()));s.Commit();return state with{Step=step,Next=WizardNext(step,c[1]!)};
    }
    private static string WizardNext(int step,string state)=>step switch{
        1=>"\u63cf\u8ff0\u9700\u6c42\u8207\u4e0a\u50b3\u6587\u4ef6\uff0c\u5132\u5b58\u5f8c\u524d\u5f80\u4e0b\u4e00\u6b65",
        2=>"\u78ba\u8a8d\u5be6\u969b\u8b80\u53d6\u72c0\u614b\u8207\u88dc\u5145\u56de\u7b54\uff0c\u518d\u67e5\u770b\u8a2d\u8a08\u5efa\u8b70",
        3=>"\u5132\u5b58\u8a2d\u8a08\u8207\u6a21\u7d44\u5206\u5de5\uff0c\u524d\u5f80\u7b2c4\u6b65\u78ba\u8a8d",
        _=>state=="EngineerConfirmed"?"\u4e0b\u8f09\u5df2\u78ba\u8a8d\u7684DEV\u958b\u767c\u898f\u683c\uff0c\u958b\u59cb\u958b\u767c":"\u78ba\u8a8d\u6b64\u7248\u8a2d\u8a08\u8207\u672a\u9a57\u8b49\u4e8b\u9805\uff1b\u958b\u767c\u524d\u7121\u9808\u7b49\u5f85\u7368\u7acb\u4eba\u5de5\u5be9\u6838"
    };
    public Guid ConfirmEngineering(Guid p,Guid i,long expected,bool acknowledged){
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);var c=Mutable(s,p,i,expected);
        if(c[3]!="4")throw new ArgumentException("Open the design confirmation step first.");
        preparation.Edit(s,p,i,new("ack-engineering",Confirm:acknowledged));var state=preparation.Read(s,p,i);
        var version=design.Prepare(s,p,i,state.ProposalIds);var id=Guid.NewGuid();var basis=design.FreezeEngineer(s,p,i,version,id,state);
        s.Query("UPDATE reviews.review_case SET state='EngineerConfirmed',wizard_step=4,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0]);
        Event(s,p,i,"EngineerDesignConfirmed",basis.ConfirmationDigest);s.Commit();return id;
    }
    public void BeginDevelopment(Guid p,Guid i,long expected){
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);Lock(s,p);var c=Case(s,p,i);
        if(c[1]!="EngineerConfirmed" || long.Parse(c[2]!)!=expected)throw new StaleVersionException();
        s.Query("UPDATE reviews.review_case SET state='Developing',wizard_step=4,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0]);Event(s,p,i,"DevelopmentStarted",Contract.Hash(p.ToString(),i.ToString()));s.Commit();
    }
    public void WithdrawLegacy(Guid p,Guid i,long expected){
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);Lock(s,p);var c=Case(s,p,i);
        if(c[1]!="AwaitingHuman" || long.Parse(c[2]!)!=expected)throw new StaleVersionException();
        s.Query("UPDATE reviews.review_case SET state='ChangesRequested',wizard_step=2,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0]);
        Event(s,p,i,"LegacyDesignSubmissionWithdrawn",Contract.Hash(c[0]!,"Owner-authorized DEV workflow change"));s.Commit();
    }
    public Guid Submit(Guid p,Guid i,long expected,Guid[] proposalIds)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);var c=Mutable(s,p,i,expected);
        preparation.RequireReady(s,p,i,proposalIds);
        var prepared=design.Prepare(s,p,i,proposalIds);var baseline=Guid.NewGuid();var run=Guid.NewGuid();
        var previous=s.Query("SELECT id::text,version::text FROM reviews.review_run WHERE project_id=$1::uuid AND review_case_id=$2::uuid ORDER BY version DESC LIMIT 1",p.ToString(),c[0]);
        s.Query("INSERT INTO reviews.review_run(project_id,id,review_case_id,gate,design_version_id,baseline_id,design_digest,tool_manifest_digest,version,previous_run_id,status,result_digest,completed_snapshot_digest,started_at,completed_at) VALUES($1::uuid,$2::uuid,$3::uuid,'Gate1',$4::uuid,$5::uuid,$6,$7,$8::int,$9::uuid,'Completed',$6,$6,clock_timestamp(),clock_timestamp())",p.ToString(),run.ToString(),c[0],prepared.VersionId.ToString(),baseline.ToString(),prepared.Digest,Contract.Hash("LOCAL-GUIDED/1.0","LocalDocumentReader/PdfPig0.1.16","RealAI=disabled"),(previous.Count==0 ? 1 : int.Parse(previous[0][1]!)+1).ToString(),previous.Count==0 ? null : previous[0][0]);
        s.Query("INSERT INTO reviews.run_rule_version(project_id,id,review_run_id,rule_version_id) VALUES($1::uuid,$2::uuid,$3::uuid,'22222222-2222-4222-8222-222222222222')",p.ToString(),Guid.NewGuid().ToString(),run.ToString());
        Bump(s,p,i,"AwaitingHuman",expected);Event(s,p,i,"Gate1Submitted",prepared.Digest);s.Commit();return prepared.VersionId;
    }
    public void Decide(Guid p,Guid i,long expected,Guid version,HumanDecision decision,string reason)
    {
        authorization.Require(actor,WorkspaceAction.ReviewGate1);
        if(decision is not (HumanDecision.Approved or HumanDecision.ChangesRequested)) throw new ArgumentException("請核准或退回修正。");
        using var s=sessions.Open(actor.Subject);Lock(s,p);var c=Case(s,p,i);
        if(c[1]!="AwaitingHuman" || long.Parse(c[2]!)!=expected) throw new StaleVersionException();
        var r=s.Query("SELECT r.design_version_id::text,r.baseline_id::text,r.design_digest,i.submitted_by FROM reviews.review_run r JOIN design.requirement_intake i ON i.project_id=r.project_id AND i.id=$3::uuid WHERE r.project_id=$1::uuid AND r.review_case_id=$2::uuid ORDER BY r.version DESC LIMIT 1",p.ToString(),c[0],i.ToString()).Single();
        if(Guid.Parse(r[0]!)!=version) throw new StaleVersionException();
        if(decision==HumanDecision.Approved && !preparation.Read(s,p,i).Ready)throw new ArgumentException("請先完成引導式設計準備。既有缺少確認證據的送審案需退回補齊，不能核准。");
        var receipt=decisions.Record(s,p,Guid.Parse(r[1]!),version,r[2]!,r[3]!,decision,reason);
        if(receipt is not null) design.Freeze(s,p,i,version,Guid.Parse(r[1]!),receipt);
        Bump(s,p,i,decision==HumanDecision.Approved ? "Approved":"ChangesRequested",expected);
        Event(s,p,i,decision==HumanDecision.Approved ? "Gate1Approved":"Gate1Returned",r[2]!);s.Commit();
    }
    private static void RequireProject(IDataSession s,Guid p) { if(s.Query("SELECT id FROM catalog.project WHERE id=$1::uuid",p.ToString()).Count!=1) throw new UnauthorizedAccessException("專案不可存取。"); }
    private static string?[] Case(IDataSession s,Guid p,Guid i)
    {
        var rows=s.Query("SELECT id::text,state,row_version::text,wizard_step::text FROM reviews.review_case WHERE project_id=$1::uuid AND intake_id=$2::uuid AND gate='Gate1'",p.ToString(),i.ToString());
        return rows.Count==1 ? rows[0] : throw new UnauthorizedAccessException("案件不可存取。");
    }
    private static void Lock(IDataSession s,Guid p) => s.Query("SELECT pg_advisory_xact_lock(hashtextextended($1,0))",p.ToString());
    private static string?[] Mutable(IDataSession s,Guid p,Guid i,long expected)
    {
        Lock(s,p);var c=Case(s,p,i);
        if(c[1] is not ("Draft" or "ChangesRequested") || long.Parse(c[2]!)!=expected) throw new StaleVersionException();return c;
    }
    private static void Bump(IDataSession s,Guid p,Guid i,string state,long expected)
    {
        if(s.Query("UPDATE reviews.review_case SET state=$3,row_version=row_version+1 WHERE project_id=$1::uuid AND intake_id=$2::uuid AND row_version=$4::bigint RETURNING id",p.ToString(),i.ToString(),state,expected.ToString()).Count!=1) throw new StaleVersionException();
    }
    private static void Event(IDataSession s,Guid p,Guid i,string action,string digest) => s.Query("SELECT governance.record_dev_event($1::uuid,$2,$3::uuid,$4)",p.ToString(),action,i.ToString(),digest);
}
