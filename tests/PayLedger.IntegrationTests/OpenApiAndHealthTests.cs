using System.Net;
using System.Text.Json;
using PayLedger.IntegrationTests.Infrastructure;

namespace PayLedger.IntegrationTests;

public sealed class OpenApiAndHealthTests : ApiTestBase
{
    [Fact]
    public async Task Health_reports_the_database_healthy()
    {
        using var client = Factory.CreateClient();
        using var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_openapi_document_carries_xml_docs_headers_and_security()
    {
        using var client = Factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var paths = document.RootElement.GetProperty("paths");

        var create = paths.GetProperty("/api/v1/payments").GetProperty("post");
        Assert.Equal("Create a payment (idempotent).", create.GetProperty("summary").GetString());
        Assert.Contains(create.GetProperty("parameters").EnumerateArray(), p => p.GetProperty("name").GetString() == "Idempotency-Key");
        Assert.True(create.TryGetProperty("security", out _));
        Assert.True(create.GetProperty("responses").TryGetProperty("409", out _));

        var webhook = paths.GetProperty("/api/v1/webhooks/provider").GetProperty("post");
        Assert.Contains(webhook.GetProperty("parameters").EnumerateArray(), p => p.GetProperty("name").GetString() == "Provider-Signature");
        Assert.False(webhook.TryGetProperty("security", out _)); // Signed, not API-key authenticated.
    }
}
