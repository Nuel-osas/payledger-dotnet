#!/usr/bin/env bash
# Same comparison as bench_pagination.py, on PostgreSQL, using EXPLAIN ANALYZE.
# Usage: scripts/bench_pagination_postgres.sh "<psql connection args>"
# Expects a database migrated with the Postgres migration (dotnet ef migrations script --context
# PostgresLedgerDbContext) and loaded with scripts/bench_seed_postgres.sql.
# "rows" is what the Transactions index scan actually read (returned + filtered out).
set -euo pipefail
PSQL=(psql $1 -v ON_ERROR_STOP=1 -qtA)

page() { # $1 = extra WHERE, $2 = OFFSET clause
  cat <<SQL
SELECT t0."Id", t0."PaymentId", t0."Type", t0."Amount", t0."Currency", p."Status", p."ProviderReference", t0."CreatedAt"
FROM (SELECT t."Id", t."Amount", t."CreatedAt", t."Currency", t."PaymentId", t."Type" FROM "Transactions" AS t
      WHERE t."MerchantId" = 'merchant_acme' $1 ORDER BY t."CreatedAt" DESC, t."Id" DESC LIMIT 51 $2) AS t0
INNER JOIN "Payments" AS p ON t0."PaymentId" = p."Id" ORDER BY t0."CreatedAt" DESC, t0."Id" DESC
SQL
}

measure() { # prints median execution time (ms) of 5 EXPLAIN ANALYZE runs, and rows the index scan read
  local sql="$1" times=() read_rows
  for _ in 1 2 3 4 5; do
    times+=("$("${PSQL[@]}" -c "EXPLAIN (ANALYZE, FORMAT JSON) $sql" | python3 -I -c 'import json,sys; print(json.load(sys.stdin)[0]["Execution Time"])')")
  done
  read_rows=$("${PSQL[@]}" -c "EXPLAIN (ANALYZE, FORMAT JSON) $sql" | python3 -I -c '
import json,sys
def walk(n):
    if "Index" in n.get("Node Type","") and n.get("Relation Name") == "Transactions":
        return n.get("Actual Rows",0) + n.get("Rows Removed by Filter",0)
    return sum(walk(c) for c in n.get("Plans",[]))
print(walk(json.load(sys.stdin)[0]["Plan"]))')
  printf '%s ms / %s rows' "$(printf '%s\n' "${times[@]}" | sort -n | sed -n 3p)" "$read_rows"
}

printf '%10s | %-24s | %-24s | %-24s\n' depth offset "naive OR" keyset
for depth in 10000 100000 500000 999900; do
  cursor=$("${PSQL[@]}" -F' ' -c "SELECT \"CreatedAt\", \"Id\" FROM \"Transactions\" WHERE \"MerchantId\" = 'merchant_acme' ORDER BY \"CreatedAt\" DESC, \"Id\" DESC LIMIT 1 OFFSET $((depth - 1))")
  c="'${cursor% *}'::timestamptz"; i="${cursor##* }"
  printf '%10s | %-24s | %-24s | %-24s\n' "$depth" \
    "$(measure "$(page '' "OFFSET $depth")")" \
    "$(measure "$(page "AND (t.\"CreatedAt\" < $c OR (t.\"CreatedAt\" = $c AND t.\"Id\" < $i))" '')")" \
    "$(measure "$(page "AND t.\"CreatedAt\" <= $c AND (t.\"CreatedAt\" < $c OR t.\"Id\" < $i)" '')")"
done
