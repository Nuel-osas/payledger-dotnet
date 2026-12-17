# PayLedger

A payments and transaction-ledger REST API in **ASP.NET Core 8**: idempotent payment creation, HMAC-signed
provider webhooks, a forward-only payment state machine, keyset-paginated history, and a resilient outbound
provider client. SQLite by default, PostgreSQL by configuration.

![Swagger UI](docs/swagger.png)

## The one rule

Payment systems rarely fail on the happy path. They fail when the same message arrives twice, arrives late,
or arrives while something else is writing. So every part of PayLedger is built around one invariant:

> **Every external input (a client retry, a provider webhook, a worker resubmission) is applied at most once,
> and a payment's status only ever moves forward.**

Each mechanism below exists to enforce it, and where possible the **database** enforces it, not application
code that could race.

| Threat | What enforces the rule | Proved by |
|---|---|---|
| Client retries `POST /payments` | Unique index on `(MerchantId, IdempotencyKey)`; payment, ledger entry and key are written in one transaction | `Concurrent_retries_with_one_key_create_exactly_one_payment` (8 parallel requests, 1 payment) |
| Same key, different body | SHA-256 of the canonical request stored with the key → `409` | `Reusing_a_key_with_a_different_payload_is_409_problem_details` |
| Provider redelivers a webhook | Event id inserted **first**, in the transaction, under a unique index | `Concurrent_deliveries_of_one_event_apply_it_once` |
| Webhooks arrive out of order | Monotonic state machine: late statuses are acknowledged and ignored | `An_out_of_order_event_is_ignored_and_never_moves_the_payment_backwards` |
| Forged or replayed webhook | HMAC-SHA256 over `"{t}." + raw body`, `FixedTimeEquals`, 5-minute timestamp window | `A_body_changed_after_signing_is_rejected`, `A_correctly_signed_but_stale_event_is_rejected_as_a_replay` |
| Worker and webhook update one payment at once | Optimistic concurrency token (`Version`): the second writer's save fails instead of overwriting; the webhook handler then retries from a fresh read | `Two_writers_holding_the_same_version_cannot_both_save` |
| Provider times out mid-charge | Payment stays **pending, never failed**; resubmitted with the same provider idempotency key | `A_failed_submission_leaves_the_payment_pending_and_schedules_a_retry` |

## Architecture

```
src/
  PayLedger.Domain          Payment aggregate, LedgerTransaction, PaymentStatusMachine. No dependencies.
  PayLedger.Application     Handlers, FluentValidation validators, DTOs, webhook verification.
                            Depends on Domain and provider-agnostic EF Core (DbSet, async LINQ) only.
  PayLedger.Infrastructure  EF Core DbContexts (SQLite + PostgreSQL, separate migrations), provider
                            HttpClient + resilience pipeline, background submission worker.
  PayLedger.Api             Minimal API endpoints, API-key auth, IExceptionHandler → RFC 7807,
                            Swagger with XML docs. Composition root.
tests/
  PayLedger.UnitTests         State machine, domain rules, signatures, cursors, the real resilience pipeline.
  PayLedger.IntegrationTests  The real app in WebApplicationFactory against a real database.
scripts/                      Pagination benchmarks (SQLite and PostgreSQL).
```

Dependencies point inward: `Api → Infrastructure → Application → Domain`. No MediatR: handlers are plain
scoped classes, so the call path from endpoint to SQL is visible in one jump.

### Request flows

```mermaid
sequenceDiagram
    participant M as Merchant
    participant API as PayLedger API
    participant DB as Database
    participant W as Submission worker
    participant P as Provider

    M->>API: POST /payments (Idempotency-Key)
    API->>DB: one transaction: Payment(pending) + LedgerTransaction(created) + IdempotencyRecord(response)
    API-->>M: 201 (a retry with the same key replays this exact body)
    W->>DB: pending payments that are due (bounded batch)
    W->>P: POST /v1/payments (Idempotency-Key = payment id) via timeout → retry → circuit breaker
    W->>DB: status processing + provider reference (optimistic concurrency)
    P->>API: POST /webhooks/provider (Provider-Signature)
    API->>API: verify HMAC over raw bytes + timestamp window
    API->>DB: transaction: insert event id (unique) → state machine → ledger entry → commit
    API-->>P: 200 {outcome: applied | duplicate | ignored | conflict}
```

