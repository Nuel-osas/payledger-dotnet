using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using PayLedger.Application.Abstractions;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the real API in memory against a fresh database per test: a temporary SQLite file by default,
/// or a throwaway PostgreSQL database when PAYLEDGER_TEST_POSTGRES holds a server connection string
/// (for example "Host=localhost;Port=5432;Username=postgres;Password=postgres").
/// The clock and the outbound provider are replaced with fakes; everything else is production code.
/// </summary>
public sealed class PayLedgerApiFactory : WebApplicationFactory<Program>
{
    public const string WebhookSecret = "integration-test-webhook-secret-0123456789";
    public const string AcmeKey = "test_key_acme";
    public const string AcmeMerchant = "merchant_acme";
    public const string GlobexKey = "test_key_globex";
    public const string GlobexMerchant = "merchant_globex";

    private static readonly string? PostgresServer = Environment.GetEnvironmentVariable("PAYLEDGER_TEST_POSTGRES");

    private readonly string _databaseName = $"payledger_test_{Guid.NewGuid():N}";

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    public FakePaymentProviderClient Provider { get; } = new();

    public static bool UsesPostgres => !string.IsNullOrWhiteSpace(PostgresServer);

    private string SqlitePath => Path.Combine(Path.GetTempPath(), $"{_databaseName}.db");

    public HttpClient CreateMerchantClient(string apiKey)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        return client;
    }

    /// <summary>Runs <paramref name="work"/> against the app's own database in a fresh scope.</summary>
    public async Task<T> WithDbAsync<T>(Func<LedgerDbContext, Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var scope = Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<LedgerDbContext>());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        if (UsesPostgres)
        {
            builder.UseSetting("Database:Provider", "Postgres");
            builder.UseSetting("ConnectionStrings:Ledger", $"{PostgresServer};Database={_databaseName}");
        }
        else
        {
            builder.UseSetting("Database:Provider", "Sqlite");
            builder.UseSetting("ConnectionStrings:Ledger", $"Data Source={SqlitePath}");
        }

        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Submission:Enabled", "false");
        builder.UseSetting("Swagger:Enabled", "true");
        builder.UseSetting("Provider:BaseUrl", "http://provider.invalid/");
        builder.UseSetting("Webhooks:Secret", WebhookSecret);
        builder.UseSetting("Authentication:ApiKeys:0:MerchantId", AcmeMerchant);
        builder.UseSetting("Authentication:ApiKeys:0:KeyHash", Sha256Hex(AcmeKey));
        builder.UseSetting("Authentication:ApiKeys:1:MerchantId", GlobexMerchant);
        builder.UseSetting("Authentication:ApiKeys:1:KeyHash", Sha256Hex(GlobexKey));
        builder.UseSetting("Logging:LogLevel:Default", "Warning");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            services.RemoveAll<IPaymentProviderClient>();
            services.AddSingleton<IPaymentProviderClient>(Provider);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        if (UsesPostgres)
        {
            NpgsqlConnection.ClearAllPools();
            await WithDbAsync(db => db.Database.EnsureDeletedAsync());
        }

        await base.DisposeAsync();

        if (!UsesPostgres)
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                File.Delete(SqlitePath + suffix);
            }
        }
    }

    private static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
