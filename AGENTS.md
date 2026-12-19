# AGENTS.md — Live Financial Ledger & Reconciliation Monitor (`ledger-pulse`)

## 1. Project Overview
`ledger-pulse` is a real-time double-entry financial ledger, settlement reconciliation engine, and live telemetry dashboard. It demonstrates deterministic concurrency control, idempotent transaction processing, automated anomaly detection, and sub-second WebSocket streaming.

---

## 2. Tech Stack & Exact Versions
- **Backend:** .NET 10 Web API (`net10.0`), C# 13, Minimal APIs, Entity Framework Core 9 (`Npgsql.EntityFrameworkCore.PostgreSQL`), ASP.NET Core SignalR.
- **Database:** PostgreSQL 16 (configured via `docker-compose.yml`).
- **Frontend:** Angular 22 (Standalone Components, Angular Signals, `zoneless` or standard change detection), Tailwind CSS, `@microsoft/signalr`.

---

## 3. Repository & Directory Structure
Maintain a clean separation between backend API, domain/persistence, and frontend UI:
```text
/
├── AGENTS.md
├── docker-compose.yml          # PostgreSQL 16 service
├── backend/
│   └── LedgerPulse.Api/
│       ├── Domain/             # Entities (Account, JournalTransaction, LedgerEntry, SettlementRecord, ReconciliationAlert) & Enums
│       ├── Persistence/        # LedgerDbContext, EF Core configurations, migrations, startup seeder
│       ├── Services/           # LedgerService, ReconciliationService, TrafficSimulatorService, MetricsBroadcaster
│       ├── Hubs/               # LedgerHub & strongly-typed client interface
│       ├── Endpoints/          # Minimal API route groups (/api/accounts, /api/transfers, /api/settlements, /api/simulator)
│       ├── Contracts/          # DTOs (TransactionDto, ReconciliationAlertDto, SystemMetricsDto, Request/Response records)
│       └── Program.cs
└── frontend/
    └── ledger-ui/              # Angular 22 workspace
        └── src/app/
            ├── core/
            │   ├── models/     # TypeScript interfaces matching backend DTOs
            │   └── services/   # SignalRService (Signal-based state) & LedgerApiService
            └── features/
                └── dashboard/  # Live KPI cards, Ledger Stream, Reconciliation Alerts, Simulator Controls
```

---

## 4. Core Domain & Database Invariants (STRICT)

### 4.1 Double-Entry Accounting
- Every financial transfer must create **one** `JournalTransaction` header and **at least two** immutable `LedgerEntry` rows (`DEBIT` and `CREDIT`).
- **Zero-Sum Rule:** Within every `JournalTransaction`, `SUM(Debit.Amount) == SUM(Credit.Amount)` must hold strictly. Reject unbalanced transactions before hitting the database.
- **Immutability:** Never `UPDATE` or `DELETE` rows in `JournalTransactions` or `LedgerEntries`. Corrections require an offsetting reversal transaction.

### 4.2 Idempotency
- `JournalTransaction.IdempotencyKey` (`VARCHAR(100)`) must have a **UNIQUE** database index.
- On incoming transfer requests, check for an existing `JournalTransaction` by `IdempotencyKey`.
- If found, return `200 OK` with the existing `TransactionDto` immediately without mutating balances or emitting duplicate ledger entries. Handle unique constraint race violations (`23505` in PostgreSQL) gracefully by catching, rolling back, and returning the committed record.

### 4.3 Concurrency & Deadlock Prevention
- All balance-mutating operations must execute inside an explicit `IDbContextTransaction` (`BeginTransactionAsync`).
- **Deterministic Row Locking:** Always lock involved `Account` rows in ascending `Id` order using raw SQL `FOR UPDATE` before reading or modifying `Balance`:
  ```sql
  SELECT * FROM "Accounts" WHERE "Id" = ANY(@ids) ORDER BY "Id" ASC FOR UPDATE;
  ```
- Verify sufficient funds (`SourceAccount.Balance >= Amount`, unless `AllowOverdraft == true` for system clearing accounts) **after** acquiring the lock.
- If a concurrent race condition attempts to overdraft an account, roll back the transaction, emit a `ReconciliationAlert` (`BlockedRaceCondition`), broadcast it via SignalR, and return `409 Conflict`.

### 4.4 Monetary Precision
- Use `decimal` in C# and `NUMERIC(18,4)` in PostgreSQL for all monetary columns (`Balance`, `Amount`, `ExpectedAmount`, `SettledAmount`).
- **Forbidden:** Never use `double`, `float`, or `Math.Round` with floating-point types for financial math.

### 4.5 Reconciliation Engine
- External clearing events are recorded as `SettlementRecord` rows (`ExternalReferenceId`, `TransactionId`, `SettledAmount`, `Status`).
- Automatically cross-check incoming settlements against `JournalTransactions` and create a `ReconciliationAlert` row (plus SignalR broadcast) when any discrepancy occurs:
  - `AmountMismatch`: `SettlementRecord.SettledAmount != JournalTransaction.Amount`
  - `MissingLedgerEntry`: `SettlementRecord` references a `TransactionId` or `ExternalReferenceId` not present in `JournalTransactions`
  - `DuplicateSettlement`: Multiple `SettlementRecord` events received for the same `ExternalReferenceId`

