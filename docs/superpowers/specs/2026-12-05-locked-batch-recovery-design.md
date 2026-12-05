# Locked batch allocation recovery

User-approved rules (2026-12-05): replace allocations affected by an unavailable batch; never increase the accepted price for either credit or prepaid orders. A cheaper replacement reduces the payable obligation. Collected excess creates an order-linked manual refund through the existing evidence/admin verification workflow. Notify the retailer about substitution, refund creation, cancellation and refund completion. Full cancellation refunds unrefunded collections when no complete replacement can be supplied before picking.

## Approach

Use a dedicated transactional recovery path alongside the existing manual picking-lot offers. Reuse the published allocation policy, HSD pricing, order notifications and manual refunds. Do not restart initial allocation, which assumes no accepted quotation or payment. Keep original and recalculated prices in immutable audit entries and expose a report in the existing warehouse UI.

## Invariants

- Preserve unaffected allocations and all original price/quantity snapshots in the recovery audit.
- Replacement commercial price is capped per affected allocation at its previously accepted amount. Record raw HSD price separately, including the warehouse-absorbed increase.
- Prices after campaign promotions are the base for HSD recalculation; never apply HSD twice.
- Plan all replacement quantities before moving reservations. Commit holds, picking links, financial adjustment, refund and notifications together.
- Never rewrite scanned or issued goods. Leave a visible handling outcome until warehouse reversal is completed.
- Locked batches are excluded from replacement candidates. Open unscanned warehouse lines must be updated or invalidated without changing other orders.
- Replays cannot duplicate reservations, financial adjustments, refunds or notifications.
- Keep delivery and complaint pricing consistent with the capped amount actually charged.

## Delivery

Implement and verify against origin/develop in an isolated checkout, preserving unrelated local changes. Review and merge only this feature into develop as requested by the user.
