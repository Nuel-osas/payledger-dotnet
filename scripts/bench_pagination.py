"""
Measures what a page of GET /api/v1/transactions costs at increasing depth, on the real SQLite schema.

Compares three ways to fetch the same 50-row page:
  offset   LIMIT 51 OFFSET d                                  (the approach keyset pagination replaces)
  naive    CreatedAt < c OR (CreatedAt = c AND Id < i)        (correct, but not an index seek)
  keyset   CreatedAt <= c AND (CreatedAt < c OR Id < i)       (what PayLedger sends)

Usage:
  dotnet ef migrations script --project src/PayLedger.Infrastructure \
      --startup-project src/PayLedger.Infrastructure --context SqliteLedgerDbContext -o /tmp/schema.sql
  python3 scripts/bench_pagination.py /tmp/schema.sql /tmp/bench.db [rows_per_merchant]
"""
import os
import sqlite3
import statistics
import sys
import time

schema_path, db_path = sys.argv[1], sys.argv[2]
rows = int(sys.argv[3]) if len(sys.argv) > 3 else 1_000_000
base_ticks = 639_000_000_000_000_000  # ~2026 in .NET ticks, as UtcTicksConverter stores them

if os.path.exists(db_path):
    os.remove(db_path)
con = sqlite3.connect(db_path)
with open(schema_path, encoding="utf-8") as f:
    con.executescript(f.read())

# Two merchants with interleaved rows, four ledger entries per payment, and pairs of entries sharing a
# timestamp so the Id tie-breaker is exercised.
con.execute("BEGIN")
for m, merchant in enumerate(["merchant_acme", "merchant_globex"]):
    payments = rows // 4
    con.execute(
        f"""WITH RECURSIVE s(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM s WHERE i < {payments})
        INSERT INTO Payments (Id, MerchantId, Amount, Currency, Status, CreatedAt, UpdatedAt, SubmissionAttempts, Version)
        SELECT printf('%08X-0000-0000-000{m}-%012X', i, i), ?, 1999, 'USD', 'Succeeded', {base_ticks}, {base_ticks}, 1, 1 FROM s""",
        (merchant,),
    )
con.execute(
    f"""WITH RECURSIVE s(j) AS (SELECT 1 UNION ALL SELECT j + 1 FROM s WHERE j < {rows * 2})
    INSERT INTO Transactions (PaymentId, MerchantId, Type, Amount, Currency, CreatedAt)
    SELECT printf('%08X-0000-0000-000%d-%012X', ((j + 1) / 2 - 1) / 4 + 1, j % 2, ((j + 1) / 2 - 1) / 4 + 1),
           CASE j % 2 WHEN 0 THEN 'merchant_acme' ELSE 'merchant_globex' END,
           'Succeeded', 1999, 'USD', {base_ticks} + ((j + 1) / 4) * 10000000
    FROM s"""
)
con.commit()
con.execute("ANALYZE")

select = """SELECT t0.Id, t0.PaymentId, t0.Type, t0.Amount, t0.Currency, p.Status, p.ProviderReference, t0.CreatedAt
FROM (SELECT t.Id, t.Amount, t.CreatedAt, t.Currency, t.PaymentId, t.Type FROM Transactions AS t
      WHERE t.MerchantId = :m {where} ORDER BY t.CreatedAt DESC, t.Id DESC LIMIT 51 {offset}) AS t0
INNER JOIN Payments AS p ON t0.PaymentId = p.Id ORDER BY t0.CreatedAt DESC, t0.Id DESC"""
queries = {
    "offset": select.format(where="", offset="OFFSET :d"),
    "naive": select.format(where="AND (t.CreatedAt < :c OR (t.CreatedAt = :c AND t.Id < :i))", offset=""),
    "keyset": select.format(where="AND t.CreatedAt <= :c AND (t.CreatedAt < :c OR t.Id < :i)", offset=""),
}


def median_ms(sql, params, runs=7):
    times = []
    for _ in range(runs):
        start = time.perf_counter()
        con.execute(sql, params).fetchall()
        times.append((time.perf_counter() - start) * 1000)
    return statistics.median(times)


print(f"{rows:,} ledger rows per merchant, {rows * 2:,} in the table; 50-row page; median of 7 runs (ms)\n")
print(f"{'depth':>10} | {'offset':>9} | {'naive OR':>9} | {'keyset':>9}")
print("-" * 46)
for depth in [0, 10_000, 100_000, 500_000, rows - 100]:
    params = {"m": "merchant_acme", "d": depth, "c": None, "i": None}
    if depth > 0:
        # The cursor is the last row of the previous page.
        c, i = con.execute(
            "SELECT CreatedAt, Id FROM Transactions WHERE MerchantId = 'merchant_acme' "
            "ORDER BY CreatedAt DESC, Id DESC LIMIT 1 OFFSET :o", {"o": depth - 1}).fetchone()
        params.update(c=c, i=i)
        expected = con.execute(queries["offset"], params).fetchall()[:50]
        assert con.execute(queries["keyset"], params).fetchall()[:50] == expected, "keyset page differs from offset page"
        assert con.execute(queries["naive"], params).fetchall()[:50] == expected, "naive page differs from offset page"
        cells = [median_ms(queries[k], params) for k in ("offset", "naive", "keyset")]
    else:
        first = median_ms(queries["offset"], params)
        cells = [first, first, first]
    print(f"{depth:>10,} | " + " | ".join(f"{v:>9.2f}" for v in cells))

print("\nQuery plan for the keyset page:")
for row in con.execute("EXPLAIN QUERY PLAN " + queries["keyset"], {"m": "merchant_acme", "c": 0, "i": 0}):
    print("  ", row[3])
