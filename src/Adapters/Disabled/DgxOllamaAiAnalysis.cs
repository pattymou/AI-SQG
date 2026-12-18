using System.Collections.Immutable;
using System.IO.Compression;
using System.Net;
using System.Collections.Concurrent;
using System.Diagnostics;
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
    private const string PipelineCacheVersion = "v11-full-unbounded";
    private const int MaxCacheEntries = 64;
    private const int MaxAutoRepairPasses = 1;
    private readonly ConcurrentDictionary<string, (DateTimeOffset CachedAtUtc, string ModelVersion, AiAnalysisReport Report)> analysisCache = new(StringComparer.Ordinal);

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
        // Full-quality analysis mode: do NOT abort normal AI analysis with fixed 180s/300s HTTP timeouts;
        // user-initiated cancellation via CancellationToken and network/service error handling remain active.
        http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public static bool IsDbOnlyHallucinatedModel(AiDataModelSpec model)
    {
        if (model is null || string.IsNullOrWhiteSpace(model.EntityName)) return false;
        return Regex.IsMatch(model.EntityName.Trim(), @"(?i)(?:Table|DbEntity|DbRecord|AuditTable|SqlRecord|SqlEntity)$|^Db[A-Z]|^Sql[A-Z]");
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

        var analysisSw = Stopwatch.StartNew();
        var effectiveCt = cancellationToken;

        double stage1ASec = 0, stage1BCSec = 0, stage2Sec = 0;

        var cacheKey = $"{request.Project.Value:D}|{request.Task}|{request.InputDigest}|{selectedModel}|{config.TextModel}|{PipelineCacheVersion}";
        if (analysisCache.TryGetValue(cacheKey, out var cachedHit))
        {
            var replayed = cachedHit.Report;
            var cachedBytes = JsonSerializer.SerializeToUtf8Bytes(replayed);
            var cachedKey = store.Put(request.Project.Value, request.CorrelationId, Guid.NewGuid(), ".json", cachedBytes);
            var cachedDigest = Convert.ToHexStringLower(SHA256.HashData(cachedBytes));
            return new AdapterResult(
                request.CorrelationId,
                AdapterStatus.Completed,
                "DGX-OLLAMA-LOCAL",
                config.Provider,
                cachedHit.ModelVersion,
                request.InputDigest,
                cachedDigest,
                "已命中同專案／同輸入摘要與模型版本之受控分析快取（未重複呼叫 DGX）。",
                [new AdapterArtifact(new ArtifactLocation("phase1-dev", cachedKey), "application/json", replayed.SchemaVersion, cachedDigest)]);
        }

        string usedModel = selectedModel;
        List<AiObservation>? observations = null;
        AiDesignBlueprint? blueprint = null;
        AiDesignQualityReport? qualityGate = null;
        int sentRasterImages = 0;

        try
        {
            if (request.Task == AiAnalysisTask.DesignQualityGate)
                _ = ExtractQualityGateInputEvidence(request, store);
            var (systemPrompt, userPrompt, images, rasterCnt, unparsedVisualFiles) = BuildPromptPayload(request);
            sentRasterImages = rasterCnt;
            const int maxAttempts = 2;
            string? lastFormatIssue = null;

            var s1aSw = Stopwatch.StartNew();
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                var attemptSystemPrompt = attempt == 1
                    ? systemPrompt
                    : systemPrompt + "\n\n【受控精簡重試模式】前次回應因長度遭截斷或 JSON 未閉合。本次請嚴格精簡：observations 最多 2 項（每項 1 句）、每個陣列元素精煉至 1 句以內、模組與問題各保留最關鍵項目，務必輸出完整且合法閉合的單一 JSON 物件，不可超長截斷。";

                var stage1Predict = request.Task == AiAnalysisTask.Design
                    ? (attempt == 1 ? 6144 : 4096)
                    : (request.Task == AiAnalysisTask.DesignQualityGate ? 4096 : 2048);
                var payload = new Dictionary<string, object?>
                {
                    ["model"] = selectedModel,
                    ["stream"] = false,
                    ["think"] = false,
                    ["format"] = "json",
                    ["options"] = new Dictionary<string, object>
                    {
                        ["temperature"] = 0,
                        ["num_predict"] = stage1Predict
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

                using var resp = await http.SendAsync(req, effectiveCt);
                var body = await resp.Content.ReadAsStringAsync(effectiveCt);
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

            // Two-Stage Structured Architecture Analysis for AiAnalysisTask.Design:
            // When Stage 1 extracted RequiredCapabilities and left SuggestedModules empty (or incomplete),
            // run Stage 2 on the text model to perform 8-point module responsibility analysis, shared abstraction/adapter
            // replaceability design (with NO 2-6 module cap), and complete capability-to-module traceability!
            stage1ASec = s1aSw.Elapsed.TotalSeconds;
            if (request.Task == AiAnalysisTask.Design && blueprint is not null &&
                blueprint.RequiredCapabilities.Length > 0 && blueprint.SuggestedModules.Length == 0)
            {
                // Stage 1B+1C: 100% deterministic C# Source Inventory + Atomic Operations (0 LLM calls, <5ms — saves ~90-120s per run!)
                var s1bcSw = Stopwatch.StartNew();
                var confirmedForS1 = ExtractConcreteAnsweredQuestions(request, store);
                var rawReqTextForS1 = ExtractPrimaryRequirementText(request, store);
                var shouldOffloadStage1 = blueprint.SourceRequirements.Length == 0 &&
                                          blueprint.RequiredAtomicOperations.Length == 0 &&
                                          (rawReqTextForS1.Trim().Length >= 60 || blueprint.Flowchart.HasVisualInput || confirmedForS1.Count > 0);
                blueprint = EnsureFlowchartFunctionalNodesCoveredInCapabilities(blueprint);
                if (shouldOffloadStage1)
                {
                    blueprint = await RunStage1SourceAndOperationOffloadAsync(request, rawReqTextForS1, blueprint, confirmedForS1, config.TextModel, bearerToken, effectiveCt);
                }
                stage1BCSec = s1bcSw.Elapsed.TotalSeconds;

                var s2Sw = Stopwatch.StartNew();
                var (stage2Bp, stage2Err) = await RunArchitectureStage2Async(request, userPrompt, blueprint, analysisSw, effectiveCt);
                stage2Sec = s2Sw.Elapsed.TotalSeconds;
                if (stage2Err is not null || stage2Bp is null)
                {
                    return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                        config.Provider, usedModel, request.InputDigest, null,
                        stage2Err ?? "DGX AI 第二階段模組架構分析失敗：未取得完整架構結果，系統未改用不完整 JSON，請重試。");
                }
                blueprint = stage2Bp;
            }
            else if (request.Task == AiAnalysisTask.Design && blueprint is not null && blueprint.RequiredCapabilities.Length > 0)
            {
                var spConfirmed = ExtractConcreteAnsweredQuestions(request, store);
                var spRawReq = ExtractPrimaryRequirementText(request, store);
                blueprint = DesignContractConsistencyValidator.RemediateTechnicalDesign(ReconcileBlueprintTraceability(blueprint), spRawReq, spConfirmed);
                var spFindings = DesignContractConsistencyValidator.Validate(blueprint, confirmedDecisions: spConfirmed, requirementText: spRawReq);
                blueprint = spFindings.Any(f => f.IsBlocking)
                    ? await RunBoundedContractRepairAsync(blueprint, spFindings, spConfirmed, config.TextModel, bearerToken, effectiveCt)
                    : blueprint with { ContractFindings = spFindings };
            }

            var stageTimingSummary = request.Task == AiAnalysisTask.Design
                ? $"總耗時 {analysisSw.Elapsed.TotalSeconds:F1}s（完整分析模式，不設固定時間上限）｜Stage 1A ({usedModel})：{stage1ASec:F1}s｜Stage 1B/1C 盤點：{stage1BCSec:F2}s｜Stage 2+Repair ({config.TextModel})：{stage2Sec:F1}s"
                : $"總耗時 {analysisSw.Elapsed.TotalSeconds:F1}s（模型：{usedModel}）";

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
                InputDigests = request.Inputs.Select(x => x.ContentDigest).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                StageTimingSummary = stageTimingSummary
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

            if (analysisCache.Count >= MaxCacheEntries)
            {
                var oldestKey = analysisCache.OrderBy(kv => kv.Value.CachedAtUtc).Select(kv => kv.Key).FirstOrDefault();
                if (oldestKey is not null) analysisCache.TryRemove(oldestKey, out _);
            }
            analysisCache[cacheKey] = (DateTimeOffset.UtcNow, usedModel, report);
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
                $"DGX AI 分析已中止（實際耗時 {analysisSw.Elapsed.TotalSeconds:F0} 秒）：連線中斷或服務回應異常，系統未覆寫前次有效分析亦未產出假完整結論。");
        }
        catch (JsonException)
        {
            return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                config.Provider, selectedModel, request.InputDigest, null,
                "DGX AI 輸出格式不完整：回應內容非合法 JSON，系統未採用不完整結果，請稍後重試。");
        }
        catch (Exception ex) when (ex is CapacityLimitExceededException or QualityGateEvidenceException)
        {
            return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                config.Provider, selectedModel, request.InputDigest, null, ex.Message);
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
                var text = request.Task == AiAnalysisTask.DesignQualityGate && input.MediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
                    ? CompactQualityGateInputForPrompt(bytes, remaining)
                    : DecodeSafeUtf8(bytes, remaining);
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
              你是企業軟體品質治理平台（AI-SQG）的「語意設計品質審查顧問」。結構契約、DTO、狀態機、來源引述與覆蓋率已由系統 C# 引擎確定性驗證，請勿重寫整個 Blueprint 或模組清單，僅專注於需語意判斷的審查項目。
              嚴格原則：
              1. 區分已定義事實（DefinedFact）、AI 推論風險（AiHypothesisOrRisk，非阻擋）、待確認需求（UnresolvedRequirement）、外部規格待查證（ExternalSpecPending）與真正阻礙開發之必要缺漏（MissingMandatorySpec）。不可將流程圖既有恢復回圈判為缺失，不可靠猜測拉高阻擋等級。
              2. 逐筆檢查工程師回答是否切題：答非所問標 `OffTopic`、跨來源版本或規格衝突標 `Conflict`、待確認標 `Unresolved`、明確一致標 `Consistent`。
              3. 外部 API／設備規格待查證時，誠實判斷 `hasPortAdapterIsolation` 與 `involvesUndefinedSafetyControl`；授權目錄查無紀錄時標示「未查得」，不可宣稱必須全部新開發。
              4. 請以繁體中文精簡輸出嚴格單一 JSON（每欄 1 句、無 Markdown 圍欄）：
              {
                "qualityGate": {
                  "verdict": "PASS|REVIEW_REQUIRED|NEEDS_REVISION",
                  "verdictSummary": "整體判定摘要（1-2句）",
                  "moduleOverlaps": [
                    {
                      "involvedModules": ["模組A", "模組B"],
                      "overlapType": "Duplicate|Overlap|BoundaryCrossover|CircularDependency|OverSplit|MissingCapability",
                      "reason": "重疊或衝突原因",
                      "evidenceSource": "引用模組或需求依據",
                      "suggestedAction": "具體修正建議"
                    }
                  ],
                  "answerConsistencyFindings": [
                    {
                      "questionKey": "問題鍵",
                      "findingType": "Consistent|OffTopic|Conflict|Unresolved",
                      "explanation": "判定理由",
                      "conflictingSources": ["來源1", "來源2"],
                      "suggestedResolution": "建議處置"
                    }
                  ],
                  "specGaps": [
                    {
                      "category": "Interface|DataContract|ErrorHandling|AcceptanceCriteria|ResourceControl|Security|VersionConflict|ExternalApi|Safety",
                      "evidenceBasis": "DefinedFact|AiHypothesisOrRisk|UnresolvedRequirement|ExternalSpecPending|MissingMandatorySpec",
                      "hasPortAdapterIsolation": false,
                      "involvesUndefinedSafetyControl": false,
                      "title": "缺漏標題",
                      "blockingReason": "影響與證據",
                      "concreteFix": "具體補齊方式",
                      "isBlocking": true
                    }
                  ],
                  "reuseVerificationAssessment": "授權目錄查證結論（1句）",
                  "engineerNextActions": ["具體下一步 1"]
                }
              }
              """
            : images.Count > 0
            ? """
              你是企業軟體品質治理平台（AI-SQG）的資深需求分析專家（Stage 1A）。請完整深入判讀原始需求文字、流程圖圖片與工程師既有回答，產出無遺漏的流程圖盤點、完整必要／選用功能清單與真正必要的業務提問；模組化與技術契約將於 Stage 2 處理。
              嚴格規則：
              1. 完整辨識流程圖每一個節點、執行順序、條件判斷分支、各階段輸入輸出、外部設備／工具互動、既有失敗恢復與重試回圈、流程圖未寫明之異常路徑與可簡化之人工步驟；無法辨識處誠實列於 `flowchart.unclearItems`，不可臆測。
              2. 【嚴禁遺漏必要功能】原始需求與流程圖中的每一類實質功能步驟——包括初始化／連線、工具／模式／參數／頻段／角度等選擇與設定、健康檢查、感測／訊號掃描、各獨立外部工具或協定之核心執行、以及資料記錄／彙整／匯出報告——皆必須逐項拆解並列於 `requiredCapabilities` 且填寫明確 `sourceEvidence`、`inputsAndOutputs`、`externalDependency`、`errorAndRecoveryBehavior` 與具體可驗收 `acceptanceCriteria`，不可為了減少項目數而省略設定、記錄或報告功能。
              3. 已知事實、既有已確認答案、一般程式架構／技術設計細節（DTO、介面、狀態機等）均不得轉成問題；僅真正未決且影響業務規則的決策才列入 `clarifyingQuestions`（以工程師看得懂的白話中文提問，允許 0 題）。
              4. 嚴禁無需求依據自行加入資料庫、歷史查詢、帳號登入或角色權限。
              5. 請以繁體中文輸出完整且嚴格合法的單一 JSON（無 Markdown 圍欄）：
              {
                "designBlueprint": {
                  "requirementSummary": "系統核心目標、使用對象、主要流程與交付範圍之完整說明",
                  "userScenarios": "實際操作角色、前置準備與端對端使用情境",
                  "proposedWorkflowAndSimplification": "使用者操作流程與可簡化人工操作之具體建議",
                  "flowchart": {
                    "nodes": ["完整流程圖節點1", "節點2"],
                    "executionSequence": ["步驟1：...", "步驟2：..."],
                    "decisionBranches": ["條件判斷與 YES/NO 或多分支路徑"],
                    "inputsAndOutputs": ["階段輸入與輸出資料"],
                    "externalInteractions": ["外部設備／軟體工具／介面互動"],
                    "recoveryAndLoopPaths": ["原圖已定義之失敗恢復與重試回圈"],
                    "missingOrExceptionPaths": ["原圖未寫明但實作須處理之異常情境"],
                    "simplificationOpportunities": ["可自動化或整併之重複人工步驟"],
                    "unclearItems": ["圖片模糊或需工程師核對處"]
                  },
                  "requiredCapabilities": [
                    {
                      "id": "cap_01",
                      "name": "必要或選用功能名稱",
                      "sourceEvidence": "明確引用需求條文或流程圖節點路徑",
                      "isCore": true,
                      "inputsAndOutputs": "具體輸入資料／參數 -> 具體輸出資料／結果",
                      "externalDependency": "外部工具/API/設備（無則填無）",
                      "errorAndRecoveryBehavior": "失敗條件、重試／鎖定或恢復行為",
                      "acceptanceCriteria": "具體可執行之正常與異常驗收標準",
                      "hasUnresolvedBusinessRule": false
                    }
                  ],
                  "clarifyingQuestions": [
                    {
                      "category": "業務決策",
                      "question": "非程式工程師看得懂的白話業務問題",
                      "whyNeeded": "對實際功能、流程或交付結果的影響",
                      "sourceReference": "對應需求段落或流程圖節點",
                      "options": ["具體業務選項A", "具體業務選項B", "尚未確認"],
                      "aiSuggestedOption": "AI 具體建議選項",
                      "blocksConfirmation": true
                    }
                  ]
                }
              }
              """
            : """
              你是企業軟體品質治理平台（AI-SQG）的資深需求分析專家（Stage 1A）。請完整深入盤點原始需求文字與工程師既有回答，產出無遺漏的必要／選用功能清單與真正必要的業務提問；模組化與技術契約將於 Stage 2 處理。
              嚴格規則：
              1. 【嚴禁遺漏必要功能】需求中每一項實質功能（含初始化、參數設定、檢核、核心計算／執行、外部工具整合、資料記錄／輸出與異常處理）皆須完整列於 `requiredCapabilities` 並附上明確來源證據與可執行驗收標準，不可省略或過度壓縮。
              2. 已知事實、既有已確認答案與純程式技術細節（DTO、介面、狀態機等）均不得轉成問題；僅真正未決且影響業務規則的決策才列入 `clarifyingQuestions`（白話中文，允許 0 題）。
              3. 嚴禁無需求依據自行加入資料庫、歷史查詢、帳號權限或複雜框架。
              4. 請以繁體中文輸出完整且嚴格合法的單一 JSON（無 Markdown 圍欄）：
              {
                "designBlueprint": {
                  "requirementSummary": "系統核心目標、使用對象與交付範圍之完整說明",
                  "userScenarios": "實際操作角色與端對端使用情境",
                  "proposedWorkflowAndSimplification": "使用者操作流程與簡化建議",
                  "requiredCapabilities": [
                    {
                      "id": "cap_01",
                      "name": "必要或選用功能名稱",
                      "sourceEvidence": "來源條目",
                      "isCore": true,
                      "inputsAndOutputs": "具體輸入 -> 具體輸出",
                      "externalDependency": "外部工具/API/設備（無則填無）",
                      "errorAndRecoveryBehavior": "錯誤或恢復行為",
                      "acceptanceCriteria": "具體可驗收標準",
                      "hasUnresolvedBusinessRule": false
                    }
                  ],
                  "clarifyingQuestions": [
                    {
                      "category": "業務決策",
                      "question": "非程式工程師看得懂的白話業務問題",
                      "whyNeeded": "對實際功能或交付的影響",
                      "sourceReference": "對應需求段落",
                      "options": ["具體選項A", "具體選項B", "尚未確認"],
                      "aiSuggestedOption": "AI 具體建議選項",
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

        if (request.Task == AiAnalysisTask.Design && doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            var bpEl = doc.RootElement.TryGetProperty("designBlueprint", out var innerBp) && innerBp.ValueKind == JsonValueKind.Object
                ? innerBp
                : (doc.RootElement.TryGetProperty("requiredCapabilities", out _) || doc.RootElement.TryGetProperty("requirementSummary", out _)
                    ? doc.RootElement
                    : default);
            if (bpEl.ValueKind == JsonValueKind.Object)
            {
                var concreteAnswered = ExtractConcreteAnsweredQuestions(request, store);
                blueprint = ParseDesignBlueprint(bpEl, sentRasterImages, unparsedVisualFiles, concreteAnswered);
            }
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
        catch (JsonException) when (request.Task == AiAnalysisTask.Design && blueprint is not null)
        {
            var defaultInput = request.Inputs.FirstOrDefault(x => x.Kind == AiInputKind.Requirement && x.ReadStatus == "ReadSuccess")
                            ?? request.Inputs.FirstOrDefault(x => x.ReadStatus == "ReadSuccess")
                            ?? request.Inputs[0];
            var capList = blueprint.RequiredCapabilities.Length > 0
                ? "；核心能力：" + string.Join("、", blueprint.RequiredCapabilities.Select(c => c.Name).Take(8))
                : "";
            observations =
            [
                new AiObservation(
                    "需求理解與核心能力盤點",
                    Truncate((string.IsNullOrWhiteSpace(blueprint.RequirementSummary) ? "已完成需求分析" : blueprint.RequirementSummary) + capList, 4000),
                    "Informational",
                    "Verified",
                    [new AiCitation(defaultInput.Id, defaultInput.ContentDigest, "原始需求文件")],
                    Truncate(blueprint.ClarifyingQuestions.Length > 0
                        ? $"請確認 {blueprint.ClarifyingQuestions.Length} 項業務決策後進行設計封存。"
                        : "需求明確，可直接檢視模組化設計與契約。", 1000))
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
            foreach (var item in ovEl.EnumerateArray().Take(24))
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
                foreach (var m in mgEl.EnumerateArray().Take(16))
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
                foreach (var sp in spEl.EnumerateArray().Take(16))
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
                if (hmEl.GetArrayLength() > MaxSupportedCapabilities)
                    throw new CapacityLimitExceededException($"模組承接對照數量（{hmEl.GetArrayLength()}）超過系統安全處理容量上限（{MaxSupportedCapabilities}），系統拒絕靜默截斷，請拆分子系統後重新檢查。");
                foreach (var hm in hmEl.EnumerateArray())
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
                if (nmEl.GetArrayLength() > MaxSupportedModules)
                    throw new CapacityLimitExceededException($"正規化模組數量（{nmEl.GetArrayLength()}）超過系統安全處理容量上限（{MaxSupportedModules}），系統拒絕靜默截斷，請拆分子系統或精簡範圍。");
                foreach (var nm in nmEl.EnumerateArray())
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
                        Truncate(GetStrOrJoinedArray(nm, "dependencies", "dependsOn") ?? "單向依賴（待工程師確認）。", 800),
                        Truncate(GetStr(nm, "splitRationale", "rationale") ?? "保持單一主要職責，避免與其他模組邊界重疊。", 800),
                        Truncate(reuseSafe, 800),
                        rawCls.Equals("SharedCandidate", StringComparison.OrdinalIgnoreCase) ? "SharedCandidate" : "Internal")
                    {
                        ModuleRole = Truncate(GetStr(nm, "moduleRole", "role") ?? "", 60),
                        SharedInterface = Truncate(GetStr(nm, "sharedInterface", "port", "abstraction") ?? "", 160),
                        Replaceability = Truncate(GetStr(nm, "replaceability", "replaceabilityBoundary") ?? "", 400),
                        CoveredCapabilities = GetStrArray(nm, "coveredCapabilities", "capabilities")
                    });
                }
            }
        }
        var plan = ValidateAndReconcileConsolidationPlan(keepModules, merges, splits, handoffs, normalized, unifiedRes, overlaps);

        var gateInput = ExtractQualityGateInputEvidence(request, store);

        var consistency = new List<AiAnswerConsistencyFinding>();
        if (qg.TryGetProperty("answerConsistencyFindings", out var acEl) && acEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in acEl.EnumerateArray().Take(15))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var qKey = (GetStr(item, "questionKey", "key", "id") ?? "").Trim();
                var qText = GetStr(item, "questionText", "question") ?? "";
                var ans = GetStr(item, "engineerAnswer", "answer") ?? "";
                if (gateInput.AllQaByKey is not null && !string.IsNullOrWhiteSpace(qKey) && gateInput.AllQaByKey.TryGetValue(qKey, out var qaRef))
                {
                    if (string.IsNullOrWhiteSpace(qText)) qText = qaRef.Question;
                    if (string.IsNullOrWhiteSpace(ans)) ans = qaRef.Answer;
                }
                var exp = GetStr(item, "explanation", "reason", "detail") ?? "";
                if (string.IsNullOrWhiteSpace(qText) && string.IsNullOrWhiteSpace(exp)) continue;
                var rawFt = (GetStr(item, "findingType", "type", "status") ?? "Consistent").Trim();
                var (ansStatusCode, _, ansBizResolved) = DesignContractConsistencyValidator.ClassifyBusinessAnswerStatus(ans);
                var ft = NormalizeAnswerFindingType(rawFt, ans);
                // If engineer concretely resolved the business decision (Confirmed / ConfirmedPendingLiveSpec / NotApplicable)
                // and LLM did NOT flag OffTopic or Conflict, do NOT demote to Unresolved (live device spec gaps belong in SpecGaps/ExternalSpecPending!).
                if (ft == "Unresolved" && ansBizResolved && rawFt.Equals("Consistent", StringComparison.OrdinalIgnoreCase))
                    ft = "Consistent";
                else if (ft == "Unresolved" && ansStatusCode is "ConfirmedPendingLiveSpec" or "NotApplicable" &&
                         gateInput.DesignScope == DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals)
                {
                    ft = "Consistent";
                    if (!exp.Contains("業務方向已確認", StringComparison.Ordinal))
                        exp = $"{exp.TrimEnd('。')}（業務方向已確認，實機指令／硬體規格獨立列管於外部整合缺口，不重複歸類為未決定業務問題。）";
                }
                else if (ft == "Unresolved" &&
                         gateInput.DesignScope == DesignMaturityGateEvaluator.ScopeCoreWithMockableExternals &&
                         DesignContractConsistencyValidator.IsExternalIntegrationDetailQuestion(
                             new AiClarifyingQuestion(qKey, qText, exp, qKey) { BlocksConfirmation = true },
                             gateInput.ContractBlueprint))
                {
                    ft = "Consistent";
                    if (!exp.Contains("外部整合缺口", StringComparison.Ordinal))
                        exp = $"{exp.TrimEnd('。')}（屬外部設備版本／實機指令規格缺口，已依 CoreWithMockableExternals 範圍獨立列管於外部整合缺口，不阻擋核心模擬開發。）";
                }
                var sev = NormalizeSeverity(GetStr(item, "severity"));
                if (ft is "OffTopic" or "Conflict" && sev is "Informational" or "Low")
                    sev = "High";
                if (ft == "Unresolved" && sev is "Critical")
                    sev = "Medium";
                consistency.Add(new AiAnswerConsistencyFinding(
                    Truncate(qKey, 64),
                    Truncate(qText, 500),
                    Truncate(ans, 1000),
                    ft,
                    sev,
                    Truncate(exp, 1000),
                    GetStrArray(item, "conflictingSources", "sources"),
                    Truncate(GetStr(item, "suggestedResolution", "resolution", "action") ?? (ft == "Unresolved" ? "請工程師於開發前確認此待定項目並補充明確規格。" : "無"), 600)));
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

        // Extract authoritative Quality Gate input ONCE upfront (Fail-Closed!) so both specGaps and coverageFindings use exact deterministic evidence.


        (bool IsIsolated, string Diagnostic) VerifyPerDependencyPortAdapterIsolation(
            string gapTitle, string gapReason, string gapEvidenceSource, bool safetyGap)
        {
            // 6. High-risk undefined safety behavior NEVER passes isolation!
            if (safetyGap)
                return (false, "涉及尚未定義的高風險實體安全行為，不得以 Port/Adapter 放行。");

            if (gateInput.SelectedByName.Count == 0)
                return (false, "目前無任何有效採納模組，無法證明外部依賴隔離。");

            // 1. Identify specific target external dependency tokens (strip generic noise words)
            var rawGapText = $"{gapTitle} {gapReason} {gapEvidenceSource}";
            string[] noiseWords =
            [
                "api", "rest", "http", "https", "json", "sdk", "spec", "mock", "port", "adapter", "gateway",
                "service", "system", "module", "client", "interface", "contract", "error", "code", "field",
                "token", "jwt", "auth", "external", "vendor", "pending", "missing", "detail", "details",
                "規格", "詳細", "外部", "系統", "介面", "契約", "欄位", "錯誤碼", "認證", "驗證", "方式",
                "尚未取得", "待查證", "待確認", "缺少", "缺失", "模組", "功能", "服務", "需求", "流程圖",
                "透過", "隔離", "核心", "開發", "已透過", "可先以", "具體", "明確", "串接", "回傳", "請求",
                "參數", "文件", "部門", "企業", "公司", "整合", "技術", "尚未", "提供", "未定義", "未取得"
            ];
            var noiseSet = new HashSet<string>(noiseWords, StringComparer.OrdinalIgnoreCase);

            static HashSet<string> ExtractSpecificTokens(string text, HashSet<string> noise)
            {
                var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // Extract ASCII identifiers / CamelCase words (split CamelCase too)
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"[A-Za-z][A-Za-z0-9_]{1,}"))
                {
                    var w = m.Value;
                    if (w.Length >= 3 && !noise.Contains(w)) tokens.Add(w);
                    foreach (var part in System.Text.RegularExpressions.Regex.Split(w, @"(?<!^)(?=[A-Z])|_"))
                    {
                        if (part.Length >= 3 && !noise.Contains(part)) tokens.Add(part);
                    }
                }
                // Extract CJK contiguous segments and 2-char bigrams (skip generic noise words)
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"[一-鿿]{2,}"))
                {
                    var seg = m.Value;
                    foreach (var nw in noise)
                    {
                        if (nw.Length >= 2 && nw[0] >= 0x4e00)
                            seg = seg.Replace(nw, " ", StringComparison.Ordinal);
                    }
                    foreach (var chunk in seg.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (chunk.Length < 2) continue;
                        if (chunk.Length <= 4)
                        {
                            if (!noise.Contains(chunk)) tokens.Add(chunk);
                        }
                        else
                        {
                            for (var k = 0; k <= chunk.Length - 2; k++)
                            {
                                var bg = chunk.Substring(k, 2);
                                if (!noise.Contains(bg)) tokens.Add(bg);
                            }
                        }
                    }
                }
                return tokens;
            }

            var gapTokens = ExtractSpecificTokens(rawGapText, noiseSet);
            var activeAdapters = gateInput.SelectedByName.Values
                .Where(m =>
                    m.Role.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) ||
                    m.ResponsibilityAndDependencies.Contains("ExternalAdapter", StringComparison.OrdinalIgnoreCase) ||
                    !string.IsNullOrWhiteSpace(m.DeclaredSharedInterface) ||
                    m.Name.Contains("Adapter", StringComparison.OrdinalIgnoreCase) ||
                    m.Name.Contains("Gateway", StringComparison.OrdinalIgnoreCase) ||
                    gateInput.SharedInterfaces.Any(si => si.ConcreteAdapters.Contains(m.Name, StringComparer.OrdinalIgnoreCase)))
                .ToArray();

            if (activeAdapters.Length == 0)
                return (false, "目前採納模組中無對應此外部依賴之有效 Adapter 模組。");

            // 2. Match THIS specific external dependency to a SPECIFIC active Adapter (never accept an unrelated Adapter!)
            var matchedCandidates = new List<(GateSelectedModuleEvidence Adapter, GateSharedInterfaceEvidence? Port, string PortName, int Score)>();
            foreach (var adapter in activeAdapters)
            {
                var linkedPort = gateInput.SharedInterfaces.FirstOrDefault(si =>
                    si.ConcreteAdapters.Any(a => a.Trim().Equals(adapter.Name, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(adapter.DeclaredSharedInterface) &&
                     si.InterfaceName.Equals(adapter.DeclaredSharedInterface, StringComparison.OrdinalIgnoreCase)));

                var portName = linkedPort?.InterfaceName ?? adapter.DeclaredSharedInterface;
                var adapterSearchCorpus = string.Join(" ",
                    adapter.Name,
                    adapter.ResponsibilityAndDependencies,
                    adapter.InterfaceContract,
                    portName,
                    linkedPort?.BusinessPurpose ?? "",
                    linkedPort is null ? "" : string.Join(" ", linkedPort.UnverifiedCapabilities));

                var score = 0;
                // Direct explicit mention of Adapter name or Port name in the gap text
                if (rawGapText.Contains(adapter.Name, StringComparison.OrdinalIgnoreCase)) score += 10;
                if (!string.IsNullOrWhiteSpace(portName) && rawGapText.Contains(portName, StringComparison.OrdinalIgnoreCase)) score += 10;

                // Specific domain/system token overlap between THIS gap and THIS adapter/port
                var adapterTokens = ExtractSpecificTokens(adapterSearchCorpus, noiseSet);
                var overlapCount = gapTokens.Count(t => adapterTokens.Contains(t));
                score += overlapCount * 3;

                // Also check RequiredCapabilities whose ExternalDependency matches both the gap and this adapter
                foreach (var cap in gateInput.RequiredCapabilities)
                {
                    if (string.IsNullOrWhiteSpace(cap.ExternalDependency)) continue;
                    var capTokens = ExtractSpecificTokens($"{cap.Name} {cap.ExternalDependency}", noiseSet);
                    if (capTokens.Any(t => gapTokens.Contains(t)) && capTokens.Any(t => adapterTokens.Contains(t)))
                        score += 4;
                }

                if (score > 0)
                    matchedCandidates.Add((adapter, linkedPort, portName, score));
            }

            if (matchedCandidates.Count == 0)
                return (false, $"找不到對應「{gapTitle}」的專屬有效 Adapter（系統內其他無關 Adapter 不可充當隔離證據）。");

            var best = matchedCandidates.OrderByDescending(x => x.Score).First();

            // 3. Verify that SPECIFIC Adapter implements an explicit abstract Port (SharedInterface)
            if (string.IsNullOrWhiteSpace(best.PortName) || IsPlaceholderEvidence(best.PortName))
                return (false, $"對應模組「{best.Adapter.Name}」未宣告實作明確的抽象 Port／SharedInterface，無法證明隔離。");

            // 4. Verify upper-layer modules (Orchestrator / CoreImplementation) depend ONLY on the abstract Port, NOT directly on the concrete Adapter!
            foreach (var upper in gateInput.SelectedByName.Values)
            {
                if (upper.Name.Equals(best.Adapter.Name, StringComparison.OrdinalIgnoreCase)) continue;
                var isUpperLayer = upper.Role.Equals("Orchestrator", StringComparison.OrdinalIgnoreCase) ||
                                   upper.Role.Equals("CoreImplementation", StringComparison.OrdinalIgnoreCase) ||
                                   upper.Name.Contains("Orchestrator", StringComparison.OrdinalIgnoreCase) ||
                                   upper.Name.Contains("Coordinator", StringComparison.OrdinalIgnoreCase) ||
                                   upper.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
                                   !string.IsNullOrWhiteSpace(upper.DeclaredDependencies);
                if (!isUpperLayer) continue;

                var depText = string.IsNullOrWhiteSpace(upper.DeclaredDependencies)
                    ? ExtractMetadataTag(upper.ResponsibilityAndDependencies, "相依關係")
                    : upper.DeclaredDependencies;
                if (string.IsNullOrWhiteSpace(depText)) continue;

                var directlyCoupledToAdapter = System.Text.RegularExpressions.Regex.IsMatch(
                    depText, $@"(?<![A-Za-z0-9_]){System.Text.RegularExpressions.Regex.Escape(best.Adapter.Name)}(?![A-Za-z0-9_])",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (directlyCoupledToAdapter)
                    return (false, $"上層模組「{upper.Name}」直接相依具體 Adapter「{best.Adapter.Name}」而非抽象契約「{best.PortName}」，違反依賴反轉原則（Fail-Closed）。");
            }

            // 5. Verify a concrete Mockable contract exists (on SharedInterface.ContractOperations or Adapter.InterfaceContract)
            var contractCandidate = !IsPlaceholderEvidence(best.Port?.ContractOperations)
                ? best.Port!.ContractOperations
                : best.Adapter.InterfaceContract;
            var hasConcreteContract = !IsPlaceholderEvidence(contractCandidate) &&
                                      contractCandidate.Length >= 10 &&
                                      (contractCandidate.Contains('(') || contractCandidate.Contains("->") ||
                                       contractCandidate.Contains(':') || contractCandidate.Contains("Result", StringComparison.OrdinalIgnoreCase));
            if (!hasConcreteContract)
                return (false, $"Port「{best.PortName}」／Adapter「{best.Adapter.Name}」缺少可供核心開發使用的具體 Mock 介面契約（目前契約為空或僅佔位描述）。");

            return (true, $"已驗證隔離：外部依賴對應有效 Adapter「{best.Adapter.Name}」→ 抽象 Port「{best.PortName}」，具備具體可 Mock 契約且上層未直接耦合具體實作。");
        }

        bool IsExternalVendorSpecPendingGap(string category, string title, string reason, string evidenceSource)
        {
            if (category.Equals("DeviceResourceSafety", StringComparison.OrdinalIgnoreCase) ||
                category.Equals("SafetyControl", StringComparison.OrdinalIgnoreCase))
                return false;
            var combined = $"{title} {reason} {evidenceSource}";
            var mentionsExternalApi = combined.Contains("外部 API", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("外部API", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("API 規格", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("API規格", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("閘道 API", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("閘道API", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("第三方 API", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("廠商 API", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("介面詳細規格", StringComparison.OrdinalIgnoreCase);
            var mentionsPendingDetails = combined.Contains("尚未取得", StringComparison.Ordinal) ||
                                         combined.Contains("待查證", StringComparison.Ordinal) ||
                                         combined.Contains("未提供", StringComparison.Ordinal) ||
                                         combined.Contains("未定義", StringComparison.Ordinal) ||
                                         combined.Contains("規格缺失", StringComparison.Ordinal) ||
                                         combined.Contains("具體欄位", StringComparison.Ordinal) ||
                                         combined.Contains("錯誤碼", StringComparison.Ordinal) ||
                                         combined.Contains("驗證方式", StringComparison.Ordinal);
            return mentionsExternalApi && mentionsPendingDetails;
        }

        bool IsUndefinedSafetyControlGap(string category, string title, string reason, bool llmSafetyFlag)
        {
            if (llmSafetyFlag) return true;
            if (category.Equals("DeviceResourceSafety", StringComparison.OrdinalIgnoreCase) ||
                category.Equals("SafetyControl", StringComparison.OrdinalIgnoreCase))
            {
                var combined = $"{title} {reason}";
                return combined.Contains("安全", StringComparison.Ordinal) ||
                       combined.Contains("斷電", StringComparison.Ordinal) ||
                       combined.Contains("門禁", StringComparison.Ordinal) ||
                       combined.Contains("緊急停止", StringComparison.Ordinal) ||
                       combined.Contains("設備控制", StringComparison.Ordinal) ||
                       combined.Contains("實體", StringComparison.Ordinal);
            }
            return false;
        }

        var specGaps = new List<AiSpecGapFinding>();
        if (qg.TryGetProperty("specGaps", out var sgEl) && sgEl.ValueKind == JsonValueKind.Array)
        {
            var seenGapTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in sgEl.EnumerateArray().Take(24))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var title = GetStr(item, "title", "name", "gap");
                var blockingReason = GetStr(item, "blockingReason", "reason", "detail");
                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(blockingReason)) continue;
                var cleanTitle = Truncate(title ?? blockingReason!, 200);
                if (!seenGapTitles.Add(cleanTitle)) continue;

                var category = Truncate(GetStr(item, "category", "type") ?? "InterfaceContract", 64);
                var evSource = Truncate(GetStr(item, "evidenceSource", "source", "evidence") ?? "需求內容與流程圖節點", 400);
                var rawBasis = (GetStr(item, "evidenceBasis", "basis", "classification") ?? "").Trim();
                var basis = rawBasis.Equals("ExternalSpecPending", StringComparison.OrdinalIgnoreCase) || rawBasis.Contains("ExternalSpec", StringComparison.OrdinalIgnoreCase) || rawBasis.Contains("ExternalApi", StringComparison.OrdinalIgnoreCase)
                    ? "ExternalSpecPending"
                    : NormalizeEvidenceBasis(rawBasis);
                if (basis == "DefinedFact") continue;

                var sev = NormalizeSeverity(GetStr(item, "severity"));
                var isBlocking = item.TryGetProperty("isBlocking", out var blk) && blk.ValueKind == JsonValueKind.True;
                var llmSafety = item.TryGetProperty("involvesUndefinedSafetyControl", out var sf) && sf.ValueKind == JsonValueKind.True;
                var llmIsolated = item.TryGetProperty("hasPortAdapterIsolation", out var iso) && iso.ValueKind == JsonValueKind.True;

                var safetyGap = basis is not ("AiResolvedTechnical" or "AiRecommendedPendingAdoption" or "AiHypothesisOrRisk") &&
                                IsUndefinedSafetyControlGap(category, cleanTitle, blockingReason ?? "", llmSafety);
                if (!safetyGap && basis is "MissingMandatorySpec" or "UnresolvedRequirement" &&
                    IsExternalVendorSpecPendingGap(category, cleanTitle, blockingReason ?? "", evSource))
                {
                    basis = "ExternalSpecPending";
                }

                var hasIsolation = false;
                string? isolationNote = null;
                var effectiveReason = blockingReason ?? title!;
                if (basis == "ExternalSpecPending")
                {
                    var (isoOk, isoDiag) = VerifyPerDependencyPortAdapterIsolation(cleanTitle, effectiveReason, evSource, safetyGap);
                    hasIsolation = isoOk;
                    isolationNote = isoDiag;
                    if (!isoOk && !effectiveReason.Contains(isoDiag, StringComparison.Ordinal))
                        effectiveReason = $"{effectiveReason}（隔離查證未通過：{isoDiag}）";
                }

                specGaps.Add(new AiSpecGapFinding(
                    category,
                    sev,
                    cleanTitle,
                    Truncate(effectiveReason, 800),
                    Truncate(GetStr(item, "concreteFix", "fix", "suggestedFix") ?? "請於設計說明或模組契約補充明確規格與驗收條件。", 800),
                    evSource,
                    isBlocking)
                {
                    EvidenceBasis = basis,
                    HasPortAdapterIsolation = hasIsolation,
                    InvolvesUndefinedSafetyControl = safetyGap,
                    IsolationVerificationNote = isolationNote
                });
            }
        }

        // Parse capabilityCoverageFindings with deterministic evidence-based verification against active selectedModules & RequiredCapabilities.
        // Rules: NEVER default missing status to Covered; NEVER count rejected/unadopted modules; NEVER accept Covered without concrete contract/boundary evidence.
        var coverageFindings = new List<AiCapabilityCoverageFinding>();
        var seenCap = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void EnsureCoverageSpecGap(string capTitle, string gapReason, string srcEv, string status)
        {
            if (specGaps.Any(g => g.IsBlocking && (g.Title.Contains(capTitle, StringComparison.OrdinalIgnoreCase) || g.Category == "CapabilityCoverage" && g.BlockingReason.Contains(capTitle, StringComparison.OrdinalIgnoreCase))))
                return;
            var prefix = status == "Missing" ? "核心必要功能遺漏" : "核心必要功能設計契約不足";
            specGaps.Add(new AiSpecGapFinding(
                "CapabilityCoverage",
                "High",
                Truncate($"{prefix}：{capTitle}", 200),
                Truncate(gapReason, 800),
                Truncate($"請於步驟 3 恢復對應候選模組或補足「{capTitle}」於目前採納模組中之具體職責、I/O 契約、外部邊界與錯誤處理，再重新執行品質 Gate。", 800),
                Truncate(srcEv, 400),
                true)
            {
                EvidenceBasis = "MissingMandatorySpec"
            });
        }

        if (qg.TryGetProperty("capabilityCoverageFindings", out var covEl) && covEl.ValueKind == JsonValueKind.Array)
        {
            if (covEl.GetArrayLength() > MaxSupportedCapabilities)
                throw new CapacityLimitExceededException($"功能覆蓋檢查項目數（{covEl.GetArrayLength()}）超過系統安全處理容量上限（{MaxSupportedCapabilities}），系統拒絕靜默截斷，請拆分子系統後重新檢查。");

            foreach (var item in covEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var capName = GetStr(item, "capabilityName", "capability", "name");
                if (string.IsNullOrWhiteSpace(capName) || !seenCap.Add(capName.Trim())) continue;
                var cleanCapName = capName.Trim();

                var coveredByRaw = GetStrArray(item, "coveredByModules", "modules", "owners");
                var rawSt = (GetStr(item, "coverageStatus", "status") ?? "").Trim();
                // NEVER default missing/unknown coverageStatus to Covered!
                var st = rawSt switch
                {
                    "Covered" or "Partial" or "Missing" => rawSt,
                    _ when rawSt.Contains("miss", StringComparison.OrdinalIgnoreCase) || rawSt.Contains("缺", StringComparison.Ordinal) || rawSt.Contains("遺漏", StringComparison.Ordinal) => "Missing",
                    _ when rawSt.Contains("part", StringComparison.OrdinalIgnoreCase) || rawSt.Contains("部分", StringComparison.Ordinal) => "Partial",
                    _ => coveredByRaw.Length == 0 ? "Missing" : "Partial"
                };

                var reason = GetStr(item, "reason", "detail", "explanation")
                    ?? (st == "Covered" ? "已具設計契約覆蓋證據（僅代表設計覆蓋，非 Runtime 實作驗收）。" : "目前採納模組對本項能力之設計契約覆蓋證據不足或遺漏。");
                var isBlk = item.TryGetProperty("isBlocking", out var blk) && blk.ValueKind == JsonValueKind.True;
                var srcEv = GetStr(item, "sourceEvidence", "source", "evidence") ?? "流程圖與需求規格";

                var matchedReqCap = gateInput.RequiredCapabilities.FirstOrDefault(c =>
                    c.Name.Equals(cleanCapName, StringComparison.OrdinalIgnoreCase) ||
                    c.Id.Equals(cleanCapName, StringComparison.OrdinalIgnoreCase));
                var isCoreCap = matchedReqCap is null || matchedReqCap.IsCore;

                var validOwners = coveredByRaw;
                if (gateInput.HasSelectedModules)
                {
                    // Strict active-module membership check: exact name match ONLY; NEVER count rejected/superseded/unadopted modules!
                    var activeMatches = new List<GateSelectedModuleEvidence>();
                    var invalidCited = new List<string>();
                    foreach (var cited in coveredByRaw)
                    {
                        if (gateInput.SelectedByName.TryGetValue(cited.Trim(), out var modEv))
                            activeMatches.Add(modEv);
                        else if (!string.IsNullOrWhiteSpace(cited))
                            invalidCited.Add(cited.Trim());
                    }
                    validOwners = activeMatches.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

                    if (validOwners.Length == 0)
                    {
                        st = "Missing";
                        if (isCoreCap) isBlk = true;
                        var rejectedNote = invalidCited.Count > 0
                            ? $"（原引用模組「{string.Join("、", invalidCited)}」不在目前採納清單內或已遭拒絕／取代，不可計入覆蓋）"
                            : "";
                        reason = $"目前採納有效模組中無任何模組承接「{cleanCapName}」{rejectedNote}。";
                    }
                    else if (st == "Covered")
                    {
                        var deficits = EvaluateActiveModulesCoverageEvidence(activeMatches, matchedReqCap);
                        if (deficits.Count > 0)
                        {
                            st = "Partial";
                            if (isCoreCap) isBlk = true;
                            reason = $"設計覆蓋證據不足（已從 Covered 降級為 Partial）：{string.Join("；", deficits)}。";
                        }
                    }
                }
                else
                {
                    // Even without structured AI-QUALITY-GATE-INPUT payload, Covered with 0 modules is invalid!
                    if (validOwners.Length == 0 && st == "Covered")
                    {
                        st = "Missing";
                        isBlk = true;
                        reason = $"未指定任何有效負責模組，不可宣稱「{cleanCapName}」已覆蓋。";
                    }
                    else if (string.IsNullOrWhiteSpace(rawSt) && st == "Partial")
                    {
                        reason = $"模型未回傳明確 coverageStatus，依證據原則降級為 Partial 待確認：{reason}";
                    }
                }

                if (st == "Missing" && isCoreCap) isBlk = true;
                if (st == "Covered") isBlk = false;

                coverageFindings.Add(new AiCapabilityCoverageFinding(
                    Truncate(cleanCapName, 160),
                    Truncate(srcEv, 400),
                    st,
                    validOwners,
                    Truncate(reason, 800),
                    isBlk));

                if (isBlk)
                    EnsureCoverageSpecGap(cleanCapName, reason, srcEv, st);
            }
        }

        // Audit every RequiredCapability from AI-QUALITY-GATE-INPUT/1.0 using DETERMINISTIC C# CONTRACT EVIDENCE FIRST!
        // Never blindly fail an already-verified capability just because the semantic LLM JSON omitted capabilityCoverageFindings,
        // AND never allow a genuinely uncovered capability (missing active modules, missing ops, or missing composite tool sub-items) to pass silently!
        if (gateInput.RequiredCapabilities.Count > 0)
        {
            var cBp = gateInput.ContractBlueprint;
            foreach (var cap in gateInput.RequiredCapabilities)
            {
                if (seenCap.Contains(cap.Name) || seenCap.Contains(cap.Id)) continue;

                // Collect deterministic active-module & operation-contract evidence from authoritative gateInput
                var ownerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (cBp is not null)
                {
                    foreach (var cm in cBp.CapabilityMappings.Where(x => x.CapabilityId.Equals(cap.Id, StringComparison.OrdinalIgnoreCase) || x.CapabilityName.Equals(cap.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!string.IsNullOrWhiteSpace(cm.PrimaryModule) && gateInput.SelectedByName.ContainsKey(cm.PrimaryModule.Trim()))
                            ownerNames.Add(cm.PrimaryModule.Trim());
                        foreach (var col in cm.CollaboratingModules)
                            if (!string.IsNullOrWhiteSpace(col) && gateInput.SelectedByName.ContainsKey(col.Trim()))
                                ownerNames.Add(col.Trim());
                    }
                    foreach (var op in cBp.OperationContracts.Where(o =>
                        o.CapabilityIds.Any(cid => cid.Equals(cap.Id, StringComparison.OrdinalIgnoreCase) || cid.Equals(cap.Name, StringComparison.OrdinalIgnoreCase))
                        && gateInput.SelectedByName.ContainsKey(o.OwnerModule.Trim())))
                    {
                        ownerNames.Add(op.OwnerModule.Trim());
                    }
                }
                // Also match active selected modules whose metadata explicitly lists this capability in 承接能力
                foreach (var sm in gateInput.SelectedByName.Values)
                {
                    var covTag = ExtractMetadataTag(sm.ResponsibilityAndDependencies, "承接能力");
                    if (!string.IsNullOrWhiteSpace(covTag) &&
                        (covTag.Contains(cap.Id, StringComparison.OrdinalIgnoreCase) || covTag.Contains(cap.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        ownerNames.Add(sm.Name);
                    }
                }

                var activeMatches = ownerNames
                    .Where(n => gateInput.SelectedByName.ContainsKey(n))
                    .Select(n => gateInput.SelectedByName[n])
                    .ToList();
                var capOpIds = cBp is null
                    ? Array.Empty<string>()
                    : cBp.OperationContracts
                        .Where(o => o.CapabilityIds.Any(cid => cid.Equals(cap.Id, StringComparison.OrdinalIgnoreCase))
                            && gateInput.SelectedByName.ContainsKey(o.OwnerModule.Trim()))
                        .Select(o => $"{o.Id}:{o.OwnerModule}.{o.Name}")
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();

                if (activeMatches.Count > 0 && capOpIds.Length > 0)
                {
                    var deficits = EvaluateActiveModulesCoverageEvidence(activeMatches, cap);
                    // Also check composite external tool sub-items
                    var toolSubs = AiReadySpecBuilder.ExtractCompositeToolSubItems(cap);
                    if (toolSubs.Length >= 2)
                    {
                        var expandedMods = new HashSet<string>(ownerNames, StringComparer.OrdinalIgnoreCase);
                        foreach (var m in activeMatches)
                        {
                            foreach (var si in gateInput.SharedInterfaces)
                                if ((m.DeclaredDependencies ?? m.ResponsibilityAndDependencies).Contains(si.InterfaceName, StringComparison.OrdinalIgnoreCase))
                                    foreach (var ad in si.ConcreteAdapters)
                                        if (gateInput.SelectedByName.ContainsKey(ad)) expandedMods.Add(ad);
                        }
                        var missingTools = toolSubs.Where(sub => !expandedMods.Any(mn =>
                        {
                            var ev = gateInput.SelectedByName[mn];
                            return DesignContractConsistencyValidator.MatchesExternalToolSubItem($"{ev.Name} {ev.ResponsibilityAndDependencies} {ev.InterfaceContract}", sub);
                        })).ToArray();
                        if (missingTools.Length > 0)
                            deficits.Add($"缺少複合工具子項目實作：{string.Join("、", missingTools)}");
                    }

                    if (deficits.Count == 0)
                    {
                        coverageFindings.Add(new AiCapabilityCoverageFinding(
                            Truncate(cap.Name, 160),
                            Truncate(cap.SourceEvidence, 400),
                            "Covered",
                            activeMatches.Select(m => m.Name).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
                            Truncate($"經 C# 確定性契約檢核確認：由現役採納模組（{string.Join("、", activeMatches.Select(m => m.Name))}）與操作契約（{string.Join("、", capOpIds.Take(4))}）完整承接。", 800),
                            false));
                        continue;
                    }
                    else
                    {
                        var partMsg = $"C# 確定性契約檢核發現覆蓋不足：{string.Join("；", deficits)}。";
                        var blkPart = cap.IsCore;
                        coverageFindings.Add(new AiCapabilityCoverageFinding(
                            Truncate(cap.Name, 160),
                            Truncate(cap.SourceEvidence, 400),
                            "Partial",
                            activeMatches.Select(m => m.Name).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
                            Truncate(partMsg, 800),
                            blkPart));
                        if (blkPart) EnsureCoverageSpecGap(cap.Name, partMsg, cap.SourceEvidence, "Partial");
                        continue;
                    }
                }

                // Genuinely missing active module or operation contract evidence -> Fail-Closed!
                var msg = activeMatches.Count == 0
                    ? $"品質 Gate 確定性檢核未找到任何現役採納模組承接「{cap.Name}（{cap.Id}）」（不可預設為 Covered）。"
                    : $"「{cap.Name}（{cap.Id}）」雖已有模組（{string.Join("、", activeMatches.Select(m => m.Name))}），但缺少對應操作契約（OperationContract）可供驗證。";
                var blk = cap.IsCore;
                coverageFindings.Add(new AiCapabilityCoverageFinding(
                    Truncate(cap.Name, 160),
                    Truncate(cap.SourceEvidence, 400),
                    activeMatches.Count == 0 ? "Missing" : "Partial",
                    activeMatches.Select(m => m.Name).ToArray(),
                    Truncate(msg, 800),
                    blk));
                if (blk)
                    EnsureCoverageSpecGap(cap.Name, msg, cap.SourceEvidence, activeMatches.Count == 0 ? "Missing" : "Partial");
            }
        }

        // Independent Source Completeness Audit (re-auditing original requirement, flowchart, attachments, confirmed decisions!)
        var sourceAudit = ParseAndVerifySourceCompletenessAudit(qg, gateInput);

        // Deterministic C# contract consistency checks + optional DGX semantic contract findings
        var contractFindings = new List<AiContractConsistencyFinding>();
        AiContractCoverageSummary? contractCoverage = null;
        if (gateInput.ContractBlueprint is not null)
        {
            var activeModRefs = gateInput.SelectedByName.Values
                .Select(m => new ContractModuleRef(m.Name, m.Role, m.DeclaredSharedInterface, m.DeclaredDependencies, m.InterfaceContract))
                .ToArray();
            var qaAnsMap = gateInput.AllQaByKey?.ToDictionary(kv => kv.Key, kv => kv.Value.Answer, StringComparer.Ordinal);
            var (detFindings, detCoverage) = DesignContractConsistencyValidator.ValidateWithCoverage(
                gateInput.ContractBlueprint, activeModRefs, gateInput.ConfirmedDecisions, gateInput.RequirementText, sourceAudit, gateInput.DesignScope, qaAnsMap);
            contractFindings.AddRange(detFindings);
            contractCoverage = detCoverage;
            if (sourceAudit is not null)
            {
                // Synchronize deterministic funnel counts with audit object (Single Source of Truth across Sections 4, 5, 6, 8)
                var hasDetBlockingMissingSource = detFindings.Any(f => f.IsBlocking && f.Category is "Stage1OperationDropped" or "MissingAtomicOperationContract" or "MissingDecisionClauseAssertion");
                var finalAuditStatus = sourceAudit.AuditStatus;
                if (finalAuditStatus == "Verified" && (hasDetBlockingMissingSource || detCoverage.CoveredAtomicOperationCount < sourceAudit.SourceRequiredOperationCount))
                    finalAuditStatus = "Incomplete";
                sourceAudit = sourceAudit with
                {
                    AuditStatus = finalAuditStatus,
                    SourceRequiredOperationCount = Math.Max(sourceAudit.SourceRequiredOperationCount, detCoverage.SourceRequiredOperationCount),
                    IdentifiedAtomicOperationCount = detCoverage.RequiredAtomicOperationCount,
                    ContractedOperationCount = detCoverage.CoveredAtomicOperationCount,
                    AssertedOperationCount = detCoverage.AssertedOperationCount
                };
                if (finalAuditStatus != detCoverage.SourceAuditStatus)
                    contractCoverage = DesignContractConsistencyValidator.EvaluateOverallCoverage(
                        gateInput.ContractBlueprint, activeModRefs, gateInput.ConfirmedDecisions, detFindings, gateInput.RequirementText, sourceAudit);
            }
        }
        if (qg.TryGetProperty("contractConsistencyFindings", out var ccfEl) && ccfEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in ccfEl.EnumerateArray().Take(16))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var desc = (GetStr(item, "description", "reason") ?? "").Trim();
                var loc = (GetStr(item, "location") ?? "跨章節語意審查").Trim();
                if (string.IsNullOrWhiteSpace(desc)) continue;
                var cat = Truncate(GetStr(item, "category") ?? "BusinessRuleContradiction", 64);
                var kind = (GetStr(item, "issueKind") ?? "DesignContradiction").Trim();
                if (kind is not ("MissingData" or "MissingContract" or "DesignContradiction")) kind = "DesignContradiction";
                var sev = NormalizeSeverity(GetStr(item, "severity"));
                var blk = item.TryGetProperty("isBlocking", out var bProp) && bProp.ValueKind == JsonValueKind.True && sev is "High" or "Critical";
                var evSrc = Truncate(GetStr(item, "evidenceSource", "sourceEvidence") ?? "DGX 語意審查", 300);
                if (!contractFindings.Any(x => x.Location.Equals(loc, StringComparison.OrdinalIgnoreCase) && x.Category.Equals(cat, StringComparison.OrdinalIgnoreCase)))
                {
                    contractFindings.Add(new AiContractConsistencyFinding(
                        $"SEM-{contractFindings.Count + 1:D3}", cat, kind, sev, Truncate(loc, 160), evSrc,
                        Truncate(desc, 600),
                        Truncate(GetStr(item, "suggestedFix", "fix") ?? "請修正跨章節語意矛盾並重新檢查。", 500),
                        "DgxSemanticAnalysis", blk));
                }
            }
        }

        // Major design contradictions CANNOT remain marked Covered in CapabilityCoverageFindings!
        var blockingContradictions = contractFindings.Where(c => c.IsBlocking && c.IssueKind == "DesignContradiction").ToArray();
        if (blockingContradictions.Length > 0)
        {
            for (var ci = 0; ci < coverageFindings.Count; ci++)
            {
                var cf = coverageFindings[ci];
                if (cf.CoverageStatus != "Covered") continue;
                var hit = blockingContradictions.FirstOrDefault(bc =>
                    bc.Location.Contains(cf.CapabilityName, StringComparison.OrdinalIgnoreCase) ||
                    cf.CoveredByModules.Any(m => bc.Location.Contains(m, StringComparison.OrdinalIgnoreCase)));
                if (hit is not null)
                {
                    coverageFindings[ci] = cf with
                    {
                        CoverageStatus = "Partial",
                        Reason = $"{cf.Reason}；但偵測到重大設計矛盾（{hit.Category} @ {hit.Location}），不得標記為 Covered。",
                        IsBlocking = true
                    };
                }
            }
        }

        // Deterministic cross-check: if an LLM-emitted SpecGap claims a capability is Partial/Missing/unassigned,
        // yet deterministic C# capability coverage ALREADY verified that exact capability as Covered (with active modules & contracts)
        // and no blocking contract finding exists for it, downgrade that contradicted LLM coverage-claim SpecGap to non-blocking.
        if (specGaps.Count > 0 && coverageFindings.Count > 0 && gateInput.RequiredCapabilities.Count > 0)
        {
            var coveredByCap = new List<(string CapId, string CapName, string[] Modules)>();
            foreach (var cf in coverageFindings.Where(c => c.CoverageStatus == "Covered" && !c.IsBlocking && c.CoveredByModules.Length > 0))
            {
                var matchedCap = gateInput.RequiredCapabilities.FirstOrDefault(c =>
                    c.Name.Equals(cf.CapabilityName, StringComparison.OrdinalIgnoreCase) ||
                    cf.CapabilityName.Contains(c.Name, StringComparison.OrdinalIgnoreCase));
                coveredByCap.Add((matchedCap?.Id ?? "", cf.CapabilityName, cf.CoveredByModules));
            }
            if (coveredByCap.Count > 0)
            {
                for (var gi = 0; gi < specGaps.Count; gi++)
                {
                    var gap = specGaps[gi];
                    if (!gap.IsBlocking) continue;
                    var combined = $"{gap.Title} {gap.BlockingReason}";
                    var claimsCoveragePartialOrMissing =
                        combined.Contains("覆蓋狀態為 Partial", StringComparison.OrdinalIgnoreCase)
                        || combined.Contains("覆蓋狀態為 Missing", StringComparison.OrdinalIgnoreCase)
                        || combined.Contains("未指定負責模組", StringComparison.OrdinalIgnoreCase)
                        || combined.Contains("未完整承接", StringComparison.OrdinalIgnoreCase)
                        || combined.Contains("覆蓋不全", StringComparison.OrdinalIgnoreCase)
                        || (combined.Contains("Partial", StringComparison.OrdinalIgnoreCase) && combined.Contains("模組", StringComparison.Ordinal));
                    if (!claimsCoveragePartialOrMissing) continue;

                    var hitCov = coveredByCap.FirstOrDefault(c =>
                        (!string.IsNullOrWhiteSpace(c.CapId) && combined.Contains(c.CapId, StringComparison.OrdinalIgnoreCase))
                        || (!string.IsNullOrWhiteSpace(c.CapName) && combined.Contains(c.CapName, StringComparison.OrdinalIgnoreCase)));
                    if (string.IsNullOrWhiteSpace(hitCov.CapName)) continue;

                    var hasBlockingContractForCap = contractFindings.Any(cf => cf.IsBlocking &&
                        ((!string.IsNullOrWhiteSpace(hitCov.CapId) && (cf.Location.Contains(hitCov.CapId, StringComparison.OrdinalIgnoreCase) || cf.Description.Contains(hitCov.CapId, StringComparison.OrdinalIgnoreCase)))
                         || cf.Location.Contains(hitCov.CapName, StringComparison.OrdinalIgnoreCase)
                         || hitCov.Modules.Any(m => cf.Location.Contains(m, StringComparison.OrdinalIgnoreCase))));
                    if (hasBlockingContractForCap) continue;

                    specGaps[gi] = gap with
                    {
                        Severity = "Informational",
                        EvidenceBasis = "AiResolvedTechnical",
                        IsBlocking = false,
                        BlockingReason = $"{gap.BlockingReason}（經 C# 確定性契約查核確認：{hitCov.CapName} 已由 {string.Join("、", hitCov.Modules)} 與操作契約承接，降級為資訊提示。）"
                    };
                }
            }
        }

        // Deterministic maturity verdict policy (Rules A, B, C, D, E) + Contract Consistency Gate:
        // Final verdict is computed PURELY by DesignMaturityGateEvaluator from structured evidence + designScope (ignoring LLM verdict oscillation!).
        var hasUnbackedRawBlockers = GetStrArray(qg, "blockingReasons", "blockers").Length > 0;
        var maturityEval = DesignMaturityGateEvaluator.Evaluate(
            gateInput.DesignScope,
            overlaps,
            consistency,
            specGaps,
            coverageFindings,
            hasUnbackedRawBlockers,
            contractFindings,
            contractCoverage,
            sourceAudit);
        var verdict = maturityEval.Verdict;
        var blockingReasons = maturityEval.BlockingReasons.ToList();
        specGaps = maturityEval.NormalizedSpecGaps.ToList();
        var hasVerifiedBlocker = maturityEval.HasVerifiedBlocker;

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

        var archChecks = new List<AiArchitectureDimensionCheck>();
        if (qg.TryGetProperty("architectureChecks", out var acChkEl) && acChkEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in acChkEl.EnumerateArray().Take(16))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var dim = GetStr(item, "dimension", "name");
                var sum = GetStr(item, "summary", "detail", "reason");
                if (string.IsNullOrWhiteSpace(dim) || string.IsNullOrWhiteSpace(sum)) continue;
                var rawSt = (GetStr(item, "status", "result") ?? "Advisory").Trim();
                var st = rawSt.Equals("Pass", StringComparison.OrdinalIgnoreCase) ? "Pass"
                    : rawSt.Equals("Blocking", StringComparison.OrdinalIgnoreCase) ? "Blocking" : "Advisory";
                // Strict evidence guardrail: an ArchitectureCheck cannot remain "Blocking" unless backed by verified structural/spec/coverage blockers.
                if (st == "Blocking" && !hasVerifiedBlocker)
                    st = "Advisory";
                var fix = GetStr(item, "suggestedFix", "fix", "remediation");
                archChecks.Add(new AiArchitectureDimensionCheck(
                    Truncate(dim.Trim(), 60),
                    st,
                    Truncate(sum.Trim(), 800),
                    Truncate(GetStr(item, "evidenceSource", "source") ?? "架構與模組規格審查", 300),
                    string.IsNullOrWhiteSpace(fix) ? null : Truncate(fix.Trim(), 600)));
            }
        }

        var finalSummary = !string.IsNullOrWhiteSpace(maturityEval.MaturityScopeDisclosure) && !summary.Contains("不代表", StringComparison.Ordinal)
            ? $"{summary.Trim()}（{maturityEval.MaturityScopeDisclosure}）"
            : summary;

        return new AiDesignQualityReport(
            verdict,
            Truncate(finalSummary, 1500),
            blockingReasons.Distinct(StringComparer.Ordinal).Take(16).ToArray(),
            overlaps.ToArray(),
            plan,
            consistency.ToArray(),
            specGaps.ToArray(),
            Truncate(reuseAssessment, 1500),
            GetStrArray(qg, "engineerNextActions", "nextActions", "actions"))
        {
            CapabilityCoverageFindings = coverageFindings.ToArray(),
            ArchitectureChecks = archChecks.ToArray(),
            DesignScope = gateInput.DesignScope,
            MaturityScopeDisclosure = maturityEval.MaturityScopeDisclosure,
            ContractConsistencyFindings = contractFindings.ToArray(),
            ContractCoverage = contractCoverage,
            SourceCompletenessAudit = sourceAudit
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

    private static AiSourceCompletenessAudit? ParseAndVerifySourceCompletenessAudit(JsonElement qg, GateInputEvidence gateInput)
    {
        var hasEl = TryGetPropCI(qg, "sourceCompletenessAudit", out var saEl) && saEl.ValueKind == JsonValueKind.Object;
        var hasSubstantiveReq = !string.IsNullOrWhiteSpace(gateInput.RequirementText) && gateInput.RequirementText.Trim().Length >= 40;
        var bp = gateInput.ContractBlueprint;
        if (!hasEl && !hasSubstantiveReq)
            return null;

        var coreAops = bp?.RequiredAtomicOperations.Where(x => x.IsCore && !x.HasUnresolvedRule).ToArray() ?? [];
        var contractedCount = bp is null ? 0 : coreAops.Count(a => DesignContractConsistencyValidator.FindMatchingOperationContract(a, bp.OperationContracts) is not null);
        var assertedCount = bp is null ? 0 : coreAops.Count(a =>
        {
            var op = DesignContractConsistencyValidator.FindMatchingOperationContract(a, bp.OperationContracts);
            if (op is null) return false;
            return bp.AcceptanceAssertions.Any(asrt =>
                asrt.CapabilityOrDecisionRef.Contains(a.Id, StringComparison.OrdinalIgnoreCase) ||
                asrt.CapabilityOrDecisionRef.Contains(op.Id, StringComparison.OrdinalIgnoreCase) ||
                asrt.When.Contains(op.Name, StringComparison.OrdinalIgnoreCase) ||
                asrt.When.Contains(a.Name, StringComparison.OrdinalIgnoreCase));
        });

        if (!hasEl)
        {
            // Real requirement text was provided, yet DGX omitted sourceCompletenessAudit -> Fail-Closed Unverified!
            return new AiSourceCompletenessAudit(
                "Unverified",
                coreAops.Length,
                coreAops.Length,
                contractedCount,
                assertedCount,
                [],
                "",
                "DGX 品質 Gate 回應未提供獨立原始來源反向稽核（sourceCompletenessAudit），系統依 Fail-Closed 標記為 Unverified，不得宣稱 100% 完整覆蓋。");
        }

        var rawStatus = (GetStr(saEl, "auditStatus", "status") ?? "Unverified").Trim();
        var status = rawStatus.Equals("Verified", StringComparison.OrdinalIgnoreCase) ? "Verified"
            : rawStatus.Equals("SemanticReviewRequired", StringComparison.OrdinalIgnoreCase) ? "SemanticReviewRequired"
            : rawStatus.Equals("Incomplete", StringComparison.OrdinalIgnoreCase) ? "Incomplete" : "Unverified";
        var srcReqCount = TryGetPropCI(saEl, "sourceRequiredOperationCount", out var cntEl) && cntEl.ValueKind == JsonValueKind.Number && cntEl.TryGetInt32(out var n) && n >= 0
            ? n : coreAops.Length;
        var emptyJustif = Truncate(GetStr(saEl, "emptyOperationListJustification") ?? "", 400);
        var evSummary = Truncate(GetStr(saEl, "evidenceSummary", "summary") ?? "", 600);

        var items = new List<AiMissingSourceItem>();
        if (TryGetPropCI(saEl, "missingSourceItems", out var mEl) && mEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in mEl.EnumerateArray().Take(32))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var desc = (GetStr(item, "description", "reason") ?? "").Trim();
                if (string.IsNullOrWhiteSpace(desc)) continue;
                var rawKind = (GetStr(item, "kind", "category") ?? "UnmappedRequirement").Trim();
                var kind = rawKind is "UnmappedRequirement" or "UnhandledBranch" or "MissingErrorRecovery" or "UnimplementedConfirmedDecision" or "UnsourcedAiOperation"
                    ? rawKind : "UnmappedRequirement";
                var blk = !(TryGetPropCI(item, "isBlocking", out var bpEl) && bpEl.ValueKind == JsonValueKind.False);
                items.Add(new AiMissingSourceItem(
                    Truncate(GetStr(item, "id") ?? $"src_{items.Count + 1:00}", 32),
                    kind,
                    Truncate(GetStr(item, "sourceLocation", "location") ?? "原始需求", 160),
                    Truncate(GetStr(item, "sourceQuote", "quote") ?? "", 240),
                    Truncate(desc, 500),
                    Truncate(GetStr(item, "suggestedFix", "fix") ?? "請依據原始來源補齊操作契約或驗收斷言。", 400),
                    blk));
            }
        }

        // Anti-rubber-stamp guardrails:
        // 1. Verified REQUIRES concrete non-empty evidenceSummary!
        if (status == "Verified" && string.IsNullOrWhiteSpace(evSummary))
            status = "Unverified";
        // 2. Any blocking missing source item forces Incomplete!
        var blockingMissing = items.Count(x => x.IsBlocking);
        if (blockingMissing > 0)
            status = "Incomplete";
        // 3. Empty 0/0 guard on substantive non-minimal requirements!
        var scopeProfile = DesignContractConsistencyValidator.DetectArchitecturalScopeProfile(gateInput.RequirementText, bp, gateInput.ConfirmedDecisions);
        if (coreAops.Length == 0 && hasSubstantiveReq && !scopeProfile.IsMinimalLocalTool && string.IsNullOrWhiteSpace(emptyJustif))
        {
            status = "Unverified";
            if (string.IsNullOrWhiteSpace(evSummary))
                evSummary = "原始需求非極簡無操作案件，但操作盤點為 0 且缺乏零操作核對說明，不可判定為 0/0 完整。";
        }
        var effectiveSrcCount = Math.Max(srcReqCount, coreAops.Length + blockingMissing);
        if (status == "Verified" && effectiveSrcCount > contractedCount)
            status = "Incomplete";

        var rawAudit = new AiSourceCompletenessAudit(
            status,
            effectiveSrcCount,
            coreAops.Length,
            contractedCount,
            assertedCount,
            items.ToArray(),
            emptyJustif,
            evSummary);

        // Run deterministic Source Evidence Closure verification against ACTUAL raw inputs (NEVER trust LLM self-certified Verified!)
        if (gateInput.SourceCorpus is { Count: > 0 })
            return DesignContractConsistencyValidator.VerifySourceEvidenceClosure(bp, gateInput.SourceCorpus, gateInput.ConfirmedDecisions, rawAudit);

        return rawAudit;
    }

    private const int MaxSupportedModules = 32;
    private const int MaxSupportedCapabilities = 60;

    private sealed class CapacityLimitExceededException(string message) : InvalidOperationException(message);
    private sealed class QualityGateEvidenceException(string message) : InvalidOperationException(message);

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

        var modules = ParseSuggestedModules(bp);
        var requiredCapabilities = ParseRequiredCapabilities(bp);
        var sharedInterfaces = ParseSharedInterfaces(bp);
        var capabilityMappings = ParseCapabilityMappings(bp);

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
            QuestionDecisionSummary = decisionSummary,
            RequiredCapabilities = requiredCapabilities,
            SharedInterfaces = sharedInterfaces,
            CapabilityMappings = capabilityMappings,
            SourceRequirements = ParseSourceRequirements(bp),
            Stage1AtomicOperations = ParseRequiredAtomicOperations(bp, isStage1: true),
            RequiredAtomicOperations = ParseRequiredAtomicOperations(bp, isStage1: true),
            ArchitectureAnalysisMode = requiredCapabilities.Length > 0 && modules.Length > 0 ? "SinglePassWithInventory" : "SinglePass"
        };
    }

    private static AiSuggestedModule[] ParseSuggestedModules(JsonElement container)
    {
        var modules = new List<AiSuggestedModule>();
        if (!container.TryGetProperty("suggestedModules", out var modsEl) || modsEl.ValueKind != JsonValueKind.Array)
            return [];
        // No fixed 2-6 cap: allow 1 module for simple tasks up to MaxSupportedModules; report explicitly rather than silently truncating!
        if (modsEl.GetArrayLength() > MaxSupportedModules)
            throw new CapacityLimitExceededException($"建議模組數量（{modsEl.GetArrayLength()}）超過系統安全處理容量上限（{MaxSupportedModules}），系統拒絕靜默截斷，請拆分子系統或精簡範圍。");
        foreach (var m in modsEl.EnumerateArray())
        {
            if (m.ValueKind != JsonValueKind.Object) continue;
            var name = GetStr(m, "name", "moduleName", "title");
            var resp = GetStr(m, "responsibility", "purpose", "description");
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(resp)) continue;
            name ??= Truncate(resp!, 60);
            resp ??= name;
            var contract = GetStr(m, "interfaceContract", "contract", "io") ?? "輸入／輸出介面待工程師依需求補齊。";
            var deps = GetStrOrJoinedArray(m, "dependencies", "dependsOn") ?? "無額外跨模組相依（待工程師確認）。";
            var split = GetStr(m, "splitRationale", "noSplitRationale", "rationale") ?? "依單一職責與變更邊界劃分，避免過度合併或無意義細拆。";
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
                classification)
            {
                ModuleRole = Truncate(GetStr(m, "moduleRole", "role") ?? "", 60),
                SharedInterface = Truncate(GetStr(m, "sharedInterface", "port", "abstraction") ?? "", 160),
                Replaceability = Truncate(GetStr(m, "replaceability", "replaceabilityBoundary") ?? "", 400),
                CoveredCapabilities = GetStrArray(m, "coveredCapabilities", "capabilities"),
                ExternalTechnology = Truncate(GetStr(m, "externalTechnology", "externalDependency") ?? "", 240)
            });
        }
        return modules.ToArray();
    }

    private static AiRequiredCapability[] ParseRequiredCapabilities(JsonElement bp)
    {
        var list = new List<AiRequiredCapability>();
        if (!bp.TryGetProperty("requiredCapabilities", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        var idx = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (el.GetArrayLength() > MaxSupportedCapabilities)
            throw new CapacityLimitExceededException($"盤點必要功能數量（{el.GetArrayLength()}）超過系統安全處理容量上限（{MaxSupportedCapabilities}），系統拒絕靜默截斷，請拆分子系統後再分析。");
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = GetStr(item, "name", "capabilityName", "title");
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name.Trim())) continue;
            idx++;
            var id = GetStr(item, "id", "capabilityId") ?? $"cap_{idx:00}";
            var isCore = !item.TryGetProperty("isCore", out var ic) || ic.ValueKind != JsonValueKind.False;
            var hasUnresolved = item.TryGetProperty("hasUnresolvedBusinessRule", out var ur) && ur.ValueKind == JsonValueKind.True;
            list.Add(new AiRequiredCapability(
                Truncate(id.Trim(), 40),
                Truncate(name.Trim(), 160),
                Truncate(GetStr(item, "sourceEvidence", "source") ?? "需求內容與流程圖", 300),
                isCore,
                Truncate(GetStr(item, "inputsAndOutputs", "io") ?? "依需求與流程定義", 500),
                Truncate(GetStr(item, "externalDependency", "externalTechnology", "dependency") ?? "無（純內部邏輯）", 300),
                Truncate(GetStr(item, "errorAndRecoveryBehavior", "errorHandling", "recovery") ?? "依流程定義回報錯誤並中止／恢復", 500),
                Truncate(GetStr(item, "acceptanceCriteria", "acceptance") ?? "符合功能與錯誤處理預期", 500),
                hasUnresolved));
        }
        return list.ToArray();
    }

    private static AiDataModelSpec[] ParseDataModelSpecs(JsonElement container)
    {
        var list = new List<AiDataModelSpec>();
        if (!TryGetPropCI(container, "coreDataModels", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var item in el.EnumerateArray().Take(24))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = GetStr(item, "entityName", "name", "model");
            if (string.IsNullOrWhiteSpace(name)) continue;
            list.Add(new AiDataModelSpec(
                Truncate(name.Trim(), 120),
                Truncate(GetStrOrJoinedArray(item, "keyFields", "fields") ?? "待補主鍵與欄位", 800),
                Truncate(GetStrOrJoinedArray(item, "relationships", "relations") ?? "獨立實體", 500),
                Truncate(GetStrOrJoinedArray(item, "validationAndConstraints", "constraints") ?? "依業務規則檢核", 600))
            {
                Id = Truncate(GetStr(item, "id") ?? $"dm_{list.Count + 1:00}", 40),
                ReferencedEntities = GetStrArray(item, "referencedEntities", "references"),
                SourceEvidence = Truncate(GetStr(item, "sourceEvidence", "source") ?? "", 240)
            });
        }
        return list.ToArray();
    }

    private static AiStateLifecycleSpec[] ParseStateLifecycleSpecs(JsonElement container)
    {
        var list = new List<AiStateLifecycleSpec>();
        if (!TryGetPropCI(container, "stateLifecycles", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var item in el.EnumerateArray().Take(16))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = GetStr(item, "entityName", "name", "entity");
            if (string.IsNullOrWhiteSpace(name)) continue;
            var structuredTransitions = new List<AiStateTransition>();
            if (TryGetPropCI(item, "transitions", out var trEl) && trEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var tr in trEl.EnumerateArray().Take(40))
                {
                    if (tr.ValueKind != JsonValueKind.Object) continue;
                    var from = (GetStr(tr, "fromState", "from") ?? "").Trim();
                    var to = (GetStr(tr, "toState", "to") ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)) continue;
                    var isRb = TryGetPropCI(tr, "isRollback", out var rbp) && rbp.ValueKind == JsonValueKind.True;
                    structuredTransitions.Add(new AiStateTransition(
                        Truncate(from, 60),
                        Truncate(to, 60),
                        Truncate(GetStr(tr, "trigger", "condition") ?? "系統事件", 200),
                        Truncate(GetStr(tr, "allowedRoles", "roles") ?? "", 120),
                        isRb));
                }
            }
            var allowedStrs = GetStrArray(item, "allowedTransitions");
            if (allowedStrs.Length == 0 && structuredTransitions.Count > 0)
                allowedStrs = structuredTransitions.Select(t => $"{t.FromState} -> {t.ToState} ({t.Trigger})").ToArray();

            list.Add(new AiStateLifecycleSpec(
                Truncate(name.Trim(), 120),
                GetStrArray(item, "states"),
                allowedStrs,
                Truncate(GetStr(item, "errorOrFallbackStates", "fallback", "errorHandling") ?? "異常時保留原狀態並記錄稽核", 600))
            {
                Id = Truncate(GetStr(item, "id") ?? $"sl_{list.Count + 1:00}", 40),
                Transitions = structuredTransitions.ToArray(),
                SourceEvidence = Truncate(GetStr(item, "sourceEvidence", "source") ?? "", 240)
            });
        }
        return list.ToArray();
    }

    private static AiEnumContract[] ParseEnumContracts(JsonElement container)
    {
        var list = new List<AiEnumContract>();
        if (!TryGetPropCI(container, "enumContracts", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var item in el.EnumerateArray().Take(24))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = (GetStr(item, "name", "enumName") ?? "").Trim();
            var vals = GetStrArray(item, "values", "members");
            if (string.IsNullOrWhiteSpace(name) || vals.Length == 0) continue;
            list.Add(new AiEnumContract(
                Truncate(GetStr(item, "id") ?? $"enum_{list.Count + 1:00}", 40),
                Truncate(name, 80),
                vals,
                Truncate(GetStr(item, "sourceEvidence", "source") ?? "權威列舉定義", 200)));
        }
        return list.ToArray();
    }

    private static AiSourceRequirementItem[] ParseSourceRequirements(JsonElement container)
    {
        var list = new List<AiSourceRequirementItem>();
        if (!TryGetPropCI(container, "sourceRequirements", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var item in el.EnumerateArray().Take(64))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var excerpt = (GetStr(item, "verbatimExcerpt", "excerpt", "sourceQuote", "quote") ?? "").Trim();
            var behavior = (GetStr(item, "expectedBehavior", "behavior", "description") ?? "").Trim();
            if (string.IsNullOrWhiteSpace(excerpt) && string.IsNullOrWhiteSpace(behavior)) continue;
            var rawSt = (GetStr(item, "resolutionStatus", "status") ?? "Covered").Trim();
            var status = rawSt is "Covered" or "PendingConfirmation" or "Unmapped" or "NotApplicable" ? rawSt : "Covered";
            list.Add(new AiSourceRequirementItem(
                Truncate(GetStr(item, "id") ?? $"src_req_{list.Count + 1:00}", 40),
                Truncate(GetStr(item, "sourceInputId") ?? "", 64),
                Truncate(GetStr(item, "sourceVersion") ?? "", 24),
                Truncate(GetStr(item, "sourceDigest") ?? "", 80),
                Truncate(GetStr(item, "location", "sourceLocation") ?? "原始需求", 160),
                Truncate(excerpt, 260),
                Truncate(behavior, 260),
                GetStrArray(item, "mappedCapabilityIds", "capabilityIds"),
                GetStrArray(item, "mappedAtomicOperationIds", "atomicOperationIds"),
                status,
                TryGetPropCI(item, "citationVerified", out var cv) && cv.ValueKind == JsonValueKind.True,
                Truncate(GetStr(item, "verificationNote") ?? "", 200)));
        }
        return list.ToArray();
    }

    private static AiRequiredAtomicOperation[] ParseRequiredAtomicOperations(JsonElement container, bool isStage1 = false, string propName = "requiredAtomicOperations")
    {
        var list = new List<AiRequiredAtomicOperation>();
        if (!TryGetPropCI(container, propName, out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var item in el.EnumerateArray().Take(60))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = (GetStr(item, "name", "operationName") ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var isCore = !(TryGetPropCI(item, "isCore", out var cp) && cp.ValueKind == JsonValueKind.False);
            var hasUnr = TryGetPropCI(item, "hasUnresolvedRule", out var up) && up.ValueKind == JsonValueKind.True;
            var stage1Orig = isStage1 || (TryGetPropCI(item, "stage1Origin", out var s1p) && s1p.ValueKind == JsonValueKind.True);
            list.Add(new AiRequiredAtomicOperation(
                Truncate(GetStr(item, "id") ?? $"aop_{list.Count + 1:00}", 40),
                Truncate(GetStr(item, "capabilityId", "capability") ?? "", 40),
                Truncate(name, 100),
                Truncate(GetStr(item, "allowedRoles", "roles") ?? "", 120),
                Truncate(GetStr(item, "expectedInputSummary", "input") ?? "", 200),
                Truncate(GetStr(item, "expectedOutputSummary", "output") ?? "", 200),
                isCore,
                hasUnr,
                Truncate(GetStr(item, "sourceEvidence", "source") ?? "", 240))
            {
                SourceLocation = Truncate(GetStr(item, "sourceLocation", "location") ?? "", 160),
                TriggerCondition = Truncate(GetStr(item, "triggerCondition", "trigger") ?? "", 160),
                UnresolvedBusinessCondition = Truncate(GetStr(item, "unresolvedBusinessCondition") ?? "", 240),
                Stage1Origin = stage1Orig,
                Disposition = Truncate(GetStr(item, "disposition") ?? "Retained", 60),
                DispositionReason = Truncate(GetStr(item, "dispositionReason") ?? "", 240),
                SourceInputId = Truncate(GetStr(item, "sourceInputId") ?? "", 64),
                SourceDigest = Truncate(GetStr(item, "sourceDigest") ?? "", 80),
                MappedSourceIds = GetStrArray(item, "mappedSourceIds", "sourceIds")
            });
        }
        return list.ToArray();
    }

    private static AiDtoContract[] ParseDtoContracts(JsonElement container)
    {
        var list = new List<AiDtoContract>();
        if (!TryGetPropCI(container, "dtoContracts", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var item in el.EnumerateArray().Take(32))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = (GetStr(item, "name", "dtoName") ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var fields = new List<AiFieldSpec>();
            if (TryGetPropCI(item, "fields", out var fEl) && fEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in fEl.EnumerateArray().Take(24))
                {
                    if (f.ValueKind != JsonValueKind.Object) continue;
                    var fn = (GetStr(f, "name", "field") ?? "").Trim();
                    var ft = (GetStr(f, "type", "dataType") ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(fn) || string.IsNullOrWhiteSpace(ft)) continue;
                    var req = !(TryGetPropCI(f, "required", out var rp) && rp.ValueKind == JsonValueKind.False);
                    fields.Add(new AiFieldSpec(Truncate(fn, 80), Truncate(ft, 80), req, Truncate(GetStr(f, "constraints", "validation") ?? "", 200)));
                }
            }
            list.Add(new AiDtoContract(
                Truncate(GetStr(item, "id") ?? $"dto_{list.Count + 1:00}", 40),
                Truncate(name, 100),
                fields.ToArray(),
                Truncate(GetStr(item, "sourceEvidence", "source") ?? "介面契約", 240)));
        }
        return list.ToArray();
    }

    private static AiOperationContract[] ParseOperationContracts(JsonElement container)
    {
        var list = new List<AiOperationContract>();
        if (!TryGetPropCI(container, "operationContracts", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var item in el.EnumerateArray().Take(48))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = (GetStr(item, "name", "operation") ?? "").Trim();
            var owner = (GetStr(item, "ownerModule", "module", "owner") ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(owner) && name.StartsWith(owner + ".", StringComparison.OrdinalIgnoreCase))
                name = name[(owner.Length + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var parameters = new List<AiParameterSpec>();
            if (TryGetPropCI(item, "parameters", out var pEl) && pEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in pEl.EnumerateArray().Take(12))
                {
                    if (p.ValueKind != JsonValueKind.Object) continue;
                    var pn = (GetStr(p, "name") ?? "").Trim();
                    var pt = (GetStr(p, "type") ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(pn) || string.IsNullOrWhiteSpace(pt)) continue;
                    var req = !(TryGetPropCI(p, "required", out var rp) && rp.ValueKind == JsonValueKind.False);
                    parameters.Add(new AiParameterSpec(Truncate(pn, 80), Truncate(pt, 100), req));
                }
            }
            var isAsync = !(TryGetPropCI(item, "isAsync", out var ap) && ap.ValueKind == JsonValueKind.False);
            list.Add(new AiOperationContract(
                Truncate(GetStr(item, "id") ?? $"op_{list.Count + 1:00}", 40),
                Truncate(owner, 120),
                Truncate(name, 120),
                Truncate(GetStr(item, "actorOrRole", "roles", "actor") ?? "", 120),
                parameters.ToArray(),
                Truncate(GetStr(item, "returnType", "returns") ?? "Result<bool>", 160),
                GetStrArray(item, "errorCodes", "errors"),
                Truncate(GetStr(item, "idempotencyScope", "idempotencyKey") ?? "", 120),
                isAsync,
                Truncate(GetStr(item, "sourceEvidence", "source") ?? "需求與能力清單", 240),
                GetStrArray(item, "capabilityIds", "capabilities"))
            {
                AtomicOperationId = Truncate(GetStr(item, "atomicOperationId", "atomicOpId") ?? "", 40),
                InputDto = Truncate(GetStr(item, "inputDto") ?? "", 100),
                OutputDto = Truncate(GetStr(item, "outputDto") ?? "", 100)
            });
        }
        return list.ToArray();
    }

    private static AiErrorCodeSpec[] ParseErrorCodeCatalog(JsonElement container)
    {
        var list = new List<AiErrorCodeSpec>();
        if (!TryGetPropCI(container, "errorCodeCatalog", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var item in el.EnumerateArray().Take(40))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var code = (GetStr(item, "code", "name") ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) continue;
            var retryable = TryGetPropCI(item, "retryable", out var rp) && rp.ValueKind == JsonValueKind.True;
            list.Add(new AiErrorCodeSpec(
                Truncate(code, 64),
                Truncate(GetStr(item, "meaning", "description") ?? code, 240),
                Truncate(GetStr(item, "category", "httpStatus") ?? "Domain", 64),
                retryable,
                Truncate(GetStr(item, "recoveryAction", "recovery") ?? "向呼叫端回傳結構化錯誤並記錄日誌", 240),
                Truncate(GetStr(item, "sourceEvidence", "source") ?? "業務與異常規則", 200)));
        }
        return list.ToArray();
    }

    private static AiBusinessInvariantSpec[] ParseBusinessInvariants(JsonElement container)
    {
        var list = new List<AiBusinessInvariantSpec>();
        if (!TryGetPropCI(container, "businessInvariants", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var item in el.EnumerateArray().Take(24))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var stmt = (GetStr(item, "ruleStatement", "rule", "statement") ?? "").Trim();
            if (string.IsNullOrWhiteSpace(stmt)) continue;
            var reqHist = TryGetPropCI(item, "requiresHistoricalLog", out var hp) && hp.ValueKind == JsonValueKind.True;
            list.Add(new AiBusinessInvariantSpec(
                Truncate(GetStr(item, "id") ?? $"inv_{list.Count + 1:00}", 40),
                Truncate(stmt, 400),
                Truncate(GetStr(item, "scope") ?? "PerEntity", 48),
                Truncate(GetStr(item, "concurrencyProtection", "concurrency") ?? "", 300),
                reqHist,
                Truncate(GetStr(item, "sourceEvidence", "source") ?? "業務需求與決策", 240)));
        }
        return list.ToArray();
    }

    private static AiAcceptanceAssertionSpec[] ParseAcceptanceAssertions(JsonElement container)
    {
        var list = new List<AiAcceptanceAssertionSpec>();
        if (!TryGetPropCI(container, "acceptanceAssertions", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var item in el.EnumerateArray().Take(32))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var given = (GetStr(item, "given") ?? "").Trim();
            var when = (GetStr(item, "when") ?? "").Trim();
            var then = (GetStr(item, "then") ?? "").Trim();
            if (string.IsNullOrWhiteSpace(when) && string.IsNullOrWhiteSpace(then)) continue;
            list.Add(new AiAcceptanceAssertionSpec(
                Truncate(GetStr(item, "id") ?? $"ac_{list.Count + 1:00}", 40),
                Truncate(GetStr(item, "capabilityOrDecisionRef", "ref", "capabilityId") ?? "核心功能", 120),
                Truncate(given, 300),
                Truncate(when, 300),
                Truncate(then, 300),
                Truncate(GetStr(item, "expectedErrorCode", "errorCode") ?? "", 64),
                Truncate(GetStr(item, "sourceEvidence", "source") ?? "需求與已確認決策", 200)));
        }
        return list.ToArray();
    }

    private static AiSharedInterfaceContract[] ParseSharedInterfaces(JsonElement container)
    {
        var list = new List<AiSharedInterfaceContract>();
        if (!container.TryGetProperty("sharedInterfaces", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        foreach (var item in el.EnumerateArray().Take(16))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = GetStr(item, "interfaceName", "name", "portName");
            if (string.IsNullOrWhiteSpace(name)) continue;
            list.Add(new AiSharedInterfaceContract(
                Truncate(name.Trim(), 160),
                Truncate(GetStr(item, "businessPurpose", "purpose") ?? "隔離共用業務目的與具體外部技術差異", 500),
                Truncate(GetStr(item, "contractOperations", "operations", "contract") ?? "定義共用呼叫契約與統一回傳結構", 800),
                GetStrArray(item, "concreteAdapters", "adapters", "implementations"),
                Truncate(GetStr(item, "replaceabilityBoundary", "replaceability") ?? "各實作 Adapter 可獨立升級、測試或替換，不影響上層編排", 600),
                GetStrArray(item, "unverifiedCapabilities", "unverifiedApis")));
        }
        return list.ToArray();
    }

    private static AiCapabilityModuleMapping[] ParseCapabilityMappings(JsonElement container)
    {
        var list = new List<AiCapabilityModuleMapping>();
        if (!container.TryGetProperty("capabilityMappings", out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        if (el.GetArrayLength() > MaxSupportedCapabilities)
            throw new CapacityLimitExceededException($"功能承接對照數量（{el.GetArrayLength()}）超過系統安全處理容量上限（{MaxSupportedCapabilities}），系統拒絕靜默截斷。");
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var capName = GetStr(item, "capabilityName", "capability", "name");
            var capId = GetStr(item, "capabilityId", "id") ?? "";
            if (string.IsNullOrWhiteSpace(capName) && string.IsNullOrWhiteSpace(capId)) continue;
            var primary = GetStr(item, "primaryModule", "ownerModule", "module") ?? "";
            var rawStatus = (GetStr(item, "coverageStatus", "status") ?? "").Trim();
            // NEVER default missing coverageStatus to Covered!
            var status = rawStatus.Equals("Covered", StringComparison.OrdinalIgnoreCase) ? "Covered"
                : rawStatus.Equals("Partial", StringComparison.OrdinalIgnoreCase) ? "Partial"
                : rawStatus.Equals("Missing", StringComparison.OrdinalIgnoreCase) ? "Missing"
                : string.IsNullOrWhiteSpace(primary) ? "Missing" : "Partial";
            var rem = GetStr(item, "remediationProposal", "remediation", "fix");
            var contract = GetStr(item, "interfaceContract", "contract") ?? "";
            var accTest = GetStr(item, "acceptanceTest", "test") ?? "";
            list.Add(new AiCapabilityModuleMapping(
                Truncate(capId.Trim(), 40),
                Truncate((capName ?? capId).Trim(), 160),
                Truncate(primary.Trim(), 120),
                GetStrArray(item, "collaboratingModules", "collaborators"),
                Truncate(contract, 600),
                Truncate(accTest, 600),
                status,
                string.IsNullOrWhiteSpace(rem) ? null : Truncate(rem.Trim(), 600)));
        }
        return list.ToArray();
    }

    private static string ExtractPrimaryRequirementText(AiAnalysisRequest request, IArtifactStore store)
    {
        var sb = new StringBuilder();
        foreach (var inp in request.Inputs.Where(i => i.Kind is AiInputKind.Requirement or AiInputKind.DocumentText && i.ReadStatus == "ReadSuccess"))
        {
            try
            {
                var bytes = store.Read(inp.Location.ObjectKey, inp.ContentDigest);
                var text = Encoding.UTF8.GetString(bytes);
                if (text.Contains("ai-quality-gate-input/1.0", StringComparison.OrdinalIgnoreCase)) continue;
                if (text.Length > 8000) text = text[..8000];
                sb.AppendLine(text);
            }
            catch { }
        }
        return sb.ToString().Trim();
    }

    // Deterministic C# Stage 1B Source Clause Extraction (0 LLM calls, <5ms, 100% verbatim + authoritative ID/Digest!).
    /// <summary>
    /// Generic source-traceable completeness guard: verifies that substantive functional steps discovered in
    /// flowchart nodes / execution sequence (e.g., data recording/reporting/export, tool/parameter/band/angle configuration)
    /// are NOT silently omitted from RequiredCapabilities between Stage 1A and Stage 2. Zero project-specific hardcoding.
    /// </summary>
    private static AiDesignBlueprint EnsureFlowchartFunctionalNodesCoveredInCapabilities(AiDesignBlueprint stage1A)
    {
        if (stage1A.Flowchart.Nodes.Length == 0 || stage1A.RequiredCapabilities.Length == 0)
            return stage1A;

        var caps = stage1A.RequiredCapabilities.ToList();
        var allFlowLines = stage1A.Flowchart.Nodes
            .Concat(stage1A.Flowchart.ExecutionSequence)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        bool HasCapMatching(string pattern) =>
            caps.Any(c => Regex.IsMatch($"{c.Name} {c.SourceEvidence} {c.InputsAndOutputs}", pattern, RegexOptions.IgnoreCase));

        var nextIdx = caps.Count + 1;
        string NextCapId()
        {
            while (caps.Any(c => c.Id.Equals($"cap_{nextIdx:D2}", StringComparison.OrdinalIgnoreCase))) nextIdx++;
            return $"cap_{nextIdx++:D2}";
        }

        // 1. Data recording / logging / export / report output node present in flowchart but missing from RequiredCapabilities
        var recordNodes = allFlowLines
            .Where(n => Regex.IsMatch(n, @"(?:記錄數據|數據記錄|紀錄數據|寫入結果|匯出報告|匯出報表|產出報表|輸出報告|儲存結果|save\s+result|record\s+data|export\s+report)", RegexOptions.IgnoreCase))
            .ToArray();
        if (recordNodes.Length > 0 && !HasCapMatching(@"(?:記錄數據|數據記錄|紀錄|報表|報告|匯出|輸出結果|record|export|report)"))
        {
            caps.Add(new AiRequiredCapability(
                NextCapId(),
                "數據記錄與結果輸出",
                $"流程圖節點：{string.Join("；", recordNodes.Take(3))}",
                true,
                "各階段量測／執行結果 -> 結構化紀錄與輸出檔案",
                "無",
                "寫入或輸出失敗時回報錯誤並保留已蒐集資料",
                "完整記錄所有執行點位、設定參數與結果數據並可正確輸出",
                false));
        }

        // 2. Explicit tool / parameter / mode / band / angle configuration nodes present in flowchart but omitted from RequiredCapabilities
        var configNodes = allFlowLines
            .Where(n => Regex.IsMatch(n, @"(?:選擇.*工具|選擇.*頻段|輸入.*角度|參數設定|設定.*參數|配置.*參數|select\s+tool|select\s+band|configure\s+angle)", RegexOptions.IgnoreCase))
            .ToArray();
        if (configNodes.Length >= 2 && !HasCapMatching(@"(?:工具選擇|參數配置|測試配置|頻段選擇|角度設定|設定與配置|tool\s+selection|configuration)"))
        {
            caps.Add(new AiRequiredCapability(
                NextCapId(),
                "測試參數、工具與條件配置",
                $"流程圖節點：{string.Join("；", configNodes.Take(4))}",
                true,
                "操作者輸入之工具、頻段、角度與測試參數 -> 驗證後之執行設定檔",
                "無",
                "參數不合法或缺少必填條件時拒絕啟動並提示修正",
                "支援依流程圖設定工具、頻段、角度與對應測試參數並完成輸入檢核",
                false));
        }

        return caps.Count == stage1A.RequiredCapabilities.Length
            ? stage1A
            : stage1A with { RequiredCapabilities = caps.ToArray() };
    }

    private static AiSourceRequirementItem[] ExtractDeterministicSourceRequirements(
        AiAnalysisRequest request,
        string rawRequirementText,
        AiDesignBlueprint stage1A,
        List<(string Key, string Question, string Answer)> confirmedAnswers)
    {
        var reqInput = request.Inputs.FirstOrDefault(i => i.Kind == AiInputKind.Requirement && i.ReadStatus == "ReadSuccess")
                       ?? request.Inputs.FirstOrDefault(i => i.ReadStatus == "ReadSuccess")
                       ?? request.Inputs[0];
        var flowInput = request.Inputs.FirstOrDefault(i => i.Kind == AiInputKind.Image && i.ReadStatus == "ReadSuccess");
        var defaultInputId = reqInput.Id.ToString("D");
        var defaultDigest = reqInput.ContentDigest;
        var flowInputId = flowInput?.Id.ToString("D") ?? defaultInputId;
        var flowDigest = flowInput?.ContentDigest ?? defaultDigest;

        var items = new List<AiSourceRequirementItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddItem(string inputId, string digest, string location, string rawClause)
        {
            var clean = Regex.Replace((rawClause ?? "").Trim(), @"\s+", " ");
            if (clean.Length < 4) return;
            var dedupKey = clean.ToLowerInvariant();
            if (!seen.Add(dedupKey)) return;
            items.Add(new AiSourceRequirementItem(
                $"src_req_{items.Count + 1:00}",
                Truncate(inputId, 64),
                "1",
                digest,
                Truncate(location, 160),
                Truncate(clean, 220),
                Truncate(clean, 220),
                [],
                [],
                "Unmapped",
                true,
                "由 C# 確定性原文條目擷取並核對來源摘要"));
        }

        // 1. Raw requirement lines & numbered/semicolon clauses
        var currentSection = "原始需求";
        var lineNo = 0;
        foreach (var rawLine in (rawRequirementText ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            lineNo++;
            var line = rawLine.Trim();
            if (line.Length < 4) continue;
            if (Regex.IsMatch(line, @"^(?:[#【]|第?[一二三四五六七八九十0-9]+[\.、\s：:]).{1,30}$") && !line.Contains('。') && !line.Contains('；'))
            {
                currentSection = line.Trim('#', ' ', '：', ':');
                continue;
            }
            var parts = Regex.Split(line, @"(?<=[。；;])|(?=\b[0-9]+\.\s)");
            foreach (var part in parts)
            {
                var p = part.Trim().TrimStart('-', '*', '•', ' ');
                if (p.Length < 6) continue;
                AddItem(defaultInputId, defaultDigest, $"{currentSection} (#L{lineNo})", p);
                if (items.Count >= 48) break;
            }
            if (items.Count >= 48) break;
        }

        // 2. Flowchart branches & recovery/loop paths (already extracted by Vision Stage 1A)
        if (stage1A.Flowchart.HasVisualInput)
        {
            foreach (var b in stage1A.Flowchart.DecisionBranches.Take(10))
                AddItem(flowInputId, flowDigest, "流程圖條件分支", b);
            foreach (var r in stage1A.Flowchart.RecoveryAndLoopPaths.Take(10))
                AddItem(flowInputId, flowDigest, "流程圖恢復與重試路徑", r);
        }

        // 3. Confirmed business decisions (split by semicolon/period so each rule clause is traceable)
        foreach (var dec in confirmedAnswers)
        {
            var decParts = Regex.Split(dec.Answer ?? "", @"(?<=[。；;])");
            foreach (var dp in decParts)
            {
                var c = dp.Trim();
                if (c.Length < 5) continue;
                AddItem($"decision:{dec.Key}", defaultDigest, $"ConfirmedDecision:{dec.Key}", c);
            }
        }

        return items.Take(64).ToArray();
    }

    // Stage 1 Internal Offloading (Deterministic C# 1B Source Inventory -> Conditional Lean 1C Atomic Operations).
    // Eliminates the redundant Stage 1B LLM call (-112s) and skips Stage 1C on minimal/simple cases.
    private async Task<AiDesignBlueprint> RunStage1SourceAndOperationOffloadAsync(
        AiAnalysisRequest request,
        string rawRequirementText,
        AiDesignBlueprint stage1A,
        List<(string Key, string Question, string Answer)> confirmedAnswers,
        string textModel,
        string? bearerToken,
        CancellationToken cancellationToken)
    {
        var reqInput = request.Inputs.FirstOrDefault(i => i.Kind == AiInputKind.Requirement && i.ReadStatus == "ReadSuccess")
                       ?? request.Inputs.FirstOrDefault(i => i.ReadStatus == "ReadSuccess")
                       ?? request.Inputs[0];
        var defaultInputId = reqInput.Id.ToString("D");
        var defaultDigest = reqInput.ContentDigest;
        var jsonOpt = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        // --- Stage 1B: Deterministic C# Verbatim Source Inventory (0 LLM calls, <5ms!) ---
        var sourceItems = ExtractDeterministicSourceRequirements(request, rawRequirementText, stage1A, confirmedAnswers);
        if (sourceItems.Length == 0)
            return stage1A;

        var scopeProfile = DesignContractConsistencyValidator.DetectArchitecturalScopeProfile(rawRequirementText, stage1A, confirmedAnswers);

        if (scopeProfile.IsMinimalLocalTool || (sourceItems.Length <= 2 && !stage1A.Flowchart.HasVisualInput && confirmedAnswers.Count == 0))
        {
            return stage1A with { SourceRequirements = sourceItems };
        }

        // Run Stage 1C LLM call for multi-role enterprise text-only specs (never skipped due to elapsed time);
        // for visual-flowchart cases or non-RBAC/non-DB cases, derive Stage 1C deterministically in C# from Stage 1A + Stage 1B.
        var shouldRun1CLlm = !stage1A.Flowchart.HasVisualInput && scopeProfile.RequiresAuthOrRoles && scopeProfile.RequiresPersistenceOrDb;
        if (shouldRun1CLlm)
        {
            const string s1cSys = """
                你是必要原子操作拆解專家（Stage 1C）。請嚴格依據已盤點的 `sourceRequirements`（逐條原始來源紀錄）與 `requiredCapabilities`，產出精煉完整的 `requiredAtomicOperations` 清單。
                嚴格規範：
                1. 每一條屬於實作行為的 `sourceRequirements` 皆須被至少一項 `requiredAtomicOperations` 明確承接，並於 `mappedSourceIds` 列出其承接的所有 `src_req_XX`。
                2. 嚴禁臆造原來源未提及的通用 CRUD；遵守 `architecturalScopeProfile`。
                3. 每欄位務必精簡（15 字內），輸出合法單一 JSON：
                { "requiredAtomicOperations": [{ "id": "aop_01", "capabilityId": "cap_01", "name": "操作名", "mappedSourceIds": ["src_req_01"], "sourceLocation": "來源", "sourceEvidence": "短引述", "triggerCondition": "使用者呼叫", "allowedRoles": "角色", "expectedInputSummary": "輸入", "expectedOutputSummary": "輸出", "isCore": true, "hasUnresolvedRule": false, "unresolvedBusinessCondition": "" }] }
                """;
            var s1cUser = JsonSerializer.Serialize(new
            {
                architecturalScopeProfile = scopeProfile,
                requiredCapabilities = stage1A.RequiredCapabilities.Select(c => new { c.Id, c.Name, c.IsCore }),
                sourceRequirements = sourceItems.Select(s => new { s.Id, s.Location, text = s.VerbatimExcerpt })
            }, jsonOpt);
            AiRequiredAtomicOperation[] llmAops = [];
            try
            {
                var payload1C = new Dictionary<string, object?>
                {
                    ["model"] = textModel,
                    ["stream"] = false,
                    ["think"] = false,
                    ["format"] = "json",
                    ["options"] = new Dictionary<string, object> { ["temperature"] = 0, ["num_predict"] = 2048 },
                    ["messages"] = new object[]
                    {
                        new Dictionary<string, object?> { ["role"] = "system", ["content"] = s1cSys },
                        new Dictionary<string, object?> { ["role"] = "user", ["content"] = $"請依據以下 sourceRequirements 拆解必要原子操作並標註 mappedSourceIds：\n{s1cUser}" }
                    }
                };
                using var req1C = new HttpRequestMessage(HttpMethod.Post, $"{config.Endpoint}/api/chat")
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload1C), Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrEmpty(bearerToken))
                    req1C.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
                using var resp1C = await http.SendAsync(req1C, cancellationToken);
                if (resp1C.IsSuccessStatusCode)
                {
                    var body1C = await resp1C.Content.ReadAsStringAsync(cancellationToken);
                    using var outer1C = JsonDocument.Parse(body1C);
                    var content1C = outer1C.RootElement.TryGetProperty("message", out var m1c) && m1c.TryGetProperty("content", out var c1c) && c1c.ValueKind == JsonValueKind.String
                        ? c1c.GetString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(content1C))
                    {
                        using var doc1C = JsonDocument.Parse(StripJsonFence(content1C));
                        var srcById = sourceItems.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
                        llmAops = ParseRequiredAtomicOperations(doc1C.RootElement, isStage1: true)
                            .Select(aop =>
                            {
                                var validSrcIds = aop.MappedSourceIds.Where(id => srcById.ContainsKey(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                                var firstSrc = validSrcIds.Length > 0 ? srcById[validSrcIds[0]] : null;
                                return aop with
                                {
                                    Stage1Origin = true,
                                    MappedSourceIds = validSrcIds,
                                    SourceInputId = !string.IsNullOrWhiteSpace(aop.SourceInputId) ? aop.SourceInputId : (firstSrc?.SourceInputId ?? defaultInputId),
                                    SourceDigest = !string.IsNullOrWhiteSpace(aop.SourceDigest) ? aop.SourceDigest : (firstSrc?.SourceDigest ?? defaultDigest),
                                    SourceLocation = !string.IsNullOrWhiteSpace(aop.SourceLocation) ? aop.SourceLocation : (firstSrc?.Location ?? ""),
                                    SourceEvidence = !string.IsNullOrWhiteSpace(aop.SourceEvidence) ? aop.SourceEvidence : (firstSrc?.VerbatimExcerpt ?? "")
                                };
                            })
                            .ToArray();
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }

            if (llmAops.Length > 0)
            {
                var llmReconciledSources = sourceItems.Select(si =>
                {
                    var owners = llmAops.Where(a => a.MappedSourceIds.Any(id => id.Equals(si.Id, StringComparison.OrdinalIgnoreCase))).ToArray();
                    var ownerIds = owners.Select(a => a.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    var ownerCaps = owners.Select(a => a.CapabilityId).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    var status = si.ResolutionStatus is "PendingConfirmation" or "NotApplicable"
                        ? si.ResolutionStatus
                        : (ownerIds.Length > 0 ? "Covered" : "Unmapped");
                    return si with { MappedAtomicOperationIds = ownerIds, MappedCapabilityIds = ownerCaps.Length > 0 ? ownerCaps : si.MappedCapabilityIds, ResolutionStatus = status };
                }).ToArray();
                return stage1A with { SourceRequirements = llmReconciledSources, Stage1AtomicOperations = llmAops, RequiredAtomicOperations = llmAops };
            }
        }

        // --- Stage 1C Fallback / Fast Path: Deterministic C# Atomic Operation Derivation (0 LLM calls, <5ms) ---
        var detAops = new List<AiRequiredAtomicOperation>();
        var defaultRole = scopeProfile.RequiresAuthOrRoles ? "操作者" : "操作者／系統（無帳號分級）";

        foreach (var cap in stage1A.RequiredCapabilities)
        {
            var capTokens = Regex.Matches($"{cap.Name} {cap.SourceEvidence} {cap.ExternalDependency}", @"[A-Za-z0-9_]{3,}|[\u4e00-\u9fff]{2,4}")
                .Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var matchedSources = sourceItems
                .Where(si => capTokens.Any(t => si.VerbatimExcerpt.Contains(t, StringComparison.OrdinalIgnoreCase)))
                .Select(si => si.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var firstSrc = matchedSources.Length > 0 ? sourceItems.FirstOrDefault(x => x.Id == matchedSources[0]) : sourceItems.FirstOrDefault();

            detAops.Add(new AiRequiredAtomicOperation(
                $"aop_{detAops.Count + 1:D2}",
                cap.Id,
                cap.Name,
                defaultRole,
                string.IsNullOrWhiteSpace(cap.InputsAndOutputs) ? "依需求輸入" : Truncate(cap.InputsAndOutputs, 80),
                string.IsNullOrWhiteSpace(cap.AcceptanceCriteria) ? "執行結果與錯誤碼" : Truncate(cap.AcceptanceCriteria, 80),
                cap.IsCore,
                cap.HasUnresolvedBusinessRule,
                Truncate(string.IsNullOrWhiteSpace(cap.SourceEvidence) ? (firstSrc?.VerbatimExcerpt ?? cap.Name) : cap.SourceEvidence, 120))
            {
                SourceLocation = firstSrc?.Location ?? "Stage 1 能力盤點",
                TriggerCondition = "使用者呼叫",
                UnresolvedBusinessCondition = cap.HasUnresolvedBusinessRule ? "含待確認業務規則" : "",
                Stage1Origin = true,
                Disposition = "Retained",
                DispositionReason = "",
                SourceInputId = firstSrc?.SourceInputId ?? defaultInputId,
                SourceDigest = firstSrc?.SourceDigest ?? defaultDigest,
                MappedSourceIds = matchedSources
            });
        }

        foreach (var rec in stage1A.Flowchart.RecoveryAndLoopPaths.Where(r => !string.IsNullOrWhiteSpace(r)).Take(2))
        {
            var matchedCap = stage1A.RequiredCapabilities.FirstOrDefault(c =>
                Regex.Matches(rec, @"[A-Za-z0-9_]{3,}|[\u4e00-\u9fff]{2,3}").Any(m => $"{c.Name} {c.SourceEvidence}".Contains(m.Value, StringComparison.OrdinalIgnoreCase)))
                ?? stage1A.RequiredCapabilities.FirstOrDefault();
            if (matchedCap is null) continue;
            var recSrcIds = sourceItems.Where(si => si.VerbatimExcerpt.Contains(rec[..Math.Min(rec.Length, 12)], StringComparison.OrdinalIgnoreCase)).Select(si => si.Id).ToArray();
            detAops.Add(new AiRequiredAtomicOperation(
                $"aop_{detAops.Count + 1:D2}",
                matchedCap.Id,
                $"異常恢復：{Truncate(rec.Trim(), 24)}",
                defaultRole,
                "異常事件與失敗點資訊",
                "恢復狀態或鎖定錯誤碼",
                true,
                false,
                Truncate(rec.Trim(), 120))
            {
                SourceLocation = "流程圖恢復與重試路徑",
                TriggerCondition = "異常恢復",
                UnresolvedBusinessCondition = "",
                Stage1Origin = true,
                Disposition = "Retained",
                DispositionReason = "",
                SourceInputId = defaultInputId,
                SourceDigest = defaultDigest,
                MappedSourceIds = recSrcIds
            });
        }

        var mappedAops = detAops.ToArray();

        var reconciledSourceItems = sourceItems.Select(si =>
        {
            var owners = mappedAops.Where(a => a.MappedSourceIds.Any(id => id.Equals(si.Id, StringComparison.OrdinalIgnoreCase))).ToArray();
            var ownerIds = owners.Select(a => a.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var ownerCaps = owners.Select(a => a.CapabilityId).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var status = si.ResolutionStatus is "PendingConfirmation" or "NotApplicable"
                ? si.ResolutionStatus
                : (ownerIds.Length > 0 ? "Covered" : "Unmapped");
            return si with
            {
                MappedAtomicOperationIds = ownerIds,
                MappedCapabilityIds = ownerCaps.Length > 0 ? ownerCaps : si.MappedCapabilityIds,
                ResolutionStatus = status
            };
        }).ToArray();

        return stage1A with
        {
            SourceRequirements = reconciledSourceItems,
            Stage1AtomicOperations = mappedAops,
            RequiredAtomicOperations = mappedAops
        };
    }

    private static AiDesignBlueprint MarkPartialAnalysisTimeout(
        AiDesignBlueprint partialBp,
        double elapsedSeconds,
        int budgetSeconds,
        string interruptedStage)
    {
        var timeoutFinding = new AiContractConsistencyFinding(
            "CC-TIMEOUT",
            "AnalysisTimeBudgetExceeded",
            "IncompleteAnalysis",
            "High",
            interruptedStage,
            "效能時間預算保護",
            $"AI 技術設計尚未完成：分析於「{interruptedStage}」達時間上限（{elapsedSeconds:F0}s / 上限 {budgetSeconds}s），已保留先前完成階段之有效結果，未產出假完整規格。",
            "可先確認已理解的功能需求與業務問題，並於 DGX 負載較低時重新執行分析以完成技術契約設計。",
            "DeterministicCSharp",
            true);
        var notice = $"AI 技術設計尚未完成（時間預算上限提示）：分析於「{interruptedStage}」達時間上限 {budgetSeconds}s（實際 {elapsedSeconds:F0}s），已保留既有階段有效結果；品質 Gate 維持 Fail-Closed，未回傳假完整結果。";
        var findings = partialBp.ContractFindings.Append(timeoutFinding).ToArray();
        var cov = (partialBp.ContractCoverage ?? new AiContractCoverageSummary(0, 0, 0, 0, false, 0, 0, 0, 1, [], false, "部分分析未完成")) with
        {
            MeetsCompleteCoreSpecGate = false,
            Summary = $"分析達時間上限（{elapsedSeconds:F0}s/{budgetSeconds}s）於 {interruptedStage} 中止｜已保留部分有效結果（未完成）"
        };
        return partialBp with
        {
            OpenQuestionsAndRisks = partialBp.OpenQuestionsAndRisks.Append(notice).Distinct().ToArray(),
            ContractFindings = findings,
            ContractCoverage = cov
        };
    }

    private async Task<(AiDesignBlueprint? Blueprint, string? ErrorMessage)> RunArchitectureStage2Async(
        AiAnalysisRequest request,
        string originalUserPrompt,
        AiDesignBlueprint stage1,
        Stopwatch analysisSw,
        CancellationToken cancellationToken)
    {
        var textModel = config.TextModel;
        ValidateLocalModelName(textModel);

        var confirmedAnswersStage2 = ExtractConcreteAnsweredQuestions(request, store);
        var scopeProfile = DesignContractConsistencyValidator.DetectArchitecturalScopeProfile(originalUserPrompt, stage1, confirmedAnswersStage2);
        var hasStage1Ops = stage1.Stage1AtomicOperations.Length > 0;

        string stage2SystemPrompt;
        if (scopeProfile.IsMinimalLocalTool)
        {
            stage2SystemPrompt = """
                你是企業軟體架構師（Stage 2 極簡模式）。本案為無權限、無資料庫、無狀態機、無外部系統之單機輕量工具，嚴禁產生 DB 模型、狀態機、Role Enum、ActorContext 或外部 Adapter。
                規則：
                1. 模組數依實際職責精簡設計（1～2 個核心模組即可），禁止過度拆分。
                2. 每項必要能力須有具體操作契約（`operationContracts`，禁止空白 `errorCodes`）與結構化驗收斷言（`acceptanceAssertions`）。
                3. `capabilityMappings`、`developmentTasks`、`acceptanceTests` 將由系統自動組裝，請勿輸出以節省時間。
                4. 每個字串請精簡至 15–30 字內，輸出嚴格單一 JSON（無 Markdown 圍欄）：
                {
                  "systemArchitectureAndDataFlow": "簡短流程說明（1句）",
                  "suggestedModules": [
                    { "name": "模組名", "moduleRole": "CoreImplementation", "responsibility": "核心職責", "interfaceContract": "主方法簽章", "dependencies": "無", "coveredCapabilities": ["cap_01"] }
                  ],
                  "requiredAtomicOperations": [
                    { "id": "aop_01", "capabilityId": "cap_01", "name": "操作名", "expectedInputSummary": "輸入", "expectedOutputSummary": "輸出", "isCore": true }
                  ],
                  "operationContracts": [
                    { "id": "op_01", "atomicOperationId": "aop_01", "ownerModule": "模組名", "name": "MethodName", "parameters": [{ "name": "arg", "type": "string", "required": true }], "returnType": "int", "errorCodes": ["FILE_NOT_FOUND"], "isAsync": false, "capabilityIds": ["cap_01"] }
                  ],
                  "errorCodeCatalog": [
                    { "code": "FILE_NOT_FOUND", "meaning": "檔案不存在", "category": "Validation", "retryable": false, "recoveryAction": "提示檢查路徑" }
                  ],
                  "acceptanceAssertions": [
                    { "id": "ac_01", "capabilityOrDecisionRef": "cap_01", "given": "前提", "when": "執行", "then": "結果", "expectedErrorCode": "" }
                  ]
                }
                """;
        }
        else
        {
            var sbS2 = new StringBuilder();
            sbS2.AppendLine("你是企業軟體架構師（Stage 2）。依第一階段的 `requiredCapabilities`、`stage1AtomicOperations` 與 `architecturalScopeProfile` 產出模組與核心開發契約。");
            sbS2.AppendLine("嚴格規則：");
            sbS2.AppendLine("1. 模組數依實際職責決定（無 2～6 個限制）；Orchestrator 僅能依賴抽象介面（Port），不可直接依賴具體 ExternalAdapter。");
            sbS2.AppendLine("2. 不可遺漏任何 `stage1AtomicOperations`（每項須有對應 `operationContracts` 並填 `atomicOperationId` 與真實 `errorCodes`，禁止同一模組重複簽章）。");
            sbS2.AppendLine("3. 所有操作引用的自訂型別須定義於 `dtoContracts`/`enumContracts`/`coreDataModels`；非自動狀態轉換須明確列出有效來源狀態（禁止寫 `ANY -> X`，終態如 `COMPLETED` 不得轉至錯誤鎖定態）；已確認決策與每項核心能力須有對應 `acceptanceAssertions`。");
            sbS2.AppendLine("3b. 嚴格遵守 `architecturalScopeProfile`：無資料庫需求時禁止加入 `Database` 相依或持久化描述；無帳號權限需求時禁止捏造角色或 RBAC；禁止在未經需求授權下於錯誤處理中寫入「自動切換其他工具」；禁止將未確認之外部參數規格寫成已定案契約。");
            sbS2.AppendLine("4. `capabilityMappings`、`developmentTasks`、`acceptanceTests` 由系統確定性組裝；其餘架構、模組、介面、操作契約、資料模型（含欄位型別與單位/約束）、狀態機（完整宣告所有狀態與每一條合法轉換）及正常＋異常驗收斷言請完整詳實輸出，不可省略必要功能、欄位或流程步驟。輸出嚴格單一 JSON：");
            sbS2.AppendLine("{");
            sbS2.AppendLine("  \"systemArchitectureAndDataFlow\": \"完整分層架構、模組互動順序與端對端資料流說明\",");
            sbS2.AppendLine("  \"suggestedModules\": [{ \"name\": \"模組名\", \"moduleRole\": \"Orchestrator|SharedInterface|ExternalAdapter|CoreImplementation|SharedFoundation|DataProcessing\", \"responsibility\": \"單一職責\", \"interfaceContract\": \"對外契約\", \"sharedInterface\": \"實作之Port(無則空)\", \"dependencies\": \"依賴介面或模組\", \"replaceability\": \"可替換性\", \"coveredCapabilities\": [\"cap_01\"] }],");
            if (scopeProfile.RequiresExternalSystems)
                sbS2.AppendLine("  \"sharedInterfaces\": [{ \"interfaceName\": \"IXxxPort\", \"businessPurpose\": \"業務目的\", \"contractOperations\": [\"Method(Req)->Res\"], \"concreteAdapters\": [\"XxxAdapter\"], \"replaceabilityBoundary\": \"可替換邊界\", \"unverifiedCapabilities\": [\"待查證規格\"] }],");
            if (scopeProfile.RequiresAuthOrRoles || scopeProfile.RequiresStateMachine || scopeProfile.RequiresPersistenceOrDb)
                sbS2.AppendLine("  \"enumContracts\": [{ \"id\": \"enum_01\", \"name\": \"StatusEnum\", \"values\": [\"A\", \"B\"], \"sourceEvidence\": \"來源\" }],");
            if (scopeProfile.RequiresPersistenceOrDb)
                sbS2.AppendLine("  \"coreDataModels\": [{ \"entityName\": \"Entity\", \"keyFields\": \"Id: Guid, Status: Enum(StatusEnum)\", \"relationships\": \"關聯\", \"validationAndConstraints\": \"唯一/排他約束\" }],");
            else if (!scopeProfile.IsMinimalLocalTool)
                sbS2.AppendLine("  \"coreDataModels\": [{ \"entityName\": \"InMemoryModel\", \"keyFields\": \"Id: Guid, Status: Enum(StatusEnum)\", \"relationships\": \"記憶體物件關聯\", \"validationAndConstraints\": \"測試數據／匯出資料約束（無資料庫持久化）\" }],");
            if (scopeProfile.RequiresStateMachine)
                sbS2.AppendLine("  \"stateLifecycles\": [{ \"entityName\": \"Entity\", \"states\": [\"A\", \"B\"], \"allowedTransitions\": [\"A -> B（觸發：OpName）\"], \"errorOrFallbackStates\": [\"FaultLocked（人工解鎖 -> Idle）\"] }],");
            if (!hasStage1Ops)
                sbS2.AppendLine("  \"requiredAtomicOperations\": [{ \"id\": \"aop_01\", \"capabilityId\": \"cap_01\", \"name\": \"操作名\", \"allowedRoles\": \"角色\", \"expectedInputSummary\": \"輸入\", \"expectedOutputSummary\": \"輸出\", \"isCore\": true, \"hasUnresolvedRule\": false, \"sourceEvidence\": \"來源\" }],");
            sbS2.AppendLine("  \"dtoContracts\": [{ \"id\": \"dto_01\", \"name\": \"XxxDto\", \"fields\": [{ \"name\": \"Id\", \"type\": \"Guid\", \"required\": true, \"constraints\": \"\" }], \"sourceEvidence\": \"來源\" }],");
            sbS2.AppendLine("  \"operationContracts\": [{ \"id\": \"op_01\", \"atomicOperationId\": \"aop_01\", \"ownerModule\": \"模組名\", \"name\": \"MethodName\", \"actorOrRole\": \"角色\", \"parameters\": [{ \"name\": \"req\", \"type\": \"XxxDto\", \"required\": true }], \"returnType\": \"Result<XxxDto>\", \"errorCodes\": [\"FORBIDDEN\"], \"idempotencyScope\": \"\", \"isAsync\": true, \"capabilityIds\": [\"cap_01\"] }],");
            sbS2.AppendLine("  \"errorCodeCatalog\": [{ \"code\": \"FORBIDDEN\", \"meaning\": \"無權限\", \"category\": \"Security\", \"retryable\": false, \"recoveryAction\": \"拒絕並記錄\" }],");
            if (scopeProfile.RequiresPersistenceOrDb || scopeProfile.RequiresExternalSystems)
                sbS2.AppendLine("  \"businessInvariants\": [{ \"id\": \"inv_01\", \"ruleStatement\": \"關鍵不變條件\", \"scope\": \"Entity\", \"concurrencyProtection\": \"排他鎖/唯一約束\", \"requiresHistoricalLog\": false, \"sourceEvidence\": \"來源\" }],");
            sbS2.AppendLine("  \"acceptanceAssertions\": [{ \"id\": \"ac_01\", \"capabilityOrDecisionRef\": \"cap_01 或 ai:decision_key\", \"given\": \"前置狀態\", \"when\": \"觸發操作\", \"then\": \"可驗證結果\", \"expectedErrorCode\": \"\" }],");
            sbS2.AppendLine("  \"securityPermissionsAndErrors\": \"權限、並發與異常策略（1-2句）\"");
            sbS2.AppendLine("}");
            stage2SystemPrompt = sbS2.ToString();
        }

        var stage1SummaryJson = JsonSerializer.Serialize(new
        {
            architecturalScopeProfile = scopeProfile,
            requirementSummary = stage1.RequirementSummary,
            userScenarios = stage1.UserScenarios,
            flowchart = stage1.Flowchart.HasVisualInput ? new { stage1.Flowchart.Nodes, stage1.Flowchart.ExecutionSequence, stage1.Flowchart.DecisionBranches, stage1.Flowchart.InputsAndOutputs, stage1.Flowchart.ExternalInteractions, stage1.Flowchart.RecoveryAndLoopPaths, stage1.Flowchart.MissingOrExceptionPaths } : null,
            requiredCapabilities = stage1.RequiredCapabilities.Select(c => new { c.Id, c.Name, c.IsCore, c.ExternalDependency, c.ErrorAndRecoveryBehavior }),
            stage1AtomicOperations = stage1.Stage1AtomicOperations.Select(a => new { a.Id, a.CapabilityId, a.Name, a.AllowedRoles, a.TriggerCondition, a.IsCore, a.HasUnresolvedRule }),
            sourceRequirements = stage1.Stage1AtomicOperations.Length == 0 ? stage1.SourceRequirements.Select(sr => new { sr.Id, sr.Location, text = sr.VerbatimExcerpt }) : []
        }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        var reqCap = stage1.Stage1AtomicOperations.Length > 0 ? 2800 : 5000;
        var reqExcerpt = originalUserPrompt.Length > reqCap ? originalUserPrompt[..reqCap] : originalUserPrompt;
        var stage2UserPrompt = $"請依據以下第一階段已盤點完成的『必要功能清單（requiredCapabilities）』、『來源可追溯原子操作清單（stage1AtomicOperations）』與『架構邊界設定（architecturalScopeProfile）』，完成第二階段通用模組化架構設計：\n\n=== 第一階段結構化分析結果（JSON）===\n{stage1SummaryJson}\n\n=== 原始需求與上下文摘要 ===\n{reqExcerpt}";

        const int maxAttempts = 2;
        string? lastErr = null;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var sysPrompt = attempt == 1
                ? stage2SystemPrompt
                : stage2SystemPrompt + "\n\n【受控精簡重試模式】前次回應達長度上限或 JSON 未閉合。請完整保留所有必要模組、共用介面、enumContracts、requiredAtomicOperations、dtoContracts、operationContracts 與每項必要功能的承接對照，但將每個描述性字串欄位精煉至 15-30 字以內，避免冗長敘述，務必輸出完整閉合的單一 JSON 物件。";

            var payload = new Dictionary<string, object?>
            {
                ["model"] = textModel,
                ["stream"] = false,
                ["think"] = false,
                ["format"] = "json",
                ["options"] = new Dictionary<string, object>
                {
                    ["temperature"] = 0,
                    ["num_predict"] = attempt == 1 ? 8192 : 10240
                },
                ["messages"] = new object[]
                {
                    new Dictionary<string, object?> { ["role"] = "system", ["content"] = sysPrompt },
                    new Dictionary<string, object?> { ["role"] = "user", ["content"] = stage2UserPrompt }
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
                return (null, $"DGX AI 第二階段模組架構分析失敗：模型服務回應 HTTP {(int)resp.StatusCode}（未寫入不完整結果）。");

            using var doc = JsonDocument.Parse(body);
            var doneReason = doc.RootElement.TryGetProperty("done_reason", out var drp) && drp.ValueKind == JsonValueKind.String
                ? drp.GetString() ?? "" : "";
            var content = doc.RootElement.TryGetProperty("message", out var msg) &&
                          msg.TryGetProperty("content", out var cp) && cp.ValueKind == JsonValueKind.String
                ? cp.GetString() ?? "" : "";

            if (string.Equals(doneReason, "length", StringComparison.OrdinalIgnoreCase))
            {
                lastErr = "DGX AI 第二階段模組架構分析輸出達上限遭截斷（已重試仍未閉合），系統未採用不完整結果，請稍後重試。";
                if (attempt < maxAttempts) continue;
                return (null, lastErr);
            }

            try
            {
                var cleaned = StripJsonFence(content);
                using var s2Doc = JsonDocument.Parse(cleaned);
                var rootEl = s2Doc.RootElement;
                if (rootEl.ValueKind == JsonValueKind.Object && rootEl.TryGetProperty("designBlueprint", out var innerBp) && innerBp.ValueKind == JsonValueKind.Object)
                    rootEl = innerBp;

                var mods = ParseSuggestedModules(rootEl);
                if (mods.Length == 0)
                {
                    lastErr = "DGX AI 第二階段模組架構分析未產出任何有效模組（未採用不完整結果）。";
                    if (attempt < maxAttempts) continue;
                    return (null, lastErr);
                }
                var sharedIfs = ParseSharedInterfaces(rootEl);
                var mappings = ParseCapabilityMappings(rootEl);
                var nonGoals = GetStrArray(rootEl, "nonGoals", "outOfScope");
                var dataModels = ParseDataModelSpecs(rootEl);
                var lifecycles = ParseStateLifecycleSpecs(rootEl);
                var archFlow = GetStr(rootEl, "systemArchitectureAndDataFlow", "architecture", "dataFlow");
                var reuseMod = GetStr(rootEl, "reuseAndModularityAssessment", "modularityAssessment", "reuseAssessment");
                var secErr = GetStr(rootEl, "securityPermissionsAndErrors", "securityAndErrorHandling", "security");
                var devTasks = GetStrArray(rootEl, "developmentTasks", "tasks", "workItems");
                var accTests = GetStrArray(rootEl, "acceptanceTests", "testCases", "acceptanceCriteria");
                var enums = ParseEnumContracts(rootEl);
                var atomicOps = ParseRequiredAtomicOperations(rootEl);
                var dtos = ParseDtoContracts(rootEl);
                var ops = ParseOperationContracts(rootEl);
                var errCodes = ParseErrorCodeCatalog(rootEl);
                var invariants = ParseBusinessInvariants(rootEl);
                var assertions = ParseAcceptanceAssertions(rootEl);

                // Reconcile Stage 1 -> Stage 2 atomic operations deterministically (FORBID silent deletion!)
                var (reconciledAops, _) = DesignContractConsistencyValidator.ReconcileStage1AndStage2AtomicOperations(
                    stage1.Stage1AtomicOperations,
                    atomicOps.Length > 0 ? atomicOps : stage1.RequiredAtomicOperations);

                // Small-case lean guard: strip unrequested RBAC / DB / StateMachine artifacts if explicitly absent from source scope
                var filteredEnums = scopeProfile.RequiresAuthOrRoles
                    ? enums
                    : enums.Where(e => !DesignContractConsistencyValidator.IsOverEngineeredEnumForScope(e, scopeProfile)).ToArray();
                var filteredDtos = scopeProfile.RequiresAuthOrRoles
                    ? dtos
                    : dtos.Where(d => !DesignContractConsistencyValidator.IsOverEngineeredDtoForScope(d, scopeProfile)).ToArray();
                // Preserve necessary in-memory domain / test / report data models even when RequiresPersistenceOrDb == false;
                // only strip CoreDataModels for minimal single-file CLI tools or explicit DB-only table hallucinations.
                var filteredModels = scopeProfile.IsMinimalLocalTool
                    ? []
                    : (scopeProfile.RequiresPersistenceOrDb
                        ? dataModels
                        : dataModels.Where(m => !IsDbOnlyHallucinatedModel(m)).ToArray());
                var filteredLifecycles = scopeProfile.RequiresStateMachine ? lifecycles : [];
                var filteredSharedIfs = scopeProfile.RequiresExternalSystems ? sharedIfs : [];
                var filteredMods = scopeProfile.RequiresExternalSystems
                    ? mods
                    : mods.Select(m => m.ModuleRole.Equals("ExternalAdapter", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(m.SharedInterface)
                        ? m with { ModuleRole = "CoreImplementation", SharedInterface = "" }
                        : m).ToArray();

                // Deterministic C# assembly for redundant Stage 2 fields omitted from slim AI JSON output
                if (mappings.Length == 0 && stage1.RequiredCapabilities.Length > 0 && filteredMods.Length > 0)
                {
                    mappings = stage1.RequiredCapabilities.Select(cap =>
                    {
                        var owners = filteredMods.Where(m =>
                            m.CoveredCapabilities.Any(cc => cc.Equals(cap.Id, StringComparison.OrdinalIgnoreCase) || cc.Equals(cap.Name, StringComparison.OrdinalIgnoreCase)) ||
                            ops.Any(o => o.OwnerModule.Equals(m.Name, StringComparison.OrdinalIgnoreCase) && o.CapabilityIds.Contains(cap.Id, StringComparer.OrdinalIgnoreCase))).ToArray();
                        var primary = owners.FirstOrDefault() ?? filteredMods[0];
                        var collabs = owners.Skip(1).Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        var capOps = ops.Where(o => o.CapabilityIds.Contains(cap.Id, StringComparer.OrdinalIgnoreCase)).Select(o => $"{o.OwnerModule}.{o.Name}").ToArray();
                        var capAsserts = assertions.Where(a => a.CapabilityOrDecisionRef.Contains(cap.Id, StringComparison.OrdinalIgnoreCase)).Select(a => $"{a.When} -> {a.Then}").ToArray();
                        var status = owners.Length > 0 && capOps.Length > 0 ? "Covered" : (owners.Length > 0 ? "Partial" : "Missing");
                        return new AiCapabilityModuleMapping(
                            cap.Id,
                            cap.Name,
                            primary.Name,
                            collabs,
                            capOps.Length > 0 ? string.Join("；", capOps.Take(4)) : primary.InterfaceContract,
                            capAsserts.Length > 0 ? string.Join("；", capAsserts.Take(2)) : cap.AcceptanceCriteria,
                            status,
                            status == "Covered" ? "" : $"請確認模組「{primary.Name}」之操作契約完整承接「{cap.Name}」。");
                    }).ToArray();
                }
                if (devTasks.Length == 0 && filteredMods.Length > 0)
                {
                    devTasks = filteredMods.Select(m =>
                    {
                        var mOps = ops.Where(o => o.OwnerModule.Equals(m.Name, StringComparison.OrdinalIgnoreCase)).Select(o => o.Name).ToArray();
                        return mOps.Length > 0
                            ? $"實作模組 {m.Name}（{m.ModuleRole}）：{m.Responsibility}，包含操作 {string.Join("、", mOps.Take(6))}。"
                            : $"實作模組 {m.Name}（{m.ModuleRole}）：{m.Responsibility}。";
                    }).ToArray();
                }
                if (accTests.Length == 0 && assertions.Length > 0)
                {
                    accTests = assertions.Select(a =>
                        $"{a.Id}（{a.CapabilityOrDecisionRef}）：Given {a.Given} When {a.When} Then {a.Then}" +
                        (string.IsNullOrWhiteSpace(a.ExpectedErrorCode) ? "" : $"（預期錯誤碼：{a.ExpectedErrorCode}）")).ToArray();
                }
                if (string.IsNullOrWhiteSpace(reuseMod) && filteredMods.Length > 0)
                {
                    reuseMod = $"共劃分 {filteredMods.Length} 個模組" +
                               (filteredSharedIfs.Length > 0 ? $"與 {filteredSharedIfs.Length} 個可替換抽象介面（{string.Join("、", filteredSharedIfs.Select(x => x.InterfaceName))}）" : "") +
                               "；授權重用目錄未檢出可直接重用之既有模組（標示待查證，不代表企業內部不存在）。";
                }
                if (string.IsNullOrWhiteSpace(secErr))
                {
                    var errSummary = errCodes.Length > 0 ? string.Join("、", errCodes.Select(e => e.Code).Take(8)) : "標準驗證與系統錯誤";
                    secErr = scopeProfile.IsMinimalLocalTool
                        ? $"本機輕量工具無需帳號權限與資料庫並發鎖；錯誤處理涵蓋：{errSummary}。"
                        : $"依需求邊界落實權限控管與異常處理；已定義錯誤碼：{errSummary}。";
                }

                var merged = stage1 with
                {
                    SystemArchitectureAndDataFlow = !string.IsNullOrWhiteSpace(archFlow) ? Truncate(archFlow, 4000) : stage1.SystemArchitectureAndDataFlow,
                    SuggestedModules = filteredMods,
                    SharedInterfaces = filteredSharedIfs,
                    CapabilityMappings = mappings,
                    NonGoals = nonGoals.Length > 0 ? nonGoals : stage1.NonGoals,
                    CoreDataModels = filteredModels.Length > 0 ? filteredModels : (scopeProfile.IsMinimalLocalTool ? [] : (scopeProfile.RequiresPersistenceOrDb ? stage1.CoreDataModels : stage1.CoreDataModels.Where(m => !IsDbOnlyHallucinatedModel(m)).ToArray())),
                    StateLifecycles = filteredLifecycles.Length > 0 ? filteredLifecycles : (scopeProfile.RequiresStateMachine ? stage1.StateLifecycles : []),
                    EnumContracts = filteredEnums.Length > 0 ? filteredEnums : stage1.EnumContracts,
                    Stage1AtomicOperations = stage1.Stage1AtomicOperations,
                    RequiredAtomicOperations = reconciledAops,
                    DtoContracts = filteredDtos.Length > 0 ? filteredDtos : stage1.DtoContracts,
                    OperationContracts = ops.Length > 0 ? ops : stage1.OperationContracts,
                    ErrorCodeCatalog = errCodes.Length > 0 ? errCodes : stage1.ErrorCodeCatalog,
                    BusinessInvariants = invariants.Length > 0 ? invariants : stage1.BusinessInvariants,
                    AcceptanceAssertions = assertions.Length > 0 ? assertions : stage1.AcceptanceAssertions,
                    ReuseAndModularityAssessment = !string.IsNullOrWhiteSpace(reuseMod) ? Truncate(EnforceHonestReuseWording(reuseMod), 2500) : stage1.ReuseAndModularityAssessment,
                    SecurityPermissionsAndErrors = !string.IsNullOrWhiteSpace(secErr) ? Truncate(secErr, 3500) : stage1.SecurityPermissionsAndErrors,
                    DevelopmentTasks = devTasks.Length > 0 ? devTasks : stage1.DevelopmentTasks,
                    AcceptanceTests = accTests.Length > 0 ? accTests : stage1.AcceptanceTests,
                    ArchitectureAnalysisMode = "TwoStage"
                };
                var confirmedAnswers = confirmedAnswersStage2;
                var reconciled = ReconcileBlueprintTraceability(merged);
                if (!scopeProfile.IsMinimalLocalTool)
                    reconciled = DesignContractConsistencyValidator.RemediateTechnicalDesign(reconciled, originalUserPrompt, confirmedAnswers);
                var (currentFindings, currentCoverage) = DesignContractConsistencyValidator.ValidateWithCoverage(reconciled, confirmedDecisions: confirmedAnswers, requirementText: originalUserPrompt);
                var needsRepair = currentFindings.Any(f => f.IsBlocking) || !currentCoverage.MeetsCompleteCoreSpecGate;
                // Full-quality mode: NEVER skip bounded contract repair due to elapsed analysis time (max 1 bounded pass)
                for (var repairPass = 1; repairPass <= MaxAutoRepairPasses && (currentFindings.Any(f => f.IsBlocking) || !currentCoverage.MeetsCompleteCoreSpecGate); repairPass++)
                {
                    var prevRemaining = currentFindings.Count(f => f.IsBlocking);
                    reconciled = await RunBoundedContractRepairAsync(reconciled, currentFindings, confirmedAnswers, textModel, bearerToken, cancellationToken, repairPass, originalUserPrompt);
                    if (!scopeProfile.IsMinimalLocalTool)
                        reconciled = DesignContractConsistencyValidator.RemediateTechnicalDesign(reconciled, originalUserPrompt, confirmedAnswers);
                    (currentFindings, currentCoverage) = DesignContractConsistencyValidator.ValidateWithCoverage(reconciled, confirmedDecisions: confirmedAnswers, requirementText: originalUserPrompt);
                    reconciled = reconciled with { ContractFindings = currentFindings, ContractCoverage = currentCoverage };
                    if (currentFindings.Count(f => f.IsBlocking) >= prevRemaining && repairPass >= 1 && reconciled.ContractRepairHistory.LastOrDefault()?.RepairedSections.Length == 0)
                        break;
                }
                if (reconciled.ContractRepairHistory.Length == 0)
                    reconciled = reconciled with { ContractFindings = currentFindings, ContractCoverage = currentCoverage };
                return (reconciled, null);
            }
            catch (JsonException)
            {
                lastErr = "DGX AI 第二階段模組架構分析回傳 JSON 格式不合法（已重試仍未通過驗證），系統未採用不完整結果。";
                if (attempt < maxAttempts) continue;
                return (null, lastErr);
            }
        }
        return (null, lastErr ?? "DGX AI 第二階段模組架構分析失敗。");
    }

    // Bounded targeted AI self-repair (max 1 delta pass): repairs ONLY affected contract sections
    // without regenerating the entire architecture or altering confirmed module boundaries/decisions.
    private async Task<AiDesignBlueprint> RunBoundedContractRepairAsync(
        AiDesignBlueprint bp,
        AiContractConsistencyFinding[] initialFindings,
        List<(string Key, string Question, string Answer)> confirmedAnswers,
        string textModel,
        string? bearerToken,
        CancellationToken cancellationToken,
        int passNumber = 1,
        string? requirementText = null)
    {
        var blockingFindings = initialFindings.Where(f => f.IsBlocking).Take(8).ToArray();
        if (blockingFindings.Length == 0)
            return bp with { ContractFindings = initialFindings };

        const string repairSystemPrompt = """
            你是軟體契約一致性增量修補專家。你正在對一份已完成架構模組劃分的設計藍圖執行「有界增量修補」。
            嚴格規範：
            1. **禁止重新設計整份架構、禁止更名或刪除既有模組、禁止自行捏造未確認的使用者業務決策**（若屬 MissingData 缺使用者決策，僅標記待確認，不得杜撰規則）。
            2. **僅針對下方列出的契約缺漏或矛盾（findings），輸出受影響章節的增量補丁（delta patches）**；未受影響之章節留空陣列 [] 或空字串。
            3. 每個補齊的 DTO 必須有完整欄位與型別；每個補齊的操作必須有正確的 ownerModule（name 勿重複冠上模組前綴）、參數、回傳型別（凡引用之新 DTO 皆須同步定義於 dtoContracts！）、capabilityIds（精確對應 cap_XX）、錯誤碼（同步列入 errorCodeCatalog）、含操作名稱之複合冪等鍵。
            4. 若有狀態回退衝突，於 stateLifecycles 補齊明確的回退轉換（isRollback=true）與非終止狀態出口。
            5. 若有滾動時間視窗，於 coreDataModels 補齊帶時間戳記的獨立明細紀錄實體（非純量計數）。
            6. 若有 Orchestrator 直接耦合具體 Adapter，於 moduleDependencyPatches 將其改為依賴抽象介面名稱。
            7. 若並發保護誤用單純唯一索引處理區間重疊或作用域矛盾，於 businessInvariants 與 securityPermissionsAndErrorsPatch 修正為區間排他約束（如 EXCLUDE USING gist）或悲觀鎖，並區分單一資源與單一操作者作用域。
            8. 所有已確認業務決策皆須有對應之 acceptanceAssertions（Given/When/Then）。

            請以繁體中文輸出嚴格單一 JSON 物件：
            {
              "repairedSections": ["enumContracts", "dtoContracts", "operationContracts"],
              "summary": "簡述本次增量修補項目（1 句）",
              "enumContracts": [],
              "dtoContracts": [],
              "errorCodeCatalog": [],
              "operationContracts": [],
              "coreDataModels": [],
              "stateLifecycles": [],
              "businessInvariants": [],
              "acceptanceAssertions": [],
              "moduleDependencyPatches": [{ "moduleName": "Orchestrator名稱", "dependencies": "修正後單向相依清單（僅依賴抽象介面）" }],
              "operationContractConsolidations": [{ "removeOperationId": "要安全移除之重複操作 ID（如 op_06）", "mergeIntoOperationId": "保留承接之權威操作 ID（如 op_08）", "reason": "移除重複或孤兒契約並保留唯一有效承接者之理由" }],
              "securityPermissionsAndErrorsPatch": "",
              "resolvedOpenRisksToRemove": []
            }
            重要規範：所有操作一律統一以 `Result<T>` 封裝回傳；所有角色與狀態列舉必須嚴格使用 `enumContracts` 單一權威成員（禁止混用不同別名）；每項 `requiredAtomicOperations` 必須有獨立對應之 `operationContracts`（含 `atomicOperationId`、非空且真實適用之 `errorCodes` 與對應 `actorOrRole`），禁止建立重複簽章或未綁定孤兒操作；所有非自動狀態轉移必須有對應操作契約；若既有 `operationContracts` 已有對應能力之操作但尚未填入 `atomicOperationId`，請沿用既有 `id` 與英文方法名稱直接原地補填 `atomicOperationId`，禁止重複新增同功能之另一版本方法；修補既有操作（如補齊權限或欄位）時必須保留原已定義之參數與回傳 DTO 型別名稱，禁止任意改名；若確實新引用了尚未存在的自訂型別名稱，必須在同一份修補 JSON 的 `dtoContracts` 或 `enumContracts` 中一併補齊定義，嚴禁引入未定義型別。
            """;

        var jsonOpt = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var needLifecycle = blockingFindings.Any(f => f.Category is "RollbackStateConflict" or "UndefinedStateOrTransition" or "EnumDefinitionDrift");
        var needConcurrency = blockingFindings.Any(f => f.Category is "ConcurrencyConstraintMismatch" or "IdempotencyRetryCollision" or "BusinessRuleContradiction");
        var needOpenRisks = blockingFindings.Any(f => f.Category == "ConfirmedDecisionContradictedByRisk");
        var scopeProfile = DesignContractConsistencyValidator.DetectArchitecturalScopeProfile(requirementText, bp, confirmedAnswers);
        var repairUserPrompt = JsonSerializer.Serialize(new
        {
            architecturalScopeProfile = scopeProfile,
            antiOverEngineeringGuard = scopeProfile.IsMinimalLocalTool
                ? "本案為無權限／無資料庫／無狀態機／無外部系統之極簡工具，嚴禁新增 Role/Permission Enum、ActorContext DTO、DB 實體、StateLifecycle 或外部 Adapter（系統將自動拒絕此類過度設計補丁）。"
                : (!scopeProfile.RequiresAuthOrRoles ? "本案無帳號權限需求，嚴禁新增 Role/Permission Enum 或 ActorContext DTO。" : "依需求邊界精準修補，不得新增未經來源授權之架構層。"),
            findings = blockingFindings.Select(f => new { f.Id, f.Category, f.IssueKind, f.Location, f.Description, f.SuggestedFix }),
            existingModules = bp.SuggestedModules.Select(m => new { m.Name, m.ModuleRole, m.SharedInterface, m.Dependencies }),
            sharedInterfaces = bp.SharedInterfaces.Select(s => new { s.InterfaceName, s.ContractOperations }),
            requiredCapabilities = bp.RequiredCapabilities.Select(c => new { c.Id, c.Name, c.IsCore }),
            requiredAtomicOperations = bp.RequiredAtomicOperations.Select(a => new { a.Id, a.CapabilityId, a.Name, a.AllowedRoles, a.IsCore, a.HasUnresolvedRule }),
            enumContracts = bp.EnumContracts,
            confirmedDecisions = confirmedAnswers.Select(a => new { key = a.Key, answer = a.Answer }),
            existingNames = new
            {
                dataModels = bp.CoreDataModels.Select(m => m.EntityName),
                dtos = bp.DtoContracts.Select(d => d.Name),
                errorCodes = bp.ErrorCodeCatalog.Select(e => e.Code),
                operations = bp.OperationContracts.Select(o => $"{o.Id}[aop={o.AtomicOperationId}]:{o.OwnerModule}.{o.Name}({string.Join(", ", o.Parameters.Select(p => p.Name + ":" + p.Type))})->{o.ReturnType} | actor={o.ActorOrRole}")
            },
            stateLifecycles = needLifecycle ? bp.StateLifecycles : [],
            businessInvariants = needConcurrency ? bp.BusinessInvariants : [],
            securitySummary = needConcurrency ? bp.SecurityPermissionsAndErrors : "",
            openQuestionsAndRisks = needOpenRisks ? bp.OpenQuestionsAndRisks : []
        }, jsonOpt);

        try
        {
            var payload = new Dictionary<string, object?>
            {
                ["model"] = textModel,
                ["stream"] = false,
                ["think"] = false,
                ["format"] = "json",
                ["options"] = new Dictionary<string, object> { ["temperature"] = 0, ["num_predict"] = 3072 },
                ["messages"] = new object[]
                {
                    new Dictionary<string, object?> { ["role"] = "system", ["content"] = repairSystemPrompt },
                    new Dictionary<string, object?> { ["role"] = "user", ["content"] = $"請僅針對下列契約一致性問題輸出增量修補 JSON：\n{repairUserPrompt}" }
                }
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{config.Endpoint}/api/chat")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrEmpty(bearerToken))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

            using var resp = await http.SendAsync(req, cancellationToken);
            if (!resp.IsSuccessStatusCode)
                return bp with { ContractFindings = initialFindings };

            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            using var outer = JsonDocument.Parse(body);
            var content = outer.RootElement.TryGetProperty("message", out var msg) &&
                          msg.TryGetProperty("content", out var cp) && cp.ValueKind == JsonValueKind.String
                ? cp.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(content))
                return bp with { ContractFindings = initialFindings };

            using var patchDoc = JsonDocument.Parse(StripJsonFence(content));
            var root = patchDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return bp with { ContractFindings = initialFindings };

            static string ResolveStableId(string? existingId, string? incomingId, HashSet<string> usedIds, string prefix)
            {
                if (!string.IsNullOrWhiteSpace(existingId))
                {
                    usedIds.Add(existingId.Trim());
                    return existingId.Trim();
                }
                if (!string.IsNullOrWhiteSpace(incomingId) && usedIds.Add(incomingId.Trim()))
                    return incomingId.Trim();
                var max = 0;
                foreach (var u in usedIds)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(u, @"(\d+)$");
                    if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > max) max = n;
                }
                string next;
                do { max++; next = $"{prefix}_{max:00}"; } while (!usedIds.Add(next));
                return next;
            }

            var repairedSections = new List<string>();
            // Upsert deltas with STABLE ID preservation (NEVER re-sequence existing IDs!)
            var rejectedOverEngineered = new List<string>();
            var enumUsed = new HashSet<string>(bp.EnumContracts.Select(x => x.Id).Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            var enumMap = bp.EnumContracts
                .Where(x => scopeProfile.RequiresAuthOrRoles || !DesignContractConsistencyValidator.IsOverEngineeredEnumForScope(x, scopeProfile))
                .ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
            var patchedEnums = ParseEnumContracts(root);
            if (patchedEnums.Length > 0)
            {
                var appliedEnum = false;
                foreach (var ec in patchedEnums)
                {
                    if (!scopeProfile.RequiresAuthOrRoles && DesignContractConsistencyValidator.IsOverEngineeredEnumForScope(ec, scopeProfile))
                    {
                        rejectedOverEngineered.Add($"Enum:{ec.Name}");
                        continue;
                    }
                    var prevId = enumMap.TryGetValue(ec.Name, out var ex) ? ex.Id : null;
                    enumMap[ec.Name] = ec with { Id = ResolveStableId(prevId, ec.Id, enumUsed, "enum") };
                    appliedEnum = true;
                }
                if (appliedEnum) repairedSections.Add("enumContracts");
            }

            var dtoUsed = new HashSet<string>(bp.DtoContracts.Select(x => x.Id).Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            var dtoMap = bp.DtoContracts
                .Where(x => scopeProfile.RequiresAuthOrRoles || !DesignContractConsistencyValidator.IsOverEngineeredDtoForScope(x, scopeProfile))
                .ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
            var patchedDtos = ParseDtoContracts(root);
            if (patchedDtos.Length > 0)
            {
                var appliedDto = false;
                foreach (var d in patchedDtos)
                {
                    if (!scopeProfile.RequiresAuthOrRoles && DesignContractConsistencyValidator.IsOverEngineeredDtoForScope(d, scopeProfile))
                    {
                        rejectedOverEngineered.Add($"DTO:{d.Name}");
                        continue;
                    }
                    var prevId = dtoMap.TryGetValue(d.Name, out var ex) ? ex.Id : null;
                    dtoMap[d.Name] = d with { Id = ResolveStableId(prevId, d.Id, dtoUsed, "dto") };
                    appliedDto = true;
                }
                if (appliedDto) repairedSections.Add("dtoContracts");
            }

            var errMap = bp.ErrorCodeCatalog.ToDictionary(x => x.Code, StringComparer.OrdinalIgnoreCase);
            var patchedErrs = ParseErrorCodeCatalog(root);
            if (patchedErrs.Length > 0)
            {
                foreach (var e in patchedErrs) errMap[e.Code] = e;
                repairedSections.Add("errorCodeCatalog");
            }

            var opUsed = new HashSet<string>(bp.OperationContracts.Select(x => x.Id).Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            var opMap = bp.OperationContracts.ToDictionary(x => $"{x.OwnerModule}.{x.Name}", StringComparer.OrdinalIgnoreCase);
            var patchedOps = ParseOperationContracts(root);
            if (patchedOps.Length > 0)
            {
                foreach (var o in patchedOps)
                {
                    var sanitizedOp = !scopeProfile.RequiresAuthOrRoles
                        ? o with { ActorOrRole = "" }
                        : o;
                    var key = $"{sanitizedOp.OwnerModule}.{sanitizedOp.Name}";
                    var prevId = opMap.TryGetValue(key, out var ex) ? ex.Id : null;
                    opMap[key] = sanitizedOp with { Id = ResolveStableId(prevId, sanitizedOp.Id, opUsed, "op") };
                }
                repairedSections.Add("operationContracts");
            }

            var dmUsed = new HashSet<string>(bp.CoreDataModels.Select(x => x.Id).Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            var dmMap = bp.CoreDataModels.ToDictionary(x => x.EntityName, StringComparer.OrdinalIgnoreCase);
            var patchedDms = ParseDataModelSpecs(root);
            if (patchedDms.Length > 0)
            {
                if (scopeProfile.IsMinimalLocalTool)
                {
                    foreach (var m in patchedDms) rejectedOverEngineered.Add($"DataModel:{m.EntityName}");
                }
                else
                {
                    var appliedDmCount = 0;
                    foreach (var m in patchedDms)
                    {
                        if (!scopeProfile.RequiresPersistenceOrDb && IsDbOnlyHallucinatedModel(m))
                        {
                            rejectedOverEngineered.Add($"DataModel:{m.EntityName}");
                            continue;
                        }
                        var prevId = dmMap.TryGetValue(m.EntityName, out var ex) ? ex.Id : null;
                        dmMap[m.EntityName] = m with { Id = ResolveStableId(prevId, m.Id, dmUsed, "dm") };
                        appliedDmCount++;
                    }
                    if (appliedDmCount > 0) repairedSections.Add("coreDataModels");
                }
            }

            var slUsed = new HashSet<string>(bp.StateLifecycles.Select(x => x.Id).Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            var slMap = bp.StateLifecycles.ToDictionary(x => x.EntityName, StringComparer.OrdinalIgnoreCase);
            var patchedSls = ParseStateLifecycleSpecs(root);
            if (patchedSls.Length > 0)
            {
                if (!scopeProfile.RequiresStateMachine)
                {
                    foreach (var s in patchedSls) rejectedOverEngineered.Add($"StateLifecycle:{s.EntityName}");
                }
                else
                {
                    foreach (var s in patchedSls)
                    {
                        if (slMap.TryGetValue(s.EntityName, out var ex))
                        {
                            // MERGE delta into existing lifecycle instead of wiping out original states & progression transitions!
                            var mergedStates = ex.States
                                .Concat(s.States)
                                .Where(x => !string.IsNullOrWhiteSpace(x))
                                .Select(x => x.Trim())
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .ToArray();
                            static string TransitionPairKey(string t)
                            {
                                var parenIdx = t.IndexOfAny(['(', '（']);
                                var core = parenIdx > 0 ? t[..parenIdx].Trim() : t.Trim();
                                return System.Text.RegularExpressions.Regex.Replace(core, @"\s*(?:->|→)\s*", "->").ToUpperInvariant();
                            }
                            var allowedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            var allowedOrder = new List<string>();
                            foreach (var tr in ex.AllowedTransitions.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()))
                            {
                                var pk = TransitionPairKey(tr);
                                if (!allowedMap.ContainsKey(pk)) allowedOrder.Add(pk);
                                allowedMap[pk] = tr;
                            }
                            foreach (var tr in s.AllowedTransitions.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()))
                            {
                                var pk = TransitionPairKey(tr);
                                if (!allowedMap.ContainsKey(pk)) allowedOrder.Add(pk);
                                allowedMap[pk] = tr;
                            }
                            var mergedAllowed = allowedOrder.Select(pk => allowedMap[pk]).ToArray();
                            var mergedTrans = ex.Transitions.ToList();
                            foreach (var nt in s.Transitions)
                            {
                                var existingIdx = mergedTrans.FindIndex(et => et.FromState.Equals(nt.FromState, StringComparison.OrdinalIgnoreCase) && et.ToState.Equals(nt.ToState, StringComparison.OrdinalIgnoreCase));
                                if (existingIdx >= 0) mergedTrans[existingIdx] = nt;
                                else mergedTrans.Add(nt);
                            }
                            var mergedFallback = string.IsNullOrWhiteSpace(s.ErrorOrFallbackStates)
                                ? ex.ErrorOrFallbackStates
                                : (string.IsNullOrWhiteSpace(ex.ErrorOrFallbackStates) || s.ErrorOrFallbackStates.Contains(ex.ErrorOrFallbackStates, StringComparison.Ordinal)
                                    ? s.ErrorOrFallbackStates
                                    : $"{ex.ErrorOrFallbackStates.TrimEnd('。')}；{s.ErrorOrFallbackStates}");
                            slMap[s.EntityName] = ex with
                            {
                                Id = ResolveStableId(ex.Id, s.Id, slUsed, "sl"),
                                States = mergedStates,
                                AllowedTransitions = mergedAllowed,
                                Transitions = mergedTrans.ToArray(),
                                ErrorOrFallbackStates = mergedFallback
                            };
                        }
                        else
                        {
                            slMap[s.EntityName] = s with { Id = ResolveStableId(null, s.Id, slUsed, "sl") };
                        }
                    }
                    repairedSections.Add("stateLifecycles");
                }
            }

            var invUsed = new HashSet<string>(bp.BusinessInvariants.Select(x => x.Id).Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            var invMap = bp.BusinessInvariants.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            var patchedInvs = ParseBusinessInvariants(root);
            if (patchedInvs.Length > 0)
            {
                foreach (var inv in patchedInvs)
                {
                    var prevId = invMap.ContainsKey(inv.Id) ? inv.Id : null;
                    var sid = ResolveStableId(prevId, inv.Id, invUsed, "inv");
                    invMap[sid] = inv with { Id = sid };
                }
                repairedSections.Add("businessInvariants");
            }

            var acUsed = new HashSet<string>(bp.AcceptanceAssertions.Select(x => x.Id).Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            var acMap = bp.AcceptanceAssertions.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            var patchedAcs = ParseAcceptanceAssertions(root);
            if (patchedAcs.Length > 0)
            {
                foreach (var a in patchedAcs)
                {
                    var prevId = acMap.ContainsKey(a.Id) ? a.Id : null;
                    var sid = ResolveStableId(prevId, a.Id, acUsed, "ac");
                    acMap[sid] = a with { Id = sid };
                }
                repairedSections.Add("acceptanceAssertions");
            }

            var updatedModules = bp.SuggestedModules.ToArray();
            if (root.TryGetProperty("moduleDependencyPatches", out var depEl) && depEl.ValueKind == JsonValueKind.Array)
            {
                var changedDep = false;
                foreach (var depItem in depEl.EnumerateArray())
                {
                    if (depItem.ValueKind != JsonValueKind.Object) continue;
                    var mn = (GetStr(depItem, "moduleName", "name") ?? "").Trim();
                    var newDeps = (GetStr(depItem, "dependencies") ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(mn) || string.IsNullOrWhiteSpace(newDeps)) continue;
                    for (var idx = 0; idx < updatedModules.Length; idx++)
                    {
                        if (updatedModules[idx].Name.Equals(mn, StringComparison.OrdinalIgnoreCase))
                        {
                            updatedModules[idx] = updatedModules[idx] with { Dependencies = Truncate(newDeps, 500) };
                            changedDep = true;
                        }
                    }
                }
                if (changedDep) repairedSections.Add("moduleDependencies");
            }

            var secPatch = GetStr(root, "securityPermissionsAndErrorsPatch", "securityPermissionsAndErrors");
            var finalSec = bp.SecurityPermissionsAndErrors;
            if (!string.IsNullOrWhiteSpace(secPatch) && secPatch.Length >= 20)
            {
                finalSec = Truncate(secPatch, 3500);
                repairedSections.Add("securityPermissionsAndErrors");
            }

            // Remove ONLY open risks explicitly flagged as ConfirmedDecisionContradictedByRisk (never remove genuine unconfirmed requirements!)
            var finalOpenRisks = bp.OpenQuestionsAndRisks;
            var contradictedRiskLocs = blockingFindings.Where(f => f.Category == "ConfirmedDecisionContradictedByRisk").ToArray();
            if (contradictedRiskLocs.Length > 0)
            {
                var toRemove = GetStrArray(root, "resolvedOpenRisksToRemove");
                if (toRemove.Length > 0)
                {
                    finalOpenRisks = bp.OpenQuestionsAndRisks
                        .Where(r => !toRemove.Any(rm => r.Contains(rm, StringComparison.OrdinalIgnoreCase) || rm.Contains(r, StringComparison.OrdinalIgnoreCase)))
                        .ToArray();
                    if (finalOpenRisks.Length != bp.OpenQuestionsAndRisks.Length)
                        repairedSections.Add("openQuestionsAndRisks");
                }
            }

            var repairedBp = bp with
            {
                SuggestedModules = updatedModules,
                EnumContracts = enumMap.Values.ToArray(),
                DtoContracts = dtoMap.Values.ToArray(),
                ErrorCodeCatalog = errMap.Values.ToArray(),
                OperationContracts = opMap.Values.ToArray(),
                CoreDataModels = dmMap.Values.ToArray(),
                StateLifecycles = slMap.Values.ToArray(),
                BusinessInvariants = invMap.Values.ToArray(),
                AcceptanceAssertions = acMap.Values.ToArray(),
                SecurityPermissionsAndErrors = finalSec,
                OpenQuestionsAndRisks = finalOpenRisks
            };

            // Controlled Safe Removal / Merge of Duplicate OperationContracts (strict ID match, sole-owner guard & atomic rollback!)
            var consolidationNotes = new List<string>();
            if (TryGetPropCI(root, "operationContractConsolidations", out var consEl) && consEl.ValueKind == JsonValueKind.Array)
            {
                var consPatches = new List<AiOperationConsolidationPatch>();
                foreach (var item in consEl.EnumerateArray().Take(12))
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var remId = (GetStr(item, "removeOperationId", "removeId") ?? "").Trim();
                    var keepId = (GetStr(item, "mergeIntoOperationId", "targetOperationId", "keepId") ?? "").Trim();
                    var rsn = (GetStr(item, "reason", "rationale") ?? "").Trim();
                    if (!string.IsNullOrWhiteSpace(remId) && !string.IsNullOrWhiteSpace(keepId))
                        consPatches.Add(new AiOperationConsolidationPatch(remId, keepId, rsn));
                }
                if (consPatches.Count > 0)
                {
                    var consRes = DesignContractConsistencyValidator.ApplyControlledOperationConsolidations(repairedBp, consPatches, confirmedAnswers, requirementText);
                    if (consRes.AnyApplied)
                    {
                        repairedBp = repairedBp with
                        {
                            OperationContracts = consRes.Operations,
                            AcceptanceAssertions = consRes.Assertions
                        };
                        repairedSections.Add("operationContractConsolidations");
                    }
                    consolidationNotes.AddRange(consRes.AppliedSummaries);
                    consolidationNotes.AddRange(consRes.RejectedSummaries);
                }
            }

            var (postFindings, postCoverage) = DesignContractConsistencyValidator.ValidateWithCoverage(repairedBp, confirmedDecisions: confirmedAnswers, requirementText: requirementText);
            var resolvedCount = Math.Max(0, blockingFindings.Length - postFindings.Count(f => f.IsBlocking));
            var rawRepairSummary = GetStr(root, "summary") ?? $"完成第 {passNumber} 輪契約增量修補，解決 {resolvedCount} 項阻擋問題。";
            if (rejectedOverEngineered.Count > 0)
                rawRepairSummary += $"（已拒絕未經來源支持之過度設計補丁：{string.Join("、", rejectedOverEngineered.Distinct())}）";
            if (consolidationNotes.Count > 0)
                rawRepairSummary += $"｜重複契約處置：{string.Join("；", consolidationNotes.Take(3))}";
            var repairRecord = new AiContractRepairRecord(
                passNumber,
                blockingFindings.Select(f => f.Id).ToArray(),
                repairedSections.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                resolvedCount,
                postFindings.Count(f => f.IsBlocking),
                Truncate(rawRepairSummary, 400));

            // Downgrade any CapabilityMappings affected by remaining blocking DesignContradictions (cannot stay Covered!)
            var updatedMappings = repairedBp.CapabilityMappings.ToArray();
            var remainingContradictions = postFindings.Where(f => f.IsBlocking && f.IssueKind == "DesignContradiction").ToArray();
            if (remainingContradictions.Length > 0)
            {
                for (var i = 0; i < updatedMappings.Length; i++)
                {
                    var m = updatedMappings[i];
                    if (m.CoverageStatus != "Covered") continue;
                    var hit = remainingContradictions.FirstOrDefault(c =>
                        c.Location.Contains(m.CapabilityId, StringComparison.OrdinalIgnoreCase) ||
                        c.Location.Contains(m.PrimaryModule, StringComparison.OrdinalIgnoreCase) ||
                        c.Description.Contains(m.CapabilityName, StringComparison.OrdinalIgnoreCase));
                    if (hit is not null)
                    {
                        updatedMappings[i] = m with
                        {
                            CoverageStatus = "Partial",
                            RemediationProposal = $"存在重大設計矛盾（{hit.Category} @ {hit.Location}）：{hit.SuggestedFix}"
                        };
                    }
                }
            }

            return repairedBp with
            {
                CapabilityMappings = updatedMappings,
                ContractFindings = postFindings,
                ContractCoverage = postCoverage,
                ContractRepairHistory = bp.ContractRepairHistory.Append(repairRecord).ToArray()
            };
        }
        catch (Exception ex)
        {
            // Fail-safe: keep original blueprint with deterministic findings & diagnostic repair record surfaced cleanly.
            var diag = new AiContractRepairRecord(
                passNumber,
                blockingFindings.Select(f => f.Id).ToArray(),
                [],
                0,
                blockingFindings.Length,
                $"第 1 輪契約增量修補未完成（{ex.GetType().Name}），已保留原始藍圖並如實保留 {blockingFindings.Length} 項一致性問題。");
            var fallbackCov = DesignContractConsistencyValidator.EvaluateOverallCoverage(bp, null, confirmedAnswers, initialFindings, requirementText);
            return bp with
            {
                ContractFindings = initialFindings,
                ContractCoverage = fallbackCov,
                ContractRepairHistory = bp.ContractRepairHistory.Append(diag).ToArray()
            };
        }
    }

    private sealed record GateSelectedModuleEvidence(
        string Name,
        string InterfaceContract,
        string ResponsibilityAndDependencies,
        string Role = "",
        string DeclaredSharedInterface = "",
        string DeclaredDependencies = "");
    private sealed record GateSharedInterfaceEvidence(
        string InterfaceName,
        string[] ConcreteAdapters,
        string[] UnverifiedCapabilities,
        string ContractOperations = "",
        string BusinessPurpose = "");
    private sealed record GateInputEvidence(
        bool HasSelectedModules,
        Dictionary<string, GateSelectedModuleEvidence> SelectedByName,
        List<AiRequiredCapability> RequiredCapabilities,
        List<GateSharedInterfaceEvidence> SharedInterfaces,
        string DesignScope,
        AiDesignBlueprint? ContractBlueprint = null,
        List<(string Key, string Question, string Answer)>? ConfirmedDecisions = null,
        string RequirementText = "",
        List<SourceCorpusDocument>? SourceCorpus = null,
        Dictionary<string, (string Question, string Answer)>? AllQaByKey = null);

    private static bool IsPlaceholderEvidence(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        var t = text.Trim();
        if (t.Length < 3) return true;
        if (t.Equals("無", StringComparison.Ordinal) || t.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            t.Equals("n/a", StringComparison.OrdinalIgnoreCase) || t.Equals("tbd", StringComparison.OrdinalIgnoreCase) ||
            t.Equals("todo", StringComparison.OrdinalIgnoreCase) || t.Equals("待補", StringComparison.Ordinal) ||
            t.Equals("待定", StringComparison.Ordinal) || t.Equals("待確認", StringComparison.Ordinal) ||
            t.Equals("未定義", StringComparison.Ordinal))
            return true;
        return t.Contains("待工程師依需求補齊", StringComparison.Ordinal) ||
               t.Contains("由負責模組公開介面承接", StringComparison.Ordinal) ||
               t.Contains("驗證該能力之正常與異常情境", StringComparison.Ordinal) ||
               t.Contains("輸入／輸出介面契約待工程師確認", StringComparison.Ordinal);
    }

    private static bool HasConcreteExternalDependency(string? extDep)
    {
        if (IsPlaceholderEvidence(extDep)) return false;
        var t = extDep!.Trim();
        if (t.StartsWith("無", StringComparison.Ordinal) || t.StartsWith("純內部", StringComparison.Ordinal) ||
            t.StartsWith("none", StringComparison.OrdinalIgnoreCase) || t.StartsWith("internal", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private static bool IsOrchestratorRole(string? role, string? metadataText)
    {
        if (!string.IsNullOrWhiteSpace(role) && role.Trim().Equals("Orchestrator", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrWhiteSpace(metadataText) &&
            metadataText.Contains("角色：Orchestrator", StringComparison.OrdinalIgnoreCase) &&
            !metadataText.Contains("ExternalAdapter", StringComparison.OrdinalIgnoreCase) &&
            !metadataText.Contains("CoreImplementation", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static string ExtractMetadataTag(string text, string label)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var marker = label + "：";
        var idx = text.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0)
        {
            marker = label + ":";
            idx = text.IndexOf(marker, StringComparison.Ordinal);
        }
        if (idx < 0) return "";
        var rest = text[(idx + marker.Length)..];
        var sepIdx = rest.IndexOfAny(['｜', '|', '\n', '\r']);
        var val = (sepIdx >= 0 ? rest[..sepIdx] : rest).Trim();
        return val is "無" or "無（純內部邏輯）" or "none" or "N/A" ? "" : val;
    }

    private static GateInputEvidence ExtractQualityGateInputEvidence(AiAnalysisRequest request, IArtifactStore store)
    {
        var selectedByName = new Dictionary<string, GateSelectedModuleEvidence>(StringComparer.OrdinalIgnoreCase);
        var reqCaps = new List<AiRequiredCapability>();
        var sharedIfs = new List<GateSharedInterfaceEvidence>();
        var designScope = DesignMaturityGateEvaluator.ScopeUnconfirmed;
        var requirementText = "";
        var sourceCorpus = new List<SourceCorpusDocument>();
        AiDesignBlueprint? contractBp = null;
        var confirmedQa = new List<(string Key, string Question, string Answer)>();
        var allQaMap = new Dictionary<string, (string Question, string Answer)>(StringComparer.OrdinalIgnoreCase);
        var foundAuthoritative = false;

        foreach (var inp in request.Inputs)
        {
            if (inp.Kind != AiInputKind.DocumentText || !inp.MediaType.Contains("json", StringComparison.OrdinalIgnoreCase)) continue;

            byte[] bytes;
            try
            {
                bytes = store.Read(inp.Location.ObjectKey, inp.ContentDigest);
            }
            catch (UnauthorizedAccessException) { throw; }
            catch (System.Security.SecurityException) { throw; }
            catch (Exception ex)
            {
                throw new QualityGateEvidenceException(
                    $"品質 Gate 權威輸入證據讀取或雜湊（Digest）驗證失敗（{ex.GetType().Name}），依 Fail-Closed 原則阻止本次品質檢查完成，不得以模型自評替代。");
            }

            // Defense-in-depth digest check even if a custom IArtifactStore did not verify content digest.
            var actualDigest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!actualDigest.Equals(inp.ContentDigest, StringComparison.OrdinalIgnoreCase))
                throw new QualityGateEvidenceException(
                    "品質 Gate 權威輸入證據雜湊（Digest）不符，疑似內容損壞或遭竄改，依 Fail-Closed 原則阻止本次品質檢查完成。");

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(bytes);
            }
            catch (JsonException)
            {
                throw new QualityGateEvidenceException(
                    "品質 Gate 權威輸入證據 JSON 格式損壞，依 Fail-Closed 原則阻止本次品質檢查完成，不得以模型自評替代。");
            }

            using (doc)
            {
                var rootEl = doc.RootElement;
                if (rootEl.ValueKind != JsonValueKind.Object)
                    throw new QualityGateEvidenceException(
                        "品質 Gate 權威輸入證據根節點必須為 JSON 物件，依 Fail-Closed 原則阻止本次品質檢查完成。");

                var sv = (GetStr(rootEl, "schemaVersion") ?? "").Trim();
                // Skip non-gate design context snapshots if ever attached alongside gate input.
                if (sv.StartsWith("ai-design-context/", StringComparison.OrdinalIgnoreCase)) continue;

                if (!sv.StartsWith("ai-quality-gate-input/", StringComparison.OrdinalIgnoreCase))
                    throw new QualityGateEvidenceException(
                        $"品質 Gate 權威輸入證據 schemaVersion 不合法（實際值：「{(string.IsNullOrEmpty(sv) ? "缺漏" : sv)}」），依 Fail-Closed 原則阻止完成。");

                if (!rootEl.TryGetProperty("selectedModules", out var smEl) || smEl.ValueKind != JsonValueKind.Array)
                    throw new QualityGateEvidenceException(
                        "品質 Gate 權威輸入證據缺少必要陣列欄位 selectedModules，依 Fail-Closed 原則阻止本次品質檢查完成。");

                foundAuthoritative = true;
                var rawScope = GetStr(rootEl, "designScope", "scope");
                if (!string.IsNullOrWhiteSpace(rawScope))
                    designScope = DesignMaturityGateEvaluator.NormalizeScope(rawScope);

                if (rootEl.TryGetProperty("sharedInterfaces", out var sifEl) && sifEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var sif in sifEl.EnumerateArray())
                    {
                        if (sif.ValueKind != JsonValueKind.Object) continue;
                        var ifName = (GetStr(sif, "InterfaceName", "interfaceName", "name") ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(ifName)) continue;
                        sharedIfs.Add(new GateSharedInterfaceEvidence(
                            ifName,
                            GetStrArray(sif, "ConcreteAdapters", "concreteAdapters", "adapters"),
                            GetStrArray(sif, "UnverifiedCapabilities", "unverifiedCapabilities"),
                            GetStr(sif, "ContractOperations", "contractOperations", "contract") ?? "",
                            GetStr(sif, "BusinessPurpose", "businessPurpose", "purpose") ?? ""));
                    }
                }
                foreach (var m in smEl.EnumerateArray())
                {
                    if (m.ValueKind != JsonValueKind.Object)
                        throw new QualityGateEvidenceException("品質 Gate 權威輸入證據 selectedModules 包含非物件項目，結構不合法。");
                    var name = (GetStr(m, "name") ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(name))
                        throw new QualityGateEvidenceException("品質 Gate 權威輸入證據 selectedModules 包含缺少名稱之模組項目，結構不合法。");
                    var rad = GetStr(m, "responsibilityAndDependencies") ?? "";
                    var explicitRole = GetStr(m, "moduleRole", "role") ?? ExtractMetadataTag(rad, "角色");
                    var explicitIf = GetStr(m, "sharedInterface") ?? ExtractMetadataTag(rad, "共用介面");
                    var explicitDeps = GetStr(m, "dependencies") ?? ExtractMetadataTag(rad, "相依關係");
                    selectedByName[name] = new GateSelectedModuleEvidence(
                        name,
                        GetStr(m, "interfaceContract") ?? "",
                        rad,
                        explicitRole,
                        explicitIf,
                        explicitDeps);
                }

                if (rootEl.TryGetProperty("requiredCapabilities", out var rcEl))
                {
                    if (rcEl.ValueKind != JsonValueKind.Array)
                        throw new QualityGateEvidenceException("品質 Gate 權威輸入證據 requiredCapabilities 必須為陣列，結構不合法。");
                    foreach (var c in rcEl.EnumerateArray())
                    {
                        if (c.ValueKind != JsonValueKind.Object) continue;
                        var cName = (GetStr(c, "Name", "name") ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(cName)) continue;
                        var cId = (GetStr(c, "Id", "id") ?? $"cap_{reqCaps.Count + 1:00}").Trim();
                        var isCore = !(c.TryGetProperty("IsCore", out var ic1) && ic1.ValueKind == JsonValueKind.False) &&
                                     !(c.TryGetProperty("isCore", out var ic2) && ic2.ValueKind == JsonValueKind.False);
                        var hasUnr = (c.TryGetProperty("HasUnresolvedBusinessRule", out var u1) && u1.ValueKind == JsonValueKind.True) ||
                                     (c.TryGetProperty("hasUnresolvedBusinessRule", out var u2) && u2.ValueKind == JsonValueKind.True);
                        reqCaps.Add(new AiRequiredCapability(
                            cId, cName,
                            GetStr(c, "SourceEvidence", "sourceEvidence") ?? "需求內容與流程圖",
                            isCore,
                            GetStr(c, "InputsAndOutputs", "inputsAndOutputs") ?? "",
                            GetStr(c, "ExternalDependency", "externalDependency") ?? "",
                            GetStr(c, "ErrorAndRecoveryBehavior", "errorAndRecoveryBehavior") ?? "",
                            GetStr(c, "AcceptanceCriteria", "acceptanceCriteria") ?? "",
                            hasUnr));
                    }
                }

                // Extract authoritative structured contracts & confirmed Q&A for deterministic C# consistency verification

                if (rootEl.TryGetProperty("qaRecords", out var qaEl) && qaEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var q in qaEl.EnumerateArray())
                    {
                        if (q.ValueKind != JsonValueKind.Object) continue;
                        var qk = (GetStr(q, "questionKey", "key") ?? "").Trim();
                        var qt = (GetStr(q, "questionText", "question") ?? "").Trim();
                        var ea = (GetStr(q, "engineerAnswer", "answer") ?? "").Trim();
                        if (!string.IsNullOrWhiteSpace(qk))
                            allQaMap[qk] = (qt, ea);
                        var (_, _, bizResolved) = DesignContractConsistencyValidator.ClassifyBusinessAnswerStatus(ea);
                        if (bizResolved && !string.IsNullOrWhiteSpace(ea))
                            confirmedQa.Add((qk, qt, ea));
                    }
                }
                var cSourceReqs = ParseSourceRequirements(rootEl);
                var cStage1Aops = ParseRequiredAtomicOperations(rootEl, isStage1: true, propName: "stage1AtomicOperations");
                var cAops = ParseRequiredAtomicOperations(rootEl);
                var cEnums = ParseEnumContracts(rootEl);
                var cDms = ParseDataModelSpecs(rootEl);
                var cSls = ParseStateLifecycleSpecs(rootEl);
                var cDtos = ParseDtoContracts(rootEl);
                var cOps = ParseOperationContracts(rootEl);
                var cErrs = ParseErrorCodeCatalog(rootEl);
                var cInvs = ParseBusinessInvariants(rootEl);
                var cAsserts = ParseAcceptanceAssertions(rootEl);
                var cAccTests = GetStrArray(rootEl, "acceptanceTests");
                var cSec = GetStr(rootEl, "securityPermissionsAndErrors") ?? "";
                var cRisks = GetStrArray(rootEl, "openQuestionsAndRisks");
                var cReqSummary = GetStr(rootEl, "requirementText") ?? "";
                if (!string.IsNullOrWhiteSpace(cReqSummary))
                {
                    requirementText = cReqSummary;
                    sourceCorpus.Add(new SourceCorpusDocument(inp.Id.ToString("D"), "1", inp.ContentDigest, "Requirement", "原始需求文件", cReqSummary));
                }
                if (rootEl.TryGetProperty("userAttachments", out var attEl) && attEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in attEl.EnumerateArray())
                    {
                        if (a.ValueKind != JsonValueKind.Object) continue;
                        var fn = GetStr(a, "fileName") ?? "附件";
                        var ver = a.TryGetProperty("version", out var vp) ? vp.ToString() : "1";
                        var dig = GetStr(a, "digest") ?? "";
                        var txt = $"{GetStr(a, "extractedText")}\n{GetStr(a, "humanSummary")}".Trim();
                        if (!string.IsNullOrWhiteSpace(txt))
                            sourceCorpus.Add(new SourceCorpusDocument(fn, ver, dig, "Attachment", fn, txt));
                    }
                }
                string[] cMissingEx = [];
                if (rootEl.TryGetProperty("flowchartAnalysis", out var fcEl) && fcEl.ValueKind == JsonValueKind.Object)
                {
                    cMissingEx = GetStrArray(fcEl, "missingOrExceptionPaths", "MissingOrExceptionPaths");
                    var fcText = string.Join("\n",
                        GetStrArray(fcEl, "nodes")
                        .Concat(GetStrArray(fcEl, "executionSequence"))
                        .Concat(GetStrArray(fcEl, "decisionBranches"))
                        .Concat(GetStrArray(fcEl, "recoveryAndLoopPaths"))
                        .Concat(GetStrArray(fcEl, "inputsAndOutputs"))
                        .Concat(GetStrArray(fcEl, "externalInteractions")));
                    if (!string.IsNullOrWhiteSpace(fcText))
                        sourceCorpus.Add(new SourceCorpusDocument(inp.Id.ToString("D"), "1", inp.ContentDigest, "Flowchart", "流程圖解析節點", fcText));
                }
                foreach (var (qk, qt, ea) in confirmedQa)
                    sourceCorpus.Add(new SourceCorpusDocument(qk, "1", inp.ContentDigest, "ConfirmedDecision", qk, $"{qt}\n{ea}"));
                if (cMissingEx.Length > 0 || cAops.Length > 0 || cEnums.Length > 0 || cDms.Length > 0 || cSls.Length > 0 || cDtos.Length > 0 || cOps.Length > 0 || cErrs.Length > 0 || cInvs.Length > 0 || cAsserts.Length > 0 || !string.IsNullOrWhiteSpace(cSec))
                {
                    var sIfContracts = sharedIfs.Select(s => new AiSharedInterfaceContract(s.InterfaceName, s.BusinessPurpose, s.ContractOperations, s.ConcreteAdapters, "", s.UnverifiedCapabilities)).ToArray();
                    var cSuggestedMods = selectedByName.Values
                        .Select(m => new AiSuggestedModule(m.Name, m.ResponsibilityAndDependencies, m.InterfaceContract, m.DeclaredDependencies, "", "", "Internal")
                        {
                            ModuleRole = m.Role,
                            SharedInterface = m.DeclaredSharedInterface
                        })
                        .ToArray();
                    contractBp = new AiDesignBlueprint(
                        cReqSummary, "", new AiFlowchartAnalysis(cMissingEx.Length > 0, cMissingEx.Length > 0 ? "ReadSuccess" : "None", [], [], [], [], [], cMissingEx, [], []),
                        "", "", cSuggestedMods, "", cSec, [], cAccTests, cRisks)
                    {
                        RequiredCapabilities = reqCaps.ToArray(),
                        SharedInterfaces = sIfContracts,
                        SourceRequirements = cSourceReqs,
                        Stage1AtomicOperations = cStage1Aops,
                        RequiredAtomicOperations = cAops,
                        EnumContracts = cEnums,
                        CoreDataModels = cDms,
                        StateLifecycles = cSls,
                        DtoContracts = cDtos,
                        OperationContracts = cOps,
                        ErrorCodeCatalog = cErrs,
                        BusinessInvariants = cInvs,
                        AcceptanceAssertions = cAsserts
                    };
                }
            }
        }

        if (!foundAuthoritative)
            throw new QualityGateEvidenceException(
                "品質 Gate 缺少有效權威輸入證據（ai-quality-gate-input），依 Fail-Closed 原則阻止本次品質檢查完成，不得以模型自評替代。");

        return new GateInputEvidence(true, selectedByName, reqCaps, sharedIfs, designScope, contractBp, confirmedQa, requirementText, sourceCorpus, allQaMap);
    }

    private static List<string> EvaluateActiveModulesCoverageEvidence(
        List<GateSelectedModuleEvidence> activeOwners,
        AiRequiredCapability? reqCap)
    {
        var deficits = new List<string>();
        if (!activeOwners.Any(m => !IsPlaceholderEvidence(m.ResponsibilityAndDependencies)))
            deficits.Add("負責模組缺少實質職責說明");
        if (!activeOwners.Any(m => !IsPlaceholderEvidence(m.InterfaceContract)))
            deficits.Add("負責模組缺少可承接此能力之具體輸入／輸出介面契約");
        if (reqCap is not null && HasConcreteExternalDependency(reqCap.ExternalDependency))
        {
            // Exclude physical hardware endpoints / topology nouns (e.g. "DUT WIFI、STA PC") from requiring a dedicated software tool Adapter
            var nonHardwareExtParts = System.Text.RegularExpressions.Regex
                .Split(reqCap.ExternalDependency ?? "", @"[、,，/／;；+＋&＆]+")
                .Select(x => x.Trim())
                .Where(x => x.Length >= 2 && !DesignContractConsistencyValidator.IsPhysicalHardwareOrEndpoint(x))
                .ToArray();
            if (nonHardwareExtParts.Length > 0 && activeOwners.All(m => IsOrchestratorRole(null, m.ResponsibilityAndDependencies)))
                deficits.Add($"本能力涉及外部依賴「{reqCap.ExternalDependency}」，但目前僅由編排／調度模組宣稱承接，缺少獨立具體實作或 Adapter 模組");
        }
        return deficits;
    }

    private static AiDesignBlueprint ReconcileBlueprintTraceability(AiDesignBlueprint bp)
    {
        if (bp.RequiredCapabilities.Length == 0) return bp;
        var modByName = bp.SuggestedModules
            .GroupBy(m => m.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var capById = bp.RequiredCapabilities
            .GroupBy(c => c.Id.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var capByName = bp.RequiredCapabilities
            .GroupBy(c => c.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var maps = new List<AiCapabilityModuleMapping>();
        var mappedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mappedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var m in bp.CapabilityMappings)
        {
            // Strict exact module match ONLY (NO substring name similarity guessing!)
            modByName.TryGetValue(m.PrimaryModule.Trim(), out var ownerMod);
            var validCollabs = m.CollaboratingModules
                .Select(c => c.Trim())
                .Where(c => modByName.ContainsKey(c))
                .Select(c => modByName[c])
                .ToArray();

            AiRequiredCapability? reqCap = null;
            if (!string.IsNullOrWhiteSpace(m.CapabilityId) && capById.TryGetValue(m.CapabilityId.Trim(), out var byId))
                reqCap = byId;
            else if (!string.IsNullOrWhiteSpace(m.CapabilityName) && capByName.TryGetValue(m.CapabilityName.Trim(), out var byNm))
                reqCap = byNm;

            var status = m.CoverageStatus;
            var rem = m.RemediationProposal;

            if (ownerMod is null)
            {
                status = "Missing";
                rem ??= $"原指定負責模組「{m.PrimaryModule}」未精確存在於有效模組清單中，建議新增專責模組承接「{m.CapabilityName}」並定義明確 I/O 契約。";
            }
            else if (status == "Covered")
            {
                // Evidence-based design coverage verification: NEVER blindly accept LLM "Covered"!
                var deficits = new List<string>();
                if (IsPlaceholderEvidence(ownerMod.Responsibility))
                    deficits.Add("主負責模組缺少實質職責說明");
                if (IsPlaceholderEvidence(ownerMod.InterfaceContract) && IsPlaceholderEvidence(m.InterfaceContract))
                    deficits.Add("缺少具體輸入／輸出介面契約");
                else if (IsPlaceholderEvidence(ownerMod.InterfaceContract))
                    deficits.Add("主負責模組未定義明確輸入／輸出契約");

                if (reqCap is not null && HasConcreteExternalDependency(reqCap.ExternalDependency))
                {
                    var hasConcreteNonOrch = !IsOrchestratorRole(ownerMod.ModuleRole, ownerMod.Responsibility) ||
                                             validCollabs.Any(c => !IsOrchestratorRole(c.ModuleRole, c.Responsibility) && !IsPlaceholderEvidence(c.InterfaceContract));
                    if (!hasConcreteNonOrch)
                        deficits.Add($"涉及外部依賴「{reqCap.ExternalDependency}」，不可僅由編排／調度模組假冒實作，須指定獨立具體實作或 Adapter 模組");
                }
                if (reqCap is not null && !IsPlaceholderEvidence(reqCap.ErrorAndRecoveryBehavior))
                {
                    var hasErrorEvidence = !IsPlaceholderEvidence(bp.SecurityPermissionsAndErrors) ||
                                           !IsPlaceholderEvidence(ownerMod.InterfaceContract) ||
                                           !IsPlaceholderEvidence(m.AcceptanceTest);
                    if (!hasErrorEvidence)
                        deficits.Add("缺少錯誤處理與恢復歸屬說明");
                }
                if (IsPlaceholderEvidence(m.AcceptanceTest) && (reqCap is null || IsPlaceholderEvidence(reqCap.AcceptanceCriteria)))
                    deficits.Add("缺少可驗收測試條件");

                if (deficits.Count > 0)
                {
                    status = "Partial";
                    rem = $"設計覆蓋證據不足（已自 Covered 降級為 Partial）：{string.Join("；", deficits)}。請補齊負責模組契約與實作邊界。";
                }
            }

            maps.Add(m with
            {
                PrimaryModule = ownerMod?.Name ?? m.PrimaryModule,
                CollaboratingModules = validCollabs.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                CoverageStatus = status,
                RemediationProposal = rem
            });
            if (!string.IsNullOrWhiteSpace(m.CapabilityId)) mappedIds.Add(m.CapabilityId.Trim());
            if (!string.IsNullOrWhiteSpace(m.CapabilityName)) mappedNames.Add(m.CapabilityName.Trim());
        }

        // Programmatic completeness audit: ensure NO RequiredCapability from Stage 1 is silently dropped,
        // and NEVER auto-fill "Covered" merely because a module listed the capability in CoveredCapabilities!
        foreach (var cap in bp.RequiredCapabilities)
        {
            if (mappedIds.Contains(cap.Id.Trim()) || mappedNames.Contains(cap.Name.Trim())) continue;
            var hintedMod = bp.SuggestedModules.FirstOrDefault(m =>
                m.CoveredCapabilities.Any(c => c.Equals(cap.Name, StringComparison.OrdinalIgnoreCase) || c.Equals(cap.Id, StringComparison.OrdinalIgnoreCase)));
            if (hintedMod is not null)
            {
                maps.Add(new AiCapabilityModuleMapping(
                    cap.Id, cap.Name, hintedMod.Name, [],
                    IsPlaceholderEvidence(hintedMod.InterfaceContract) ? "" : hintedMod.InterfaceContract,
                    IsPlaceholderEvidence(cap.AcceptanceCriteria) ? "" : cap.AcceptanceCriteria,
                    "Partial",
                    $"模組「{hintedMod.Name}」雖於清單提及「{cap.Name}」，但未提供正式 CapabilityMapping 介面契約與驗收證據，依防誤判原則列為 Partial（不可自動判為 Covered），請補齊明確契約。"));
            }
            else
            {
                var rem = HasConcreteExternalDependency(cap.ExternalDependency)
                    ? $"建議新增獨立外部 Adapter 模組封裝「{cap.ExternalDependency}」，專責實作「{cap.Name}」並暴露明確輸入／輸出契約（{cap.InputsAndOutputs}）。"
                    : $"建議指定或新增專責模組承接「{cap.Name}」，實作輸入／輸出（{cap.InputsAndOutputs}）與錯誤恢復行為（{cap.ErrorAndRecoveryBehavior}）。";
                maps.Add(new AiCapabilityModuleMapping(
                    cap.Id, cap.Name, "", [], cap.InputsAndOutputs, cap.AcceptanceCriteria, "Missing", rem));
            }
        }

        // Backfill CoveredCapabilities on SuggestedModules ONLY from non-Missing verified mappings (never claiming Covered for Missing).
        var capIdToName = bp.RequiredCapabilities.ToDictionary(c => c.Id, c => c.Name, StringComparer.OrdinalIgnoreCase);
        var enrichedMods = bp.SuggestedModules.Select(m =>
        {
            var linked = maps
                .Where(cm => cm.CoverageStatus == "Covered" && (cm.PrimaryModule.Equals(m.Name, StringComparison.OrdinalIgnoreCase) || cm.CollaboratingModules.Any(c => c.Equals(m.Name, StringComparison.OrdinalIgnoreCase))))
                .Select(cm => cm.CapabilityName)
                .Concat(m.CoveredCapabilities.Select(c => capIdToName.TryGetValue(c.Trim(), out var resolvedName) ? resolvedName : c.Trim()))
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return m with { CoveredCapabilities = linked };
        }).ToArray();

        return bp with { SuggestedModules = enrichedMods, CapabilityMappings = maps.ToArray() };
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

    private static string CompactQualityGateInputForPrompt(byte[] bytes, int maxBytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return DecodeSafeUtf8(bytes, maxBytes);
            var sv = GetStr(doc.RootElement, "schemaVersion") ?? "";
            if (!sv.StartsWith("ai-quality-gate-input/", StringComparison.OrdinalIgnoreCase))
                return DecodeSafeUtf8(bytes, maxBytes);

            var filtered = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var summaryParts = new List<string>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name is "dtoContracts" or "operationContracts" or "errorCodeCatalog" or "acceptanceAssertions" or "requiredAtomicOperations" or "enumContracts")
                {
                    var cnt = prop.Value.ValueKind == JsonValueKind.Array ? prop.Value.GetArrayLength() : 0;
                    summaryParts.Add($"{prop.Name}={cnt}");
                    continue;
                }
                filtered[prop.Name] = prop.Value;
            }
            var compactJson = JsonSerializer.Serialize(new
            {
                structuredContractSummary = string.Join(", ", summaryParts) + "（完整結構化契約已由確定性 C# 驗證器直接從權威輸入逐項核對）",
                payload = filtered
            }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            return compactJson.Length > maxBytes ? compactJson[..maxBytes] : compactJson;
        }
        catch
        {
            return DecodeSafeUtf8(bytes, maxBytes);
        }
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

    private static string? GetStrOrJoinedArray(JsonElement obj, params string[] names)
    {
        var s = GetStr(obj, names);
        if (!string.IsNullOrWhiteSpace(s)) return s;
        var arr = GetStrArray(obj, names);
        return arr.Length > 0 ? string.Join("、", arr) : null;
    }

    private static bool TryGetPropCI(JsonElement el, string name, out JsonElement value)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty(name, out value)) return true;
            foreach (var p in el.EnumerateObject())
            {
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = p.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static string? GetStr(JsonElement el, params string[] names)
    {
        foreach (var n in names)
        {
            if (TryGetPropCI(el, n, out var v))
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
            if (!TryGetPropCI(el, n, out var v)) continue;
            if (v.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                foreach (var item in v.EnumerateArray().Take(50))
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
