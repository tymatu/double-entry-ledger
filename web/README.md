# Ledger — Admin UI

Angular 20 + Material admin panel for the Ledger API: browse accounts, view balance and entry history,
request transfers (User → User), fund accounts from Treasury, and run reconciliation.

> Part of the [Ledger](../README.md) project. In the full stack this app is containerized behind nginx,
> which serves the SPA and reverse-proxies `/api` to the backend (see the root `docker-compose.yml`).

## Run against a local API

The backend must be reachable on `http://localhost:8080` (e.g. `dotnet run --project ../src/Ledger.Api`,
or `docker compose up postgres rabbitmq api` from the repo root).

```bash
npm install
npm start          # ng serve on http://localhost:4200
```

`npm start` proxies `/api` to `localhost:8080` (see `proxy.conf.js`) and injects the `X-Api-Key` header from
the `LEDGER_API_KEY` environment variable, so the SPA itself never holds the key:

```bash
LEDGER_API_KEY=dev-secret-key npm start
```

## Test

```bash
npm test -- --watch=false --browsers=ChromeHeadless
```

Unit tests run on Karma + Jasmine (headless Chrome in CI).

## Build

```bash
npm run build      # output in dist/
```

## Layout

- `src/app/api.ts` — typed `HttpClient` wrapper over the Ledger API.
- `src/app/pages/` — `accounts` (list + create), `account-detail` (balance, entries, funding), `transfer`.
- `src/app/app.*` — shell: toolbar, navigation, reconcile action.
- `proxy.conf.js` / `nginx.conf` — dev and container request proxying (inject the API key).
