# Admin: phân bổ ngay SO đang chờ

Added 2026-12-13. On a queued demand SO, Admin can call
`POST /api/v1/orders/{id}/delivery-plan/allocate-now` with `{ "expectedVersion": 1 }`.
The portal exposes **Phân bổ ngay** in the delivery-plan panel.

- This explicitly bypasses the selected SO's saved cutoff without changing that cutoff or global configuration.
- All still-queued SOs through the selected SO are planned in received-time / order-code / ID order. Later queued SOs remain queued. Existing proposals and active DO claims remain protected.
- Weighted FEFO, MLOR, route/ETA eligibility, stock locks and published net production supply use the same planner as scheduled runs. Shortages remain **Unscheduled**; a click does not manufacture stock or promise unsupported dates.
- Output is **AwaitingApproval**. Staff review and retailer schedule confirmation still follow; actual batches, HSD prices, DO quotes, PO creation and full-DO settlement keep their existing gates.
- Admin only, enforced in the service even if another role is manually granted the API capability. No migration is needed: authenticated Admin owns catalogued operations. The operation is not included in other roles' default grants or mappings.
- Version checking and the common serializable advisory lock prevent double planning. Actor, selected SO, every affected plan, saved cutoff, run time and version are audited.
- A missing/invalid factory feed or pending receipt acknowledgement fails the manual request without changing plans. If existing production promises exceed the current released source, reconcile existing schedules using **Chạy lập lịch đến hạn** first, then retry. This protects stock that has just arrived from being consumed before those promises are reconciled.

The existing `/delivery-planning/run` remains due-only. It does **not** bypass future cutoffs; this endpoint is the deliberate Admin exception to that rule in the production-coordination specification.

Validation: PostgreSQL integration exercises a future cutoff, an earlier queued order, a later untouched queued order, protected stock/production claims, shortages, denied roles, stale versions, concurrent clicks, receipt ACK deferral, feed outage/malformed supply, audit identity and unchanged review/DO gates. API authorization and portal action tests cover the HTTP route, role visibility, pending state and refresh of the affected queue.
