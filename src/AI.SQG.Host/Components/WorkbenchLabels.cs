using System.Text.Json;
using System.Text.RegularExpressions;
namespace AI.SQG.Host.Components;

public static class WorkbenchLabels
{
    public static string Subject(string subject) => subject switch
    {
        "dev-engineer" => "一般工程師",
        "dev-reviewer" => "品質審核者",
        "dev-acceptance" => "RD 使用驗收者",
        "dev-release" => "結案授權者",
        var s when !string.IsNullOrEmpty(s) && s.StartsWith("csit:", StringComparison.Ordinal) => "已驗證員工",
        _ => "唯讀觀察者"
    };

    public static string SubjectShort(string subject) => subject switch
    {
        "dev-engineer" => "工程師",
        "dev-reviewer" => "審核者",
        "dev-acceptance" => "RD 驗收",
        "dev-release" => "結案授權",
        var s when !string.IsNullOrEmpty(s) && s.StartsWith("csit:", StringComparison.Ordinal) => "員工",
        _ => "觀察者"
    };

    public static string Category(string category) => category switch
    {
        "MustFix" => "必須修正",
        "SuggestedImprovement" => "建議改善",
        "PassRecommendation" => "未見阻擋問題",
        _ => "資料不足，需補充"
    };

    public static string Severity(string severity) => severity switch
    {
        "Critical" => "嚴重（必須修正）",
        "High" => "高優先（必須修正）",
        "Medium" => "中優先（建議修正）",
        "Low" => "低優先（建議改善）",
        _ => "參考觀察"
    };

    public static string SeverityTone(string severity) => severity switch
    {
        "Critical" or "High" => "danger",
        "Medium" => "amber",
        _ => "neutral"
    };

    public static string Certainty(string certainty) => certainty switch
    {
        "Verified" => "有明確程式碼依據",
        "Inferred" => "AI 推論，待工程師核對",
        _ => "待補充確認"
    };

    public static string Stage(string stage) => stage switch
    {
        "Gate1" or "DesignBaseline" => "開發前設計",
        "Gate2" => "程式品質審查",
        "Gate3" => "RD 使用驗收",
        "FinalRelease" => "授權人工結案",
        _ => stage
    };

    public static string Decision(string decision) => decision switch
    {
        "Approved" => "人工確認通過",
        "ChangesRequested" => "退回修正",
        _ => "未通過"
    };

    public static string ProgressTone(string progress) => progress switch
    {
        "已結案（DEV）" => "success",
        "程式需要修正" or "程式資料待補充" or "需求待補充" => "danger",
        "品質待人工確認" or "等待使用驗收" or "等待授權結案" or "設計待確認" => "amber",
        "開發中" => "info",
        _ => "neutral"
    };

    public static string Reason(string value)
    {
        try
        {
            using var doc = JsonDocument.Parse(value);
            return doc.RootElement.TryGetProperty("reason", out var reason)
                ? reason.GetString() ?? value
                : value;
        }
        catch (JsonException)
        {
            return value;
        }
    }

    public static string Artifact(string kind) => kind switch
    {
        "Requirement" => "需求說明書",
        "FlowDiagram" => "流程圖",
        "ArchitectureDiagram" => "系統架構圖",
        "UiSketch" => "UI 草圖／畫面",
        "AiOutput" => "AI 分析紀錄",
        _ => "技術文件"
    };

    public static string FormatLocator(string locator) =>
        Regex.Replace(locator, @"[0-9a-fA-F]{24,64}", m => m.Value[..8] + "…");

    public static string ProgressDisplay(string progress) => progress switch
    {
        "設計已確認（DEV）" => "設計已確認",
        "已結案（DEV）" => "已結案",
        _ => progress
    };
}
