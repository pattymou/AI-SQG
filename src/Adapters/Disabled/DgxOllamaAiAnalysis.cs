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
            string? lastFormatIssue = null;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                var attemptSystemPrompt = attempt == 1
                    ? systemPrompt
                    : systemPrompt + "\n\n【受控精簡重試模式】前次回應因長度遭截斷或 JSON 未閉合。本次請嚴格精簡：observations 最多 2 項（每項 1 句）、每個陣列元素精煉至 1 句以內、suggestedModules 2～4 項、clarifyingQuestions 2～4 項，務必輸出完整且合法閉合的單一 JSON 物件，不可超長截斷。";

                var payload = new Dictionary<string, object?>
                {
                    ["model"] = selectedModel,
                    ["stream"] = false,
                    ["think"] = false,
                    ["format"] = "json",
                    ["options"] = new Dictionary<string, object>
                    {
                        ["temperature"] = 0,
                        ["num_predict"] = request.Task == AiAnalysisTask.Design ? 4096 : 2048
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
                    (observations, blueprint) = ParseAndValidateResponse(request, content, sentRasterImages, unparsedVisualFiles);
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
                InputDigests = request.Inputs.Select(x => x.ContentDigest).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            };

            var bytes = JsonSerializer.SerializeToUtf8Bytes(report);
            var artifactId = Guid.NewGuid();
            var key = store.Put(request.Project.Value, request.CorrelationId, artifactId, ".json", bytes);
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var modCount = blueprint?.SuggestedModules.Length ?? 0;
            var qCount = blueprint?.ClarifyingQuestions.Length ?? 0;
            var summary = request.Task == AiAnalysisTask.CodeReview
                ? $"DGX 本機模型 {usedModel} 已完成程式碼審查（共 {report.Observations.Length} 項觀察；僅供人工參考，不具核准效力）。"
                : $"DGX 本機模型 {usedModel} 已完成{(sentRasterImages > 0 ? "多模態設計與流程圖視覺分析" : "需求與架構設計分析")}（共 {report.Observations.Length} 項觀察、{modCount} 項建議模組、{qCount} 題待確認提問；僅供工程師編修參考，不具核准效力）。";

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
            : """
              你是企業軟體品質治理平台（AI-SQG）的資深系統架構與需求設計顧問（本機 DGX 推論）。你的輸出僅供工程師編修與確認，絕非正式核准。
              請嚴格根據受控輸入（需求文字、本機解析文件、補充回答、授權既有能力目錄，以及實際附加的 PNG/JPG 流程圖），產出具體、可直接指導開發的設計藍圖與觀察。

              嚴格規範：
              1. 若有附加 PNG/JPG 流程圖，必須真正從影像判讀並逐條填寫 designBlueprint.flowchart（節點與名稱、箭頭執行順序、判斷條件與分支、輸入與輸出、外部系統交互、異常與缺漏流程、可簡化的操作步驟、辨識不清處），同時在 observations 中建立一項 topic 為「流程圖／架構圖視覺判讀」的項目（certainty 必須為 Inferred，並引用圖片 inputId）。
              2. 若未附加 PNG/JPG，或附件為 SVG/PDF/DOCX，絕不可憑空捏造流程圖節點，必須於 flowchart.unclearItems 與 openQuestionsAndRisks 誠實說明未視覺判讀。
              3. 模組建議（designBlueprint.suggestedModules）必須依本案實際需求與流程圖量身設計（依實際需要提出 2～6 個具體模組，切勿套用「輸入驗證／主要工作／外部邊界」等籠統三段模板），每個模組須寫明：具體模組名稱、核心職責、明確輸入／輸出與介面契約、模組間相依關係、應拆分與不應過度拆分理由、既有能力重用評估。
              4. 絕不可將推測的現有 CSIT／KM／企業 API 宣稱為已驗證存在或可直接重用；僅能以輸入中 CatalogCoverage 所列項目作為已查證範圍，其餘一律標示「待查證，不可假設存在」。
              5. 避免重複貼出原始需求全文，亦不可在 observations 與 designBlueprint 之間大段重複；observations 精簡保留 2～4 則核心發現，每項說明精煉具體（每點 1 句），確保整份 JSON 精準閉合不遭截斷。
              6. 必須於 designBlueprint.clarifyingQuestions 依「實際需求＋流程圖辨識到的節點／分支＋已擷取文件文字＋工程師現有回答＋缺失的資料／權限／驗收條件」動態產生本案專屬的 2～5 個待確認問題；不可僅憑檔名猜測規則，不可重複詢問工程師已回答（或已標註待確認）的題目，沒有必要時不要硬湊題數；每題須清楚寫出 question（問題）、whyNeeded（為何影響設計或實作）、sourceReference（對應流程圖節點或需求來源）。

              請以繁體中文輸出**嚴格 JSON**（不要加 Markdown 圍欄或額外文字），格式如下：
              {
                "observations": [
                  {
                    "topic": "簡短主題（2～4 則重點；若有流程圖，第一項須為「流程圖／架構圖視覺判讀」）",
                    "conclusion": "精煉核心結論（1～2 句，不與下方藍圖全文重複）",
                    "severity": "Informational|Low|Medium|High|Critical",
                    "certainty": "Verified|Inferred|InsufficientInformation",
                    "citations": [
                      { "inputId": "上方清單中的確切 GUID", "locator": "需求段落／文件章節／流程圖節點" }
                    ],
                    "improvement": "具體可執行的設計或補充建議（1 句）"
                  }
                ],
                "designBlueprint": {
                  "requirementSummary": "精煉需求目標與範圍摘要（2～3 句，不重複貼全文）",
                  "userScenarios": "具體使用角色與實際操作情境（2～3 句）",
                  "flowchart": {
                    "nodes": ["節點1名稱與作用（依實際圖面列舉，精煉命名）"],
                    "executionSequence": ["主流程步驟A → 步驟B → 步驟C"],
                    "decisionBranches": ["判斷條件：Yes 走 ...；No 走 ..."],
                    "inputsAndOutputs": ["輸入：...；輸出：..."],
                    "externalInteractions": ["外部系統／設備／資料庫互動（未確認者標註待查證）"],
                    "missingOrExceptionPaths": ["圖中缺漏的異常／退回／逾時處理"],
                    "simplificationOpportunities": ["可減少重複輸入或合併的步驟"],
                    "unclearItems": ["圖片字跡模糊、未標示分支條件或未視覺判讀之檔案"]
                  },
                  "proposedWorkflowAndSimplification": "整合需求與流程圖後的建議業務流程與操作簡化方案（精煉）",
                  "systemArchitectureAndDataFlow": "具體系統分層、元件交互、資料儲存與資料流向說明（精煉）",
                  "suggestedModules": [
                    {
                      "name": "具體模組名稱",
                      "responsibility": "核心單一職責說明（1 句）",
                      "interfaceContract": "明確輸入欄位／檔案格式、輸出結果與錯誤回傳（1 句）",
                      "dependencies": "相依之內部模組與外部邊界（標註方向）",
                      "splitRationale": "為何拆出此模組，以及哪些子功能應留在內部不應再細拆",
                      "reuseAssessment": "對照已授權目錄的重用評估（未查證 API 一律標示待確認）",
                      "classification": "Internal|SharedCandidate"
                    }
                  ],
                  "reuseAndModularityAssessment": "整體拆分邊界、不應過度拆分理由與授權目錄查證範圍說明",
                  "securityPermissionsAndErrors": "權限隔離、輸入驗證、敏感資料防護、錯誤處理與復原機制",
                  "developmentTasks": ["具體開發工作項目 1", "具體開發工作項目 2"],
                  "acceptanceTests": ["正常情境測試：輸入... → 預期輸出...", "異常情境測試：輸入... → 預期錯誤處理..."],
                  "openQuestionsAndRisks": ["待工程師確認事項與未取得之外部介面／規格風險"],
                  "clarifyingQuestions": [
                    {
                      "id": "q1",
                      "question": "針對本案實際流程節點或需求缺口的專屬待確認問題",
                      "whyNeeded": "說明為何此決定會影響架構、介面或驗收",
                      "sourceReference": "對應流程圖節點名稱或需求段落"
                    }
                  ]
                }
              }
              """;

        return (systemPrompt, sb.ToString(), images, images.Count, unparsedVisualFiles);
    }

    private static (List<AiObservation> Observations, AiDesignBlueprint? Blueprint) ParseAndValidateResponse(
        AiAnalysisRequest request,
        string rawContent,
        int sentRasterImages,
        List<string> unparsedVisualFiles)
    {
        var cleaned = StripJsonFence(rawContent);
        using var doc = JsonDocument.Parse(cleaned);

        var observations = ParseObservations(request, doc.RootElement);
        AiDesignBlueprint? blueprint = null;

        if (request.Task == AiAnalysisTask.Design &&
            doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("designBlueprint", out var bpEl) &&
            bpEl.ValueKind == JsonValueKind.Object)
        {
            blueprint = ParseDesignBlueprint(bpEl, sentRasterImages, unparsedVisualFiles);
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

        return (observations, blueprint);
    }

    private static AiDesignBlueprint ParseDesignBlueprint(JsonElement bp, int sentRasterImages, List<string> unparsedVisualFiles)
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
                unclear.ToArray());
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
                var reuse = GetStr(m, "reuseAssessment", "reusePotential", "reuse") ?? "僅依授權登錄目錄比對，未驗證既有 CSIT/KM API 可直接重用。";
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

        var clarifyingQuestions = ParseClarifyingQuestions(bp);

        return new AiDesignBlueprint(
            Truncate(GetStr(bp, "requirementSummary", "summary") ?? "", 3000),
            Truncate(GetStr(bp, "userScenarios", "scenarios") ?? "", 2500),
            flowchart,
            Truncate(GetStr(bp, "proposedWorkflowAndSimplification", "workflowSimplification", "proposedWorkflow") ?? "", 3000),
            Truncate(GetStr(bp, "systemArchitectureAndDataFlow", "architecture", "dataFlow") ?? "", 4000),
            modules.ToArray(),
            Truncate(GetStr(bp, "reuseAndModularityAssessment", "modularityAssessment", "reuseAssessment") ?? "", 2500),
            Truncate(GetStr(bp, "securityPermissionsAndErrors", "securityAndErrors", "security") ?? "", 3000),
            GetStrArray(bp, "developmentTasks", "tasks", "workItems"),
            GetStrArray(bp, "acceptanceTests", "testCases", "acceptanceCriteria"),
            openRisks.ToArray())
        {
            ClarifyingQuestions = clarifyingQuestions
        };
    }

    private static AiClarifyingQuestion[] ParseClarifyingQuestions(JsonElement bp)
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
            idx++;
            var rawId = (GetStr(item, "id", "key") ?? $"q{idx}").Trim().ToLowerInvariant();
            var cleanId = new string(rawId.Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-').Take(28).ToArray());
            if (string.IsNullOrWhiteSpace(cleanId) || !seenIds.Add(cleanId))
                cleanId = $"q{idx}";
            seenIds.Add(cleanId);
            var why = GetStr(item, "whyNeeded", "reason", "impact") ?? "確認此項目有助於決定架構邊界與實作規格。";
            var source = GetStr(item, "sourceReference", "source", "node", "locator") ?? "需求內容與上傳附件";
            var placeholder = GetStr(item, "suggestedPlaceholder", "placeholder");
            list.Add(new AiClarifyingQuestion(
                cleanId,
                Truncate(question, 400),
                Truncate(why, 400),
                Truncate(source, 250),
                string.IsNullOrWhiteSpace(placeholder) ? null : Truncate(placeholder, 160)));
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
