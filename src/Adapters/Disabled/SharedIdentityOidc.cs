using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AI.SQG.Adapters.Abstractions;

namespace AI.SQG.Adapters.Disabled;

public sealed class SharedIdentityOidcProvider : ISharedIdentityProvider
{
    private readonly SharedIdentityConfig? _config;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private string? _cachedJwks;
    private DateTimeOffset _jwksFetchedAt;

    public SharedIdentityStatus Status { get; }
    public SharedIdentityConfig? LoadedConfig => _config;

    public SharedIdentityOidcProvider(SharedIdentityConfig config, HttpMessageHandler? handler = null, Func<DateTimeOffset>? clock = null)
    {
        ValidateConfig(config);
        _config = config;
        _http = handler is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(10) } : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(10) };
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Status = new SharedIdentityStatus(
            IsConfigured: true,
            Mode: "shared-identity-oidc",
            Issuer: config.Issuer,
            CallbackUri: config.CallbackUri,
            AccountSearchConfigured: !string.IsNullOrWhiteSpace(config.AccountSearchEndpoint),
            BlockingItems: ImmutableArray<string>.Empty);
    }

    private SharedIdentityOidcProvider(ImmutableArray<string> blockingItems, string? issuer = null, string? callbackUri = null)
    {
        _config = null;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _clock = () => DateTimeOffset.UtcNow;
        Status = new SharedIdentityStatus(
            IsConfigured: false,
            Mode: "pending-shared-identity-setup",
            Issuer: issuer,
            CallbackUri: callbackUri,
            AccountSearchConfigured: false,
            BlockingItems: blockingItems);
    }

    public static SharedIdentityOidcProvider CreateFromLocalConfig(string repositoryRoot, bool isDevelopment)
    {
        var cfgPath = Path.Combine(repositoryRoot, "artifacts/local-secrets/shared-identity.dev.json");
        var secretPath = Path.Combine(repositoryRoot, "artifacts/local-secrets/shared-identity-secret.dpapi");
        var missing = new List<string>();
        if (!isDevelopment)
            return new SharedIdentityOidcProvider(["Shared Identity DEV loader is Development-only."]);
        if (!File.Exists(cfgPath))
            missing.Add("缺少本機受保護設定檔 artifacts/local-secrets/shared-identity.dev.json（尚未註冊 AI-SQG Shared Identity Client）");
        if (!File.Exists(secretPath))
            missing.Add("缺少 DPAPI 加密密鑰 artifacts/local-secrets/shared-identity-secret.dpapi");
        if (missing.Count > 0)
            return new SharedIdentityOidcProvider(missing.ToImmutableArray());

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath, Encoding.UTF8));
            var r = doc.RootElement;
            string Req(string name) => r.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()!.Trim() : "";
            string? Opt(string name) => r.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString()) ? p.GetString()!.Trim() : null;
            var scopes = r.TryGetProperty("scopes", out var sc) && sc.ValueKind == JsonValueKind.Array
                ? sc.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).Where(x => x.Length > 0).ToImmutableArray()
                : ImmutableArray.Create("openid", "profile", "email");
            var secret = Encoding.UTF8.GetString(UnprotectDpapi(File.ReadAllBytes(secretPath))).Trim();
            var cfg = new SharedIdentityConfig(
                Issuer: Req("issuer"),
                AuthorizationEndpoint: Req("authorizationEndpoint"),
                TokenEndpoint: Req("tokenEndpoint"),
                EndSessionEndpoint: Req("endSessionEndpoint"),
                JwksUri: Req("jwksUri"),
                ClientId: Req("clientId"),
                ClientSecret: secret,
                CallbackUri: Req("callbackUri"),
                PostLogoutRedirectUri: Req("postLogoutRedirectUri"),
                Scopes: scopes,
                AccountSearchEndpoint: Opt("accountSearchEndpoint"),
                AccountSearchScope: Opt("accountSearchScope") ?? "identity.accounts.read",
                AdminClaimType: Opt("adminClaimType") ?? "csit_roles",
                AdminClaimValue: Opt("adminClaimValue") ?? "Admin");
            return new SharedIdentityOidcProvider(cfg);
        }
        catch (Exception ex)
        {
            return new SharedIdentityOidcProvider([$"Shared Identity 設定驗證失敗：{ex.Message}"]);
        }
    }

    public static void ValidateConfig(SharedIdentityConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        ValidateHttpsUri(config.Issuer, nameof(config.Issuer));
        ValidateHttpsUri(config.AuthorizationEndpoint, nameof(config.AuthorizationEndpoint));
        ValidateHttpsUri(config.TokenEndpoint, nameof(config.TokenEndpoint));
        ValidateHttpsUri(config.JwksUri, nameof(config.JwksUri));
        if (!string.IsNullOrWhiteSpace(config.EndSessionEndpoint))
            ValidateHttpsUri(config.EndSessionEndpoint, nameof(config.EndSessionEndpoint));
        if (!string.IsNullOrWhiteSpace(config.AccountSearchEndpoint))
            ValidateHttpsUri(config.AccountSearchEndpoint, nameof(config.AccountSearchEndpoint));
        ValidateCallbackUri(config.CallbackUri);
        if (!string.IsNullOrWhiteSpace(config.PostLogoutRedirectUri))
            ValidateCallbackUri(config.PostLogoutRedirectUri);
        if (string.IsNullOrWhiteSpace(config.ClientId))
            throw new InvalidOperationException("OIDC ClientId is required.");
        if (string.IsNullOrWhiteSpace(config.ClientSecret))
            throw new InvalidOperationException("OIDC ClientSecret is required.");
        if (!config.Scopes.Contains("openid", StringComparer.Ordinal))
            throw new InvalidOperationException("OIDC scopes must include 'openid'.");
    }

    public static void ValidateHttpsUri(string uriText, string paramName)
    {
        if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri) || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{paramName} must be an absolute HTTPS URI.");
    }

    /// <summary>
    /// Enforces HTTPS for all non-loopback OIDC callbacks. Explicitly rejects cross-host plain HTTP callbacks.
    /// </summary>
    public static void ValidateCallbackUri(string uriText)
    {
        if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri))
            throw new InvalidOperationException("OIDC callback URI is invalid.");
        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return;
        if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && uri.IsLoopback)
            return;
        throw new InvalidOperationException("Cross-host OIDC callback must use HTTPS; plain HTTP callback is rejected.");
    }

    public static string ComputeCodeChallengeS256(string codeVerifier)
    {
        if (string.IsNullOrWhiteSpace(codeVerifier) || codeVerifier.Length < 43 || codeVerifier.Length > 128)
            throw new ArgumentException("PKCE code_verifier must be 43-128 characters.");
        return Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
    }

    public OidcAuthorizeRequest CreateAuthorizeRequest()
    {
        if (_config is null)
            throw new InvalidOperationException("Shared Identity OIDC client is not configured.");
        var state = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var nonce = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var challenge = ComputeCodeChallengeS256(verifier);
        var scope = string.Join(' ', _config.Scopes);
        var sep = _config.AuthorizationEndpoint.Contains('?') ? "&" : "?";
        var url = $"{_config.AuthorizationEndpoint}{sep}response_type=code"
            + $"&client_id={Uri.EscapeDataString(_config.ClientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(_config.CallbackUri)}"
            + $"&scope={Uri.EscapeDataString(scope)}"
            + $"&state={Uri.EscapeDataString(state)}"
            + $"&nonce={Uri.EscapeDataString(nonce)}"
            + $"&code_challenge={Uri.EscapeDataString(challenge)}"
            + "&code_challenge_method=S256";
        return new OidcAuthorizeRequest(url, state, nonce, verifier);
    }

    public async Task<VerifiedSharedUser> ExchangeAndVerifyAsync(string code, string codeVerifier, string expectedNonce, CancellationToken cancellationToken)
    {
        if (_config is null)
            throw new InvalidOperationException("Shared Identity OIDC client is not configured.");
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("Authorization code is required.");

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = _config.CallbackUri,
            ["code_verifier"] = codeVerifier
        });
        using var tokenReq = new HttpRequestMessage(HttpMethod.Post, _config.TokenEndpoint) { Content = form };
        tokenReq.Headers.Authorization = BuildClientSecretBasicHeader(_config.ClientId, _config.ClientSecret);
        using var tokenResp = await _http.SendAsync(tokenReq, cancellationToken);
        var tokenBody = await tokenResp.Content.ReadAsStringAsync(cancellationToken);
        if (!tokenResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Shared Identity token exchange failed (HTTP {(int)tokenResp.StatusCode}).");

        using var tokenDoc = JsonDocument.Parse(tokenBody);
        if (!tokenDoc.RootElement.TryGetProperty("id_token", out var idTokEl) || idTokEl.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Shared Identity token response did not include an id_token.");
        var idToken = idTokEl.GetString()!;

        var jwks = await GetJwksAsync(cancellationToken);
        return VerifyIdToken(idToken, _config.Issuer, _config.ClientId, expectedNonce, jwks, _clock(), _config.AdminClaimType, _config.AdminClaimValue);
    }

    public string? BuildLogoutUrl(string? idTokenHint)
    {
        if (_config is null || string.IsNullOrWhiteSpace(_config.EndSessionEndpoint))
            return null;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(idTokenHint))
            parts.Add("id_token_hint=" + Uri.EscapeDataString(idTokenHint));
        if (!string.IsNullOrWhiteSpace(_config.PostLogoutRedirectUri))
            parts.Add("post_logout_redirect_uri=" + Uri.EscapeDataString(_config.PostLogoutRedirectUri));
        if (parts.Count == 0) return _config.EndSessionEndpoint;
        var sep = _config.EndSessionEndpoint.Contains('?') ? "&" : "?";
        return _config.EndSessionEndpoint + sep + string.Join('&', parts);
    }

    private async Task<string> GetJwksAsync(CancellationToken cancellationToken)
    {
        if (_cachedJwks is not null && (_clock() - _jwksFetchedAt) < TimeSpan.FromMinutes(15))
            return _cachedJwks;
        using var resp = await _http.GetAsync(_config!.JwksUri, cancellationToken);
        resp.EnsureSuccessStatusCode();
        _cachedJwks = await resp.Content.ReadAsStringAsync(cancellationToken);
        _jwksFetchedAt = _clock();
        return _cachedJwks;
    }

    public static int ParseJwksRsaKeyCount(string jwksJson)
    {
        using var doc = JsonDocument.Parse(jwksJson);
        if (!doc.RootElement.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Invalid JWKS document.");
        var count = 0;
        foreach (var k in keys.EnumerateArray())
        {
            if (k.TryGetProperty("kty", out var kty) && kty.GetString() == "RSA"
                && k.TryGetProperty("n", out var nEl) && k.TryGetProperty("e", out var eEl))
            {
                using var rsa = RSA.Create();
                rsa.ImportParameters(new RSAParameters
                {
                    Modulus = Base64UrlDecode(nEl.GetString()!),
                    Exponent = Base64UrlDecode(eEl.GetString()!)
                });
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// RFC 6749 §2.3.1 client_secret_basic HTTP Authorization header (application/x-www-form-urlencoded client_id:client_secret).
    /// </summary>
    public static AuthenticationHeaderValue BuildClientSecretBasicHeader(string clientId, string clientSecret)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            throw new ArgumentException("ClientId is required.", nameof(clientId));
        if (string.IsNullOrWhiteSpace(clientSecret))
            throw new ArgumentException("ClientSecret is required.", nameof(clientSecret));
        var encoded = $"{WebUtility.UrlEncode(clientId)}:{WebUtility.UrlEncode(clientSecret)}";
        return new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes(encoded)));
    }

    /// <summary>
    /// Verifies exact formal role claim match (default csit_roles == "Admin"). Supports multi-value claims and JSON array claims; never falls back to username or alternate claim names.
    /// </summary>
    public static bool HasVerifiedRoleClaim(IEnumerable<Claim> claims, string claimType, string expectedValue)
    {
        if (string.IsNullOrWhiteSpace(claimType) || string.IsNullOrWhiteSpace(expectedValue))
            return false;
        foreach (var cl in claims)
        {
            if (!string.Equals(cl.Type, claimType, StringComparison.Ordinal))
                continue;
            var val = (cl.Value ?? "").Trim();
            if (string.Equals(val, expectedValue, StringComparison.Ordinal))
                return true;
            if (val.StartsWith('[') && val.EndsWith(']'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(val);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array &&
                        doc.RootElement.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && string.Equals(x.GetString(), expectedValue, StringComparison.Ordinal)))
                        return true;
                }
                catch { }
            }
        }
        return false;
    }

    public static VerifiedSharedUser VerifyIdToken(
        string idToken,
        string expectedIssuer,
        string expectedAudience,
        string expectedNonce,
        string jwksJson,
        DateTimeOffset nowUtc,
        string adminClaimType = "csit_roles",
        string adminClaimValue = "Admin")
    {
        var segments = idToken.Split('.');
        if (segments.Length != 3)
            throw new UnauthorizedAccessException("Malformed OIDC id_token.");

        using var headerDoc = JsonDocument.Parse(Base64UrlDecode(segments[0]));
        var header = headerDoc.RootElement;
        var alg = header.TryGetProperty("alg", out var algEl) && algEl.ValueKind == JsonValueKind.String ? algEl.GetString() : null;
        if (!string.Equals(alg, "RS256", StringComparison.Ordinal))
            throw new UnauthorizedAccessException($"Unsupported or unsafe JWT alg '{alg ?? "none"}'; only RS256 is accepted.");
        var kid = header.TryGetProperty("kid", out var kidEl) && kidEl.ValueKind == JsonValueKind.String ? kidEl.GetString() : null;

        var rsaParams = FindMatchingRsaKey(jwksJson, kid);
        var signingInput = Encoding.ASCII.GetBytes($"{segments[0]}.{segments[1]}");
        var signature = Base64UrlDecode(segments[2]);
        using (var rsa = RSA.Create())
        {
            rsa.ImportParameters(rsaParams);
            if (!rsa.VerifyData(signingInput, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new UnauthorizedAccessException("OIDC id_token RS256 signature verification failed.");
        }

        using var payloadDoc = JsonDocument.Parse(Base64UrlDecode(segments[1]));
        var p = payloadDoc.RootElement;

        var iss = GetString(p, "iss") ?? "";
        if (!string.Equals(NormalizeIssuer(iss), NormalizeIssuer(expectedIssuer), StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("OIDC id_token issuer mismatch.");

        if (!MatchesAudience(p, expectedAudience))
            throw new UnauthorizedAccessException("OIDC id_token audience mismatch.");

        var nowEpoch = nowUtc.ToUnixTimeSeconds();
        const long skew = 60;
        if (!p.TryGetProperty("exp", out var expEl) || !expEl.TryGetInt64(out var exp) || nowEpoch > exp + skew)
            throw new UnauthorizedAccessException("OIDC id_token has expired.");
        if (p.TryGetProperty("nbf", out var nbfEl) && nbfEl.TryGetInt64(out var nbf) && nowEpoch + skew < nbf)
            throw new UnauthorizedAccessException("OIDC id_token is not yet valid.");

        var nonce = GetString(p, "nonce");
        if (!string.Equals(nonce, expectedNonce, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("OIDC id_token nonce mismatch.");

        var sub = GetString(p, "sub");
        if (string.IsNullOrWhiteSpace(sub))
            throw new UnauthorizedAccessException("OIDC id_token missing sub claim.");

        var account = GetString(p, "preferred_username")
            ?? GetString(p, "account")
            ?? GetString(p, "unique_name")
            ?? GetString(p, "upn")
            ?? GetString(p, "email")
            ?? sub;
        var displayName = GetString(p, "name") ?? account;
        var email = GetString(p, "email");
        var isAdmin = HasClaimValue(p, adminClaimType, adminClaimValue);

        var claims = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in p.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
                claims[prop.Name] = prop.Value.GetString()!;
            else if (prop.Value.ValueKind is JsonValueKind.Array or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number)
                claims[prop.Name] = prop.Value.GetRawText();
        }

        return new VerifiedSharedUser(
            SubjectId: $"csit:{sub.Trim()}",
            Account: account.Trim(),
            DisplayName: displayName.Trim(),
            Email: email?.Trim(),
            IsSharedIdentityAdmin: isAdmin,
            Issuer: iss,
            IdTokenHint: idToken,
            Claims: claims.ToImmutable());
    }

    private static RSAParameters FindMatchingRsaKey(string jwksJson, string? kid)
    {
        using var doc = JsonDocument.Parse(jwksJson);
        if (!doc.RootElement.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Array)
            throw new UnauthorizedAccessException("JWKS contains no keys.");
        JsonElement? fallback = null;
        var rsaCount = 0;
        foreach (var k in keys.EnumerateArray())
        {
            if (GetString(k, "kty") != "RSA") continue;
            var use = GetString(k, "use");
            if (use is not null && use != "sig") continue;
            rsaCount++;
            var keyKid = GetString(k, "kid");
            if (kid is not null && string.Equals(keyKid, kid, StringComparison.Ordinal))
                return ToRsaParams(k);
            fallback ??= k;
        }
        if (kid is null && rsaCount == 1 && fallback is { } single)
            return ToRsaParams(single);
        throw new UnauthorizedAccessException($"No matching RSA signing key found in JWKS for kid '{kid ?? "<none>"}'.");
    }

    private static RSAParameters ToRsaParams(JsonElement k)
    {
        var n = GetString(k, "n") ?? throw new UnauthorizedAccessException("JWKS RSA key missing n.");
        var e = GetString(k, "e") ?? throw new UnauthorizedAccessException("JWKS RSA key missing e.");
        return new RSAParameters { Modulus = Base64UrlDecode(n), Exponent = Base64UrlDecode(e) };
    }

    private static bool MatchesAudience(JsonElement payload, string expectedAudience)
    {
        if (!payload.TryGetProperty("aud", out var aud)) return false;
        if (aud.ValueKind == JsonValueKind.String)
            return string.Equals(aud.GetString(), expectedAudience, StringComparison.Ordinal);
        if (aud.ValueKind == JsonValueKind.Array)
            return aud.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && string.Equals(x.GetString(), expectedAudience, StringComparison.Ordinal));
        return false;
    }

    private static bool HasClaimValue(JsonElement payload, string claimName, string expectedValue)
    {
        if (string.IsNullOrWhiteSpace(claimName) || !payload.TryGetProperty(claimName, out var el)) return false;
        if (el.ValueKind == JsonValueKind.String)
            return string.Equals(el.GetString(), expectedValue, StringComparison.Ordinal);
        if (el.ValueKind == JsonValueKind.Array)
            return el.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && string.Equals(x.GetString(), expectedValue, StringComparison.Ordinal));
        return false;
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static string NormalizeIssuer(string iss) => iss.Trim().TrimEnd('/');

    public static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Base64UrlDecode(string input)
    {
        var s = input.Replace('-', '+').Replace('_', '/');
        s = (s.Length % 4) switch { 2 => s + "==", 3 => s + "=", 0 => s, _ => throw new FormatException("Invalid base64url.") };
        return Convert.FromBase64String(s);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Length; public nint Data; }
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptUnprotectData(ref Blob input, nint description, nint entropy, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint value);

    public static byte[] UnprotectDpapi(byte[] data)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI requires Windows.");
        var ptr = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, ptr, data.Length);
            var input = new Blob { Length = data.Length, Data = ptr };
            if (!CryptUnprotectData(ref input, 0, 0, 0, 0, 1, out var output))
                throw new InvalidOperationException("DPAPI unprotect failed for Shared Identity secret.");
            try
            {
                var result = new byte[output.Length];
                Marshal.Copy(output.Data, result, 0, result.Length);
                return result;
            }
            finally
            {
                Marshal.Copy(new byte[output.Length], 0, output.Data, output.Length);
                LocalFree(output.Data);
            }
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }
}

public sealed class SharedAccountDirectoryClient : ISharedAccountDirectory
{
    private readonly SharedIdentityConfig? _config;
    private readonly HttpClient _http;

    public bool IsConfigured => _config is not null && !string.IsNullOrWhiteSpace(_config.AccountSearchEndpoint);
    public string? UnavailableReason { get; }

    public SharedAccountDirectoryClient(SharedIdentityConfig? config, HttpMessageHandler? handler = null)
    {
        _config = config;
        _http = handler is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(10) } : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(10) };
        if (config is null)
            UnavailableReason = "Shared Identity 尚未完成 AI-SQG Client 設定。";
        else if (string.IsNullOrWhiteSpace(config.AccountSearchEndpoint))
            UnavailableReason = "Shared Identity 的員工帳號查詢 API 端點尚未確認或啟用（唯讀盤點所有常見查詢路徑皆回傳 404，不可假設 Scope 存在即代表 API 可用）。";
    }

    public async Task<ImmutableArray<SharedAccountRecord>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        if (!IsConfigured || _config is null)
            throw new InvalidOperationException(UnavailableReason ?? "員工帳號查詢 API 尚未啟用。");
        var q = (query ?? "").Trim();
        if (q.Length < 2)
            throw new ArgumentException("請至少輸入 2 個字元的公司帳號關鍵字。");

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["scope"] = _config.AccountSearchScope
        });
        using var tokReq = new HttpRequestMessage(HttpMethod.Post, _config.TokenEndpoint) { Content = form };
        tokReq.Headers.Authorization = SharedIdentityOidcProvider.BuildClientSecretBasicHeader(_config.ClientId, _config.ClientSecret);
        using var tokResp = await _http.SendAsync(tokReq, cancellationToken);
        if (!tokResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"無法取得帳號目錄查詢 Token（HTTP {(int)tokResp.StatusCode}）。");
        using var tokDoc = JsonDocument.Parse(await tokResp.Content.ReadAsStringAsync(cancellationToken));
        var accessToken = tokDoc.RootElement.TryGetProperty("access_token", out var at) && at.ValueKind == JsonValueKind.String
            ? at.GetString()! : throw new InvalidOperationException("Token 回應缺少 access_token。");

        var sep = _config.AccountSearchEndpoint!.Contains('?') ? "&" : "?";
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{_config.AccountSearchEndpoint}{sep}q={Uri.EscapeDataString(q)}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await _http.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"員工帳號查詢 API 失敗（HTTP {(int)resp.StatusCode}）。");

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cancellationToken));
        var items = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement
            : doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array ? arr : default;
        if (items.ValueKind != JsonValueKind.Array)
            return ImmutableArray<SharedAccountRecord>.Empty;

        var list = ImmutableArray.CreateBuilder<SharedAccountRecord>();
        foreach (var el in items.EnumerateArray())
        {
            string? Str(params string[] names)
            {
                foreach (var n in names)
                    if (el.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()))
                        return v.GetString()!.Trim();
                return null;
            }
            var sub = Str("subjectId", "sub", "id");
            var acct = Str("account", "username", "preferred_username", "userName");
            if (sub is null || acct is null) continue;
            var active = !el.TryGetProperty("isActive", out var ia) || ia.ValueKind != JsonValueKind.False;
            list.Add(new SharedAccountRecord(
                SubjectId: sub.StartsWith("csit:", StringComparison.Ordinal) ? sub : $"csit:{sub}",
                Account: acct,
                DisplayName: Str("displayName", "name") ?? acct,
                Department: Str("department"),
                Email: Str("email"),
                IsActive: active));
        }
        return list.ToImmutable();
    }
}
