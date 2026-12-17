using System.Diagnostics;
using Microsoft.AspNetCore.Http.Json;
using PayLedger.Api.Authentication;
using PayLedger.Api.Endpoints;
using PayLedger.Api.Errors;
using PayLedger.Api.OpenApi;
using PayLedger.Application;
using PayLedger.Application.Common;
using PayLedger.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddApplication()
    .AddInfrastructure(builder.Configuration);

// One JSON contract for minimal APIs and for Swagger's schema generation.
builder.Services.Configure<JsonOptions>(o => LedgerJson.Configure(o.SerializerOptions));
builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => LedgerJson.Configure(o.JsonSerializerOptions));

// Malformed JSON and bad parameters throw in every environment, so they reach the exception handler
// and come back as problem details instead of an empty 400.
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);

builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = context =>
{
    context.ProblemDetails.Instance ??= $"{context.HttpContext.Request.Method} {context.HttpContext.Request.Path}";
    context.ProblemDetails.Extensions["traceId"] = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;
});
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services
    .AddAuthentication(ApiKeyAuthenticationOptions.Scheme)
    .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(
        ApiKeyAuthenticationOptions.Scheme,
        o => builder.Configuration.GetSection("Authentication").Bind(o));
builder.Services.AddAuthorization();

builder.Services.AddPayLedgerSwagger();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI(o => o.DocumentTitle = "PayLedger API");
}

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health").AllowAnonymous();

var v1 = app.MapGroup("/api/v1");
v1.MapPaymentEndpoints();
v1.MapTransactionEndpoints();
v1.MapWebhookEndpoints();

if (app.Configuration.GetValue<bool>("FakeProvider:Enabled"))
{
    app.MapFakeProvider();
}

await app.Services.InitialiseDatabaseAsync();
await app.RunAsync();

/// <summary>Entry point; public so WebApplicationFactory can host the app in tests.</summary>
public partial class Program
{
}
