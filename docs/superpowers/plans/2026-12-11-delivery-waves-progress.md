# Delivery waves implementation ledger

Implemented in isolated worktrees under `C:/Users/Thien/.codex/worktrees/delivery-waves-20261211`, based on the latest develop of all four repositories. Original dirty checkouts remain preserved.

The user authorized merge to develop, DEV migrations/deployment and live tests. No staging or production deployment is authorized.

Completed: demand SO; committed delivery forecasts; staff edit/split/approve; retailer schedule confirmation; atomic child DO capture; real-stock HSD pricing behind staff review; whole-DO settlement; parent receipt rollup; portal/mobile navigation; additive migrations and scoped permission grants.

Review fixes: atomic prepare rollback/recovery; OutOfStock retry; staff abandonment/replanning after promised date passes; retry receipt double-count prevention; persistent executed-production commitments; stock expiry/MLOR limits; internal DO quantities independent of parent capture step. Independent re-review found no unresolved blocker.

Verification: backend 745 unit tests passed; complete local integration run passed166 with37 environment-gated skips, then the final two delivery-wave PostgreSQL scenarios both passed after their test expectations were split. GitHub CI runs the full final suite. EF reports no pending model changes for backend and factory. Portal825 tests, targeted ESLint, production build and Chromium split/edit/approve test passed. Mobile23 targeted tests and analysis passed; full suite and signed DEV APK run in CI. Factory35 JavaScript tests and2 .NET tests passed locally; four PostgreSQL tests run in CI. Factory PR62 passed all checks and merged.

Deployment evidence and live smoke results will be recorded after the matching DEV deployments complete.

DEV smoke found an unsupported production route aborting an otherwise valid capture. Added a transit-not-found source filter matching existing inventory allocation. PostgreSQL regression first failed on the old behavior, then both wave scenarios passed with a bad 30km route alongside valid stock/production. Independent re-review found no issue. Backend Azure213 and initial portal/mobile/factory develop merges succeeded; this corrective backend release remains pending. Observer budget now45min within50min job timeout, matching the measured33min DEV pipeline without skipping tests.
