# Retailer requests: complaints, returns and damaged-goods collection

The existing `/complaints` routes now serve the unified **Yêu cầu** area. Existing complaint and image-evidence clients remain compatible.

## Reasons and preferred handling

In **Cấu hình hệ thống → Xử lý hàng → Lý do hoàn hàng**, choose a request group for each reason, enable its handling options and edit their mobile labels. The group controls carton, shortage and collection rules independently of the displayed name.

| Request group | Request type | Issue type |
|---|---|---|
| Khiếu nại · Thiếu hàng | Complaint | Shortage |
| Khiếu nại · Hàng hỏng | Complaint | Damaged |
| Trả hàng | Return | Return |
| Thu hồi hàng hỏng | DamagedCollection | Damaged |

The portal reads and saves `{version, reasons}` through `GET` and `PUT /api/v1/complaints/reasons/config`. The server supplies defaults at version 0 and stores subsequent versions under `complaints.reason_tree` in `SYSTEM_CONFIGURATION`. Mobile reads the active tree through `GET /api/v1/complaints/reasons`. For each reason, `Replacement` is available on either payment method, `DebtOffset` on credit orders and `CashRefund` on prepaid orders, subject to the options enabled in that branch.

`POST /api/v1/complaints` includes `reasonCode`, `reasonVersion` and `requestedHandling` alongside the request and issue types. The order determines `settlementMethod` even when the retailer prefers replacement. A stale version returns HTTP 409 with code `complaint_reasons_changed`. Reload the tree before selecting again. Older clients can submit only if the original reason and its financial option remain enabled.

The request retains `reasonName` and `requestedHandlingName` when a branch changes or is removed. The approved `resolutionType` and `approvedSettlementMethod` remain separate.

## Workflow

1. Retailer selects the received order/SKU/batch/shipment and requests Complaint, Return or DamagedCollection. They select **Lý do**, choose **Hình thức xử lý mong muốn** from that reason's available options and specify the affected cartons.
2. Admin approves a whole-carton quantity and decides between replacement and financial adjustment, or rejects with a reason. Operator can request evidence but cannot approve/reject through either the old resolve endpoint or the new endpoints.
3. Physical cases create ReturnOrder (goods/financial return) and CollectionOrder (company pickup) as applicable. These are handling documents within the original request; they do not create another sales order or sellable inventory.
4. Admin/Operator records the external handling time, actual quantity, note and evidence/receipt reference. Actual quantity may be zero and cannot exceed approval. Admin may waive physical handling with a mandatory reason.
5. Once handling is complete and the whole order has activated its receivable, the transaction reduces the original order obligation and creates a PendingRefund document for only the newly created paid surplus. Admin uses **Chốt tài chính** if handling finished before full delivery. Collection-only cases close without money movement.
6. Existing manual refund evidence/independent Admin verification completes the actual payment. Creating a refund document never means the transfer has been verified.

Example: original obligation 1,000,000 VND, confirmed collections 600,000, accepted return value 500,000 => debt offset 400,000 + refund document 100,000. Preference cannot divert unpaid debt into cash. Actual settlement uses ledger values at finalization, including payments made after approval.

## Collection photo correction

`POST /api/v1/warehouse-documents/returns/{id}/collect` accepts an optional multipart
`replacePhoto=true` alongside `expectedVersion` and `file`. This corrects the photo
only while the claim receipt is `Collected`, with an approved claim and the current
receipt version. It uses the existing `WarehouseDocuments.CollectReturn` permission
and Admin/Operator role and warehouse scope checks. Open, posted and stale receipts
cannot use this correction mode.

The correction increments the receipt version and appends a `CollectionPhotoUpdated`
audit record. The original photo and audit record remain intact. The collection-photo
read returns the latest collection/correction image. Receipt status, quantities,
inventory and financial handling stay unchanged. Existing clients omitting the flag
keep the original collect/replay behavior. No schema migration is required.

## Integrity and permissions

- Requests for received goods with individual carton labels must include one received QR per affected carton. Omitting the list is supported only for legacy grouped labels; shortage complaints still use a shipment reference because the missing goods have no QR to scan.
- A warehouse claim return includes only the cartons selected on the request. Inspection and posting recheck that selection, including receipts opened before this validation was introduced. Cartons from another request cannot be substituted merely because their batch and quantity match.
- Received shipment/allocation and its final net batch price are authoritative; unrelated QR labels are rejected.
- Independent cumulative financial and physical quantity budgets include pending requests. Rejected/cancelled cases release their budgets. Actual/approved settlement overrides are included in financial budgeting.
- RequestId with content hash prevents replay duplication; version checks protect approval/handling. Repeated handling with identical timestamp/quantity/evidence replays safely. Changed retries conflict.
- Physical confirmation, receivable adjustment, refund creation and final request state commit atomically. Goods handling can be saved while delivery is incomplete, with finance visibly pending.
- Damaged goods are never automatically returned to saleable stock.
- Financial approval is Admin only; external handling is Admin/Operator; Retailer sees and changes only their own undecided requests/evidence.

## Migration and rollout

Apply `20261222141650_CaptureComplaintReasonAndHandling` before deploying the updated API, then update Portal and Mobile. The four snapshot columns are nullable so existing records retain their original data. No reason seed script is needed.

### Original return and collection migration

Deploy Backend migration `20261111171909_AddReturnCollectionRequests` before updated Portal/Mobile.

The migration adds request fields and handling documents, backfills legacy affected quantities and checks actual payment operations/audit evidence before marking an adjustment posted. Posted legacy cases close without touching monetary ledgers. Legacy decisions with no posting evidence stay Approved, physical-complete and await Admin financial reconciliation. The migration never creates refunds or repeats adjustments. Historical splits that were not recorded remain explicitly labelled as legacy in both clients; existing refund obligations stay available in the refund module.

Validation includes unit tests of mixed debt/refund splits, API role checks and real PostgreSQL end-to-end cases: partial receipt handling before complete delivery, approval without early finance, partial physical confirmation, concurrent replay with one refund only, collection without reimbursement, and legacy migration rehearsal with unchanged payment/refund amounts.

Development database upgrade verified on 2026-11-12: all three legacy financial cases migrated; two with posting evidence are Resolved, one without posting evidence remains Approved/awaiting reconciliation. No new handling documents or refund records are created by this migration.
