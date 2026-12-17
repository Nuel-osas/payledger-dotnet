namespace PayLedger.Api.Endpoints;

/// <summary>
/// A stand-in for the payment provider, mapped only when FakeProvider:Enabled is true (Development).
/// It lets the full flow run on one machine: create a payment, the worker submits it here, and you
/// send the webhook yourself. It is not part of the API surface.
/// </summary>
public static class FakeProviderEndpoints
{
    public static IEndpointRouteBuilder MapFakeProvider(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapPost("/fake-provider/v1/payments", (HttpRequest request) =>
            {
                var key = request.Headers["Idempotency-Key"].ToString();
                return Results.Ok(new { id = $"prov_{(key.Length >= 12 ? key[..12] : key)}", status = "processing" });
            })
            .ExcludeFromDescription()
            .AllowAnonymous();

        return app;
    }
}
