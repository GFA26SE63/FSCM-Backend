# Production coordination progress

Authorization: implement complete discussed gaps; merge/deploy DEV and test. No additional procedural approval required.

Orchestration ruling: dispatching-parallel-agents applies to isolated factory and client modules and actual-allocation safeguards. Root owns shared queue/persistence integration. This explicit domain dispatch overrides executing-plans inline preference; do not run overlapping implementers on same files.

- Factory: multiwarehouse versioned release + actual receipts + JS/.NET/PostgreSQL tests green, review in progress.
- Clients: queue, impact, stock preparation, withdrawal and grouped cutoff view in progress.
- Backend: pure FCFS scenarios implemented; integration and durable holds in progress. Native allocation engine retains FEFO/MLOR.
- Release: not yet merged or deployed for this scope. Previous release evidence does not prove this scope.

Engineering decisions: advisory lock867530912 serializes planner and actual allocations; all tentative holds count; factory outage preserves existing plans and retries. Source refresh with identical business waves retains review; changes to warehouse/date/per-wave quantities require review and reconfirmation. Net factory forecast subtracts warehouse receipts, never output or dispatch alone.

## Integration verification before PR
- Pure planner and native batch policy:760 unit tests pass, including FCFS, partial shortage, FEFO, date bounds and retained manual splits.
- Targeted PostgreSQL/API:5 pass, including simultaneous jobs, five orders, next-day capacity, reduced/version-only supply, outage, receipt replacement, DO-owned stock, rejected partial settlement, and cancelled-child recovery.
- Full local integration run covered169 passes and38 environment-gated skips; its catalog-role-attribute failure was fixed and the catalog regression passes. Hosted CI supplies all PostgreSQL environment gates.
- Portal830 tests, lint/build,5 Chromium scenarios pass. Mobile938 tests, analyze pass; CI formatting correction applied.
- Factory9 PostgreSQL/.NET and39 JavaScript tests pass; CI concurrency exposed an EF-wrapped serialization conflict, now handled and CI passes. Factory PR63 merged into develop145d1116.
- During pending receipt ACK for relevant SKUs, reconciliation preserves existing holds until stock and factory net supply agree. Accepted physical waves can prepare independently during factory outages. No actual payments or production history is rewritten.
