using System.Text.Json;
using System.Text.Json.Serialization;

namespace PayLedger.Application.Common;

/// <summary>
/// The one JSON contract used for HTTP responses, stored idempotent responses and webhook payloads:
/// camelCase properties and snake_case enum strings ("succeeded", "already_applied").
/// </summary>
public static class LedgerJson
{
    public static JsonSerializerOptions Options { get; } = Configure(new JsonSerializerOptions(JsonSerializerDefaults.Web));

    public static JsonSerializerOptions Configure(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
        return options;
    }
}
