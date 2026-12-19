# ledger-pulse

A real-time **double-entry financial ledger**, **automated settlement reconciliation engine**, and **live telemetry dashboard** built with **.NET 10**, **PostgreSQL 16**, **SignalR**, and **Angular 22**.

`ledger-pulse` demonstrates deterministic concurrency control (`FOR UPDATE` row locking), idempotent transaction ingestion, zero-sum immutable accounting, and sub-second anomaly alerting under simulated high-throughput and adversarial ("chaos") workloads.

---

## Architecture Overview

```mermaid
flowchart LR
    subgraph Client["Angular 22 Dashboard (Standalone + Signals)"]
        UI[Live Telemetry & Controls]
        Store[SignalR State Store]
    end

    subgraph API[".NET 10 Minimal API & SignalR Hub"]
        Endpoints["Minimal API Endpoints
(/api/transfers, /settlements, /simulator)"]
        Ledger["LedgerService
(Double-Entry + Idempotency)"]
        Recon["ReconciliationService
(Anomaly Detection)"]
        Sim["TrafficSimulatorService
(IHostedService + Chaos Engine)"]
        Hub["LedgerHub (/hubs/ledger)"]
    end

    subgraph DB["PostgreSQL 16"]
        Accounts[(Accounts
FOR UPDATE Lock)]
        Journal[(JournalTransactions
Unique IdempotencyKey)]
        Entries[(LedgerEntries
Immutable DEBIT/CREDIT)]
        Settlements[(SettlementRecords & Alerts)]
    end

    UI -- "REST / Commands" --> Endpoints
    Sim -- "Generates Transfers & Chaos" --> Ledger
    Sim -- "Generates Settlements" --> Recon
    Endpoints --> Ledger
    Endpoints --> Recon
    Ledger -- "Deterministic Lock & Commit" --> Accounts
    Ledger -- "Zero-Sum Write" --> Journal
    Ledger -- "Append-Only" --> Entries
    Recon -- "Cross-Check & Flag" --> Settlements
    Ledger -- "ReceiveTransaction" --> Hub
    Recon -- "ReceiveAlert" --> Hub
    Sim -- "ReceiveMetrics (1s)" --> Hub
    Hub == "WebSockets" ==> Store
    Store --> UI
```

---

## Core Financial & Concurrency Guarantees

### 1. Double-Entry Immutable Accounting
* Every transfer writes **one** `JournalTransaction` header and **at least two** append-only `LedgerEntry` rows (`DEBIT` and `CREDIT`).
* **Zero-Sum Invariant:** `SUM(Debit.Amount) == SUM(Credit.Amount)` is validated prior to persistence.
* **Immutability:** `JournalTransactions` and `LedgerEntries` are never updated or deleted; corrections require offsetting reversal entries.

### 2. Idempotency Enforcement
* `JournalTransaction.IdempotencyKey` (`VARCHAR(100)`) is backed by a `UNIQUE` PostgreSQL index.
* Replayed requests return the original committed `TransactionDto` (`200 OK`) without re-applying balance mutations. Concurrent duplicate submissions racing at the database layer catch PostgreSQL unique constraint violation `23505` and safely return the committed record.

### 3. Deadlock-Free Concurrency (`FOR UPDATE`)
* All balance-mutating operations run inside an explicit `IDbContextTransaction`.
* Involved `Account` rows are locked in **ascending `Id` order** (`ORDER BY "Id" ASC FOR UPDATE`) before reading balances, eliminating lock-order deadlocks and preventing concurrent overdrafts.

```mermaid
sequenceDiagram
    autonumber
    participant Client as Caller / Simulator
    participant API as LedgerService (.NET 10)
    participant PG as PostgreSQL 16
    participant Hub as SignalR (/hubs/ledger)

    Client->>API: POST /api/transfers (IdempotencyKey)
    API->>PG: SELECT * FROM "JournalTransactions" WHERE "IdempotencyKey" = @key
    alt Already Exists
        PG-->>API: Existing Transaction
        API-->>Client: 200 OK (Cached TransactionDto)
    else New Transfer
        API->>PG: BEGIN TRANSACTION
        API->>PG: SELECT * FROM "Accounts" WHERE "Id" = ANY(@ids) ORDER BY "Id" ASC FOR UPDATE
        alt Sufficient Funds
            API->>PG: UPDATE "Accounts" SET "Balance" = ...
            API->>PG: INSERT "JournalTransactions" & Immutable "LedgerEntries"
            API->>PG: COMMIT
            API->>Hub: ReceiveTransaction(TransactionDto)
            API-->>Client: 201 Created
        else Overdraft / Race Condition Blocked
            API->>PG: ROLLBACK
            API->>PG: INSERT "ReconciliationAlerts" (BlockedRaceCondition)
            API->>Hub: ReceiveAlert(ReconciliationAlertDto)
            API-->>Client: 409 Conflict
        end
    end
```

