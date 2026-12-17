-- Benchmark data for scripts/bench_pagination_postgres.sh: two merchants, 1,000,000 ledger rows each,
-- four entries per payment, pairs of entries sharing a timestamp (so the Id tie-breaker is exercised).
-- Run against a database migrated with the PostgreSQL migration.
INSERT INTO "Payments" ("Id","MerchantId","Amount","Currency","Status","CreatedAt","UpdatedAt","SubmissionAttempts","Version")
SELECT ('00000000-0000-0000-000' || m || '-' || lpad(to_hex(i), 12, '0'))::uuid,
       CASE m WHEN 0 THEN 'merchant_acme' ELSE 'merchant_globex' END, 1999, 'USD', 'Succeeded', '2026-01-01Z', '2026-01-01Z', 1, 1
FROM generate_series(0, 1) m, generate_series(1, 250000) i;

INSERT INTO "Transactions" ("PaymentId","MerchantId","Type","Amount","Currency","CreatedAt")
SELECT ('00000000-0000-0000-000' || (j % 2) || '-' || lpad(to_hex(((j + 1) / 2 - 1) / 4 + 1), 12, '0'))::uuid,
       CASE j % 2 WHEN 0 THEN 'merchant_acme' ELSE 'merchant_globex' END, 'Succeeded', 1999, 'USD',
       timestamptz '2026-01-01Z' + ((j + 1) / 4) * interval '1 second'
FROM generate_series(1, 2000000) j;

ANALYZE;
