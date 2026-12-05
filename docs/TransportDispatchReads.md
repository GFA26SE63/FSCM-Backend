# Transport dispatch reads

The portal reads the two main lists through GraphQL:

- `entities.deliveryDispatchPage(input: DeliveryDispatchPageInput!)` selects shipment
  rows for orders with picking lists. It applies the order-wide request/history rule
  before filtering by shipment status, warehouse, region and search text.
- `entities.transferDispatchPage(input: TransferDispatchPageInput!)` uses the same
  scoped transfers as `entities.warehouseTransfers`. It filters by request/history,
  assignment status, origin/destination warehouse and region, and search text.

Both fields sort on the server, return `rows`, `totalCount` and the effective 1-based
`page`, and accept a size up to 50 (portal default: 10). For a page past the end, the
server returns the last available page. Warehouse and order scopes apply before
the count and page reads. Delivery requires the same four operation grants as the
previous composite list: `PickingLists.List`, `Orders.List`, `Shipments.List` and
`Shipments.OrderReadiness`. Transfer requires `InternalTransfers.List`.

The portal uses `entities.deliveryDispatchPickingReads(orderId: UUID)` and
`entities.shipmentReadinessBatchRead(orderIds: [UUID!]!)` for delivery detail. The
picking argument is optional for existing callers. Batch readiness still accepts
up to 50 IDs and reuses the single-order rules. Replacement dispatch uses the
existing scoped `entities.shipments` connection to page each tab. The portal loads
vehicle and driver options when an authorized user opens an assignable transfer.
The transfer Excel export fetches all filtered rows only when requested.

REST assignment commands retain their existing contracts. This GraphQL change
requires no database migration or seed. Mobile can continue using its existing
readiness contract.
