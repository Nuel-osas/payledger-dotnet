namespace PayLedger.Application.Webhooks;

/// <summary>Settings for verifying provider webhooks ("Webhooks" section).</summary>
public sealed class WebhookOptions
{
    public const string SectionName = "Webhooks";

    /// <summary>The shared HMAC secret. Required; the app refuses to start without one of at least 32 characters.</summary>
    public string Secret { get; set; } = string.Empty;

    /// <summary>How far a signature's timestamp may be from now, either way. Bounds the replay window.</summary>
    public int ToleranceSeconds { get; set; } = 300;

    /// <summary>Largest webhook body accepted. Larger bodies are refused with 413 before any hashing.</summary>
    public int MaxBodyBytes { get; set; } = 64 * 1024;
}
