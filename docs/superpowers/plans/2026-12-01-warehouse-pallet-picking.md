# Warehouse Pallet Picking Implementation Plan

> **For agentic workers:** Use superpowers:executing-plans to implement task-by-task. Steps use checkbox syntax for tracking.

**Goal:** Scan and regroup warehouse pallets and pick whole pallets or the complement of retained cartons for sales and transfer issues.

**Architecture:** Keep factory identities immutable; add warehouse pallet membership to stock labels and reuse document carton picking inside a serializable transaction. Portal and Mobile use the same preview/token and command contracts.

**Tech Stack:** .NET 10, EF Core/PostgreSQL, React/TypeScript, Flutter/Dart.

**Spec:** `docs/superpowers/specs/2026-12-01-warehouse-pallet-picking-design.md`

## Global Constraints

- Preserve source traceability, per-carton shipment identity and existing issue-posting ledger semantics.
- Respect warehouse scope, allocation, expiry, locks and optimistic concurrency.
- No production mutation or deployment. Preserve pre-existing Mobile `pubspec.lock` changes.

## Review Focus

- Concurrent carton scans or regrouping must invalidate negative-picking previews.
- A failed member scan must roll back the entire bulk pick.
- Retried requests must not repeat movements or picks; request IDs cannot be reused with different bodies.
- Mixed pallet contents cannot bypass per-batch allocation requirements.
- Existing received factory cartons and subsequent receipts must use consistent membership.

## Tasks

### 1. Warehouse pallet storage and regrouping

Files: domain `WarehousePallet.cs`, `BatchQrLabel.cs`, `WarehouseDocument.cs`; persistence configurations/migration; `WarehouseWork/WarehousePallets.cs`; API `WarehousePalletsController.cs`; authorization catalogs.

Interfaces: pallet detail `{ id, warehouseId, code, version, contentToken, cartons }`; create `{ operationId, warehouseId }`; move `{ operationId, warehouseId, sourceCode?, destinationCode, sourceToken?, destinationToken, cartonCodes, moveAll }`.

- [x] Write integration tests for moving selected/all cartons, source provenance, invalid states/scope and retries; run red.
- [x] Add current membership, backfill and receive integration; implement list/detail/create/move/print and permission mappings.
- [x] Run integration tests and schema migration checks.

### 2. Full and negative picking

Files: `WarehouseWork/PalletPicking.cs`, existing scanning/undo and `CurrentPickingService.cs`, controller actions; integration tests.

Interfaces: GET `/warehouse-documents/{id}/picking-pallet?code=...`; POST `/{id}/pick-pallet` with `{ operationId, palletCode, contentToken, mode, quantity, excludedCartonCodes, expectedVersion }` returns normal `WarehouseWorkResult`.

- [x] Write tests for both Order and Transfer picking, exclusions, stale tokens, quantity limits, rollback and retries; run red.
- [x] Expand a validated selection into existing carton scans, recording method and source pallet; restore membership on undo.
- [x] Run backend tests and migration verification.

### 3. Portal

Files: new warehouse pallet management and picking components under `src/features/warehouse-work`, existing index; component/e2e tests.

- [x] Add management entry to the warehouse trace screen, scan source/destination/cartons and print pallet QR.
- [x] Add full/negative pallet picker to open sales and transfer issue screens, explicit retained-carton progress and confirmation.
- [x] Run TypeScript build, relevant tests and browser checks.

### 4. Mobile

Files: new pallet API/screens/widgets under `lib/features/warehouse/pallets`, existing warehouse documents API/screen; test files.

- [x] Add warehouse pallet management from operations, using real QR scans.
- [x] Add pallet/negative picker to both issue workflows with exact retained-code validation, progress and final confirmation.
- [x] Run Dart formatting/analyze and meaningful API/widget tests.

### 5. Review and delivery

- [x] Review cross-client contracts, authorization, inventory and transfer/return lifecycle; fix issues with regression tests.
- [x] Record verification evidence and remaining device limitations; provide code locations and migration instructions.

## Execution ledger

- 2026-12-01: Repositories started clean except Mobile pubspec.lock (pre-existing). Feature branches created in all three repositories. User explicitly requested implementation following the design discussion, so execution continues without another approval round.
- Ruling: Portal and Mobile were implemented in parallel against the fixed REST contract under the dispatching-parallel-agents skill; backend and transaction tests remained with the primary implementer.
- Backend: 634 unit tests passed; 25 targeted PostgreSQL integration tests passed, including the actual 50-carton / take-40 / retain-10 scenario, real sales allocations, transfer issues, rollback, concurrent conflicts, replay, undo and migration backfill. Disposable localhost cluster on port 55439 only; no production database touched.
- EF reports no pending model changes. The generated schema migration also installs persisted screen/API mappings and derives grants from existing screen permissions.
- Review found and fixed delegated-role migration coverage: mappings include all six business profiles, while default initial API grants remain Admin/WarehouseKeeper. Upgrade regression verifies custom Operator delegation and absence of grants for ordinary Operator. Follow-up review reports no remaining significant findings.
- Portal: 788 unit tests and 13 mocked Chrome workflow tests passed; production build and targeted lint passed. Primary implementer independently reran the production build and seven pallet behavior tests.
- Mobile: 879/879 tests passed, including 26 pallet-specific tests. `flutter analyze --no-pub` reports no issues; formatting and diff checks pass. Required destination rescan after creation, exact uncertain retries, stale-token resets and 1000-carton limits verified. Retry state is retained within the screen; after a forced restart, stale snapshots still prevent duplicate picking on a new request.
- Task-only PostgreSQL cluster and Portal dev server stopped. Feature branches and uncommitted changes remain available for review; no merge, push, production migration or deployment performed. Physical camera scans and physical label printing were not exercised. User-facing workflow and rollout instructions are in `docs/WarehousePalletPicking.md`.
