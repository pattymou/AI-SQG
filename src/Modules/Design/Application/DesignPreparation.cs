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
        var saved=s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject=$3",p.ToString(),i.ToString(),Author)
            .Select(r=>JsonSerializer.Deserialize<PreparationState>(Content(p,r[0]!,r[1]!))!).OrderByDescending(x=>x.RecordedAt).FirstOrDefault();
        if(saved is null || saved.InputDigest!=fingerprint) {
            var names=new Dictionary<string,string>();
            foreach(var r in s.Query("SELECT object_key,content_digest FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND author_subject='ATTACHMENT-METADATA/1.0'",p.ToString(),i.ToString())) {
                var meta=JsonSerializer.Deserialize<AttachmentName>(Content(p,r[0]!,r[1]!))!;var source=s.Query("SELECT object_key FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND id=$3::uuid",p.ToString(),i.ToString(),meta.Artifact.ToString());if(source.Count==1)names[source[0][0]!]=meta.Name;
            }
            var documents=d.Artifacts.Where(a=>a.Kind!="AiOutput").Select(a=>new PreparationDocument(a.ArtifactId,names.GetValueOrDefault(a.Location.ObjectKey,$"原檔名未留存（{a.Kind}-v{a.Version}{Path.GetExtension(a.Location.ObjectKey)}）"),a.Version,a.Digest,"Uploaded","",[],"尚未讀取","",null,null)).ToArray();
            saved=new("gate1-preparation/1.0",fingerprint,DateTimeOffset.UtcNow,false,documents,saved?.Answers??[],[],"",[],"",false,null,false,1,"");
        }
        var questions=saved.ReadCompleted?Questions(d.Text,saved.Documents,saved.Answers):[];
        var documentReady=saved.Documents.All(x=>x.Status=="ReadSuccess" || !string.IsNullOrWhiteSpace(x.HumanSummary)&&x.ConfirmedBy is not null);
        var pending=Questions(d.Text,saved.Documents,saved.Answers).Select(q=>QuestionLabel(q.Id)+"：尚未提供，待確認。")
            .Concat(saved.Answers.Where(a=>IsUncertain(a.Value)).Select(a=>QuestionLabel(a.Key)+"："+a.Value+"（待確認，不會重複追問）。"))
            .Concat(saved.Documents.Where(x=>x.Status!="ReadSuccess" && (string.IsNullOrWhiteSpace(x.HumanSummary)||x.ConfirmedBy is null||IsUncertain(x.HumanSummary))).Select(x=>x.FileName+"："+(x.Status=="Uploaded"?"尚未讀取":x.Status=="ReadFailed"?"讀取失敗":"圖片或流程語意未辨識")+"，正式送審前需核對或補充可信文字說明。"))
            .ToArray();
        var blockers=(!saved.ReadCompleted?new[]{"尚未完成文件讀取；可先看初稿，正式送審前需讀取並核對結果。"}:Array.Empty<string>()).Concat(pending).ToArray();
        var actualDigest=ProposalDigest(d,saved.ProposalIds);
        var complete=saved.ReadCompleted && documentReady && blockers.Length==0 && saved.ProposalIds.Length>0 && actualDigest==saved.ProposalDigest && saved.DesignText.Length>=30;
        var returned=s.Query("SELECT max(a.decided_at)::text FROM governance.approval a JOIN design.design_version v ON (v.project_id,v.id)=(a.project_id,a.design_version_id) WHERE v.project_id=$1::uuid AND v.intake_id=$2::uuid AND a.purpose='DesignBaseline' AND a.decision='ChangesRequested'",p.ToString(),i.ToString())[0][0];
        var confirmed=complete && saved.Confirmed && (returned is null || DateTimeOffset.Parse(returned)<saved.RecordedAt);
        var step=confirmed?4:saved.DesignText.Length>0?3:!saved.ReadCompleted?1:2;
        return saved with{Questions=questions,PendingItems=pending,ApprovalBlockers=blockers,Confirmed=confirmed,Ready=confirmed,Step=step,Next=step switch{1=>"可先查看初步設計草案；文件讀取與缺項可稍後補充",2=>"儲存目前需求並查看初步設計草案；不知道的資訊可保留待確認",3=>blockers.Length>0?"初稿已可查看；待確認事項不阻擋草案，但正式送審前仍需補齊驗證":"編修設計草案並確認資料，再提交獨立人工審核",_=>"設計資料已由工程師確認，可提交獨立人工審核；尚未核准"}};
    }
    public void Edit(IDataSession s,Guid p,Guid i,PreparationEdit edit)
    {
        access.Require(actor,WorkspaceAction.AuthorDraft);var state=Read(s,p,i);var d=drafts.Read(s,p,i);
        switch(edit.Action) {
            case "read":
                var docs=state.Documents.Select(doc=>{
                    var a=s.Query("SELECT object_key,content_digest,kind FROM design.design_artifact WHERE project_id=$1::uuid AND intake_id=$2::uuid AND id=$3::uuid",p.ToString(),i.ToString(),doc.Id.ToString()).Single();
                    if(a[1]!=doc.Digest)throw new InvalidOperationException("文件證據摘要不一致。");
                    var result=reader.Read(Path.GetExtension(a[0]!),Content(p,a[0]!,a[1]!));
                    var visual=a[2] is "FlowDiagram" or "ArchitectureDiagram" or "UiSketch" && Path.GetExtension(a[0]!) is ".pdf" or ".docx";
                    return doc with{Status=visual?"NeedsHuman":result.Status,Text=result.Text,Unrecognized=visual?result.Unrecognized.Append("此圖的流程箭頭、分支及版面語意未由視覺AI辨識，需人工轉述。").ToArray():result.Unrecognized,Tool=result.Tool,ToolVersion=result.Version};
                }).ToArray();
                state=state with{ReadCompleted=true,Documents=docs,Confirmed=false,ConfirmedBy=null,DesignText="",ProposalIds=[],ProposalDigest=""};break;
            case "answers":
                var answers=new Dictionary<string,string>(state.Answers);
                foreach(var item in edit.Answers??[]) {
                    if(!Keys.Contains(item.Key) || item.Value.Length>6000)throw new ArgumentException("補充回答格式不符。");
                    if(!string.IsNullOrWhiteSpace(item.Value))answers[item.Key]=item.Value.Trim();else answers.Remove(item.Key);
                }
                var reviewed=state.Documents.Select(doc=>edit.DocumentNotes?.TryGetValue(doc.Id.ToString(),out var note)==true && !string.IsNullOrWhiteSpace(note)
                    ?note.Length>6000?throw new ArgumentException("人工轉述最多6000字，說明實際內容與未辨識部分。") :doc with{HumanSummary=note.Trim(),ConfirmedBy=(edit.ReviewedDocuments is null || edit.ReviewedDocuments.Contains(doc.Id.ToString()))&&!IsUncertain(note)?actor.Subject:null}:doc).ToArray();
                var changed=!answers.OrderBy(x=>x.Key).SequenceEqual(state.Answers.OrderBy(x=>x.Key)) || !reviewed.SequenceEqual(state.Documents);
                state=changed?state with{Answers=answers,Documents=reviewed,Confirmed=false,ConfirmedBy=null,DesignText="",ProposalIds=[],ProposalDigest=""}:state with{Answers=answers,Documents=reviewed};break;
            case "draft":
                // A draft is exploratory. Saving supplied answers must not imply readiness for approval.
                if(edit.Answers?.Count>0 || edit.DocumentNotes?.Count>0){Edit(s,p,i,edit with{Action="answers"});state=Read(s,p,i);}
                Contract.Text(d.Text);
                if(state.DesignText.Length>0 && state.ProposalIds.Length>0)break;
                var context=Context(d.Text,state.Documents,state.Answers);var excerpt=context[..Math.Min(context.Length,400)];
                var isKm=Regex.IsMatch(context,"(?i)KM|知識|問答");var source=Answer(state,"data",context);var feature=Answer(state,"features",context);var integration=Answer(state,"integration",context);
                var prior=d.Proposals.Select(x=>x.ProposalId).ToHashSet();
                drafts.AddProposal(s,p,i,isKm?"知識文件接收與版本管理":"本案輸入資料與驗證",$"初稿假設：{source}；預計輸出為有來源版本的資料，實際格式與錯誤處理仍需確認。","依據目前提供或待確認的資料來源與更新方式："+source,"先留本案；沒有跨案相容性證據前不晉升共用。","相同來源的解析與驗證保持內聚，不為每個欄位另拆模組。","Internal");
                drafts.AddProposal(s,p,i,isKm?"授權知識查找與結果呈現":"本案主要工作與結果呈現",$"功能依據：{feature}；每個結果保留對應輸入與錯誤資訊。","依據需求與補充回答："+feature,"僅候選，不視為企業正式共用；需後續人工比較。","少量畫面提示、格式檢查放在所屬流程，不另建框架。","Internal");
                drafts.AddProposal(s,p,i,"外部互動與存取邊界",$"整合依據：{integration}；介面版本、權限、錯誤復原須逐項確認。","依據整合與安全回答："+integration,"是否共用需以授權目錄證據判定；目前不假設可共用。","沒有外部整合時只保留內部邊界，不為假設供應商新增專案。","Internal");
                d=drafts.Read(s,p,i);var ids=d.Proposals.Where(x=>!prior.Contains(x.ProposalId)).Select(x=>x.ProposalId).ToArray();
                var coverage=s.Query("SELECT p.name,c.name,c.contract_digest FROM catalog.capability c JOIN catalog.project p ON p.id=c.project_id ORDER BY c.name LIMIT 101");
                var tokens=Regex.Matches(context,@"[A-Za-z][A-Za-z0-9_-]{1,}|[\p{IsCJKUnifiedIdeographs}]{2,6}").Select(x=>x.Value).Distinct().ToArray();
                var matches=coverage.Take(100).Where(r=>tokens.Any(t=>r[1]!.Contains(t,StringComparison.OrdinalIgnoreCase))).Select(r=>$"{r[0]}／{r[1]}／契約{r[2]}").ToArray();
                var narrative=$"# 待人工編修的設計草案（本機規則整理，非AI分析）\n\n## 需求依據與完整性\n{excerpt}\n必要問題已回答只代表檢核通過，不保證需求正確；仍須人工確認。\n\n## 建議業務流程與簡化\n依本次輸入{source}，一次提交資料，處理{feature}後顯示可追溯結果；不要在畫面間重複輸入已知資料，實際步驟與驗收依工程師回答確認。\n\n## 架構草案\n操作介面 → 本案工作核心 → 資料來源／授權邊界；部署與技術選型待人工確認，未推論最佳架構。\n\n## 模組與不拆分理由\n下列三份可編修草案逐一記錄責任、介面、來源及不拆分理由，均為本案內部；可由工程師另提共用候選，不會自動登錄正式共用。\n\n## 外部變動與維護風險\n{integration}\n檢查格式／版本、權限、逾時及復原；沒有證據的介面只列待確認，不當成既定事實。\n\n## 既有能力搜尋與覆蓋\n只比對目前登入授權可見且已登錄的前100項能力名稱，非Repository內容或語意搜尋；{(coverage.Count>100?"結果有截斷，":"")}不可宣稱公司沒有類似功能。\n{(matches.Length==0?"本次範圍零命中；未登錄、未授權與查詢不到的來源均未覆蓋。":string.Join('\n',matches))}\n\n## 來源與不確定性\n{string.Join('\n',state.Documents.Select(x=>$"{x.FileName} v{x.Version}／{x.Status}／SHA256 {x.Digest}／{string.Join('；',x.Unrecognized)}／人工說明：{x.HumanSummary}"))}\n真實AI與視覺分析未啟用。人工轉述不是機器讀取成功；核准仍需獨立人工。";
                narrative=narrative.Replace("必要問題已回答只代表檢核通過，不保證需求正確；仍須人工確認。","這是依已提供資料建立的初步假設，不表示資訊齊全、驗證通過或設計已核准。");
                narrative+="\n\n## 待確認事項（不阻擋初稿，正式送審前仍須處理）\n"+(state.ApprovalBlockers.Length==0?"目前沒有缺項提示；仍須工程師核對設計與獨立人工審核。":string.Join('\n',state.ApprovalBlockers.Select(x=>"- "+x)));
                state=state with{DesignText=narrative,ProposalIds=ids,ProposalDigest=ProposalDigest(d,ids),Confirmed=false,ConfirmedBy=null};break;
            case "save":
                if(state.ProposalIds.Length==0)throw new ArgumentException("請先準備設計草案。");
                if(string.IsNullOrWhiteSpace(edit.DesignText) || edit.DesignText.Length is <30 or >50000)throw new ArgumentException("請保存30～50000字的設計依據。");
                var selected=edit.ProposalIds??state.ProposalIds;if(selected.Length==0 || selected.Distinct().Count()!=selected.Length || selected.Any(id=>!d.Proposals.Any(x=>x.ProposalId==id)))throw new ArgumentException("請選擇本案至少一份模組草案。");
                state=state with{DesignText=edit.DesignText,ProposalIds=selected,ProposalDigest=ProposalDigest(d,selected),Confirmed=false,ConfirmedBy=null};break;
            case "ack-engineering":
                if(!edit.Confirm || !state.ReadCompleted || state.DesignText.Length<30 || state.ProposalIds.Length==0 || ProposalDigest(d,state.ProposalIds)!=state.ProposalDigest)
                    throw new ArgumentException("請先讀取文件並保存設計與分工，再確認包含未驗證事項的開發規格。這不是公司品質核准。");
                state=state with{EngineerAcknowledgedBy=actor.Subject,EngineerAcknowledgedAt=DateTimeOffset.UtcNow,Confirmed=false,ConfirmedBy=null};break;
            case "confirm":
                if(state.ApprovalBlockers.Length>0)throw new ArgumentException("初步草案已可查看；正式送審前仍需處理："+string.Join('；',state.ApprovalBlockers));
                if(!edit.Confirm || state.Step!=3 || state.DesignText.Length<30 || state.ProposalIds.Length==0 || state.Questions.Length>0 || state.Documents.Any(x=>x.Status!="ReadSuccess"&&string.IsNullOrWhiteSpace(x.HumanSummary)) || ProposalDigest(d,state.ProposalIds)!=state.ProposalDigest)throw new ArgumentException("請完成文件確認、必要問題與設計草案後，明確確認此為待人工審核設計；AI尚未啟用。");
                state=state with{Confirmed=true,ConfirmedBy=actor.Subject};break;
            default:throw new ArgumentException("未知的設計準備操作。");
        }
        Save(s,p,i,state with{RecordedAt=DateTimeOffset.UtcNow});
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
    private static string ProposalDigest(IntakeDetails d,Guid[] ids)=>Contract.Hash(string.Join('|',d.Proposals.Where(p=>ids.Contains(p.ProposalId)).OrderBy(p=>p.ProposalId).Select(p=>JsonSerializer.Serialize(p))));
    private static string Answer(PreparationState s,string key,string fallback)=>s.Answers.TryGetValue(key,out var value)&&!string.IsNullOrWhiteSpace(value)?IsUncertain(value)?value+"（待確認，僅供初稿假設）":value:Questions(fallback,[],[]).Any(q=>q.Id==key)?QuestionLabel(key)+"尚未提供，待確認；此處只是假設邊界":"依目前文字線索（仍需核對）："+fallback[..Math.Min(180,fallback.Length)];
    private static bool IsUncertain(string value)=>Regex.IsMatch(value,"不知道|不曉得|不晓得|不清楚|不確定|不确定|尚未決定|尚未决定|未定|待定|待確認|待确认|請提供建議|请提供建议|請建議|请建议|(?i)\\b(unknown|undecided|not sure|don't know)\\b");
    private static string QuestionLabel(string id)=>id switch{"users"=>"使用對象與情境","data"=>"資料來源與更新方式","features"=>"第一版功能與結果","security"=>"權限與資料安全","integration"=>"既有系統與外部整合",_=>"成功與失敗案例"};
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
