using System.Globalization;
using System.Text;

namespace PayLedger.Application.Transactions;

/// <summary>
/// An opaque keyset cursor: the (CreatedAt, Id) of the last row on the previous page.
/// </summary>
/// <remarks>
/// The next page is "rows strictly after this key in (CreatedAt DESC, Id DESC) order", which the
/// (MerchantId, CreatedAt, Id) index answers with a seek. Unlike OFFSET, the cost of a page does not
/// grow with how deep it is, and rows inserted while a client pages never shift or duplicate results.
/// </remarks>
public readonly record struct TransactionCursor(DateTimeOffset CreatedAt, long Id)
{
    private const string Version = "v1";

    public string Encode()
    {
        var raw = string.Create(CultureInfo.InvariantCulture, $"{Version}:{CreatedAt.UtcTicks}:{Id}");
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(string? value, out TransactionCursor cursor)
    {
        cursor = default;
        if (string.IsNullOrEmpty(value) || value.Length > 128)
        {
            return false;
        }

        try
        {
            var base64 = value.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(base64)).Split(':');

            if (parts is not [Version, var ticksText, var idText]
                || !long.TryParse(ticksText, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || !long.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                || ticks < DateTimeOffset.MinValue.UtcTicks
                || ticks > DateTimeOffset.MaxValue.UtcTicks
                || id <= 0)
            {
                return false;
            }

            cursor = new TransactionCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
