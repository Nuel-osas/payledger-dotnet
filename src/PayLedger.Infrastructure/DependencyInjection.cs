using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLedger.Application.Abstractions;
using PayLedger.Application.Payments.Submission;
using PayLedger.Application.Webhooks;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Provider;

namespace PayLedger.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // Options: bound from configuration and validated at startup, so a missing secret or URL
        // stops the app instead of failing on the first request.
        services.AddOptions<DatabaseOptions>().Bind(configuration.GetSection(DatabaseOptions.SectionName));

        services.AddOptions<WebhookOptions>()
            .Bind(configuration.GetSection(WebhookOptions.SectionName))
            .Validate(o => o.Secret.Length >= 32, "Webhooks:Secret must be set to at least 32 characters.")
            .Validate(o => o.ToleranceSeconds is > 0 and <= 3600, "Webhooks:ToleranceSeconds must be between 1 and 3600.")
            .Validate(o => o.MaxBodyBytes is > 0 and <= 1024 * 1024, "Webhooks:MaxBodyBytes must be between 1 byte and 1 MiB.")
            .ValidateOnStart();

        services.AddOptions<ProviderOptions>()
            .Bind(configuration.GetSection(ProviderOptions.SectionName))
            .Validate(o => o.BaseUrl is { IsAbsoluteUri: true }, "Provider:BaseUrl must be an absolute URL.")
            .Validate(o => o.AttemptTimeout > TimeSpan.Zero && o.TotalTimeout >= o.AttemptTimeout, "Provider timeouts must be positive, total >= attempt.")
            .ValidateOnStart();

        services.AddOptions<SubmissionOptions>()
            .Bind(configuration.GetSection(SubmissionOptions.SectionName))
            .Validate(o => o.BatchSize is > 0 and <= 500, "Submission:BatchSize must be between 1 and 500.")
            .Validate(o => o.PollInterval > TimeSpan.Zero, "Submission:PollInterval must be positive.")
            .ValidateOnStart();

        AddDatabase(services, configuration);

        services.AddPaymentProviderClient();
        if (configuration.GetSection(SubmissionOptions.SectionName).GetValue(nameof(SubmissionOptions.Enabled), defaultValue: true))
        {
            services.AddHostedService<PaymentSubmissionWorker>();
        }

        services.AddHealthChecks().AddDbContextCheck<LedgerDbContext>("database");

        return services;
    }

    /// <summary>Applies migrations when Database:MigrateOnStartup is true.</summary>
    public static async Task InitialiseDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        if (!options.MigrateOnStartup)
        {
            return;
        }

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
        await db.Database.MigrateAsync(cancellationToken);
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(DependencyInjection))
            .LogInformation("Database migrated ({Provider})", options.Provider);
    }

    private static void AddDatabase(IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>() ?? new DatabaseOptions();
        var connectionString = configuration.GetConnectionString(DatabaseOptions.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException($"ConnectionStrings:{DatabaseOptions.ConnectionStringName} is not configured.");
        }

        switch (options.Provider)
        {
            case DatabaseProvider.Sqlite:
                services.AddDbContext<LedgerDbContext, SqliteLedgerDbContext>(o => o.UseSqlite(connectionString));
                break;
            case DatabaseProvider.Postgres:
                services.AddDbContext<LedgerDbContext, PostgresLedgerDbContext>(o => o.UseNpgsql(connectionString));
                break;
            default:
                throw new InvalidOperationException($"Unsupported Database:Provider '{options.Provider}'. Use Sqlite or Postgres.");
        }

        services.AddScoped<ILedgerDbContext>(sp => sp.GetRequiredService<LedgerDbContext>());
        services.AddSingleton<IDbExceptionClassifier, DbExceptionClassifier>();
    }
}
