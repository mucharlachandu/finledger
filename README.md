# FinLedger: billing, payments and reconciliation

A full-stack sample application for accounts-receivable workflows: create invoices with tiered processing fees, record payments safely, deliver events reliably, and reconcile the ledger against a bank statement.

It is built with **.NET 10 (ASP.NET Core Web API, EF Core)** and **Angular 20 (TypeScript, RxJS, signals)**, and focuses on the problems real financial systems have to get right: duplicate requests, concurrent updates, exact money arithmetic, and events that must never be lost.

| | |
|---|---|
| **Back end** | C#, ASP.NET Core Web API, EF Core, Clean Architecture, JWT + role-based authorization, ProblemDetails, OpenAPI |
| **Front end** | Angular 20 standalone components, signals, RxJS, reactive forms, functional interceptors and guards, lazy loading |
| **Reliability** | Idempotency keys, optimistic concurrency, transactional outbox, exponential backoff, dead-letter queue and replay |
| **Quality** | xUnit unit and HTTP integration tests, Jasmine component and service tests, analyzers with warnings as errors, GitHub Actions CI |
| **Delivery** | Multi-stage Dockerfiles, Docker Compose, nginx reverse proxy |

## Architecture

```mermaid
flowchart LR
    subgraph Browser
        UI[Angular SPA<br/>signals · RxJS · guards]
    end
    subgraph API[ASP.NET Core API]
        C[Controllers<br/>JWT · policies · ProblemDetails]
        S[Application services<br/>validation · idempotency]
        D[Domain<br/>Invoice · Payment · FeeSchedule · Reconciler]
        W[Outbox worker<br/>retry · backoff · dead-letter]
    end
    DB[(SQLite / SQL Server<br/>amounts in cents)]

    UI -- "HTTPS + Bearer token" --> C --> S --> D
    S -- "payment + event<br/>in one transaction" --> DB
    W -- "poll due events" --> DB
    W -- "send receipt" --> N[Notifications]
```

```
src/
  FinLedger.Domain          Entities and business rules. No framework dependencies.
  FinLedger.Application     Use cases, DTOs, validation. Depends only on Domain (+ EF abstractions).
  FinLedger.Infrastructure  EF Core, outbox processor, DI wiring, demo data.
  FinLedger.Api             HTTP layer: controllers, auth, error handling, OpenAPI.
tests/
  FinLedger.UnitTests         Domain rules and services against a real in-memory SQLite database.
  FinLedger.IntegrationTests  Full HTTP pipeline via WebApplicationFactory.
web/                          Angular front end.
```

## Design decisions worth reading

**Payments are idempotent.** `POST /api/invoices/{id}/payments` requires an `Idempotency-Key` header, stored with a unique index. A retry with the same key returns the original payment (`200`, `replayed: true`) instead of charging twice. Reusing a key for a *different* payment is a `409`. The Angular client keeps the same key when a request fails and only generates a new one after the server confirms success, so a timeout followed by a retry is always safe. See [`PaymentService`](src/FinLedger.Application/Services.cs) and [`invoice-detail.ts`](web/src/app/features/invoice-detail.ts).

**Concurrent payments cannot overpay an invoice.** `Invoice.Version` is an optimistic concurrency token. If two requests load the same invoice and both pay the full balance, the second save fails and the API returns `409` with "reload and try again". This is covered by a test.

**Events are never lost or sent for rolled-back changes.** Recording a payment writes a `payment.recorded.v1` event to an outbox table *in the same transaction*. A background worker delivers due events, retries failures with exponential backoff (5 s, 10 s, 20 s…), and dead-letters a message after the configured number of attempts. Admins can inspect and replay dead letters from the UI. Handlers are idempotent because delivery is at-least-once. See [`Outbox.cs`](src/FinLedger.Infrastructure/Outbox.cs).

**Money is exact.** Amounts are `decimal` in code and stored as integer cents through an EF Core value converter, so they sort, compare and sum correctly in SQL. Rounding is half away from zero, as on financial statements.

**Fees are configuration, not code.** Processing fees use marginal tiers (like tax brackets) with a floor and a cap, bound from `appsettings.json`:

