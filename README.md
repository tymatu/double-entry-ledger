# Ledger

[![CI](https://github.com/tymatu/double-entry-ledger/actions/workflows/ci.yml/badge.svg)](https://github.com/tymatu/double-entry-ledger/actions/workflows/ci.yml)

A double-entry ledger — the bookkeeping core found inside payment systems (Stripe, Wise) and
banks. Money moves between accounts as journal entries that sum to zero per transaction; an
account balance is the sum of its entries from posted transactions (an append-only journal).

A portfolio project focused on data integrity, idempotency, concurrent access to money,
asynchronous processing through a message queue, and serious testing.

> Architecture & design: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
> Development plan (in Russian): [docs/SOFTWARE_DEVELOPMENT_PLAN.md](docs/SOFTWARE_DEVELOPMENT_PLAN.md).
> Demo script: [docs/DEMO_SCRIPT.md](docs/DEMO_SCRIPT.md).
> Resume notes: [docs/RESUME_NOTES.md](docs/RESUME_NOTES.md).
> Status: **complete** — all milestones (M0–M7) delivered + two code-review rounds. 66 backend
> tests green (domain + integration on Testcontainers + E2E) + 7 frontend unit tests, Angular
> admin UI, full Docker stack, CI.

## Stack

- **.NET 10** (C#) / ASP.NET Core Web API
- **EF Core 10** + **PostgreSQL 16**
- **RabbitMQ** (async money path: outbox → consumer → inbox)
- **Angular 20 + Material** (admin UI, containerized behind nginx)
- **Docker Compose**
- Tests: **xUnit + FluentAssertions + Testcontainers**

## Layout

```
src/
  Ledger.Domain           entities, value objects, invariants (no dependencies)
  Ledger.Application      use cases, port interfaces
  Ledger.Infrastructure   EF Core, RabbitMQ, outbox/inbox, background workers
  Ledger.Api              ASP.NET Core Web API
tests/
  Ledger.Domain.UnitTests
  Ledger.Integration.Tests   (Testcontainers: Postgres + RabbitMQ)
  Ledger.Api.E2ETests        (WebApplicationFactory + Testcontainers)
web/                         Angular 20 + Material admin UI (nginx container)
docs/
  ARCHITECTURE.md            architecture & design
  SOFTWARE_DEVELOPMENT_PLAN.md   development plan (phases, decision log)
docker-compose.yml
```

Dependencies point inward (Clean Architecture): `Api → Application → Domain`,
`Infrastructure → Application`.

## Architecture (async money path)

A transfer is accepted synchronously as an intent and posted asynchronously through the queue —
with at-least-once publishing (transactional outbox) and idempotent consumption (inbox).

```mermaid
sequenceDiagram
  participant C as Client
  participant A as API
  participant DB as PostgreSQL
  participant D as OutboxDispatcher
  participant Q as RabbitMQ
  participant K as TransferConsumer
  C->>A: POST /transfers (Idempotency-Key)
  A->>DB: INSERT transaction(Pending) + outbox — one DB transaction
  A-->>C: 202 Accepted (TransactionId)
  D->>DB: claim FOR UPDATE SKIP LOCKED
  D->>Q: publish (publisher confirms)
  D->>DB: mark outbox processed
  Q->>K: transfer.requested (message_id = outbox.id)
  K->>DB: gate-lock tx + lock accounts + entries + inbox — one DB transaction
  K-->>Q: ack (poison → DLQ after delivery limit)
  C->>A: GET /transfers/{id} → Posted | Failed
```

**Integrity guarantees:** a balance is the sum of entries from posted transactions (append-only
journal); money enters the system only through the Treasury (the global per-currency sum is
always zero); the funds check runs under a pessimistic account lock (`FOR UPDATE`), so concurrent
transfers can never overdraw an account. A layer of invariants lives in the database itself
(CHECK constraints; triggers for append-only entries, currency match, deferred "sum = 0"; a
partial UNIQUE index on the Treasury).

**Load (worst case, a single source account):** 10 000 transfers complete with money conserved
and no oversell; posting serialises on the source account's lock (which is exactly the integrity
guarantee), and parallelises across many accounts. The test drives the posting use case directly
(bypassing RabbitMQ) — it measures the worst case, serialisation on the database lock, not
whole-pipeline throughput. Reproduce with `LEDGER_LOADTEST=1 dotnet test --filter LoadTests`.

## Prerequisites

- .NET 10 SDK (`dotnet --list-sdks` should show `10.x`)
- Docker Desktop
- Node.js 20+ (only for frontend development from an IDE; not needed for Docker)

## Running

### The whole stack with one command

```bash
cp .env.example .env   # sets LEDGER_API_KEY (the key for mutating/admin endpoints)
docker compose up --build
```

Starts Postgres + RabbitMQ + the API + the Angular admin UI (`web` waits for the API healthcheck;
`api` waits for the database and broker healthchecks). In the Development environment the API
applies migrations and seeds the Treasury on startup, and the activity simulator
(`Simulator:Enabled=true` in compose) populates the system with data. The key in `.env` is never
committed; without it, mutating/admin endpoints return `401` (the API fails closed).

- **Admin UI:** http://localhost:4200 — accounts, balance/history, transfer form, reconcile button
- API: http://localhost:8080 (`GET /health` → `Healthy`; contract at `GET /openapi/v1.json`)
- RabbitMQ management UI: http://localhost:15672 (`ledger` / `ledger`)
- Postgres: `localhost:5433`, database `ledger` (`ledger` / `ledger`) — port 5433 to avoid
  clashing with a natively installed Postgres on 5432

Data lives in the `ledger-pgdata` Docker volume and survives restarts. For a clean demo (empty
database, freshly seeded Treasury):

```bash
docker compose down -v && docker compose up --build
```

### Infrastructure only + API from an IDE

```bash
docker compose up -d postgres rabbitmq
dotnet run --project src/Ledger.Api
```

### Frontend from an IDE

```bash
cd web
npm install
npm start   # ng serve on http://localhost:4200, proxies /api -> localhost:8080
```

### API

Mutating and admin endpoints require the `X-Api-Key` header (the value of `LEDGER_API_KEY`; the
key in `appsettings.json` is empty — no secret is committed). In Docker, the web proxy (nginx)
injects the key from the environment, so the SPA never holds it. Transfers and funding require an
`Idempotency-Key` header.

| Method | Route | Purpose |
|---|---|---|
| `GET` | `/accounts` | list accounts (paged: `?limit=&offset=`) |
| `POST` | `/accounts` | create a user account (`{ currency, name }`) |
| `GET` | `/accounts/{id}` | account details |
| `GET` | `/accounts/{id}/balance` | balance (sum of posted entries) |
| `GET` | `/accounts/{id}/entries` | the account's entry history |
| `POST` | `/transfers` | request a User → User transfer (`Idempotency-Key`) → `202`; the Treasury cannot take part |
| `GET` | `/transfers/{id}` | transaction status (`Pending`/`Posted`/`Failed`) |
| `POST` | `/admin/fund` | request a Treasury → User emission (`Idempotency-Key`) → `202` |
| `POST` | `/admin/reconcile` | reconciliation: `SUM(entries)` per currency = 0 + no negative `User` accounts |

**Async money path:** `POST /transfers` and `/admin/fund` record the intent as `Pending` plus an
outbox row in one database transaction and return `202 Accepted`. The `OutboxDispatcher`
publishes the event to RabbitMQ (`FOR UPDATE SKIP LOCKED`, publisher confirms); the
`TransferConsumer` posts the transaction atomically (account locks + conditional update + inbox
deduplication). The outcome is observed via `GET /transfers/{id}`. A duplicate delivery never
double-posts (inbox keyed by `message_id = outbox.id`); a poison message goes to the DLQ after
the delivery limit.

Idempotency: a retry with the same `Idempotency-Key` and the same payload replays the same
`TransactionId`; a different payload gets `409 Conflict`. All errors are `ProblemDetails` with a
stable `code` field.

## Tests

```bash
dotnet test
```

Levels (see [ARCHITECTURE.md §11](docs/ARCHITECTURE.md#11-testing-strategy)): **Domain** (unit,
no infrastructure) · **Integration** (Testcontainers Postgres: repositories, concurrency,
idempotency, reconciliation) · **Messaging** (Testcontainers RabbitMQ: outbox/SKIP LOCKED, inbox
dedup, DLQ) · **E2E** (`WebApplicationFactory` + Postgres + RabbitMQ: the full cycle over HTTP).
The tests need Docker running.

The "10 000 transfers" load scenario is skipped by default; run it with:

```bash
LEDGER_LOADTEST=1 dotnet test --filter LoadTests
```

## CI

`.github/workflows/ci.yml` — backend (`dotnet test` with Docker for Testcontainers) + frontend
(`npm ci && npm test && npm run build`, Karma in headless Chrome).

## License

[MIT](LICENSE)
