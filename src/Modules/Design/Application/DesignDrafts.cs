using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AI.SQG.SharedKernel;
using AI.SQG.Design.Domain;
using AI.SQG.Design.Contracts;
using AI.SQG.Adapters.Abstractions;

namespace AI.SQG.Design.Application;

public sealed class DesignDrafts(ICurrentActor actor,IArtifactStore files,IAiAdvisor advisor,IWorkspaceAuthorization authorization) : IDesignDrafts
{
    public IntakeDetails Read(IDataSession s,Guid p,Guid i)
    {
        var intake=Intake(s,p,i);
        var artifacts=Artifacts(s,p,i).Select(a=>new DesignArtifactSummary(a.Id,a.Version,a.Kind.ToString(),a.Origin.ToString(),a.AuthorSubject,a.Confirmation.ToString(),a.ConfirmedBy,a.Location,a.ContentDigest,a.PreviousArtifactId)).ToArray();
        var proposals=Proposals(s,p,i).Select(a=>new ModuleProposalSummary(a.Id,a.Responsibility,a.InterfaceContract,a.ChangeReason,a.ReusePotential,a.NoSplitRationale,a.ProposedClassification)).ToArray();
        var versions=s.Query("SELECT v.id::text,v.version::text,v.content_digest,b.id::text FROM design.design_version v LEFT JOIN design.design_baseline b ON b.project_id=v.project_id AND b.design_version_id=v.id WHERE v.project_id=$1::uuid AND v.intake_id=$2::uuid ORDER BY v.version DESC",p.ToString(),i.ToString())
            .Select(r=>new VersionInfo(Guid.Parse(r[0]!),int.Parse(r[1]!),r[2]!,r[3] is null ? null : Guid.Parse(r[3]!))).ToArray();
        return new(CurrentText(s,p,i),intake.SubmittedBy,artifacts,proposals,versions);
    }
    public DownloadedArtifact Download(IDataSession s,Guid p,Guid i,Guid artifact)
    {
        var rows=s.Query("SELECT object_key,content_digest,store_id,kind,version::text FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND id=$3::uuid",p.ToString(),i.ToString(),artifact.ToString());
        if(rows.Count!=1) throw new UnauthorizedAccessException();
        var row=rows[0];return new(ReadContent(p,new(row[2]!,row[0]!),row[1]!),row[3]+"-v"+row[4]+Path.GetExtension(row[0]));
    }
    private byte[] ReadContent(Guid project,ArtifactLocation location,string digest)
    {
        if(location.StoreId!="phase1-dev" || !location.ObjectKey.StartsWith(project.ToString("D")+"/",StringComparison.Ordinal))
            throw new UnauthorizedAccessException("附件位置不屬於此專案。");
        return files.Read(location.ObjectKey,digest);
    }
    public Guid Start(IDataSession s,Guid project,string requirement)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        var intake=new RequirementIntake(new ProjectId(project),Guid.NewGuid(),requirement,actor.Subject,DateTimeOffset.UtcNow);
        s.Query("INSERT INTO design.requirement_intake(project_id,id,text,submitted_by,created_at) VALUES($1::uuid,$2::uuid,$3,$4,$5::timestamptz)",project.ToString(),intake.Id.ToString(),intake.Text,intake.SubmittedBy,intake.CreatedAt.ToString("O"));
        return intake.Id;
    }
    public static readonly string[] Extensions=[".txt",".md",".mmd",".pdf",".docx",".png",".jpg",".jpeg",".svg"];
    public Guid Attach(IDataSession s,Guid project,Guid intake,string kind,string extension,byte[] bytes,Guid? previous,string? originalName=null)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        if(!Enum.TryParse<ArtifactKind>(kind,out var parsed) || !Enum.IsDefined(parsed) || parsed==ArtifactKind.AiOutput ||
           !Extensions.Contains(extension.ToLowerInvariant()) || bytes.Length is 0 or > 5*1024*1024) throw new ArgumentException("附件類型或大小不符；最多5MiB。");
        var id=Guid.NewGuid();var version=1;
        if(previous is not null) {
            var row=s.Query("SELECT version::text FROM design.design_artifact a WHERE project_id=$1::uuid AND intake_id=$2::uuid AND id=$3::uuid AND kind=$4 AND NOT EXISTS(SELECT 1 FROM design.design_artifact n WHERE n.project_id=a.project_id AND n.previous_artifact_id=a.id)",project.ToString(),intake.ToString(),previous.ToString(),kind);
            if(row.Count!=1) throw new StaleVersionException();version=int.Parse(row[0][0]!)+1;
        }
        var key=files.Put(project,intake,id,extension.ToLowerInvariant(),bytes);
        AddArtifact(s,new(new ProjectId(project),id,intake,version,parsed,ArtifactOrigin.Human,actor.Subject,
            Convert.ToHexStringLower(SHA256.HashData(bytes)),new("phase1-dev",key),previousArtifactId:previous));
        if(originalName is not null){
            var name=Path.GetFileName(originalName.Replace('\\','/'));
            if(name.Length is 0 or >200 || name.Any(char.IsControl))throw new ArgumentException("附件檔名不符，請使用200字以內且無控制字元的名稱。");
            var metaId=Guid.NewGuid();var meta=JsonSerializer.SerializeToUtf8Bytes(new AttachmentName(id,name));
            var metaKey=files.Put(project,intake,metaId,".json",meta);
            AddArtifact(s,new(new(project),metaId,intake,1,ArtifactKind.AiOutput,ArtifactOrigin.Imported,"ATTACHMENT-METADATA/1.0",Convert.ToHexStringLower(SHA256.HashData(meta)),new("phase1-dev",metaKey)));
        }
        return id;
    }
    public async Task AnalyzeAsync(IDataSession s,Guid project,Guid intake,CancellationToken cancellationToken)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        var request=new AdviceRequest(new(project),Guid.NewGuid(),CurrentText(s,project,intake));
        var result=await advisor.AdviseAsync(request,cancellationToken);
        if(result.Status!=AdapterStatus.Completed || result.InputDigest!=request.InputDigest || result.Artifacts.Length!=1) throw new InvalidOperationException("分析未完成；不會將失敗當成成功。");
        var artifact=result.Artifacts[0];
        var advice=JsonSerializer.Deserialize<DesignAdvice>(ReadContent(project,artifact.Location,artifact.Digest)) ?? throw new InvalidOperationException();
        if(advice.SchemaVersion!="design-advice/1.0" || advice.InputDigest!=request.InputDigest || !advice.IsTestDouble || result.SourceIdentifier!="DEV-TEST-DOUBLE" ||
           advice.SourceIdentifier!=result.SourceIdentifier || advice.ToolName!=result.ToolName || advice.ToolVersion!=result.ToolVersion)
            throw new InvalidOperationException("目前尚未核准真實AI Adapter。");
        AddArtifact(s,new(new(project),Guid.NewGuid(),intake,1,ArtifactKind.AiOutput,ArtifactOrigin.Ai,"DEV-TEST-DOUBLE",artifact.Digest,artifact.Location));
        var priorIds=Proposals(s,project,intake).Select(p=>p.Id).ToHashSet();
        foreach(var p in advice.Proposals) AddProposal(s,project,intake,p.Responsibility,p.InterfaceContract,p.ChangeReason,p.ReusePotential,p.NoSplitRationale,p.Classification);
        var guidance=BuildGuidance(s,project,intake,Proposals(s,project,intake).Where(p=>!priorIds.Contains(p.Id)).Select(p=>p.Id).ToArray());
        var bytes=JsonSerializer.SerializeToUtf8Bytes(guidance);var guideId=Guid.NewGuid();
        var key=files.Put(project,intake,guideId,".json",bytes);
        AddArtifact(s,new(new(project),guideId,intake,1,ArtifactKind.AiOutput,ArtifactOrigin.Imported,"LOCAL-PREFLIGHT（非真實AI）",Convert.ToHexStringLower(SHA256.HashData(bytes)),new("phase1-dev",key)));
        s.Query("SELECT governance.record_dev_event($1::uuid,'TestAdviceCompleted',$2::uuid,$3)",project.ToString(),intake.ToString(),result.OutputDigest);
    }
    private static string CurrentText(IDataSession s,Guid p,Guid i)
    {
        var revisions=s.Query("SELECT content FROM design.requirement WHERE project_id=$1::uuid AND intake_id=$2::uuid AND logical_key='main' ORDER BY version DESC LIMIT 1",p.ToString(),i.ToString());
        return revisions.Count==0?Intake(s,p,i).Text:revisions[0][0]!;
    }
    public void ReviseText(IDataSession s,Guid p,Guid i,string text)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);Contract.Text(text);
        var version=int.Parse(s.Query("SELECT (coalesce(max(version),0)+1)::text FROM design.requirement WHERE project_id=$1::uuid AND intake_id=$2::uuid AND logical_key='main'",p.ToString(),i.ToString())[0][0]!);
        s.Query("INSERT INTO design.requirement(project_id,id,intake_id,logical_key,version,content,content_digest,created_at) VALUES($1::uuid,$2::uuid,$3::uuid,'main',$4::int,$5,$6,clock_timestamp())",p.ToString(),Guid.NewGuid().ToString(),i.ToString(),version.ToString(),text,Contract.Hash(text));
        var previous=Artifacts(s,p,i).LastOrDefault(a=>a.Kind==ArtifactKind.Requirement);
        Attach(s,p,i,"Requirement",".txt",Encoding.UTF8.GetBytes(text),previous?.Id);
    }
    private static string GuidanceDigest(IDataSession s,Guid p,Guid i)=>Contract.Hash(p.ToString(),i.ToString(),CurrentText(s,p,i),
        string.Join('|',Artifacts(s,p,i).Where(a=>a.Kind!=ArtifactKind.AiOutput).Select(a=>a.Kind+":"+a.ContentDigest).Order()));
    public DesignGuidance Guidance(IDataSession s,Guid p,Guid i)
    {
        var rows=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject='LOCAL-PREFLIGHT（非真實AI）' ORDER BY (SELECT count(*) FROM design.design_artifact newer WHERE newer.project_id=$1::uuid AND newer.intake_id=$2::uuid) DESC,id LIMIT 100",p.ToString(),i.ToString());
        var saved=rows.Select(r=>JsonSerializer.Deserialize<DesignGuidance>(ReadContent(p,new("phase1-dev",r[0]!),r[1]!))).Where(g=>g?.InputDigest==GuidanceDigest(s,p,i)).OrderByDescending(g=>g!.CreatedAt).FirstOrDefault();
        if(saved is not null)return saved;
        return BuildGuidance(s,p,i,[]);
    }
    public bool GuidanceIsCurrent(IDataSession s,Guid p,Guid i)=>Guidance(s,p,i).ProposalIds.Length>0;
    private static DesignGuidance BuildGuidance(IDataSession s,Guid p,Guid i,Guid[] proposals)
    {
        var text=CurrentText(s,p,i);var excerpt=text.Length>180?text[..180]+"…":text;
        var inputs=System.Text.RegularExpressions.Regex.IsMatch(text,"(?i)輸入|匯入|讀取|input|CSV|Excel|檔案");
        var outputs=System.Text.RegularExpressions.Regex.IsMatch(text,"(?i)輸出|報表|顯示|儲存|output|export|結果");
        var manual=System.Text.RegularExpressions.Regex.Matches(text,"手動|重複|輸入|切換").Count;
        var external=System.Text.RegularExpressions.Regex.Matches(text,"(?i)API|HTTP|CSV|Excel|資料庫|設備|網路|第三方|USB|串列").Select(m=>m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var tokens=System.Text.RegularExpressions.Regex.Matches(text,@"[A-Za-z][A-Za-z0-9_-]{2,}|[\p{IsCJKUnifiedIdeographs}]{2,8}").Select(m=>m.Value).ToArray();
        var capabilities=s.Query("SELECT p.name,c.name,c.version,c.contract_digest FROM catalog.capability c JOIN catalog.project p ON p.id=c.project_id ORDER BY c.name LIMIT 100").Where(r=>tokens.Any(t=>r[1]!.Contains(t,StringComparison.OrdinalIgnoreCase))).Take(8).Select(r=>$"{r[0]}：{r[1]} v{r[2]}／契約摘要 {r[3]}").ToArray();
        var sections=new List<GuidanceSection>{
            new("需求是否清楚","待人工確認",$"需求摘錄：{excerpt}",$"已辨識輸入線索：{(inputs?"有":"未明確")}；輸出線索：{(outputs?"有":"未明確")}。請補充預期使用者、錯誤處理與可驗收的成功範例，文字即可，不需先提供架構圖。"),
            new("操作流程能否簡化","本機前置整理",$"文字中有{manual}個人工操作／輸入／切換線索；這不是實測步驟數。","以一次輸入沿用資料為原則，請確認是否需要重複輸入、匯出後再匯入，或跨多個畫面；必要的安全確認不可省略。"),
            new("程式工作如何分工","草案，非AI核准",$"依本次需求的線索：{(external.Length==0?"尚未指出外部介面":string.Join('、',external))}","將需求核心、會變動的外部互動與畫面操作分清責任。下方工作草案供人工修訂，並非已證實的最佳架構。"),
            new("哪些部分先不要拆開","待人工確認",$"目前可確認的需求範圍僅為：{excerpt}","少量純資料轉換與同一步驟內的驗證先留在所屬工作中；未出現獨立變更、替換或重用需求前，不另拆專案或共用套件。"),
            new("外部介面與維護風險","待補證據",external.Length==0?"文字尚未提供外部系統或資料格式。":"文字明示："+string.Join('、',external),"確認輸入格式版本、逾時／斷線、權限與復原方式；介面透過可替換邊界隔離，不讓設備或供應商細節滲入核心。"),
            new("可重用能力","僅授權登錄目錄",capabilities.Length==0?"目前可見登錄目錄的文字比對沒有命中。":string.Join('\n',capabilities),"本次沒有查詢未授權或未登錄的Repository，也未執行企業語意搜尋；不能據此宣稱公司沒有相似功能。"),
            new("建議流程與設計依據","人工審查準備",$"已保存{Artifacts(s,p,i).Count(a=>a.Kind!=ArtifactKind.AiOutput)}份需求／設計附件，依內容digest追蹤；未聲稱已解析PDF或圖片內容。","需求確認 → 工程師核對工作草案 → 確認設計基準 → 取得凍結文件開發 → 提交程式 → 靜態初篩與人工品質確認 → 使用驗收 → 授權結案。")};
        return new("design-guidance/1.0",GuidanceDigest(s,p,i),"尚未啟用真實 AI 分析",proposals,sections,capabilities,"操作介面 → 本次需求核心 → 可變外部介面；各工作責任以人工確認的設計版本為準。",DateTimeOffset.UtcNow);
    }

    public DownloadedArtifact ExportApproved(IDataSession s,Guid p,Guid i,Guid baseline)
    {
        var rows=s.Query("SELECT b.design_version_id::text,b.design_digest,v.version::text,coalesce(b.confirmed_by,a.human_subject_id),coalesce(b.confirmed_at,a.decided_at)::text,b.baseline_kind FROM design.design_baseline b JOIN design.design_version v ON (v.project_id,v.id)=(b.project_id,b.design_version_id) LEFT JOIN governance.approval a ON (a.project_id,a.id)=(b.project_id,b.approval_id) WHERE b.project_id=$1::uuid AND b.id=$2::uuid AND v.intake_id=$3::uuid AND (b.baseline_kind='EngineerConfirmedDEV' OR a.decision='Approved')",p.ToString(),baseline.ToString(),i.ToString());
        if(rows.Count!=1)throw new UnauthorizedAccessException("此案件沒有可取得的已確認設計版本。");
        var r=rows[0];var version=Guid.Parse(r[0]!);
        var projectName=s.Query("SELECT name FROM catalog.project WHERE id=$1::uuid",p.ToString()).FirstOrDefault()?[0] ?? "開發案件";
        var versionArtifacts=Artifacts(s,p,i,version);
        var proposals=Proposals(s,p,i,version);
        var preparation=versionArtifacts
            .Where(a=>a.AuthorSubject=="LOCAL-GUIDED/1.0（非AI）")
            .Select(a=>JsonSerializer.Deserialize<PreparationState>(ReadContent(p,a.Location,a.ContentDigest))!)
            .Where(x=>x.Confirmed || x.EngineerAcknowledgedBy is not null)
            .OrderByDescending(x=>x.RecordedAt)
            .FirstOrDefault();

        // Bind exact DGX-AI-DESIGN/1.0 artifact sealed inside this DesignVersion, rejecting stale AI reports.
        var aiCandidates=versionArtifacts
            .Where(a=>a.AuthorSubject=="DGX-AI-DESIGN/1.0")
            .Select(a=>new { Artifact=a, Report=JsonSerializer.Deserialize<AiAnalysisReport>(ReadContent(p,a.Location,a.ContentDigest))! })
            .OrderByDescending(x=>x.Report.CapturedAt)
            .ToArray();

        DesignArtifact? boundAiArtifact=null;
        AiAnalysisReport? boundAiReport=null;
        var aiWasStale=false;
        var allowPostGateVisualCarryover=preparation is not null && preparation.QualityGateCurrent;
        if(preparation is not null && !string.IsNullOrWhiteSpace(preparation.AiInputDigest)) {
            if(preparation.AiAnalysisCurrent || allowPostGateVisualCarryover) {
                var matched=aiCandidates.FirstOrDefault(x=>x.Report.InputDigest==preparation.AiInputDigest) ?? aiCandidates.FirstOrDefault();
                if(matched is not null) { boundAiArtifact=matched.Artifact; boundAiReport=matched.Report; }
            } else if(aiCandidates.Length>0) {
                aiWasStale=true;
            }
        } else if(preparation is null || preparation.AiAnalysisCurrent || allowPostGateVisualCarryover) {
            var latestAi=aiCandidates.FirstOrDefault();
            if(latestAi is not null) { boundAiArtifact=latestAi.Artifact; boundAiReport=latestAi.Report; }
        } else if(aiCandidates.Length>0) {
            aiWasStale=true;
        }

        // Cross-check active (non-superseded) human requirement/attachment digests sealed in this DesignVersion against boundAiReport.InputItems.
        // If any requirement or attachment was added/replaced AFTER the AI analysis without re-running DGX AI, reject the stale AI report.
        if(boundAiReport is not null && boundAiReport.InputDigests is not null) {
            var supersededIds=versionArtifacts.Where(a=>a.PreviousArtifactId is not null).Select(a=>a.PreviousArtifactId!.Value).ToHashSet();
            var activeHumanDigests=versionArtifacts
                .Where(a=>a.Kind!=ArtifactKind.AiOutput && !supersededIds.Contains(a.Id))
                .Select(a=>a.ContentDigest)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var analyzedDigests=boundAiReport.InputDigests
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(activeHumanDigests.Any(d=>!analyzedDigests.Contains(d))) {
                aiWasStale=true;
                boundAiReport=null;
                boundAiArtifact=null;
            }
        }

        // Bind exact DGX-AI-QUALITY-GATE/1.0 artifact sealed inside this DesignVersion (rejecting stale quality gates).
        var qgCandidates=versionArtifacts
            .Where(a=>a.AuthorSubject=="DGX-AI-QUALITY-GATE/1.0")
            .Select(a=>new { Artifact=a, Report=JsonSerializer.Deserialize<AiAnalysisReport>(ReadContent(p,a.Location,a.ContentDigest))! })
            .OrderByDescending(x=>x.Report.CapturedAt)
            .ToArray();
        DesignArtifact? boundQgArtifact=null;
        AiAnalysisReport? boundQgReport=null;
        if(preparation is not null && preparation.QualityGateCurrent && !string.IsNullOrWhiteSpace(preparation.QualityGateInputDigest)) {
            var matchedQg=qgCandidates.FirstOrDefault(x=>x.Report.InputDigest==preparation.QualityGateInputDigest && x.Report.QualityGate is not null);
            if(matchedQg is not null) { boundQgArtifact=matchedQg.Artifact; boundQgReport=matchedQg.Report; }
        }
        var qg=boundQgReport?.QualityGate;

        var bp=boundAiReport?.DesignBlueprint;
        var rawReq=versionArtifacts
            .Where(a=>a.Kind==ArtifactKind.Requirement && a.Location.ObjectKey.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a=>a.Version)
            .Select(a=>Encoding.UTF8.GetString(ReadContent(p,a.Location,a.ContentDigest)).Trim())
            .FirstOrDefault() ?? CurrentText(s,p,i).Trim();

        // Build complete Q&A metadata map: historical AI reports overlaid with PreparationState.QuestionCatalog
        var qaMetaMap=new Dictionary<string,SavedQuestionMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach(var cand in aiCandidates.OrderBy(x=>x.Report.CapturedAt))
            if(cand.Report.DesignBlueprint?.ClarifyingQuestions is {Length:>0} qs)
                foreach(var q in qs)
                    qaMetaMap["ai:"+q.Id]=new SavedQuestionMetadata(q.Question,q.WhyNeeded,q.SourceReference,cand.Report.ModelVersion,q.AiSuggestedOption);
        if(preparation?.QuestionCatalog is {Count:>0})
            foreach(var kv in preparation.QuestionCatalog)
                qaMetaMap[kv.Key]=kv.Value;

        var adoptedSpecs=proposals.Select(m=>new AdoptedModuleSpec(
            m.Responsibility,
            m.ProposedClassification==ModuleClassification.SharedCandidate?"共用候選（尚未晉升正式共用）":"本案專用（Internal）",
            m.InterfaceContract,
            m.ChangeReason,
            m.ReusePotential,
            m.NoSplitRationale)).ToArray();

        var qaEntries=(preparation?.Answers ?? []).OrderBy(k=>k.Key,StringComparer.Ordinal).Select(ans=>{
            var qText=qaMetaMap.TryGetValue(ans.Key,out var meta) && !string.IsNullOrWhiteSpace(meta.QuestionText) ? meta.QuestionText : AnswerLabel(ans.Key);
            var srcRef=meta?.SourceReference ?? "";
            return new ConfirmedQaEntry(ans.Key,qText,ans.Value,srcRef,AiReadySpecBuilder.IsUncertainText(ans.Value));
        }).ToArray();

        var suppressLegacyGenericPending = bp?.RequiredCapabilities is {Length:>0} && !string.IsNullOrWhiteSpace(bp.SecurityPermissionsAndErrors) && bp.AcceptanceTests.Length>0;
        var resolvedPending=new List<string>();
        if(preparation?.PendingItems.Length>0)
        {
            foreach(var pItem in preparation.PendingItems)
            {
                if(suppressLegacyGenericPending && (pItem.StartsWith("權限與資料安全：尚未提供") || pItem.StartsWith("成功與失敗案例：尚未提供"))) continue;
                var resolvedItem=pItem;
                foreach(var kv in qaMetaMap)
                {
                    if(kv.Key.StartsWith("ai:",StringComparison.Ordinal))
                    {
                        var legacyPrefix="AI 動態確認項目（"+kv.Key[3..]+"）";
                        if(resolvedItem.StartsWith(legacyPrefix,StringComparison.Ordinal))
                            resolvedItem=kv.Value.QuestionText+resolvedItem[legacyPrefix.Length..];
                    }
                }
                if(!resolvedPending.Contains(resolvedItem,StringComparer.Ordinal)) resolvedPending.Add(resolvedItem);
            }
        }

        var sourceDocs=new List<SourceDocumentSpec>();
        if(preparation?.Documents.Length>0)
        {
            foreach(var doc in preparation.Documents)
            {
                var note=doc.Unrecognized.Length>0?string.Join("；",doc.Unrecognized):"無未辨識警告";
                sourceDocs.Add(new(doc.FileName,doc.Version,doc.Status,doc.Tool,doc.ToolVersion,doc.Digest,note,doc.IsSystemGenerated));
            }
        }
        else
        {
            foreach(var a in versionArtifacts.Where(x=>x.Kind!=ArtifactKind.AiOutput))
                sourceDocs.Add(new(Path.GetFileName(a.Location.ObjectKey),a.Version,a.Kind.ToString(),"","",a.ContentDigest,"",false));
        }

        var confirmedForSpec=qaEntries
            .Where(q=>!q.IsUncertain && !AiReadySpecBuilder.IsUncertainText(q.Answer))
            .Select(q=>(q.Key,q.QuestionText,q.Answer))
            .ToArray();
        var remediatedBoundAiReport=boundAiReport?.DesignBlueprint is { } rawBoundBp
            ? boundAiReport with{DesignBlueprint=DesignContractConsistencyValidator.RemediateTechnicalDesign(rawBoundBp,rawReq,confirmedForSpec)}
            : boundAiReport;

        var specText=AiReadySpecBuilder.Build(new AiReadySpecInput(
            ProjectName: projectName,
            VersionNumber: int.Parse(r[2]!),
            BaselineKind: r[5]!,
            VersionId: version.ToString(),
            BaselineId: baseline.ToString(),
            DesignDigest: r[1],
            ConfirmedBy: r[3],
            ConfirmedAt: r[4],
            RawRequirement: rawReq,
            EngineerDesignText: preparation?.DesignText,
            ConfirmedDesignScope: preparation?.DesignScope,
            ScopeConfirmedAt: preparation?.DesignScopeConfirmedAt,
            BoundAiReport: remediatedBoundAiReport,
            AiArtifactDigest: boundAiArtifact?.ContentDigest,
            AiWasStale: aiWasStale,
            BoundQgReport: boundQgReport,
            QgArtifactDigest: boundQgArtifact?.ContentDigest,
            QgDecisionNote: preparation?.QualityGateDecisionNote,
            AdoptedModules: adoptedSpecs,
            Answers: qaEntries,
            PendingItems: resolvedPending,
            SourceDocuments: sourceDocs));

        return new(Encoding.UTF8.GetBytes(specText),$"開發設計-v{r[2]}.md");
    }

    private static string AnswerLabel(string id)=>id switch{
        "users"=>"使用對象與情境",
        "data"=>"資料來源與更新方式",
        "features"=>"第一版核心功能",
        "security"=>"權限與安全需求",
        "integration"=>"外部系統與介面整合",
        "acceptance"=>"成功範例與異常處理",
        _ when id.StartsWith("ai:",StringComparison.Ordinal)=>"AI 動態確認項目（"+id[3..]+"）",
        _=>id
    };

    public Guid RecordAiAnalysis(IDataSession s,Guid project,Guid intake,string authorSubject,string digest,ArtifactLocation location)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        var id=Guid.NewGuid();
        AddArtifact(s,new(new(project),id,intake,1,ArtifactKind.AiOutput,ArtifactOrigin.Ai,authorSubject,digest,location));
        return id;
    }
    public void AddProposal(IDataSession s,Guid project,Guid intake,string responsibility,string contract,string reason,string reuse,string noSplit,string classification)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        if(classification is not ("Internal" or "SharedCandidate")) throw new ArgumentException("本階段只能提出內部或共用候選，不能直接成為正式共用。");
        var p=new ModuleProposal(new(project),Guid.NewGuid(),intake,responsibility,contract,reason,reuse,noSplit,Enum.Parse<ModuleClassification>(classification));
        s.Query("INSERT INTO design.module_proposal(project_id,id,intake_id,responsibility,interface_contract,change_reason,reuse_potential,no_split_rationale,proposed_classification) VALUES($1::uuid,$2::uuid,$3::uuid,$4,$5,$6,$7,$8,$9)",project.ToString(),p.Id.ToString(),intake.ToString(),p.Responsibility,p.InterfaceContract,p.ChangeReason,p.ReusePotential,p.NoSplitRationale,p.ProposedClassification.ToString());
    }
    public PreparedDesign Prepare(IDataSession s,Guid project,Guid intake,Guid[] proposalIds)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        ArgumentNullException.ThrowIfNull(proposalIds);
        if(proposalIds.Length==0 || proposalIds.Distinct().Count()!=proposalIds.Length) throw new ArgumentException("請明確勾選本次送審模組。");
        foreach(var a in Artifacts(s,project,intake).Where(a=>a.Confirmation!=ConfirmationStatus.EngineerConfirmed))
            AddArtifact(s,new(a.ProjectId,Guid.NewGuid(),intake,a.Version+1,a.Kind,a.Origin,a.AuthorSubject,a.ContentDigest,a.Location,ConfirmationStatus.EngineerConfirmed,actor.Subject,a.Id));
        var prior=s.Query("SELECT id::text,version::text FROM design.design_version WHERE project_id=$1::uuid AND intake_id=$2::uuid ORDER BY version DESC LIMIT 1",project.ToString(),intake.ToString()).SingleOrDefault();
        var all=Proposals(s,project,intake);var selected=all.Where(p=>proposalIds.Contains(p.Id)).ToArray();
        if(selected.Length!=proposalIds.Length) throw new UnauthorizedAccessException("模組建議不屬於此案件。");
        var version=new DesignVersion(Intake(s,project,intake),Guid.NewGuid(),prior is null ? 1 : int.Parse(prior[1]!)+1,
            Artifacts(s,project,intake),selected,prior is null ? null : Guid.Parse(prior[0]!));
        s.Query("INSERT INTO design.design_version(project_id,id,intake_id,version,previous_version_id,content_digest) VALUES($1::uuid,$2::uuid,$3::uuid,$4::int,$5::uuid,$6)",project.ToString(),version.Id.ToString(),intake.ToString(),version.Version.ToString(),version.PreviousVersionId?.ToString(),version.ContentDigest);
        foreach(var a in version.Artifacts) s.Query("INSERT INTO design.version_artifact(project_id,id,design_version_id,artifact_id) VALUES($1::uuid,$2::uuid,$3::uuid,$4::uuid)",project.ToString(),Guid.NewGuid().ToString(),version.Id.ToString(),a.Id.ToString());
        foreach(var p in version.Proposals) s.Query("INSERT INTO design.version_proposal(project_id,id,design_version_id,proposal_id) VALUES($1::uuid,$2::uuid,$3::uuid,$4::uuid)",project.ToString(),Guid.NewGuid().ToString(),version.Id.ToString(),p.Id.ToString());
        foreach(var change in s.Query("SELECT c.id::text,r.baseline_id::text,d.reason FROM reviews.design_conformance c JOIN reviews.review_run r ON (r.project_id,r.id)=(c.project_id,c.review_run_id) JOIN reviews.review_case rc ON (rc.project_id,rc.id)=(r.project_id,r.review_case_id) JOIN reviews.conformance_difference d ON d.project_id=c.project_id AND d.conformance_id=c.id WHERE c.project_id=$1::uuid AND rc.intake_id=$2::uuid AND d.is_major AND NOT EXISTS(SELECT 1 FROM design.design_change_request x WHERE x.project_id=c.project_id AND x.conformance_id=c.id)",project.ToString(),intake.ToString()))
            s.Query("INSERT INTO design.design_change_request(project_id,id,conformance_id,previous_baseline_id,proposed_design_version_id,reason) VALUES($1::uuid,$2::uuid,$3::uuid,$4::uuid,$5::uuid,$6)",project.ToString(),Guid.NewGuid().ToString(),change[0],change[1],version.Id.ToString(),change[2]);
        return new(version.Id,version.Version,version.ContentDigest,actor.Subject);
    }
    public void Freeze(IDataSession s,Guid project,Guid intake,Guid version,Guid baseline,ApprovalReceipt approval)
    {
        var v=s.Query("SELECT version::text,previous_version_id::text,content_digest FROM design.design_version WHERE project_id=$1::uuid AND intake_id=$2::uuid AND id=$3::uuid",project.ToString(),intake.ToString(),version.ToString()).Single();
        var model=new DesignVersion(Intake(s,project,intake),version,int.Parse(v[0]!),Artifacts(s,project,intake,version),Proposals(s,project,intake,version),v[1] is null ? null : Guid.Parse(v[1]!));
        if(model.ContentDigest!=v[2]) throw new InvalidOperationException("設計版本內容與快照不一致。");
        foreach(var artifact in model.Artifacts) ReadContent(project,artifact.Location,artifact.ContentDigest);
        var frozen=DesignBaseline.Freeze(baseline,model,approval);
        s.Query("INSERT INTO design.design_baseline(project_id,id,design_version_id,design_digest,approval_id) VALUES($1::uuid,$2::uuid,$3::uuid,$4,$5::uuid)",project.ToString(),frozen.Id.ToString(),version.ToString(),model.ContentDigest,approval.ApprovalId.ToString());
    }
    public EngineerDesignBasis FreezeEngineer(IDataSession s,Guid project,Guid intake,PreparedDesign version,Guid baseline,PreparationState confirmation)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        if(confirmation.EngineerAcknowledgedBy!=actor.Subject || confirmation.EngineerAcknowledgedAt is null)throw new UnauthorizedAccessException("缺少工程師本次確認。");
        foreach(var artifact in Artifacts(s,project,intake,version.VersionId))ReadContent(project,artifact.Location,artifact.ContentDigest);
        var scope=new ReviewScope(new(project),version.VersionId,baseline,version.Digest);var at=new DateTimeOffset(confirmation.EngineerAcknowledgedAt.Value.UtcTicks/10*10,TimeSpan.Zero);
        var digest=Contract.Hash("EngineerConfirmedDEV",scope.Digest,actor.Subject,at.ToString("O"),confirmation.InputDigest,confirmation.DesignText);
        s.Query("INSERT INTO design.design_baseline(project_id,id,design_version_id,design_digest,approval_id,baseline_kind,confirmed_by,confirmed_at,confirmation_digest) VALUES($1::uuid,$2::uuid,$3::uuid,$4,NULL,'EngineerConfirmedDEV',$5,$6::timestamptz,$7)",project.ToString(),baseline.ToString(),version.VersionId.ToString(),version.Digest,actor.Subject,at.ToString("O"),digest);
        return new(scope,actor.Subject,at,digest);
    }
    private static RequirementIntake Intake(IDataSession s,Guid p,Guid i)
    {
        var r=s.Query("SELECT text,submitted_by,created_at::text FROM design.requirement_intake WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),i.ToString()).Single();
        return new(new(p),i,r[0]!,r[1]!,DateTimeOffset.Parse(r[2]!));
    }
    public static List<DesignArtifact> Artifacts(IDataSession s,Guid p,Guid i,Guid? version=null)
    {
        var sql="SELECT a.id::text,a.version::text,a.kind,a.origin,a.author_subject,a.content_digest,a.store_id,a.object_key,a.confirmation,a.confirmed_by,a.previous_artifact_id::text FROM design.design_artifact a WHERE a.project_id=$1::uuid AND a.intake_id=$2::uuid AND "+(version is null
            ? "NOT EXISTS(SELECT 1 FROM design.design_artifact n WHERE n.project_id=a.project_id AND n.previous_artifact_id=a.id)"
            : "EXISTS(SELECT 1 FROM design.version_artifact va WHERE va.project_id=a.project_id AND va.artifact_id=a.id AND va.design_version_id=$3::uuid)")+" ORDER BY a.kind,a.id";
        var rows=version is null ? s.Query(sql,p.ToString(),i.ToString()) : s.Query(sql,p.ToString(),i.ToString(),version.ToString());
        return rows.Select(r=>new DesignArtifact(new(p),Guid.Parse(r[0]!),i,int.Parse(r[1]!),Enum.Parse<ArtifactKind>(r[2]!),Enum.Parse<ArtifactOrigin>(r[3]!),r[4]!,r[5]!,new(r[6]!,r[7]!),Enum.Parse<ConfirmationStatus>(r[8]!),r[9],r[10] is null ? null : Guid.Parse(r[10]!))).ToList();
    }
    public static List<ModuleProposal> Proposals(IDataSession s,Guid p,Guid i,Guid? version=null)
    {
        var sql="SELECT m.id::text,m.responsibility,m.interface_contract,m.change_reason,m.reuse_potential,m.no_split_rationale,m.proposed_classification FROM design.module_proposal m WHERE m.project_id=$1::uuid AND m.intake_id=$2::uuid"+(version is null ? "" : " AND EXISTS(SELECT 1 FROM design.version_proposal v WHERE v.project_id=m.project_id AND v.proposal_id=m.id AND v.design_version_id=$3::uuid)")+" ORDER BY m.id";
        var rows=version is null ? s.Query(sql,p.ToString(),i.ToString()) : s.Query(sql,p.ToString(),i.ToString(),version.ToString());
        return rows.Select(r=>new ModuleProposal(new(p),Guid.Parse(r[0]!),i,r[1]!,r[2]!,r[3]!,r[4]!,r[5]!,Enum.Parse<ModuleClassification>(r[6]!))).ToList();
    }
    internal static void AddArtifact(IDataSession s,DesignArtifact a) => s.Query("INSERT INTO design.design_artifact(project_id,id,intake_id,version,previous_artifact_id,kind,origin,author_subject,content_digest,store_id,object_key,confirmation,confirmed_by) VALUES($1::uuid,$2::uuid,$3::uuid,$4::int,$5::uuid,$6,$7,$8,$9,$10,$11,$12,$13)",a.ProjectId.Value.ToString(),a.Id.ToString(),a.IntakeId.ToString(),a.Version.ToString(),a.PreviousArtifactId?.ToString(),a.Kind.ToString(),a.Origin.ToString(),a.AuthorSubject,a.ContentDigest,a.Location.StoreId,a.Location.ObjectKey,a.Confirmation.ToString(),a.ConfirmedBy);
}