The provider is called **only** by the background worker, never inside a request and never inside a database
transaction. That keeps `POST /payments` purely transactional (so idempotency needs no "in progress" state that
could be orphaned by a crash), and a slow provider can never hold a lock or a client connection open.

## Design decisions

### 1. Idempotency: the database is the arbiter
The handler looks up `(merchant, key)`. On a miss, it writes the payment, its first ledger entry and the
idempotency record (with the serialized response) in **one `SaveChanges`**, which is one transaction. When two
requests with the same key race, the unique index lets exactly one insert commit; the loser catches the unique
violation (`SQLITE_CONSTRAINT_UNIQUE` / Postgres `23505`, classified in one place) and replays the winner's stored
response. The hash covers the canonical JSON of the parsed request, so whitespace or property order doesn't
cause false conflicts, but any change to amount, currency or description does.

*Rejected:* an "in progress" lock row with expiry (Stripe-style). It's needed only when a request does
non-transactional work, and here it doesn't; it would add a crash-recovery path with no benefit.

### 2. Webhooks: claim the event id first
Inside a transaction, the handler inserts the `WebhookEvents` row **before** reading the payment. A duplicate,
even a concurrent one, fails on the unique index right there; no check-then-act race. Then the state machine
decides, the ledger entry is appended, and both commit together. If the payment doesn't exist yet, everything
rolls back and the response is `404`, so the provider's redelivery can succeed later.

### 3. A state machine that can't go backwards
```
Pending ──► Processing ──► Succeeded ──► Refunded
   │             │
   └─────────────┴──────► Failed
```
A move is allowed when the target is **reachable** from the current status, so a missed intermediate event
doesn't block progress (a refund arriving before its success still lands). Because the graph is acyclic,
"reachable" is a strict order: a late event is classified `Stale` and ignored, and a contradiction such as
`succeeded` after `failed` is `Conflict`: logged, recorded, never applied. Every allowed and refused move is in
a table-driven test.

