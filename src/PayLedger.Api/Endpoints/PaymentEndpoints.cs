using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PayLedger.Api.Authentication;
using PayLedger.Application.Payments;
using PayLedger.Application.Payments.CreatePayment;

namespace PayLedger.Api.Endpoints;

public static class PaymentEndpoints
{
    public const string ReplayedHeader = "Idempotent-Replayed";

    public static RouteGroupBuilder MapPaymentEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var payments = api.MapGroup("/payments").WithTags("Payments").RequireAuthorization();

        payments.MapPost("/", CreatePayment)
            .WithName(nameof(CreatePayment))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);

        payments.MapGet("/{id:guid}", GetPayment)
            .WithName(nameof(GetPayment))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return api;
    }

    /// <summary>Create a payment (idempotent).</summary>
    /// <remarks>
    /// Requires an <c>Idempotency-Key</c> header, unique per payment. Retrying with the same key and the
    /// same body returns the original response with <c>Idempotent-Replayed: true</c> and creates nothing.
    /// The same key with a different body is rejected with 409. Keys are scoped to the merchant.
    /// The payment starts as <c>pending</c>; a background worker submits it to the provider and webhooks
    /// move it forward.
    /// </remarks>
    /// <param name="idempotencyKey">Client-chosen key, at most 255 printable ASCII characters. A UUID works well.</param>
    /// <param name="request">The payment to create.</param>
    /// <param name="user">The authenticated merchant.</param>
    /// <param name="handler">Application handler.</param>
    /// <param name="response">Used to set the replay header.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="201">The payment was created, or this is a replay of the request that created it.</response>
    /// <response code="400">Missing Idempotency-Key header or invalid body.</response>
    /// <response code="409">The Idempotency-Key was already used with a different body.</response>
    internal static async Task<Created<PaymentResponse>> CreatePayment(
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CreatePaymentRequest request,
        ClaimsPrincipal user,
        CreatePaymentHandler handler,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new CreatePaymentCommand(user.GetMerchantId(), idempotencyKey ?? string.Empty, request),
            cancellationToken);

        if (result.Replayed)
        {
            response.Headers[ReplayedHeader] = "true";
        }

        return TypedResults.Created($"/api/v1/payments/{result.Payment.Id}", result.Payment);
    }

    /// <summary>Get a payment.</summary>
    /// <remarks>Only the authenticated merchant's own payments are visible; anything else is 404.</remarks>
    /// <param name="id">The payment id returned when it was created.</param>
    /// <param name="user">The authenticated merchant.</param>
    /// <param name="handler">Application handler.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="200">The payment.</response>
    /// <response code="404">No such payment for this merchant.</response>
    internal static async Task<Ok<PaymentResponse>> GetPayment(
        Guid id,
        ClaimsPrincipal user,
        GetPaymentHandler handler,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(user.GetMerchantId(), id, cancellationToken));
}
