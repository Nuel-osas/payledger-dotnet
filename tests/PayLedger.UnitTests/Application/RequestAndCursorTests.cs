using PayLedger.Application.Payments.CreatePayment;
using PayLedger.Application.Transactions;

namespace PayLedger.UnitTests.Application;

public sealed class RequestAndCursorTests
{
    [Fact]
    public void The_request_hash_ignores_formatting_but_not_values()
    {
        var a = RequestHasher.Hash(new CreatePaymentRequest { Amount = 1999, Currency = "USD", Description = "x" });
        var same = RequestHasher.Hash(new CreatePaymentRequest { Description = "x", Currency = "USD", Amount = 1999 });
        var otherAmount = RequestHasher.Hash(new CreatePaymentRequest { Amount = 2000, Currency = "USD", Description = "x" });
        var noDescription = RequestHasher.Hash(new CreatePaymentRequest { Amount = 1999, Currency = "USD" });

        Assert.Equal(a, same);
        Assert.NotEqual(a, otherAmount);
        Assert.NotEqual(a, noDescription);
        Assert.Matches("^[0-9a-f]{64}$", a);
    }

    [Fact]
    public void A_cursor_round_trips_exactly()
    {
        var cursor = new TransactionCursor(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero).AddTicks(1234560), 42);

        Assert.True(TransactionCursor.TryDecode(cursor.Encode(), out var decoded));
        Assert.Equal(cursor, decoded);
        Assert.DoesNotContain('=', cursor.Encode());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("%%%")]
    [InlineData("djk6MTox")] // "v9:1:1"
    [InlineData("djE6MTow")] // "v1:1:0" (ids start at 1)
    public void Malformed_cursors_are_rejected(string? value) =>
        Assert.False(TransactionCursor.TryDecode(value, out _));
}