### 4. Exact Monetary Precision
* All monetary columns (`Balance`, `Amount`, `ExpectedAmount`, `SettledAmount`) use `decimal` in C# and `NUMERIC(18,4)` in PostgreSQL. Floating-point types (`double`/`float`) are strictly prohibited.

### 5. Automated Settlement Reconciliation
External clearing events (`SettlementRecord`) are continuously cross-checked against committed ledger entries, automatically raising `ReconciliationAlert` events for:
* **`AmountMismatch`**: Settled amount differs from the ledger transaction amount.
* **`MissingLedgerEntry`**: Settlement references an unknown transaction or external reference ID.
* **`DuplicateSettlement`**: Multiple settlement webhooks arrive for the same `ExternalReferenceId`.
* **`BlockedRaceCondition`**: Concurrent transfer attempt blocked from driving an account balance negative.

---

## Tech Stack

| Layer | Technology |
| :--- | :--- |
| **Backend** | .NET 10 Web API, C# 13 Minimal APIs, EF Core 9 (`Npgsql`), ASP.NET Core SignalR |
| **Database** | PostgreSQL 16 (via Docker Compose) |
| **Frontend** | Angular 22 (Standalone Components, Angular Signals), Tailwind CSS, `@microsoft/signalr` |

---

## Quick Start (Local Development)

### Prerequisites
* [.NET 10 SDK](https://dotnet.microsoft.com/download)
* [Node.js 20+](https://nodejs.org/) & Angular CLI
* [Docker & Docker Compose](https://docs.docker.com/get-docker/)

### 1. Start PostgreSQL 16
```bash
docker compose up -d
```

### 2. Run the .NET 10 Backend API
EF Core automatically applies database migrations and seeds 6 initial clearing/operating accounts on startup:
```bash
dotnet run --project backend/LedgerPulse.Api
```

### 3. Run the Angular 22 Dashboard
```bash
npm install --prefix frontend/ledger-ui
npm start --prefix frontend/ledger-ui
```
Open **`http://localhost:4200`** in your browser.

---

## Demo Walkthrough Notes

Use the simulator controls in the top bar of the dashboard to walk through system behavior live:

1. **Baseline Traffic (`Start Traffic`)**
   * Click **Start Traffic** to activate `TrafficSimulatorService`.
   * Observe live double-entry transfers streaming into the **Live Ledger Stream** (`tabular-nums`), account balances updating in real time, and **System Metrics** (TPS, Total Volume, Total Transactions) ticking every 1 second over `/hubs/ledger`.
2. **Adversarial Stress Test (`Trigger Chaos`)**
   * Click **Trigger Chaos** to inject three concurrent failure modes:
     * **Duplicate Webhooks:** Replays identical `IdempotencyKey` transfers and duplicate settlement events—verify balances are only debited/credited once while duplicate settlements trigger `DuplicateSettlement` alerts.
     * **Concurrent Overdraft Race:** Fires parallel transfers attempting to drain the same account simultaneously—verify `ORDER BY "Id" ASC FOR UPDATE` serializes access, prevents negative balances, and emits `BlockedRaceCondition` alerts.
     * **Mismatched & Orphan Settlements:** Injects clearing records with altered amounts and missing ledger references—verify immediate `AmountMismatch` and `MissingLedgerEntry` cards appear in the **Reconciliation & Anomaly Feed**.
3. **Alert Resolution (`Resolve`)**
   * Click **Resolve** on any discrepancy card (`PATCH /api/alerts/{id}/resolve`) to acknowledge the anomaly and watch the **Active Discrepancies** KPI decrement in real time.

---

## Key API Endpoints

| Method | Endpoint | Description |
| :--- | :--- | :--- |
| `GET` | `/api/accounts` | List all ledger accounts and current `NUMERIC(18,4)` balances |
| `POST` | `/api/transfers` | Execute an idempotent double-entry transfer |
| `GET` | `/api/transfers` | Retrieve the latest 50 committed journal transactions |
| `POST` | `/api/settlements` | Ingest an external settlement record and run reconciliation checks |
| `GET` | `/api/alerts` | Retrieve active reconciliation alerts |
| `PATCH` | `/api/alerts/{id}/resolve` | Mark a reconciliation alert as resolved |
| `POST` | `/api/simulator/start` | Start background simulated traffic |
| `POST` | `/api/simulator/stop` | Pause background simulated traffic |
| `POST` | `/api/simulator/chaos` | Trigger duplicate webhooks, race conditions, and mismatched settlements |
| `WS` | `/hubs/ledger` | SignalR hub (`ReceiveTransaction`, `ReceiveAlert`, `ReceiveMetrics`) |
