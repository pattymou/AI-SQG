using System.Text.RegularExpressions;
using AI.SQG.Adapters.Abstractions;

namespace AI.SQG.Host;

public sealed record ExceptionPathPlainRow(
    string Id,
    string OriginalScenario,
    string PlainHandling,
    string StatusCode,
    string StatusLabel,
    string BadgeCss,
    string DataNeeded,
    string ProviderRole,
    string WhenNeeded,
    bool BlocksProgression,
    string SupplementAnswerKey,
    string? SavedSupplementNote,
    bool CanSupplementSpec,
    bool NeedsBusinessDecision,
    ExceptionPathResolution Raw);

// Pure read-only presentation mapper that translates existing technical exception-closure contracts
// into plain Traditional Chinese for non-coder engineers without inventing any unconfirmed business rules.
public static class ExceptionPathPlainGuide
{
    public static ExceptionPathPlainRow[] BuildRows(
        ExceptionPathResolution[] resolutions,
        AiDesignBlueprint? blueprint,
        string? designScope,
        IReadOnlyDictionary<string, string>? answers)
    {
        if (resolutions is not { Length: > 0 }) return [];
        var ansMap = answers ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var rows = new List<ExceptionPathPlainRow>(resolutions.Length);
        foreach (var er in resolutions)
        {
            var suppKey = $"ai:exspec_{er.Id}";
            ansMap.TryGetValue(suppKey, out var savedNote);
            savedNote = string.IsNullOrWhiteSpace(savedNote) ? null : savedNote.Trim();

            var badgeCss = er.StatusCode switch
            {
                "AiResolved" => "success",
                "ExternalSpecPending" => er.BlocksProgression ? "danger" : "amber",
                _ => "danger"
            };

            var plainHandling = BuildPlainHandling(er, blueprint);
            var (dataNeeded, providerRole, whenNeeded) = BuildSupplementGuidance(er, blueprint, designScope);

            rows.Add(new ExceptionPathPlainRow(
                er.Id,
                er.OriginalGap,
                plainHandling,
                er.StatusCode,
                er.StatusLabel,
                badgeCss,
                dataNeeded,
                providerRole,
                whenNeeded,
                er.BlocksProgression,
                suppKey,
                savedNote,
                CanSupplementSpec: er.StatusCode is "ExternalSpecPending" or "TechnicalGapPending",
                NeedsBusinessDecision: er.StatusCode == "CoreBusinessPending",
                Raw: er));
        }
        return rows.ToArray();
    }

