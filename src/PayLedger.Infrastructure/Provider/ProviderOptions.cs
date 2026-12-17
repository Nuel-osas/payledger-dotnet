namespace PayLedger.Infrastructure.Provider;

/// <summary>"Provider" section: where the upstream payment provider lives and how hard to try.</summary>
public sealed class ProviderOptions
{
    public const string SectionName = "Provider";

    /// <summary>Absolute base URL, ending with a slash.</summary>
    public Uri? BaseUrl { get; set; }

    /// <summary>Budget for one call including every retry. The outer bound.</summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Budget for a single attempt.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public int MaxRetryAttempts { get; set; } = 3;

    /// <summary>First retry delay; later ones grow exponentially, with jitter.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Open the circuit when at least this share of calls in the window failed...</summary>
    public double CircuitFailureRatio { get; set; } = 0.5;

    /// <summary>...and the window saw at least this many calls.</summary>
    public int CircuitMinimumThroughput { get; set; } = 10;

    public TimeSpan CircuitSamplingDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long the circuit stays open, failing fast, before it lets one trial call through.</summary>
    public TimeSpan CircuitBreakDuration { get; set; } = TimeSpan.FromSeconds(15);
}
