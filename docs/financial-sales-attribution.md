# Financial report Sales identity

Financial order rows resolve `salesUserName` through `SalesRevenueAttribution`: use
`ResponsibleSalesUserIdAtOrder`, falling back to the creator only when their role
is Sales. Retailer-created orders therefore display the historical responsible
Sales employee rather than the retailer. Missing attribution returns an empty
name; the Portal displays “Chưa xác định Sales” in the table, detail and export.

This display correction preserves the report's existing order-group/region
authorization scope, recognition dates, payments, collections and totals. REST
and GraphQL retain the same fields and raw status codes. The Portal translates
order statuses using its shared order status dictionary for display and export.
No schema migration, seed or data backfill is required.
