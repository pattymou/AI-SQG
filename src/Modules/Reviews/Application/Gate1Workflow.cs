using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AI.SQG.SharedKernel;
using AI.SQG.Adapters.Abstractions;
using AI.SQG.Design.Contracts;
using AI.SQG.Governance.Contracts;
using AI.SQG.Reviews.Domain;

namespace AI.SQG.Reviews.Application;

public sealed record CaseSummary(Guid Intake,string Text,string State,long RowVersion);
public sealed record AiAnalysisSnapshot(AiAnalysisReport Report,string ArtifactKey,string ArtifactDigest,bool IsCurrent);
public sealed record DesignQualityGateSnapshot(AiAnalysisReport Report,string ArtifactKey,string ArtifactDigest,bool IsCurrent);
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
        design.Attach(s,project,id,"Requirement",".txt",Encoding.UTF8.GetBytes(text),null);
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
    private const string DesignAiContextAuthor="AI-DESIGN-CONTEXT/1.0";
    private const string QualityGateAuthor="DGX-AI-QUALITY-GATE/1.0";
    private const string QualityGateInputAuthor="AI-QUALITY-GATE-INPUT/1.0";

    private Dictionary<string,SavedQuestionMetadata> ResolveQuestionCatalog(IDataSession s,Guid p,Guid i,PreparationState prep)
    {
        var map=new Dictionary<string,SavedQuestionMetadata>(StringComparer.OrdinalIgnoreCase);
        var aiReports=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),RealDesignAiAuthor)
            .Select(r=>JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(r[0]!,r[1]!)))
            .Where(rep=>rep?.DesignBlueprint?.ClarifyingQuestions is {Length:>0})
            .OrderBy(rep=>rep!.CapturedAt)
            .ToArray();
        // Apply chronologically so latest run's wording wins for legacy sequential keys, while saved QuestionCatalog entries take highest priority.
        foreach(var rep in aiReports)
            foreach(var q in rep!.DesignBlueprint!.ClarifyingQuestions)
                map["ai:"+q.Id]=new SavedQuestionMetadata(q.Question,q.WhyNeeded,q.SourceReference,rep.ModelVersion);
        if(prep.QuestionCatalog is {Count:>0})
            foreach(var kv in prep.QuestionCatalog)
                map[kv.Key]=kv.Value;
        return map;
    }

    private AiAnalysisRequest BuildDesignQualityGateRequest(IDataSession s,Guid p,Guid i,bool persistInput)
    {
        var draft=design.Read(s,p,i);
        var prep=preparation.Read(s,p,i);
        var superseded=draft.Artifacts.Where(x=>x.PreviousArtifactId is not null).Select(x=>x.PreviousArtifactId!.Value).ToHashSet();
        var activeArtifacts=draft.Artifacts.Where(x=>!superseded.Contains(x.ArtifactId)).ToArray();

        var inputs=new List<AiInputReference>();
        var req=activeArtifacts.LastOrDefault(a=>a.Kind=="Requirement" && a.Location.ObjectKey.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))
            ?? draft.Artifacts.LastOrDefault(a=>a.Kind=="Requirement" && a.Location.ObjectKey.EndsWith(".txt",StringComparison.OrdinalIgnoreCase));
        if(req is null)
            throw new InvalidOperationException("找不到受控需求文字附件，無法執行設計品質 Gate 檢查。");
        inputs.Add(new(new(p),req.ArtifactId,AiInputKind.Requirement,req.Location,req.Digest,"text/plain","ReadSuccess"));

        var latestDesignAi=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),RealDesignAiAuthor)
            .Select(r=>JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(r[0]!,r[1]!)))
            .Where(rep=>rep is not null)
            .OrderByDescending(rep=>rep!.CapturedAt)
            .FirstOrDefault();

        var qCatalog=ResolveQuestionCatalog(s,p,i,prep);
        var qaRecords=prep.Answers
            .OrderBy(kv=>kv.Key,StringComparer.Ordinal)
            .Select(kv=>{
                var hasMeta=qCatalog.TryGetValue(kv.Key,out var meta);
                return new{
                    questionKey=kv.Key,
                    questionText=hasMeta ? meta!.QuestionText : LegacyQuestionLabel(kv.Key),
                    whyNeeded=hasMeta ? meta!.WhyNeeded : "基礎設計背景確認",
                    sourceReference=hasMeta ? meta!.SourceReference : "步驟 2 補充問答",
                    engineerAnswer=kv.Value
                };
            }).ToArray();

        var selectedSet=prep.ProposalIds.ToHashSet();
        var dispById=prep.ModuleDispositions.ToDictionary(x=>x.ProposalId);
        var selectedModules=draft.Proposals
            .Where(m=>selectedSet.Contains(m.ProposalId))
            .OrderBy(m=>m.ProposalId)
            .Select(m=>new{
                proposalId=m.ProposalId,
                name=m.Responsibility,
                interfaceContract=m.InterfaceContract,
                responsibilityAndDependencies=m.ChangeReason,
                reuseAssessment=m.ReusePotential,
                splitRationale=m.NoSplitRationale,
                classification=m.ProposedClassification.ToString()
            }).ToArray();
        var selectedNames=selectedModules.Select(m=>m.name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unselectedCandidateModules=draft.Proposals
            .Where(m=>!selectedSet.Contains(m.ProposalId))
            .OrderBy(m=>m.ProposalId)
            .Select(m=>{
                dispById.TryGetValue(m.ProposalId,out var dRec);
                var status=dRec?.Status ?? (selectedNames.Contains(m.Responsibility) ? "Superseded" : "CandidatePending");
                return new{
                    proposalId=m.ProposalId,
                    name=m.Responsibility,
                    status,
                    targetModules=dRec?.TargetModuleNames ?? [],
                    reason=dRec?.Reason ?? "",
                    interfaceContract=m.InterfaceContract,
                    responsibilityAndDependencies=m.ChangeReason
                };
            }).ToArray();

        var catalogCaps=s.Query("SELECT p.name,c.name,c.version,c.contract_digest FROM catalog.capability c JOIN catalog.project p ON p.id=c.project_id ORDER BY p.name,c.name LIMIT 100")
            .Select(r=>new{project=r[0],name=r[1],version=r[2],contractDigest=r[3]}).ToArray();

        var confirmedForQg=qaRecords
            .Where(q=>!string.IsNullOrWhiteSpace(q.engineerAnswer) && !IsUncertainAnswer(q.engineerAnswer))
            .Select(q=>(q.questionKey,q.questionText,q.engineerAnswer))
            .ToArray();
        var remediatedQgBp=latestDesignAi?.DesignBlueprint is { } rawQgBp
            ? DesignContractConsistencyValidator.RemediateTechnicalDesign(rawQgBp,draft.Text,confirmedForQg)
            : null;

        var versionConflicts=DetectCrossSourceVersionConflicts(
            draft.Text,
            remediatedQgBp?.Flowchart,
            prep.Documents.Where(d=>!d.IsSystemGenerated).ToArray(),
            qaRecords.Select(q=>(q.questionKey,q.questionText,q.engineerAnswer)).ToArray());

        var gatePayload=new{
            schemaVersion="ai-quality-gate-input/1.0",
            designScope=DesignMaturityGateEvaluator.NormalizeScope(prep.DesignScope),
            requirementText=draft.Text,
            userAttachments=prep.Documents.Where(d=>!d.IsSystemGenerated).OrderBy(d=>d.Id).Select(d=>new{
                fileName=d.FileName,version=d.Version,digest=d.Digest,status=d.Status,
                extractedText=d.Text.Length>12000?d.Text[..12000]:d.Text,
                humanSummary=d.HumanSummary
            }).ToArray(),
            flowchartAnalysis=remediatedQgBp?.Flowchart,
            requiredCapabilities=remediatedQgBp?.RequiredCapabilities ?? [],
            sharedInterfaces=remediatedQgBp?.SharedInterfaces ?? [],
            capabilityMappings=remediatedQgBp?.CapabilityMappings ?? [],
            sourceRequirements=remediatedQgBp?.SourceRequirements ?? [],
            stage1AtomicOperations=remediatedQgBp?.Stage1AtomicOperations ?? [],
            requiredAtomicOperations=remediatedQgBp?.RequiredAtomicOperations ?? [],
            enumContracts=remediatedQgBp?.EnumContracts ?? [],
            coreDataModels=remediatedQgBp?.CoreDataModels ?? [],
            stateLifecycles=remediatedQgBp?.StateLifecycles ?? [],
            dtoContracts=remediatedQgBp?.DtoContracts ?? [],
            operationContracts=remediatedQgBp?.OperationContracts ?? [],
            errorCodeCatalog=remediatedQgBp?.ErrorCodeCatalog ?? [],
            businessInvariants=remediatedQgBp?.BusinessInvariants ?? [],
            acceptanceAssertions=remediatedQgBp?.AcceptanceAssertions ?? [],
            acceptanceTests=remediatedQgBp?.AcceptanceTests ?? [],
            securityPermissionsAndErrors=remediatedQgBp?.SecurityPermissionsAndErrors ?? "",
            openQuestionsAndRisks=remediatedQgBp?.OpenQuestionsAndRisks ?? [],
            resolvedTechnicalItems=remediatedQgBp?.ResolvedTechnicalItems ?? [],
            recommendedDesigns=remediatedQgBp?.RecommendedDesigns ?? [],
            latestAiDesignModel=latestDesignAi?.ModelVersion,
            latestAiDesignInputDigest=latestDesignAi?.InputDigest,
            qaRecords,
            detectedCrossSourceVersionConflicts=versionConflicts,
            selectedModules,
            unselectedCandidateModules,
            designText=prep.DesignText,
            authorizedCatalogCapabilities=catalogCaps,
            catalogCoverageNote="僅查詢目前登入帳號具權限之 AI-SQG 授權目錄前 100 項；授權目錄未查得項目絕不可宣稱公司不存在或全部必須新開發，必須列為待人工查證。"
        };

        var payloadBytes=JsonSerializer.SerializeToUtf8Bytes(gatePayload);
        var payloadDigest=Convert.ToHexStringLower(SHA256.HashData(payloadBytes));

        var existingPayload=s.Query("SELECT id::text,object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3 AND content_digest=$4 ORDER BY id DESC LIMIT 1",
            p.ToString(),i.ToString(),QualityGateInputAuthor,payloadDigest).FirstOrDefault();

        if(existingPayload is not null)
        {
            inputs.Add(new(new(p),Guid.Parse(existingPayload[0]!),AiInputKind.DocumentText,new("phase1-dev",existingPayload[1]!),existingPayload[2]!,"application/json","ReadSuccess"));
        }
        else if(persistInput)
        {
            var key=files.Put(p,i,Guid.NewGuid(),".json",payloadBytes);
            var id=design.RecordAiAnalysis(s,p,i,QualityGateInputAuthor,payloadDigest,new("phase1-dev",key));
            inputs.Add(new(new(p),id,AiInputKind.DocumentText,new("phase1-dev",key),payloadDigest,"application/json","ReadSuccess"));
        }
        else
        {
            var synthId=new Guid(SHA256.HashData(payloadBytes).AsSpan(0,16));
            inputs.Add(new(new(p),synthId,AiInputKind.DocumentText,new("phase1-dev",$"{p:D}/{i:D}/qgate-{payloadDigest[..12]}.json"),payloadDigest,"application/json","ReadSuccess"));
        }

        return new AiAnalysisRequest(i,new(p),AiAnalysisTask.DesignQualityGate,inputs);
    }

    private static readonly Regex GenericVersionPattern=new(
        @"(?<![A-Za-z0-9])(?<name>[A-Za-z][A-Za-z_-]{2,24})(?:\s*(?:v|ver\.?|version|版本|[,，][^0-9\r\n]{0,16}?版本)\s*|\s+v?|\s*)(?<ver>\d+(?:\.\d+)*(?:\s*[/、]\s*\d+(?:\.\d+)*)*)(?![A-Za-z0-9])",
        RegexOptions.Compiled|RegexOptions.IgnoreCase);
    private static readonly Regex DeprecationPrefixPattern=new(
        @"(停用|淘汰|棄用|不使用|取代|廢除|而非|不是|不採用|舊版|deprecat|replace|not\s+use)[^。\r\n]{0,12}$",
        RegexOptions.Compiled|RegexOptions.IgnoreCase);
    private static readonly HashSet<string> NonToolVersionStopwords=new(StringComparer.OrdinalIgnoreCase){
        "step","phase","point","port","com","sha","utf","iso","http","https","tcp","udp","line","page","part","item",
        "case","test","mode","model","version","ver","sec","min","max","timeout","retry","retries","attempt","angle",
        "angles","count","limit","size","level","tier","day","days","hour","hours","gate","draft","plan"
    };

    private static object[] DetectCrossSourceVersionConflicts(
        string requirementText,
        AiFlowchartAnalysis? flowchart,
        PreparationDocument[] userDocs,
        (string Key,string QuestionText,string Answer)[] qaRecords)
    {
        var refSources=new List<(string Label,string Text)>{("原始需求",requirementText)};
        if(flowchart is not null)
        {
            foreach(var node in flowchart.Nodes) refSources.Add(("流程圖節點",node));
            foreach(var seq in flowchart.ExecutionSequence) refSources.Add(("流程圖執行順序",seq));
            foreach(var br in flowchart.DecisionBranches) refSources.Add(("流程圖分支條件",br));
            foreach(var rec in flowchart.RecoveryAndLoopPaths) refSources.Add(("流程圖失敗恢復回圈",rec));
            foreach(var io in flowchart.InputsAndOutputs) refSources.Add(("流程圖輸入輸出",io));
            foreach(var ext in flowchart.ExternalInteractions) refSources.Add(("流程圖外部互動",ext));
            foreach(var uc in flowchart.UnclearItems) refSources.Add(("流程圖待核對項目",uc));
        }
        foreach(var doc in userDocs)
        {
            if(!string.IsNullOrWhiteSpace(doc.Text)) refSources.Add(($"附件文字（{doc.FileName}）",doc.Text));
            if(!string.IsNullOrWhiteSpace(doc.HumanSummary)) refSources.Add(($"附件人工說明（{doc.FileName}）",doc.HumanSummary));
        }

        // Map normalized component name -> list of (DisplayName, Versions[], SourceSnippet)
        var refMap=new Dictionary<string,(string Display,HashSet<string> Versions,string SourceSnippet)>(StringComparer.OrdinalIgnoreCase);
        foreach(var (label,text) in refSources)
        {
            if(string.IsNullOrWhiteSpace(text)) continue;
            foreach(var (name,vers) in ExtractToolVersions(text))
            {
                if(!refMap.TryGetValue(name,out var cur))
                {
                    var snippet=text.Length>120?text[..120]+"…":text;
                    refMap[name]=(name,new HashSet<string>(vers,StringComparer.OrdinalIgnoreCase),$"{label}：{snippet}");
                }
                else
                {
                    foreach(var v in vers) cur.Versions.Add(v);
                }
            }
        }

        var conflicts=new List<object>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var qa in qaRecords)
        {
            if(string.IsNullOrWhiteSpace(qa.Answer)) continue;
            foreach(var (name,ansVers) in ExtractToolVersions(qa.Answer))
            {
                if(!refMap.TryGetValue(name,out var refInfo)) continue;
                var overlaps=ansVers.Any(av=>refInfo.Versions.Any(rv=>
                    rv.Equals(av,StringComparison.OrdinalIgnoreCase)
                    || rv.StartsWith(av+".",StringComparison.OrdinalIgnoreCase)
                    || av.StartsWith(rv+".",StringComparison.OrdinalIgnoreCase)));
                if(overlaps) continue;
                var dedupKey=$"{name}|{qa.Key}";
                if(!seen.Add(dedupKey)) continue;
                conflicts.Add(new{
                    component=refInfo.Display,
                    questionKey=qa.Key,
                    questionText=qa.QuestionText,
                    engineerAnswer=qa.Answer,
                    referenceVersions=string.Join("/",refInfo.Versions.OrderBy(x=>x,StringComparer.Ordinal)),
                    answerVersions=string.Join("/",ansVers.OrderBy(x=>x,StringComparer.Ordinal)),
                    referenceSource=refInfo.SourceSnippet,
                    answerSource=$"工程師回答（{qa.Key}）：{qa.Answer}"
                });
            }
        }
        return conflicts.ToArray();
    }

    private static List<(string Name,string[] Versions)> ExtractToolVersions(string text)
    {
        var grouped=new Dictionary<string,(string Display,HashSet<string> Vers)>(StringComparer.OrdinalIgnoreCase);
        foreach(Match m in GenericVersionPattern.Matches(text))
        {
            var name=m.Groups["name"].Value.Trim();
            if(NonToolVersionStopwords.Contains(name)) continue;
            var prefixStart=Math.Max(0,m.Index-16);
            var prefix=text[prefixStart..m.Index];
            if(DeprecationPrefixPattern.IsMatch(prefix)) continue;
            var rawVer=m.Groups["ver"].Value;
            var vers=rawVer.Split(['/','、'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            if(vers.Length==0) continue;
            if(!grouped.TryGetValue(name,out var entry))
                grouped[name]=entry=(name,new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            foreach(var v in vers) entry.Vers.Add(v);
        }
        return grouped.Values.Select(x=>(x.Display,x.Vers.ToArray())).ToList();
    }

    private static string LegacyQuestionLabel(string id)=>id switch{
        "users"=>"使用對象與情境",
        "data"=>"資料來源與更新方式",
        "features"=>"第一版核心功能",
        "security"=>"權限與安全需求",
        "integration"=>"外部系統與介面整合",
        "acceptance"=>"成功範例與異常處理",
        _=>id
    };

    public DesignQualityGateSnapshot? ReadDesignQualityGate(Guid p,Guid i)
    {
        using var s=sessions.Open(authorization.Require(actor,WorkspaceAction.Read));Case(s,p,i);
        var rows=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),QualityGateAuthor);
        if(rows.Count==0)return null;
        var currentDigest=BuildDesignQualityGateRequest(s,p,i,persistInput:false).InputDigest;
        return rows.Select(r=>{
            var key=r[0]!;var dig=r[1]!;
            var rep=JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(key,dig))!;
            return new DesignQualityGateSnapshot(rep,key,dig,rep.InputDigest==currentDigest);
        }).OrderByDescending(x=>x.Report.CapturedAt).First();
    }

    public async Task<DesignQualityGateSnapshot> RunDesignQualityGateAsync(Guid p,Guid i,CancellationToken ct,string? designScope=null)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        if(!ai.Availability.Available || !ai.Availability.IsRealModel)
            throw new InvalidOperationException("DGX AI 服務無法連線：無法執行設計品質 Gate 檢查（系統不會將 AI 不可用偽裝為 PASS）。");

        AiAnalysisRequest request;
        using(var s=sessions.Open(actor.Subject))
        {
            Lock(s,p);var c=Case(s,p,i);
            if(c[1] is not("Draft" or "ChangesRequested"))throw new StaleVersionException("案件目前不可執行設計品質檢查。");
            var prep=preparation.Read(s,p,i);
            if(prep.ProposalIds.Length==0 || prep.DesignText.Length<30)
                throw new InvalidOperationException("請先完成設計草稿與模組選擇，再執行設計品質 Gate 檢查。");
            if(!string.IsNullOrWhiteSpace(designScope))
            {
                if(!DesignMaturityGateEvaluator.IsExplicitScope(designScope))
                    throw new ArgumentException("無效的開發範圍選項，請明確選擇「CoreWithMockableExternals」或「FullLiveIntegrationRequired」。");
                var norm=DesignMaturityGateEvaluator.NormalizeScope(designScope);
                if(!string.Equals(prep.DesignScope,norm,StringComparison.Ordinal))
                    preparation.Edit(s,p,i,new("set-design-scope"){DesignScope=norm});
            }
            request=BuildDesignQualityGateRequest(s,p,i,persistInput:true);
            s.Commit();
        }

        var result=await ai.AnalyzeAsync(request,ct);
        if(result.Status!=AdapterStatus.Completed || result.Artifacts.Length!=1 || result.InputDigest!=request.InputDigest)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Message)
                ? "DGX AI 設計品質 Gate 檢查未完成（系統不會將失敗偽裝為 PASS），請稍後重試。"
                : result.Message);

        var artifact=result.Artifacts[0];
        var report=JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(artifact.Location.ObjectKey,artifact.Digest))
            ?? throw new InvalidOperationException("DGX AI 設計品質 Gate 結果無法解析。");
        if(report.QualityGate is null)
            throw new InvalidOperationException("DGX AI 設計品質 Gate 未回傳結構化判定，系統未視為 PASS，請重試。");

        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        using(var s=sessions.Open(actor.Subject))
        {
            Lock(s,p);var c=Case(s,p,i);
            if(c[1] is not("Draft" or "ChangesRequested"))throw new StaleVersionException("檢查期間案件狀態已變更。");
            design.RecordAiAnalysis(s,p,i,QualityGateAuthor,artifact.Digest,artifact.Location);
            preparation.Edit(s,p,i,new PreparationEdit("record-quality-gate"){
                QualityGateVerdict=report.QualityGate.Verdict,
                QualityGateInputDigest=report.InputDigest,
                QualityGateArtifactKey=artifact.Location.ObjectKey,
                QualityGateCurrent=true
            });
            Event(s,p,i,"DesignQualityGateCompleted",artifact.Digest);
            s.Commit();
        }
        return new DesignQualityGateSnapshot(report,artifact.Location.ObjectKey,artifact.Digest,true);
    }

    public PreparationState AdoptQualityGateConsolidation(Guid p,Guid i,long expected)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        using var s=sessions.Open(actor.Subject);
        var c=Mutable(s,p,i,expected);
        var rows=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),QualityGateAuthor);
        if(rows.Count==0)throw new InvalidOperationException("尚未執行設計品質 Gate 檢查，無法採納模組合併方案。");
        var currentDigest=BuildDesignQualityGateRequest(s,p,i,persistInput:false).InputDigest;
        var latest=rows.Select(r=>JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(r[0]!,r[1]!))!)
            .OrderByDescending(x=>x.CapturedAt).First();
        if(latest.InputDigest!=currentDigest || latest.QualityGate is null)
            throw new InvalidOperationException("先前設計品質 Gate 檢查已過期，請先重新檢查再採納合併建議。");
        var norm=latest.QualityGate.ConsolidationPlan.NormalizedModules;
        if(norm.Length==0)throw new InvalidOperationException("本次品質檢查未產生正規化模組清單。");

        var prepNow=preparation.Read(s,p,i);
        var draftNow=design.Read(s,p,i);
        var oldSelected=draftNow.Proposals.Where(m=>prepNow.ProposalIds.Contains(m.ProposalId)).ToArray();
        var normNames=norm.Select(m=>m.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cp=latest.QualityGate.ConsolidationPlan;
        var nowUtc=DateTimeOffset.UtcNow;
        var dispositions=new List<ModuleDispositionRecord>();
        int mergedCount=0,splitCount=0,keptCount=0,pendingCount=0;

        foreach(var old in oldSelected)
        {
            var oldName=old.Responsibility.Trim();
            var mergeHit=cp.MergeSuggestions.FirstOrDefault(mg=>mg.SourceModules.Any(src=>src.Equals(oldName,StringComparison.OrdinalIgnoreCase)));
            if(mergeHit is not null && normNames.Any(n=>n.Equals(mergeHit.TargetModuleName.Trim(),StringComparison.OrdinalIgnoreCase) || n.Contains(mergeHit.TargetModuleName.Trim(),StringComparison.OrdinalIgnoreCase)))
            {
                mergedCount++;
                dispositions.Add(new(old.ProposalId,oldName,"Superseded","Merged",[mergeHit.TargetModuleName.Trim()],$"已合併至「{mergeHit.TargetModuleName.Trim()}」：{mergeHit.Reason}",nowUtc));
                continue;
            }
            var splitHit=cp.SplitSuggestions.FirstOrDefault(sp=>sp.SourceModule.Equals(oldName,StringComparison.OrdinalIgnoreCase));
            if(splitHit is not null && splitHit.TargetModules.Length>0 && splitHit.TargetModules.All(t=>normNames.Any(n=>n.Equals(t.Trim(),StringComparison.OrdinalIgnoreCase) || n.Contains(t.Trim(),StringComparison.OrdinalIgnoreCase))))
            {
                splitCount++;
                dispositions.Add(new(old.ProposalId,oldName,"Superseded","Split",splitHit.TargetModules,$"已拆分為「{string.Join("／",splitHit.TargetModules)}」：{splitHit.Reason}",nowUtc));
                continue;
            }
            var hmHit=cp.HandoffMappings.FirstOrDefault(hm=>hm.SourceModuleName.Equals(oldName,StringComparison.OrdinalIgnoreCase));
            if(hmHit is not null && hmHit.TargetModules.Length>0 && hmHit.TargetModules.All(t=>normNames.Any(n=>n.Equals(t.Trim(),StringComparison.OrdinalIgnoreCase) || n.Contains(t.Trim(),StringComparison.OrdinalIgnoreCase))))
            {
                var dispNorm=hmHit.Disposition.Trim();
                if(dispNorm.Equals("Keep",StringComparison.OrdinalIgnoreCase) && normNames.Contains(oldName))
                {
                    keptCount++;
                    dispositions.Add(new(old.ProposalId,oldName,"Adopted","Kept",hmHit.TargetModules,hmHit.Reason,nowUtc));
                    continue;
                }
                if(dispNorm.Equals("Merge",StringComparison.OrdinalIgnoreCase) || dispNorm.Equals("Split",StringComparison.OrdinalIgnoreCase) || dispNorm.Equals("Replace",StringComparison.OrdinalIgnoreCase))
                {
                    mergedCount++;
                    dispositions.Add(new(old.ProposalId,oldName,"Superseded",dispNorm,hmHit.TargetModules,$"功能已由「{string.Join("／",hmHit.TargetModules)}」承接：{hmHit.Reason}",nowUtc));
                    continue;
                }
            }
            if(normNames.Contains(oldName))
            {
                keptCount++;
                dispositions.Add(new(old.ProposalId,oldName,"Adopted","Kept",[oldName],"保留於正規化有效模組清單中",nowUtc));
                continue;
            }
            // Unaccounted prior module: NEVER silently hide as Superseded! Surface directly as CandidatePending so engineer can verify or restore!
            pendingCount++;
            dispositions.Add(new(old.ProposalId,oldName,"CandidatePending","PendingReview",[],"AI 正規化方案未明確列出此原模組的合併／拆分承接對應；保留於畫面「候選待決」供工程師確認功能是否已承接或勾選恢復",nowUtc));
        }

        var seed=norm.Select(m=>new ProposedModuleInput(
            m.Name,
            m.InterfaceContract,
            FormatModuleResponsibilityMetadata(m.UniqueResponsibility,m.Dependencies,m.ModuleRole,m.SharedInterface,m.Replaceability,m.CoveredCapabilities),
            m.ReuseVerificationStatus,
            m.SplitRationale,
            m.Classification)).ToArray();
        var note=$"工程師於 {nowUtc:yyyy-MM-dd HH:mm} UTC 採納 AI 模組化正規化方案（原 {oldSelected.Length} 個模組 → 正規化 {seed.Length} 個；保留 {keptCount}、合併／承接 {mergedCount}、拆分 {splitCount}、未明確承接待決 {pendingCount}；不覆寫既有已確認版本）。";
        preparation.Edit(s,p,i,new PreparationEdit("apply-consolidation"){
            SeedModules=seed,
            ModuleDispositionUpdates=dispositions.ToArray(),
            OriginalAiModuleSnapshotUpdate=oldSelected.Select(x=>x.Responsibility).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            QualityGateDecisionNote=note
        });
        s.Query("UPDATE reviews.review_case SET wizard_step=3,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0]);
        Event(s,p,i,"DesignConsolidationAdopted",Contract.Hash(seed.Select(x=>x.Responsibility).ToArray()));
        s.Commit();
        return Preparation(p,i);
    }

    private AiAnalysisRequest BuildDesignAiRequest(IDataSession s,Guid p,Guid i,bool persistContext)
    {
        var draft=design.Read(s,p,i);
        var prep=preparation.Read(s,p,i);
        var inputs=new List<AiInputReference>();

        var superseded=draft.Artifacts.Where(x=>x.PreviousArtifactId is not null).Select(x=>x.PreviousArtifactId!.Value).ToHashSet();
        var activeArtifacts=draft.Artifacts.Where(x=>!superseded.Contains(x.ArtifactId)).ToArray();

        var req=activeArtifacts.LastOrDefault(a=>a.Kind=="Requirement" && a.Location.ObjectKey.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))
            ?? draft.Artifacts.LastOrDefault(a=>a.Kind=="Requirement" && a.Location.ObjectKey.EndsWith(".txt",StringComparison.OrdinalIgnoreCase));
        if(req is not null)
            inputs.Add(new(new(p),req.ArtifactId,AiInputKind.Requirement,req.Location,req.Digest,"text/plain","ReadSuccess"));

        // Include ONLY active (non-superseded) human attachments honestly (raster images -> Image/NeedsHuman; SVG -> Image/svg+xml/NeedsHuman; PDF/DOCX -> DocumentText; text -> DocumentText/ReadSuccess).
        foreach(var a in activeArtifacts.Where(x=>x.Kind!="AiOutput" && x.ArtifactId!=req?.ArtifactId))
        {
            var ext=Path.GetExtension(a.Location.ObjectKey).ToLowerInvariant();
            var docInfo=prep.Documents.FirstOrDefault(d=>d.Id==a.ArtifactId);
            if(ext is ".png" or ".jpg" or ".jpeg" or ".svg")
            {
                var media=ext switch{".png"=>"image/png",".svg"=>"image/svg+xml",_=>"image/jpeg"};
                inputs.Add(new(new(p),a.ArtifactId,AiInputKind.Image,a.Location,a.Digest,media,"NeedsHuman"));
            }
            else if(ext is ".pdf" or ".docx")
            {
                var media=ext==".pdf"?"application/pdf":"application/vnd.openxmlformats-officedocument.wordprocessingml.document";
                var status=docInfo?.Status=="ReadSuccess"?"ReadSuccess":"NeedsHuman";
                inputs.Add(new(new(p),a.ArtifactId,AiInputKind.DocumentText,a.Location,a.Digest,media,status));
            }
            else if(ext is ".txt" or ".md" or ".mmd")
            {
                inputs.Add(new(new(p),a.ArtifactId,AiInputKind.DocumentText,a.Location,a.Digest,"text/plain","ReadSuccess"));
            }
        }

        // Deterministic canonical context snapshot (ONLY depends on Answers + HumanNotes + Extracted PDF/DOCX text + Authorized CatalogCoverage).
        // Editing Step 3 DesignText or selecting modules does NOT mutate this digest -> accurate staleness detection!
        var priorAiQuestions=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),RealDesignAiAuthor)
            .Select(r=>JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(r[0]!,r[1]!)))
            .Where(rep=>rep?.DesignBlueprint?.ClarifyingQuestions is {Length:>0})
            .SelectMany(rep=>rep!.DesignBlueprint!.ClarifyingQuestions)
            .GroupBy(q=>"ai:"+q.Id,StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g=>g.Key,g=>g.First().Question,StringComparer.OrdinalIgnoreCase);

        var answeredQa=prep.Answers
            .OrderBy(kv=>kv.Key,StringComparer.Ordinal)
            .Select(kv=>new{
                key=kv.Key,
                question=priorAiQuestions.TryGetValue(kv.Key,out var qText)?qText:kv.Key,
                answer=kv.Value
            }).ToArray();

        var catalogCaps=s.Query("SELECT p.name,c.name,c.version,c.contract_digest FROM catalog.capability c JOIN catalog.project p ON p.id=c.project_id ORDER BY p.name,c.name LIMIT 100")
            .Select(r=>new{project=r[0],name=r[1],version=r[2],contractDigest=r[3]}).ToArray();
        var ctxObj=new{
            schemaVersion="ai-design-context/1.1",
            answers=prep.Answers.OrderBy(kv=>kv.Key,StringComparer.Ordinal).ToDictionary(kv=>kv.Key,kv=>kv.Value),
            answeredQuestions=answeredQa,
            documents=prep.Documents.Where(d=>!d.IsSystemGenerated).OrderBy(d=>d.Id).Select(d=>new{
                id=d.Id,fileName=d.FileName,version=d.Version,digest=d.Digest,status=d.Status,
                extractedText=d.Text.Length>20000?d.Text[..20000]:d.Text,
                humanSummary=d.HumanSummary,unrecognized=d.Unrecognized
            }).ToArray(),
            authorizedCatalogCapabilities=catalogCaps,
            catalogCoverageNote="僅包含目前登入者具權限之 AI-SQG 已登錄目錄前 100 項；未列出之 CSIT/KM/企業 API 均屬未查證，嚴禁宣稱存在或可直接重用。"
        };
        var ctxBytes=JsonSerializer.SerializeToUtf8Bytes(ctxObj);
        var ctxDigest=Convert.ToHexStringLower(SHA256.HashData(ctxBytes));

        var existingCtx=s.Query("SELECT id::text,object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3 AND content_digest=$4 ORDER BY id DESC LIMIT 1",
            p.ToString(),i.ToString(),DesignAiContextAuthor,ctxDigest).FirstOrDefault();

        if(existingCtx is not null)
        {
            inputs.Add(new(new(p),Guid.Parse(existingCtx[0]!),AiInputKind.DocumentText,new("phase1-dev",existingCtx[1]!),existingCtx[2]!,"application/json","ReadSuccess"));
        }
        else if(persistContext)
        {
            var ctxKey=files.Put(p,i,Guid.NewGuid(),".json",ctxBytes);
            var ctxId=design.RecordAiAnalysis(s,p,i,DesignAiContextAuthor,ctxDigest,new("phase1-dev",ctxKey));
            inputs.Add(new(new(p),ctxId,AiInputKind.DocumentText,new("phase1-dev",ctxKey),ctxDigest,"application/json","ReadSuccess"));
        }
        else
        {
            // Read-only staleness check: synthesize deterministic non-matching ID from ctxDigest so stale AI reports are flagged IsCurrent=false.
            var synthId=new Guid(SHA256.HashData(ctxBytes).AsSpan(0,16));
            inputs.Add(new(new(p),synthId,AiInputKind.DocumentText,new("phase1-dev",$"{p:D}/{i:D}/context-{ctxDigest[..12]}.json"),ctxDigest,"application/json","ReadSuccess"));
        }

        if(!inputs.Any(x=>x.Kind==AiInputKind.Requirement))
            throw new InvalidOperationException("找不到受控需求文字附件，無法建立 AI 分析請求。");
        return new AiAnalysisRequest(i,new(p),AiAnalysisTask.Design,inputs);
    }

    private HashSet<string> ComputeRequirementVersionCompatibleDigests(IDataSession s,Guid p,Guid i,AiAnalysisRequest currentReq,PreparationState prep)
    {
        var validDigests=new HashSet<string>(StringComparer.OrdinalIgnoreCase){currentReq.InputDigest};
        // Lifecycle separation: Version A = active requirement text + active non-superseded human attachments + document human summaries.
        // Answering business questions (Version C) NEVER invalidates an AI analysis (Version B) whose Version A inputs are bit-for-bit identical!
        var baseNonContextInputs=currentReq.Inputs
            .Where(x=>!(x.Kind==AiInputKind.DocumentText && string.Equals(x.MediaType,"application/json",StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        var curDocSignature=JsonSerializer.Serialize(
            prep.Documents.Where(d=>!d.IsSystemGenerated).OrderBy(d=>d.Id).Select(d=>new{
                id=d.Id,digest=d.Digest,status=d.Status,
                humanSummary=d.HumanSummary ?? "",
                unrecognized=d.Unrecognized
            }).ToArray());

        var ctxRows=s.Query("SELECT id::text,object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",
            p.ToString(),i.ToString(),DesignAiContextAuthor);
        foreach(var cr in ctxRows)
        {
            try
            {
                var rawBytes=files.Read(cr[1]!,cr[2]!);
                using var jdoc=JsonDocument.Parse(rawBytes);
                if(!jdoc.RootElement.TryGetProperty("documents",out var docsEl) || docsEl.ValueKind!=JsonValueKind.Array)
                    continue;
                var savedDocs=new List<object>();
                foreach(var dEl in docsEl.EnumerateArray())
                {
                    var dId=dEl.TryGetProperty("id",out var idP) && Guid.TryParse(idP.GetString(),out var g) ? g : Guid.Empty;
                    var dDig=dEl.TryGetProperty("digest",out var digP) ? digP.GetString() ?? "" : "";
                    var dStat=dEl.TryGetProperty("status",out var stP) ? stP.GetString() ?? "" : "";
                    var dSum=dEl.TryGetProperty("humanSummary",out var hsP) ? hsP.GetString() ?? "" : "";
                    var dUnr=dEl.TryGetProperty("unrecognized",out var urP) && urP.ValueKind==JsonValueKind.Array
                        ? urP.EnumerateArray().Select(x=>x.GetString() ?? "").ToArray()
                        : Array.Empty<string>();
                    savedDocs.Add(new{id=dId,digest=dDig,status=dStat,humanSummary=dSum,unrecognized=dUnr});
                }
                var savedSig=JsonSerializer.Serialize(savedDocs);
                if(!string.Equals(savedSig,curDocSignature,StringComparison.Ordinal))
                    continue;

                var ctxRef=new AiInputReference(new(p),Guid.Parse(cr[0]!),AiInputKind.DocumentText,new("phase1-dev",cr[1]!),cr[2]!,"application/json","ReadSuccess");
                var candidateReq=new AiAnalysisRequest(i,new(p),AiAnalysisTask.Design,[..baseNonContextInputs,ctxRef]);
                validDigests.Add(candidateReq.InputDigest);
            }
            catch
            {
                // Ignore malformed historical context rows
            }
        }
        return validDigests;
    }

    private AiAnalysisSnapshot? ReadAiDesignAnalysisInSession(IDataSession s,Guid p,Guid i)
    {
        var currentReq=BuildDesignAiRequest(s,p,i,persistContext:false);
        var prep=preparation.Read(s,p,i);
        var validDigests=ComputeRequirementVersionCompatibleDigests(s,p,i,currentReq,prep);
        var baseContentDigests=currentReq.Inputs
            .Where(x=>!(x.Kind==AiInputKind.DocumentText && string.Equals(x.MediaType,"application/json",StringComparison.OrdinalIgnoreCase)))
            .Select(x=>x.ContentDigest)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var curDocContentSig=JsonSerializer.Serialize(
            prep.Documents.Where(d=>!d.IsSystemGenerated).OrderBy(d=>d.Digest,StringComparer.OrdinalIgnoreCase).Select(d=>new{
                digest=d.Digest,status=d.Status,
                humanSummary=d.HumanSummary ?? "",
                unrecognized=d.Unrecognized
            }).ToArray());
        var compatibleCtxDigests=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var cr in s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),DesignAiContextAuthor))
        {
            try
            {
                using var jdoc=JsonDocument.Parse(files.Read(cr[0]!,cr[1]!));
                if(!jdoc.RootElement.TryGetProperty("documents",out var docsEl) || docsEl.ValueKind!=JsonValueKind.Array) continue;
                var savedDocs=new List<(string digest,string status,string humanSummary,string[] unrecognized)>();
                foreach(var dEl in docsEl.EnumerateArray())
                {
                    var dDig=dEl.TryGetProperty("digest",out var digP) ? digP.GetString() ?? "" : "";
                    var dStat=dEl.TryGetProperty("status",out var stP) ? stP.GetString() ?? "" : "";
                    var dSum=dEl.TryGetProperty("humanSummary",out var hsP) ? hsP.GetString() ?? "" : "";
                    var dUnr=dEl.TryGetProperty("unrecognized",out var urP) && urP.ValueKind==JsonValueKind.Array
                        ? urP.EnumerateArray().Select(x=>x.GetString() ?? "").ToArray()
                        : Array.Empty<string>();
                    savedDocs.Add((dDig,dStat,dSum,dUnr));
                }
                var savedSig=JsonSerializer.Serialize(savedDocs.OrderBy(x=>x.digest,StringComparer.OrdinalIgnoreCase).Select(x=>new{x.digest,x.status,x.humanSummary,x.unrecognized}).ToArray());
                if(string.Equals(savedSig,curDocContentSig,StringComparison.Ordinal))
                    compatibleCtxDigests.Add(cr[1]!);
            }
            catch { }
        }
        var rows=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),RealDesignAiAuthor);
        if(rows.Count==0)return null;
        return rows.Select(r=>{
            var key=r[0]!;var dig=r[1]!;
            var rep=JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(key,dig))!;
            var isCur=validDigests.Contains(rep.InputDigest);
            if(!isCur && baseContentDigests.Length>0 && rep.InputDigests is {Length:>0})
            {
                // Post-seal revision preserves identical requirement/attachment bytes even when sealing cloned artifact row IDs.
                // Remains strictly Fail-Closed if ANY requirement byte, attachment digest, or human document summary changes!
                var repSet=rep.InputDigests.ToHashSet(StringComparer.OrdinalIgnoreCase);
                if(baseContentDigests.All(d=>repSet.Contains(d))
                   && repSet.Overlaps(compatibleCtxDigests)
                   && repSet.Count == baseContentDigests.Length + 1)
                {
                    isCur=true;
                }
            }
            return new AiAnalysisSnapshot(rep,key,dig,isCur);
        }).OrderByDescending(x=>x.Report.CapturedAt).First();
    }

    public AiAnalysisSnapshot? ReadAiDesignAnalysis(Guid p,Guid i)
    {
        using var s=sessions.Open(authorization.Require(actor,WorkspaceAction.Read));Case(s,p,i);
        return ReadAiDesignAnalysisInSession(s,p,i);
    }

    public void EnsureDocumentsRead(Guid p,Guid i)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        using var s=sessions.Open(actor.Subject);
        Lock(s,p);
        var c=Case(s,p,i);
        if(c[1] is not("Draft" or "ChangesRequested")) return;
        var state=preparation.Read(s,p,i);
        if(!state.ReadCompleted)
        {
            preparation.Edit(s,p,i,new("read"));
            s.Commit();
        }
    }

    public async Task<AiAnalysisSnapshot> RunAiDesignAnalysisAsync(Guid p,Guid i,CancellationToken ct,bool applyToDraft=true,bool stayOnStep2=false,PreparationEdit? pendingAnswers=null)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        if(!ai.Availability.Available || !ai.Availability.IsRealModel)
            throw new InvalidOperationException("DGX AI 服務無法連線：尚未啟用本機 DGX 模型服務；未套用固定範本，請確認設定後重試，或手動選擇「僅使用本機草稿繼續」。");

        AiAnalysisRequest request;
        using(var s=sessions.Open(actor.Subject))
        {
            Lock(s,p);
            var c=Case(s,p,i);
            if(c[1] is not("Draft" or "ChangesRequested"))throw new StaleVersionException("案件目前不可更新設計分析。");
            if(!preparation.Read(s,p,i).ReadCompleted)
                preparation.Edit(s,p,i,new("read"));
            if(pendingAnswers is not null && (pendingAnswers.Answers?.Count>0 || pendingAnswers.DocumentNotes?.Count>0))
                preparation.Edit(s,p,i,pendingAnswers with{Action="answers"});
            request=BuildDesignAiRequest(s,p,i,persistContext:true);
            s.Commit();
        }

        var result=await ai.AnalyzeAsync(request,ct);
        if(result.Status!=AdapterStatus.Completed || result.Artifacts.Length!=1 || result.InputDigest!=request.InputDigest)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Message)
                ? "DGX AI 分析失敗：未取得完整結果，系統未改用固定範本，請重試。"
                : result.Message);

        var artifact=result.Artifacts[0];
        var report=JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(artifact.Location.ObjectKey,artifact.Digest))
            ?? throw new InvalidOperationException("DGX AI 輸出格式不完整：分析結果無法驗證。");
        if(report.DesignBlueprint?.ContractFindings.Any(f=>string.Equals(f.Category,"AnalysisTimeBudgetExceeded",StringComparison.OrdinalIgnoreCase))==true)
            throw new InvalidOperationException("DGX AI 分析未完整完成：系統已保留前次有效完整分析，未覆寫設計或將部分結果冒充完整設計。");

        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        using(var s=sessions.Open(actor.Subject))
        {
            Lock(s,p);var c=Case(s,p,i);
            if(c[1] is not("Draft" or "ChangesRequested"))throw new StaleVersionException("分析期間案件狀態已變更。");
            design.RecordAiAnalysis(s,p,i,RealDesignAiAuthor,artifact.Digest,artifact.Location);
            Event(s,p,i,"RealAiDesignAnalysisCompleted",artifact.Digest);
            if(applyToDraft)
            {
                ApplyAiReportToPreparation(s,p,i,report,artifact.Location.ObjectKey);
                var currentStep=int.Parse(c[3]!);
                var nextStep=stayOnStep2 ? 2 : (currentStep<3?3:currentStep);
                s.Query("UPDATE reviews.review_case SET wizard_step=$3::int,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0],nextStep.ToString());
                Event(s,p,i,"WizardStepSaved",Contract.Hash(nextStep.ToString()));
            }
            s.Commit();
        }
        return new AiAnalysisSnapshot(report,artifact.Location.ObjectKey,artifact.Digest,true);
    }

    private void ApplyAiReportToPreparation(IDataSession s,Guid p,Guid i,AiAnalysisReport report,string artifactKey,string? overrideDraftText=null)
    {
        var bp=report.DesignBlueprint;
        var seedModules=bp?.SuggestedModules is {Length:>0}
            ? bp.SuggestedModules.Select(m=>new ProposedModuleInput(
                m.Name,
                m.InterfaceContract,
                FormatModuleResponsibilityMetadata(m.Responsibility,m.Dependencies,m.ModuleRole,m.SharedInterface,m.Replaceability,m.CoveredCapabilities),
                m.ReuseAssessment,
                m.SplitRationale,
                m.Classification)).ToArray()
            : BuildFallbackModulesFromObservations(report);

        var curPrep=preparation.Read(s,p,i);
        var curDraft=design.Read(s,p,i);
        var confirmedForApply=curPrep.Answers
            .Where(kv=>!string.IsNullOrWhiteSpace(kv.Value) && !IsUncertainAnswer(kv.Value))
            .Select(kv=>(kv.Key, curPrep.QuestionCatalog.TryGetValue(kv.Key,out var qm)?qm.QuestionText:kv.Key, kv.Value))
            .ToArray();
        var remediatedBp=bp is not null
            ? DesignContractConsistencyValidator.RemediateTechnicalDesign(bp,curDraft.Text,confirmedForApply)
            : null;
        var qUpdates=new Dictionary<string,SavedQuestionMetadata>(StringComparer.Ordinal);
        var activeQIds=new List<string>();
        if(remediatedBp?.ClarifyingQuestions is {Length:>0})
        {
            foreach(var q in remediatedBp.ClarifyingQuestions)
            {
                var qKey="ai:"+q.Id;
                var impact=q.BlocksConfirmation
                    ? "關鍵業務決策，確認前將影響核心實作與封存判定"
                    : "一般業務確認項，不影響核心架構但建議於開發前對齊";
                qUpdates[qKey]=new SavedQuestionMetadata(q.Question,q.WhyNeeded,q.SourceReference,report.ModelVersion,q.AiSuggestedOption,impact);
                activeQIds.Add(qKey);
            }
        }

        var hasRasterDoc=curPrep.Documents.Any(d=>!d.IsSystemGenerated && Path.GetExtension(d.FileName).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg");
        var hasVisual=(bp?.Flowchart.HasVisualInput ?? false)
            || (hasRasterDoc && (bp?.Flowchart.Nodes.Length > 0 || bp?.Flowchart.ExecutionSequence.Length > 0));

        var draftText=overrideDraftText ?? BuildEditableDesignDraft(report,curPrep,curDraft.Text);
        preparation.Edit(s,p,i,new PreparationEdit("apply-ai-draft",DesignText:draftText){
            SeedModules=seedModules,
            AiProvider=report.Provider,
            AiModelVersion=report.ModelVersion,
            AiInputDigest=report.InputDigest,
            AiArtifactKey=artifactKey,
            AiAnalysisCurrent=true,
            HasVisualFlowchart=hasVisual,
            FlowchartVisualStatus=hasVisual ? (string.IsNullOrWhiteSpace(bp?.Flowchart.VisualStatus) ? "Analyzed" : bp!.Flowchart.VisualStatus) : (bp?.Flowchart.VisualStatus ?? "NotApplicable"),
            QuestionCatalogUpdates=qUpdates,
            ActiveAiQuestionIdsUpdate=activeQIds.ToArray()
        });
    }

    private static string FormatModuleResponsibilityMetadata(string resp,string deps,string role,string sharedIf,string replaceability,string[] coveredCaps)
    {
        var parts=new List<string>{resp};
        if(!string.IsNullOrWhiteSpace(role)) parts.Add($"角色：{role}");
        if(!string.IsNullOrWhiteSpace(sharedIf)) parts.Add($"共用介面：{sharedIf}");
        parts.Add($"相依關係：{deps}");
        if(!string.IsNullOrWhiteSpace(replaceability)) parts.Add($"可替換性：{replaceability}");
        if(coveredCaps.Length>0) parts.Add($"承接能力：{string.Join("、",coveredCaps)}");
        return string.Join("｜",parts);
    }

    private static ProposedModuleInput[] BuildFallbackModulesFromObservations(AiAnalysisReport report)
    {
        var items=report.Observations.Take(4).Select(o=>new ProposedModuleInput(
            o.Topic,
            o.Improvement,
            o.Conclusion,
            "僅依目前授權目錄比對，未驗證既有 CSIT/KM API 可直接重用。",
            "依 DGX AI 分析主題建立初期邊界，請工程師於步驟 3 編修或增減。",
            "Internal")).ToArray();
        return items.Length>0 ? items : [new ProposedModuleInput("核心功能模組","依需求定義輸入輸出","依 DGX AI 分析結果建立","待人工評估","保持單一職責","Internal")];
    }

    public static string BuildEditableDesignDraft(AiAnalysisReport report,PreparationState? prep=null,string? requirementText=null)=>
        DesignMaturityGateEvaluator.BuildEditableDesignDraft(report,prep?.DesignScope,prep?.Answers,requirementText);

    private static string BuildLegacyShortDraft(AiAnalysisReport report)
    {
        var sb=new StringBuilder();
        var bp=report.DesignBlueprint;
        if(bp is not null)
        {
            if(!string.IsNullOrWhiteSpace(bp.SystemArchitectureAndDataFlow))
                sb.AppendLine(bp.SystemArchitectureAndDataFlow.Trim());
            if(!string.IsNullOrWhiteSpace(bp.ReuseAndModularityAssessment))
            {
                sb.AppendLine();
                sb.AppendLine("【架構與邊界補充】" + bp.ReuseAndModularityAssessment.Trim());
            }
        }
        return sb.ToString().Trim();
    }

    public PreparationState RebuildAiDraft(Guid p,Guid i,long expected)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        using var s=sessions.Open(actor.Subject);
        var c=Mutable(s,p,i,expected);
        var aiRows=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),RealDesignAiAuthor);
        var latest=aiRows.Select(r=>{
            var key=r[0]!;var dig=r[1]!;
            return (Key:key,Report:JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(key,dig))!);
        }).OrderByDescending(x=>x.Report.CapturedAt).FirstOrDefault();
        if(latest.Report is null)
            throw new ArgumentException("此案件尚未有可重組的 DGX AI 分析結果，請先於步驟 2 執行 DGX AI 分析。");

        var prevPrep=preparation.Read(s,p,i);
        var prevText=(prevPrep.DesignText ?? "").Trim();
        var legacyShort=BuildLegacyShortDraft(latest.Report);
        var rebuilt=BuildEditableDesignDraft(latest.Report,prevPrep);
        const string manualMarker="## 附錄：先前人工編修保留內容";
        string? mergedOverride=null;
        if(!string.IsNullOrWhiteSpace(prevText)
            && !string.Equals(prevText,legacyShort,StringComparison.Ordinal)
            && !string.Equals(prevText,rebuilt.Trim(),StringComparison.Ordinal)
            && !prevText.StartsWith("DGX AI（",StringComparison.Ordinal)
            && !prevText.Contains(manualMarker,StringComparison.Ordinal))
        {
            var combined=rebuilt.TrimEnd()+"\n\n"+manualMarker+"\n"+prevText;
            mergedOverride=combined.Length>48000 ? combined[..48000] : combined;
        }

        ApplyAiReportToPreparation(s,p,i,latest.Report,latest.Key,mergedOverride);
        s.Query("UPDATE reviews.review_case SET wizard_step=3,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0]);
        Event(s,p,i,"DesignDraftRebuiltFromAi",Contract.Hash(latest.Report.InputDigest));
        s.Commit();
        return Preparation(p,i);
    }

    private PreparationEdit EnrichAnswerSyncEdit(IDataSession s,Guid p,Guid i,PreparationEdit edit,PreparationState prevPrep)
    {
        var aiSnap=ReadAiDesignAnalysisInSession(s,p,i);
        if(aiSnap is not {IsCurrent:true, Report.DesignBlueprint: not null}) return edit;

        var mergedAns=new Dictionary<string,string>(prevPrep.Answers,StringComparer.Ordinal);
        foreach(var kv in edit.Answers ?? [])
        {
            if(!string.IsNullOrWhiteSpace(kv.Value)) mergedAns[kv.Key]=kv.Value.Trim();
            else mergedAns.Remove(kv.Key);
        }
        var catalog=ResolveQuestionCatalog(s,p,i,prevPrep);
        var confirmedTuples=mergedAns
            .Where(kv=>!string.IsNullOrWhiteSpace(kv.Value) && !IsUncertainAnswer(kv.Value))
            .Select(kv=>(kv.Key, catalog.TryGetValue(kv.Key,out var qm)?qm.QuestionText:kv.Key, kv.Value))
            .ToArray();
        var rawDraft=design.Read(s,p,i);
        var remediatedBp=DesignContractConsistencyValidator.RemediateTechnicalDesign(aiSnap.Report.DesignBlueprint!,rawDraft.Text,confirmedTuples);

        var qUpdates=new Dictionary<string,SavedQuestionMetadata>(catalog,StringComparer.Ordinal);
        var activeQIds=new List<string>();
        foreach(var q in remediatedBp.ClarifyingQuestions)
        {
            var qKey="ai:"+q.Id;
            var impact=q.BlocksConfirmation
                ? "關鍵業務決策，確認前將影響核心實作與封存判定"
                : "一般業務確認項，不影響核心架構但建議於開發前對齊";
            qUpdates[qKey]=new SavedQuestionMetadata(q.Question,q.WhyNeeded,q.SourceReference,aiSnap.Report.ModelVersion,q.AiSuggestedOption,impact);
            activeQIds.Add(qKey);
        }

        // Safely sync DesignText with newly confirmed answers while preserving manual engineer additions!
        string? syncedText=edit.DesignText;
        var answersChanged=!mergedAns.OrderBy(x=>x.Key).SequenceEqual(prevPrep.Answers.OrderBy(x=>x.Key));
        if(edit.Action=="answer-pending" || (edit.Action=="save" && answersChanged))
        {
            var prevPrepWithAns=prevPrep with{Answers=mergedAns};
            var prevBaselineDraft=BuildEditableDesignDraft(aiSnap.Report,prevPrep,rawDraft.Text).Trim();
            var nextDraft=BuildEditableDesignDraft(aiSnap.Report,prevPrepWithAns,rawDraft.Text).Trim();
            var curText=(string.IsNullOrWhiteSpace(edit.DesignText) ? prevPrep.DesignText : edit.DesignText).Trim();
            const string manualMarker="## 附錄：先前人工編修保留內容";
            if(string.IsNullOrWhiteSpace(curText) || string.Equals(curText,prevBaselineDraft,StringComparison.Ordinal))
            {
                syncedText=nextDraft;
            }
            else if(curText.Contains(manualMarker,StringComparison.Ordinal))
            {
                var markerIdx=curText.IndexOf(manualMarker,StringComparison.Ordinal);
                var preservedManual=curText[markerIdx..];
                var combined=nextDraft+"\n\n"+preservedManual;
                syncedText=combined.Length>48000 ? combined[..48000] : combined;
            }
            else if(edit.Action=="answer-pending")
            {
                // Preserve any manual engineer edit outside the previous auto-generated draft
                var combined=nextDraft+"\n\n"+manualMarker+"\n"+curText;
                syncedText=combined.Length>48000 ? combined[..48000] : combined;
            }
        }

        // Self-heal stale ProposalIds against current AiReport.DesignBlueprint (prevents historical module/port drift without re-running DGX!)
        Guid[]? reconciledPropIds=edit.ProposalIds;
        if(remediatedBp.SuggestedModules.Length>0 && (edit.ProposalIds is null || edit.ProposalIds.ToHashSet().SetEquals(prevPrep.ProposalIds)))
        {
            var curPropIds=edit.ProposalIds ?? prevPrep.ProposalIds;
            var expectedSeeds=remediatedBp.SuggestedModules.Select(m=>new ProposedModuleInput(
                m.Name,
                m.InterfaceContract,
                FormatModuleResponsibilityMetadata(m.Responsibility,m.Dependencies,m.ModuleRole,m.SharedInterface,m.Replaceability,m.CoveredCapabilities),
                m.ReuseAssessment,
                m.SplitRationale,
                m.Classification)).ToArray();
            var seedByName=expectedSeeds.ToDictionary(x=>x.Responsibility,StringComparer.OrdinalIgnoreCase);
            var dispById=prevPrep.ModuleDispositions.ToDictionary(x=>x.ProposalId);
            var bpDepBlob=string.Join(" ",expectedSeeds.Select(x=>$"{x.InterfaceContract} {x.ChangeReason}"));
            var hasDrift=false;
            var syncedIds=new List<Guid>();
            var seenNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var latestDraft=rawDraft;

            foreach(var pidCur in curPropIds)
            {
                var mp=latestDraft.Proposals.FirstOrDefault(x=>x.ProposalId==pidCur);
                if(mp is null) continue;
                if(seedByName.TryGetValue(mp.Responsibility,out var latestSeed))
                {
                    if(!string.Equals(mp.InterfaceContract,latestSeed.InterfaceContract,StringComparison.Ordinal)
                        || !string.Equals(mp.ChangeReason,latestSeed.ChangeReason,StringComparison.Ordinal))
                    {
                        hasDrift=true;
                        var matchProp=latestDraft.Proposals.FirstOrDefault(x=>
                            string.Equals(x.Responsibility,latestSeed.Responsibility,StringComparison.Ordinal)
                            && string.Equals(x.InterfaceContract,latestSeed.InterfaceContract,StringComparison.Ordinal)
                            && string.Equals(x.ChangeReason,latestSeed.ChangeReason,StringComparison.Ordinal));
                        if(matchProp is null)
                        {
                            var beforeIds=latestDraft.Proposals.Select(x=>x.ProposalId).ToHashSet();
                            var cls=latestSeed.Classification=="SharedCandidate"?"SharedCandidate":"Internal";
                            design.AddProposal(s,p,i,latestSeed.Responsibility,latestSeed.InterfaceContract,latestSeed.ChangeReason,latestSeed.ReusePotential,latestSeed.NoSplitRationale,cls);
                            latestDraft=design.Read(s,p,i);
                            matchProp=latestDraft.Proposals.FirstOrDefault(x=>!beforeIds.Contains(x.ProposalId))
                                ?? latestDraft.Proposals.Last(x=>string.Equals(x.Responsibility,latestSeed.Responsibility,StringComparison.Ordinal));
                        }
                        if(seenNames.Add(matchProp.Responsibility)) syncedIds.Add(matchProp.ProposalId);
                    }
                    else
                    {
                        if(seenNames.Add(mp.Responsibility)) syncedIds.Add(mp.ProposalId);
                    }
                }
                else
                {
                    // Drop ONLY stale auto-rescued DependencyRequired modules whose interface is NO LONGER referenced by latest blueprint!
                    var isStaleRescued=dispById.TryGetValue(pidCur,out var md) && string.Equals(md.Action,"DependencyRequired",StringComparison.Ordinal);
                    if(isStaleRescued)
                    {
                        var sharedIfMatch=System.Text.RegularExpressions.Regex.Match($"{mp.InterfaceContract} {mp.ChangeReason}",@"共用介面：\s*(I[A-Z][A-Za-z0-9_]{2,})");
                        var stillUsed=bpDepBlob.Contains(mp.Responsibility,StringComparison.OrdinalIgnoreCase)
                            || (sharedIfMatch.Success && bpDepBlob.Contains(sharedIfMatch.Groups[1].Value,StringComparison.OrdinalIgnoreCase));
                        if(!stillUsed) { hasDrift=true; continue; }
                    }
                    if(seenNames.Add(mp.Responsibility)) syncedIds.Add(mp.ProposalId);
                }
            }
            if(hasDrift && syncedIds.Count>0)
            {
                reconciledPropIds=syncedIds.ToArray();
            }
        }

        return edit with{
            DesignText=syncedText,
            ProposalIds=reconciledPropIds,
            QuestionCatalogUpdates=qUpdates,
            ActiveAiQuestionIdsUpdate=activeQIds.ToArray()
        };
    }

    private static bool HasStep3EditChanges(PreparationState before, PreparationEdit edit)
    {
        var curText = (before.DesignText ?? "").Replace("\r\n", "\n").Trim();
        var newText = edit.DesignText is null ? curText : edit.DesignText.Replace("\r\n", "\n").Trim();
        if (!string.Equals(curText, newText, StringComparison.Ordinal)) return true;

        if (edit.ProposalIds is not null)
        {
            var curIds = before.ProposalIds.ToHashSet();
            var newIds = edit.ProposalIds.ToHashSet();
            if (!curIds.SetEquals(newIds)) return true;
        }

        if (edit.Answers is { Count: > 0 })
        {
            foreach (var kv in edit.Answers)
            {
                var nv = (kv.Value ?? "").Trim();
                before.Answers.TryGetValue(kv.Key, out var ov);
                ov = (ov ?? "").Trim();
                if (!string.Equals(ov, nv, StringComparison.Ordinal)) return true;
            }
        }

        if (edit.DocumentNotes is { Count: > 0 })
        {
            var docMap = before.Documents.ToDictionary(d => d.Id.ToString(), d => d.HumanSummary ?? "", StringComparer.OrdinalIgnoreCase);
            foreach (var kv in edit.DocumentNotes)
            {
                var nv = (kv.Value ?? "").Trim();
                docMap.TryGetValue(kv.Key, out var ov);
                ov = (ov ?? "").Trim();
                if (!string.Equals(ov, nv, StringComparison.Ordinal)) return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(edit.DesignScope) &&
            !string.Equals(before.DesignScope, edit.DesignScope, StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    public async Task<(PreparationState State,int TargetStep,string? Notice)> SaveStep3AndAdvanceAsync(Guid p,Guid i,long expected,PreparationEdit edit,CancellationToken ct)
    {
        // Step 1: Verify concurrency & persist ONLY when Step 3 actually has unsaved changes (0 redundant RowVersion bumps!)
        // Multi-user concurrency protection is strictly enforced: any modification by another actor MUST throw StaleVersionException.
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        long effectiveExpected=expected;
        bool needPersist;
        PreparationState savedState;
        using(var s=sessions.Open(actor.Subject))
        {
            var c=Case(s,p,i);
            if(c[1] is not ("Draft" or "ChangesRequested")) throw new StaleVersionException();
            var currentRv=long.Parse(c[2]!);
            var currentStep=int.Parse(c[3]!);
            var beforePrep=preparation.Read(s,p,i);
            needPersist=HasStep3EditChanges(beforePrep,edit);
            if(currentRv!=expected)
            {
                // Strictly verify whether another actor modified the case -> genuine multi-user conflict MUST throw!
                var lastAudit=s.Query("SELECT actor_subject_id FROM governance.audit_log WHERE project_id=$1::uuid AND target_id=$2::uuid ORDER BY recorded_at DESC LIMIT 1",p.ToString(),i.ToString());
                var lastActor=lastAudit.Count>0 ? lastAudit[0][0] : null;
                var sameActor=string.Equals(lastActor,actor.Subject,StringComparison.Ordinal);
                var designTextDiff=!string.IsNullOrWhiteSpace(edit.DesignText) &&
                    !string.Equals(edit.DesignText.Replace("\r\n","\n").Trim(),(beforePrep.DesignText ?? "").Replace("\r\n","\n").Trim(),StringComparison.Ordinal);
                if(sameActor && currentStep>=4 && !designTextDiff)
                {
                    var alreadyAdv=beforePrep with{Step=currentStep,Next=WizardNext(currentStep,c[1]!),QuestionCatalog=ResolveQuestionCatalog(s,p,i,beforePrep)};
                    return (alreadyAdv,currentStep,"已進入步驟 4（偵測到重複提交，已沿用最新有效設計，未重複執行分析或品質檢查）。");
                }
                if(!sameActor || currentStep!=3 || designTextDiff)
                    throw new StaleVersionException();
                // Same actor re-submitting Step 3 after an in-page save/Quality Gate without conflicting edits -> sync latest RowVersion cleanly!
                effectiveExpected=currentRv;
            }
            savedState=beforePrep with{Step=currentStep,Next=WizardNext(currentStep,c[1]!),QuestionCatalog=ResolveQuestionCatalog(s,p,i,beforePrep)};
        }

        // Also check if existing ProposalIds drifted from current AiReport (e.g. stale pre-fix proposal UUIDs) -> self-heal once cleanly!
        if(!needPersist)
        {
            var curAiCheck=ReadAiDesignAnalysis(p,i);
            if(curAiCheck is {IsCurrent:true, Report.DesignBlueprint.SuggestedModules.Length: > 0})
            {
                var curDraftCheck=Read(p,i).Draft;
                var curSeedMap=curAiCheck.Report.DesignBlueprint!.SuggestedModules.ToDictionary(m=>m.Name,StringComparer.OrdinalIgnoreCase);
                var dispCheck=savedState.ModuleDispositions.ToDictionary(x=>x.ProposalId);
                foreach(var pidChk in savedState.ProposalIds)
                {
                    var mp=curDraftCheck.Proposals.FirstOrDefault(x=>x.ProposalId==pidChk);
                    if(mp is null) continue;
                    if(curSeedMap.TryGetValue(mp.Responsibility,out var sm) && !string.Equals(mp.InterfaceContract,sm.InterfaceContract,StringComparison.Ordinal))
                    { needPersist=true; break; }
                    if(!curSeedMap.ContainsKey(mp.Responsibility) && dispCheck.TryGetValue(pidChk,out var dRec) && dRec.Action=="DependencyRequired")
                    { needPersist=true; break; }
                }
            }
        }

        if(needPersist)
        {
            savedState=PrepareStep(p,i,effectiveExpected,edit with{Step=3});
            savedState=Preparation(p,i);
        }

        // Step 2: Check unresolved blocking business questions (using remediated blueprint + semantic answer convergence)
        var aiSnap=ReadAiDesignAnalysis(p,i);
        if(aiSnap is {IsCurrent:true, Report.DesignBlueprint: not null})
        {
            var draftNow=Read(p,i).Draft;
            var concreteAnswers=savedState.Answers
                .Where(kv=>!string.IsNullOrWhiteSpace(kv.Value) && !IsUncertainAnswer(kv.Value))
                .Select(kv=>(kv.Key, savedState.QuestionCatalog.TryGetValue(kv.Key,out var qm)?qm.QuestionText:kv.Key, kv.Value))
                .ToArray();
            var remBp=DesignContractConsistencyValidator.RemediateTechnicalDesign(aiSnap.Report.DesignBlueprint!,draftNow.Text,concreteAnswers);
            var openBlockingBizQs=remBp.ClarifyingQuestions
                .Where(q=>DesignContractConsistencyValidator.BlocksStepAdvanceForScope(q,savedState.DesignScope,remBp)
                    && (!savedState.Answers.TryGetValue("ai:"+q.Id,out var ans) || string.IsNullOrWhiteSpace(ans) || IsUncertainAnswer(ans))
                    && !concreteAnswers.Any(ca=>DesignContractConsistencyValidator.IsSemanticallyOverlapping(q.Question,q.SourceReference,$"{ca.Item2} {ca.Value}",ca.Key)))
                .ToArray();
            if(openBlockingBizQs.Length>0)
                return (savedState,3,$"尚有 {openBlockingBizQs.Length} 項本版核心必要業務問題待確認（{string.Join("；",openBlockingBizQs.Select(q=>q.Question).Take(2))}），因其直接影響核心邏輯實作，請先於下方確認方向後再按「下一步」。");
            var s3ActiveNamesForEx=draftNow.Proposals.Where(m=>savedState.ProposalIds.Contains(m.ProposalId)).Select(m=>m.Responsibility.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var s3BizExPaths=DesignContractConsistencyValidator.EvaluateExceptionPathResolutions(remBp,s3ActiveNamesForEx,concreteAnswers,savedState.DesignScope,savedState.Answers)
                .Where(ex=>ex.BlocksProgression && ex.StatusCode=="CoreBusinessPending")
                .ToArray();
            if(s3BizExPaths.Length>0)
                return (savedState,3,$"尚有 {s3BizExPaths.Length} 項流程圖異常缺口涉及核心業務問題待確認（{string.Join("；",s3BizExPaths.Select(x=>x.OriginalGap).Take(2))}），請先於下方確認方向後再按「下一步」。");
        }

        // Step 2.5: Ensure any deterministic technical contract remediation (CapabilityMappings, missing device control/export ops,
        //           result dimensions, state recovery, and stale proposal alignment) is ACTUALLY PERSISTED into the active design snapshot
        //           before running or reusing Quality Gate (0 full DGX design re-runs!).
        var preRemediated=TryPersistTechnicalRemediationPass(p,i,out var preRemSummary);
        if(preRemediated)
            savedState=Preparation(p,i);

        // Step 3: Check existing Quality Gate snapshot — REUSE if still current (0 duplicate DGX calls!)
        var existingQg=ReadDesignQualityGate(p,i);
        if(existingQg is {IsCurrent:true})
        {
            if(existingQg.Report.QualityGate?.Verdict is "PASS" or "REVIEW_REQUIRED")
            {
                var latestCase=Read(p,i);
                var advanced=PrepareStep(p,i,latestCase.RowVersion,new PreparationEdit("navigate",Step:4));
                return (advanced,4,null);
            }
            if(string.Equals(existingQg.Report.QualityGate?.Verdict,"NEEDS_REVISION",StringComparison.OrdinalIgnoreCase))
            {
                // Bounded 1-pass auto technical remediation ONLY if blockers are purely technical (not unresolved core business conflicts)
                // AND persisting remediation actually changes the snapshot!
                var hasBizConflict=existingQg.Report.QualityGate!.AnswerConsistencyFindings.Any(a=>a.FindingType is "OffTopic" or "Conflict" or "VersionConflict" or "Contradiction");
                if(!hasBizConflict && !preRemediated && TryPersistTechnicalRemediationPass(p,i,out var postRemSummary))
                {
                    savedState=Preparation(p,i);
                    preRemediated=true;
                    preRemSummary=postRemSummary;
                    // Fall through to Step 4/5 to re-run Quality Gate ONCE on the newly persisted snapshot!
                }
                else
                {
                    var topReasons=string.Join("；",existingQg.Report.QualityGate!.BlockingReasons.Take(2));
                    return (savedState,3,$"開發設計完整性檢查發現必須修正的問題（已完成技術補正核對，不重複空轉）：{(string.IsNullOrWhiteSpace(topReasons) ? "請檢視下方阻擋項目" : topReasons)}。");
                }
            }
        }

        // Step 4: Fail-Closed checks before auto-running Quality Gate
        if(!DesignMaturityGateEvaluator.IsExplicitScope(savedState.DesignScope))
            return (savedState,3,"請先確認本版開發範圍（可點擊上方「採用 AI 建議」一鍵套用），系統將於按下一步時自動執行開發設計完整性檢查。");

        if(!ai.Availability.Available || !ai.Availability.IsRealModel)
            return (savedState,3,"目前 DGX AI 離線且無符合目前設計的有效完整性檢查報告；依 Fail-Closed 原則無法略過檢查。");

        // Step 5: Auto-run required Quality Gate ONCE on the persisted, reconciled design snapshot
        var newQg=await RunDesignQualityGateAsync(p,i,ct,savedState.DesignScope);
        if(string.Equals(newQg.Report.QualityGate?.Verdict,"NEEDS_REVISION",StringComparison.OrdinalIgnoreCase))
        {
            // Bounded at most 1 automatic technical remediation + re-verification pass (NEVER infinite loop, NEVER forced PASS!)
            var hasBizConflict=newQg.Report.QualityGate!.AnswerConsistencyFindings.Any(a=>a.FindingType is "OffTopic" or "Conflict" or "VersionConflict" or "Contradiction");
            if(!hasBizConflict && !preRemediated && TryPersistTechnicalRemediationPass(p,i,out var retryRemSummary))
            {
                preRemediated=true;
                preRemSummary=retryRemSummary;
                newQg=await RunDesignQualityGateAsync(p,i,ct,savedState.DesignScope);
            }
        }

        if(string.Equals(newQg.Report.QualityGate?.Verdict,"NEEDS_REVISION",StringComparison.OrdinalIgnoreCase))
        {
            var topReasons=string.Join("；",newQg.Report.QualityGate!.BlockingReasons.Take(2));
            return (Preparation(p,i),3,$"已完成開發設計完整性檢查（自動技術補正已達上限 1 次，仍有實質阻擋項目未解）：{(string.IsNullOrWhiteSpace(topReasons) ? "請檢視下方阻擋項目" : topReasons)}。");
        }

        if(newQg.Report.QualityGate?.Verdict is "PASS" or "REVIEW_REQUIRED")
        {
            var latestCase=Read(p,i);
            var advanced=PrepareStep(p,i,latestCase.RowVersion,new PreparationEdit("navigate",Step:4));
            var remNote=preRemediated && !string.IsNullOrWhiteSpace(preRemSummary) ? $"（已自動完成並保存技術契約補正：{preRemSummary}）" : "";
            var msg=newQg.Report.QualityGate?.Verdict=="PASS"
                ? $"開發設計完整性檢查已通過{remNote}，請確認設計並下載 AI-Ready 開發規格書。"
                : $"已完成開發設計完整性檢查{remNote}（存在可接受之待確認風險），請於步驟 4 檢視並勾選確認。";
            return (advanced,4,msg);
        }

        return (Preparation(p,i),3,"開發設計完整性檢查結果無效，已依 Fail-Closed 阻擋進入封存。");
    }

    private bool TryPersistTechnicalRemediationPass(Guid p,Guid i,out string summary)
    {
        summary="";
        authorization.Require(actor,WorkspaceAction.AuthorDraft);
        using var s=sessions.Open(actor.Subject);
        Lock(s,p);
        var c=Case(s,p,i);
        if(c[1] is not ("Draft" or "ChangesRequested")) return false;
        var aiSnap=ReadAiDesignAnalysisInSession(s,p,i);
        if(aiSnap is not {IsCurrent:true, Report.DesignBlueprint: not null}) return false;

        var curPrep=preparation.Read(s,p,i);
        var curDraft=design.Read(s,p,i);
        var catalog=ResolveQuestionCatalog(s,p,i,curPrep);
        var concreteAnswers=curPrep.Answers
            .Where(kv=>!string.IsNullOrWhiteSpace(kv.Value) && !IsUncertainAnswer(kv.Value))
            .Select(kv=>(kv.Key, catalog.TryGetValue(kv.Key,out var qm)?qm.QuestionText:kv.Key, kv.Value))
            .ToArray();

        var origBp=aiSnap.Report.DesignBlueprint!;
        var remBp=DesignContractConsistencyValidator.RemediateTechnicalDesign(origBp,curDraft.Text,concreteAnswers);
        var origJson=JsonSerializer.Serialize(origBp);
        var remJson=JsonSerializer.Serialize(remBp);
        var bpChanged=!string.Equals(origJson,remJson,StringComparison.Ordinal);

        // Also check if ProposalIds drifted from current remediated SuggestedModules
        var propSyncEdit=EnrichAnswerSyncEdit(s,p,i,new PreparationEdit("answer-pending",ProposalIds:curPrep.ProposalIds),curPrep);
        var propChanged=propSyncEdit.ProposalIds is {Length:>0} && !propSyncEdit.ProposalIds.ToHashSet().SetEquals(curPrep.ProposalIds);
        if(!bpChanged && !propChanged) return false;

        var nextCapAt=DateTimeOffset.UtcNow > aiSnap.Report.CapturedAt ? DateTimeOffset.UtcNow : aiSnap.Report.CapturedAt.AddSeconds(1);
        var updatedReport=bpChanged ? aiSnap.Report with{DesignBlueprint=remBp, CapturedAt=nextCapAt} : aiSnap.Report;
        var newArtifactKey=aiSnap.ArtifactKey;
        var changes=new List<string>();
        if(bpChanged)
        {
            var bytes=JsonSerializer.SerializeToUtf8Bytes(updatedReport);
            var dig=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            var artId=Guid.NewGuid();
            newArtifactKey=files.Put(p,i,artId,".json",bytes);
            design.RecordAiAnalysis(s,p,i,RealDesignAiAuthor,dig,new ArtifactLocation("phase1-dev",newArtifactKey));
            Event(s,p,i,"TechnicalRemediationPersisted",dig);
            changes.Add("更新技術契約與功能承接映射");
        }
        if(propChanged) changes.Add("對齊最新採納模組與共用介面");

        // Rebuild DesignText cleanly from the persisted remediated report while preserving any manual engineer edits!
        var prevBaselineDraft=BuildEditableDesignDraft(aiSnap.Report,curPrep,curDraft.Text).Trim();
        var nextDraft=BuildEditableDesignDraft(updatedReport,curPrep,curDraft.Text).Trim();
        var curText=(curPrep.DesignText ?? "").Trim();
        const string manualMarker="## 附錄：先前人工編修保留內容";
        string finalDesignText=curText;
        if(string.IsNullOrWhiteSpace(curText) || string.Equals(curText,prevBaselineDraft,StringComparison.Ordinal))
            finalDesignText=nextDraft;
        else if(curText.Contains(manualMarker,StringComparison.Ordinal))
        {
            var markerIdx=curText.IndexOf(manualMarker,StringComparison.Ordinal);
            var combined=nextDraft+"\n\n"+curText[markerIdx..];
            finalDesignText=combined.Length>48000 ? combined[..48000] : combined;
        }
        else
            finalDesignText=nextDraft;

        preparation.Edit(s,p,i,new PreparationEdit("answer-pending",DesignText:finalDesignText,ProposalIds:propSyncEdit.ProposalIds){
            AiArtifactKey=newArtifactKey,
            QuestionCatalogUpdates=propSyncEdit.QuestionCatalogUpdates,
            ActiveAiQuestionIdsUpdate=propSyncEdit.ActiveAiQuestionIdsUpdate
        });
        s.Query("UPDATE reviews.review_case SET row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0]);
        s.Commit();
        summary=string.Join("、",changes);
        return true;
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
    public PreparationState Preparation(Guid p,Guid i){using var s=sessions.Open(authorization.Require(actor,WorkspaceAction.Read));var c=Case(s,p,i);var prep=preparation.Read(s,p,i);return prep with{Step=int.Parse(c[3]!),Next=WizardNext(int.Parse(c[3]!),c[1]!),QuestionCatalog=ResolveQuestionCatalog(s,p,i,prep)};}

    public PreparationState PrepareStep(Guid p,Guid i,long expected,PreparationEdit edit){
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);var c=Mutable(s,p,i,expected);
        var beforePrep=preparation.Read(s,p,i);
        if(edit.Action=="answers" && edit.QuestionCatalogUpdates is null)
            edit=edit with{QuestionCatalogUpdates=ResolveQuestionCatalog(s,p,i,beforePrep)};
        if(edit.Action is "answer-pending" or "save")
            edit=EnrichAnswerSyncEdit(s,p,i,edit,beforePrep);
        if(edit.Action!="navigate")preparation.Edit(s,p,i,edit);
        var state=preparation.Read(s,p,i);var step=edit.Step??(edit.Action switch{"read" or "answers"=>2,"draft" or "save" or "answer-pending" or "replace-proposal" or "apply-ai-draft"=>3,"confirm"=>4,_=>int.Parse(c[3]!)});
        if(step is <1 or >4 || step>=3 && state.DesignText.Length==0 || step==4 && !state.ReadCompleted)throw new ArgumentException("Complete the prior input/draft before this step.");
        s.Query("UPDATE reviews.review_case SET wizard_step=$3::int,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0],step.ToString());Event(s,p,i,"WizardStepSaved",Contract.Hash(step.ToString()));s.Commit();return state with{Step=step,Next=WizardNext(step,c[1]!)};
    }

    public async Task<PreparationState> PrepareStepAsync(Guid p,Guid i,long expected,PreparationEdit edit,CancellationToken ct)
    {
        if(edit.Action=="draft" && !edit.AllowLocalFallback && ai.Availability.Available && ai.Availability.IsRealModel)
        {
            authorization.Require(actor,WorkspaceAction.AuthorDraft);
            bool needAi;
            AiAnalysisSnapshot? existingCurrent=null;
            using(var s=sessions.Open(actor.Subject))
            {
                var c=Mutable(s,p,i,expected);
                if(!preparation.Read(s,p,i).ReadCompleted)
                    preparation.Edit(s,p,i,new("read"));
                if(edit.Answers?.Count>0 || edit.DocumentNotes?.Count>0)
                    preparation.Edit(s,p,i,edit with{Action="answers",QuestionCatalogUpdates=ResolveQuestionCatalog(s,p,i,preparation.Read(s,p,i))});

                var reqDigest=BuildDesignAiRequest(s,p,i,persistContext:true).InputDigest;
                var aiRows=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),RealDesignAiAuthor);
                var latest=aiRows.Select(r=>{
                    var key=r[0]!;var dig=r[1]!;
                    var rep=JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(key,dig))!;
                    return new AiAnalysisSnapshot(rep,key,dig,rep.InputDigest==reqDigest);
                }).OrderByDescending(x=>x.Report.CapturedAt).FirstOrDefault();

                if(latest is not null && latest.IsCurrent)
                {
                    existingCurrent=latest;
                    needAi=false;
                    var curState=preparation.Read(s,p,i);
                    if(string.IsNullOrWhiteSpace(curState.DesignText) || curState.ProposalIds.Length==0 || !curState.AiAnalysisCurrent)
                        ApplyAiReportToPreparation(s,p,i,latest.Report,latest.ArtifactKey);
                    s.Query("UPDATE reviews.review_case SET wizard_step=3,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0]);
                    Event(s,p,i,"WizardStepSaved",Contract.Hash("3"));
                }
                else
                {
                    needAi=true;
                }
                s.Commit();
            }

            if(needAi)
                await RunAiDesignAnalysisAsync(p,i,ct,applyToDraft:true);

            return Preparation(p,i);
        }

        return PrepareStep(p,i,expected,edit);
    }

    private static string WizardNext(int step,string state)=>step switch{
        1=>"\u63cf\u8ff0\u9700\u6c42\u8207\u4e0a\u50b3\u6d41\u7a0b\u5716\u6216\u6587\u4ef6\uff0c\u5132\u5b58\u5f8c\u524d\u5f80\u4e0b\u4e00\u6b65",
        2=>"\u88dc\u5145\u95dc\u9375\u8cc7\u8a0a\u4e26\u57f7\u884c DGX AI \u6d41\u7a0b\u5716\u8207\u67b6\u69cb\u5206\u6790",
        3=>"\u6aa2\u8996\u4e26\u7de8\u4fee AI \u8a2d\u8a08\u8207\u6a21\u7d44\u5efa\u8b70\uff0c\u524d\u5f80\u7b2c 4 \u6b65\u78ba\u8a8d",
        _=>state=="EngineerConfirmed"?"\u4e0b\u8f09\u5df2\u78ba\u8a8d\u7684\u958b\u767c\u8a2d\u8a08\u6587\u4ef6\uff0c\u958b\u59cb\u958b\u767c":"\u78ba\u8a8d\u6b64\u7248\u8a2d\u8a08\u8207\u5f85\u78ba\u8a8d\u4e8b\u9805\uff1b\u958b\u767c\u524d\u7121\u9808\u7b49\u5f85\u7368\u7acb\u4eba\u5de5\u5be9\u6838"
    };
    private static bool IsUncertainAnswer(string value)=>!DesignContractConsistencyValidator.ClassifyBusinessAnswerStatus(value).IsBusinessResolved;
    public Guid ConfirmEngineering(Guid p,Guid i,long expected,bool acknowledged,bool acknowledgeReviewRisks=false){
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);var c=Mutable(s,p,i,expected);
        if(c[3]!="4")throw new ArgumentException("Open the design confirmation step first.");

        // Fail-closed: unconditionally enforce a matching, valid Quality Gate report before sealing,
        // regardless of whether DGX AI is currently online. If DGX is temporarily offline, an existing
        // valid PASS or acknowledged REVIEW_REQUIRED report matching the exact current input digest may be reused.
        var aiOnline=ai.Availability.Available && ai.Availability.IsRealModel;
        var currentGateDigest=BuildDesignQualityGateRequest(s,p,i,persistInput:false).InputDigest;
        var gateRows=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),QualityGateAuthor);
        var matchedGateEntry=gateRows
            .Select(r=>(Key:r[0]!,Report:JsonSerializer.Deserialize<AiAnalysisReport>(files.Read(r[0]!,r[1]!))!))
            .Where(x=>x.Report.InputDigest==currentGateDigest && x.Report.QualityGate is not null)
            .OrderByDescending(x=>x.Report.CapturedAt)
            .FirstOrDefault();
        var matchedGate=matchedGateEntry.Report;
        var matchedGateKey=matchedGateEntry.Key;

        var qg=matchedGate?.QualityGate;
        var eval=DesignQualityGatePolicy.EvaluateForSeal(
            aiOnline,
            matchedGate is not null && qg is not null,
            qg?.Verdict,
            qg?.VerdictSummary,
            qg?.BlockingReasons,
            acknowledgeReviewRisks);
        if(!eval.Allowed)
            throw eval.IsArgumentError ? new ArgumentException(eval.ErrorMessage) : new InvalidOperationException(eval.ErrorMessage);

        // Fail-Closed: unresolved critical business decisions or uncovered core capabilities MUST block formal sealing.
        var curPrepForSeal=preparation.Read(s,p,i);
        var curAiForSeal=ReadAiDesignAnalysisInSession(s,p,i);
        if(curAiForSeal is {IsCurrent:true, Report.DesignBlueprint: not null} && curPrepForSeal.AiAnalysisCurrent)
        {
            var sealDraft=design.Read(s,p,i);
            var sealCatalog=ResolveQuestionCatalog(s,p,i,curPrepForSeal);
            var sealConcreteAns=curPrepForSeal.Answers
                .Where(kv=>!string.IsNullOrWhiteSpace(kv.Value) && !IsUncertainAnswer(kv.Value))
                .Select(kv=>(kv.Key, sealCatalog.TryGetValue(kv.Key,out var qm)?qm.QuestionText:kv.Key, kv.Value))
                .ToArray();
            var sealBp=DesignContractConsistencyValidator.RemediateTechnicalDesign(curAiForSeal.Report.DesignBlueprint!,sealDraft.Text,sealConcreteAns);
            var blockingOpenQs=sealBp.ClarifyingQuestions
                .Where(q=>DesignContractConsistencyValidator.BlocksStepAdvanceForScope(q,curPrepForSeal.DesignScope,sealBp)
                    && (!curPrepForSeal.Answers.TryGetValue("ai:"+q.Id,out var ans) || string.IsNullOrWhiteSpace(ans) || IsUncertainAnswer(ans))
                    && !sealConcreteAns.Any(ca=>DesignContractConsistencyValidator.IsSemanticallyOverlapping(q.Question,q.SourceReference,$"{ca.Item2} {ca.Value}",ca.Key)))
                .Select(q=>q.Question)
                .ToArray();
            if(blockingOpenQs.Length>0)
                throw new ArgumentException($"尚有 {blockingOpenQs.Length} 項關鍵業務決策未確認（{string.Join("；",blockingOpenQs.Take(3))}）；AI 建議與「尚未確認」不得視為已定案，請先確認後再正式封存。");
            var activeModNames=sealDraft.Proposals
                .Where(m=>curPrepForSeal.ProposalIds.Contains(m.ProposalId))
                .Select(m=>m.Responsibility.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var uncoveredList=new List<string>();
            if(sealBp.RequiredCapabilities.Length>0)
            {
                foreach(var cap in sealBp.RequiredCapabilities)
                {
                    var ownerMods=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach(var sm in sealBp.SuggestedModules)
                        if(activeModNames.Contains(sm.Name.Trim()) && sm.CoveredCapabilities.Any(cid=>cid.Equals(cap.Id,StringComparison.OrdinalIgnoreCase) || cid.Equals(cap.Name,StringComparison.OrdinalIgnoreCase)))
                            ownerMods.Add(sm.Name.Trim());
                    foreach(var op in sealBp.OperationContracts)
                        if(activeModNames.Contains(op.OwnerModule.Trim()) && op.CapabilityIds.Any(cid=>cid.Equals(cap.Id,StringComparison.OrdinalIgnoreCase) || cid.Equals(cap.Name,StringComparison.OrdinalIgnoreCase)))
                            ownerMods.Add(op.OwnerModule.Trim());
                    foreach(var cm in sealBp.CapabilityMappings.Where(x=>x.CapabilityId.Equals(cap.Id,StringComparison.OrdinalIgnoreCase)))
                    {
                        if(!string.IsNullOrWhiteSpace(cm.PrimaryModule) && activeModNames.Contains(cm.PrimaryModule.Trim())) ownerMods.Add(cm.PrimaryModule.Trim());
                        foreach(var col in cm.CollaboratingModules) if(!string.IsNullOrWhiteSpace(col) && activeModNames.Contains(col.Trim())) ownerMods.Add(col.Trim());
                    }
                    var capOps=sealBp.OperationContracts.Where(op=>activeModNames.Contains(op.OwnerModule.Trim()) && op.CapabilityIds.Any(cid=>cid.Equals(cap.Id,StringComparison.OrdinalIgnoreCase) || cid.Equals(cap.Name,StringComparison.OrdinalIgnoreCase))).ToArray();
                    var subItems=AiReadySpecBuilder.ExtractCompositeToolSubItems(cap);
                    var ownerDetails=sealBp.SuggestedModules.Where(sm=>ownerMods.Contains(sm.Name.Trim())).Select(sm=>$"{sm.Name} {sm.Responsibility} {sm.InterfaceContract} {sm.ExternalTechnology}");
                    var haystack=string.Join(" ",ownerMods.Concat(ownerDetails).Concat(capOps.Select(o=>$"{o.OwnerModule} {o.Name} {o.SourceEvidence}")));
                    var missingSub=subItems.Length>=2 ? subItems.Where(si=>!DesignContractConsistencyValidator.MatchesExternalToolSubItem(haystack,si)).ToArray() : Array.Empty<string>();
                    if(ownerMods.Count==0 || (sealBp.OperationContracts.Length>0 && capOps.Length==0) || missingSub.Length>0)
                        uncoveredList.Add($"{cap.Id} {cap.Name}");
                }
            }
            var uncoveredCaps=uncoveredList.ToArray();
            if(uncoveredCaps.Length>0)
                throw new ArgumentException($"尚有 {uncoveredCaps.Length} 項必要功能未由目前採納之有效模組承接（{string.Join("、",uncoveredCaps.Take(4))}），依規定不得靜默遺漏或封存。");
            var blockingExPaths=DesignContractConsistencyValidator.EvaluateExceptionPathResolutions(sealBp,activeModNames,sealConcreteAns,curPrepForSeal.DesignScope,curPrepForSeal.Answers)
                .Where(ex=>ex.BlocksProgression)
                .ToArray();
            if(blockingExPaths.Length>0)
                throw new ArgumentException($"尚有 {blockingExPaths.Length} 項流程圖異常與缺漏尚未完成閉環處理（{string.Join("；",blockingExPaths.Select(x=>$"{x.Id} {x.OriginalGap} [{x.StatusLabel}]").Take(3))}），請回步驟 3 完成處理後再正式封存。");
        }

        string? gateAckNote=null;
        if(eval.RequiresRiskAcknowledgement)
        {
            var offlineSuffix=aiOnline ? "" : "（封存時 DGX 暫時離線，已驗證並沿用符合當前輸入之有效報告）";
            gateAckNote=$"工程師於 {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC 明確確認並接受 REVIEW_REQUIRED 風險項目（非公司獨立品質核准）{offlineSuffix}。";
        }
        else if(!aiOnline)
        {
            gateAckNote=$"封存時 DGX AI 暫時離線，系統已驗證並沿用完全符合當前輸入快照之有效 PASS 品質 Gate 報告（非跳過品質檢查）。";
        }

        preparation.Edit(s,p,i,new("ack-engineering",Confirm:acknowledged){QualityGateDecisionNote=gateAckNote,QualityGateVerdict=qg?.Verdict,QualityGateInputDigest=matchedGate?.InputDigest,QualityGateArtifactKey=matchedGateKey,QualityGateCurrent=matchedGate is not null});var state=preparation.Read(s,p,i);
        var version=design.Prepare(s,p,i,state.ProposalIds);var id=Guid.NewGuid();var basis=design.FreezeEngineer(s,p,i,version,id,state);
        s.Query("UPDATE reviews.review_case SET state='EngineerConfirmed',wizard_step=4,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0]);
        Event(s,p,i,"EngineerDesignConfirmed",basis.ConfirmationDigest);s.Commit();return id;
    }
    public void BeginDevelopment(Guid p,Guid i,long expected){
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);Lock(s,p);var c=Case(s,p,i);
        if(c[1]!="EngineerConfirmed" || long.Parse(c[2]!)!=expected)throw new StaleVersionException();
        s.Query("UPDATE reviews.review_case SET state='Developing',wizard_step=4,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0]);Event(s,p,i,"DevelopmentStarted",Contract.Hash(p.ToString(),i.ToString()));s.Commit();
    }
    public void StartNewDesignRevision(Guid p,Guid i,long expected){
        authorization.Require(actor,WorkspaceAction.AuthorDraft);using var s=sessions.Open(actor.Subject);Lock(s,p);var c=Case(s,p,i);
        if(c[1]!="EngineerConfirmed" || long.Parse(c[2]!)!=expected)throw new StaleVersionException();
        s.Query("UPDATE reviews.review_case SET state='ChangesRequested',wizard_step=1,row_version=row_version+1 WHERE project_id=$1::uuid AND id=$2::uuid",p.ToString(),c[0]);
        Event(s,p,i,"DesignNewRevisionStarted",Contract.Hash(p.ToString(),i.ToString(),expected.ToString()));s.Commit();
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
