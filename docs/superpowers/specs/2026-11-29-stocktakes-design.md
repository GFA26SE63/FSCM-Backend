# Warehouse stocktakes

Approved scope: the user accepted the proposed minimal stocktake workflow and requested implementation. Warehouse Keeper creates and counts stock in assigned warehouses; Admin reviews and approves adjustments. Existing work in these checkouts must be preserved; implement in place without resetting, committing unrelated changes, publishing, or running migrations against shared databases.

## Approach

Add a dedicated stocktake document and lines rather than treating counts as receipts or disposals. States: Draft, Submitted, Approved, Rejected, Cancelled. Rejected documents can be reopened with a fresh snapshot and recounted. Creation is idempotent using a client operation ID. Counts and reasons are saved before submission; every discrepant line needs a reason. Only approval changes inventory, exactly once, atomically with audit and QR events.

Use optimistic snapshots, not a warehouse-wide freeze: snapshot balance, batch and relevant QR versions; if any changed, submission/approval fails and a refresh clears all counts for a recount. This controls movement during counting without silently mixing different cutoffs. Serializability and concurrency tokens protect the final transaction. Do not allow a shortage to consume reserved stock or active inventory locks. Require operations staff to resolve allocations/locks and recount first.

Compare counted physical stock to recorded physical stock, not available stock. Count QR stock by existing carton identities: absent Available labels become Missing, present labels previously marked missing by a stocktake may be recovered, unissued Picked labels cannot disappear. Issued Picked labels are excluded because stock was already deducted. Never create invented carton identities. Legacy stock without any QR history accepts nonnegative whole cartons, matching the existing Batch.Quantity database constraint. Record approved increases/decreases in the inventory ledger, update Batch.Quantity and InventoryBalance consistently and keep traceability history.

Implementation decisions: numeric quantities are whole cartons (existing storage constraint); previously QR-tracked batches remain QR-tracked even when empty. Inspect events that do not change status do not erase stocktake-missing recovery provenance. QR history notes retain at most 500 characters while the document, inventory ledger and audit keep the full reason (up to 1,000). Balance-version CAS also protects concurrent lock creation and root QR generation; both operations must commit against the capacity snapshot they validated. Stocktake corrections are excluded from transfer receipt/issue report columns because the legacy enum aliases these transaction types.

Portal: a Kiểm kê & đối soát kho entry in Kho vận, scoped warehouse/batch picker, document list, detail popup, numeric or scanner count, difference/reason, save, submit, refresh/recount, cancel and Admin approve/reject. Use existing components, exact API capabilities and Vietnamese copy. Add screen/API catalog, persisted permission mappings and grants for existing built-in roles without widening custom roles.

## API contract

Base `/api/v1/stocktakes`. `GET warehouses` returns `{id,code,name}[]`; `GET candidates?warehouseId` returns `{batchId,batchCode,sku,productName,expirationDate,physicalQuantity,reservedQuantity,lockedQuantity,qrTracked}[]`. `GET /?warehouseId&status&page&pageSize` returns `{items,totalCount,page,pageSize}`. `POST /` accepts `{operationId,warehouseId,batchIds,note}` and returns detail. `GET /{id}` returns detail. `PUT /{id}/counts` accepts `{expectedVersion,lines:[{lineId,actualQuantity,reason,countedLabelIds}]}`; full document lines must be supplied; QR counts derive from label IDs. `POST /{id}/{submit|refresh|cancel|approve|reject}` accepts `{expectedVersion,note}` and returns detail.

Detail/summary: `{id,code,warehouseId,warehouseName,status,version,createdByUserId,createdByName,createdAt,snapshotAt,submittedAt,reviewedAt,reviewedByName,note,reviewNote,lineCount,differenceCount,lines}`. Detail lines `{id,batchId,batchCode,sku,productName,expirationDate,systemQuantity,reservedQuantity,lockedQuantity,actualQuantity,difference,reason,qrTracked,stale,labels:[{id,qrCode,quantity,status,counted,recoverable}]}`. Summary lines may be empty. Null actualQuantity means uncounted, zero is a valid count. Decimal values use JSON numbers; IDs are UUID strings; timestamps UTC ISO8601.

## Verification

Tests cover scope and capability separation, zero/unentered/negative counts, reasons, snapshot drift, duplicate/retried creation/approval, rejection/recount, reservation and locked-stock safety, QR identity and recovery, transaction rollback, migration and portal actions. Build and full existing unit suites; run PostgreSQL integration tests on an isolated disposable database and browser UI tests with controlled fixtures. No Azure deployment in this scope.
