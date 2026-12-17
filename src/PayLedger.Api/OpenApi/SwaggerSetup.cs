using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi.Models;
using PayLedger.Api.Authentication;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace PayLedger.Api.OpenApi;

internal static class SwaggerSetup
{
    public static IServiceCollection AddPayLedgerSwagger(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "PayLedger API",
                Version = "v1",
                Description =
                    "Payments and an append-only transaction ledger. Idempotent payment creation, " +
                    "HMAC-signed provider webhooks, keyset-paginated history. Amounts are integers in minor units (cents).",
            });

            // XML docs from the API (endpoint summaries) and Application (request/response schemas).
            foreach (var assembly in new[] { typeof(Program).Assembly, typeof(Application.DependencyInjection).Assembly, typeof(Domain.Payments.Payment).Assembly })
            {
                var xml = Path.Combine(AppContext.BaseDirectory, $"{assembly.GetName().Name}.xml");
                if (File.Exists(xml))
                {
                    options.IncludeXmlComments(xml);
                }
            }

            options.AddSecurityDefinition(ApiKeyAuthenticationOptions.Scheme, new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = ApiKeyAuthenticationOptions.HeaderName,
                Description = "Merchant API key. Development keys: dev_key_acme, dev_key_globex.",
            });
            options.OperationFilter<ApiKeyRequirementFilter>();
        });

        return services;
    }

    /// <summary>Marks only the endpoints that require authorization (not the webhook) as needing the API key.</summary>
    private sealed class ApiKeyRequirementFilter : IOperationFilter
    {
        public void Apply(OpenApiOperation operation, OperationFilterContext context)
        {
            var metadata = context.ApiDescription.ActionDescriptor.EndpointMetadata;
            if (!metadata.OfType<IAuthorizeData>().Any() || metadata.OfType<IAllowAnonymous>().Any())
            {
                return;
            }

            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecurityScheme
                {
                    Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = ApiKeyAuthenticationOptions.Scheme },
                }] = [],
            });
        }
    }
}
