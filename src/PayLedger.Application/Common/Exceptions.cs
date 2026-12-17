namespace PayLedger.Application.Common;

/// <summary>The requested resource does not exist, or belongs to another merchant. Maps to 404.</summary>
public sealed class NotFoundException(string resource, object key)
    : Exception($"{resource} '{key}' was not found.")
{
    public string Resource { get; } = resource;
}

/// <summary>The request conflicts with the current state of the server. Maps to 409.</summary>
public sealed class ConflictException(string title, string detail, Exception? innerException = null)
    : Exception(detail, innerException)
{
    public string Title { get; } = title;
}

/// <summary>A webhook failed signature or timestamp verification. Maps to 401.</summary>
public sealed class WebhookVerificationException(string reason) : Exception(reason);
