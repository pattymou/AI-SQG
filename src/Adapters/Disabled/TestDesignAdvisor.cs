using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using AI.SQG.SharedKernel;
using AI.SQG.Adapters.Abstractions;

namespace AI.SQG.Adapters.Disabled;

public sealed class TestDesignAdvisor(IArtifactStore store,bool isDevelopment) : IAiAdvisor
{
    public Task<AdapterResult> AdviseAsync(AdviceRequest request,CancellationToken cancellationToken)
    {
        if(!isDevelopment) throw new InvalidOperationException("AI test double is DEV-only.");
        cancellationToken.ThrowIfCancellationRequested();
        var text=request.SanitizedPrompt;var excerpt=text.Length>90?text[..90]+"…":text;
        var imported=System.Text.RegularExpressions.Regex.IsMatch(text,"(?i)CSV|Excel|匯入|檔案");
        var device=System.Text.RegularExpressions.Regex.IsMatch(text,"設備|USB|串列|感測");
        var payload=new DesignAdvice("design-advice/1.0",true,request.InputDigest,[
            new("完成本次需求核心："+excerpt,"輸入／輸出由工程師依需求確認","依需求原文："+excerpt,"本案內部；尚無跨案證據","先讓本次主要使用流程保持內聚，不因功能數量增加專案","Internal"),
            new(imported?"資料匯入與格式檢查":device?"設備互動與錯誤復原":"本次需求的外部互動（待確認）",imported?"讀取檔案後輸出標準化資料；先確認格式版本":device?"讀取設備狀態、處理逾時與復原":"先補充是否使用API、檔案、設備或資料庫",
                imported?"需求提到檔案／匯入，格式可能變動":device?"需求提到設備，通訊與斷線風險需隔離":"需求未明示介面，不假設有特定供應商",
                "僅共用候選；還需授權目錄比對、相容性與人工晉升證據","同一外部互動集中處理，不按每個API方法拆專案","SharedCandidate"),
            new("本次操作結果與錯誤提示","依需求中的成功／失敗結果補充畫面回饋","工程師實際輸入："+excerpt,"留在本案，不把少量提示抽成共用系統","同一步驟的小型驗證與提示先保留在原工作中","Internal")]);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(payload);
        var key=store.Put(request.ProjectId.Value,request.CorrelationId,Guid.NewGuid(),".json",bytes);
        var digest=Convert.ToHexStringLower(SHA256.HashData(bytes));
        return Task.FromResult(new AdapterResult(request.CorrelationId,AdapterStatus.Completed,"DEV-TEST-DOUBLE",
            "Deterministic design fixture","1.0",request.InputDigest,digest,
            "測試替身：沒有呼叫真實AI，建議只供工程師編修，不代表需求已分析完畢。",
            [new(new ArtifactLocation("phase1-dev",key),"application/json","design-advice/1.0",digest)]));
    }
}
