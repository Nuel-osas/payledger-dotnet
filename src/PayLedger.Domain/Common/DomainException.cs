namespace PayLedger.Domain.Common;

/// <summary>A domain rule was broken. Input validation should normally catch these first.</summary>
public sealed class DomainException(string message) : Exception(message);
