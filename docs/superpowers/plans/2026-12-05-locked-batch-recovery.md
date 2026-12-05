# Locked batch recovery implementation plan

> Execute inline using superpowers:executing-plans and test-driven-development, with a fresh whole-change review before merging.

**Goal:** Recover locked allocations without increasing accepted prices, settle cheaper replacements and notify the retailer.

**Architecture:** A dedicated persistence recovery service uses the existing allocation policy/pricing and stores immutable audit reports. Inventory lock creation invokes it and an explicit retry endpoint handles existing locks. Existing manual refund verification remains the completion gate.

**Tech stack:** .NET 10, EF Core/Npgsql, xUnit, React/TypeScript.

**Spec:** ../specs/2026-12-05-locked-batch-recovery-design.md

## Constraints and decisions

- User confirmed price caps for both credit and prepaid; no second acceptance is required for a non-increasing price.
- Preserve unrelated work in the original checkout; implement against the latest origin/develop.
- Reuse existing audit storage and refund records; no new database schema is needed.
- Preserve original Payment.Amount and SalesOrder.FinalAmount as contractual totals; reduce AdjustedAmount only. Commercial allocation prices and recovery reports represent the adjusted amount. Delivery retains its original-total invariant.
- Retain released allocations for audit but filter them from current allocation/price views and PO creation.
- Before acceptance, update the pending quote version; accepted orders retain their accepted quote and original contractual total.
- Partial locks recover only enough reserved allocation fragments to eliminate the overlap; unscanned open document lines for those fragments are invalidated, leaving other orders untouched.
- Picked/issued goods require warehouse handling, and are never silently rewritten or automatically cancelled.

## Review focus

Repeated recovery, concurrent locks, original versus adjusted price reconciliation, shared warehouse documents, refund notification repair after a failed publication.

## Tasks

1. Financial policy and refund publication
   - [x] Add failing regression cases for higher/equal/lower prices, part splitting, prior collections and full cancellation.
   - [x] Implement capped replacement pricing and refund publication on idempotent verification replay.
   - [x] Run focused unit tests.
2. Locked allocation recovery
   - [x] Add PostgreSQL tests exercising actual allocation, locks, reservations, picking, financial reduction, linked refunds, replay and cancellation.
   - [x] Implement complete replacement planning before mutation, transactionally apply affected fragments, settle obligations and publish notifications.
   - [x] Add automatic invocation, authorized retry/report endpoints and integration coverage.
3. Portal and verification
   - [x] Expose retry and recovery history on the existing batch page, including original/new price, charged amount, absorbed increase and linked refund.
   - [x] Run backend suites, relevant PostgreSQL workflows, frontend checks and browser verification where available.
   - [ ] Obtain independent review, address findings, commit only this change and merge into develop.

## Progress

- Design review completed against the initial checkout; updated constraints reflect newer develop warehouse quantity-lock handling.
- User confirmed credit caps and authorized merge to dev (repository branch is develop).
- New API operations default to Admin only; no existing role is granted additional permissions.
- Manual lock creation invokes recovery. Previously recorded and nightly expiry locks use the explicit Admin retry action; picked/quarantined goods remain warehouse handling.
- Review corrections verified with failing regression cases: emptied warehouses excluded from delivery expectations, safe A→B→A list reuse, matching shipments for new backorder parts, late PayOS collection refunds, and replacement HSD snapshot codes.
- Unit baseline: 705 passing; current unit suite: 706 passing. Portal: 813 passing and production build passing. Full integration suite: 146 passing, 49 environment-dependent cases skipped; dedicated PostgreSQL workflows run separately.
