# Warehouse pallet handling and picking

Approved scope: implement carton regrouping between warehouse pallets, full-pallet and negative picking in both sales-order and transfer issue workflows, on Portal and Mobile.

## Design

- Preserve immutable factory batch/pallet/carton identities. Add warehouse pallets and a nullable current-pallet association on each stock QR label. A warehouse pallet can hold different stock batches; no stock batch, SKU or expiry is merged.
- Factory receiving assigns accepted cartons to the warehouse pallet identified by the original factory pallet code. Existing available factory cartons are backfilled by source pallet and current warehouse.
- Picking removes cartons from the storage pallet and records the source pallet on the document carton. Undo restores that association. Cartons received from a transfer/return without a current storage pallet can be grouped by scanning them onto a warehouse pallet.
- Split and merge are one operation: scan source pallet, destination pallet and selected cartons, or move all source cartons. Only available whole cartons at the same warehouse can move. No inventory balances change. New pallets use generated WPL codes and printable QR labels.
- Picking preview returns the current pallet contents and a content token. Full picking takes all contents. Negative picking requires a positive take quantity and the complete, distinct list of scanned cartons left behind. The complement is expanded into individual carton picks through the existing ScanCore path, for Order and Transfer documents only.
- Batch allocations, warehouse scope, expiry, locks, requested quantity, document versions, snapshot freshness and duplicate operations are enforced server-side. One bulk operation is transactional. Audit records identify direct scans versus inferred picks and list retained cartons.
- Pallet content changes invalidate the preview; the operator must scan again. A request ID makes retries safe without picking twice.
- Existing carton picking, issue posting, transfer receipt and retailer delivery remain carton-based. Inventory decreases at issue posting, never at regrouping or picking.

## Approaches

1. Change factory-pallet membership: rejected because it destroys production provenance.
2. Store current warehouse membership separately (selected): supports regrouping and exact picking while preserving source identity.
3. Scan only pallet and quantity: rejected because individual shipped carton identities would be unknown.

## Validation

Exercise full and negative picking for both reasons, exact retained identities, stale snapshots, duplicates/retries, wrong batches/warehouses, insufficient demand, atomic rollback, movement and undo. Build Portal and analyze/test Mobile; verify migrations in a disposable local PostgreSQL database. No production deployment or database mutation is included.