    private static string BuildPlainHandling(ExceptionPathResolution er, AiDesignBlueprint? bp)
    {
        if (er.StatusCode == "CoreBusinessPending")
        {
            var linkedQ = bp?.ClarifyingQuestions.FirstOrDefault(q =>
                !string.IsNullOrWhiteSpace(er.LinkedQuestionId) &&
                q.Id.Equals(er.LinkedQuestionId, StringComparison.OrdinalIgnoreCase));
            var sug = !string.IsNullOrWhiteSpace(linkedQ?.AiSuggestedOption)
                ? $"（AI 參考方向：{linkedQ!.AiSuggestedOption}，須由工程師確認後才定案）"
                : "";
            return $"此異常涉及核心作業規則，須先由工程師確認實際處理原則{sug}。";
        }

        if (er.StatusCode == "TechnicalGapPending")
        {
            if (er.OwnerModule.StartsWith("未指派", StringComparison.Ordinal))
                return "目前設計尚未安排負責處理此異常的系統功能，須補齊負責處理的程式模組與異常流程後才能封存。";
            return "此異常尚缺少完整的處理規則或驗證條件；按「下一步」時系統會先嘗試自動補齊技術設計，若仍缺關鍵資訊請參閱下方進階技術區。";
        }

        // For AiResolved & ExternalSpecPending: summarize strictly from existing contracts (ZERO invented rules, ZERO raw code jargon!)
        var errs = bp is null ? [] : bp.ErrorCodeCatalog
            .Where(e => er.LinkedErrorCodes.Contains(e.Code, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        var assertions = bp is null ? [] : bp.AcceptanceAssertions
            .Where(a => er.LinkedAssertionIds.Contains(a.Id, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        var modelEvText = string.Join(" ", er.LinkedModelOrStateEvidence);
        var combinedErrText = string.Join(" ", errs.Select(e => $"{e.Meaning} {e.RecoveryAction}"));
        var combinedAsrtText = string.Join(" ", assertions.Select(a => $"{a.When} {a.Then}"));

        string coreDesc;
        // 1. Multi-source result standardization (backed by Model/Invariant evidence)
        if (modelEvText.Contains("標準化", StringComparison.Ordinal) || modelEvText.Contains("Invariant:", StringComparison.Ordinal))
        {
            coreDesc = "將不同來源回傳的測試／作業數據統一轉換為一致的欄位、數值單位與資料結構，異常或無效紀錄會單獨標記並排除於有效統計之外，確保報表格式一致。";
        }
        // 2. Out-of-range sentinel reconciled to null/invalid flag + single-point continue vs fatal stop
        else if (combinedErrText.Contains("設為 null", StringComparison.OrdinalIgnoreCase)
            || combinedAsrtText.Contains("設為 null", StringComparison.OrdinalIgnoreCase)
            || combinedErrText.Contains("單點異常", StringComparison.Ordinal))
        {
            coreDesc = "偵測到讀取失敗或超出合理範圍的異常數值時，標記為無效缺測並記錄錯誤原因（不寫入異常哨兵數字以免影響統計）；單次異常記錄後繼續後續流程，僅於連續不可恢復故障時中止。";
        }
        // 3. Timeout / stuck / positioning fault handling (prioritized when the gap specifically describes stuck/timeout/motion failure)
        else if (errs.Length > 0 && Regex.IsMatch(er.OriginalGap ?? "", @"(?:卡住|逾時|超時|旋轉失敗|定位失敗|無回應|timeout|stuck)", RegexOptions.IgnoreCase))
        {
            var anyRetryable = errs.Any(e => e.Retryable);
            coreDesc = anyRetryable
                ? "偵測到操作逾時、卡住或定位失敗時，記錄異常來源與狀態，依設計規則嘗試安全復原或重試；若仍異常則安全停止當前步驟，避免設備或流程卡死。"
                : "偵測到操作逾時或卡住時，立即記錄異常原因並安全停止目前步驟，維持系統狀態一致。";
        }
        // 4. Controlled retry backed by Retryable=true error code & retry wording in contract
        else if (errs.Any(e => e.Retryable) && (combinedErrText.Contains("重試", StringComparison.Ordinal) || combinedAsrtText.Contains("重試", StringComparison.Ordinal)))
        {
            var limitMatch = Regex.Match($"{combinedErrText} {combinedAsrtText}", @"最多\s*(\d+)\s*次");
            var limitPhrase = limitMatch.Success ? $"（上限 {limitMatch.Groups[1].Value} 次）" : "（依契約受控上限）";
            coreDesc = $"發生連線或作業中斷時，系統自動進行受控重試{limitPhrase}並記錄過程；重試成功即恢復執行，若重試仍失敗則記錄異常原因並安全收尾，不遺失已完成資料。";
        }
        // 5. General fault handling backed by existing ErrorCode recovery action
        else if (errs.Length > 0)
        {
            var anyRetryable = errs.Any(e => e.Retryable);
            if (false) { }
            else
            {
                var cleanedAction = SanitizeTechnicalJargon(errs[0].RecoveryAction);
                coreDesc = !string.IsNullOrWhiteSpace(cleanedAction)
                    ? cleanedAction
                    : (anyRetryable
                        ? "發生異常時記錄原因並依設計規則執行安全重試或異常收尾，確保資料與狀態一致。"
                        : "發生異常時立即記錄錯誤原因並安全中止目前作業，避免產生錯誤結果。");
            }
        }
        else
        {
            coreDesc = "已於現有設計中規劃異常偵測、錯誤記錄與安全收尾流程，並建立對應驗證條件。";
        }

        if (er.StatusCode == "ExternalSpecPending")
        {
            return $"{coreDesc}（核心異常處理邏輯已規劃完成，開發期先以模擬測試驗證；待取得實機通訊規格後再串接實體設備。）";
        }
        return coreDesc;
    }

    private static (string DataNeeded, string ProviderRole, string WhenNeeded) BuildSupplementGuidance(
        ExceptionPathResolution er,
        AiDesignBlueprint? bp,
        string? designScope)
    {
        if (er.StatusCode == "AiResolved")
            return ("無需補充（AI 已完成設計規劃）", "無（AI 已處理）", "無需提供");

        if (er.StatusCode == "CoreBusinessPending")
        {
            var linkedQ = bp?.ClarifyingQuestions.FirstOrDefault(q =>
                !string.IsNullOrWhiteSpace(er.LinkedQuestionId) &&
                q.Id.Equals(er.LinkedQuestionId, StringComparison.OrdinalIgnoreCase));
            var qText = linkedQ?.Question ?? er.OriginalGap;
            return ($"確認業務處理規則：{qText}", "需求／業務負責工程師", "進入步驟 4 封存前（立即確認）");
        }

        if (er.StatusCode == "TechnicalGapPending")
        {
            var need = er.OwnerModule.StartsWith("未指派", StringComparison.Ordinal)
                ? "補充此異常的預期處理方式或對應規格文件（系統端亦須補齊負責處理的模組設計）"
                : "補充相關規則說明或規格文件；一般工程師無需撰寫程式契約";
            return (need, "系統／架構審查人員（必要時請業務工程師補充說明）", "進入步驟 4 封存前");
        }

        // ExternalSpecPending: tailor plain data-needed hint strictly to the gap topic (100% domain-agnostic!)
        var gap = er.OriginalGap ?? "";
        string dataNeeded;
        if (Regex.IsMatch(gap, @"(?:重試|中斷|斷線|重連|retry|disconnect|interrupt)", RegexOptions.IgnoreCase))
            dataNeeded = "實機指令／呼叫參數、中斷或斷線錯誤回應格式、建議重試次數／間隔與逾時秒數";
        else if (Regex.IsMatch(gap, @"(?:卡住|逾時|超時|旋轉|定位|馬達|控制|stuck|timeout|position|motor)", RegexOptions.IgnoreCase))
            dataNeeded = "設備通訊協定與控制指令手冊、定位逾時秒數、卡住／故障狀態碼與安全復位條件";
        else if (Regex.IsMatch(gap, @"(?:讀取|數值|異常|感測|訊號|read|sensor|value|signal)", RegexOptions.IgnoreCase))
            dataNeeded = "設備讀取方式／介面文件、有效數值範圍、異常回傳碼定義與讀值逾時條件";
        else
            dataNeeded = "外部設備／系統的實際通訊協定、API 或指令規格文件、錯誤碼定義與逾時條件";

        var whenNeeded = er.BlocksProgression
            ? "進入步驟 4 封存前（本版已選擇完整實機整合）"
            : "實機整合測試前（不阻擋本版核心模擬開發與正式封存）";

        return (dataNeeded, "硬體／外部設備負責工程師或供應商", whenNeeded);
    }

    private static string SanitizeTechnicalJargon(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = text.Trim();
        // Remove backticked code identifiers (e.g. `ERR_CODE`, `IPort`)
        s = Regex.Replace(s, @"`[^`]+`", "");
        // Remove parenthetical technical notes mentioning Mock/Port/Adapter
        s = Regex.Replace(s, @"（[^）]*(?:Port|Adapter|Mock|介面|抽象)[^）]*）", "", RegexOptions.IgnoreCase);
        // Remove raw ALL_CAPS_ERROR_CODES
        s = Regex.Replace(s, @"\b[A-Z][A-Z0-9_]{3,}\b", "");
        s = Regex.Replace(s, @"\s{2,}", " ").Trim(' ', '，', '、', '；');
        if (s.Length > 0 && !s.EndsWith('。')) s += "。";
        return s;
    }
}
