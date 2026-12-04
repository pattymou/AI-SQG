using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using AI.SQG.Adapters.Disabled;

namespace AI.SQG.Host;

/// <summary>
/// Hot-reloads the DEV HTTPS leaf certificate from DPAPI-protected PFX when renewed on disk.
/// Keeps the last known-good certificate if a reload fails, while exposing explicit error & 60-day warnings via /health.
/// </summary>
public sealed class DevHttpsCertProvider
{
    private readonly string _certPath;
    private readonly string _pwdPath;
    private readonly string _rootCerPath;
    private readonly string _statusJsonPath;
    private readonly object _gate = new();
    private X509Certificate2 _current;
    private DateTime _lastWriteUtc;
    private DateTimeOffset _lastCheckedUtc;
    private string? _lastReloadError;

    public DevHttpsCertProvider(string certPath, string pwdDpapiPath, string rootCerPath, string statusJsonPath)
    {
        _certPath = certPath;
        _pwdPath = pwdDpapiPath;
        _rootCerPath = rootCerPath;
        _statusJsonPath = statusJsonPath;
        _current = LoadFromDisk();
        _lastWriteUtc = File.GetLastWriteTimeUtc(_certPath);
        _lastCheckedUtc = DateTimeOffset.UtcNow;
    }

    public X509Certificate2 GetCertificate()
    {
        var now = DateTimeOffset.UtcNow;
        if ((now - _lastCheckedUtc) < TimeSpan.FromSeconds(5))
            return _current;

        lock (_gate)
        {
            if ((DateTimeOffset.UtcNow - _lastCheckedUtc) < TimeSpan.FromSeconds(5))
                return _current;
            _lastCheckedUtc = DateTimeOffset.UtcNow;
            try
            {
                if (!File.Exists(_certPath) || !File.Exists(_pwdPath))
                {
                    _lastReloadError = "HTTPS certificate or DPAPI password file missing on disk; retaining last known-good certificate.";
                    return _current;
                }
                var mtime = File.GetLastWriteTimeUtc(_certPath);
                if (mtime != _lastWriteUtc || _lastReloadError is not null)
                {
                    var next = LoadFromDisk();
                    _current = next;
                    _lastWriteUtc = mtime;
                    _lastReloadError = null;
                }
            }
            catch (Exception ex)
            {
                // Retain last known-good certificate so HTTPS never goes down, and record explicit warning.
                _lastReloadError = $"Certificate hot-reload failed ({ex.GetType().Name}); retaining last known-good certificate.";
            }
            return _current;
        }
    }

    public DateTimeOffset ExpiresAtUtc => new DateTimeOffset(GetCertificate().NotAfter.ToUniversalTime(), TimeSpan.Zero);
    public int DaysRemaining => Math.Max(0, (int)Math.Floor((ExpiresAtUtc - DateTimeOffset.UtcNow).TotalDays));
    public bool NeedsRenewalWarning => DaysRemaining <= 60;
    public string Thumbprint => GetCertificate().Thumbprint;
    public string? LastReloadError { get { GetCertificate(); return _lastReloadError; } }

    public (string? ExpiresAt, int? DaysRemaining, bool Warning) GetRootCaInfo()
    {
        try
        {
            if (!File.Exists(_rootCerPath)) return (null, null, true);
            using var root = X509CertificateLoader.LoadCertificateFromFile(_rootCerPath);
            var exp = new DateTimeOffset(root.NotAfter.ToUniversalTime(), TimeSpan.Zero);
            var days = Math.Max(0, (int)Math.Floor((exp - DateTimeOffset.UtcNow).TotalDays));
            return (exp.ToString("yyyy-MM-dd"), days, days <= 60);
        }
        catch
        {
            return (null, null, true);
        }
    }

    public string GetRenewalTaskStatus()
    {
        try
        {
            if (!File.Exists(_statusJsonPath)) return "unknown";
            using var doc = JsonDocument.Parse(File.ReadAllText(_statusJsonPath, Encoding.UTF8));
            if (doc.RootElement.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String)
                return st.GetString() ?? "unknown";
            if (doc.RootElement.TryGetProperty("autoRenewCapable", out var ar) && ar.ValueKind == JsonValueKind.True)
                return "ok";
            return "not-initialized";
        }
        catch
        {
            return "status-read-error";
        }
    }

    private X509Certificate2 LoadFromDisk()
    {
        var pfxPwd = Encoding.UTF8.GetString(SharedIdentityOidcProvider.UnprotectDpapi(File.ReadAllBytes(_pwdPath))).Trim();
        return X509CertificateLoader.LoadPkcs12FromFile(_certPath, pfxPwd);
    }
}
