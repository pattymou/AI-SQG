using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AI.SQG.SharedKernel;
using AI.SQG.Design.Domain;
using AI.SQG.Design.Contracts;
using AI.SQG.Adapters.Abstractions;
namespace AI.SQG.Design.Application;

public sealed class DesignPreparation(IDesignDrafts drafts,IArtifactStore store,IDocumentReader reader,ICurrentActor actor,IWorkspaceAuthorization access) : IDesignPreparation
{
    private const string Author="LOCAL-GUIDED/1.0（非AI）";
    private static string Fingerprint(IntakeDetails d)=>Contract.Hash(d.Text,string.Join('|',d.Artifacts.Where(a=>a.Kind!="AiOutput").OrderBy(a=>a.Location.ObjectKey,StringComparer.Ordinal).Select(a=>$"{a.Kind}:{a.Digest}:{a.Location.ObjectKey}")));
    private byte[] Content(Guid p,string key,string digest) {
        if(!key.StartsWith(p.ToString("D")+"/",StringComparison.Ordinal))throw new UnauthorizedAccessException();
        return store.Read(key,digest);
    }
    public PreparationState Read(IDataSession s,Guid p,Guid i)
    {
        var d=drafts.Read(s,p,i);var fingerprint=Fingerprint(d);
        var names=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var r in s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject='ATTACHMENT-METADATA/1.0'",p.ToString(),i.ToString())) {
            var meta=JsonSerializer.Deserialize<AttachmentName>(Content(p,r[0]!,r[1]!))!;var source=s.Query("SELECT object_key FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND id=$3::uuid",p.ToString(),i.ToString(),meta.Artifact.ToString());if(source.Count==1)names[source[0][0]!]=meta.Name;
        }
        var activeDocs=d.Artifacts.Where(a=>a.Kind!="AiOutput").ToArray();
        var saved=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),Author)
            .Select(r=>JsonSerializer.Deserialize<PreparationState>(Content(p,r[0]!,r[1]!))!).OrderByDescending(x=>x.RecordedAt).FirstOrDefault();
        if(saved is null || saved.InputDigest!=fingerprint) {
            var documents=activeDocs.Select(a=>{
                var isSys=IsSystemRequirementArtifact(a,names);
                var displayName=isSys
                    ? "系統需求文字版本"
                    : names.GetValueOrDefault(a.Location.ObjectKey,$"原檔名未留存（{a.Kind}-v{a.Version}{Path.GetExtension(a.Location.ObjectKey)}）");
                return new PreparationDocument(a.ArtifactId,displayName,a.Version,a.Digest,"Uploaded","",[],"尚未讀取","",null,null){IsSystemGenerated=isSys};
            }).ToArray();
            saved=new("gate1-preparation/1.0",fingerprint,DateTimeOffset.UtcNow,false,documents,saved?.Answers??[],[],"",[],"",false,null,false,1,""){
                QuestionCatalog=saved?.QuestionCatalog is {Count:>0} ? new Dictionary<string,SavedQuestionMetadata>(saved.QuestionCatalog,StringComparer.Ordinal) : []
            };
        } else {
            // Reconcile active ArtifactId/Version and system-generated classification even for pre-existing DEV records.
            var reconciled=saved.Documents.Select(doc=>{
                var live=activeDocs.FirstOrDefault(a=>a.ArtifactId==doc.Id) ?? activeDocs.FirstOrDefault(a=>a.Digest==doc.Digest);
                var isSys=live is not null
                    ? IsSystemRequirementArtifact(live,names)
                    : (doc.IsSystemGenerated || doc.FileName.StartsWith("原檔名未留存（Requirement-v",StringComparison.Ordinal));
                var displayName=isSys
                    ? "系統需求文字版本"
                    : (live is not null && names.TryGetValue(live.Location.ObjectKey,out var orig) ? orig : doc.FileName);
                return doc with{
                    Id=live?.ArtifactId ?? doc.Id,
                    Version=live?.Version ?? doc.Version,
                    FileName=displayName,
                    IsSystemGenerated=isSys
                };
            }).ToArray();
            saved=saved with{Documents=reconciled};
        }
        // Lazily auto-resolve legacy pure-technical CandidatePending dispositions (e.g. SharedKernel) on read without mutating DB history
        if(saved.ModuleDispositions is {Length:>0}) {
            var adoptedSetRead=saved.ProposalIds.ToHashSet();
            var adoptedTextRead=string.Join(" ",d.Proposals.Where(x=>adoptedSetRead.Contains(x.ProposalId)).Select(x=>$"{x.Responsibility} {x.InterfaceContract} {x.ChangeReason}"));
            var normalizedDisps=saved.ModuleDispositions.Select(md=>{
                if(md.Status=="CandidatePending" && !adoptedSetRead.Contains(md.ProposalId)) {
                    var pr=d.Proposals.FirstOrDefault(x=>x.ProposalId==md.ProposalId);
                    if(DesignContractConsistencyValidator.IsPureTechnicalArchitectureModule(md.ModuleName,pr?.InterfaceContract,pr?.ChangeReason) &&
                       !adoptedTextRead.Contains(md.ModuleName,StringComparison.OrdinalIgnoreCase)) {
                        return md with{
                            Status="Superseded",
                            Action="AutoResolvedTechnical",
                            Reason="屬純技術架構元件（如 SharedKernel／DTO／共用底層），目前採納之有效模組與介面契約已自足且無相依需求，由系統自動整併移除（歷史紀錄保留供稽核，無須一般工程師手動勾選）。"
                        };
                    }
                }
                return md;
            }).ToArray();
            saved=saved with{ModuleDispositions=normalizedDisps};
        }
        var (questions,pending,blockers,documentReady)=ComputeDerivedQuestionsAndPending(d,saved);
        var actualDigest=ProposalDigest(d,saved.ProposalIds);
        var complete=saved.ReadCompleted && documentReady && blockers.Length==0 && saved.ProposalIds.Length>0 && actualDigest==saved.ProposalDigest && saved.DesignText.Length>=30;
        var returned=s.Query("SELECT max(a.decided_at)::text FROM governance.approval a JOIN design.design_version v ON (v.project_id,v.id)=(a.project_id,a.design_version_id) WHERE v.project_id=$1::uuid AND v.intake_id=$2::uuid AND a.purpose='DesignBaseline' AND a.decision='ChangesRequested'",p.ToString(),i.ToString())[0][0];
        var confirmed=complete && saved.Confirmed && (returned is null || DateTimeOffset.Parse(returned)<saved.RecordedAt);
        var step=confirmed?4:saved.DesignText.Length>0?3:!saved.ReadCompleted?1:2;
        return saved with{Questions=questions,PendingItems=pending,ApprovalBlockers=blockers,Confirmed=confirmed,Ready=confirmed,Step=step,Next=step switch{1=>"描述需求並上傳流程圖或文件，儲存後進入下一步",2=>"補充關鍵資訊並執行 DGX AI 流程圖與架構分析",3=>saved.AiAnalysisCurrent?"檢視 DGX AI 流程圖判讀與模組建議，編修採納後前往確認":"編修設計草稿與模組分工（建議執行 DGX AI 取得流程圖與架構分析）",_=>"確認本版設計與待確認事項，下載開發設計文件開始開發"}};
    }
    public void Edit(IDataSession s,Guid p,Guid i,PreparationEdit edit)
    {
        access.Require(actor,WorkspaceAction.AuthorDraft);var state=Read(s,p,i);var d=drafts.Read(s,p,i);
        switch(edit.Action) {
            case "read":
                var docs=state.Documents.Select(doc=>{
                    var a=s.Query("SELECT object_key,content_digest,kind FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND id=$3::uuid",p.ToString(),i.ToString(),doc.Id.ToString()).Single();
                    if(a[1]!=doc.Digest)throw new InvalidOperationException("文件證據摘要不一致。");
                    var ext=Path.GetExtension(a[0]!).ToLowerInvariant();
                    var result=reader.Read(ext,Content(p,a[0]!,a[1]!));
                    var visualDoc=a[2] is "FlowDiagram" or "ArchitectureDiagram" or "UiSketch" && ext is ".pdf" or ".docx";
                    var unknown=visualDoc
                        ? result.Unrecognized.Append("PDF/DOCX 僅擷取文字層，未以視覺 AI 辨識流程箭頭與分支語意，不可假稱已完成視覺判讀。").ToArray()
                        : ext==".svg"
                            ? ["SVG 向量圖未經點陣視覺模型判讀，請改上傳 PNG/JPG 或補充文字說明，不可假稱已完成視覺判讀。"]
                            : ext is ".png" or ".jpg" or ".jpeg"
                                ? ["點陣圖片不經本機文字解析，將於步驟 2 送交 DGX Vision 模型判讀（AI 推論，需工程師核對）。"]
                                : result.Unrecognized;
                    return doc with{Status=visualDoc?"NeedsHuman":result.Status,Text=result.Text,Unrecognized=unknown,Tool=result.Tool,ToolVersion=result.Version};
                }).ToArray();
                state=state with{ReadCompleted=true,Documents=docs,Confirmed=false,ConfirmedBy=null,QualityGateCurrent=false};break;
            case "answers":
                var answers=new Dictionary<string,string>(state.Answers);
                foreach(var item in edit.Answers??[]) {
                    if(!IsValidAnswerKey(item.Key) || item.Value.Length>6000)throw new ArgumentException("補充回答格式不符。");
                    if(!string.IsNullOrWhiteSpace(item.Value))answers[item.Key]=item.Value.Trim();else answers.Remove(item.Key);
                }
                var mergedCatalog=MergeQuestionCatalog(state.QuestionCatalog,edit.QuestionCatalogUpdates);
                var reviewed=state.Documents.Select(doc=>edit.DocumentNotes?.TryGetValue(doc.Id.ToString(),out var note)==true && !string.IsNullOrWhiteSpace(note)
                    ?note.Length>6000?throw new ArgumentException("人工轉述最多6000字，說明實際內容與未辨識部分。") :doc with{HumanSummary=note.Trim(),ConfirmedBy=(edit.ReviewedDocuments is null || edit.ReviewedDocuments.Contains(doc.Id.ToString()))&&!IsUncertain(note)?actor.Subject:null}:doc).ToArray();
                var docsChanged=!reviewed.SequenceEqual(state.Documents);
                var answersChanged=!answers.OrderBy(x=>x.Key).SequenceEqual(state.Answers.OrderBy(x=>x.Key));
                var changed=docsChanged || answersChanged;
                // Lifecycle separation: answering business questions (Version C) NEVER invalidates original AI requirement/flowchart analysis (Version B);
                // only attachment/document changes (Version A) invalidate AiAnalysisCurrent.
                state=changed
                    ? state with{Answers=answers,Documents=reviewed,QuestionCatalog=mergedCatalog,Confirmed=false,ConfirmedBy=null,AiAnalysisCurrent=docsChanged?false:state.AiAnalysisCurrent,QualityGateCurrent=false}
                    : state with{Answers=answers,Documents=reviewed,QuestionCatalog=mergedCatalog};break;
            case "answer-pending":
                var pendingAnswers=new Dictionary<string,string>(state.Answers);
                foreach(var item in edit.Answers??[]) {
                    if(!IsValidAnswerKey(item.Key) || item.Value.Length>6000)throw new ArgumentException("補充回答格式不符。");
                    if(!string.IsNullOrWhiteSpace(item.Value))pendingAnswers[item.Key]=item.Value.Trim();else pendingAnswers.Remove(item.Key);
                }
                var pendingCatalog=MergeQuestionCatalog(state.QuestionCatalog,edit.QuestionCatalogUpdates);
                var pendingChanged=!pendingAnswers.OrderBy(x=>x.Key).SequenceEqual(state.Answers.OrderBy(x=>x.Key));
                var syncedDraftText=!string.IsNullOrWhiteSpace(edit.DesignText) && edit.DesignText.Length is >=30 and <=50000
                    ? edit.DesignText
                    : state.DesignText;
                var syncedActiveQs=edit.ActiveAiQuestionIdsUpdate ?? state.ActiveAiQuestionIds;
                var syncedPropIds=state.ProposalIds;
                var syncedPropDigest=state.ProposalDigest;
                var syncedDisps=state.ModuleDispositions;
                var propsChanged=false;
                if(edit.ProposalIds is {Length:>0} candPropIds
                    && candPropIds.Distinct().Count()==candPropIds.Length
                    && candPropIds.All(id=>d.Proposals.Any(x=>x.ProposalId==id))
                    && !candPropIds.ToHashSet().SetEquals(state.ProposalIds))
                {
                    var syncNow=DateTimeOffset.UtcNow;
                    var syncDispUpdates=new List<ModuleDispositionRecord>();
                    var nextPropSet=candPropIds.ToHashSet();
                    var nextPropNames=d.Proposals.Where(x=>nextPropSet.Contains(x.ProposalId)).Select(x=>x.Responsibility).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach(var nid in candPropIds.Where(id=>!state.ProposalIds.Contains(id))) {
                        var np=d.Proposals.FirstOrDefault(x=>x.ProposalId==nid);
                        if(np is not null)
                            syncDispUpdates.Add(new(np.ProposalId,np.Responsibility,"Adopted","AiSuggested",[],"依最新 AI 設計同步為有效模組版本",syncNow));
                    }
                    foreach(var oid in state.ProposalIds.Where(id=>!nextPropSet.Contains(id))) {
                        var op=d.Proposals.FirstOrDefault(x=>x.ProposalId==oid);
                        if(op is not null) {
                            var targets=nextPropNames.Contains(op.Responsibility) ? new[]{op.Responsibility} : Array.Empty<string>();
                            syncDispUpdates.Add(new(op.ProposalId,op.Responsibility,"Superseded","Replaced",targets,"由最新版設計模組取代或移除不再相依之歷史模組（保留歷史稽核）",syncNow));
                        }
                    }
                    syncedPropIds=candPropIds;
                    syncedPropDigest=ProposalDigest(d,candPropIds);
                    syncedDisps=syncDispUpdates.Count>0 ? MergeDispositions(state.ModuleDispositions,syncDispUpdates) : state.ModuleDispositions;
                    propsChanged=true;
                }
                var syncedAiKey=!string.IsNullOrWhiteSpace(edit.AiArtifactKey) ? edit.AiArtifactKey : state.AiArtifactKey;
                var aiKeyChanged=!string.Equals(syncedAiKey,state.AiArtifactKey,StringComparison.Ordinal);
                state=pendingChanged || syncedDraftText!=state.DesignText || propsChanged || aiKeyChanged
                    ? state with{Answers=pendingAnswers,QuestionCatalog=pendingCatalog,DesignText=syncedDraftText,ProposalIds=syncedPropIds,ProposalDigest=syncedPropDigest,ModuleDispositions=syncedDisps,ActiveAiQuestionIds=syncedActiveQs,AiArtifactKey=syncedAiKey,Confirmed=false,ConfirmedBy=null,QualityGateCurrent=false}
                    : state with{Answers=pendingAnswers,QuestionCatalog=pendingCatalog,ActiveAiQuestionIds=syncedActiveQs};break;
            case "apply-ai-draft":
                Contract.Text(d.Text);
                if(string.IsNullOrWhiteSpace(edit.DesignText) || edit.DesignText.Length is <30 or >50000)
                    throw new ArgumentException("AI 產出之設計草稿長度不符（需 30～50000 字）。");
                var seedList=edit.SeedModules??[];
                Guid[] aiIds;
                if(seedList.Length>0) {
                    var selectedList=new List<Guid>();
                    foreach(var m in seedList) {
                        var existing=d.Proposals.FirstOrDefault(x=>
                            string.Equals(x.Responsibility,m.Responsibility,StringComparison.Ordinal)
                            && string.Equals(x.InterfaceContract,m.InterfaceContract,StringComparison.Ordinal)
                            && string.Equals(x.ChangeReason,m.ChangeReason,StringComparison.Ordinal));
                        if(existing is not null) {
                            selectedList.Add(existing.ProposalId);
                        } else {
                            var preAddIds=d.Proposals.Select(x=>x.ProposalId).ToHashSet();
                            var cls=m.Classification=="SharedCandidate"?"SharedCandidate":"Internal";
                            drafts.AddProposal(s,p,i,m.Responsibility,m.InterfaceContract,m.ChangeReason,m.ReusePotential,m.NoSplitRationale,cls);
                            d=drafts.Read(s,p,i);
                            var added=d.Proposals.FirstOrDefault(x=>!preAddIds.Contains(x.ProposalId))
                                ?? d.Proposals.Last(x=>string.Equals(x.Responsibility,m.Responsibility,StringComparison.Ordinal));
                            selectedList.Add(added.ProposalId);
                        }
                    }
                    aiIds=selectedList.Distinct().ToArray();
                } else if(state.ProposalIds.Length>0) {
                    aiIds=state.ProposalIds;
                } else {
                    throw new ArgumentException("DGX AI 未回傳有效模組建議，請重試或手動新增模組。");
                }
                d=drafts.Read(s,p,i);
                var aiCatalog=MergeQuestionCatalog(state.QuestionCatalog,edit.QuestionCatalogUpdates);
                var nowUtc=DateTimeOffset.UtcNow;
                var (reconciledAiIds,aiDispUpdates)=ReconcileAdoptedAndPriorProposals(d,aiIds,state.ProposalIds,state.ModuleDispositions,[],"由本次 DGX AI 分析建議並採納",nowUtc,isFreshAiRun:seedList.Length>0);
                aiIds=reconciledAiIds;
                var aiMergedDisp=MergeDispositions(state.ModuleDispositions,aiDispUpdates);
                var aiOrigSnap=seedList.Length>0 ? seedList.Select(x=>x.Responsibility).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : state.OriginalAiModuleSnapshot;
                state=state with{
                    DesignText=edit.DesignText,
                    ProposalIds=aiIds,
                    ProposalDigest=ProposalDigest(d,aiIds),
                    Confirmed=false,
                    ConfirmedBy=null,
                    AiProvider=edit.AiProvider,
                    AiModelVersion=edit.AiModelVersion,
                    AiInputDigest=edit.AiInputDigest,
                    AiArtifactKey=edit.AiArtifactKey,
                    AiAnalysisCurrent=edit.AiAnalysisCurrent,
                    HasVisualFlowchart=edit.HasVisualFlowchart,
                    FlowchartVisualStatus=edit.FlowchartVisualStatus,
                    QuestionCatalog=aiCatalog,
                    QualityGateCurrent=false,
                    ModuleDispositions=aiMergedDisp,
                    OriginalAiModuleSnapshot=aiOrigSnap,
                    ActiveAiQuestionIds=edit.ActiveAiQuestionIdsUpdate ?? state.ActiveAiQuestionIds
                };break;
            case "record-quality-gate":
                state=state with{
                    QualityGateVerdict=edit.QualityGateVerdict,
                    QualityGateInputDigest=edit.QualityGateInputDigest,
                    QualityGateArtifactKey=edit.QualityGateArtifactKey,
                    QualityGateCurrent=edit.QualityGateCurrent,
                    QualityGateDecisionNote=string.IsNullOrWhiteSpace(edit.QualityGateDecisionNote)?state.QualityGateDecisionNote:edit.QualityGateDecisionNote
                };break;
            case "apply-consolidation":
                var normList=edit.SeedModules??[];
                if(normList.Length==0)throw new ArgumentException("沒有可套用的 AI 模組合併方案。");
                var normIds=new List<Guid>();
                foreach(var m in normList) {
                    var existing=d.Proposals.FirstOrDefault(x=>
                        string.Equals(x.Responsibility,m.Responsibility,StringComparison.Ordinal)
                        && string.Equals(x.InterfaceContract,m.InterfaceContract,StringComparison.Ordinal)
                        && string.Equals(x.ChangeReason,m.ChangeReason,StringComparison.Ordinal));
                    if(existing is not null) {
                        normIds.Add(existing.ProposalId);
                    } else {
                        var preConsIds=d.Proposals.Select(x=>x.ProposalId).ToHashSet();
                        var cls=m.Classification=="SharedCandidate"?"SharedCandidate":"Internal";
                        drafts.AddProposal(s,p,i,m.Responsibility,m.InterfaceContract,m.ChangeReason,m.ReusePotential,m.NoSplitRationale,cls);
                        d=drafts.Read(s,p,i);
                        var added=d.Proposals.FirstOrDefault(x=>!preConsIds.Contains(x.ProposalId))
                            ?? d.Proposals.Last(x=>string.Equals(x.Responsibility,m.Responsibility,StringComparison.Ordinal));
                        normIds.Add(added.ProposalId);
                    }
                }
                d=drafts.Read(s,p,i);
                var finalNormIds=normIds.Distinct().ToArray();
                var consNow=DateTimeOffset.UtcNow;
                var consDispUpdates=new List<ModuleDispositionRecord>();
                if(edit.ModuleDispositionUpdates is {Length:>0}) {
                    foreach(var upd in edit.ModuleDispositionUpdates) {
                        if(upd.Status=="Adopted" && !finalNormIds.Contains(upd.ProposalId)) {
                            var targetName=upd.TargetModuleNames.Length>0 ? upd.TargetModuleNames : [upd.ModuleName];
                            consDispUpdates.Add(upd with{Status="Superseded",Action="Replaced",TargetModuleNames=targetName,Reason=$"由本次正規化更新契約後之同名模組承接（{upd.Reason}）"});
                        } else {
                            consDispUpdates.Add(upd);
                        }
                    }
                }
                var (reconciledNormIds,reconciledConsDisps)=ReconcileAdoptedAndPriorProposals(d,finalNormIds,state.ProposalIds,state.ModuleDispositions,consDispUpdates,"採納 AI 模組化正規化方案納入本版有效模組",consNow,isFreshAiRun:false);
                finalNormIds=reconciledNormIds;
                var consMergedDisp=MergeDispositions(state.ModuleDispositions,reconciledConsDisps);
                var consOrigSnap=edit.OriginalAiModuleSnapshotUpdate is {Length:>0} ? edit.OriginalAiModuleSnapshotUpdate : (state.OriginalAiModuleSnapshot.Length>0 ? state.OriginalAiModuleSnapshot : d.Proposals.Where(x=>state.ProposalIds.Contains(x.ProposalId)).Select(x=>x.Responsibility).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                state=state with{
                    ProposalIds=finalNormIds,
                    ProposalDigest=ProposalDigest(d,finalNormIds),
                    Confirmed=false,
                    ConfirmedBy=null,
                    QualityGateCurrent=false,
                    QualityGateDecisionNote=edit.QualityGateDecisionNote ?? $"工程師已於 {DateTimeOffset.UtcNow:O} 採納 AI 模組化合併建議（共 {finalNormIds.Length} 個正規化模組）。",
                    ModuleDispositions=consMergedDisp,
                    OriginalAiModuleSnapshot=consOrigSnap
                };break;
            case "replace-proposal":
                if(edit.ReplaceProposalId is null || edit.ReplacementModule is null)
                    throw new ArgumentException("缺少要編修的模組資訊。");
                var rep=edit.ReplacementModule;
                var repCls=rep.Classification=="SharedCandidate"?"SharedCandidate":"Internal";
                var beforeIds=d.Proposals.Select(x=>x.ProposalId).ToHashSet();
                var oldProp=d.Proposals.FirstOrDefault(x=>x.ProposalId==edit.ReplaceProposalId.Value);
                drafts.AddProposal(s,p,i,rep.Responsibility,rep.InterfaceContract,rep.ChangeReason,rep.ReusePotential,rep.NoSplitRationale,repCls);
                d=drafts.Read(s,p,i);
                var createdId=d.Proposals.First(x=>!beforeIds.Contains(x.ProposalId)).ProposalId;
                var nextIds=state.ProposalIds.Where(id=>id!=edit.ReplaceProposalId.Value).Append(createdId).Distinct().ToArray();
                var repNow=DateTimeOffset.UtcNow;
                var repDisp=new List<ModuleDispositionRecord>{
                    new(createdId,rep.Responsibility,"Adopted","EngineerAdopted",[],"工程師手動編修建立新版模組",repNow)
                };
                if(oldProp is not null)
                    repDisp.Add(new(oldProp.ProposalId,oldProp.Responsibility,"Superseded","Replaced",[rep.Responsibility],"工程師手動編修替換為新版模組定義",repNow));
                state=state with{ProposalIds=nextIds,ProposalDigest=ProposalDigest(d,nextIds),Confirmed=false,ConfirmedBy=null,QualityGateCurrent=false,ModuleDispositions=MergeDispositions(state.ModuleDispositions,repDisp)};break;
            case "draft":
                // Explicit local non-AI fallback draft only (never claims AI analysis completed).
                if(edit.Answers?.Count>0 || edit.DocumentNotes?.Count>0){Edit(s,p,i,edit with{Action="answers"});state=Read(s,p,i);}
                Contract.Text(d.Text);
                if(state.DesignText.Length>0 && state.ProposalIds.Length>0)break;
                var context=Context(d.Text,state.Documents,state.Answers);var excerpt=context[..Math.Min(context.Length,400)];
                var isKm=Regex.IsMatch(context,"(?i)KM|知識|問答");var source=Answer(state,"data",context);var feature=Answer(state,"features",context);var integration=Answer(state,"integration",context);
                var prior=d.Proposals.Select(x=>x.ProposalId).ToHashSet();
                drafts.AddProposal(s,p,i,isKm?"知識文件接收與版本管理（本機初稿）":"本案輸入資料與驗證（本機初稿）",$"初稿假設：{source}；預計輸出為有來源版本的資料，實際格式與錯誤處理仍需確認。","依據目前提供或待確認的資料來源與更新方式："+source,"先留本案；沒有跨案相容性證據前不晉升共用。","相同來源的解析與驗證保持內聚，不為每個欄位另拆模組。","Internal");
                drafts.AddProposal(s,p,i,isKm?"授權知識查找與結果呈現（本機初稿）":"本案主要工作與結果呈現（本機初稿）",$"功能依據：{feature}；每個結果保留對應輸入與錯誤資訊。","依據需求與補充回答："+feature,"僅候選，不視為企業正式共用；需後續人工比較。","少量畫面提示、格式檢查放在所屬流程，不另建框架。","Internal");
                drafts.AddProposal(s,p,i,"外部互動與存取邊界（本機初稿）",$"整合依據：{integration}；介面版本、權限、錯誤復原須逐項確認。","依據整合與安全回答："+integration,"是否共用需以授權目錄證據判定；目前不假設可共用。","沒有外部整合時只保留內部邊界，不為假設供應商新增專案。","Internal");
                d=drafts.Read(s,p,i);var ids=d.Proposals.Where(x=>!prior.Contains(x.ProposalId)).Select(x=>x.ProposalId).ToArray();
                var coverage=s.Query("SELECT p.name,c.name,c.contract_digest FROM catalog.capability c JOIN catalog.project p ON p.id=c.project_id ORDER BY c.name LIMIT 101");
                var tokens=Regex.Matches(context,@"[A-Za-z][A-Za-z0-9_-]{1,}|[\p{IsCJKUnifiedIdeographs}]{2,6}").Select(x=>x.Value).Distinct().ToArray();
                var matches=coverage.Take(100).Where(r=>tokens.Any(t=>r[1]!.Contains(t,StringComparison.OrdinalIgnoreCase))).Select(r=>$"{r[0]}／{r[1]}／契約{r[2]}").ToArray();
                var narrative=$"# 本機規則整理草稿（未執行 DGX AI 分析）\n\n## 需求依據與完整性\n{excerpt}\n這是依已提供資料建立的初步假設，未經 DGX AI 流程圖與架構分析，不表示資訊齊全或設計已核准。\n\n## 建議業務流程與簡化\n依本次輸入{source}，一次提交資料，處理{feature}後顯示可追溯結果；不要在畫面間重複輸入已知資料。\n\n## 架構草案\n操作介面 → 本案工作核心 → 資料來源／授權邊界；部署與技術選型待人工確認。\n\n## 外部變動與維護風險\n{integration}\n檢查格式／版本、權限、逾時及復原；沒有證據的介面只列待確認，不當成既定事實。\n\n## 既有能力搜尋與覆蓋\n只比對目前登入授權可見且已登錄的前100項能力名稱；{(coverage.Count>100?"結果有截斷，":"")}不可宣稱公司沒有類似功能。\n{(matches.Length==0?"本次範圍零命中；未登錄、未授權與查詢不到的來源均未覆蓋。":string.Join('\n',matches))}\n\n## 待確認事項\n"+(state.ApprovalBlockers.Length==0?"目前沒有缺項提示；仍須工程師核對設計。":string.Join('\n',state.ApprovalBlockers.Select(x=>"- "+x)));
                state=state with{DesignText=narrative,ProposalIds=ids,ProposalDigest=ProposalDigest(d,ids),Confirmed=false,ConfirmedBy=null,AiAnalysisCurrent=false,QualityGateCurrent=false};break;
            case "save":
                if(state.ProposalIds.Length==0 && (edit.ProposalIds is null || edit.ProposalIds.Length==0))throw new ArgumentException("請先準備設計草案並選擇至少一個模組。");
                if(string.IsNullOrWhiteSpace(edit.DesignText) || edit.DesignText.Length is <30 or >50000)throw new ArgumentException("請保存30～50000字的設計依據。");
                var selected=edit.ProposalIds??state.ProposalIds;if(selected.Length==0 || selected.Distinct().Count()!=selected.Length || selected.Any(id=>!d.Proposals.Any(x=>x.ProposalId==id)))throw new ArgumentException("請選擇本案至少一份模組草案。");
                var nextDesignScope=state.DesignScope;
                var nextScopeBy=state.DesignScopeConfirmedBy;
                var nextScopeAt=state.DesignScopeConfirmedAt;
                var scopeChanged=false;
                if(!string.IsNullOrWhiteSpace(edit.DesignScope)) {
                    if(!DesignMaturityGateEvaluator.IsExplicitScope(edit.DesignScope))
                        throw new ArgumentException("無效的開發範圍選項，請明確選擇「CoreWithMockableExternals」或「FullLiveIntegrationRequired」。");
                    var normScope=DesignMaturityGateEvaluator.NormalizeScope(edit.DesignScope);
                    scopeChanged=!string.Equals(normScope,state.DesignScope,StringComparison.Ordinal);
                    nextDesignScope=normScope;
                    nextScopeBy=actor.Subject;
                    nextScopeAt=DateTimeOffset.UtcNow;
                }
                var designChanged=edit.DesignText!=state.DesignText || !selected.Order().SequenceEqual(state.ProposalIds.Order()) || scopeChanged;
                var saveNow=DateTimeOffset.UtcNow;
                // Deduplicate selected proposals by module Responsibility (keep latest proposal per module name so duplicate adapters never persist!)
                var saveDispUpdates=new List<ModuleDispositionRecord>();
                var dedupSelected=new List<Guid>();
                var seenSaveNames=new Dictionary<string,Guid>(StringComparer.OrdinalIgnoreCase);
                foreach(var sid in selected) {
                    var prop=d.Proposals.FirstOrDefault(x=>x.ProposalId==sid);
                    if(prop is null) continue;
                    if(seenSaveNames.TryGetValue(prop.Responsibility,out var olderId)) {
                        var olderProp=d.Proposals.FirstOrDefault(x=>x.ProposalId==olderId);
                        if(olderProp is not null)
                            saveDispUpdates.Add(new(olderProp.ProposalId,olderProp.Responsibility,"Superseded","Replaced",[prop.Responsibility],"同模組重複採納項目已自動收斂為最新版（保留歷史紀錄）",saveNow));
                        dedupSelected.Remove(olderId);
                    }
                    seenSaveNames[prop.Responsibility]=sid;
                    dedupSelected.Add(sid);
                }
                selected=dedupSelected.ToArray();
                var prevSet=state.ProposalIds.ToHashSet();
                var nextSet=selected.ToHashSet();
                foreach(var addedId in selected.Where(id=>!prevSet.Contains(id))) {
                    var prop=d.Proposals.FirstOrDefault(x=>x.ProposalId==addedId);
                    if(prop is not null)
                        saveDispUpdates.Add(new(prop.ProposalId,prop.Responsibility,"Adopted","EngineerAdopted",[],"工程師於步驟 3 手動勾選採納納入本版設計",saveNow));
                }
                foreach(var removedId in state.ProposalIds.Where(id=>!nextSet.Contains(id))) {
                    var prop=d.Proposals.FirstOrDefault(x=>x.ProposalId==removedId);
                    if(prop is not null)
                        saveDispUpdates.Add(new(prop.ProposalId,prop.Responsibility,"Rejected","EngineerRejected",[],"工程師於步驟 3 明確取消勾選，不納入本版設計",saveNow));
                }
                var saveMergedDisp=saveDispUpdates.Count>0 ? MergeDispositions(state.ModuleDispositions,saveDispUpdates) : state.ModuleDispositions;
                var saveAnswers=new Dictionary<string,string>(state.Answers);
                var saveAnswersChanged=false;
                if(edit.Answers is {Count:>0}) {
                    foreach(var item in edit.Answers) {
                        if(!IsValidAnswerKey(item.Key) || item.Value.Length>6000)throw new ArgumentException("補充回答格式不符。");
                        if(!string.IsNullOrWhiteSpace(item.Value)) saveAnswers[item.Key]=item.Value.Trim();
                    }
                    saveAnswersChanged=!saveAnswers.OrderBy(x=>x.Key).SequenceEqual(state.Answers.OrderBy(x=>x.Key));
                }
                var saveCatalog=MergeQuestionCatalog(state.QuestionCatalog,edit.QuestionCatalogUpdates);
                var saveActiveQs=edit.ActiveAiQuestionIdsUpdate ?? state.ActiveAiQuestionIds;
                state=state with{Answers=saveAnswers,QuestionCatalog=saveCatalog,ActiveAiQuestionIds=saveActiveQs,DesignText=edit.DesignText,ProposalIds=selected,ProposalDigest=ProposalDigest(d,selected),Confirmed=false,ConfirmedBy=null,QualityGateCurrent=(designChanged || saveAnswersChanged)?false:state.QualityGateCurrent,ModuleDispositions=saveMergedDisp,DesignScope=nextDesignScope,DesignScopeConfirmedBy=nextScopeBy,DesignScopeConfirmedAt=nextScopeAt};break;
            case "set-design-scope":
                if(!DesignMaturityGateEvaluator.IsExplicitScope(edit.DesignScope))
                    throw new ArgumentException("請明確選擇本版開發範圍：「僅限核心開發，外部系統使用 Mock」或「包含真實外部系統整合」。");
                var confirmedScope=DesignMaturityGateEvaluator.NormalizeScope(edit.DesignScope);
                var scopeDiff=!string.Equals(confirmedScope,state.DesignScope,StringComparison.Ordinal);
                state=state with{
                    DesignScope=confirmedScope,
                    DesignScopeConfirmedBy=actor.Subject,
                    DesignScopeConfirmedAt=DateTimeOffset.UtcNow,
                    Confirmed=false,
                    ConfirmedBy=null,
                    QualityGateCurrent=scopeDiff ? false : state.QualityGateCurrent
                };break;
            case "ack-engineering":
                if(!edit.Confirm || !state.ReadCompleted || state.DesignText.Length<30 || state.ProposalIds.Length==0 || ProposalDigest(d,state.ProposalIds)!=state.ProposalDigest)
                    throw new ArgumentException("請先讀取文件並保存設計與分工，再確認包含未驗證事項的開發規格。這不是公司品質核准。");
                var decisionNote=string.IsNullOrWhiteSpace(edit.QualityGateDecisionNote)?state.QualityGateDecisionNote:(string.IsNullOrWhiteSpace(state.QualityGateDecisionNote)?edit.QualityGateDecisionNote:state.QualityGateDecisionNote+"；"+edit.QualityGateDecisionNote);
                state=state with{EngineerAcknowledgedBy=actor.Subject,EngineerAcknowledgedAt=DateTimeOffset.UtcNow,Confirmed=false,ConfirmedBy=null,QualityGateDecisionNote=decisionNote,QualityGateVerdict=edit.QualityGateVerdict??state.QualityGateVerdict,QualityGateInputDigest=edit.QualityGateInputDigest??state.QualityGateInputDigest,QualityGateArtifactKey=edit.QualityGateArtifactKey??state.QualityGateArtifactKey,QualityGateCurrent=edit.QualityGateCurrent||state.QualityGateCurrent};break;
            case "confirm":
                if(state.ApprovalBlockers.Length>0)throw new ArgumentException("初步草案已可查看；正式送審前仍需處理："+string.Join('；',state.ApprovalBlockers));
                if(!edit.Confirm || state.Step!=3 || state.DesignText.Length<30 || state.ProposalIds.Length==0 || state.Questions.Length>0 || state.Documents.Any(x=>x.Status!="ReadSuccess"&&string.IsNullOrWhiteSpace(x.HumanSummary)) || ProposalDigest(d,state.ProposalIds)!=state.ProposalDigest)throw new ArgumentException("請完成文件確認、必要問題與設計草案後，明確確認此為待人工審核設計。");
                state=state with{Confirmed=true,ConfirmedBy=actor.Subject};break;
            default:throw new ArgumentException("未知的設計準備操作。");
        }
        var (recompQ,recompPending,recompBlockers,_)=ComputeDerivedQuestionsAndPending(d,state);
        Save(s,p,i,state with{Questions=recompQ,PendingItems=recompPending,ApprovalBlockers=recompBlockers,RecordedAt=DateTimeOffset.UtcNow});
    }
    public void RequireReady(IDataSession s,Guid p,Guid i,Guid[] proposals) {
        var state=Read(s,p,i);
        if(!state.Ready || !state.ProposalIds.Order().SequenceEqual(proposals.Order()))throw new ArgumentException(state.ApprovalBlockers.Length>0?"不能正式送審："+string.Join('；',state.ApprovalBlockers):"請確認本次設計及模組草案，再送獨立人工審核；初稿不是核准版本。");
    }
    private void Save(IDataSession s,Guid p,Guid i,PreparationState state) {
        var id=Guid.NewGuid();var bytes=JsonSerializer.SerializeToUtf8Bytes(state);var key=store.Put(p,i,id,".json",bytes);
        DesignDrafts.AddArtifact(s,new(new(p),id,i,1,ArtifactKind.AiOutput,ArtifactOrigin.Imported,Author,Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),new("phase1-dev",key)));
        s.Query("SELECT governance.record_dev_event($1::uuid,'DesignPreparationSaved',$2::uuid,$3)",p.ToString(),i.ToString(),Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
    }
    private static ModuleDispositionRecord[] MergeDispositions(ModuleDispositionRecord[] existing,IEnumerable<ModuleDispositionRecord> updates)
    {
        var map=new Dictionary<Guid,ModuleDispositionRecord>();
        foreach(var item in existing) map[item.ProposalId]=item;
        foreach(var item in updates) map[item.ProposalId]=item;
        return map.Values.OrderBy(x=>x.ModuleName,StringComparer.Ordinal).ThenBy(x=>x.ProposalId).ToArray();
    }
    private static readonly HashSet<string> StandardInfraInterfaces=new(StringComparer.OrdinalIgnoreCase){
        "ILogger","IConfiguration","IDbConnection","IHttpClientFactory","IOptions","IMemoryCache","IClock","ITimeProvider","IServiceProvider","IServiceScopeFactory","IAsyncDisposable","IDisposable"
    };

    private static HashSet<string> ExtractDeclaredInterfaceDeps(ModuleProposalSummary prop)
    {
        var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cr=prop.ChangeReason ?? "";
        var m=Regex.Match(cr,@"相依關係[：:]([^｜\r\n]+)");
        var depSegment=m.Success ? m.Groups[1].Value : "";
        foreach(Match tok in Regex.Matches(depSegment,@"\b(I[A-Z][A-Za-z0-9_]{2,})\b"))
        {
            var name=tok.Groups[1].Value;
            if(!StandardInfraInterfaces.Contains(name)) result.Add(name);
        }
        return result;
    }

    private static HashSet<string> ExtractImplementedInterfaces(ModuleProposalSummary prop)
    {
        var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cr=prop.ChangeReason ?? "";
        var sm=Regex.Match(cr,@"共用介面[：:]([^｜\r\n]+)");
        if(sm.Success)
        {
            foreach(Match tok in Regex.Matches(sm.Groups[1].Value,@"\b(I[A-Z][A-Za-z0-9_]{2,})\b"))
                result.Add(tok.Groups[1].Value);
        }
        foreach(Match tok in Regex.Matches(prop.InterfaceContract ?? "",@"\b(I[A-Z][A-Za-z0-9_]{2,})\b"))
            result.Add(tok.Groups[1].Value);
        if(prop.Responsibility.StartsWith('I') && prop.Responsibility.Length>=3 && char.IsUpper(prop.Responsibility[1]))
            result.Add(prop.Responsibility.Trim());
        return result;
    }

    private static (Guid[] AdoptedIds,List<ModuleDispositionRecord> Dispositions) ReconcileAdoptedAndPriorProposals(
        IntakeDetails d,
        Guid[] initialAdoptedIds,
        Guid[] priorSelectedIds,
        ModuleDispositionRecord[] existingDispositions,
        List<ModuleDispositionRecord> prebuiltDispositions,
        string adoptReason,
        DateTimeOffset nowUtc,
        bool isFreshAiRun)
    {
        // Deduplicate initialAdoptedIds by module Responsibility (keep latest proposal per module name!)
        var dedupInitByName=new Dictionary<string,Guid>(StringComparer.OrdinalIgnoreCase);
        var dedupInitOrder=new List<Guid>();
        foreach(var id in initialAdoptedIds.Distinct())
        {
            var prop=d.Proposals.FirstOrDefault(x=>x.ProposalId==id);
            if(prop is null) continue;
            if(dedupInitByName.TryGetValue(prop.Responsibility,out var prevSameId))
                dedupInitOrder.Remove(prevSameId);
            dedupInitByName[prop.Responsibility]=id;
            dedupInitOrder.Add(id);
        }
        var adoptedSet=new HashSet<Guid>(dedupInitOrder);
        var adoptedList=new List<Guid>(dedupInitOrder);
        var adoptedNameSet=new HashSet<string>(dedupInitByName.Keys,StringComparer.OrdinalIgnoreCase);
        var rescuedReasons=new Dictionary<Guid,string>();

        // 1. Dependency rescue loop: if any adopted module depends on an I* interface that NO adopted module implements,
        //    automatically adopt the most recent matching implementer proposal whose module name is NOT already adopted!
        var maxIter=Math.Max(1,d.Proposals.Count);
        for(var iter=0;iter<maxIter;iter++)
        {
            var adoptedProps=d.Proposals.Where(x=>adoptedSet.Contains(x.ProposalId)).ToArray();
            var requiredIfs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var implementedIfs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var ap in adoptedProps)
            {
                foreach(var dep in ExtractDeclaredInterfaceDeps(ap)) requiredIfs.Add(dep);
                foreach(var imp in ExtractImplementedInterfaces(ap)) implementedIfs.Add(imp);
            }
            var dangling=requiredIfs.Where(r=>!implementedIfs.Contains(r)).ToArray();
            if(dangling.Length==0) break;

            var rescuedAny=false;
            foreach(var reqIf in dangling)
            {
                // CRITICAL: Never revive an older historical copy of a module name already adopted in this version (prevents duplicate ChariotAdapter/Iperf3Adapter)!
                var candidate=d.Proposals.Reverse().FirstOrDefault(x=>
                    !adoptedSet.Contains(x.ProposalId)
                    && !adoptedNameSet.Contains(x.Responsibility)
                    && ExtractImplementedInterfaces(x).Contains(reqIf));
                if(candidate is not null)
                {
                    adoptedSet.Add(candidate.ProposalId);
                    adoptedList.Add(candidate.ProposalId);
                    adoptedNameSet.Add(candidate.Responsibility);
                    rescuedReasons[candidate.ProposalId]=$"因已採納模組相依於「{reqIf}」，系統自動納入此必要實作模組以維持依賴一致";
                    rescuedAny=true;
                }
            }
            if(!rescuedAny) break;
        }

        var finalIds=adoptedList.Distinct().ToArray();
        var finalAdoptedProps=d.Proposals.Where(x=>adoptedSet.Contains(x.ProposalId)).ToArray();
        var adoptedNames=finalAdoptedProps.Select(x=>x.Responsibility).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var activeCandidates=finalAdoptedProps.Select(x=>new DesignContractConsistencyValidator.ModuleHandoffCandidate(x.Responsibility,x.InterfaceContract,x.ChangeReason)).ToArray();
        var priorDispMap=existingDispositions.ToDictionary(x=>x.ProposalId);

        var disps=new List<ModuleDispositionRecord>();
        var explicitlyHandled=new HashSet<Guid>();
        foreach(var pre in prebuiltDispositions)
        {
            if(adoptedSet.Contains(pre.ProposalId)) continue;
            disps.Add(pre);
            explicitlyHandled.Add(pre.ProposalId);
        }

        foreach(var prop in finalAdoptedProps)
        {
            var reason=rescuedReasons.TryGetValue(prop.ProposalId,out var rr) ? rr : adoptReason;
            var action=rescuedReasons.ContainsKey(prop.ProposalId) ? "DependencyRequired" : (isFreshAiRun ? "AiSuggested" : "Kept");
            disps.Add(new(prop.ProposalId,prop.Responsibility,"Adopted",action,[],reason,nowUtc));
        }

        var nonAdoptedIds=priorSelectedIds.Concat(existingDispositions.Select(x=>x.ProposalId)).Concat(d.Proposals.Select(x=>x.ProposalId))
            .Where(id=>!adoptedSet.Contains(id) && !explicitlyHandled.Contains(id))
            .Distinct()
            .ToArray();

        foreach(var prevId in nonAdoptedIds)
        {
            var prev=d.Proposals.FirstOrDefault(x=>x.ProposalId==prevId);
            if(prev is null) continue;
            priorDispMap.TryGetValue(prevId,out var oldDisp);

            if(adoptedNames.Contains(prev.Responsibility))
            {
                disps.Add(new(prev.ProposalId,prev.Responsibility,"Superseded","Replaced",[prev.Responsibility],"由最新版同名模組取代（保留歷史紀錄）",nowUtc));
                continue;
            }
            if(oldDisp?.Status=="Rejected")
            {
                disps.Add(oldDisp);
                continue;
            }
            if(oldDisp?.Status=="Superseded")
            {
                disps.Add(oldDisp);
                continue;
            }

            // Pure technical architecture modules (e.g. SharedKernel, CommonDtos, BaseRepository) are resolved automatically by AI/system rules
            // rather than pushing technical architecture checkboxes onto non-coder engineers (full history preserved for audit).
            if(DesignContractConsistencyValidator.IsPureTechnicalArchitectureModule(prev.Responsibility,prev.InterfaceContract,prev.ChangeReason))
            {
                var adoptedDepsJoined=string.Join(" ",finalAdoptedProps.Select(x=>$"{x.InterfaceContract} {x.ChangeReason}"));
                var prevImpls=ExtractImplementedInterfaces(prev);
                var isReferencedByActive=adoptedDepsJoined.Contains(prev.Responsibility,StringComparison.OrdinalIgnoreCase)
                    || prevImpls.Any(pi=>adoptedDepsJoined.Contains(pi,StringComparison.OrdinalIgnoreCase));
                if(isReferencedByActive)
                {
                    adoptedSet.Add(prev.ProposalId);
                    adoptedList.Add(prev.ProposalId);
                    disps.Add(new(prev.ProposalId,prev.Responsibility,"Adopted","DependencyRequired",[],"因已採納模組相依於此技術基礎元件，由系統自動納入以維持相依閉環",nowUtc));
                }
                else
                {
                    disps.Add(new(prev.ProposalId,prev.Responsibility,"Superseded","AutoResolvedTechnical",[],"屬純技術架構元件（如 SharedKernel／DTO／共用底層），目前採納之有效模組與介面契約已自足且無相依需求，系統自動移除以簡化架構（歷史紀錄保留供稽核，不要求業務工程師手動決策）",nowUtc));
                }
                continue;
            }

            var handoff=DesignContractConsistencyValidator.MatchEvidenceBackedSuccessors(
                new DesignContractConsistencyValidator.ModuleHandoffCandidate(prev.Responsibility,prev.InterfaceContract,prev.ChangeReason),
                activeCandidates);
            if(handoff.HasEvidence && handoff.TargetModuleNames.Length>0)
            {
                disps.Add(new(prev.ProposalId,prev.Responsibility,"Superseded","Consolidated",handoff.TargetModuleNames,handoff.MatchEvidence+"（歷史紀錄保留供稽核，不寫入正式規格）",nowUtc));
            }
            else
            {
                disps.Add(new(prev.ProposalId,prev.Responsibility,"CandidatePending","PendingReview",[],handoff.MatchEvidence,nowUtc));
            }
        }

        return (adoptedList.Distinct().ToArray(),disps);
    }

    private static (PreparationQuestion[] Questions,string[] Pending,string[] Blockers,bool DocumentReady) ComputeDerivedQuestionsAndPending(IntakeDetails d,PreparationState saved)
    {
        var questions=(saved.ReadCompleted && !saved.AiAnalysisCurrent)?Questions(d.Text,saved.Documents,saved.Answers):[];
        var documentReady=saved.Documents.All(x=>x.Status=="ReadSuccess" || !string.IsNullOrWhiteSpace(x.HumanSummary)&&x.ConfirmedBy is not null || (saved.AiAnalysisCurrent && saved.HasVisualFlowchart && IsRasterName(x.FileName)));
        var pendingList=new List<string>();
        if(!saved.AiAnalysisCurrent) {
            pendingList.AddRange(Questions(d.Text,saved.Documents,saved.Answers).Select(q=>QuestionLabel(q.Id)+"：尚未提供，待確認。"));
        } else if(saved.ActiveAiQuestionIds is {Length:>0}) {
            var concreteSavedAnswers=saved.Answers
                .Where(kv=>!string.IsNullOrWhiteSpace(kv.Value) && !IsUncertain(kv.Value))
                .Select(kv=>(kv.Key, QText:saved.QuestionCatalog.TryGetValue(kv.Key,out var qMeta)?qMeta.QuestionText:kv.Key, Ans:kv.Value))
                .ToArray();
            foreach(var qid in saved.ActiveAiQuestionIds) {
                if(saved.Answers.TryGetValue(qid,out var ans) && !string.IsNullOrWhiteSpace(ans)) continue;
                if(saved.QuestionCatalog.TryGetValue(qid,out var qm) && !string.IsNullOrWhiteSpace(qm.QuestionText)) {
                    if(concreteSavedAnswers.Any(ca=>DesignContractConsistencyValidator.IsSemanticallyOverlapping(qm.QuestionText,qm.SourceReference,$"{ca.QText} {ca.Ans}",ca.Key)))
                        continue;
                    var extra=new List<string>();
                    if(!string.IsNullOrWhiteSpace(qm.WhyNeeded)) extra.Add("原因："+qm.WhyNeeded);
                    if(!string.IsNullOrWhiteSpace(qm.AiSuggestedOption)) extra.Add("AI 建議："+qm.AiSuggestedOption);
                    if(!string.IsNullOrWhiteSpace(qm.ImpactSummary)) extra.Add("影響："+qm.ImpactSummary);
                    pendingList.Add(extra.Count>0 ? $"{qm.QuestionText}（{string.Join("；",extra)}）" : qm.QuestionText+"（待決定）。");
                }
            }
        }
        foreach(var a in saved.Answers.Where(a=>IsUncertain(a.Value))) {
            var qLabel=saved.QuestionCatalog.TryGetValue(a.Key,out var qm)&&!string.IsNullOrWhiteSpace(qm.QuestionText)?qm.QuestionText:QuestionLabel(a.Key);
            var hint=saved.QuestionCatalog.TryGetValue(a.Key,out var qm2)&&!string.IsNullOrWhiteSpace(qm2.AiSuggestedOption)?$"；AI 建議：{qm2.AiSuggestedOption}":"";
            pendingList.Add($"{qLabel}：{a.Value}（待確認，不會重複追問{hint}）。");
        }
        foreach(var x in saved.Documents.Where(x=>!x.IsSystemGenerated && x.Status!="ReadSuccess" && (string.IsNullOrWhiteSpace(x.HumanSummary)||x.ConfirmedBy is null||IsUncertain(x.HumanSummary)))) {
            if(saved.AiAnalysisCurrent && saved.HasVisualFlowchart && IsRasterName(x.FileName))
                continue;
            var msg=x.Status=="Uploaded"?"尚未讀取":x.Status=="ReadFailed"?"讀取失敗":"圖片或流程語意尚未經視覺 AI 判讀，需人工補充確認";
            pendingList.Add($"{x.FileName}：{msg}。");
        }
        var pending=pendingList.Distinct(StringComparer.Ordinal).ToArray();
        var blockers=(!saved.ReadCompleted?new[]{"尚未完成文件讀取；可先看初稿，正式送審前需讀取並核對結果。"}:Array.Empty<string>()).Concat(pending).ToArray();
        return (questions,pending,blockers,documentReady);
    }

    private static Dictionary<string,SavedQuestionMetadata> MergeQuestionCatalog(Dictionary<string,SavedQuestionMetadata>? existing,Dictionary<string,SavedQuestionMetadata>? updates) {
        var merged=existing is null ? new Dictionary<string,SavedQuestionMetadata>(StringComparer.Ordinal) : new Dictionary<string,SavedQuestionMetadata>(existing,StringComparer.Ordinal);
        if(updates is not null) {
            foreach(var kv in updates) {
                if(!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value.QuestionText))
                    merged[kv.Key]=kv.Value;
            }
        }
        return merged;
    }
    private static bool IsSystemRequirementArtifact(DesignArtifactSummary a,Dictionary<string,string> names)=>
        a.Kind=="Requirement" && a.Location.ObjectKey.EndsWith(".txt",StringComparison.OrdinalIgnoreCase) && !names.ContainsKey(a.Location.ObjectKey);
    private static bool IsValidAnswerKey(string key)=>
        Keys.Contains(key) || Regex.IsMatch(key,"^ai:[a-zA-Z0-9_-]{1,40}$");
    private static bool IsRasterName(string name)=>Regex.IsMatch(name??"",@"\.(?:png|jpe?g)(?:[）)])?$",RegexOptions.IgnoreCase);
    private static string ProposalDigest(IntakeDetails d,Guid[] ids)=>Contract.Hash(string.Join('|',d.Proposals.Where(p=>ids.Contains(p.ProposalId)).OrderBy(p=>p.ProposalId).Select(p=>JsonSerializer.Serialize(p))));
    private static string Answer(PreparationState s,string key,string fallback)=>s.Answers.TryGetValue(key,out var value)&&!string.IsNullOrWhiteSpace(value)?IsUncertain(value)?value+"（待確認，僅供初稿假設）":value:Questions(fallback,[],[]).Any(q=>q.Id==key)?QuestionLabel(key)+"尚未提供，待確認；此處只是假設邊界":"依目前文字線索（仍需核對）："+fallback[..Math.Min(180,fallback.Length)];
    private static bool IsUncertain(string value)=>Regex.IsMatch(value,"不知道|不曉得|不晓得|不清楚|不確定|不确定|尚未決定|尚未决定|尚未確認|尚未确认|未定|待定|待確認|待确认|由\\s*AI\\s*建議|採用\\s*AI\\s*建議|請提供建議|请提供建议|請建議|请建議|(?i)\\b(unknown|undecided|not sure|don't know)\\b");
    private static string QuestionLabel(string id)=>id switch{"users"=>"使用對象與情境","data"=>"資料來源與更新方式","features"=>"第一版功能與結果","security"=>"權限與資料安全","integration"=>"既有系統與外部整合","acceptance"=>"成功與失敗案例",_ when id.StartsWith("ai:",StringComparison.Ordinal)=>"AI 動態確認項目（"+id[3..]+"）",_=>id};
    private static string Context(string text,PreparationDocument[] docs,Dictionary<string,string> answers)=>text+"\n"+string.Join('\n',docs.Select(x=>x.Text+"\n"+x.HumanSummary))+"\n"+string.Join('\n',answers.Select(x=>x.Key+": "+x.Value));
    private static readonly string[] Keys=["users","data","features","security","integration","acceptance"];
    private static PreparationQuestion[] Questions(string text,PreparationDocument[] docs,Dictionary<string,string> answers) {
        var all=Context(text,docs,answers);var km=Regex.IsMatch(all,"(?i)KM|知識|問答");
        var checks=new (string Id,string Pattern,string Prompt)[]{
            ("users","使用者|使用對象|工程師|管理員|RD|users?",km?"誰會使用知識庫？請舉一個查找知識的實際工作情境。":"誰使用這個程式？目前如何完成這件工作？"),
            ("data","資料來源|CSV|Excel|上傳.*文件|讀取.*檔|更新方式|data source",km?"知識來自哪些文件或系統？種類、更新方式及維護者是誰？":"輸入資料從哪裡來、格式是什麼，多久更新？"),
            ("features","搜尋|問答|分析|報表|匯入|輸出|search|report",km?"需要搜尋、問答還是分析？請說明第一版必須完成的結果。":"第一版必須完成哪些工作、產生什麼結果？"),
            ("security","權限|機密|敏感|個資|安全|permission|access control","哪些人可以看到或修改資料？是否有機密、個資及保存限制？"),
            ("integration","既有系統|不.*整合|無.*整合|API|外部系統|設備|integration","是否連接既有系統、API或設備？若沒有，也請明確說明。"),
            ("acceptance","成功.*條件|成功.*範例|驗收|錯誤.*處理|錯誤.*保留|格式不符|acceptance","請給一個成功範例及失敗時的處理方式，作為後續驗收依據。")};
        return checks.Where(x=>!answers.TryGetValue(x.Id,out var answer)||string.IsNullOrWhiteSpace(answer)).Where(x=>!Regex.IsMatch(text+"\n"+string.Join('\n',docs.Select(d=>d.Text+"\n"+d.HumanSummary)),x.Pattern,RegexOptions.IgnoreCase))
            .Select(x=>new PreparationQuestion(x.Id,x.Prompt,"目前需求與已讀取文件未找到這項明確資訊；本機規則追問，非AI理解結論。",answers.GetValueOrDefault(x.Id,""))).ToArray();
    }
}
public sealed record AttachmentName(Guid Artifact,string Name);
