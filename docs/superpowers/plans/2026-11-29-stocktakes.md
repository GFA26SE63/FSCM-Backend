# Warehouse Stocktakes Implementation Plan

> **For agentic workers:** Implement the agreed API contract and independent portal/authorization domains using `superpowers:dispatching-parallel-agents`; use TDD for the stock and permission behavior. Coordinator integrates and runs verification plus an independent code review.

**Goal:** Let warehouse keepers count real inventory and obtain reviewed, traceable inventory corrections.
**Architecture:** Dedicated documents, optimistic inventory/QR snapshots, transactional approval and existing inventory/audit ledger. Independent portal and authorization work consume the fixed REST contract.
**Tech Stack:** .NET 10, EF Core/PostgreSQL, React/TypeScript, existing UI and tests.
**Spec:** `docs/superpowers/specs/2026-11-29-stocktakes-design.md`

## Global Constraints

- Preserve all pre-existing working tree changes. No commits, publication or shared-database migration.
- Count physical, including reserved and locked stock; protect allocations and QR identities.
- Scope warehouse keepers to assigned warehouses; approval requires a distinct exact API capability.

## Review Focus

- Movement after snapshot must block approval and require recount.
- Lost responses and retries must not duplicate adjustments.
- QR stock must never acquire synthetic carton identities.
- Zero is a valid count; blank is uncounted.
- Existing built-in roles get the feature; custom roles do not gain it automatically.

### Task 1: Inventory document and adjustment engine (coordinator)

- [x] Add failing policy tests for counts, state transitions, snapshot checks and protected quantities.
- [x] Add domain document/line/label snapshots, EF configuration/migration and REST service/controller.
- [x] Add real PostgreSQL workflow tests including retries, stale QR, recovery, scope and rollback.

### Task 2: Portal (independent frontend agent)

- [x] Implement feature and tests against the fixed API contract, menu, route and screen catalog.
- [x] Build and run frontend unit and browser workflow tests.

### Task 3: Authorization (independent backend authorization agent)

- [x] Test and implement exact Stocktakes operations, screen mapping, grants, and migration for persisted built-in roles.
- [x] Preserve separation of count versus approval capabilities and scope in service.

### Task 4: Integration and review (coordinator + independent reviewer)

- [x] Verify generated migration/snapshot, full unit suites, relevant database/browser workflows, builds and diff whitespace.
- [x] Review the whole feature independently, fix material findings and rerun affected checks.
- [x] Report functionality, verification evidence and deployment/migration requirements.

## Verification outcome

Backend unit tests: 599/599. Frontend unit tests: 761/761. Disposable PostgreSQL/API stocktake workflows: 10/10. Browser fixture workflows (Edge, desktop/mobile): 9/9. API and portal builds pass; EF reports no pending model changes. Permission migration SQL applied twice against isolated fixtures with no duplicate grants/mappings. Test PostgreSQL cluster stopped afterward.

Independent review findings fixed and regression-covered: lock/root-QR creation versus stocktake concurrency, issued Picked exclusion, missing-QR recovery after inspect, persistent QR tracking, long reason handling, exact Submit-only capability, QR refresh entity tracking, malformed count arrays and transfer-report classification. Full reasons remain in documents/ledger; QR event note uses existing 500-character limit. Integer cartons and optimistic recount are documented implementation decisions. No shared-database migration, push or Azure deployment performed.
