namespace PayLedger.Infrastructure.Persistence;

/// <summary>"Database" section. The connection string itself is ConnectionStrings:Ledger.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public const string ConnectionStringName = "Ledger";

    /// <summary>Sqlite (default) or Postgres.</summary>
    public DatabaseProvider Provider { get; set; } = DatabaseProvider.Sqlite;

    /// <summary>
    /// Apply pending migrations when the app starts. Convenient locally and in tests; in production,
    /// run migrations as a separate deployment step instead.
    /// </summary>
    public bool MigrateOnStartup { get; set; }
}

public enum DatabaseProvider
{
    Sqlite,
    Postgres,
}
