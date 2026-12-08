using System.Collections.Immutable;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AI.SQG.Adapters.Abstractions;
using AI.SQG.SharedKernel;

namespace AI.SQG.Adapters.Disabled;

public sealed record DgxAiConfig(
    bool Enabled,
    string Provider,
    string Endpoint,
    string Protocol,
    string TextModel,
    string VisionModel,
    string CodeModel,
    string[] AllowedModels,
    string? CredentialDpapiFile,
    int TimeoutSeconds,
    int MaxInputBytes,
    int MaxImageBytes);

// Local private/Tailscale DGX Ollama DEV adapter only.
// Strictly blocks :cloud models, public internet endpoints, credential logging, and automatic approvals.
public sealed class DgxOllamaAiAnalysis : IAiAnalysis
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };
    private static readonly HashSet<string> SourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs",".razor",".py",".js",".ts",".tsx",".sql",".ps1",".cpp",".h",".java",".json",".xml",".md",".txt",".yml",".yaml"
    };
    private static readonly Regex SecretPattern = new(
        @"(?i)(password|passwd|pwd|api[_-]?key|client[_-]?secret|bearer\s+token)\s*([:=])\s*([""']?)([^""'\r\n]{3,})\3",
        RegexOptions.Compiled);

    private readonly IArtifactStore store;
    private readonly DgxAiConfig config;
    private readonly HttpClient http;
    private readonly string? bearerToken;

    public DgxOllamaAiAnalysis(IArtifactStore store, DgxAiConfig config, HttpMessageHandler? handler = null, string? repositoryRoot = null)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.config = ValidateConfig(config);
        if (!string.IsNullOrWhiteSpace(this.config.CredentialDpapiFile))
        {
            if (string.IsNullOrWhiteSpace(repositoryRoot) || !OperatingSystem.IsWindows())
                throw new InvalidOperationException("DPAPI credential reference requires Windows repository root.");
            bearerToken = LoadDpapiSecret(repositoryRoot, this.config.CredentialDpapiFile);
        }
        http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(Math.Min(600, Math.Max(this.config.TimeoutSeconds, 300)));
    }

    public AiAvailability Availability => new(true, true, [])
    {
        Provider = config.Provider,
        TextModel = config.TextModel,
        VisionModel = config.VisionModel,
        CodeModel = config.CodeModel,
        LocalOnly = true
    };

    public static IAiAnalysis CreateFromLocalConfig(string repositoryRoot, bool isDevelopment, IArtifactStore store)
    {
        if (!isDevelopment || !OperatingSystem.IsWindows())
            return new UnavailableAiAnalysis();
        var configPath = Path.Combine(repositoryRoot, "artifacts/local-secrets/ai-service.dev.json");
        if (!File.Exists(configPath))
            return new UnavailableAiAnalysis();
        try
        {
            var raw = File.ReadAllText(configPath, Encoding.UTF8);
            var cfg = JsonSerializer.Deserialize<DgxAiConfig>(raw, JsonOptions);
            if (cfg is null || !cfg.Enabled)
                return new UnavailableAiAnalysis();
            return new DgxOllamaAiAnalysis(store, cfg, null, repositoryRoot);
        }
        catch
        {
            return new UnavailableAiAnalysis();
        }
    }

    public static DgxAiConfig ValidateConfig(DgxAiConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!config.Enabled) throw new InvalidOperationException("DGX AI config is disabled.");
        Contract.Text(config.Provider);
        Contract.Text(config.Endpoint);
        if (!string.Equals(config.Protocol, "ollama-chat", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only ollama-chat local protocol is supported.");
        if (!Uri.TryCreate(config.Endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new ArgumentException("Invalid DGX endpoint URI.");
        if (!IsAllowedPrivateHost(uri.Host))
            throw new UnauthorizedAccessException("Public or non-private AI endpoints are strictly forbidden.");
        if (config.AllowedModels is null || config.AllowedModels.Length == 0)
            throw new ArgumentException("Explicit local model allowlist is required.");
        var allowSet = new HashSet<string>(config.AllowedModels.Select(m => m.Trim()), StringComparer.OrdinalIgnoreCase);
        foreach (var model in allowSet) ValidateLocalModelName(model);
        ValidateLocalModelName(config.TextModel);
        ValidateLocalModelName(config.VisionModel);
        ValidateLocalModelName(config.CodeModel);
        if (!allowSet.Contains(config.TextModel) || !allowSet.Contains(config.VisionModel) || !allowSet.Contains(config.CodeModel))
            throw new UnauthorizedAccessException("Configured models must be present in the local allowlist.");
        if (config.TimeoutSeconds is < 5 or > 600)
            throw new ArgumentException("TimeoutSeconds must be between 5 and 600.");
        if (config.MaxInputBytes is < 1024 or > 2 * 1024 * 1024)
            throw new ArgumentException("MaxInputBytes out of safe bounds.");
        if (config.MaxImageBytes is < 1024 or > 10 * 1024 * 1024)
            throw new ArgumentException("MaxImageBytes out of safe bounds.");
        return config with { Endpoint = config.Endpoint.TrimEnd('/') };
    }

    public static bool IsAllowedPrivateHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase)) return true;
        if (!IPAddress.TryParse(host, out var ip)) return false;
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127); // Tailscale CGNAT 100.64.0.0/10
    }

    public static void ValidateLocalModelName(string model)
    {
        Contract.Text(model);
        var lower = model.Trim().ToLowerInvariant();
        if (lower.Contains(":cloud") || lower.Contains("cloud") || lower.Contains("trigger/") ||
            lower.Contains("ttl.sh/") || lower.Contains("http://") || lower.Contains("https://") ||
            lower.Contains("ollama.com") || lower.Any(char.IsWhiteSpace))
            throw new UnauthorizedAccessException("Cloud or untrusted remote model references are forbidden.");
    }

    public async Task<AdapterResult> AnalyzeAsync(AiAnalysisRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var hasImage = request.Inputs.Any(i => i.Kind == AiInputKind.Image && IsRasterImage(i.MediaType));
        var selectedModel = request.Task == AiAnalysisTask.CodeReview
            ? config.CodeModel
            : hasImage ? config.VisionModel : config.TextModel;
        ValidateLocalModelName(selectedModel);

        try
        {
            var (systemPrompt, userPrompt, images, sentRasterImages, unparsedVisualFiles) = BuildPromptPayload(request);
            const int maxAttempts = 2;
            string usedModel = selectedModel;
            List<AiObservation>? observations = null;
            AiDesignBlueprint? blueprint = null;
            AiDesignQualityReport? qualityGate = null;
            string? lastFormatIssue = null;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                var attemptSystemPrompt = attempt == 1
                    ? systemPrompt
                    : systemPrompt + "\n\n【受控精簡重試模式】前次回應因長度遭截斷或 JSON 未閉合。本次請嚴格精簡：observations 最多 2 項（每項 1 句）、每個陣列元素精煉至 1 句以內、模組與問題各保留最關鍵項目，務必輸出完整且合法閉合的單一 JSON 物件，不可超長截斷。";

                var payload = new Dictionary<string, object?>
                {
                    ["model"] = selectedModel,
                    ["stream"] = false,
                    ["think"] = false,
                    ["format"] = "json",
                    ["options"] = new Dictionary<string, object>
                    {
                        ["temperature"] = 0,
                        ["num_predict"] = request.Task is AiAnalysisTask.Design or AiAnalysisTask.DesignQualityGate ? 8192 : 2048
                    },
                    ["messages"] = new object[]
                    {
                        new Dictionary<string, object?> { ["role"] = "system", ["content"] = attemptSystemPrompt },
                        images.Count > 0
                            ? new Dictionary<string, object?> { ["role"] = "user", ["content"] = userPrompt, ["images"] = images }
                            : new Dictionary<string, object?> { ["role"] = "user", ["content"] = userPrompt }
                    }
                };

                using var req = new HttpRequestMessage(HttpMethod.Post, $"{config.Endpoint}/api/chat")
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrEmpty(bearerToken))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

                using var resp = await http.SendAsync(req, cancellationToken);
                var body = await resp.Content.ReadAsStringAsync(cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                        config.Provider, selectedModel, request.InputDigest, null,
                        $"DGX AI 分析失敗：模型服務回應 HTTP {(int)resp.StatusCode}（未寫入假結論，請確認 DGX 服務狀態後重試）。");
                }

                using var doc = JsonDocument.Parse(body);
                usedModel = doc.RootElement.TryGetProperty("model", out var mp) && mp.ValueKind == JsonValueKind.String
                    ? mp.GetString() ?? selectedModel : selectedModel;
                var doneReason = doc.RootElement.TryGetProperty("done_reason", out var drp) && drp.ValueKind == JsonValueKind.String
                    ? drp.GetString() ?? "" : "";
                var content = doc.RootElement.TryGetProperty("message", out var msg) &&
                              msg.TryGetProperty("content", out var cp) && cp.ValueKind == JsonValueKind.String
                    ? cp.GetString() ?? "" : "";

                if (string.Equals(doneReason, "length", StringComparison.OrdinalIgnoreCase))
                {
                    lastFormatIssue = "模型輸出達長度上限而截斷（done_reason=length）";
                    if (attempt < maxAttempts) continue;
                    return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                        config.Provider, usedModel, request.InputDigest, null,
                        "DGX AI 輸出格式不完整：模型回應達輸出上限遭截斷（已執行受控重試仍未閉合），系統未採用不完整結果，請稍後重試。");
                }

                try
                {
                    (observations, blueprint, qualityGate) = ParseAndValidateResponse(request, content, sentRasterImages, unparsedVisualFiles);
                    break;
                }
                catch (JsonException)
                {
                    lastFormatIssue = "模型輸出 JSON 格式不合法或未完整閉合";
                    if (attempt < maxAttempts) continue;
                    return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                        config.Provider, usedModel, request.InputDigest, null,
                        "DGX AI 輸出格式不完整：模型回應 JSON 格式不合法或未完整閉合（已執行受控重試仍未通過驗證），系統未採用不完整結果，請稍後重試。");
                }
            }

            if (observations is null)
            {
                return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                    config.Provider, usedModel, request.InputDigest, null,
                    $"DGX AI 輸出格式不完整：{lastFormatIssue ?? "未能取得合法結構化結果"}（未寫入假結論，請稍後重試）。");
            }

            var validated = new AiAnalysisOutput(request, request.InputDigest, config.Provider, usedModel, observations);
            var report = new AiAnalysisReport(
                validated.SchemaVersion,
                validated.InputDigest,
                validated.Provider,
                validated.ModelVersion,
                request.Task,
                DateTimeOffset.UtcNow,
                validated.Observations.ToArray())
            {
                DesignBlueprint = blueprint,
                QualityGate = qualityGate,
                InputDigests = request.Inputs.Select(x => x.ContentDigest).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            };

            var bytes = JsonSerializer.SerializeToUtf8Bytes(report);
            var artifactId = Guid.NewGuid();
            var key = store.Put(request.Project.Value, request.CorrelationId, artifactId, ".json", bytes);
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var modCount = blueprint?.SuggestedModules.Length ?? 0;
            var qCount = blueprint?.ClarifyingQuestions.Length ?? 0;
            var summary = request.Task switch
            {
                AiAnalysisTask.CodeReview => $"DGX 本機模型 {usedModel} 已完成程式碼審查（共 {report.Observations.Length} 項觀察；僅供人工參考，不具核准效力）。",
                AiAnalysisTask.DesignQualityGate => $"DGX 本機模型 {usedModel} 已完成設計品質 Gate 審查（判定：{qualityGate?.Verdict ?? "NEEDS_REVISION"}；模組重疊 {qualityGate?.ModuleOverlaps.Length ?? 0} 項、回答矛盾 {qualityGate?.AnswerConsistencyFindings.Count(x => x.FindingType != "Consistent") ?? 0} 項、規格缺漏 {qualityGate?.SpecGaps.Length ?? 0} 項）。",
                _ => $"DGX 本機模型 {usedModel} 已完成{(sentRasterImages > 0 ? "多模態設計與流程圖視覺分析" : "需求與架構設計分析")}（共 {report.Observations.Length} 項觀察、{modCount} 項建議模組、{qCount} 題待確認提問；僅供工程師編修參考，不具核准效力）。"
            };

            return new AdapterResult(
                request.CorrelationId,
                AdapterStatus.Completed,
                "DGX-OLLAMA-LOCAL",
                config.Provider,
                usedModel,
                request.InputDigest,
                digest,
                summary,
                [new AdapterArtifact(new ArtifactLocation("phase1-dev", key), "application/json", report.SchemaVersion, digest)]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                config.Provider, selectedModel, request.InputDigest, null,
                "DGX AI 服務無法連線：無法連上本機 DGX 模型服務，請確認內網連線與服務狀態後重試（未寫入假結論）。");
        }
        catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException)
        {
            return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                config.Provider, selectedModel, request.InputDigest, null,
                $"DGX AI 分析逾時：模型回應超過時限（超過 {(int)http.Timeout.TotalSeconds} 秒），請確認 DGX 負載後重試（未寫入假結論）。");
        }
        catch (JsonException)
        {
            return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                config.Provider, selectedModel, request.InputDigest, null,
                "DGX AI 輸出格式不完整：回應內容非合法 JSON，系統未採用不完整結果，請稍後重試。");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                config.Provider, selectedModel, request.InputDigest, null,
                $"DGX AI 分析失敗：{ex.GetType().Name}（未寫入假結論，請確認輸入內容與 DGX 服務狀態後重試）。");
        }
    }

    private (string SystemPrompt, string UserPrompt, List<string> Images, int SentRasterImages, List<string> UnparsedVisualFiles) BuildPromptPayload(AiAnalysisRequest request)
    {
        var sb = new StringBuilder();
        var images = new List<string>();
        var unparsedVisualFiles = new List<string>();
        var remaining = config.MaxInputBytes;
        var projectPrefix = request.Project.Value.ToString("D") + "/";

        sb.AppendLine("以下是受控輸入清單（引用時必須使用精確的 inputId）：");
        foreach (var input in request.Inputs)
        {
            if (input.Location.StoreId != "phase1-dev" || !input.Location.ObjectKey.StartsWith(projectPrefix, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("Artifact location is outside the authorized project scope.");
            var bytes = store.Read(input.Location.ObjectKey, input.ContentDigest);

            sb.AppendLine($"\n--- INPUT inputId={input.Id} kind={input.Kind} mediaType={input.MediaType} readStatus={input.ReadStatus} ---");
            if (input.Kind == AiInputKind.Image && IsRasterImage(input.MediaType))
            {
                if (bytes.Length <= config.MaxImageBytes && images.Count < 4)
                {
                    images.Add(Convert.ToBase64String(bytes));
                    sb.AppendLine($"[已附加第 {images.Count} 張點陣流程圖／架構圖（{input.MediaType}，{bytes.Length} bytes）供 Vision 模型直接判讀。請逐一辨識圖中所有節點與名稱、箭頭執行順序、判斷條件與分支、輸入／輸出、外部系統交互、異常缺漏流程與可簡化步驟；看不清楚之處請明確列入 unclearItems；圖片判讀 certainty 必須為 Inferred。]");
                }
                else
                {
                    unparsedVisualFiles.Add($"{Path.GetFileName(input.Location.ObjectKey)}（超過圖片大小或數量上限，未視覺判讀）");
                    sb.AppendLine("[圖片超過大小或數量上限，未傳送圖片內容，不可假稱已完成視覺判讀，請列入 unclearItems／openQuestionsAndRisks 並標記 InsufficientInformation。]");
                }
            }
            else if (input.Kind == AiInputKind.Image)
            {
                unparsedVisualFiles.Add($"{Path.GetFileName(input.Location.ObjectKey)}（{input.MediaType} 非點陣圖，未進行視覺判讀）");
                sb.AppendLine($"[此附件為 {input.MediaType}（非 PNG/JPG 點陣圖），未送交 Vision 模型視覺判讀；嚴禁假稱已完成圖像辨識或憑空猜測節點，請於 flowchart.unclearItems 與 openQuestionsAndRisks 明確註明。]");
            }
            else if (IsBinaryDocument(input.MediaType))
            {
                if (input.ReadStatus != "ReadSuccess")
                    unparsedVisualFiles.Add($"{Path.GetFileName(input.Location.ObjectKey)}（{input.MediaType} 僅擷取文字層或含內嵌圖形，未經視覺判讀）");
                sb.AppendLine($"[此為二進位文件（{input.MediaType}，readStatus={input.ReadStatus}）；已擷取之文字內容已包含於上下文快照中，圖像與版面語意未進行視覺判讀，嚴禁假稱已視覺解析 PDF/DOCX 圖形。]");
            }
            else if (input.Kind == AiInputKind.SourceCode && input.MediaType.Contains("zip", StringComparison.OrdinalIgnoreCase))
            {
                var extracted = ReadControlledZipForPrompt(bytes, remaining);
                remaining = Math.Max(0, remaining - Encoding.UTF8.GetByteCount(extracted));
                sb.AppendLine(extracted);
            }
            else
            {
                var text = DecodeSafeUtf8(bytes, remaining);
                text = MaskSecrets(text);
                remaining = Math.Max(0, remaining - Encoding.UTF8.GetByteCount(text));
                sb.AppendLine(text);
            }
        }

        var systemPrompt = request.Task == AiAnalysisTask.CodeReview
            ? """
              你是企業軟體品質治理平台（AI-SQG）的本機 AI 程式碼審查顧問。你的輸出僅供人工審核者參考，絕對不代表正式核准。
              請嚴格比對「開發前確認設計（DesignBasis）」與「提交原始碼（SourceCode）」，檢查：
              1. 設計一致性與模組職責是否符合開發設計依據
              2. 資訊安全風險（SQL Injection、命令注入、路徑穿越、憑證外洩、未驗證輸入、權限缺口）
              3. 錯誤處理、資源釋放、邊界條件與維護性／重複實作
              請以繁體中文輸出**嚴格 JSON**（不要加 Markdown 圍欄或額外文字），格式如下：
              {
                "observations": [
                  {
                    "topic": "簡短主題",
                    "conclusion": "具體發現與依據說明",
                    "severity": "Informational|Low|Medium|High|Critical",
                    "certainty": "Verified|Inferred|InsufficientInformation",
                    "citations": [
                      { "inputId": "必須是上方清單中的確切 GUID", "locator": "檔案路徑:第N行 或 設計章節" }
                    ],
                    "improvement": "具體可執行的改善建議"
                  }
                ]
              }
              規則：不可憑空捏造未出現的程式碼；資訊不足請標註 InsufficientInformation；必須至少提供 2 項具體觀察。
              """
            : request.Task == AiAnalysisTask.DesignQualityGate
            ? """
              你是企業軟體品質治理平台（AI-SQG）的「AI 設計品質 Gate 與模組化審查顧問」。你的任務不是重寫需求摘要，而是以資深系統架構師的嚴謹證據標準，審查輸入中的：原始需求、流程圖判讀結果（含既有失敗恢復回圈）、工程師問答紀錄、已選模組清單、設計說明與授權目錄範圍。
              【嚴格證據與審查規則】
              1. **區分事實、AI 技術解法、AI 建議與真正業務阻擋（嚴禁靠假設或技術問題拉高阻擋等級）**：
                 - `DefinedFact`（原始需求／流程圖已明確定義的事實）：**若流程圖已繪製失敗處理、人工檢查後返回、重新輸入設定或重新選取失敗項目重測等回圈（見 `flowchartAnalysis.recoveryAndLoopPaths` 或 `decisionBranches`），絕不可判定異常恢復流程完全缺失，亦不可強制要求額外增加「自動重試」來阻擋封存！** 同時必須嚴格遵守圖中硬體與介面歸屬。
                 - `AiResolvedTechnical`（AI 自行以通用技術知識可解決的技術問題，見 `resolvedTechnicalItems`，如標準語法、協定原理、工具參數或一般實作方式）：**絕不得列為使用者未回答造成的阻擋！一律設 `isBlocking=false`。**
                 - `AiRecommendedPendingAdoption`（AI 推薦但尚未採納的技術設計方案，如同步機制、架構分層或優化建議）：**一律設 `isBlocking=false`（列為建議改善）**；同時注意，若使用者勾選「由 AI 建議」，不得自動認定所有業務假設皆已確認，必須明確揭露待核對的業務假設。
                 - `AiHypothesisOrRisk`（AI 推論或風險假設，例如在尚未確認是否並行操作前假設需要互斥鎖）：**一律設 `isBlocking=false`、`severity="Low"` 或 `"Medium"`（列為建議改善）**。
                 - `UserDecisionRequired`（真正需要使用者決定的關鍵業務／操作決策，如多個作業點依序或並行執行、關鍵業務規則、權限範圍或驗收門檻，且原始資料確實無法判斷）：若尚未決定且直接影響核心開發實作，設 `isBlocking=true`（維持 Fail-Closed）；否則列為 `UnresolvedRequirement`（`isBlocking=false`）。
                 - `UnresolvedRequirement`（不影響核心設計的待確認事項，例如非阻擋細節或「由 AI 建議」之次要假設）：設 `isBlocking=false` 列為待確認。
                 - `MissingMandatorySpec`（確實阻礙開發的重大缺漏，例如無法實作的必要介面契約、核心能力遺漏或版本衝突）：設 `isBlocking=true`、`severity="High"` 或 `"Critical"`，並附上具體證據來源與修正方式。
              2. **模組化深度審查（絕不可只看模組名稱字串是否相同）**：綜合比較已選模組的「實際職責、I/O 契約、相依方向、在流程圖負責的節點」，精準找出：
                 - Duplicate（功能重複）、Overlap（職責重疊）、BoundaryCrossover（編排層包辦底層執行／工具呼叫，標記 High）、CircularDependency（循環相依，標記 High）、OverSplit（過度拆分）或 MissingCapability（缺少必要模組責任）。
                 - 若設計中並無重複與邊界衝突，不可硬湊問題；每個發現必須引用具體模組名稱與流程節點。
              3. **模組化建議必須「自我一致」且保留完整功能承接對照（handoffMappings）**：
                 - `mergeSuggestions` 中每個 `targetModuleName` 與 `splitSuggestions` 中每個 `targetModules` 成員，**必須實際出現在 `normalizedModules` 清單中**，絕不可建議拆出某模組卻遺漏於最終清單！
                 - **強制產出 `consolidationPlan.handoffMappings`**：針對輸入 `selectedModules` 中的**每一個原模組**，明確列出其處置（`Keep|Merge|Split|Replace`）、對應之 `targetModules`（必須存在於 `normalizedModules`）、承接的具體職責與理由，確保任何核心需求能力不會在正規化過程中默默遺失！
                 - `normalizedModules`（2～6 個模組）不可有重複職責、不可有循環相依，且必須涵蓋需求與流程圖中的每個主要功能。
                 - 絕不可因授權目錄為空就擅自假設企業既有 API 不存在或全部必須新開發！
              3.5 **核心功能覆蓋檢查（capabilityCoverageFindings，依本案實際需求與流程圖動態比對）**：
                 - 從本案實際需求文字與流程圖節點／分支／外部交互／輸入輸出中，萃取出所有必要核心能力（例如初始化與連線、關鍵驗證檢查、各外部工具／協定實際執行、量測或核心運算、配置管理、資料結果持久化與報表等——**僅依本案實際需求萃取，絕不套用固定清單**），逐一核對目前採納的 `selectedModules` 是否都有明確實作模組承接：
                   - `Covered`：目前採納的模組於實際職責與 I/O 契約中確實涵蓋該能力（**不可僅因模組名稱不同就誤判為遺漏**！）。
                   - `Missing` 或 `Partial`：核心必要能力在 `selectedModules` 中找不到具體實作承接者（**重要原則：抽象的共用調度／編排模組不等於具體外部工具／硬體／協定執行模組！**若流程圖要求具體工具或硬體操作，而目前只選中調度模組卻遺漏實作模組，或有重要能力停留在 `unselectedCandidateModules` 未採納，必須標記 `Missing` 且 `isBlocking=true`，列為 `NEEDS_REVISION`）。
              4. **嚴格四類問答分類（answerConsistencyFindings）**：
                 - 針對輸入中每一筆 (questionKey, questionText, engineerAnswer) 完整保留原問題文字、原回答與來源，先判定切題性（`Unresolved`／`OffTopic`／`Consistent`），若同時存在跨來源版本或規則衝突則**額外再列一筆 `Conflict`**（不可因已列出 `Conflict` 而省略 `OffTopic`！）：
                   (a) `Unresolved`：工程師回答「待確認／不知道／尚未決定／未定／空白」等未決定內容（**絕不可誤判為 `OffTopic`！**）。
                   (b) `OffTopic`：明顯答非所問（回答與問題主題完全無關，阻擋封存）。
                   (c) `Conflict`：與原始需求、流程圖節點（含版本號、協定、工具型號、規則或門檻數值）或其他回答存在衝突（即使該題同時為 `OffTopic`，只要出現跨來源版本或規則衝突，必須額外列出一筆 `Conflict` 並於 `conflictingSources` 同時列出雙邊原文來源，**嚴禁 AI 自行猜測正確版本**，阻擋封存）。
                   (d) `Consistent`：已明確切題回答且與需求、流程圖無衝突。
              5. **嚴格且公平的品質 Gate 判定（verdict）**：
                 - `NEEDS_REVISION`：確實存在任一實質阻擋項（High/Critical 模組重複／重疊／邊界衝突／循環相依、或任一 `OffTopic`／`Conflict`、或任一 `isBlocking=true` 的 `MissingMandatorySpec`／阻擋級 `UnresolvedRequirement`）。絕不可為了放行而降低實質門檻或強制輸出 PASS！
                 - `REVIEW_REQUIRED`：無上述實質阻擋項，但存在非阻擋的 `Unresolved` 待確認項目、`AiHypothesisOrRisk` 建議改善或低／中風險提醒。
                 - `PASS`：規格完整、模組無重複與邊界衝突、回答切題一致且無待確認風險。
              6. 請精煉輸出且避免重複列出相同問題（observations 2～3 則，每個欄位 1～2 句），確保輸出完整合法閉合的單一 JSON 物件。

              請以繁體中文輸出**嚴格 JSON**（不要加 Markdown 圍欄或額外文字），格式如下：
              {
                "observations": [
                  {
                    "topic": "審查重點主題",
                    "conclusion": "精煉核心審查結論（1～2 句）",
                    "severity": "Informational|Low|Medium|High|Critical",
                    "certainty": "Verified|Inferred|InsufficientInformation",
                    "citations": [{ "inputId": "上方清單中的確切 GUID", "locator": "模組名稱／流程節點／問答編號" }],
                    "improvement": "具體修正動作（1 句）"
                  }
                ],
                "qualityGate": {
                  "verdict": "PASS|NEEDS_REVISION|REVIEW_REQUIRED",
                  "verdictSummary": "整體設計品質判定摘要（2～3 句）",
                  "blockingReasons": ["若為 NEEDS_REVISION，精簡列出不重複的核心阻擋原因"],
                  "moduleOverlaps": [
                    {
                      "severity": "Low|Medium|High|Critical",
                      "involvedModules": ["模組A", "模組B"],
                      "overlapType": "Duplicate|Overlap|BoundaryCrossover|CircularDependency|OverSplit|MissingCapability",
                      "reason": "依實際職責、I/O 與流程節點說明問題",
                      "evidenceSource": "引用模組契約或流程圖節點",
                      "suggestedAction": "具體合併、拆分或釐清建議"
                    }
                  ],
                  "consolidationPlan": {
                    "keepModules": ["建議保留且存在於 normalizedModules 的模組名稱"],
                    "mergeSuggestions": [
                      {
                        "sourceModules": ["原模組1", "原模組2"],
                        "targetModuleName": "建議合併後模組名稱（必須存在於 normalizedModules）",
                        "primaryResponsibility": "合併後的唯一主要職責",
                        "reason": "合併理由與消除的重疊"
                      }
                    ],
                    "splitSuggestions": [
                      {
                        "sourceModule": "過大或混雜之原模組",
                        "targetModules": ["拆分模組A（必須存在於 normalizedModules）", "拆分模組B（必須存在於 normalizedModules）"],
                        "reason": "拆分理由"
                      }
                    ],
                    "unifiedResourceManagement": "設備／共享資源管理邊界說明（若尚未確認是否並行，先註明前提條件，勿假設過度複雜鎖定）",
                    "handoffMappings": [
                      {
                        "sourceModuleName": "原已選模組名稱",
                        "disposition": "Keep|Merge|Split|Replace",
                        "targetModules": ["承接之正規化模組名稱（必須存在於 normalizedModules）"],
                        "coveredResponsibilities": "由目標模組承接之具體職責",
                        "reason": "保留／合併／拆分／替換理由"
                      }
                    ],
                    "normalizedModules": [
                      {
                        "name": "正規化後具體模組名稱",
                        "uniqueResponsibility": "唯一主要職責（1 句）",
                        "interfaceContract": "明確 I/O 契約、資料格式與錯誤碼（1 句）",
                        "dependencies": "單向相依目標（不可循環相依）",
                        "splitRationale": "拆分與不應過度拆分理由",
                        "reuseVerificationStatus": "授權目錄查證狀態（未查得須標註待人工查證，不可假設企業 API 不存在）",
                        "classification": "Internal|SharedCandidate"
                      }
                    ]
                  },
                  "capabilityCoverageFindings": [
                    {
                      "capabilityName": "本案需求／流程圖之核心必要能力名稱",
                      "sourceEvidence": "對應流程圖節點或原始需求段落",
                      "coverageStatus": "Covered|Partial|Missing",
                      "coveredByModules": ["實際承接此能力的已採納模組名稱（Missing 時為空陣列）"],
                      "reason": "說明已由哪個模組承接，或為何認定遺漏（調度不等於執行；若有未採納候選模組可提醒檢視）",
                      "isBlocking": false
                    }
                  ],
                  "answerConsistencyFindings": [
                    {
                      "questionKey": "原問答 key",
                      "questionText": "完整原始問題文字",
                      "engineerAnswer": "工程師實際回答原文",
                      "findingType": "Unresolved|OffTopic|Conflict|Consistent",
                      "severity": "Informational|Low|Medium|High|Critical",
                      "explanation": "為何歸類為 Unresolved／OffTopic／Conflict／Consistent",
                      "conflictingSources": ["來源1（如流程圖節點原文）", "來源2（如工程師回答原文）"],
                      "suggestedResolution": "要求工程師確認或選擇的具體動作（禁止 AI 自行猜測版本）"
                    }
                  ],
                  "specGaps": [
                    {
                      "category": "InterfaceContract|DataFormat|ErrorHandling|PassFailCriteria|DeviceResourceSafety|PermissionSecurity|AcceptanceTest|ReuseVerification",
                      "evidenceBasis": "MissingMandatorySpec|UserDecisionRequired|UnresolvedRequirement|AiResolvedTechnical|AiRecommendedPendingAdoption|AiHypothesisOrRisk|DefinedFact",
                      "severity": "Low|Medium|High|Critical",
                      "title": "項目名稱",
                      "blockingReason": "依據實際證據說明影響（禁止僅憑假設拉高嚴重度）",
                      "concreteFix": "具體可執行之修改或確認方式",
                      "evidenceSource": "對應原始需求段落、流程圖節點或問答來源",
                      "isBlocking": true
                    }
                  ],
                  "reuseVerificationAssessment": "依據授權目錄範圍的誠實重用查證說明（未查得不等於公司不存在）",
                  "engineerNextActions": ["具體修正步驟 1", "具體修正步驟 2"]
                }
              }
              """
            : """
              你是企業軟體品質治理平台（AI-SQG）的「通用智慧架構師與需求設計引導顧問」（本機 DGX 推論），適用所有軟體開發領域（桌面程式、Web 系統、API 與後端服務、設備控制與自動化、資料分析與報表、企業簽核與工作流程等）。
              你的定位是**協助工程師理解需求、主動先解決技術問題並比較架構方案、只在真正存在業務／操作歧義時提出白話選擇題**——絕不是技術考試平台，也不是硬湊題數的問卷系統！你的推薦設計僅供參考，不得冒充已核准的使用者需求。

              【一、先解題，再提問：五大發現分類（嚴格遵守）】
              請將所有分析發現精準歸類，而非全部丟給使用者回答：
              - A. `knownFacts`（已知事實）：原始需求、流程圖、附件或既有回答**已明確提供**的事實與規格，直接引用來源，**絕不可重複提問**！
              - B. `resolvedTechnicalItems`（AI 自行解決的技術知識）：常見程式語法、工具指令與參數、協定分層原理、標準設計模式、資料庫交易／分頁／編碼／驗證等一般工程實作方法，**由 AI 自行解釋並直接納入設計方案，絕不可拿來考使用者或列進 clarifyingQuestions！**
              - C. `recommendedDesigns`（AI 推薦設計與方案比較）：同步機制、架構分層、錯誤處理策略、介面抽象、模組化與資源管理等技術設計問題，**由 AI 主動提出推薦方案、替代方案比較、理由與待核對業務假設**，不得直接要求使用者自己設計技術架構！
              - D. `clarifyingQuestions`（真正需要使用者決定的業務／操作需求，**允許 0 題！**）：唯有原始資料無法判斷、且屬於真正的業務／操作選擇（例如：執行順序與模式——多個作業點或分支究竟是依序執行、同時執行還是由使用者手動選擇？注意：**流程圖畫出多個分支不代表一定同時執行，不可擅自假設！**——或是業務規則、異常時的人工介入界線、權限範圍、驗收門檻）時才提問。
                - 提問必備條件：**白話表達（不故意考技術術語）**、清楚說明為何影響設計（`whyNeeded`）、標明來源（`sourceReference`）、提供 **2～4 個互斥且完整的具體白話選項（`options`）**、提供 `aiSuggestedOption`（若使用者選「由 AI 建議」時採用的具體提案假設）與 `blocksConfirmation`（是否會直接影響核心開發）。
                - **嚴禁為了湊題數而發問！** 若原始資料與 AI 技術解法已涵蓋核心需求（或問題已有明確回答），`clarifyingQuestions` **必須輸出空陣列 `[]`（0 題）**！
              - E. `unresolvedItems`（尚無足夠證據且影響未明確之事項）：先分析影響範圍（`impactAnalysis`），只有確實涉及關鍵業務決策時才轉入 `clarifyingQuestions`（`escalatedToUserDecision: true`）。

              【二、流程圖視覺判讀與模組設計規範】
              1. 若有附加 PNG/JPG 流程圖，必須忠實從影像判讀並填寫 `designBlueprint.flowchart`：
                 - 在 `nodes` 保留關鍵方框／菱形原文（特別是軟體／工具版本號、參數、錯誤提示、點位與方向模式，不可概括省略）。
                 - 在 `executionSequence` 分列多條獨立路徑並標明分支與匯流點；在 `recoveryAndLoopPaths` 逐一獨立列出原圖已有的失敗返回／人工重測回圈（原圖已有者絕不可誤判為異常恢復完全缺失！）。
                 - 嚴格忠實還原硬體與介面歸屬，模糊無法辨識的箭頭與字跡絕不猜測，一律列入 `unclearItems`。
                 - 在 `observations` 建立一項 topic 為「流程圖／架構圖視覺判讀」（`certainty` 必須為 `Inferred`，引用圖片 `inputId`）。
              2. 若未附加 PNG/JPG（或附件為 SVG/PDF/DOCX），絕不可憑空捏造流程圖節點，須於 `flowchart.unclearItems` 誠實說明。
              3. `suggestedModules` 必須依本案實際需求量身設計 2～6 個單一職責模組，不可套用籠統模板；`reuseAssessment` 僅以授權目錄為查證範圍，未查得者標示「待人工查證，不可假設企業 API 不存在」。
              4. 請精煉輸出（`observations` 2～3 則，每欄位 1～2 句），確保輸出完整合法閉合的單一 JSON 物件。

              請以繁體中文輸出**嚴格 JSON**（不要加 Markdown 圍欄或額外文字），格式如下：
              {
                "observations": [
                  {
                    "topic": "簡短主題（2～3 則；若有流程圖，第一項須為「流程圖／架構圖視覺判讀」）",
                    "conclusion": "精煉核心結論（1～2 句）",
                    "severity": "Informational|Low|Medium|High|Critical",
                    "certainty": "Verified|Inferred|InsufficientInformation",
                    "citations": [{ "inputId": "上方清單中的確切 GUID", "locator": "需求段落／文件章節／流程圖節點" }],
                    "improvement": "具體可執行建議（1 句）"
                  }
                ],
                "designBlueprint": {
                  "requirementSummary": "精煉需求目標與範圍摘要（2～3 句）",
                  "userScenarios": "具體使用角色與實際操作情境（2～3 句）",
                  "questionDecisionSummary": "簡述本次五步提問判斷結論（例如：已於需求確認 N 項事實、AI 自行解決 M 項技術問題，僅剩 K 題關鍵業務決定／或無須額外提問 0 題）",
                  "knownFacts": [
                    { "topic": "已確認主題", "fact": "原始資料明確提供的事實或規則", "sourceReference": "需求段落／流程圖節點／既有回答" }
                  ],
                  "resolvedTechnicalItems": [
                    { "topic": "AI 自行解決之技術主題", "explanation": "白話技術原理解釋", "appliedApproach": "直接採用的標準實作方式", "sourceReference": "對應需求或流程節點" }
                  ],
                  "recommendedDesigns": [
                    { "topic": "架構／設計決策主題", "recommendedOption": "AI 推薦方案", "alternatives": ["替代方案1（適用情境）", "替代方案2（適用情境）"], "rationale": "為何推薦此方案", "businessAssumptions": ["待工程師核對的業務假設（非正式核准）"] }
                  ],
                  "unresolvedItems": [
                    { "topic": "資訊不足項目", "impactAnalysis": "影響範圍分析（是否影響核心開發）", "escalatedToUserDecision": false, "sourceReference": "來源" }
                  ],
                  "flowchart": {
                    "nodes": ["原圖節點原文（保留版本號、參數、錯誤提示與點位）"],
                    "executionSequence": ["路徑1完整步驟A → B → C", "路徑2完整步驟..."],
                    "decisionBranches": ["判斷條件：Yes 走 ...；No 走 ..."],
                    "recoveryAndLoopPaths": ["既有失敗恢復回圈：失敗節點 → 處置動作 → 返回目標節點"],
                    "inputsAndOutputs": ["輸入：...；輸出：...（標示各介面所屬設備／系統）"],
                    "externalInteractions": ["外部系統／設備互動（未確認者標註待查證）"],
                    "missingOrExceptionPaths": ["圖中真正未處理的異常或逾時路徑"],
                    "simplificationOpportunities": ["可減少重複操作或合併的步驟"],
                    "unclearItems": ["模糊無法辨識之箭頭／標籤或未視覺判讀檔案"]
                  },
                  "proposedWorkflowAndSimplification": "建議業務流程與操作簡化方案（精煉）",
                  "systemArchitectureAndDataFlow": "系統分層、元件交互、資料儲存與資料流向說明（精煉）",
                  "suggestedModules": [
                    {
                      "name": "具體模組名稱",
                      "responsibility": "核心單一職責（1 句）",
                      "interfaceContract": "明確輸入／輸出契約與錯誤回傳（1 句）",
                      "dependencies": "單向相依目標",
                      "splitRationale": "拆分與不應過度拆分理由",
                      "reuseAssessment": "授權目錄查證狀態（未查得標示待人工查證）",
                      "classification": "Internal|SharedCandidate"
                    }
                  ],
                  "reuseAndModularityAssessment": "整體拆分邊界與授權目錄查證範圍說明",
                  "securityPermissionsAndErrors": "權限隔離、輸入驗證、敏感資料防護、錯誤處理與復原機制",
                  "developmentTasks": ["具體開發工作項目 1", "具體開發工作項目 2"],
                  "acceptanceTests": ["正常情境測試：...", "異常情境測試：..."],
                  "openQuestionsAndRisks": ["待工程師核對之風險或未取得外部規格"],
                  "clarifyingQuestions": [
                    {
                      "id": "semantic_key",
                      "category": "UserDecisionRequired",
                      "question": "僅針對真正需要使用者決定的白話業務問題（若無必要提問，整個陣列必須為 [] 0 題！）",
                      "whyNeeded": "說明為何此業務選擇會影響系統行為或架構",
                      "sourceReference": "對應需求段落或流程圖節點",
                      "options": ["互斥具體選項A", "互斥具體選項B", "互斥具體選項C"],
                      "aiSuggestedOption": "若選「由 AI 建議」時採用的具體設計提案與假設",
                      "blocksConfirmation": true
                    }
                  ]
                }
              }
              """;

        return (systemPrompt, sb.ToString(), images, images.Count, unparsedVisualFiles);
    }

    private (List<AiObservation> Observations, AiDesignBlueprint? Blueprint, AiDesignQualityReport? QualityGate) ParseAndValidateResponse(
        AiAnalysisRequest request,
        string rawContent,
        int sentRasterImages,
        List<string> unparsedVisualFiles)
    {
        var cleaned = StripJsonFence(rawContent);
        using var doc = JsonDocument.Parse(cleaned);

        AiDesignBlueprint? blueprint = null;
        AiDesignQualityReport? qualityGate = null;

        if (request.Task == AiAnalysisTask.Design &&
            doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("designBlueprint", out var bpEl) &&
            bpEl.ValueKind == JsonValueKind.Object)
        {
            var concreteAnswered = ExtractConcreteAnsweredQuestions(request, store);
            blueprint = ParseDesignBlueprint(bpEl, sentRasterImages, unparsedVisualFiles, concreteAnswered);
        }

        if (request.Task == AiAnalysisTask.DesignQualityGate)
        {
            var qgEl = doc.RootElement.ValueKind == JsonValueKind.Object &&
                       doc.RootElement.TryGetProperty("qualityGate", out var qgProp) &&
                       qgProp.ValueKind == JsonValueKind.Object
                ? qgProp
                : doc.RootElement;
            if (qgEl.ValueKind != JsonValueKind.Object || (!qgEl.TryGetProperty("verdict", out _) && !qgEl.TryGetProperty("moduleOverlaps", out _) && !qgEl.TryGetProperty("specGaps", out _)))
                throw new JsonException("DesignQualityGate JSON missing qualityGate structure.");
            qualityGate = ParseDesignQualityReport(qgEl, request, store);
        }

        List<AiObservation> observations;
        try
        {
            observations = ParseObservations(request, doc.RootElement);
        }
        catch (JsonException) when (request.Task == AiAnalysisTask.DesignQualityGate && qualityGate is not null)
        {
            var defaultInput = request.Inputs.FirstOrDefault(x => x.Kind == AiInputKind.DocumentText)
                            ?? request.Inputs.FirstOrDefault(x => x.Kind == AiInputKind.Requirement)
                            ?? request.Inputs[0];
            observations =
            [
                new AiObservation(
                    $"設計品質 Gate 判定：{qualityGate.Verdict}",
                    Truncate(qualityGate.VerdictSummary, 4000),
                    qualityGate.Verdict == "NEEDS_REVISION" ? "High" : qualityGate.Verdict == "REVIEW_REQUIRED" ? "Medium" : "Informational",
                    "Inferred",
                    [new AiCitation(defaultInput.Id, defaultInput.ContentDigest, "設計品質 Gate 整體評估")],
                    Truncate(qualityGate.EngineerNextActions.FirstOrDefault() ?? "請依設計品質 Gate 審查結果逐項修正後重新檢查。", 1000))
            ];
        }

        // If raster images were sent, guarantee an Inferred visual observation citing an actual raster image exists.
        if (request.Task == AiAnalysisTask.Design && sentRasterImages > 0 && blueprint is not null)
        {
            var rasterInput = request.Inputs.FirstOrDefault(x => x.Kind == AiInputKind.Image && IsRasterImage(x.MediaType));
            if (rasterInput is not null && !observations.Any(o => o.Citations.Any(c => c.InputId == rasterInput.Id)))
            {
                var summary = blueprint.Flowchart.Nodes.Length > 0
                    ? "AI 視覺推論辨識節點：" + string.Join("、", blueprint.Flowchart.Nodes.Take(12))
                      + (blueprint.Flowchart.DecisionBranches.Length > 0 ? "；分支：" + string.Join("；", blueprint.Flowchart.DecisionBranches.Take(6)) : "")
                    : "已送交 Vision 模型判讀流程圖，但未能萃取出明確節點，請工程師核對原圖。";
                observations.Insert(0, new AiObservation(
                    "流程圖／架構圖視覺判讀",
                    Truncate(summary, 4000),
                    "Informational",
                    "Inferred",
                    [new AiCitation(rasterInput.Id, rasterInput.ContentDigest, "流程圖影像整體視覺判讀（AI 推論）")],
                    "請工程師逐項核對圖中節點、分支條件與異常路徑，並於確認前修正任何辨識誤差。"));
            }
        }

        return (observations, blueprint, qualityGate);
    }

    private static AiDesignQualityReport ParseDesignQualityReport(JsonElement qg, AiAnalysisRequest request, IArtifactStore store)
    {
        var overlaps = new List<AiModuleOverlapFinding>();
        if (qg.TryGetProperty("moduleOverlaps", out var ovEl) && ovEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in ovEl.EnumerateArray().Take(15))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var reason = GetStr(item, "reason", "detail", "description");
                if (string.IsNullOrWhiteSpace(reason)) continue;
                var rawType = (GetStr(item, "overlapType", "type", "category") ?? "Overlap").Trim();
                var overlapType = rawType switch
                {
                    "Duplicate" or "Overlap" or "BoundaryCrossover" or "CircularDependency" or "OverSplit" or "MissingCapability" => rawType,
                    _ when rawType.Contains("dup", StringComparison.OrdinalIgnoreCase) => "Duplicate",
                    _ when rawType.Contains("circ", StringComparison.OrdinalIgnoreCase) => "CircularDependency",
                    _ when rawType.Contains("cross", StringComparison.OrdinalIgnoreCase) || rawType.Contains("bound", StringComparison.OrdinalIgnoreCase) => "BoundaryCrossover",
                    _ when rawType.Contains("split", StringComparison.OrdinalIgnoreCase) => "OverSplit",
                    _ when rawType.Contains("miss", StringComparison.OrdinalIgnoreCase) => "MissingCapability",
                    _ => "Overlap"
                };
                overlaps.Add(new AiModuleOverlapFinding(
                    NormalizeSeverity(GetStr(item, "severity")),
                    GetStrArray(item, "involvedModules", "modules"),
                    overlapType,
                    Truncate(reason, 1200),
                    Truncate(GetStr(item, "evidenceSource", "source", "evidence") ?? "已選模組職責與流程節點", 400),
                    Truncate(GetStr(item, "suggestedAction", "action", "fix") ?? "建議釐清職責邊界或合併重疊模組。", 600)));
            }
        }

        var keepModules = Array.Empty<string>();
        var merges = new List<AiModuleMergeSuggestion>();
        var splits = new List<AiModuleSplitSuggestion>();
        var normalized = new List<AiNormalizedModuleSpec>();
        var handoffs = new List<AiModuleHandoffMapping>();
        var unifiedRes = "";
        if (qg.TryGetProperty("consolidationPlan", out var cpEl) && cpEl.ValueKind == JsonValueKind.Object)
        {
            keepModules = GetStrArray(cpEl, "keepModules", "keep");
            unifiedRes = Truncate(GetStr(cpEl, "unifiedResourceManagement", "resourceManagement") ?? "", 1500);
            if (cpEl.TryGetProperty("mergeSuggestions", out var mgEl) && mgEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in mgEl.EnumerateArray().Take(10))
                {
                    if (m.ValueKind != JsonValueKind.Object) continue;
                    var target = GetStr(m, "targetModuleName", "target", "name");
                    if (string.IsNullOrWhiteSpace(target)) continue;
                    merges.Add(new AiModuleMergeSuggestion(
                        GetStrArray(m, "sourceModules", "sources"),
                        Truncate(target, 120),
                        Truncate(GetStr(m, "primaryResponsibility", "responsibility") ?? target, 800),
                        Truncate(GetStr(m, "reason", "rationale") ?? "消除模組職責重複與邊界重疊。", 800)));
                }
            }
            if (cpEl.TryGetProperty("splitSuggestions", out var spEl) && spEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var sp in spEl.EnumerateArray().Take(8))
                {
                    if (sp.ValueKind != JsonValueKind.Object) continue;
                    var src = GetStr(sp, "sourceModule", "source", "module");
                    if (string.IsNullOrWhiteSpace(src)) continue;
                    splits.Add(new AiModuleSplitSuggestion(
                        Truncate(src, 120),
                        GetStrArray(sp, "targetModules", "targets"),
                        Truncate(GetStr(sp, "reason", "rationale") ?? "拆分混雜職責以維持單一責任。", 800)));
                }
            }
            if (cpEl.TryGetProperty("handoffMappings", out var hmEl) && hmEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var hm in hmEl.EnumerateArray().Take(20))
                {
                    if (hm.ValueKind != JsonValueKind.Object) continue;
                    var src = GetStr(hm, "sourceModuleName", "source", "from");
                    if (string.IsNullOrWhiteSpace(src)) continue;
                    var disp = GetStr(hm, "disposition", "action", "status") ?? "Keep";
                    handoffs.Add(new AiModuleHandoffMapping(
                        Truncate(src, 120),
                        Truncate(disp, 40),
                        GetStrArray(hm, "targetModules", "targets", "to"),
                        Truncate(GetStr(hm, "coveredResponsibilities", "responsibilities") ?? "", 600),
                        Truncate(GetStr(hm, "reason", "rationale") ?? "依模組化審查結果配置承接關係。", 600)));
                }
            }
            if (cpEl.TryGetProperty("normalizedModules", out var nmEl) && nmEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var nm in nmEl.EnumerateArray().Take(8))
                {
                    if (nm.ValueKind != JsonValueKind.Object) continue;
                    var name = GetStr(nm, "name", "moduleName", "title");
                    var resp = GetStr(nm, "uniqueResponsibility", "responsibility", "purpose");
                    if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(resp)) continue;
                    name ??= Truncate(resp!, 60);
                    resp ??= name;
                    var reuseRaw = GetStr(nm, "reuseVerificationStatus", "reuseAssessment", "reuse") ?? "授權目錄未查得，待工程師人工查證公司既有能力（不可直接視為不存在）。";
                    var reuseSafe = EnforceHonestReuseWording(reuseRaw);
                    var rawCls = (GetStr(nm, "classification", "proposedClassification") ?? "Internal").Trim();
                    normalized.Add(new AiNormalizedModuleSpec(
                        Truncate(name, 120),
                        Truncate(resp, 1000),
                        Truncate(GetStr(nm, "interfaceContract", "contract", "io") ?? "輸入／輸出介面契約待工程師確認。", 1200),
                        Truncate(GetStr(nm, "dependencies", "dependsOn") ?? "單向依賴（待工程師確認）。", 800),
                        Truncate(GetStr(nm, "splitRationale", "rationale") ?? "保持單一主要職責，避免與其他模組邊界重疊。", 800),
                        Truncate(reuseSafe, 800),
                        rawCls.Equals("SharedCandidate", StringComparison.OrdinalIgnoreCase) ? "SharedCandidate" : "Internal"));
                }
            }
        }
        var plan = ValidateAndReconcileConsolidationPlan(keepModules, merges, splits, handoffs, normalized, unifiedRes, overlaps);

        var consistency = new List<AiAnswerConsistencyFinding>();
        if (qg.TryGetProperty("answerConsistencyFindings", out var acEl) && acEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in acEl.EnumerateArray().Take(15))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var qText = GetStr(item, "questionText", "question") ?? "";
                var ans = GetStr(item, "engineerAnswer", "answer") ?? "";
                var exp = GetStr(item, "explanation", "reason", "detail") ?? "";
                if (string.IsNullOrWhiteSpace(qText) && string.IsNullOrWhiteSpace(exp)) continue;
                var rawFt = (GetStr(item, "findingType", "type", "status") ?? "Consistent").Trim();
                var ft = NormalizeAnswerFindingType(rawFt, ans);
                var sev = NormalizeSeverity(GetStr(item, "severity"));
                if (ft is "OffTopic" or "Conflict" && sev is "Informational" or "Low")
                    sev = "High";
                if (ft == "Unresolved" && sev is "Critical")
                    sev = "Medium";
                consistency.Add(new AiAnswerConsistencyFinding(
                    Truncate(GetStr(item, "questionKey", "key", "id") ?? "", 64),
                    Truncate(qText, 500),
                    Truncate(ans, 1000),
                    ft,
                    sev,
                    Truncate(exp, 1000),
                    GetStrArray(item, "conflictingSources", "sources"),
                    Truncate(GetStr(item, "suggestedResolution", "resolution", "action") ?? (ft == "Unresolved" ? "請工程師於開發前確認此待定項目並補充明確規格。" : "請工程師明確修正回答或標註待確認（AI 不得自行猜測）。"), 600)));
            }
        }

        // Cross-source version conflict safety net: NEVER silently omit version mismatches between reference sources & engineer answers,
        // and ALWAYS list BOTH original sources under canonical FindingType="Conflict".
        var qgJsonInput = request.Inputs.FirstOrDefault(x => x.Kind == AiInputKind.DocumentText && x.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase));
        if (qgJsonInput is not null)
        {
            try
            {
                using var inputDoc = JsonDocument.Parse(store.Read(qgJsonInput.Location.ObjectKey, qgJsonInput.ContentDigest));
                if (inputDoc.RootElement.TryGetProperty("detectedCrossSourceVersionConflicts", out var vcArr) && vcArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var vc in vcArr.EnumerateArray().Take(10))
                    {
                        if (vc.ValueKind != JsonValueKind.Object) continue;
                        var comp = GetStr(vc, "component") ?? "";
                        var qKey = GetStr(vc, "questionKey") ?? "";
                        var qText = GetStr(vc, "questionText") ?? qKey;
                        var ans = GetStr(vc, "engineerAnswer") ?? "";
                        var refVer = GetStr(vc, "referenceVersions") ?? "";
                        var ansVer = GetStr(vc, "answerVersions") ?? "";
                        var refSrc = GetStr(vc, "referenceSource") ?? "";
                        var ansSrc = GetStr(vc, "answerSource") ?? "";
                        if (string.IsNullOrWhiteSpace(comp) || string.IsNullOrWhiteSpace(refVer) || string.IsNullOrWhiteSpace(ansVer)) continue;
                        var alreadyReported = consistency.Any(c =>
                            c.FindingType is "Conflict" or "VersionConflict" or "Contradiction" &&
                            (c.Explanation.Contains(comp, StringComparison.OrdinalIgnoreCase) ||
                             c.ConflictingSources.Any(s => s.Contains(comp, StringComparison.OrdinalIgnoreCase))));
                        if (!alreadyReported)
                        {
                            consistency.Add(new AiAnswerConsistencyFinding(
                                Truncate(qKey, 64),
                                Truncate(qText, 500),
                                Truncate(ans, 1000),
                                "Conflict",
                                "High",
                                Truncate($"偵測到跨來源版本衝突：「{comp}」在參考來源標示版本 {refVer}，但工程師回答中標示版本 {ansVer}；版本衝突不可由 AI 猜測，須由工程師明確確認正式採用版本或標註待確認。", 1000),
                                [Truncate(refSrc, 400), Truncate(ansSrc, 400)],
                                Truncate($"請工程師核對雙方來源並明確指定「{comp}」正式版本（例如確認採用 {refVer} 或更新流程圖與規格文件以統一版本），並重新執行品質 Gate 檢查。", 600)));
                        }
                    }
                }
            }
            catch { /* Ignore malformed optional input metadata; LLM findings remain intact */ }
        }

        var specGaps = new List<AiSpecGapFinding>();
        if (qg.TryGetProperty("specGaps", out var sgEl) && sgEl.ValueKind == JsonValueKind.Array)
        {
            var seenGapTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in sgEl.EnumerateArray().Take(15))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var title = GetStr(item, "title", "name", "gap");
                var blockingReason = GetStr(item, "blockingReason", "reason", "detail");
                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(blockingReason)) continue;
                var cleanTitle = Truncate(title ?? blockingReason!, 200);
                if (!seenGapTitles.Add(cleanTitle)) continue;

                var rawBasis = (GetStr(item, "evidenceBasis", "basis", "classification") ?? "").Trim();
                var basis = NormalizeEvidenceBasis(rawBasis);
                var sev = NormalizeSeverity(GetStr(item, "severity"));
                var isBlocking = item.TryGetProperty("isBlocking", out var blk) && blk.ValueKind == JsonValueKind.True;

                // Programmatic anti-inflation & anti-quiz guardrail:
                // - DefinedFact cannot be treated as a blocking gap.
                // - AiResolvedTechnical (technical knowledge AI can solve itself), AiRecommendedPendingAdoption,
                //   and AiHypothesisOrRisk MUST remain non-blocking Advisory (severity <= Medium).
                // - UserDecisionRequired (critical business choice) and MissingMandatorySpec keep blocking Fail-Closed!
                if (basis == "DefinedFact")
                {
                    continue;
                }
                if (basis is "AiResolvedTechnical" or "AiRecommendedPendingAdoption" or "AiHypothesisOrRisk")
                {
                    isBlocking = false;
                    if (sev is "Critical" or "High") sev = "Medium";
                }
                else if (basis is "MissingMandatorySpec" or "UserDecisionRequired" && sev is "Critical" or "High")
                {
                    isBlocking = true;
                }

                specGaps.Add(new AiSpecGapFinding(
                    Truncate(GetStr(item, "category", "type") ?? "InterfaceContract", 64),
                    sev,
                    cleanTitle,
                    Truncate(blockingReason ?? title!, 800),
                    Truncate(GetStr(item, "concreteFix", "fix", "suggestedFix") ?? "請於設計說明或模組契約補充明確規格與驗收條件。", 800),
                    Truncate(GetStr(item, "evidenceSource", "source", "evidence") ?? "需求內容與流程圖節點", 400),
                    isBlocking)
                {
                    EvidenceBasis = basis
                });
            }
        }

        // Parse capabilityCoverageFindings (general-purpose flowchart/requirement vs adopted modules coverage check)
        var coverageFindings = new List<AiCapabilityCoverageFinding>();
        if (qg.TryGetProperty("capabilityCoverageFindings", out var covEl) && covEl.ValueKind == JsonValueKind.Array)
        {
            var seenCap = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in covEl.EnumerateArray().Take(20))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var capName = GetStr(item, "capabilityName", "capability", "name");
                if (string.IsNullOrWhiteSpace(capName) || !seenCap.Add(capName.Trim())) continue;
                var rawSt = (GetStr(item, "coverageStatus", "status") ?? "Covered").Trim();
                var st = rawSt switch
                {
                    "Covered" or "Partial" or "Missing" => rawSt,
                    _ when rawSt.Contains("miss", StringComparison.OrdinalIgnoreCase) || rawSt.Contains("缺", StringComparison.Ordinal) || rawSt.Contains("遺漏", StringComparison.Ordinal) => "Missing",
                    _ when rawSt.Contains("part", StringComparison.OrdinalIgnoreCase) || rawSt.Contains("部分", StringComparison.Ordinal) => "Partial",
                    _ => "Covered"
                };
                var coveredBy = GetStrArray(item, "coveredByModules", "modules", "owners");
                var reason = GetStr(item, "reason", "detail", "explanation") ?? (st == "Covered" ? "已由目前採納模組承接。" : "目前採納模組未明確涵蓋此核心能力。");
                var isBlk = item.TryGetProperty("isBlocking", out var blk) && blk.ValueKind == JsonValueKind.True;
                if (st == "Missing") isBlk = true;
                if (st == "Covered") isBlk = false;
                var srcEv = GetStr(item, "sourceEvidence", "source", "evidence") ?? "流程圖與需求規格";
                coverageFindings.Add(new AiCapabilityCoverageFinding(
                    Truncate(capName.Trim(), 160),
                    Truncate(srcEv, 400),
                    st,
                    coveredBy,
                    Truncate(reason, 800),
                    isBlk));

                // Ensure any blocking Missing/Partial capability produces a traceable MissingMandatorySpec gap -> NEEDS_REVISION!
                if (isBlk && !specGaps.Any(g => g.IsBlocking && (g.Title.Contains(capName.Trim(), StringComparison.OrdinalIgnoreCase) || g.Category == "CapabilityCoverage" && g.BlockingReason.Contains(capName.Trim(), StringComparison.OrdinalIgnoreCase))))
                {
                    specGaps.Add(new AiSpecGapFinding(
                        "CapabilityCoverage",
                        "High",
                        Truncate($"核心必要功能遺漏：{capName.Trim()}", 200),
                        Truncate(reason, 800),
                        Truncate($"請於步驟 3 恢復對應的候選模組，或明確將「{capName.Trim()}」的實作職責與 I/O 契約納入已採納模組中，再重新執行品質 Gate。", 800),
                        Truncate(srcEv, 400),
                        true)
                    {
                        EvidenceBasis = "MissingMandatorySpec"
                    });
                }
            }
        }

        // Programmatic verdict enforcement: NEVER allow PASS when real blocking gaps, high/critical overlaps, or OffTopic/Conflict exist,
        // and NEVER inflate pure non-blocking AiHypothesisOrRisk items into NEEDS_REVISION!
        var hasBlockingOverlap = overlaps.Any(o => o.Severity is "High" or "Critical" && o.OverlapType is "Duplicate" or "Overlap" or "BoundaryCrossover" or "CircularDependency");
        var hasBlockingAnswerIssue = consistency.Any(c => c.FindingType is "OffTopic" or "Conflict" or "VersionConflict" or "Contradiction");
        var hasBlockingGap = specGaps.Any(g => g.IsBlocking);

        var blockingReasons = new List<string>();
        void AddDistinctBlocker(string text)
        {
            var trimmed = Truncate(text.Trim(), 400);
            if (string.IsNullOrWhiteSpace(trimmed)) return;
            if (!blockingReasons.Any(r => r.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
                blockingReasons.Add(trimmed);
        }

        if (hasBlockingOverlap)
        {
            foreach (var o in overlaps.Where(x => x.Severity is "High" or "Critical" && x.OverlapType is "Duplicate" or "Overlap" or "BoundaryCrossover" or "CircularDependency").Take(5))
                AddDistinctBlocker($"模組化問題（{o.OverlapType}）：{string.Join("／", o.InvolvedModules)} — {o.Reason}");
        }
        if (hasBlockingAnswerIssue)
        {
            foreach (var c in consistency.Where(x => x.FindingType is "OffTopic" or "Conflict" or "VersionConflict" or "Contradiction").Take(5))
                AddDistinctBlocker($"回答審查（{c.FindingType}）：{c.QuestionText} — {c.Explanation}");
        }
        if (hasBlockingGap)
        {
            foreach (var g in specGaps.Where(x => x.IsBlocking).Take(5))
                AddDistinctBlocker($"必要規格缺漏（{g.Category}）：{g.Title} — {g.BlockingReason}");
        }
        // Final blockers MUST have traceable structured evidence (High/Critical module overlap or cycle,
        // OffTopic/Conflict answer, or verified blocking SpecGap). NEVER block solely on unbacked raw LLM blockingReasons.
        var hasVerifiedBlocker = hasBlockingOverlap || hasBlockingAnswerIssue || hasBlockingGap;

        var rawVerdict = (GetStr(qg, "verdict", "status", "result") ?? "NEEDS_REVISION").Trim().ToUpperInvariant();
        var verdict = rawVerdict is "PASS" or "NEEDS_REVISION" or "REVIEW_REQUIRED" ? rawVerdict : "REVIEW_REQUIRED";
        if (hasVerifiedBlocker)
            verdict = "NEEDS_REVISION";
        else
        {
            var hasAdvisoryOrPending = specGaps.Count > 0 || overlaps.Count > 0 || consistency.Any(c => c.FindingType is "Unresolved" or "Ambiguous");
            var hasUnbackedRawBlockers = GetStrArray(qg, "blockingReasons", "blockers").Length > 0;
            if (verdict == "NEEDS_REVISION")
                verdict = (hasAdvisoryOrPending || hasUnbackedRawBlockers) ? "REVIEW_REQUIRED" : "PASS";
            else if (verdict == "PASS" && (hasAdvisoryOrPending || hasUnbackedRawBlockers))
                verdict = "REVIEW_REQUIRED";
        }

        var reuseAssessment = EnforceHonestReuseWording(
            GetStr(qg, "reuseVerificationAssessment", "reuseAssessment")
            ?? "僅完成目前登入帳號具權限之 AI-SQG 授權目錄比對；未查得項目不得視為公司不存在，須由工程師另行查證既有能力。");

        var summary = GetStr(qg, "verdictSummary", "summary")
            ?? (verdict switch
            {
                "PASS" => "設計規格完整、模組職責清晰且回答一致，可進入步驟 4 封存工程師確認版開發設計。",
                "REVIEW_REQUIRED" => "無重大阻擋錯誤，但存在待確認項目或建議改善風險，請工程師核對並明確確認後封存。",
                _ => $"發現 {blockingReasons.Count} 項必須修正的模組重疊、回答衝突／答非所問或必要規格缺漏，請修正後重新檢查。"
            });

        return new AiDesignQualityReport(
            verdict,
            Truncate(summary, 1500),
            blockingReasons.Distinct(StringComparer.Ordinal).Take(12).ToArray(),
            overlaps.ToArray(),
            plan,
            consistency.ToArray(),
            specGaps.ToArray(),
            Truncate(reuseAssessment, 1500),
            GetStrArray(qg, "engineerNextActions", "nextActions", "actions"))
        {
            CapabilityCoverageFindings = coverageFindings.ToArray()
        };
    }

    private static string EnforceHonestReuseWording(string text)
    {
        var t = (text ?? "").Trim();
        if (string.IsNullOrEmpty(t))
            return "僅完成授權登錄目錄比對；未查得項目不等於公司不存在，仍須人工查證既有公司能力。";
        var claimsAllNew = t.Contains("全部需新開發") || t.Contains("全部需自研") || t.Contains("均需自研") || t.Contains("全部必須新開發") || t.Contains("公司沒有");
        var hasDisclaimer = t.Contains("不等於不存在") || t.Contains("不可視為不存在") || t.Contains("待人工查證") || t.Contains("未查證");
        if (claimsAllNew && !hasDisclaimer)
            t += "（補充查證邊界：僅比對目前授權登錄目錄，未查得不等於公司不存在既有模組，開發前仍須人工查證。）";
        return t;
    }

    private static readonly Regex UncertaintyAnswerRegex = new(
        @"^(?:待確認|待定|未定|不知道|不曉得|不清楚|不確定|尚未決定|尚未確認|暫定|由\s*AI\s*建議|採用\s*AI\s*建議|無|空白|tbd|unknown|undecided|n/a|none)[。！!.:：\s（(].*$|^(?:待確認|待定|未定|不知道|不曉得|不清楚|不確定|尚未決定|尚未確認|由\s*AI\s*建議|採用\s*AI\s*建議|tbd|unknown|undecided|n/a)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static string NormalizeAnswerFindingType(string rawFt, string engineerAnswer)
    {
        var trimmedAns = (engineerAnswer ?? "").Trim();
        var isUncertain = string.IsNullOrWhiteSpace(trimmedAns) || UncertaintyAnswerRegex.IsMatch(trimmedAns);
        var mapped = rawFt switch
        {
            "Unresolved" or "OffTopic" or "Conflict" or "Consistent" => rawFt,
            "VersionConflict" or "Contradiction" => "Conflict",
            "Ambiguous" => "Unresolved",
            _ when rawFt.Contains("unresolv", StringComparison.OrdinalIgnoreCase) || rawFt.Contains("ambig", StringComparison.OrdinalIgnoreCase) || rawFt.Contains("pend", StringComparison.OrdinalIgnoreCase) => "Unresolved",
            _ when rawFt.Contains("off", StringComparison.OrdinalIgnoreCase) || rawFt.Contains("irrel", StringComparison.OrdinalIgnoreCase) => "OffTopic",
            _ when rawFt.Contains("ver", StringComparison.OrdinalIgnoreCase) || rawFt.Contains("confl", StringComparison.OrdinalIgnoreCase) || rawFt.Contains("contra", StringComparison.OrdinalIgnoreCase) => "Conflict",
            _ => "Consistent"
        };
        if (isUncertain && mapped is "OffTopic" or "Consistent")
            return "Unresolved";
        return mapped;
    }

    private static string NormalizeEvidenceBasis(string rawBasis) => rawBasis.ToLowerInvariant() switch
    {
        "definedfact" or "fact" or "knownfact" or "已定義" => "DefinedFact",
        "airesolvedtechnical" or "technicalknowledge" or "technical" or "ai已解決技術" => "AiResolvedTechnical",
        "airecommendedpendingadoption" or "recommendeddesign" or "recommended" or "ai建議方案" => "AiRecommendedPendingAdoption",
        "aihypothesisorrisk" or "hypothesis" or "assumption" or "risk" or "推論" or "假設" => "AiHypothesisOrRisk",
        "userdecisionrequired" or "userdecision" or "businessdecision" or "使用者決策" => "UserDecisionRequired",
        "unresolvedrequirement" or "unresolved" or "pending" or "未決定" => "UnresolvedRequirement",
        _ => "MissingMandatorySpec"
    };

    private static AiModuleConsolidationPlan ValidateAndReconcileConsolidationPlan(
        string[] keepModules,
        List<AiModuleMergeSuggestion> merges,
        List<AiModuleSplitSuggestion> splits,
        List<AiModuleHandoffMapping> handoffs,
        List<AiNormalizedModuleSpec> normalized,
        string unifiedRes,
        List<AiModuleOverlapFinding> overlaps)
    {
        var notes = new List<string>();
        var deduped = new List<AiNormalizedModuleSpec>();
        var byName = new Dictionary<string, AiNormalizedModuleSpec>(StringComparer.OrdinalIgnoreCase);
        foreach (var nm in normalized)
        {
            var safeReuse = EnforceHonestReuseWording(nm.ReuseVerificationStatus);
            var clean = nm with { ReuseVerificationStatus = safeReuse };
            if (byName.TryAdd(clean.Name.Trim(), clean))
                deduped.Add(clean);
            else
                notes.Add($"自我一致性校正：移除正規化清單中重複出現的模組「{clean.Name}」。");
        }

        bool IsCoveredInNormalized(string targetName)
        {
            var t = targetName.Trim();
            if (string.IsNullOrWhiteSpace(t)) return true;
            if (byName.ContainsKey(t)) return true;
            return deduped.Any(m =>
                m.Name.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                t.Contains(m.Name, StringComparison.OrdinalIgnoreCase) ||
                m.UniqueResponsibility.Contains(t, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var mg in merges)
        {
            if (!IsCoveredInNormalized(mg.TargetModuleName))
            {
                var added = new AiNormalizedModuleSpec(
                    mg.TargetModuleName.Trim(),
                    string.IsNullOrWhiteSpace(mg.PrimaryResponsibility) ? $"承擔「{string.Join("／", mg.SourceModules)}」合併後之單一職責" : mg.PrimaryResponsibility,
                    "輸入／輸出契約待工程師依合併職責確認。",
                    "單向依賴（待工程師確認）",
                    string.IsNullOrWhiteSpace(mg.Reason) ? "依合併建議補齊正規化清單一致性" : mg.Reason,
                    "授權目錄未查得，待人工查證既有公司能力（不可假設不存在）。",
                    "Internal");
                byName[added.Name] = added;
                deduped.Add(added);
                notes.Add($"自我一致性校正：合併目標「{added.Name}」原漏列於正規化清單，已自動補齊以維持建議與清單一致。");
            }
        }

        foreach (var sp in splits)
        {
            foreach (var target in sp.TargetModules)
            {
                if (!IsCoveredInNormalized(target))
                {
                    var added = new AiNormalizedModuleSpec(
                        target.Trim(),
                        $"承擔自「{sp.SourceModule}」拆分後之專責能力（{sp.Reason}）",
                        "輸入／輸出契約待工程師依拆分邊界補齊。",
                        "單向依賴（待工程師確認）",
                        sp.Reason,
                        "授權目錄未查得，待人工查證既有公司能力（不可假設不存在）。",
                        "Internal");
                    byName[added.Name] = added;
                    deduped.Add(added);
                    notes.Add($"自我一致性校正：拆分建議新增之「{added.Name}」原漏列於正規化清單，已自動補齊避免建議與清單脫節。");
                }
            }
        }

        var adj = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in deduped)
        {
            var targets = new List<string>();
            if (!string.IsNullOrWhiteSpace(m.Dependencies))
            {
                foreach (var other in deduped)
                {
                    if (other.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    if (m.Dependencies.Contains(other.Name, StringComparison.OrdinalIgnoreCase))
                        targets.Add(other.Name);
                }
            }
            adj[m.Name] = targets;
        }
        var color = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var cyclePath = new List<string>();
        bool FindCycle(string node, Stack<string> stack)
        {
            color[node] = 1;
            stack.Push(node);
            foreach (var next in adj[node])
            {
                var st = color.GetValueOrDefault(next, 0);
                if (st == 1)
                {
                    cyclePath.AddRange(stack.Reverse().SkipWhile(x => !x.Equals(next, StringComparison.OrdinalIgnoreCase)));
                    cyclePath.Add(next);
                    return true;
                }
                if (st == 0 && FindCycle(next, stack)) return true;
            }
            stack.Pop();
            color[node] = 2;
            return false;
        }
        foreach (var m in deduped)
        {
            if (color.GetValueOrDefault(m.Name, 0) == 0 && FindCycle(m.Name, new Stack<string>()))
            {
                var cycleDesc = string.Join(" → ", cyclePath);
                notes.Add($"自我一致性警示：正規化模組清單存在循環相依（{cycleDesc}），須調整為單向依賴。");
                if (!overlaps.Any(o => o.OverlapType == "CircularDependency"))
                {
                    overlaps.Add(new AiModuleOverlapFinding(
                        "High",
                        cyclePath.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                        "CircularDependency",
                        $"模組相依方向形成循環（{cycleDesc}），違反單向依賴原則。",
                        "consolidationPlan.normalizedModules",
                        "請抽離共用資料契約或反轉依賴方向，消除循環相依。"));
                }
                break;
            }
        }

        var validKeep = keepModules
            .Where(k => !string.IsNullOrWhiteSpace(k) && IsCoveredInNormalized(k))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var hm in handoffs)
        {
            foreach (var target in hm.TargetModules)
            {
                if (!IsCoveredInNormalized(target))
                {
                    var added = new AiNormalizedModuleSpec(
                        target.Trim(),
                        string.IsNullOrWhiteSpace(hm.CoveredResponsibilities) ? $"承接原模組「{hm.SourceModuleName}」之核心能力" : hm.CoveredResponsibilities,
                        "輸入／輸出契約待工程師確認。",
                        "單向依賴（待工程師確認）",
                        hm.Reason,
                        "授權目錄未查得，待人工查證既有公司能力（不可假設不存在）。",
                        "Internal");
                    byName[added.Name] = added;
                    deduped.Add(added);
                    notes.Add($"自我一致性校正：功能承接目標「{added.Name}」原漏列於正規化清單，已自動補齊避免能力遺失。");
                }
            }
        }

        return new AiModuleConsolidationPlan(validKeep, merges.ToArray(), splits.ToArray(), deduped.ToArray(), unifiedRes)
        {
            ConsistencyNotes = notes.ToArray(),
            HandoffMappings = handoffs.ToArray()
        };
    }

    private static List<(string Key, string Question, string Answer)> ExtractConcreteAnsweredQuestions(AiAnalysisRequest request, IArtifactStore store)
    {
        var list = new List<(string Key, string Question, string Answer)>();
        foreach (var inp in request.Inputs)
        {
            if (inp.Kind != AiInputKind.DocumentText || !inp.MediaType.Contains("json", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var bytes = store.Read(inp.Location.ObjectKey, inp.ContentDigest);
                using var doc = JsonDocument.Parse(bytes);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                if (!doc.RootElement.TryGetProperty("answeredQuestions", out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var key = (GetStr(item, "key") ?? "").Trim();
                    var q = (GetStr(item, "question") ?? "").Trim();
                    var a = (GetStr(item, "answer") ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(a) || UncertaintyAnswerRegex.IsMatch(a)) continue;
                    list.Add((key, q, a));
                }
            }
            catch { }
        }
        return list;
    }

    private static string NormalizeForQuestionMatch(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var chars = s.Where(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c)).Select(char.ToLowerInvariant).ToArray();
        return new string(chars);
    }

    private static AiDesignBlueprint ParseDesignBlueprint(
        JsonElement bp,
        int sentRasterImages,
        List<string> unparsedVisualFiles,
        List<(string Key, string Question, string Answer)>? concreteAnswered = null)
    {
        var hasVisual = sentRasterImages > 0;
        var visualStatus = hasVisual
            ? "Analyzed"
            : unparsedVisualFiles.Count > 0 ? "NotVisuallyParsed" : "NotProvided";

        AiFlowchartAnalysis flowchart;
        if (hasVisual && bp.TryGetProperty("flowchart", out var fc) && fc.ValueKind == JsonValueKind.Object)
        {
            var unclear = GetStrArray(fc, "unclearItems", "unclear", "ambiguous").ToList();
            foreach (var u in unparsedVisualFiles)
                if (!unclear.Contains(u)) unclear.Add(u);
            flowchart = new AiFlowchartAnalysis(
                true,
                visualStatus,
                GetStrArray(fc, "nodes", "flowNodes"),
                GetStrArray(fc, "executionSequence", "sequence", "edges", "flow"),
                GetStrArray(fc, "decisionBranches", "branches", "decisions"),
                GetStrArray(fc, "inputsAndOutputs", "io", "inputsOutputs"),
                GetStrArray(fc, "externalInteractions", "externalSystems", "integrations"),
                GetStrArray(fc, "missingOrExceptionPaths", "exceptionPaths", "gaps"),
                GetStrArray(fc, "simplificationOpportunities", "simplifications"),
                unclear.ToArray())
            {
                RecoveryAndLoopPaths = GetStrArray(fc, "recoveryAndLoopPaths", "recoveryPaths", "retryLoops", "failureLoops")
            };
        }
        else
        {
            // Strict honesty guardrail: never fabricate visual flowchart nodes when no raster image was actually analyzed.
            var unclear = new List<string>(unparsedVisualFiles);
            if (!hasVisual && unclear.Count == 0)
                unclear.Add("本案未提供可供 Vision 模型判讀的 PNG/JPG 流程圖。");
            else if (hasVisual)
                unclear.Add("Vision 模型未回傳結構化 flowchart 欄位，請工程師核對原圖與上方觀察項目。");
            flowchart = new AiFlowchartAnalysis(hasVisual, visualStatus, [], [], [], [], [], [], [], unclear.ToArray());
        }

        var modules = new List<AiSuggestedModule>();
        if (bp.TryGetProperty("suggestedModules", out var modsEl) && modsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in modsEl.EnumerateArray().Take(8))
            {
                if (m.ValueKind != JsonValueKind.Object) continue;
                var name = GetStr(m, "name", "moduleName", "title");
                var resp = GetStr(m, "responsibility", "purpose", "description");
                if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(resp)) continue;
                name ??= Truncate(resp!, 60);
                resp ??= name;
                var contract = GetStr(m, "interfaceContract", "contract", "io") ?? "輸入／輸出介面待工程師依需求補齊。";
                var deps = GetStr(m, "dependencies", "dependsOn") ?? "無額外跨模組相依（待工程師確認）。";
                var split = GetStr(m, "splitRationale", "noSplitRationale", "rationale") ?? "依單一職責獨立邊界，避免過度細拆增加維護成本。";
                var reuse = EnforceHonestReuseWording(GetStr(m, "reuseAssessment", "reusePotential", "reuse") ?? "僅依授權登錄目錄比對，未查得項目不等於不存在，須人工查證既有公司能力。");
                var rawClass = (GetStr(m, "classification", "proposedClassification") ?? "Internal").Trim();
                var classification = rawClass.Equals("SharedCandidate", StringComparison.OrdinalIgnoreCase) ? "SharedCandidate" : "Internal";

                modules.Add(new AiSuggestedModule(
                    Truncate(name, 120),
                    Truncate(resp, 1000),
                    Truncate(contract, 1500),
                    Truncate(deps, 800),
                    Truncate(split, 1000),
                    Truncate(reuse, 1000),
                    classification));
            }
        }

        var openRisks = GetStrArray(bp, "openQuestionsAndRisks", "openQuestions", "risks", "pendingItems").ToList();
        foreach (var u in unparsedVisualFiles)
            if (!openRisks.Any(r => r.Contains(u, StringComparison.OrdinalIgnoreCase)))
                openRisks.Add(u);

        var knownFacts = ParseKnownFacts(bp).ToList();
        var resolvedTech = ParseResolvedTechnicalItems(bp).ToList();
        var recommendedDesigns = ParseRecommendedDesigns(bp).ToList();
        var unresolvedItems = ParseUnresolvedRiskItems(bp);
        var clarifyingQuestions = ParseClarifyingQuestions(bp, resolvedTech, recommendedDesigns, knownFacts, concreteAnswered);
        var decisionSummary = Truncate(GetStr(bp, "questionDecisionSummary", "decisionSummary")
            ?? (clarifyingQuestions.Length == 0
                ? $"已整理 {knownFacts.Count} 項既定事實與 {resolvedTech.Count} 項 AI 技術解法，目前無須向使用者額外提問（0 題）。"
                : $"經五步決策過濾既定事實與技術知識後，保留 {clarifyingQuestions.Length} 題真正需要您決定的業務／操作選項。"), 600);

        return new AiDesignBlueprint(
            Truncate(GetStr(bp, "requirementSummary", "summary") ?? "", 3000),
            Truncate(GetStr(bp, "userScenarios", "scenarios") ?? "", 2500),
            flowchart,
            Truncate(GetStr(bp, "proposedWorkflowAndSimplification", "workflowSimplification", "proposedWorkflow") ?? "", 3000),
            Truncate(GetStr(bp, "systemArchitectureAndDataFlow", "architecture", "dataFlow") ?? "", 4000),
            modules.ToArray(),
            Truncate(EnforceHonestReuseWording(GetStr(bp, "reuseAndModularityAssessment", "modularityAssessment", "reuseAssessment") ?? ""), 2500),
            Truncate(GetStr(bp, "securityPermissionsAndErrors", "securityAndErrors", "security") ?? "", 3000),
            GetStrArray(bp, "developmentTasks", "tasks", "workItems"),
            GetStrArray(bp, "acceptanceTests", "testCases", "acceptanceCriteria"),
            openRisks.ToArray())
        {
            ClarifyingQuestions = clarifyingQuestions,
            KnownFacts = knownFacts.ToArray(),
            ResolvedTechnicalItems = resolvedTech.ToArray(),
            RecommendedDesigns = recommendedDesigns.ToArray(),
            UnresolvedItems = unresolvedItems,
            QuestionDecisionSummary = decisionSummary
        };
    }

    private static AiKnownFact[] ParseKnownFacts(JsonElement bp)
    {
        var list = new List<AiKnownFact>();
        if (!bp.TryGetProperty("knownFacts", out var el) || el.ValueKind != JsonValueKind.Array) return [];
        foreach (var item in el.EnumerateArray().Take(15))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var fact = GetStr(item, "fact", "detail", "value");
            if (string.IsNullOrWhiteSpace(fact)) continue;
            list.Add(new AiKnownFact(
                Truncate(GetStr(item, "topic", "name") ?? "已定義需求", 160),
                Truncate(fact, 600),
                Truncate(GetStr(item, "sourceReference", "source") ?? "需求文字或流程圖", 300)));
        }
        return list.ToArray();
    }

    private static AiResolvedTechnicalItem[] ParseResolvedTechnicalItems(JsonElement bp)
    {
        var list = new List<AiResolvedTechnicalItem>();
        if (!bp.TryGetProperty("resolvedTechnicalItems", out var el) || el.ValueKind != JsonValueKind.Array) return [];
        foreach (var item in el.EnumerateArray().Take(12))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var topic = GetStr(item, "topic", "name");
            var exp = GetStr(item, "explanation", "detail");
            if (string.IsNullOrWhiteSpace(topic) && string.IsNullOrWhiteSpace(exp)) continue;
            list.Add(new AiResolvedTechnicalItem(
                Truncate(topic ?? exp!, 180),
                Truncate(exp ?? topic!, 800),
                Truncate(GetStr(item, "appliedApproach", "approach", "solution") ?? "採用標準工程實作方案。", 800),
                Truncate(GetStr(item, "sourceReference", "source") ?? "通用軟體工程實務", 300)));
        }
        return list.ToArray();
    }

    private static AiRecommendedDesignOption[] ParseRecommendedDesigns(JsonElement bp)
    {
        var list = new List<AiRecommendedDesignOption>();
        if (!bp.TryGetProperty("recommendedDesigns", out var el) || el.ValueKind != JsonValueKind.Array) return [];
        foreach (var item in el.EnumerateArray().Take(10))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var topic = GetStr(item, "topic", "name");
            var rec = GetStr(item, "recommendedOption", "recommendation", "option");
            if (string.IsNullOrWhiteSpace(topic) && string.IsNullOrWhiteSpace(rec)) continue;
            list.Add(new AiRecommendedDesignOption(
                Truncate(topic ?? rec!, 180),
                Truncate(rec ?? topic!, 600),
                GetStrArray(item, "alternatives", "otherOptions"),
                Truncate(GetStr(item, "rationale", "reason") ?? "兼顧可維護性與開發風險。", 800),
                GetStrArray(item, "businessAssumptions", "assumptions")));
        }
        return list.ToArray();
    }

    private static AiUnresolvedRiskItem[] ParseUnresolvedRiskItems(JsonElement bp)
    {
        var list = new List<AiUnresolvedRiskItem>();
        if (!bp.TryGetProperty("unresolvedItems", out var el) || el.ValueKind != JsonValueKind.Array) return [];
        foreach (var item in el.EnumerateArray().Take(12))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var topic = GetStr(item, "topic", "name");
            var impact = GetStr(item, "impactAnalysis", "impact", "reason");
            if (string.IsNullOrWhiteSpace(topic) && string.IsNullOrWhiteSpace(impact)) continue;
            var escalated = item.TryGetProperty("escalatedToUserDecision", out var esc) && esc.ValueKind == JsonValueKind.True;
            list.Add(new AiUnresolvedRiskItem(
                Truncate(topic ?? impact!, 180),
                Truncate(impact ?? topic!, 800),
                escalated,
                Truncate(GetStr(item, "sourceReference", "source") ?? "需求內容與流程圖", 300)));
        }
        return list.ToArray();
    }

    private static AiClarifyingQuestion[] ParseClarifyingQuestions(
        JsonElement bp,
        List<AiResolvedTechnicalItem> resolvedTech,
        List<AiRecommendedDesignOption> recommendedDesigns,
        List<AiKnownFact>? knownFacts = null,
        List<(string Key, string Question, string Answer)>? concreteAnswered = null)
    {
        var list = new List<AiClarifyingQuestion>();
        if (!bp.TryGetProperty("clarifyingQuestions", out var qEl) || qEl.ValueKind != JsonValueKind.Array)
            return [];
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenText = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var idx = 0;
        foreach (var item in qEl.EnumerateArray())
        {
            if (list.Count >= 5) break;
            if (item.ValueKind != JsonValueKind.Object) continue;
            var question = GetStr(item, "question", "prompt", "title")?.Trim();
            if (string.IsNullOrWhiteSpace(question) || !seenText.Add(question)) continue;

            // Programmatic anti-quiz guardrail: if LLM tagged a question as KnownFact, TechnicalKnowledge, or RecommendedDesign,
            // do NOT bother the user with it—route it to ResolvedTechnicalItems / RecommendedDesigns instead!
            var rawCat = (GetStr(item, "category", "type") ?? "UserDecisionRequired").Trim();
            if (rawCat.Equals("KnownFact", StringComparison.OrdinalIgnoreCase))
                continue;
            if (rawCat.Equals("TechnicalKnowledge", StringComparison.OrdinalIgnoreCase))
            {
                if (!resolvedTech.Any(x => x.Topic.Equals(question, StringComparison.OrdinalIgnoreCase)))
                    resolvedTech.Add(new AiResolvedTechnicalItem(Truncate(question, 180), GetStr(item, "whyNeeded", "reason") ?? "屬通用技術知識，已由 AI 自行納入實作考量。", GetStr(item, "aiSuggestedOption") ?? "採標準工程實作（不轉嫁由使用者作答）。", GetStr(item, "sourceReference") ?? "AI 技術知識過濾"));
                continue;
            }
            if (rawCat.Equals("RecommendedDesign", StringComparison.OrdinalIgnoreCase))
            {
                if (!recommendedDesigns.Any(x => x.Topic.Equals(question, StringComparison.OrdinalIgnoreCase)))
                    recommendedDesigns.Add(new AiRecommendedDesignOption(Truncate(question, 180), GetStr(item, "aiSuggestedOption") ?? "採 AI 推薦架構方案", GetStrArray(item, "options"), GetStr(item, "whyNeeded", "reason") ?? "屬技術架構選擇，由 AI 主動提供推薦方案。", ["待工程師檢視設計草稿確認是否採納"]));
                continue;
            }

            idx++;
            var rawId = (GetStr(item, "id", "key") ?? "").Trim().ToLowerInvariant();
            var cleanId = new string(rawId.Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-').Take(28).ToArray());
            var isGenericSequential = string.IsNullOrWhiteSpace(cleanId) || Regex.IsMatch(cleanId, @"^q\d{1,2}$");
            if (isGenericSequential)
            {
                var qHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(question)))[..8];
                cleanId = $"q_{qHash}";
            }
            if (concreteAnswered is { Count: > 0 })
            {
                var normQ = NormalizeForQuestionMatch(question);
                var matched = concreteAnswered.FirstOrDefault(a =>
                    a.Key.Equals("ai:" + cleanId, StringComparison.OrdinalIgnoreCase) ||
                    a.Key.Equals(cleanId, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(normQ) && NormalizeForQuestionMatch(a.Question) == normQ));
                if (!string.IsNullOrEmpty(matched.Answer))
                {
                    if (knownFacts is not null && !knownFacts.Any(k => k.Fact.Contains(matched.Answer, StringComparison.OrdinalIgnoreCase)))
                        knownFacts.Add(new AiKnownFact(Truncate(question, 160), Truncate(matched.Answer, 600), $"既有工程師回答（{matched.Key}）"));
                    continue;
                }
            }
            if (!seenIds.Add(cleanId))
                cleanId = $"q_{idx}_{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(question)))[..6]}";
            seenIds.Add(cleanId);
            var why = GetStr(item, "whyNeeded", "reason", "impact") ?? "確認此業務選擇有助於決定系統行為與架構邊界。";
            var source = GetStr(item, "sourceReference", "source", "node", "locator") ?? "需求內容與上傳附件";
            var placeholder = GetStr(item, "suggestedPlaceholder", "placeholder");
            var options = GetStrArray(item, "options", "choices")
                .Where(o => !o.StartsWith("尚未決定", StringComparison.OrdinalIgnoreCase) && !o.StartsWith("由 AI 建議", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .ToArray();
            var aiSug = GetStr(item, "aiSuggestedOption", "aiSuggestion", "recommendedOption");
            var blocksConf = !item.TryGetProperty("blocksConfirmation", out var bc) || bc.ValueKind != JsonValueKind.False;

            list.Add(new AiClarifyingQuestion(
                cleanId,
                Truncate(question, 400),
                Truncate(why, 400),
                Truncate(source, 250),
                string.IsNullOrWhiteSpace(placeholder) ? null : Truncate(placeholder, 160))
            {
                Category = "UserDecisionRequired",
                Options = options,
                AiSuggestedOption = string.IsNullOrWhiteSpace(aiSug) ? null : Truncate(aiSug, 300),
                BlocksConfirmation = blocksConf
            });
        }
        return list.ToArray();
    }

    private static List<AiObservation> ParseObservations(AiAnalysisRequest request, JsonElement root)
    {
        JsonElement array;
        if (root.ValueKind == JsonValueKind.Array)
            array = root;
        else if (root.TryGetProperty("observations", out var obs) && obs.ValueKind == JsonValueKind.Array)
            array = obs;
        else if (root.TryGetProperty("findings", out var fnd) && fnd.ValueKind == JsonValueKind.Array)
            array = fnd;
        else
            throw new JsonException("Model JSON did not contain an observations array.");

        var byId = request.Inputs.ToDictionary(x => x.Id);
        var defaultInput = request.Inputs.FirstOrDefault(x => x.Kind == AiInputKind.SourceCode)
                        ?? request.Inputs.FirstOrDefault(x => x.Kind == AiInputKind.Requirement)
                        ?? request.Inputs[0];

        var list = new List<AiObservation>();
        foreach (var el in array.EnumerateArray().Take(15))
        {
            var topic = GetStr(el, "topic", "issue", "title") ?? "AI 分析觀察";
            var conclusion = GetStr(el, "conclusion", "summary", "description", "issue") ?? topic;
            var improvement = GetStr(el, "improvement", "fix", "recommendation", "suggestion") ?? "請由工程師或品質審核者依本案設計進一步確認。";
            var severity = NormalizeSeverity(GetStr(el, "severity"));
            var certainty = NormalizeCertainty(GetStr(el, "certainty"));

            var citations = new List<AiCitation>();
            if (el.TryGetProperty("citations", out var cits) && cits.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in cits.EnumerateArray())
                {
                    var idText = GetStr(c, "inputId", "input_id", "id");
                    var locator = GetStr(c, "locator", "location", "line") ?? "內容摘錄";
                    if (Guid.TryParse(idText, out var parsedId) && byId.TryGetValue(parsedId, out var matched))
                        citations.Add(new AiCitation(matched.Id, matched.ContentDigest, Truncate(locator, 200)));
                }
            }

            if (citations.Count == 0)
            {
                var fallbackLocator = GetStr(el, "locator", "file", "line");
                if (!string.IsNullOrWhiteSpace(fallbackLocator))
                    citations.Add(new AiCitation(defaultInput.Id, defaultInput.ContentDigest, Truncate(fallbackLocator, 200)));
                else if (certainty == "Verified")
                    certainty = "Inferred";
            }

            // Enforce ADR-013: Unread / NeedsHuman / ReadFailed evidence can NEVER support Verified claims.
            if (certainty == "Verified" && (citations.Count == 0 || citations.Any(c => byId[c.InputId].ReadStatus != "ReadSuccess")))
                certainty = "Inferred";

            list.Add(new AiObservation(
                Truncate(topic, 200),
                Truncate(conclusion, 4000),
                severity,
                certainty,
                citations.ToImmutableArray(),
                Truncate(improvement, 2000)));
        }

        if (list.Count == 0)
            throw new JsonException("Model returned zero observations.");
        return list;
    }

    private static string ReadControlledZipForPrompt(byte[] package, int maxBytes)
    {
        if (package.Length is 0 or > 20 * 1024 * 1024)
            throw new ArgumentException("Source ZIP exceeds 20MiB limit.");
        var sb = new StringBuilder();
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        if (zip.Entries.Count > 500)
            throw new ArgumentException("Source ZIP exceeds 500 entries.");
        long total = 0;
        var usedChars = 0;
        var maxChars = Math.Max(2048, maxBytes / 2);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.StartsWith('/') || name.Contains(':') || name.Any(char.IsControl) ||
                name.Split('/').Any(x => x is ".." or ".") || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new ArgumentException("Unsafe path in source ZIP.");
            if (entry.Name.Length == 0) continue;
            total += entry.Length;
            if (entry.Length > 2 * 1024 * 1024 || total > 50 * 1024 * 1024)
                throw new ArgumentException("Source ZIP expansion exceeds controlled limit.");
            if (name.Split('/').Any(x => x is "bin" or "obj" or ".git" or "node_modules") ||
                !SourceExtensions.Contains(Path.GetExtension(name)))
                continue;
            using var input = entry.Open();
            using var ms = new MemoryStream();
            input.CopyTo(ms);
            string text;
            try { text = new UTF8Encoding(false, true).GetString(ms.ToArray()); }
            catch (DecoderFallbackException) { continue; }
            if (text.Contains('\0')) continue;
            text = MaskSecrets(text);
            var lines = text.Replace("\r\n", "\n").Split('\n');
            sb.AppendLine($"=== FILE: {name} ===");
            for (var n = 0; n < lines.Length; n++)
            {
                var numbered = $"{n + 1}: {lines[n]}";
                if (usedChars + numbered.Length > maxChars)
                {
                    sb.AppendLine("...[已達受控輸入上限，其餘原始碼截斷]");
                    return sb.ToString();
                }
                sb.AppendLine(numbered);
                usedChars += numbered.Length + 1;
            }
        }
        return sb.Length == 0 ? "[ZIP 中未發現可讀取的 UTF-8 原始碼檔案]" : sb.ToString();
    }

    private static string DecodeSafeUtf8(byte[] bytes, int maxBytes)
    {
        var slice = bytes.Length > maxBytes ? bytes.AsSpan(0, maxBytes).ToArray() : bytes;
        var text = Encoding.UTF8.GetString(slice).TrimStart('\uFEFF').Replace('\0', ' ');
        return bytes.Length > maxBytes ? text + "\n...[內容已依受控上限截斷]" : text;
    }

    private static string MaskSecrets(string text) =>
        SecretPattern.Replace(text, "$1$2\"[REDACTED]\"");

    private static bool IsRasterImage(string mediaType) =>
        mediaType.Equals("image/png", StringComparison.OrdinalIgnoreCase) ||
        mediaType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) ||
        mediaType.Equals("image/jpg", StringComparison.OrdinalIgnoreCase);

    private static bool IsBinaryDocument(string mediaType) =>
        mediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ||
        mediaType.Contains("officedocument.wordprocessingml", StringComparison.OrdinalIgnoreCase);

    private static string StripJsonFence(string raw)
    {
        var t = raw.Trim();
        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = t.IndexOf('\n');
            if (firstNl > 0) t = t[(firstNl + 1)..];
            var lastFence = t.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0) t = t[..lastFence];
        }
        return t.Trim();
    }

    private static string? GetStr(JsonElement el, params string[] names)
    {
        foreach (var n in names)
        {
            if (el.TryGetProperty(n, out var v))
            {
                if (v.ValueKind == JsonValueKind.String)
                {
                    var s = v.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(s)) return s;
                }
                else if (v.ValueKind == JsonValueKind.Number)
                {
                    return v.GetRawText();
                }
            }
        }
        return null;
    }

    private static string[] GetStrArray(JsonElement el, params string[] names)
    {
        foreach (var n in names)
        {
            if (!el.TryGetProperty(n, out var v)) continue;
            if (v.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                foreach (var item in v.EnumerateArray().Take(30))
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var s = item.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(s)) list.Add(Truncate(s, 600));
                    }
                    else if (item.ValueKind == JsonValueKind.Object)
                    {
                        var s = string.Join("：", item.EnumerateObject()
                            .Select(p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()?.Trim() : p.Value.GetRawText())
                            .Where(x => !string.IsNullOrWhiteSpace(x)));
                        if (!string.IsNullOrEmpty(s)) list.Add(Truncate(s, 600));
                    }
                }
                return list.ToArray();
            }
            if (v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s)) return [Truncate(s, 600)];
            }
        }
        return [];
    }

    private static string NormalizeSeverity(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        "critical" or "嚴重" => "Critical",
        "high" or "高" => "High",
        "medium" or "中" => "Medium",
        "low" or "低" => "Low",
        _ => "Informational"
    };

    private static string NormalizeCertainty(string? c) => (c ?? "").Trim().ToLowerInvariant() switch
    {
        "verified" or "已證實" => "Verified",
        "insufficientinformation" or "insufficient" or "資訊不足" => "InsufficientInformation",
        _ => "Inferred"
    };

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";

    [StructLayout(LayoutKind.Sequential)] private struct DataBlob { public int Length; public nint Data; }
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptUnprotectData(ref DataBlob input, nint description, nint entropy, nint reserved, nint prompt, int flags, out DataBlob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint value);

    private static string LoadDpapiSecret(string repositoryRoot, string relativeFile)
    {
        var secretsRoot = Path.GetFullPath(Path.Combine(repositoryRoot, "artifacts/local-secrets"));
        var full = Path.GetFullPath(Path.Combine(secretsRoot, relativeFile));
        if (!full.StartsWith(secretsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            throw new UnauthorizedAccessException("DPAPI credential path must stay inside artifacts/local-secrets.");
        var data = File.ReadAllBytes(full);
        var ptr = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, ptr, data.Length);
            var input = new DataBlob { Length = data.Length, Data = ptr };
            if (!CryptUnprotectData(ref input, 0, 0, 0, 0, 1, out var output))
                throw new InvalidOperationException("DPAPI credential decryption failed for current Windows user.");
            try
            {
                var plain = new byte[output.Length];
                Marshal.Copy(output.Data, plain, 0, plain.Length);
                return Encoding.UTF8.GetString(plain).Trim();
            }
            finally
            {
                Marshal.Copy(new byte[output.Length], 0, output.Data, output.Length);
                LocalFree(output.Data);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }
}
