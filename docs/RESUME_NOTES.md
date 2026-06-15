# Resume Notes

## One-Line Version

Built a double-entry ledger service with .NET, PostgreSQL, RabbitMQ, Angular, Docker, Testcontainers, and CI, focused on money-movement integrity, idempotency, and asynchronous processing.

## Strong Resume Bullets

- Designed and implemented a double-entry ledger with balanced transactions, append-only journal entries, treasury accounts, derived balances, and PostgreSQL constraints/triggers that enforce core accounting invariants.
- Built an asynchronous transfer pipeline using transactional outbox, RabbitMQ publisher confirms, idempotent inbox consumption, and dead-letter handling to tolerate at-least-once delivery.
- Added reliability-focused testing with xUnit, FluentAssertions, Testcontainers-backed PostgreSQL/RabbitMQ integration tests, API E2E tests, Angular unit tests, Docker Compose, and GitHub Actions CI.

## Interview Talking Points

- Why balances should be derived from journal entries rather than stored as mutable counters.
- How idempotency keys protect clients from retries creating duplicate transfers.
- Why the outbox/inbox pattern is useful when the database and message broker cannot share one transaction.
- How pessimistic row locking prevents overspending during concurrent transfers.
- What belongs in the domain model versus database constraints for a money system.
