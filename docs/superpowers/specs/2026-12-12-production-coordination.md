# Production coordination and FCFS delivery planning

2026-12-13 addition, corrected to global scope: [Admin early allocation](../../admin-early-delivery-allocation.md) explicitly processes **all queued SOs** before their cutoffs. The ordinary scheduled/manual due-only run described below remains unchanged.

Scope authorized by user on2026-12-12: implement all gaps identified in the preceding production-plan and FCFS/FEFO audits, then merge/deploy DEV and test as previously authorized. Engineering details below are implementation decisions, not additional user policy approvals.

## Outcomes
- Factory authors total planned cartons per SKU/period and multiple warehouse distribution rows (quantity, planned dispatch date, warehouse-ready date). Assigned sum <= planned production. Unassigned cartons never promise delivery.
- Draft edits are separate from released supply. Publish/cancel require expected version, retain source identities and prior published capacity until a new revision is published. Published rows retain cancellation tombstones. Changes cannot rewrite actual batches, receipts, DO quotes or money.
- Production batches link to the selected schedule; auto-link the unique published SKU/day plan for ordinary execution, allow explicit link for early/delayed execution. Remaining forecast is distributed quantity minus actual warehouse-received cartons. Production-only output without a warehouse receipt is not stock. Historical stock/legacy production remains supported.
- New demand SOs queue for the next configured9/13/17 Vietnam cutoff using server receive time. A30-second job plans due roots FCFS (server time, order code, ID tie-break), keeps partial stock/future waves and unscheduled remainder, and revisits existing unexecuted plans when supply changes.
- FCFS allocates quantity across orders. Existing allocation engine chooses eligible batches using the project's FEFO/MLOR/route policy; do not replace it with FIFO batch ordering.
- All pending wave source quantities hold capacity, including awaiting staff review. Shared PostgreSQL transaction lock serializes planning, manual changes and actual stock reservation. A DO can consume only its own physical stock source quantities; production forecasts cannot be prepared as physical DOs until receipt/reconciliation yields stock.
- Actual DO capture/allocation, reviewed quotes, accepted prices, payments and active execution are frozen by automatic replanning. Replan only demand not already attached to an active DO; preserve cancelled-child recovery.
- If pending dates/warehouse/quantities change, require staff review and retailer reconfirmation, record an impact reason/audit and notify affected users. Same business schedule can retain approval while source versions/batches refresh. Manual date/split decisions are retained while still feasible; source loss prompts review.
- Factory unavailability must not erase accepted schedules or release holds. Retry safely. No new future delivery promise from an unavailable feed. Unknown/unassigned supply remains unscheduled.
- Portal exposes cutoff groups, queue/impact states, source-specific prepare eligibility and parent withdrawal before active DOs. Mobile shows queue/impact/reconfirmation and stock-versus-future status. Keep full-DO settlement and legacy workflows unchanged.

## Integration contract (Factory -> Backend)
GET /api/integration/production-supply?from=yyyy-MM-dd retains existing integration authentication. Return published distribution rows and zero-capacity cancellation/received metadata needed for reconciliation; IDs are stable per distribution, not regenerated on publish.
JSON: id, productId, destinationWarehouseId, quantity (remaining not-yet-received cartons), readyAtWarehouseDate, planId, version (published revision), status (Published/Cancelled), plannedQuantity, receivedQuantity. Dates are ISO date-only. Include old published rows needed to observe cancellation or arrival; backend never treats disappearance alone as proof of receipt. Old five-field responses parse as version0/Published for rolling compatibility. For a migrated one-warehouse schedule preserve distribution ID equal to old schedule ID.

## Backend/client contract
DeliveryPlanResult adds nullable cutoffAt, plannedAt, impactReason; bool requiresReconfirmation; wave adds bool canPrepare. Status includes Queued; existing AwaitingApproval/Approved/Confirmed/Completed retained. Existing API routes remain. GET /api/v1/delivery-planning/batches returns groups {cutoffAt, orders:[{salesOrderId,orderCode,retailerName,status,version,orderedQuantity,inventoryQuantity,productionQuantity,unscheduledQuantity,impactReason}]}. POST /api/v1/delivery-planning/run processes due cutoffs/current impacts only; no future-cutoff bypass. Staff uses existing per-SO approve.

## Acceptance examples
- Five20-carton orders at9h share stock30 + tomorrow40 + day-after30: [20stock], [10stock+10tomorrow], [20tomorrow], [10tomorrow+10dayafter], [20dayafter]. All five remain protected while awaiting approval. A new next-day order uses only uncommitted future supply.
- Need100, stock30 + production20+10: dated60, unscheduled40; available waves can proceed independently.
- Published100 promised60+40 -> reduce to60: older60 stays, newer40 moves to next source or unscheduled; affected accepted schedule needs review/reconfirmation. Increase capacity serves oldest outstanding demand; warehouse/date changes re-evaluate ETA.
- Stock30 held by A, B holds future production30: preparing B cannot take A's stock. On actual receipt, stock replaces forecast exactly once and FEFO still selects eligible owned batches.
- Multiple warehouses/dates, partial receipts, cancellation/revision, duplicate background jobs, simultaneous prepare/approval, MLOR/locked stock, missing routes and already-paid DOs must remain safe.
