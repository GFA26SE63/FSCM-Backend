# Database migration before application release

Backend and Traceability retain independent pipelines and databases. Migrations
are committed once with the code and promoted through develop/staging/main.
Do not edit applied migrations or generate a separate production migration.

| Source branch | Backend target | Traceability target (separate pipeline) |
| --- | --- | --- |
| develop | app-fmcg-api-dev / test database | fscm-traceability / test database |
| main | app-fscm-api-production / production database | traceability-production / production database |
| staging / other branches | No deployment or migration | No deployment or migration |

## Backend release order

Build -> Test -> Package -> Deploy job: verify target/isolation -> list migrations
-> apply missing migrations through AppDbContext -> deploy the API ZIP.

`scripts/Migrate-AzureDatabase.sh` derives its target only from Build.SourceBranch.
It reads both apps' database settings through the existing Azure service connection,
rejects missing/ambiguous database identity or equal test/production host+database,
and writes the selected connection to a private temporary config. EF uses the
existing design-time factory's --config option. Connection strings are never
echoed, committed, uploaded as artifacts, or passed as command-line credentials.
The temporary directory is deleted when the script exits.

The script lists migration IDs before applying the latest migrations available in
that source revision. EF's migration history applies only missing migrations;
there is no downgrade, seed, reset or drop command. The legacy
Migrate-AzureTestDatabase.sh entry point remains develop-only for compatibility.

A failed validation, restore, migration-list or migration-update command fails
the task. The subsequent package deployment requires succeeded(), so it is skipped.
No continueOnError or automatic retry with a different database is used.

## Setup and first release

- Keep the existing Azure service connection sc-fscm-dev authorized for the pipeline.
  It must read app settings/connection strings for both apps. No new secret name
  is introduced; database credentials remain in the appropriate App Service.
  The selected database login must have permission to apply the reviewed DDL/backfills.
- Azure hosted agents must be able to reach PostgreSQL. Missing permissions,
  unresolved Key Vault references, or network/firewall errors stop deployment;
  do not work around these by pointing production at test.
- Confirm both App Services have the correct, distinct host/database settings
  before the first pipeline run. String comparison cannot identify server aliases;
  administrators must ensure different aliases do not hide the same database.
- Merge this change into develop first and inspect the migration and deploy logs.
  Promote through staging/main later; only then does main gain this production step.
- After deploy, verify readiness and a business operation appropriate to that
  environment. This change does not run a production deployment from the work branch.

## Migration review and failure handling

Review migration SQL/backfills in the PR and test them before production release.
For destructive changes use expand -> migrate data/switch code -> contract across
separate releases, because the previous application remains live during migration.
Have a database recovery/backup plan before a production schema change.

Migration failure blocks the application package change but is not a guarantee
that every database change was rolled back (some migrations can contain operations
outside transactions). Inspect history and database state, fix forward and rerun;
do not blindly downgrade, delete history or reseed. If package deployment fails
after migration, the schema may already be updated and must remain compatible
with the old app until deployment is recovered.

Traceability uses its own published ZIP and --list-migrations / --migrate CLI
before deploying. Backend never checks out or migrates Traceability. See that
repository's docs/deployment/azure-app-service.md for its independent release.

EF migration application and history behavior:
https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying
