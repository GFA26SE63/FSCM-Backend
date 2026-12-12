# SO delivery waves — approved conversation design

The retailer places one SO for the total demand. The system proposes delivery waves from eligible inventory and dated production supply. Admin/Operator adjusts and approves the schedule before the retailer confirms it. Production forecasts never become physical inventory or a final price.

For each confirmed wave, allocate real batches and calculate the existing shelf-life price, then require Admin/Operator approval before exposing the quotation. Retailer accepts/rejects each wave. Prepaid waves require full payment before PO/warehouse execution; credit waves create a PO after credit validation and become payable on receipt. A payment may settle multiple DOs only when every selected DO is settled in full. No partial payment within a DO. Rejected/expired quotations release stock. A SO remains open while unfulfilled demand exists.

## Implementation decision

Keep the existing tested order execution pipeline as the storage for DOs: a delivery-order document is a SalesOrder row with ParentSalesOrderId referencing the demand SO, a delivery-wave ID and a DO code. The parent is explicitly marked IsDemandOrder, has no financial ledger, allocation, PO or warehouse work. This reuses actual-batch allocation, versioning, quote expiry, PO creation, shipment/returns and one-payment-per-document invariants without duplicating the financial engine. Public UI calls these documents DOs/đợt giao and groups them under the single SO. Each wave is scoped to one warehouse, so its payment covers that warehouse's delivery obligation.

Existing orders remain executable legacy documents. New capture uses the demand flow. Online and offline creation both use the same capture hook. Demand SOs must never enter allocation recovery, quote acceptance, payment, export or credit exposure queries as if they were executable DOs.

## Approaches

- One firm PO for the whole SO was rejected: future lots do not have a knowable shelf-life discount.
- Retrofitting every existing payment/picking/returns query to a new wave foreign key would create a large compatibility migration.
- Chosen: parent demand SO and child DO execution documents, each with its own quotation, PO and full settlement. Several DOs form the commercial SO's partial fulfillment history.

## Supply and scheduling

Use eligible current inventory first, then daily production plans with an explicit destination warehouse and warehouse-ready date. Weekly/monthly/yearly totals are not additional supply and cannot be summed with daily plans. Subtract outstanding commitments to the same source. Missing production readiness remains unscheduled demand. Plans are versioned and adjusted only before retailer confirmation or before execution; material changes require confirmation again. Actual stock and price are revalidated when preparing a DO, not inferred from a forecast.

## Verification and compatibility

Preserve all pre-existing dirty changes. Use additive nullable/defaulted columns and new delivery-wave tables; do not migrate a shared database or publish. Verify pure scheduling edge cases, approval authorization/versioning, warehouse/source changes, duplicate preparation, concurrent commitments, full settlement and aggregated remaining demand. Portal and mobile must expose the new flow and keep existing DO payment/receipt screens usable.
