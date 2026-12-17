namespace PayLedger.Application.Common;

public static class TimeProviderExtensions
{
    /// <summary>
    /// The current UTC time truncated to whole microseconds, the precision PostgreSQL keeps.
    /// Truncating up front means a timestamp read back from the database equals the one written,
    /// which keeps stored idempotent responses and pagination cursors exact on every provider.
    /// </summary>
    public static DateTimeOffset GetUtcNowMicroseconds(this TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow();
        return new DateTimeOffset(now.UtcTicks - (now.UtcTicks % 10), TimeSpan.Zero);
    }
}
