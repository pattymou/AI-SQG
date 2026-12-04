using System.Collections.Immutable;

namespace AI.SQG.Adapters.Abstractions;

public sealed record SharedIdentityConfig(
    string Issuer,
    string AuthorizationEndpoint,
    string TokenEndpoint,
    string EndSessionEndpoint,
    string JwksUri,
    string ClientId,
    string ClientSecret,
    string CallbackUri,
    string PostLogoutRedirectUri,
    ImmutableArray<string> Scopes,
    string? AccountSearchEndpoint = null,
    string AccountSearchScope = "identity.accounts.read",
    string AdminClaimType = "csit_roles",
    string AdminClaimValue = "Admin");

public sealed record SharedIdentityStatus(
    bool IsConfigured,
    string Mode,
    string? Issuer,
    string? CallbackUri,
    bool AccountSearchConfigured,
    ImmutableArray<string> BlockingItems);

public sealed record OidcAuthorizeRequest(
    string AuthorizeUrl,
    string State,
    string Nonce,
    string CodeVerifier);

public sealed record VerifiedSharedUser(
    string SubjectId,
    string Account,
    string DisplayName,
    string? Email,
    bool IsSharedIdentityAdmin,
    string Issuer,
    string? IdTokenHint,
    ImmutableDictionary<string, string> Claims);

public sealed record SharedAccountRecord(
    string SubjectId,
    string Account,
    string DisplayName,
    string? Department,
    string? Email,
    bool IsActive);

public interface ISharedIdentityProvider
{
    SharedIdentityStatus Status { get; }
    OidcAuthorizeRequest CreateAuthorizeRequest();
    Task<VerifiedSharedUser> ExchangeAndVerifyAsync(string code, string codeVerifier, string expectedNonce, CancellationToken cancellationToken);
    string? BuildLogoutUrl(string? idTokenHint);
}

public interface ISharedAccountDirectory
{
    bool IsConfigured { get; }
    string? UnavailableReason { get; }
    Task<ImmutableArray<SharedAccountRecord>> SearchAsync(string query, CancellationToken cancellationToken);
}
