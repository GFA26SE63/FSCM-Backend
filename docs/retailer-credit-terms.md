# Retailer credit terms

`query { retailerCreditTermDays }` returns the current allowed days, sorted ascending, for authenticated clients. Before a configuration is published it returns the existing defaults `[0,7,14,30]`.

Admin publishes `retailer.credit_term_days` through the existing `PUT /api/v1/configurations/batch` command. Its JSON value is an array of 1–100 distinct integers between 0 and 3650 inclusive, containing 0 (prepaid). Existing configuration authorization, versioning and audit behavior apply.

Retailer approval and credit-term update commands retain their routes and DTOs. Their `creditTermDays` must belong to the current configuration. The backend rejects stale selections. Declaration requests are proposals, bounded to 0–3650 days; approval remains authoritative.

Changing the list does not revoke terms already approved for retailers or change existing order deadlines. Credit orders require an approved positive term. No schema migration or seed operation is required.
