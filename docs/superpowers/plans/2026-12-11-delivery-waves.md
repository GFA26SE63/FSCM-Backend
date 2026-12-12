# Delivery Waves Implementation Plan

> **For agentic workers:** Use superpowers:executing-plans to implement this plan task-by-task. Execution is authorized by the user's “Ok rồi triển khai đi”.

**Goal:** Propose and approve multiple deliveries for one SO, price each actual batch wave, and settle each DO in full.

**Architecture:** Demand SO plus linked DO execution documents reuse existing allocation, quotation, PO, payment and warehouse services. New wave planning orchestrates supply commitments and approvals without treating forecast production as stock.

**Tech Stack:** .NET 10, EF Core/PostgreSQL, React/TypeScript, Flutter/Dart; existing dependencies only.

**Spec:** `docs/superpowers/specs/2026-12-11-delivery-waves-design.md`

## Global Constraints

- Preserve original dirty checkouts. Integrate task-only changes into isolated feature worktrees based on current origin/develop.
- User additionally authorized merge to develop, DEV migration/deployment and deployed verification. No staging/production changes or secret output.
- Prices come from actual batches; every DO payment must settle the full outstanding adjusted amount.
- User approved the business design and implementation; continue without asking for another procedural approval.

## Review Focus

- Two SOs competing for the same production or inventory commitment must not double promise quantities.
- No schedule confirmation or quotation disclosure before Admin/Operator approval.
- Replayed prepare/accept/payment requests must not duplicate DOs, stock reservations or collections.
- Unknown supply dates and aggregate production periods must not invent available stock or delivery dates.
- Parent SO must not duplicate monetary totals, execution work or premature completion.

### Task 1: Planning rules and persistence

Files: `src/FSCM.Application/Features/DeliveryWaves/*`, `src/FSCM.Domain/Entities/DeliveryWave*.cs`, `src/FSCM.Persistence/DeliveryWaves/*`, entity configurations and migrations.
Interfaces: planner accepts remaining demand, eligible source quantities and existing commitments; returns dated source-specific waves plus unscheduled remainder. Store persists versioned waves under the demand SO.
- [x] Write and run failing scheduling tests for partial stock, future production, prior commitments and unknown dates.
- [x] Implement planner and additive demand/DO document fields and wave persistence.
- [x] Verify unit tests and persistence model/migration.

### Task 2: Capture, approvals and DO execution

Files: order capture, delivery-wave service/controller, quote service/store, authorization catalog.
Interfaces: capture creates a demand plan; propose/edit/approve/confirm/prepare/approve-quote endpoints have actor and expected-version checks. Prepare idempotently creates one child DO using the existing execution pipeline.
- [x] Add failing workflow tests, implement transitions and source revalidation, then run workflow tests.
- [x] Route new order capture through planning, retain legacy execution, block demand SO execution bypasses.
- [x] Require Admin/Operator approval of actual DO price before retailer quote access/decision.

### Task 3: Full settlement and production supply

Files: payment receipt/debt checkout services, production schedule integration and factory schedule editor.
Interfaces: DO settlement validates exact remaining payable amount, while legacy partial-receipt data remains readable. Daily production exposes destination warehouse and ready date.
- [x] Add and watch failing payment tests for underpayment/overpayment and multi-DO full settlement.
- [x] Implement validation at every collection boundary and provider creation, preserving idempotent replay and adjustments.
- [x] Expose production supply safely and verify scheduling uses net commitments.

### Task 4: Portal and mobile flows

Files: delivery-wave API/components, order detail, retailer DO links and quote/payment copy.
Interfaces: portal staff proposes/edits/approves/prepares/reviews; retailer confirms schedules and follows individual DO quote/payment/receipt actions.
- [x] Add focused UI behavior tests and implement accessible loading/error/version-refresh states.
- [x] Wire portal and mobile order detail; label DO amounts and full-payment behavior consistently.
- [x] Run frontend build/tests and Flutter analyze/tests.

### Task 5: End-to-end verification and review

- [x] Run backend unit/integration tests, migration/model consistency checks, frontend tests/build and relevant Flutter tests.
- [x] Review changed boundaries for access control, races, receipts and parent aggregation; fix reproducible findings.
- [x] Record verification evidence and remaining external-environment limits; deliver paths and deployment prerequisites.

## DEV release authorization

The user explicitly requested merge, deploy to dev, and live testing. Factory PR #62 merged; backend, portal, mobile use separate PRs and must pass existing CI before merge. Observe Azure by exact source SHA; Vercel and the signed staging APK target the DEV backend. Live verification remains pending until all required deployments complete.
