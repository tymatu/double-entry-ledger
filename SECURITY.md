# Security

Ledger is a portfolio-grade local/self-hosted project that models payment-system bookkeeping. It is not intended to be exposed directly to the public internet without adding real authentication, TLS termination, rate limits, and operational monitoring.

## Secrets

- Do not commit `.env`, `.env.*`, local connection strings, database dumps, or RabbitMQ credentials.
- `.env.example` contains development-only values.
- `LEDGER_API_KEY` is required for mutating/admin endpoints when configured.
- The Angular SPA never stores the API key. In Docker and local dev, nginx or the dev proxy injects `X-Api-Key` for same-origin API calls.

## Local Development Defaults

The checked-in defaults are intentionally low-friction:

- PostgreSQL uses local/demo credentials.
- RabbitMQ uses local/demo credentials.
- The API key in `appsettings.json` is empty so tests and local GET endpoints remain simple.

Change these values before any shared or internet-reachable run.

## Integrity Boundaries

The core ledger guarantees are enforced in more than one layer:

- Domain invariants keep transactions balanced.
- Application services use idempotency keys for transfer requests.
- PostgreSQL constraints and triggers protect append-only entries, currency consistency, treasury uniqueness, and zero-sum posted transactions.
- The async path uses outbox/inbox patterns to tolerate at-least-once message delivery.

These guarantees are about data integrity, not user authorization. Add a real identity layer before using the project with sensitive data.

## Recommended Checks

```powershell
dotnet test Ledger.slnx --verbosity minimal

cd web
npm ci
npm test -- --watch=false --browsers=ChromeHeadless
npm run build
```

Integration and E2E backend tests require Docker because they use Testcontainers for PostgreSQL and RabbitMQ.
