using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace PayLedger.Api.Authentication;

/// <summary>One accepted API key. Only the SHA-256 of the key is configured, never the key itself.</summary>
public sealed class ApiKeyEntry
{
    public string MerchantId { get; set; } = string.Empty;

    /// <summary>Lower- or upper-case hex SHA-256 of the API key.</summary>
    public string KeyHash { get; set; } = string.Empty;
}

public sealed class ApiKeyAuthenticationOptions : AuthenticationSchemeOptions
{
    public const string Scheme = "ApiKey";
    public const string HeaderName = "X-Api-Key";

    public IList<ApiKeyEntry> ApiKeys { get; } = [];
}

/// <summary>
/// Authenticates a merchant by the <c>X-Api-Key</c> header and puts its merchant id in a claim.
/// Every merchant-scoped query reads the merchant from this claim, never from the request body.
/// </summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<ApiKeyAuthenticationOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<ApiKeyAuthenticationOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(ApiKeyAuthenticationOptions.HeaderName, out var values))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        if (values.Count != 1 || string.IsNullOrEmpty(values[0]))
        {
            return Task.FromResult(AuthenticateResult.Fail("Send exactly one API key."));
        }

        Span<byte> presented = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(values[0]!), presented);

        // Compare hashes in constant time, and check every entry so timing does not reveal which one matched.
        string? merchantId = null;
        foreach (var entry in Options.ApiKeys)
        {
            if (entry.KeyHash.Length == SHA256.HashSizeInBytes * 2
                && entry.KeyHash.All(Uri.IsHexDigit)
                && CryptographicOperations.FixedTimeEquals(presented, Convert.FromHexString(entry.KeyHash)))
            {
                merchantId ??= entry.MerchantId;
            }
        }

        if (string.IsNullOrEmpty(merchantId))
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
        }

        var identity = new ClaimsIdentity([new Claim(MerchantClaims.MerchantId, merchantId)], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = $"{ApiKeyAuthenticationOptions.Scheme} header=\"{ApiKeyAuthenticationOptions.HeaderName}\"";
        return base.HandleChallengeAsync(properties);
    }
}

public static class MerchantClaims
{
    public const string MerchantId = "merchant_id";

    public static string GetMerchantId(this ClaimsPrincipal user) =>
        user?.FindFirstValue(MerchantId)
        ?? throw new InvalidOperationException("The request is not authenticated as a merchant.");
}
