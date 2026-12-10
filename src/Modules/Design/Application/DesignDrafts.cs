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

        var sb=new StringBuilder();
        sb.AppendLine($"# 開發設計文件 v{r[2]}｜{projectName}");
        sb.AppendLine();
        if(r[5]=="EngineerConfirmedDEV")
            sb.AppendLine("> **ENGINEER-CONFIRMED DEV DESIGN: NOT COMPANY QUALITY APPROVAL.**（工程師開發前確認版，非正式人工品質核准或發布授權。）");
        else
            sb.AppendLine("> **DEV 設計基準版**（供開發與後續程式審查對照，非正式發布授權。）");
        sb.AppendLine();

        // 1. 需求摘要與使用情境
        sb.AppendLine("## 1. 需求摘要與使用情境");
        sb.AppendLine();
        if(!string.IsNullOrWhiteSpace(bp?.RequirementSummary)) {
            sb.AppendLine("### 需求目標摘要（AI 整理，工程師確認）");
            sb.AppendLine(bp.RequirementSummary.Trim());
            sb.AppendLine();
        } else {
            sb.AppendLine("### 工程師原始需求");
            sb.AppendLine(rawReq);
            sb.AppendLine();
        }
        if(!string.IsNullOrWhiteSpace(bp?.UserScenarios)) {
            sb.AppendLine("### 使用角色與操作情境");
            sb.AppendLine(bp.UserScenarios.Trim());
            sb.AppendLine();
        }
        if(bp?.NonGoals is {Length:>0}) {
            sb.AppendLine("### 系統範圍邊界與非目標（Non-Goals）");
            foreach(var ng in bp.NonGoals) sb.AppendLine($"- {ng}");
            sb.AppendLine();
        }
        // Build complete Q&A metadata map: historical AI reports (chronological) overlaid with PreparationState.QuestionCatalog so q2/q3 NEVER lose full question text & source!
        var qaMetaMap=new Dictionary<string,SavedQuestionMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach(var cand in aiCandidates.OrderBy(x=>x.Report.CapturedAt))
            if(cand.Report.DesignBlueprint?.ClarifyingQuestions is {Length:>0} qs)
                foreach(var q in qs)
                    qaMetaMap["ai:"+q.Id]=new SavedQuestionMetadata(q.Question,q.WhyNeeded,q.SourceReference,cand.Report.ModelVersion);
        if(preparation?.QuestionCatalog is {Count:>0})
            foreach(var kv in preparation.QuestionCatalog)
                qaMetaMap[kv.Key]=kv.Value;

        if(preparation is not null && preparation.Answers.Count>0) {
            sb.AppendLine("### 工程師補充說明與問答紀錄（保留完整問題原文、回答與來源）");
            foreach(var ans in preparation.Answers.OrderBy(k=>k.Key,StringComparer.Ordinal)) {
                if(qaMetaMap.TryGetValue(ans.Key,out var meta)) {
                    sb.AppendLine($"- **問題（`{ans.Key}`）**：{meta.QuestionText}");
                    sb.AppendLine($"  - **工程師回答**：{ans.Value}");
                    sb.AppendLine($"  - **對應來源**：{meta.SourceReference}");
                } else {
                    sb.AppendLine($"- **{AnswerLabel(ans.Key)}**：{ans.Value}");
                }
            }
            sb.AppendLine();
        }
        if(!string.IsNullOrWhiteSpace(bp?.RequirementSummary)) {
            sb.AppendLine("<details>");
            sb.AppendLine("<summary>原始需求文字存證（工程師輸入）</summary>");
            sb.AppendLine();
            sb.AppendLine(rawReq);
            sb.AppendLine("</details>");
            sb.AppendLine();
        }

        // 2. 流程圖 AI 判讀結果
        sb.AppendLine("## 2. 流程圖 AI 判讀結果");
        sb.AppendLine();
        if(aiWasStale) {
            sb.AppendLine("> **注意**：需求、附件或補充資料在先前 AI 分析後已變更，舊版 AI 分析已過期且未作為本版設計依據。");
            sb.AppendLine();
        } else if(bp?.Flowchart is { } fc && fc.HasVisualInput) {
            sb.AppendLine($"> 來源：DGX Vision 模型 `{boundAiReport!.ModelVersion}` 視覺推論（**Certainty: `Inferred`**，非自動核准；辨識不清項目列於下方待確認）。");
            sb.AppendLine();
            AppendBulletSection(sb,"流程節點與名稱",fc.Nodes);
            AppendBulletSection(sb,"箭頭與執行順序",fc.ExecutionSequence);
            AppendBulletSection(sb,"判斷條件與分支",fc.DecisionBranches);
            AppendBulletSection(sb,"既有失敗恢復與回圈路徑（原圖已定義）",fc.RecoveryAndLoopPaths);
            AppendBulletSection(sb,"輸入與輸出",fc.InputsAndOutputs);
            AppendBulletSection(sb,"外部系統交互",fc.ExternalInteractions);
            AppendBulletSection(sb,"異常與缺漏流程",fc.MissingOrExceptionPaths);
            AppendBulletSection(sb,"可簡化的操作步驟",fc.SimplificationOpportunities);
            AppendBulletSection(sb,"辨識不清楚或待工程師核對項目",fc.UnclearItems);
        } else if(boundAiReport is not null && boundAiReport.Observations.Any(o=>o.Topic.Contains("流程圖") || o.Topic.Contains("視覺"))) {
            sb.AppendLine($"> 來源：DGX 模型 `{boundAiReport.ModelVersion}` 觀察紀錄（**Certainty: `Inferred`**）。");
            sb.AppendLine();
            foreach(var obs in boundAiReport.Observations.Where(o=>o.Topic.Contains("流程圖") || o.Topic.Contains("視覺"))) {
                sb.AppendLine($"- **{obs.Topic}**（{obs.Certainty}）：{obs.Conclusion}");
                sb.AppendLine($"  - 建議：{obs.Improvement}");
            }
            sb.AppendLine();
        } else {
            var visualNotes=preparation?.Documents.Where(d=>Path.GetExtension(d.FileName).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".svg" or ".pdf" or ".docx").ToArray() ?? [];
            if(visualNotes.Length>0) {
                sb.AppendLine("本版未包含對應最新輸入之 DGX Vision 點陣流程圖視覺判讀結果；SVG／PDF／DOCX 附件未假稱完成視覺判讀，僅記錄以下本機解析／人工轉述狀態：");
                foreach(var d in visualNotes)
                    sb.AppendLine($"- `{d.FileName}` (v{d.Version})：{d.Status}"+(string.IsNullOrWhiteSpace(d.HumanSummary)?"":"；人工補充："+d.HumanSummary));
            } else {
                sb.AppendLine("本案未上傳 PNG/JPG 流程圖圖片，無視覺流程圖判讀結果。");
            }
            sb.AppendLine();
        }

        // 3. 建議業務流程與操作簡化
        sb.AppendLine("## 3. 建議業務流程與操作簡化");
        sb.AppendLine();
        if(!string.IsNullOrWhiteSpace(bp?.ProposedWorkflowAndSimplification)) {
            sb.AppendLine(bp.ProposedWorkflowAndSimplification.Trim());
        } else if(boundAiReport is not null) {
            var wfObs=boundAiReport.Observations.Where(o=>o.Topic.Contains("流程") || o.Topic.Contains("簡化") || o.Topic.Contains("需求")).ToArray();
            if(wfObs.Length>0)
                foreach(var o in wfObs) sb.AppendLine($"- **{o.Topic}**：{o.Conclusion}（建議：{o.Improvement}）");
            else
                sb.AppendLine("請依第 4 節工程師編修設計與第 5 節確認模組實作單次提交、可追溯結果之業務流程。");
        } else {
            sb.AppendLine("未執行 DGX AI 流程分析；請依第 4 節工程師編修內容實作，避免跨畫面重複輸入。");
        }
        sb.AppendLine();

        // 4. 系統架構與資料流
        sb.AppendLine("## 4. 系統架構與資料流");
        sb.AppendLine();
        if(bp?.ResolvedTechnicalItems is {Length:>0}) {
            sb.AppendLine("### AI 自行解決之技術事項（不轉嫁使用者回答）");
            foreach(var rt in bp.ResolvedTechnicalItems)
                sb.AppendLine($"- **{rt.Topic}**：{rt.Explanation}｜採用作法：{rt.AppliedApproach}（來源：{rt.SourceReference}）");
            sb.AppendLine();
        }
        if(bp?.RecommendedDesigns is {Length:>0}) {
            sb.AppendLine("### AI 推薦架構與方案比較（提案性質，業務假設須由工程師核對，非正式核准）");
            foreach(var rd in bp.RecommendedDesigns) {
                var alts=rd.Alternatives.Length>0 ? $"｜替代方案：{string.Join("；",rd.Alternatives)}" : "";
                var assump=rd.BusinessAssumptions.Length>0 ? $"｜待核對業務假設：{string.Join("；",rd.BusinessAssumptions)}" : "";
                sb.AppendLine($"- **{rd.Topic}**：推薦「{rd.RecommendedOption}」（理由：{rd.Rationale}{alts}{assump}）");
            }
            sb.AppendLine();
        }
        if(bp?.RequiredCapabilities is {Length:>0}) {
            sb.AppendLine("### 盤點必要功能清單（先能力盤點，再模組劃分）");
            sb.AppendLine("| 識別 | 功能名稱 | 性質 | 輸入／輸出 | 外部依賴 | 錯誤與恢復行為 | 來源證據 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
            foreach(var cap in bp.RequiredCapabilities)
                sb.AppendLine($"| `{cap.Id}` | {cap.Name} | {(cap.IsCore?"核心":"選用")} | {cap.InputsAndOutputs} | {cap.ExternalDependency} | {cap.ErrorAndRecoveryBehavior} | {cap.SourceEvidence} |");
            sb.AppendLine();
        }
        if(bp?.SharedInterfaces is {Length:>0}) {
            sb.AppendLine("### 共用抽象介面與可替換 Adapter 邊界");
            foreach(var sif in bp.SharedInterfaces) {
                var adapters=sif.ConcreteAdapters.Length>0 ? string.Join("、",sif.ConcreteAdapters) : "待定";
                sb.AppendLine($"- **`{sif.InterfaceName}`**（目的：{sif.BusinessPurpose}）");
                sb.AppendLine($"  - **共用契約**：{sif.ContractOperations}");
                sb.AppendLine($"  - **具體實作 Adapter**：{adapters}");
                sb.AppendLine($"  - **可替換性邊界**：{sif.ReplaceabilityBoundary}");
                if(sif.UnverifiedCapabilities.Length>0)
                    sb.AppendLine($"  - **待查證外部能力**：{string.Join("；",sif.UnverifiedCapabilities)}");
            }
            sb.AppendLine();
        }
        if(bp?.EnumContracts is {Length:>0}) {
            sb.AppendLine("### 單一權威列舉定義（Canonical Enums — 全文件唯一基準）");
            sb.AppendLine("| 識別 | 列舉名稱 | 權威成員集合 | 來源 |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach(var ec in bp.EnumContracts)
                sb.AppendLine($"| `{ec.Id}` | `{ec.Name}` | `{string.Join(" | ",ec.Values)}` | {ec.SourceEvidence} |");
            sb.AppendLine();
        }
        if(bp?.RequiredAtomicOperations is {Length:>0}) {
            sb.AppendLine("### 必要原子操作覆蓋對照表（Atomic Operation Coverage Matrix）");
            sb.AppendLine("| 識別 | 所屬能力 | 原子操作名稱 | 允許角色 | 對應操作契約 | 負責模組 | 覆蓋狀態 | 來源 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach(var aop in bp.RequiredAtomicOperations) {
                var matchedOp=DesignContractConsistencyValidator.FindMatchingOperationContract(aop,bp.OperationContracts);
                var status=aop.HasUnresolvedRule?"`待確認`":(matchedOp is not null?"`Covered`":"`Missing`");
                var opRef=matchedOp is not null?$"`{matchedOp.Id}` `{matchedOp.Name}`":"—";
                var owner=matchedOp is not null?$"`{matchedOp.OwnerModule}`":"—";
                var role=string.IsNullOrWhiteSpace(aop.AllowedRoles)?"—":aop.AllowedRoles;
                sb.AppendLine($"| `{aop.Id}` | `{aop.CapabilityId}` | {aop.Name} | {role} | {opRef} | {owner} | {status} | {aop.SourceEvidence} |");
            }
            sb.AppendLine();
        }
        if(bp?.CoreDataModels is {Length:>0}) {
            sb.AppendLine("### 核心資料模型與約束（Core Data Models）");
            sb.AppendLine("| 實體名稱 | 關鍵欄位與型別 | 關聯 | 檢核與並發約束 |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach(var dm in bp.CoreDataModels)
                sb.AppendLine($"| `{dm.EntityName}` | {dm.KeyFields} | {dm.Relationships} | {dm.ValidationAndConstraints} |");
            sb.AppendLine();
        }
        if(bp?.StateLifecycles is {Length:>0}) {
            sb.AppendLine("### 核心實體狀態與生命週期（State Lifecycles）");
            foreach(var sl in bp.StateLifecycles) {
                sb.AppendLine($"- **`{sl.EntityName}`**（狀態：`{string.Join(" | ",sl.States)}`）");
                if(sl.Transitions is {Length:>0}) {
                    sb.AppendLine("  - **結構化狀態轉換**：");
                    foreach(var tr in sl.Transitions) {
                        var roleTag=string.IsNullOrWhiteSpace(tr.AllowedRoles)?"":$"｜角色：{tr.AllowedRoles}";
                        var rbTag=tr.IsRollback?"｜**[失敗回退]**":"";
                        sb.AppendLine($"    - `{tr.FromState}` → `{tr.ToState}`（觸發：{tr.Trigger}{roleTag}{rbTag}）");
                    }
                } else if(sl.AllowedTransitions.Length>0) {
                    sb.AppendLine($"  - **允許狀態轉換**：{string.Join("；",sl.AllowedTransitions)}");
                }
                sb.AppendLine($"  - **異常／失敗回退策略**：{sl.ErrorOrFallbackStates}");
            }
            sb.AppendLine();
        }
        if(bp?.DtoContracts is {Length:>0}) {
            sb.AppendLine("### 核心 DTO 與欄位契約（DTO Contracts）");
            foreach(var dto in bp.DtoContracts) {
                var idTag=string.IsNullOrWhiteSpace(dto.Id)?"":$"`{dto.Id}` ";
                sb.AppendLine($"- **{idTag}`{dto.Name}`**（來源：{dto.SourceEvidence}）");
                if(dto.Fields.Length>0) {
                    sb.AppendLine("  | 欄位 | 型別 | 必填 | 約束 |");
                    sb.AppendLine("  | --- | --- | --- | --- |");
                    foreach(var f in dto.Fields)
                        sb.AppendLine($"  | `{f.Name}` | `{f.Type}` | {(f.Required?"是":"否")} | {(string.IsNullOrWhiteSpace(f.Constraints)?"—":f.Constraints)} |");
                }
            }
            sb.AppendLine();
        }
        if(bp?.ErrorCodeCatalog is {Length:>0}) {
            sb.AppendLine("### 統一錯誤碼與失敗語意（Error Code Catalog）");
            sb.AppendLine("| 錯誤碼 | 分類 | 可重試 | 語意說明 | 恢復動作 | 來源 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach(var ec in bp.ErrorCodeCatalog)
                sb.AppendLine($"| `{ec.Code}` | `{ec.Category}` | {(ec.Retryable?"是":"否")} | {ec.Meaning} | {ec.RecoveryAction} | {ec.SourceEvidence} |");
            sb.AppendLine();
        }
        if(bp?.BusinessInvariants is {Length:>0}) {
            sb.AppendLine("### 業務不變條件與並發保護契約（Business Invariants & Concurrency）");
            sb.AppendLine("| 識別 | 作用域 | 業務不變規則 | 並發保護策略 | 需歷史紀錄 | 來源 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach(var inv in bp.BusinessInvariants)
                sb.AppendLine($"| `{inv.Id}` | `{inv.Scope}` | {inv.RuleStatement} | {inv.ConcurrencyProtection} | {(inv.RequiresHistoricalLog?"是":"否")} | {inv.SourceEvidence} |");
            sb.AppendLine();
        }
        var aiArch=bp?.SystemArchitectureAndDataFlow?.Trim() ?? "";
        var engDesign=preparation?.DesignText?.Trim() ?? "";
        if(!string.IsNullOrWhiteSpace(aiArch) && !engDesign.Contains(aiArch,StringComparison.Ordinal)) {
            sb.AppendLine("### DGX AI 架構與資料流建議（AI 輔助，經工程師確認）");
            sb.AppendLine(aiArch);
            sb.AppendLine();
        }
        if(!string.IsNullOrWhiteSpace(engDesign)) {
            sb.AppendLine("### 工程師確認與編修之架構及設計說明");
            sb.AppendLine(engDesign);
            sb.AppendLine();
        }

        // 5. 模組職責、介面與相依關係
        sb.AppendLine("## 5. 模組職責、介面與相依關係");
        sb.AppendLine();
        var aiModByName=(bp?.SuggestedModules ?? []).ToDictionary(m=>m.Name,StringComparer.OrdinalIgnoreCase);
        for(var idx=0;idx<proposals.Count;idx++) {
            var m=proposals[idx];
            var clsLabel=m.ProposedClassification==ModuleClassification.SharedCandidate?"共用候選（尚未晉升正式共用）":"本案專用（Internal）";
            sb.AppendLine($"### 5.{idx+1} {m.Responsibility}");
            sb.AppendLine($"- **分類**：{clsLabel}");
            var authOps=(bp?.OperationContracts ?? []).Where(o=>o.OwnerModule.Equals(m.Responsibility,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(authOps.Length>0) {
                sb.AppendLine("- **權威操作契約（單一契約基準）**：");
                foreach(var aop in authOps) {
                    var aps=string.Join(", ",aop.Parameters.Select(p=>$"{p.Name}: {p.Type}{(p.Required?"":"?")}"));
                    var aErr=aop.ErrorCodes.Length>0?$" | Errors: {string.Join(", ",aop.ErrorCodes)}":"";
                    var aRole=string.IsNullOrWhiteSpace(aop.ActorOrRole)?"":$" [Roles: {aop.ActorOrRole}]";
                    sb.AppendLine($"  - `{aop.Id}` `{(aop.IsAsync?"async ":"")}{aop.Name}({aps}) -> {aop.ReturnType}`{aRole}{aErr}");
                }
                var freeTextMethods=System.Text.RegularExpressions.Regex.Matches(m.InterfaceContract ?? "",@"\b([A-Z][A-Za-z0-9_]{2,})\s*\(")
                    .Select(mx=>mx.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var authNames=authOps.Select(o=>o.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var divergingNames=freeTextMethods.Where(fn=>!authNames.Contains(fn) && !authNames.Contains(fn.Replace("Async","",StringComparison.OrdinalIgnoreCase))).ToArray();
                if(divergingNames.Length>0)
                    sb.AppendLine($"- **⚠️ 自由敘述與權威契約差異揭露**：草稿原敘述提及 `{string.Join("、",divergingNames)}` 與上述權威操作契約不一致；**開發請以上述權威操作契約為準**（保留原敘述供核對：{m.InterfaceContract}）。");
            } else {
                sb.AppendLine($"- **輸入／輸出與介面契約**：{m.InterfaceContract}");
            }
            sb.AppendLine($"- **設計考量與相依關係**：{m.ChangeReason}");
            if(aiModByName.TryGetValue(m.Responsibility,out var matchedMod)) {
                if(!string.IsNullOrWhiteSpace(matchedMod.ModuleRole)) sb.AppendLine($"- **模組角色**：`{matchedMod.ModuleRole}`");
                if(!string.IsNullOrWhiteSpace(matchedMod.SharedInterface)) sb.AppendLine($"- **共用抽象介面**：`{matchedMod.SharedInterface}`");
                if(!string.IsNullOrWhiteSpace(matchedMod.Dependencies)) sb.AppendLine($"- **模組相依方向（AI 建議）**：{matchedMod.Dependencies}");
                if(!string.IsNullOrWhiteSpace(matchedMod.Replaceability)) sb.AppendLine($"- **可替換性邊界**：{matchedMod.Replaceability}");
                if(matchedMod.CoveredCapabilities.Length>0) sb.AppendLine($"- **對應承接必要功能**：{string.Join("、",matchedMod.CoveredCapabilities)}");
            }
            sb.AppendLine($"- **拆分與不拆分邊界**：{m.NoSplitRationale}");
            sb.AppendLine($"- **重用評估**：{m.ReusePotential}");
            sb.AppendLine();
        }

        if(bp?.OperationContracts is {Length:>0}) {
            sb.AppendLine("### 方法／API 操作契約總表（Operation Contracts）");
            sb.AppendLine("| 識別 | 所屬模組 | 操作與參數 | 回傳型別 | 允許角色 | 錯誤碼 | 冪等鍵範圍 | 對應能力 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach(var op in bp.OperationContracts) {
                var ps=string.Join(", ",op.Parameters.Select(p=>$"{p.Name}: {p.Type}{(p.Required?"":"?")}"));
                var asyncPrefix=op.IsAsync?"async ":"";
                var errs=op.ErrorCodes.Length>0?string.Join(", ",op.ErrorCodes):"—";
                var idem=string.IsNullOrWhiteSpace(op.IdempotencyScope)?"—":$"`{op.IdempotencyScope}`";
                var caps=op.CapabilityIds.Length>0?string.Join(", ",op.CapabilityIds):"—";
                var role=string.IsNullOrWhiteSpace(op.ActorOrRole)?"—":op.ActorOrRole;
                sb.AppendLine($"| `{op.Id}` | `{op.OwnerModule}` | `{asyncPrefix}{op.Name}({ps})` | `{op.ReturnType}` | {role} | `{errs}` | {idem} | {caps} |");
            }
            sb.AppendLine();
        }

        // 6. 重用及模組化評估
        sb.AppendLine("## 6. 重用及模組化評估");
        sb.AppendLine();
        if(!string.IsNullOrWhiteSpace(qg?.ReuseVerificationAssessment)) {
            sb.AppendLine(qg.ReuseVerificationAssessment.Trim());
            sb.AppendLine();
        } else if(!string.IsNullOrWhiteSpace(bp?.ReuseAndModularityAssessment)) {
            sb.AppendLine(bp.ReuseAndModularityAssessment.Trim());
            sb.AppendLine();
        }
        if(qg is not null) {
            sb.AppendLine("### AI 設計品質 Gate 與模組化審查摘要");
            if(!string.IsNullOrWhiteSpace(preparation?.DesignScope)) {
                var scopeTime=preparation.DesignScopeConfirmedAt is not null ? $"（確認時間：{preparation.DesignScopeConfirmedAt.Value:yyyy-MM-dd HH:mm} UTC）" : "";
                sb.AppendLine($"- **已確認開發範圍**：{DesignMaturityGateEvaluator.FormatScopeLabel(preparation.DesignScope)}（`{preparation.DesignScope}`）{scopeTime}");
            }
            sb.AppendLine($"- **品質 Gate 判定**：`{qg.Verdict}` — {qg.VerdictSummary}");
            if(!string.IsNullOrWhiteSpace(qg.MaturityScopeDisclosure))
                sb.AppendLine($"- **成熟度範圍揭露**：{qg.MaturityScopeDisclosure}");
            if(!string.IsNullOrWhiteSpace(qg.ConsolidationPlan.UnifiedResourceManagement))
                sb.AppendLine($"- **統一資源／設備控制邊界**：{qg.ConsolidationPlan.UnifiedResourceManagement}");
            if(qg.ConsolidationPlan.MergeSuggestions.Length>0) {
                sb.AppendLine("- **AI 建議模組合併紀錄**：");
                foreach(var mg in qg.ConsolidationPlan.MergeSuggestions)
                    sb.AppendLine($"  - `{string.Join(" + ",mg.SourceModules)}` → **{mg.TargetModuleName}**（主職責：{mg.PrimaryResponsibility}；理由：{mg.Reason}）");
            }
            if(!string.IsNullOrWhiteSpace(preparation?.QualityGateDecisionNote))
                sb.AppendLine($"- **工程師決策紀錄**：{preparation.QualityGateDecisionNote}");
            sb.AppendLine();
        } else if(!string.IsNullOrWhiteSpace(preparation?.QualityGateDecisionNote) || !string.IsNullOrWhiteSpace(preparation?.DesignScope)) {
            if(!string.IsNullOrWhiteSpace(preparation?.DesignScope))
                sb.AppendLine($"- **已確認開發範圍**：{DesignMaturityGateEvaluator.FormatScopeLabel(preparation.DesignScope)}（`{preparation.DesignScope}`）");
            if(!string.IsNullOrWhiteSpace(preparation?.QualityGateDecisionNote))
                sb.AppendLine($"- **工程師模組化決策紀錄**：{preparation.QualityGateDecisionNote}");
            sb.AppendLine();
        }
        var covSummary=qg?.ContractCoverage ?? bp?.ContractCoverage;
        if(covSummary is not null) {
            sb.AppendLine("### 整體契約覆蓋核對（Overall Contract Coverage Gate）");
            sb.AppendLine($"- **核對摘要**：{covSummary.Summary}");
            sb.AppendLine($"- **核心契約完整門檻**：`{(covSummary.MeetsCompleteCoreSpecGate?"PASSED":"INCOMPLETE")}`");
            if(covSummary.MissingCriticalInfoItems.Length>0) {
                sb.AppendLine("- **尚未取得之關鍵資訊／待確認規則**：");
                foreach(var mi in covSummary.MissingCriticalInfoItems)
                    sb.AppendLine($"  - {mi}");
            }
            sb.AppendLine();
        }
        if(qg?.SourceCompletenessAudit is not null) {
            var sa=qg.SourceCompletenessAudit;
            sb.AppendLine("### 獨立原始需求完整性反向稽核（Independent Source Completeness Audit）");
            sb.AppendLine($"- **稽核狀態**：`{sa.AuditStatus}`（僅具可核對來源證據且無阻擋缺漏時始可為 `Verified`；無法機械證明之語意覆蓋一律標示 `SemanticReviewRequired`）");
            sb.AppendLine($"- **來源證據閉環核對**：引用真實性命中 `{sa.SourceCitationVerifiedCount}/{sa.SourceCitationTotalCount}`｜需語意人工覆核 `{sa.SemanticReviewRequiredCount}` 項");
            sb.AppendLine($"- **六層需求覆蓋漏斗**：原始來源要求 `{sa.SourceRequiredOperationCount}` → 已識別原子操作 `{sa.IdentifiedAtomicOperationCount}` → 已具操作契約 `{sa.ContractedOperationCount}` → 已具驗收斷言 `{sa.AssertedOperationCount}`");
            if(!string.IsNullOrWhiteSpace(sa.EvidenceSummary))
                sb.AppendLine($"- **稽核證據摘要**：{sa.EvidenceSummary}");
            if(!string.IsNullOrWhiteSpace(sa.EmptyOperationListJustification))
                sb.AppendLine($"- **零操作清單核對說明**：{sa.EmptyOperationListJustification}");
            if(sa.MissingSourceItems.Length>0) {
                sb.AppendLine("- **反向稽核發現之來源缺漏／未落實項目**：");
                foreach(var ms in sa.MissingSourceItems)
                    sb.AppendLine($"  - **[{(ms.IsBlocking?"阻擋":"建議")}／{ms.Kind} @ {ms.SourceLocation}]** {ms.Description}｜原文依據：「{ms.SourceQuote}」｜建議修正：{ms.SuggestedFix}");
            }
            sb.AppendLine();
        }
        if(bp?.ContractRepairHistory is {Length:>0}) {
            sb.AppendLine("### 契約一致性檢查與有界自動修正紀錄");
            foreach(var rep in bp.ContractRepairHistory)
                sb.AppendLine($"- **第 {rep.PassNumber} 輪增量修正**：針對 {rep.TargetedFindingIds.Length} 項契約問題修補 [{string.Join("、",rep.RepairedSections)}]，已解決 {rep.ResolvedCount} 項、剩餘 {rep.RemainingCount} 項 — {rep.Summary}");
            sb.AppendLine();
        }
        if(qg?.ContractConsistencyFindings is {Length:>0}) {
            sb.AppendLine("### 跨章節契約一致性檢查結果");
            foreach(var cf in qg.ContractConsistencyFindings)
                sb.AppendLine($"- **[{(cf.IsBlocking?"阻擋":"建議")}／{cf.Category}／{cf.IssueKind}／{cf.VerifiedBy}]** `{cf.Location}`：{cf.Description}｜修正方式：{cf.SuggestedFix}（來源：{cf.SourceEvidence}）");
            sb.AppendLine();
        }
        if(bp?.CapabilityMappings is {Length:>0}) {
            sb.AppendLine("### 原始必要功能 → 模組設計覆蓋與驗收對照表（僅代表設計契約覆蓋，非 Runtime 功能驗收）");
            sb.AppendLine("| 功能識別／名稱 | 主要負責模組 | 協作模組 | 介面契約 | 驗收測試 | 狀態 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach(var cm in bp.CapabilityMappings) {
                var collab=cm.CollaboratingModules.Length>0 ? string.Join("、",cm.CollaboratingModules) : "無";
                var owner=string.IsNullOrWhiteSpace(cm.PrimaryModule) ? "未指派" : cm.PrimaryModule;
                var authOps=bp.OperationContracts.Where(o=>o.CapabilityIds.Any(id=>id.Equals(cm.CapabilityId,StringComparison.OrdinalIgnoreCase))).ToArray();
                var ifaceText=authOps.Length>0
                    ? string.Join("；",authOps.Select(o=>$"`{o.Id}` `{o.Name}({string.Join(", ",o.Parameters.Select(p=>p.Name+": "+p.Type))}) -> {o.ReturnType}`"))
                    : cm.InterfaceContract;
                var authAsserts=bp.AcceptanceAssertions.Where(a=>a.CapabilityOrDecisionRef.Contains(cm.CapabilityId,StringComparison.OrdinalIgnoreCase)).Select(a=>$"`{a.Id}`").ToArray();
                var testText=authAsserts.Length>0 ? $"{string.Join("、",authAsserts)}（{cm.AcceptanceTest}）" : cm.AcceptanceTest;
                sb.AppendLine($"| `{cm.CapabilityId}` {cm.CapabilityName} | {owner} | {collab} | {ifaceText} | {testText} | `{cm.CoverageStatus}` |");
            }
            sb.AppendLine();
        }
        if(qg?.ArchitectureChecks is {Length:>0}) {
            sb.AppendLine("### 品質 Gate 九大通用架構維度檢查");
            foreach(var ac in qg.ArchitectureChecks)
                sb.AppendLine($"- **{ac.Dimension}**（`{ac.Status}`）：{ac.Summary}（依據：{ac.EvidenceSource}）{(string.IsNullOrWhiteSpace(ac.SuggestedFix)?"":$"｜建議：{ac.SuggestedFix}")}");
            sb.AppendLine();
        }
        if(qg?.CapabilityCoverageFindings is {Length:>0}) {
            sb.AppendLine("### 核心功能覆蓋檢查結果");
            foreach(var cov in qg.CapabilityCoverageFindings) {
                var owners=cov.CoveredByModules.Length>0 ? string.Join("、",cov.CoveredByModules) : "無（缺漏）";
                sb.AppendLine($"- **{cov.CapabilityName}**（狀態：`{cov.CoverageStatus}`｜負責模組：{owners}｜依據：{cov.SourceEvidence}）：{cov.Reason}");
            }
            sb.AppendLine();
        }
        if(preparation?.ModuleDispositions is {Length:>0}) {
            sb.AppendLine("### 模組功能承接對照與工程師決策紀錄");
            foreach(var md in preparation.ModuleDispositions) {
                var stLabel=md.Status switch{"Adopted"=>"目前採納","CandidatePending"=>"候選待決","Superseded"=>"已由其他模組承接","Rejected"=>"明確拒絕",_=>md.Status};
                var targets=md.TargetModuleNames.Length>0 ? $" → 承接模組：`{string.Join("／",md.TargetModuleNames)}`" : "";
                sb.AppendLine($"- `{md.ModuleName}`：**{stLabel}**（{md.Action}）{targets}｜理由：{md.Reason}");
            }
            sb.AppendLine();
        }
        sb.AppendLine("- **查證邊界聲明**：既有能力僅比對目前登入帳號具權限之 AI-SQG 授權登錄目錄；**授權目錄未查得項目不等於公司不存在**，開發前仍須人工查證既有公司能力，不可假設未查證之 CSIT／KM／企業 API 可直接重用，亦不可將未查得直接宣稱為全部必須新開發。");
        sb.AppendLine();

        // 7. 權限、安全與異常處理
        sb.AppendLine("## 7. 權限、安全與異常處理");
        sb.AppendLine();
        if(!string.IsNullOrWhiteSpace(bp?.SecurityPermissionsAndErrors)) {
            sb.AppendLine(bp.SecurityPermissionsAndErrors.Trim());
        } else if(boundAiReport is not null) {
            var secObs=boundAiReport.Observations.Where(o=>o.Topic.Contains("安全") || o.Topic.Contains("權限") || o.Topic.Contains("風險") || o.Topic.Contains("異常") || o.Topic.Contains("整合")).ToArray();
            if(secObs.Length>0)
                foreach(var o in secObs) sb.AppendLine($"- **{o.Topic}**（{o.Severity}／{o.Certainty}）：{o.Conclusion}；建議：{o.Improvement}");
            else
                sb.AppendLine("- 須於開發時落實輸入驗證、權限隔離、異常復原與稽核紀錄，嚴禁硬編碼帳密或跳過權限檢查。");
        } else {
            sb.AppendLine("- 須於開發時落實輸入驗證、權限隔離、異常復原與稽核紀錄，嚴禁硬編碼帳密或跳過權限檢查。");
        }
        sb.AppendLine();

        // 8. 開發工作項目與驗收測試
        sb.AppendLine("## 8. 開發工作項目與驗收測試");
        sb.AppendLine();
        if(bp?.DevelopmentTasks.Length>0)
            AppendBulletSection(sb,"開發工作項目",bp.DevelopmentTasks);
        else {
            sb.AppendLine("### 開發工作項目");
            foreach(var m in proposals) sb.AppendLine($"- 實作並驗證模組「{m.Responsibility}」之介面契約與錯誤處理。");
            sb.AppendLine();
        }
        if(bp?.AcceptanceAssertions is {Length:>0}) {
            sb.AppendLine("### 結構化可執行驗收斷言（Given / When / Then）");
            sb.AppendLine("| 識別 | 對應能力／決策 | Given（前置條件） | When（操作觸發） | Then（預期結果） | 預期錯誤碼 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach(var a in bp.AcceptanceAssertions)
                sb.AppendLine($"| `{a.Id}` | {a.CapabilityOrDecisionRef} | {a.Given} | {a.When} | {a.Then} | {(string.IsNullOrWhiteSpace(a.ExpectedErrorCode)?"—":$"`{a.ExpectedErrorCode}`")} |");
            sb.AppendLine();
        }
        if(bp?.AcceptanceTests.Length>0)
            AppendBulletSection(sb,"可執行測試與驗收條件",bp.AcceptanceTests);
        else {
            sb.AppendLine("### 可執行測試與驗收條件");
            sb.AppendLine("- 正常流程測試：依第 1 節需求與第 5 節介面契約驗證端對端輸入與預期產出。");
            sb.AppendLine("- 異常與權限測試：驗證無效輸入、缺漏欄位、未授權存取與外部介面失敗時之安全錯誤處理。");
            sb.AppendLine();
        }

        // 9. 待確認風險與未取得的資料
        sb.AppendLine("## 9. 待確認風險與未取得的資料");
        sb.AppendLine();
        var risks=new List<string>();
        if(bp?.OpenQuestionsAndRisks.Length>0) risks.AddRange(bp.OpenQuestionsAndRisks);
        if(qg is not null) {
            foreach(var gap in qg.SpecGaps) {
                var tierLabel=gap.IsBlocking?"必須修正":(gap.EvidenceBasis=="UnresolvedRequirement"?"待確認":"建議改善");
                var item=$"[{tierLabel}/{gap.EvidenceBasis}/{gap.Category}] {gap.Title}：{gap.BlockingReason}（建議：{gap.ConcreteFix}；來源：{gap.EvidenceSource}）";
                if(!risks.Any(x=>x.Equals(item,StringComparison.Ordinal))) risks.Add(item);
            }
            foreach(var ac in qg.AnswerConsistencyFindings.Where(x=>x.FindingType!="Consistent")) {
                var ftLabel=ac.FindingType switch{"OffTopic"=>"答非所問","Conflict" or "VersionConflict" or "Contradiction"=>"來源衝突","Unresolved" or "Ambiguous"=>"待確認",_=>ac.FindingType};
                var item=$"[問答審查/{ftLabel}] {ac.QuestionText}（回答：{ac.EngineerAnswer}）— {ac.Explanation}（建議：{ac.SuggestedResolution}）";
                if(!risks.Any(x=>x.Equals(item,StringComparison.Ordinal))) risks.Add(item);
            }
        }
        var suppressLegacyGenericPending = bp?.RequiredCapabilities is {Length:>0} && !string.IsNullOrWhiteSpace(bp.SecurityPermissionsAndErrors) && bp.AcceptanceTests.Length>0;
        if(preparation?.PendingItems.Length>0)
            foreach(var pItem in preparation.PendingItems) {
                if(suppressLegacyGenericPending && (pItem.StartsWith("權限與資料安全：尚未提供") || pItem.StartsWith("成功與失敗案例：尚未提供"))) continue;
                var resolvedItem=pItem;
                foreach(var kv in qaMetaMap) {
                    if(kv.Key.StartsWith("ai:",StringComparison.Ordinal)) {
                        var legacyPrefix="AI 動態確認項目（"+kv.Key[3..]+"）";
                        if(resolvedItem.StartsWith(legacyPrefix,StringComparison.Ordinal))
                            resolvedItem=kv.Value.QuestionText+resolvedItem[legacyPrefix.Length..];
                    }
                }
                if(!risks.Any(x=>x.Equals(resolvedItem,StringComparison.Ordinal))) risks.Add(resolvedItem);
            }
        if(aiWasStale)
            risks.Add("需求或附件異動後尚未重新執行 DGX AI 分析，確認前請重新核對差異。");
        if(risks.Count==0)
            sb.AppendLine("- 目前無額外系統標記缺項；開發完成送審前仍須由人工確認外部介面、資料格式與資安細節。");
        else
            foreach(var item in risks) sb.AppendLine($"- {item}");
        sb.AppendLine();

        // 10. AI 模型、輸入版本、來源及工程師確認紀錄
        sb.AppendLine("## 10. AI 模型、輸入版本、來源及工程師確認紀錄");
        sb.AppendLine();
        sb.AppendLine($"- **設計版本**：v{r[2]}（Version ID: `{version}`）");
        sb.AppendLine($"- **設計基準 ID**：`{baseline}`（類型：`{r[5]}`）");
        sb.AppendLine($"- **設計快照摘要（SHA-256）**：`{r[1]}`");
        sb.AppendLine($"- **確認者與時間**：`{r[3]}` · `{r[4]}`");
        if(boundAiReport is not null && boundAiArtifact is not null) {
            sb.AppendLine($"- **DGX AI 服務與模型**：`{boundAiReport.Provider}` / `{boundAiReport.ModelVersion}`");
            sb.AppendLine($"- **DGX AI 分析時間**：`{boundAiReport.CapturedAt:O}`");
            sb.AppendLine($"- **DGX AI 輸入快照摘要**：`{boundAiReport.InputDigest}`");
            sb.AppendLine($"- **DGX AI 報告存證 SHA-256**：`{boundAiArtifact.ContentDigest}`");
            sb.AppendLine($"- **流程圖視覺判讀狀態**：`{bp?.Flowchart.VisualStatus ?? (preparation?.FlowchartVisualStatus ?? "Analyzed")}`（僅供參考，非正式核准）");
        } else {
            sb.AppendLine($"- **DGX AI 分析狀態**：{(aiWasStale?"先前分析已因輸入異動而過期，本版未引用過期分析":"本版未引用 DGX AI 分析（純工程師輸入與本機整理）")}");
        }
        if(boundQgReport is not null && boundQgArtifact is not null && qg is not null) {
            sb.AppendLine($"- **AI 設計品質 Gate 判定**：`{qg.Verdict}`（模型：`{boundQgReport.ModelVersion}` · 時間：`{boundQgReport.CapturedAt:O}`）");
            sb.AppendLine($"- **品質 Gate 輸入快照摘要**：`{boundQgReport.InputDigest}`");
            sb.AppendLine($"- **品質 Gate 報告存證 SHA-256**：`{boundQgArtifact.ContentDigest}`");
            if(!string.IsNullOrWhiteSpace(preparation?.QualityGateDecisionNote))
                sb.AppendLine($"- **工程師品質決策紀錄**：{preparation.QualityGateDecisionNote}");
        }
        sb.AppendLine();
        sb.AppendLine("### 來源文件與附件版本清冊");
        if(preparation?.Documents.Length>0) {
            var userDocs=preparation.Documents.Where(d=>!d.IsSystemGenerated).ToArray();
            var sysDocs=preparation.Documents.Where(d=>d.IsSystemGenerated).ToArray();
            if(userDocs.Length>0) {
                sb.AppendLine("#### 使用者上傳附件");
                foreach(var doc in userDocs) {
                    var note=doc.Unrecognized.Length>0?string.Join("；",doc.Unrecognized):"無未辨識警告";
                    sb.AppendLine($"- `{doc.FileName}`（v{doc.Version}）｜狀態：`{doc.Status}`｜工具：{doc.Tool} {doc.ToolVersion}｜SHA-256：`{doc.Digest}`｜說明：{note}");
                }
            } else {
                sb.AppendLine("- 使用者上傳附件：無");
            }
            if(sysDocs.Length>0) {
                sb.AppendLine("#### 系統保存的需求文字版本（內部版本追溯）");
                foreach(var doc in sysDocs)
                    sb.AppendLine($"- `{doc.FileName}`（v{doc.Version}）｜SHA-256：`{doc.Digest}`");
            }
        } else {
            foreach(var a in versionArtifacts.Where(x=>x.Kind!=ArtifactKind.AiOutput))
                sb.AppendLine($"- `{Path.GetFileName(a.Location.ObjectKey)}`（{a.Kind} v{a.Version}）｜SHA-256：`{a.ContentDigest}`");
        }
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine("完成開發後，請提交受控原始碼 ZIP 或 Git 來源與完整 Commit，並附執行說明與自測紀錄進行 AI 程式碼品質審查與獨立人工核准。本平台不會自動部署正式環境。");
        return new(Encoding.UTF8.GetBytes(sb.ToString()),$"開發設計-v{r[2]}.md");
    }

    private static void AppendBulletSection(StringBuilder sb,string heading,string[] items)
    {
        if(items.Length==0)return;
        sb.AppendLine($"### {heading}");
        foreach(var item in items) sb.AppendLine($"- {item}");
        sb.AppendLine();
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
