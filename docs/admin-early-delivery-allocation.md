# Admin: phân bổ ngay SO đang chờ

Corrected 2026-12-13 to match the requested global scope. Admin calls
`POST /api/v1/delivery-planning/allocate-now` with `{}`; the response is `{ "processed": N }`.
The portal exposes **Phân bổ tất cả đơn chờ** on the allocation queue and queued SO details. Both locations call the same global endpoint, without an order ID or selected rows.

- This explicitly bypasses the saved cutoffs of **all active queued demand SOs**, without changing those cutoffs or global configuration. It covers every queued cutoff group, regardless of UI pagination, filters or the SO page used to trigger it.
- All queued SOs in the locked snapshot are planned in received-time / order-code / ID order. Existing proposals and active DO claims remain protected. New orders arriving after that snapshot wait for the next run.
- Weighted FEFO, MLOR, route/ETA eligibility, stock locks and published net production supply use the same planner as scheduled runs. Shortages remain **Unscheduled**; a click does not manufacture stock or promise unsupported dates.
- Output is **AwaitingApproval**. Staff review and retailer schedule confirmation still follow; actual batches, HSD prices, DO quotes, PO creation and full-DO settlement keep their existing gates.
- Admin only, enforced in the service even if another role is manually granted the API capability. No migration is needed: authenticated Admin owns catalogued operations. The operation is not included in other roles' default grants or mappings.
- The common serializable advisory lock makes duplicate/concurrent global runs safe: the first processes the queue; a replay returns zero if no new orders have arrived. Actor, a shared run ID, scope `AllQueued`, every affected plan, saved cutoff, run time and version are audited.
- A missing/invalid factory feed or pending receipt acknowledgement fails the manual request without changing plans. If existing production promises exceed the current released source, reconcile existing schedules using **Chạy lập lịch đến hạn** first, then retry. This protects stock that has just arrived from being consumed before those promises are reconciled.

The existing `/delivery-planning/run` remains due-only. It does **not** bypass future cutoffs; this endpoint is the deliberate Admin exception to that rule in the production-coordination specification.

The old order-scoped route remains for cached-client compatibility. Its expected-version check still protects the triggering page, but a successful call now advances **all queued SOs**, including orders after that SO; it returns the triggering SO's refreshed plan. Current portal code never uses that route.

Validation: PostgreSQL reproduces the original prefix-only bug, then verifies all queued orders are processed. The global API covers five 20-carton orders before cutoff against stock30 + tomorrow40 + day-after30, simultaneous global runs, replay without duplicates, new subsequent orders, protected stock/production, shortages, denied roles, receipt ACK deferral, feed outages/malformed supply, shared audit run identity and unchanged review/DO gates. Portal tests cover both global entry points and refresh of all affected plans/queue/orders.
