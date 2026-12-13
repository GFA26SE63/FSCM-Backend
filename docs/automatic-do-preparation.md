# Automatic DO preparation

Confirmed delivery waves are prepared automatically by a 30-second background sweep within a configurable preparation window (default 24 hours before the delivery date at 00:00 Vietnam time, or before the booked slot start when present). Confirmation returns promptly; it does not wait for allocation. Physical stock, active holds, approved customer schedule, delivery deadline and required booking remain mandatory. Production forecasts are never executable stock.

Preparation creates the DO durably, then invokes the existing allocation pipeline. Quotes remain hidden until staff review. Preparation never approves quotes, accepts prices, pays, creates a PO or issues stock. Customer response time starts when staff sends the quote.

Staff can prepare all eligible waves, globally or within a SO, and retry a failed wave. These actions respect the same preparation window. Automatic failures retry after a configurable interval (default 15 minutes); manual retry can bypass the retry delay, not the business conditions. Duplicate requests must reuse the wave's DO.

Admin configures `delivery.preparation` in System Configuration / Allocation: `{ "enabled": true, "leadHours": 24, "retryMinutes": 15 }`. Lead hours must be 0–168; retry minutes 1–1440. Defaults are projected by the backend until explicitly saved. Disabling automation retains manual preparation inside the window. UI eligibility, manual endpoints and the worker share the same server checks.

Migration `AddAutomaticDeliveryPreparation` adds three nullable wave diagnostic columns and bulk-operation mappings. Only existing Admin/Operator roles that already have individual DO preparation plus the relevant screen inherit bulk grants. Rollback removes those additions. Legacy allocation recovery excludes delivery children so it cannot bypass the new retry schedule.

Automatic sweeps attempt at most 100 eligible waves per sweep, oldest attempts first. Each wave commits independently; a failed wave does not roll back successful waves. The batch response reports per-wave outcomes, and the portal links failed SOs. DO identity, stock reservations and failure diagnostics use the shared reservation lock; concurrent success cannot be replaced by a stale failure. Audits distinguish automatic and staff preparation.