### 4. Keyset pagination with a seekable predicate, measured
`GET /transactions` orders by `(CreatedAt DESC, Id DESC)` with an index on `(MerchantId, CreatedAt, Id)`. The cursor is
the last row's `(CreatedAt, Id)`. The textbook predicate `CreatedAt < c OR (CreatedAt = c AND Id < i)` is
correct but **PostgreSQL cannot seek on it**, so PayLedger sends the equivalent
`CreatedAt <= c AND (CreatedAt < c OR Id < i)`: the leading range is the seek, and the OR only filters timestamp ties.
(EF Core 8 doesn't translate row-value comparisons, which would express this directly.)

Measured on 1,000,000 ledger rows per merchant (2,000,000 total), 50-row pages, PostgreSQL 14,
`EXPLAIN ANALYZE` median of 5 (`scripts/bench_pagination_postgres.sh`):

| Page depth | `OFFSET` | Textbook OR cursor | PayLedger cursor |
|---:|---|---|---|
| 10,000 | 1.23 ms, 10,051 rows read | 1.08 ms, 10,051 rows read | **0.063 ms, 52 rows read** |
| 100,000 | 11.1 ms, 100,051 rows | 9.34 ms, 100,051 rows | **0.065 ms, 52 rows** |
| 500,000 | 66.1 ms, 500,051 rows | 55.3 ms, 500,051 rows | **0.060 ms, 52 rows** |
| 999,900 | 127 ms, 999,951 rows | 0.098 ms (planner switched to a bitmap plan) | **0.065 ms, 52 rows** |

Same data on SQLite (`scripts/bench_pagination.py`): `OFFSET` grows from 0.23 ms to 24.7 ms with depth, while
both cursor forms stay at about 0.07 ms, because SQLite derives the range from the OR on its own. Either way, a
PayLedger page reads `limit + 1` index entries at any depth, and rows inserted while a client pages never shift or
repeat results. A test runs `EXPLAIN QUERY PLAN` on the exact SQL EF Core generates and fails if the index seek,
the sort-free order or the bounded join ever regress.

The page query is `.AsNoTracking()` and projects straight into the response DTO, which joins the payment's
status and provider reference. EF Core emits **one statement**: the LIMITed page as a subquery, joined to
`Payments` for only those rows. No N+1, no lazy loading.

### 5. Resilient provider client
Typed `HttpClient` from `IHttpClientFactory` with a `Microsoft.Extensions.Http.Resilience` pipeline:

```
total timeout (30 s) ─► retry: 3, exponential + jitter, honours Retry-After ─► circuit breaker ─► attempt timeout (5 s)
```

Retrying a `POST` is safe only because the payment id travels as the provider's `Idempotency-Key`, so a retry
after a timeout cannot charge twice. The circuit breaker sits inside the retry so every attempt is counted and
an outage fails fast without network calls. Failures with an unknown outcome are classified transient and the
payment stays pending. Tested against the real pipeline: retry-then-succeed with the same key on every
attempt, give-up after the budget, no retry on a definite `422`, a hung attempt cut by the attempt timeout, and
fail-fast once the circuit opens.

### 6. Smaller choices
- **Money** is `long` minor units end to end (API, domain, database). No floating point anywhere.
- **Timestamps** are truncated to microseconds when created, Postgres's precision, so a stored response
  snapshot or cursor reads back identically. On SQLite they're stored as UTC ticks in an `INTEGER` column,
  because EF Core's default TEXT storage for `DateTimeOffset` can't be ordered or compared in SQLite.
- **Two DbContext subclasses**, one per provider, each with its own migrations: one model, correct DDL for
  both (`timestamptz`/identity on Postgres, `INTEGER`/autoincrement on SQLite).
- **API keys** are stored only as SHA-256 hashes and compared in constant time. Another merchant's payment
  is `404`, never `403`.
- **Fail closed at startup**: a missing webhook secret (under 32 characters), provider URL or connection
  string stops the app before it serves a request.
- **Errors** are RFC 7807 `application/problem+json` everywhere, with a `traceId`; unknown exceptions become
  a 500 that reveals nothing internal.
- **`CancellationToken`** flows from the request through every handler, EF Core call and `HttpClient` call.

## Run it

Prerequisite: the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
dotnet run --project src/PayLedger.Api
```

- Swagger UI: <http://localhost:5080/swagger>. Click **Authorize** and enter `dev_key_acme`.
- Health: <http://localhost:5080/health>
- Development mode migrates a local SQLite file (`payledger.db`) on startup and maps a **fake provider**, so
  the background worker has something to submit to: a new payment moves to `processing` within ~5 seconds.

Development API keys: `dev_key_acme` (merchant_acme) and `dev_key_globex` (merchant_globex). Their SHA-256
hashes are in `appsettings.Development.json`. The development webhook secret is
`dev-webhook-secret-not-for-production-use`. None of these exist outside Development.

### curl

```bash
API=http://localhost:5080
KEY=$(uuidgen)

# Create a payment
curl -i -X POST $API/api/v1/payments \
  -H "X-Api-Key: dev_key_acme" -H "Idempotency-Key: $KEY" -H "Content-Type: application/json" \
  -d '{"amount":1999,"currency":"USD","description":"Order #1042"}'
# → 201 Created, Location: /api/v1/payments/{id}, status "pending"

# Retry it (network blip): same body, same key → the original response, Idempotent-Replayed: true
curl -i -X POST $API/api/v1/payments \
  -H "X-Api-Key: dev_key_acme" -H "Idempotency-Key: $KEY" -H "Content-Type: application/json" \
  -d '{ "currency": "USD", "amount": 1999, "description": "Order #1042" }'

# Same key, different body → 409 application/problem+json
curl -i -X POST $API/api/v1/payments \
  -H "X-Api-Key: dev_key_acme" -H "Idempotency-Key: $KEY" -H "Content-Type: application/json" \
  -d '{"amount":2500,"currency":"USD"}'

# Read it back
curl $API/api/v1/payments/<id> -H "X-Api-Key: dev_key_acme"

# Ledger, newest first; pass nextCursor back as cursor
curl "$API/api/v1/transactions?limit=2" -H "X-Api-Key: dev_key_acme"
curl "$API/api/v1/transactions?limit=2&cursor=<nextCursor>" -H "X-Api-Key: dev_key_acme"
```

### Send a signed webhook

```bash
SECRET=dev-webhook-secret-not-for-production-use
PAYMENT_ID=<id>
BODY="{\"id\":\"evt_$(date +%s)\",\"type\":\"payment.succeeded\",\"data\":{\"paymentId\":\"$PAYMENT_ID\"}}"
T=$(date +%s)
SIG=$(printf '%s' "$T.$BODY" | openssl dgst -sha256 -hmac "$SECRET" -hex | awk '{print $NF}')

curl -X POST $API/api/v1/webhooks/provider \
  -H "Content-Type: application/json" -H "Provider-Signature: t=$T,v1=$SIG" -d "$BODY"
# → {"eventId":"evt_…","outcome":"applied","paymentStatus":"succeeded"}
# Send the same command again → "outcome":"duplicate". Then a payment.processing event → "ignored".
# Change one byte of BODY after signing, or use a T older than 5 minutes → 401 problem details.
```

### PostgreSQL

```bash
docker compose up -d
Database__Provider=Postgres \
ConnectionStrings__Ledger="Host=localhost;Port=5432;Database=payledger;Username=postgres;Password=postgres" \
dotnet run --project src/PayLedger.Api
```

## Tests

```bash
dotnet test
```

103 tests: 70 unit, 33 integration. The integration tests host the real application with
`WebApplicationFactory<Program>` against a fresh database per test; only the clock (`FakeTimeProvider`) and the
outbound provider are faked. They cover idempotent retries (including 8 concurrent requests with one key),
payload-mismatch `409`, duplicate, concurrent and out-of-order webhooks, invalid, tampered and stale signatures,
cursor pagination with timestamp ties and inserts mid-walk, merchant isolation, the submission worker, the
query plan, and the OpenAPI document.

Run the same integration suite against PostgreSQL (each test creates and drops its own database):

```bash
PAYLEDGER_TEST_POSTGRES="Host=localhost;Port=5432;Username=postgres;Password=postgres" dotnet test
```

CI (`.github/workflows/ci.yml`) builds with warnings as errors, checks that both migration sets match the
model, and runs the suite on SQLite and on PostgreSQL 16.

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `Database:Provider` | `Sqlite` | `Sqlite` or `Postgres` |
| `ConnectionStrings:Ledger` | `Data Source=payledger.db` | Connection string for the chosen provider |
| `Database:MigrateOnStartup` | `false` (`true` in Development) | Apply migrations at startup |
| `Webhooks:Secret` | none, **required** | HMAC secret, at least 32 characters |
| `Webhooks:ToleranceSeconds` | `300` | Signature timestamp window |
| `Webhooks:MaxBodyBytes` | `65536` | Larger bodies get `413` before any hashing |
| `Provider:BaseUrl` | none, **required** | Provider base URL |
| `Provider:AttemptTimeout` / `TotalTimeout` | `5s` / `30s` | Per attempt / whole call including retries |
| `Provider:MaxRetryAttempts` / `RetryBaseDelay` | `3` / `500ms` | Exponential backoff with jitter |
| `Provider:Circuit*` | 50% of ≥10 calls in 30 s → open 15 s | Circuit breaker |
| `Submission:Enabled` / `PollInterval` / `BatchSize` / `MaxAttempts` | `true` / `5s` / `20` / `10` | Background submission worker |
| `Authentication:ApiKeys` | none | `[{ "MerchantId": "…", "KeyHash": "<sha256 hex>" }]` |

Every key can be set by environment variable, for example `Webhooks__Secret`.

### Migrations

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/PayLedger.Infrastructure --startup-project src/PayLedger.Infrastructure \
  --context SqliteLedgerDbContext   --output-dir Persistence/Migrations/Sqlite
dotnet ef migrations add <Name> --project src/PayLedger.Infrastructure --startup-project src/PayLedger.Infrastructure \
  --context PostgresLedgerDbContext --output-dir Persistence/Migrations/Postgres
```

## Not done yet

- **Multi-instance submission.** Two worker instances could both submit a payment; the provider idempotency key
  keeps that from charging twice, but on PostgreSQL rows should be claimed with `FOR UPDATE SKIP LOCKED`.
- **Partial refunds and multi-currency ledgers.** Ledger entries record each status change at the payment's
  amount; there is no balance or double-entry accounting.
- **Retention.** Idempotency records and webhook events are kept forever; production would expire keys after
  a window (for example 24 hours) and archive events.
- **Rate limiting and API-key management** (create, rotate, revoke) are out of scope.
- **.NET version.** Targets .NET 8 as specified. .NET 8 left Microsoft support on 10 November 2026; moving to
  .NET 10 (LTS) is a `TargetFramework` and package-version change.