| Band | Rate |
|---|---|
| First $10,000 | 2.50% |
| $10,000 – $100,000 | 1.50% |
| Above $100,000 | 0.75% |
| Minimum / maximum fee | $1 / $2,500 |

The UI shows a live quote from the server while you type, so the front end never duplicates the rules.

**Reconciliation classifies every line.** Ledger payments in a date range are matched to bank statement lines by reference, and each line lands in exactly one bucket: *matched*, *amount mismatch*, *not in ledger* or *not on statement*. Totals always tie out. CSV parsing on the client reports every bad row at once. `GET /api/reconciliations/ledger.csv` exports the ledger's payments for a period in the same format (with CSV-injection protection), and the screen can load it directly: reconciling it unchanged gives zero breaks, and editing a row shows each kind of break.

**Errors are consistent.** Validation, not-found and conflict errors become RFC 9457 `application/problem+json` responses. Validation returns every field error in one response. Stack traces are never exposed.

**Access is role-based.** `viewer` can read, `operator` can create invoices and record payments, `admin` can also manage the event outbox. This is enforced by authorization policies on the API and mirrored by route guards and conditional UI in Angular.

## Run it

### Option 1: .NET SDK and Node.js

Requirements: .NET 10 SDK and Node.js 22.

```bash
# Terminal 1: API on http://localhost:5080 (API reference UI at /scalar)
dotnet run --project src/FinLedger.Api

# Terminal 2: web app on http://localhost:4200 (proxies /api to the API)
cd web
npm ci
npm start
```

### Option 2: Docker

```bash
docker compose up --build
# Web app: http://localhost:8080    API: http://localhost:5080/scalar
```

### Demo users

| Username | Password | Can |
|---|---|---|
| `viewer` | `viewer-demo` | Read invoices, dashboard, reconciliation |
| `operator` | `operator-demo` | + create invoices, record payments |
| `admin` | `admin-demo` | + inspect and replay outbox events |

These users and the signing key exist only in `appsettings.Development.json`. In any other environment the API refuses to start without a real signing key; a production deployment would delegate sign-in to an identity provider such as Microsoft Entra ID.

### Try the API

```bash
TOKEN=$(curl -s localhost:5080/api/auth/token -H "Content-Type: application/json" \
  -d '{"username":"operator","password":"operator-demo"}' | jq -r .accessToken)

# Quote a fee
curl -s "localhost:5080/api/fees/quote?amount=20000" -H "Authorization: Bearer $TOKEN"

# Record a payment twice with the same key: the second call returns the first payment
INVOICE=$(curl -s "localhost:5080/api/invoices?status=Open&pageSize=1" -H "Authorization: Bearer $TOKEN" | jq -r '.items[0].id')
for i in 1 2; do
  curl -s -o /dev/null -w "%{http_code}\n" -X POST "localhost:5080/api/invoices/$INVOICE/payments" \
    -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
    -H "Idempotency-Key: demo-key-1" -d '{"amount": 100}'
done   # prints 201 then 200
```

## Tests

```bash
dotnet test
cd web && npx ng test --watch=false --browsers=ChromeHeadless
```

Highlights:

- **Fees:** marginal tiers, floor, cap and rounding (theory tests).
- **Idempotency:** a retry does not create a second payment, a second event or a double balance change.
- **Concurrency:** two simultaneous full payments of the same invoice, where only one may succeed.
- **Outbox:** backoff timing, dead-lettering after max attempts, at-least-once delivery creating only one receipt, and unknown event types not being dropped silently.
- **HTTP:** 401 and 403 by role, 400 validation problems, 404 and 409 problem details, and idempotent replay over the wire.
- **Angular:** the interceptor adds tokens only to API calls and signs out on 401; payment retries reuse the idempotency key; CSV errors are reported per row.

## What I would change for production

- **Database:** SQL Server or PostgreSQL with EF Core migrations instead of `EnsureCreated` on SQLite.
- **Messaging:** publish outbox events to Azure Service Bus or Kafka instead of handling them in-process, and use `SELECT … FOR UPDATE SKIP LOCKED` (or a lease column) so several worker instances can share the outbox.
- **Identity:** an external identity provider (Entra ID or another OIDC provider) instead of demo users.
- **Observability:** OpenTelemetry traces and metrics (event lag, dead-letter count) exported to Application Insights or another backend.
