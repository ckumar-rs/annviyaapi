using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace ECommerce.Services;

public interface ISocialAuthIdTokenVerifier
{
    Task<(bool Ok, string? Subject, string? Email, string? Name, string? Error)> VerifyGoogleAsync(
        string idToken, string clientId, CancellationToken ct = default);

    Task<(bool Ok, string? Subject, string? Email, string? Name, string? Error)> VerifyAppleAsync(
        string idToken, string clientId, CancellationToken ct = default);
}

public class SocialAuthIdTokenVerifier : ISocialAuthIdTokenVerifier
{
    private static readonly SemaphoreSlim GoogleLock = new(1, 1);
    private static readonly SemaphoreSlim AppleLock = new(1, 1);
    private static OpenIdConnectConfiguration? _googleConfig;
    private static OpenIdConnectConfiguration? _appleConfig;

    private readonly IHttpClientFactory _httpClientFactory;

    public SocialAuthIdTokenVerifier(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public Task<(bool Ok, string? Subject, string? Email, string? Name, string? Error)> VerifyGoogleAsync(
        string idToken, string clientId, CancellationToken ct = default) =>
        VerifyAsync(
            idToken,
            clientId,
            issuer: "https://accounts.google.com",
            alternateIssuer: "accounts.google.com",
            metadataAddress: "https://accounts.google.com/.well-known/openid-configuration",
            GoogleLock,
            () => _googleConfig,
            c => _googleConfig = c,
            ct);

    public Task<(bool Ok, string? Subject, string? Email, string? Name, string? Error)> VerifyAppleAsync(
        string idToken, string clientId, CancellationToken ct = default) =>
        VerifyAsync(
            idToken,
            clientId,
            issuer: "https://appleid.apple.com",
            alternateIssuer: null,
            metadataAddress: "https://appleid.apple.com/.well-known/openid-configuration",
            AppleLock,
            () => _appleConfig,
            c => _appleConfig = c,
            ct);

    private async Task<(bool Ok, string? Subject, string? Email, string? Name, string? Error)> VerifyAsync(
        string idToken,
        string clientId,
        string issuer,
        string? alternateIssuer,
        string metadataAddress,
        SemaphoreSlim gate,
        Func<OpenIdConnectConfiguration?> getCached,
        Action<OpenIdConnectConfiguration> setCached,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idToken))
        {
            return (false, null, null, null, "ID token is required.");
        }

        if (string.IsNullOrWhiteSpace(clientId))
        {
            return (false, null, null, null, "OAuth client id is not configured.");
        }

        try
        {
            var config = await GetConfigurationAsync(metadataAddress, gate, getCached, setCached, ct);
            var parameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuers = alternateIssuer == null
                    ? new[] { issuer }
                    : new[] { issuer, alternateIssuer },
                ValidateAudience = true,
                ValidAudience = clientId,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKeys = config.SigningKeys,
                NameClaimType = "name",
                ClockSkew = TimeSpan.FromMinutes(2),
            };

            var handler = new JwtSecurityTokenHandler();
            var principal = handler.ValidateToken(idToken, parameters, out _);
            var subject = principal.FindFirstValue(ClaimTypes.NameIdentifier)
                          ?? principal.FindFirstValue("sub");
            var email = principal.FindFirstValue(ClaimTypes.Email)
                        ?? principal.FindFirstValue("email");
            var name = principal.FindFirstValue(ClaimTypes.Name)
                       ?? principal.FindFirstValue("name")
                       ?? email?.Split('@')[0]
                       ?? "User";

            if (string.IsNullOrWhiteSpace(subject))
            {
                return (false, null, null, null, "Token missing subject.");
            }

            if (string.IsNullOrWhiteSpace(email))
            {
                return (false, null, null, null, "Token missing email. Ensure email scope is requested.");
            }

            return (true, subject, email, name, null);
        }
        catch (Exception ex)
        {
            return (false, null, null, null, $"Invalid ID token: {ex.Message}");
        }
    }

    private async Task<OpenIdConnectConfiguration> GetConfigurationAsync(
        string metadataAddress,
        SemaphoreSlim gate,
        Func<OpenIdConnectConfiguration?> getCached,
        Action<OpenIdConnectConfiguration> setCached,
        CancellationToken ct)
    {
        var cached = getCached();
        if (cached != null)
        {
            return cached;
        }

        await gate.WaitAsync(ct);
        try
        {
            cached = getCached();
            if (cached != null)
            {
                return cached;
            }

            var http = _httpClientFactory.CreateClient();
            var retriever = new HttpDocumentRetriever(http) { RequireHttps = true };
            var manager = new ConfigurationManager<OpenIdConnectConfiguration>(
                metadataAddress,
                new OpenIdConnectConfigurationRetriever(),
                retriever);
            var config = await manager.GetConfigurationAsync(ct);
            setCached(config);
            return config;
        }
        finally
        {
            gate.Release();
        }
    }
}
