namespace PayLedger.Application.Payments.Submission;

/// <summary>Settings for the background worker that sends pending payments to the provider ("Submission" section).</summary>
public sealed class SubmissionOptions
{
    public const string SectionName = "Submission";

    /// <summary>Run the background worker. Off in tests, where the processor is driven directly.</summary>
    public bool Enabled { get; set; } = true;

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Payments sent per poll. Bounds the work, and the provider load, of one pass.</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>After this many failed attempts a payment stays pending and is no longer retried automatically.</summary>
    public int MaxAttempts { get; set; } = 10;

    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(5);

    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromMinutes(10);
}
