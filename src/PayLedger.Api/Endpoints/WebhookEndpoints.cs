using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PayLedger.Application.Webhooks;

namespace PayLedger.Api.Endpoints;

public static class WebhookEndpoints
{
    public static RouteGroupBuilder MapWebhookEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapPost("/webhooks/provider", ReceiveProviderWebhook)
            .WithTags("Webhooks")
            .WithName(nameof(ReceiveProviderWebhook))
            .AllowAnonymous()
            .Accepts<ProviderWebhookEvent>("application/json")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge);

        return api;
    }

    /// <summary>Receive a payment-provider webhook.</summary>
    /// <remarks>
    /// Authenticated by an HMAC-SHA256 signature, not an API key. The header is
    /// <c>Provider-Signature: t=&lt;unix seconds&gt;,v1=&lt;hex&gt;</c> where v1 = HMAC(secret, "{t}." + raw body),
    /// and t must be within 5 minutes of now. Each event id is processed once; repeats return
    /// <c>duplicate</c>. Late statuses (for example processing after succeeded) are acknowledged as
    /// <c>ignored</c> and never move a payment backwards.
    /// </remarks>
    /// <param name="signature">The provider's signature header.</param>
    /// <param name="request">Read as raw bytes: the signature covers the exact body received.</param>
    /// <param name="handler">Application handler.</param>
    /// <param name="options">Webhook settings (body size limit).</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="200">The event was processed, or recognised as a duplicate. See <c>outcome</c>.</response>
    /// <response code="401">Missing, invalid or expired signature.</response>
    /// <response code="404">The payment does not exist (nothing is recorded, so a redelivery can succeed later).</response>
    internal static async Task<Ok<WebhookResult>> ReceiveProviderWebhook(
        [FromHeader(Name = WebhookSignatureVerifier.HeaderName)] string? signature,
        HttpRequest request,
        ProcessWebhookHandler handler,
        IOptions<WebhookOptions> options,
        CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(request, options.Value.MaxBodyBytes, cancellationToken);
        return TypedResults.Ok(await handler.HandleAsync(signature, body, cancellationToken));
    }

    /// <summary>Reads the raw body, refusing anything over <paramref name="maxBytes"/> without buffering it.</summary>
    private static async Task<byte[]> ReadBodyAsync(HttpRequest request, int maxBytes, CancellationToken cancellationToken)
    {
        if (request.ContentLength > maxBytes)
        {
            throw new BadHttpRequestException("The webhook body is too large.", StatusCodes.Status413PayloadTooLarge);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new BadHttpRequestException("The webhook body is too large.", StatusCodes.Status413PayloadTooLarge);
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
