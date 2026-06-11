# Ledger — Architecture & Design

A double-entry ledger service: the bookkeeping core found inside payment systems and banks.
Money moves between accounts as balanced journal entries; an account balance is the sum of its
entries from posted transactions. The interesting problems are correctness ones — money must be
conserved under concurrency, retries, duplicate messages, and process crashes — and this document
describes how the system solves them.

> Companion documents: [README](../README.md) (quick start, API reference) and
> [SOFTWARE_DEVELOPMENT_PLAN.md](SOFTWARE_DEVELOPMENT_PLAN.md) (the internal development plan:
> phases, decision log, accepted/rejected patterns; kept in Russian).

## Contents

1. [System overview](#1-system-overview)
2. [Solution structure](#2-solution-structure)
3. [Domain model](#3-domain-model)
4. [The money path](#4-the-money-path)
5. [Reliability: exactly-once posting](#5-reliability-exactly-once-posting)
6. [Concurrency model](#6-concurrency-model)
7. [Integrity enforced by the database](#7-integrity-enforced-by-the-database)
8. [HTTP API](#8-http-api)
9. [Admin UI](#9-admin-ui)
10. [Configuration & operations](#10-configuration--operations)
11. [Testing strategy](#11-testing-strategy)
12. [Performance](#12-performance)
13. [Security model](#13-security-model)
14. [Limitations & future work](#14-limitations--future-work)

---

## 1. System overview

```mermaid
flowchart LR
    Browser["Browser<br/>(Angular SPA)"] -->|"/ (static), /api/* + X-Api-Key"| Nginx["nginx<br/>(web container)"]
    Nginx -->|"proxy /api/* → :8080"| Api["ASP.NET Core API"]
    Api --> Pg[("PostgreSQL")]
    Api -->|publish| Mq[["RabbitMQ"]]
    Mq -->|consume| Api
```

Four containers, orchestrated by `docker-compose.yml`:

| Container | Role |
|---|---|
| `ledger-api` | ASP.NET Core (.NET 10) — HTTP API, outbox dispatcher, transfer consumer, reconciliation job, optional activity simulator |
| `ledger-web` | nginx — serves the Angular bundle, proxies `/api/*` to the API and injects the `X-Api-Key` header so the SPA never holds the secret |
| `ledger-postgres` | PostgreSQL 16 — the system of record; also enforces a layer of ledger invariants itself (§7) |
| `ledger-rabbitmq` | RabbitMQ — decouples accepting a transfer from posting it (§4) |

Design principles, in priority order:

1. **Correctness over throughput.** Money is conserved under any interleaving of requests,
   retries, and crashes. Throughput limits are explicit and measured (§12).
2. **Defence in depth.** Every invariant the application enforces is also enforced by the
   database, so a bug (or a manual `UPDATE`) cannot corrupt the books silently.
3. **Asynchronous money movement.** Accepting a transfer is cheap and synchronous; posting it
   is transactional work that happens behind a queue, with at-least-once delivery made
   effectively exactly-once by an inbox (§5).

## 2. Solution structure

Clean Architecture with dependencies pointing inward:

```
src/
  Ledger.Domain           entities, value objects, invariants  (no dependencies)
  Ledger.Application      use-case handlers, port interfaces   (→ Domain)
  Ledger.Infrastructure   EF Core, RabbitMQ, outbox/inbox, workers (→ Application)
  Ledger.Api              ASP.NET Core minimal API             (→ Application, Infrastructure)
tests/
  Ledger.Domain.UnitTests      pure unit tests, no I/O
  Ledger.Integration.Tests     Testcontainers: PostgreSQL + RabbitMQ
  Ledger.Api.E2ETests          WebApplicationFactory + Testcontainers, full HTTP cycle
web/                           Angular 20 + Material admin UI
```

The domain layer never references EF Core or ASP.NET. The application layer defines ports
(`ILedgerRepository`, `IClock`) that infrastructure implements. Deliberately rejected for this
size of system (rationale in the development plan, §14): generic repository, MediatR, full CQRS
with separate read models, and microservices.

## 3. Domain model

```mermaid
erDiagram
    ACCOUNT ||--o{ ENTRY : "has"
    TRANSACTION ||--o{ ENTRY : "materialises"
    ACCOUNT {
        uuid id PK
        string currency
        string name
        int type "User | Treasury"
    }
    TRANSACTION {
        uuid id PK
        string idempotency_key UK
        string request_hash
        int status "Pending | Posted | Failed"
        uuid source_account_id FK
        uuid destination_account_id FK
        long amount "minor units"
        string currency
    }
    ENTRY {
        uuid id PK
        uuid transaction_id FK
        uuid account_id FK
        long amount "signed, minor units"
        string currency
    }
```

**Money** is a value object holding a `long` amount in minor units plus a currency — no floating
point anywhere near balances. Arithmetic is `checked`, so an overflow throws instead of silently
wrapping. Mixing currencies in arithmetic throws.

**Account** is either a `User` account, which must never go negative, or the per-currency
`Treasury` account, which is the only account allowed to go negative. All money enters the system
as a Treasury → User funding, which keeps the global invariant: *the sum of all entries per
currency is always exactly zero.* A partial unique index guarantees at most one Treasury per
currency.

**Transaction** is an aggregate with a strict lifecycle:

```mermaid
stateDiagram-v2
    [*] --> Pending : RequestTransfer (intent only, no entries)
    Pending --> Posted : Post() — materialises 2 balanced entries
    Pending --> Failed : Fail(reason) — e.g. insufficient funds
    Posted --> [*]
    Failed --> [*]
```

A `Pending` transaction stores only the intent — it has **no entries and no balance effect**.
`Post()` materialises exactly two entries (debit −X, credit +X) whose sum is zero. `Posted` and
`Failed` are terminal. **Entry** rows are append-only; the journal is never edited, only appended
to.

A balance is therefore *derived state*: `SUM(entries.amount)` joined to transactions
`WHERE status = Posted`. Every balance read in the system — repository queries and reconciliation
SQL alike — uses this same rule.

## 4. The money path

Accepting a transfer and posting it are two separate phases.

```mermaid
sequenceDiagram
    participant C as Client
    participant A as API (TransferHandler)
    participant DB as PostgreSQL
    participant D as OutboxDispatcher
    participant Q as RabbitMQ
    participant K as TransferConsumer (PostTransferService)

    C->>A: POST /transfers (Idempotency-Key)
    A->>DB: INSERT transaction(Pending) + outbox row — one DB transaction
    A-->>C: 202 Accepted (transactionId)

    D->>DB: claim batch (FOR UPDATE SKIP LOCKED, lease)
    D->>Q: publish transfer.requested (publisher confirms)
    D->>DB: mark outbox row processed

    Q->>K: deliver (message_id = outbox row id)
    K->>DB: one DB transaction: gate-lock tx → lock accounts → funds check → Post()/Fail() + inbox row
    K-->>Q: ack  (poison → DLQ after delivery limit)

    C->>A: GET /transfers/{id} → Posted | Failed
```

**Phase 1 — request (synchronous).** `TransferHandler` validates the command, computes a
canonical SHA-256 hash of the payload, and checks the idempotency key:

- same key + same hash → replay: the original `transactionId` is returned, nothing new is written;
- same key + different hash → `409 Conflict`;
- new key → a `Pending` transaction and its outbox message are inserted **in one database
  transaction**, and the API returns `202 Accepted`.

No funds check happens here — a `Pending` transaction is just recorded intent.

**Phase 2 — posting (asynchronous).** The consumer drives `PostTransferService`, which performs
all correctness-critical work in **one database transaction**:

1. Gate-lock the transaction row (`SELECT … FOR UPDATE`) — serialises concurrent deliveries of
   the same message.
2. Already-processed check — if the gate-locked transaction is no longer `Pending`, an earlier
   delivery has resolved it: return without side effects.
3. Lock both accounts (`FOR UPDATE`, ordered by id to prevent deadlocks).
4. Funds check under the lock: source balance must cover the amount, unless the source is the
   Treasury (funding emission).
5. `Post()` (two balanced entries) or `Fail(reason)` — then record the `message_id` in the inbox.
   A duplicate that slipped past the gate violates the inbox primary key and rolls back (§5).
6. Commit. The status update is conditional (`WHERE status = Pending` via an EF concurrency
   token), so a transaction can never be posted twice even if every other guard failed.

The client observes the outcome by polling `GET /transfers/{id}` (the admin UI does exactly
this).

## 5. Reliability: exactly-once posting

Delivery between the API and the consumer is at-least-once; the design makes the *effect*
exactly-once.

| Mechanism | Guarantees |
|---|---|
| **Transactional outbox** | The intent and the event are committed atomically — a transfer can never be accepted without an event, or vice versa. A crash before publish is recovered by the dispatcher re-claiming the row. |
| **Claim with `FOR UPDATE SKIP LOCKED` + lease** | Multiple dispatcher instances can run concurrently; each outbox row is published by exactly one of them. A lease (`locked_until`, `locked_by`) lets a crashed dispatcher's rows be re-claimed, and only the lease owner can finalise a row. |
| **Publisher confirms** | The outbox row is marked processed only after the broker confirms the publish; failures retry with backoff (`attempt_count`, `next_attempt_at`). |
| **Inbox deduplication** | `message_id` (the outbox row id) is recorded in `inbox_messages` inside the posting transaction. A redelivery is caught twice over: the gate-locked transaction is no longer `Pending`, and a concurrent duplicate violates the inbox primary key at commit and rolls back. Either way the message acks without posting again. |
| **Conditional status update** | `UPDATE … WHERE status = Pending` (EF concurrency token) is the last line of defence against double posting. |
| **Dead-lettering** | The queue is a quorum queue with a delivery limit; a message that keeps failing (poison) is moved to the DLQ instead of looping forever. The consumer survives broker restarts via a reconnect loop. |
| **HTTP idempotency** | `Idempotency-Key` + request hash: client retries replay the original transaction; a key reuse with a different payload is rejected with `409`. |

Failure walk-through: if the process crashes *after* committing Pending+outbox but *before*
publishing — the dispatcher picks the row up later. If it crashes *after* publishing but *before*
marking the row processed — the row is published again, and the inbox makes the duplicate
harmless. If the consumer crashes mid-posting — the DB transaction rolls back, the message is
redelivered, and posting happens cleanly on the next attempt.

## 6. Concurrency model

Pessimistic locking, chosen deliberately over optimistic concurrency:

- A transfer's funds check and entry insertion happen while **both account rows are locked**
  (`SELECT … FOR UPDATE` ordered by account id). Two concurrent transfers from the same account
  serialise on that lock, so the second one sees the balance left by the first — a User account
  can never be overdrawn. This is verified by a test that fires 1 000 parallel postings at an
  account funded with 600: exactly 600 post, 400 fail, and the global entry sum stays zero.
- The cost is that posting throughput from a *single* account is bounded by the lock
  (≈57 postings/s measured, §12). Across many accounts the work parallelises naturally. For this
  system's goals the simple, provably-correct mechanism wins; optimistic concurrency with retries
  is listed as future work.
- Lock ordering (always by ascending account id) prevents deadlocks between transfers in opposite
  directions.

## 7. Integrity enforced by the database

Every application-level invariant has a database-level twin, so no code path — including a manual
`psql` session — can corrupt the ledger:

| Constraint / trigger | Invariant |
|---|---|
| `trg_entries_block_mutation` | Entries are append-only: `UPDATE`/`DELETE` on `entries` is rejected. |
| `trg_entries_balanced` (deferred, checked at commit) | Per-transaction entry sum is exactly zero — double-entry by construction. |
| `trg_entries_currency_matches` | An entry's currency always matches its account's currency. |
| `trg_entries_only_for_posted` (deferred) | Entries can only belong to a `Posted` transaction — Pending/Failed intents never have balance effects. |
| `trg_transactions_guard_update` | Terminal statuses are immutable (`Posted`/`Failed` cannot change), and a posted transaction's financial fields (amount, currency, accounts) are frozen. |
| `ck_entries_amount_nonzero`, `ck_transactions_amount_positive`, `ck_transactions_distinct_accounts` | No zero entries, no non-positive transfers, no self-transfers. |
| `ck_accounts_type`, `ck_transactions_status` | Enum columns only hold known values. |
| `ux_transactions_idempotency_key` | One transaction per idempotency key (the race-proof backstop for HTTP idempotency). |
| `ux_accounts_single_treasury_per_currency` (partial unique) | At most one Treasury account per currency. |

Every trigger-enforced invariant above is covered by an integration test that attempts the
forbidden operation with raw SQL and asserts the database rejects it.

**Reconciliation** (`POST /admin/reconcile`, plus a background job on a configurable interval)
recomputes the global invariants from scratch with raw SQL: the entry sum per currency must be
zero, and no User account may be negative. It uses the same `status = Posted` join as the balance
queries, so a reconciliation figure can never disagree with a balance figure by construction.

## 8. HTTP API

Minimal API; the machine-readable contract is served at `/openapi/v1.json`. Errors are RFC 7807
`ProblemDetails` with a stable `code` field. Enums serialise as strings.

| Method | Route | Auth | Purpose |
|---|---|---|---|
| `GET` | `/health` | — | health probe (compose healthcheck, tests) |
| `GET` | `/accounts?limit=&offset=` | — | list accounts (paged) |
| `POST` | `/accounts` | API key | create a User account |
| `GET` | `/accounts/{id}` | — | account details |
| `GET` | `/accounts/{id}/balance` | — | balance (sum of posted entries) |
| `GET` | `/accounts/{id}/entries?limit=&offset=` | — | entry history (paged) |
| `POST` | `/transfers` | API key + `Idempotency-Key` | request a User → User transfer → `202` |
| `GET` | `/transfers/{id}` | — | transaction status (`Pending`/`Posted`/`Failed`) |
| `POST` | `/admin/fund` | API key + `Idempotency-Key` | request a Treasury → User funding → `202` |
| `POST` | `/admin/reconcile` | API key | run reconciliation, return the report |

Mutating and admin endpoints require the `X-Api-Key` header, validated in constant time. With no
key configured the API fails closed (always `401`).

## 9. Admin UI

Angular 20 (standalone components, signals) + Material. One typed `Api` service wraps the HTTP
contract. Pages: account list + creation, account detail (balance, entry history, funding), and
the transfer form. The form generates one `Idempotency-Key` per *intent* — a retry of a failed
submit reuses the key (replay), while editing the form mints a new one — and polls the transfer
status until it reaches a terminal state.

In Docker, nginx serves the bundle and proxies `/api/*` to the API, injecting `X-Api-Key` from
the environment — the browser never sees the secret. The `ng serve` dev proxy does the same from
`process.env`.

## 10. Configuration & operations

- **Configuration** comes from `appsettings.json` overridden by environment variables (the
  compose file overrides connection strings, broker host, and the API key). The API key has no
  default: `docker compose` refuses to start without `LEDGER_API_KEY` (`${VAR:?}` syntax), and
  the API itself fails closed if the key is empty.
- **Startup** (Development environment, which the compose demo uses): apply EF migrations, seed
  one Treasury per configured currency (idempotent, race-safe via the unique index), start the
  outbox dispatcher, consumer, reconciliation job, and — if enabled — the activity simulator,
  which funds a few accounts and generates random transfers so a fresh stack has live data.
- **Logging** is structured (Serilog, console sink). EF Core SQL command logging is set to
  `Warning` by default; turn the `Microsoft.EntityFrameworkCore.Database.Command` override back
  to `Information` locally when query-level tracing is needed.
- **Health**: `/health` wires the compose dependency graph (`web` waits for a healthy `api`,
  which waits for healthy `postgres` and `rabbitmq`).
- **Reset**: data lives in the `ledger-pgdata` volume; `docker compose down -v` gives a clean
  demo state.

## 11. Testing strategy

66 backend test cases (plus one gated load test) + 7 frontend, in a pyramid; everything below
unit level runs against real infrastructure via Testcontainers (no mocked databases or brokers).

| Layer | Project | What it proves |
|---|---|---|
| Unit (40) | `Ledger.Domain.UnitTests` | Money arithmetic incl. overflow, currency rules, transaction lifecycle, double-entry materialisation |
| Integration (20 + 1 gated) | `Ledger.Integration.Tests` | Concurrency (1 000 parallel postings, no oversell), idempotency replay/conflict, inbox dedup, every §7 trigger attacked with raw SQL, outbox `SKIP LOCKED` under racing dispatchers, full broker round-trip, poison → DLQ, simulator + reconciliation |
| E2E (6) | `Ledger.Api.E2ETests` | The real `Program` over HTTP: full create → fund → transfer → reconcile cycle, auth, idempotency, insufficient funds, validation, 404s |
| Frontend (7) | `web` (Karma/Jasmine) | App shell; transfer form: currency filtering, idempotency key reuse/reset, polling to terminal status, error states |

```bash
dotnet test                                        # backend (requires Docker)
cd web && npm test -- --watch=false --browsers=ChromeHeadless
LEDGER_LOADTEST=1 dotnet test --filter LoadTests   # opt-in load measurement
```

CI (GitHub Actions) runs both suites plus the frontend production build on every push and pull
request. The load test reports as *skipped* — not silently passed — when the flag is absent.

## 12. Performance

Measured worst case (10 000 transfers draining a **single** source account, i.e. maximum lock
contention, on a developer machine):

- accepting requests: ~207/s;
- posting: ~57/s — serialised on the source account's `FOR UPDATE` lock, which is precisely the
  mechanism that guarantees no oversell.

Scope note: the load test drives the posting use case directly, bypassing RabbitMQ — it measures
the database-locking floor, not whole-pipeline throughput. Across many independent accounts
posting parallelises; the single-account ceiling is a property of the chosen pessimistic-locking
design, with optimistic concurrency listed as the scaling path (§14).

## 13. Security model

The trust boundary is a shared API key on mutating/admin endpoints, compared in constant time,
supplied only via environment (never committed, no default). The SPA never holds the key — the
reverse proxy injects it server-side. Everything else (users, roles, sessions) is explicitly out
of scope for this system and listed as future work; the data model contains no personal data
beyond free-text account names.

## 14. Limitations & future work

Recorded decisions, not oversights:

- **Single shared API key** — no per-user authentication or authorization (OAuth2/OIDC would be
  the natural next step).
- **Pessimistic locking** caps single-account posting throughput; optimistic concurrency with
  retry, or account sharding, would raise the ceiling.
- **Same-currency transfers only** — multi-currency transfers with FX rates are out of scope.
- **Polling-based outbox dispatcher** — CDC (e.g. Debezium) would reduce publish latency.
- **Status polling in the UI** — server push (SSE/WebSocket) would replace it at larger scale.
