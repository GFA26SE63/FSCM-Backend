# Production Coordination Implementation Plan

> Use superpowers:executing-plans with TDD; independent factory and client modules may use focused parallel agents after the shared contract is fixed. User already authorized implementation and DEV release.

**Goal:** Complete production distribution planning, versioned supply change handling, FCFS cutoffs and protected FEFO execution.
**Architecture:** Factory publishes stable warehouse distribution sources with net received quantities. Backend serializes shared wave holds and reconciles due demand in server-receipt order. Existing DO/quote/payment execution remains the financial boundary.
**Tech Stack:** Existing .NET10/EF PostgreSQL, factory JavaScript, React/TypeScript and Flutter; no new runtime dependency.
**Spec:** docs/superpowers/specs/2026-12-12-production-coordination.md

## Global Constraints
- Work only in the four attached isolated worktrees on feat/production-coordination-20261212; preserve dirty original checkouts.
- DEV only. Additive migrations and explicit legacy backfills; no token/password output, no simulated real money transfers.
- FCFS orders; preserve existing FEFO/MLOR engine. Never charge parent demand or price unproduced forecasts.
- Shared contracts are in the spec. Each worker owns only its assigned repositories/files.

## Review Focus
- Published edits do not lose old source IDs; cancelled/received supply is not confused with physical arrivals.
- Five concurrent drafts cannot promise the same30 cartons100 times; late approval/prepare cannot jump FCFS.
- Quantity reductions, moved dates/warehouses and stock expiry affect only unexecuted promises and trigger reconfirmation.
- Snapshot outage, retries and concurrent jobs preserve holds and do not duplicate DO/PO/receipts.
- Partial actual receipts and linked/unlinked legacy production do not double-count stock and forecast.

### Task1: Factory distribution lifecycle (factory worker)
Files: Models/FactoryEntities.cs, Models/Contracts.cs, Data/FactoryDbContext.cs, Services/ProductionSchedules.cs and production/receipt partials, Program.cs, wwwroot/app.js/index.html, migrations, factory tests.
- [ ] Write/run failing domain and browser tests for split warehouse/date quantities, assigned-total validation, edit reload and publish/cancel versions.
- [ ] Implement drafts/published stable distribution rows and net receipt feed per spec; link actual production without breaking legacy executions.
- [ ] Run .NET/JavaScript/PostgreSQL tests and EF model/migration checks; commit scoped changes.

### Task2: Shared FCFS planner and held stock (root backend)
Files: Features/DeliveryWaves, Domain delivery entities, Persistence/DeliveryWaves and AllocationRuns, background job/DI/controllers/permissions/migration.
- [ ] Add failing tests for five orders, next-day rollover, partial supply, delayed/changed supply and physical-source theft.
- [ ] Implement cutoff queue and globally serialized FCFS replanning; preserve manual decisions while feasible and mark changed schedules for review.
- [ ] Protect wave-owned physical batch quantities at real allocation; block unmaterialized production preparation; keep legacy reservations safe.
- [ ] Add versioned source/audit metadata, migration/backfill and staff cutoff API; verify with real PostgreSQL concurrency tests.

### Task3: Portal/mobile integration (client worker)
Files: portal delivery-waves, allocation batch page/API; mobile delivery_plan model/API/delivery_demand_view; focused tests.
- [ ] Add failing behavior tests; implement queued cutoff/impact/reconfirmation states and stock-only preparation affordance.
- [ ] Add staff grouped cutoff view/run action, existing per-SO review links, safe parent withdrawal/reload.
- [ ] Run lint/build/browser tests and Flutter format/analyze/tests; commit repository-specific changes.

### Task4: Integrate and release (root)
- [ ] Review independent modules against shared contract, run full final tests and independent adversarial review; fix findings.
- [ ] Verify factory batch-receipt lineage and backend feed consumption with live-like PostgreSQL fixtures covering all acceptance examples.
- [ ] Merge factory -> backend -> portal/mobile after CI; observe exact DEV deployment SHAs and migrations.
- [ ] Live smoke factory revision/warehouse distribution, five-order cutoff, capacity change/reconfirmation, DO/PO/full checkout; clean owned QA schedules and record evidence.
