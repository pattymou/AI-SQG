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
        http.Timeout = TimeSpan.FromSeconds(this.config.TimeoutSeconds);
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
            var (systemPrompt, userPrompt, images) = BuildPromptPayload(request);
            var payload = new Dictionary<string, object?>
            {
                ["model"] = selectedModel,
                ["stream"] = false,
                ["think"] = false,
                ["format"] = "json",
                ["options"] = new Dictionary<string, object>
                {
                    ["temperature"] = 0,
                    ["num_predict"] = 2048
                },
                ["messages"] = new object[]
                {
                    new Dictionary<string, object?> { ["role"] = "system", ["content"] = systemPrompt },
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
                    $"DGX 模型服務回應 HTTP {(int)resp.StatusCode}；未寫入假結論。");
            }

            using var doc = JsonDocument.Parse(body);
            var usedModel = doc.RootElement.TryGetProperty("model", out var mp) && mp.ValueKind == JsonValueKind.String
                ? mp.GetString() ?? selectedModel : selectedModel;
            var content = doc.RootElement.TryGetProperty("message", out var msg) &&
                          msg.TryGetProperty("content", out var cp) && cp.ValueKind == JsonValueKind.String
                ? cp.GetString() ?? "" : "";

            var observations = ParseAndValidateObservations(request, content);
            var validated = new AiAnalysisOutput(request, request.InputDigest, config.Provider, usedModel, observations);
            var report = new AiAnalysisReport(
                validated.SchemaVersion,
                validated.InputDigest,
                validated.Provider,
                validated.ModelVersion,
                request.Task,
                DateTimeOffset.UtcNow,
                validated.Observations.ToArray());

            var bytes = JsonSerializer.SerializeToUtf8Bytes(report);
            var artifactId = Guid.NewGuid();
            var key = store.Put(request.Project.Value, request.CorrelationId, artifactId, ".json", bytes);
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var summary = $"DGX 本機模型 {usedModel} 已完成{(request.Task == AiAnalysisTask.CodeReview ? "程式碼審查" : hasImage ? "多模態設計與流程圖分析" : "設計分析")}（共 {report.Observations.Length} 項觀察；僅供人工參考，不具核准效力）。";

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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or ArgumentException)
        {
            return new AdapterResult(request.CorrelationId, AdapterStatus.Failed, "DGX-OLLAMA-LOCAL",
                config.Provider, selectedModel, request.InputDigest, null,
                $"DGX AI 分析未完成：{ex.GetType().Name}（未產生虛假結果，請確認 DGX 服務狀態後重試）。");
        }
    }

    private (string SystemPrompt, string UserPrompt, List<string> Images) BuildPromptPayload(AiAnalysisRequest request)
    {
        var sb = new StringBuilder();
        var images = new List<string>();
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
                    sb.AppendLine($"[已附加第 {images.Count} 張圖片供視覺辨識，大小 {bytes.Length} bytes。請仔細辨識圖中所有節點、判斷條件、箭頭流向與分支；因圖片屬視覺判讀，certainty 請使用 Inferred。]");
                }
                else
                {
                    sb.AppendLine("[圖片超過大小或數量上限，未傳送圖片內容，請標記為 InsufficientInformation。]");
                }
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
              你是企業軟體品質治理平台（AI-SQG）的本機 AI 需求與架構設計顧問。你的輸出僅供工程師編修與人工覆核，絕對不代表正式核准。
              請根據受控輸入（文字需求、文件擷取內容、補充回答，以及若有附加的流程圖／架構圖圖片），提供具體分析：
              1. 若有附加圖片（流程圖／架構圖／UI草圖），務必獨立建立一項 topic 為「流程圖／架構圖視覺判讀」的觀察，逐條列出圖中所有節點、判斷條件、Yes/No 或各分支箭頭流向，以及圖中未交代清楚的邊界（此項 certainty 必須為 Inferred）。
              2. 需求完整性與待確認缺口（指出模糊點與建議補充事項）。
              3. 建議的模組分工、介面邊界與不應過度拆分理由。
              4. 外部整合、權限安全與維護風險。
              請以繁體中文輸出**嚴格 JSON**（不要加 Markdown 圍欄或額外文字），格式如下：
              {
                "observations": [
                  {
                    "topic": "簡短主題",
                    "conclusion": "具體分析結論",
                    "severity": "Informational|Low|Medium|High|Critical",
                    "certainty": "Verified|Inferred|InsufficientInformation",
                    "citations": [
                      { "inputId": "必須是上方清單中的確切 GUID", "locator": "需求段落／文件章節／流程圖節點" }
                    ],
                    "improvement": "具體可執行的設計或補充建議"
                  }
                ]
              }
              規則：不可將未確認或未讀取的文件宣稱為 Verified；必須至少提供 2 項具體觀察。
              """;

        return (systemPrompt, sb.ToString(), images);
    }

    private static List<AiObservation> ParseAndValidateObservations(AiAnalysisRequest request, string rawContent)
    {
        var cleaned = StripJsonFence(rawContent);
        using var doc = JsonDocument.Parse(cleaned);
        JsonElement array;
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
            array = doc.RootElement;
        else if (doc.RootElement.TryGetProperty("observations", out var obs) && obs.ValueKind == JsonValueKind.Array)
            array = obs;
        else if (doc.RootElement.TryGetProperty("findings", out var fnd) && fnd.ValueKind == JsonValueKind.Array)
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
