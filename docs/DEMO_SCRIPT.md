# Demo Script

Use this flow when presenting Ledger in an interview or portfolio walkthrough.

## 1. Start The System

```powershell
Copy-Item .env.example .env
docker compose up --build
```

Open:

- Web UI: `http://localhost:4200`
- API health: `http://localhost:8080/health`
- OpenAPI JSON: `http://localhost:8080/openapi/v1.json`
- RabbitMQ management UI: `http://localhost:15672`

## 2. Show The Ledger Model

Explain the invariant:

- Every posted transaction has debit/credit entries that sum to zero.
- Account balances are derived from posted journal entries.
- Money enters the system only through Treasury accounts.
- Entries are append-only after posting.

Good place to point in the UI:

1. Accounts list.
2. Account detail with entries.
3. Balance view.

## 3. Post A Transfer

1. Create or select two funded user accounts.
2. Submit a transfer from the web UI.
3. Show that the API accepts it asynchronously.
4. Refresh the transfer status until it is posted.
5. Open both accounts and show the mirrored entries.

Talking point: the request path records a transfer intent and an outbox message in one database transaction. The consumer later posts the ledger entries idempotently.

## 4. Show Reliability Features

Highlight:

- `Idempotency-Key` prevents duplicate transfer requests.
- Outbox publisher uses publisher confirms.
- Inbox table prevents duplicate message consumption.
- Pessimistic account locking prevents concurrent overspend.
- PostgreSQL triggers/constraints backstop the domain model.

## 5. Show Test Coverage

Run or reference:

```powershell
dotnet test Ledger.slnx --verbosity minimal

cd web
npm test -- --watch=false --browsers=ChromeHeadless
```

Mention that backend integration/E2E tests use Testcontainers to start real PostgreSQL and RabbitMQ containers.

## 6. Shutdown

```powershell
docker compose down
```

Use `docker compose down -v` only when the local data volume should be deleted.