---

## 5. SignalR Hub Contract (`/hubs/ledger`)
Use a strongly-typed hub `Hub<ILedgerClient>` mapped at `/hubs/ledger`. Method names and payload shapes must match across backend C# DTOs and frontend TypeScript interfaces:

1. **`ReceiveTransaction(TransactionDto tx)`**
   - Broadcast immediately after a `JournalTransaction` commits to PostgreSQL.
2. **`ReceiveAlert(ReconciliationAlertDto alert)`**
   - Broadcast immediately whenever a discrepancy (`AmountMismatch`, `MissingLedgerEntry`, `DuplicateSettlement`) or blocked race condition occurs.
3. **`ReceiveMetrics(SystemMetricsDto metrics)`**
   - Broadcast every **1,000 ms** by a background timer service containing current `TransactionsPerSecond` (TPS), `TotalVolume` (`decimal`), `TotalTransactions` (`long`), and `OpenDiscrepancyCount` (`int`).

---

## 6. Demo & Traffic Simulator Requirements
Implement `TrafficSimulatorService` as an in-process `IHostedService` (thread-safe state managed via `Interlocked` / `SemaphoreSlim` / `CancellationTokenSource`):
- **Startup State:** Seed 6–8 realistic accounts (e.g., `Treasury Clearing`, `Merchant Settlement`, `Operating Reserve`, `Customer Escrow`, `FX Liquidity Pool`) if the database is empty. Simulator starts paused or at a gentle baseline rate.
- **Control Endpoints (Minimal APIs):**
  - `POST /api/simulator/start` — Starts generating realistic valid double-entry transfers across seeded accounts (e.g., 5–15 TPS) alongside matching settlement confirmations.
  - `POST /api/simulator/stop` — Pauses background traffic generation cleanly.
  - `POST /api/simulator/chaos` — Executes an immediate burst of adversarial scenarios to showcase system resilience:
    1. **Duplicate Webhooks:** Replays identical `IdempotencyKey` transfers and duplicate `SettlementRecord` payloads.
    2. **Race Conditions:** Fires concurrent parallel transfers draining the exact same account simultaneously to prove `FOR UPDATE` locking prevents negative balances.
    3. **Mismatched & Orphan Settlements:** Submits settlements with altered amounts (`AmountMismatch`) and unknown transaction IDs (`MissingLedgerEntry`) to trigger live `ReceiveAlert` events.

---

## 7. Frontend Architecture & UX Guidelines (Angular 22)
- Use **Standalone Components** and **Angular Signals** (`signal`, `computed`, `effect`) for all reactive state; avoid legacy `NgModules` and manual `BehaviorSubject` boilerplate where Signals suffice.
- **SignalR State Store:** Maintain rolling buffers in `LedgerSignalRService` (e.g., cap live transaction feed at the latest 50 items and alerts at 50 items to prevent DOM bloat during high TPS bursts).
- **Dashboard Layout (Tailwind CSS):**
  - **Top Bar:** Connection status pill (`Connected` / `Reconnecting`), Simulator controls (`Start Traffic`, `Stop`, `Trigger Chaos`), and live KPI cards (`TPS`, `Total Volume`, `Active Discrepancies`).
  - **Account Balances Grid:** Real-time cards reflecting balance updates as transfers commit.
  - **Live Ledger Stream:** Scrolling table showing `Timestamp`, `IdempotencyKey`, `Debit -> Credit` accounts, `Amount` (formatted with tabular numerals `tabular-nums`), and `Status`.
  - **Reconciliation & Anomaly Feed:** High-visibility alert cards color-coded by discrepancy type (`AmountMismatch`, `MissingLedgerEntry`, `DuplicateSettlement`, `BlockedRaceCondition`) with a one-click `Resolve` action (`PATCH /api/alerts/{id}/resolve`).

---

## 8. Coding Standards & Verification Checklist
- **Backend Conventions:**
  - Use C# 13 `record` types for DTOs and Minimal API request/response contracts.
  - Configure CORS explicitly in `Program.cs` to allow the Angular dev server (`http://localhost:4200`) with `.AllowCredentials()` (required for SignalR).
  - Apply EF Core migrations automatically on startup (`await db.Database.MigrateAsync()`) with retry logic while waiting for Docker PostgreSQL readiness.
- **Verification Commands:**
  - Database: `docker compose up -d`
  - Backend build & run: `dotnet build backend/LedgerPulse.Api` and `dotnet run --project backend/LedgerPulse.Api`
  - Frontend build & run: `npm install --prefix frontend/ledger-ui` and `npm start --prefix frontend/ledger-ui`
- **Definition of Done:**
  1. Solution builds cleanly with zero compiler errors.
  2. `POST /api/transfers` enforces double-entry, idempotency, and `FOR UPDATE` locking.
  3. Clicking **Trigger Chaos** in the UI visibly blocks overdraft race conditions, deduplicates replays, and pops live `ReconciliationAlert` cards without negative account balances.
