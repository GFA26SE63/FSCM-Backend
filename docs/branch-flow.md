# Branch protection and releases

Normal changes use `work branch -> develop -> staging -> main`. All three protected
branches require a pull request, successful `branch-flow` and application CI,
and resolved review conversations. No reviewer approval is required. Direct
pushes, force pushes, branch deletion, and routine bypass are disabled.

Use **Create a merge commit** for promotions and back-merges. Do not squash or
rebase `develop -> staging`, `staging -> main`, or `main -> develop`: preserving
ancestry avoids repeatedly promoting already integrated changes. After each
production release, back-merge main into develop and promote develop to staging
so strict up-to-date checks can pass on the next release.

## Urgent production hotfix

1. Fetch origin and create `hotfix/<description>` from the latest `origin/main`.
2. Make the smallest fix; open a PR from that branch to `main`.
3. All required checks still apply. The branch-flow check also verifies that the
   hotfix includes the current main tip. If main moves, merge it into the hotfix
   and wait for the new CI run.
4. Merge the PR using a merge commit and verify production deployment.
5. Immediately open and merge a `main -> develop` PR (back-merge), resolving any
   conflicts without discarding ongoing development. CI is still required.
6. Promote `develop -> staging` so the next release contains the fix. Do not push
   directly to staging and do not cherry-pick when a back-merge can preserve history.

`staging -> develop` and arbitrary work branches directly targeting `staging`
or `main` are rejected. `main -> develop` is an explicit synchronization route,
not a way to bypass CI. The hotfix name alone is not a review of its scope;
keep the PR focused and inspect its diff before merging.

## Required checks

| Repository | Required application check |
| --- | --- |
| Backend | Restore, build, and test |
| Frontend | Lint and build |
| Mobile | Format, analyze, and test |
| Traceability | validate |

`branch-flow` is required in every repository. The Mobile signing job runs only
after pushes to develop/main and is not a required PR check. Required workflows
must have no path filters or continue-on-error that could hide a mandatory failure.

Repository administrators can edit rulesets; restrict the admin role to maintainers.
Rulesets do not prevent an administrator from changing the rules themselves.

## Azure mirroring after a successful merge

The application CI calls the reusable mirror workflow only after its validation
job succeeds on a push to `develop`, `staging`, or `main`. The mirror verifies
that this exact commit came from a merged PR following the routes above, then
pushes that validated SHA to the same Azure branch. Work branches, PR validation
runs, direct pushes, and manual CI runs do not mirror. A superseded CI run is
skipped rather than copying a newer, unvalidated branch tip. Existing Azure
branches and Git history are not deleted or rewritten by this policy.

Mirroring completes when the Git push succeeds; it does not wait for Azure
builds, migrations, approvals, or deployment. Check Azure Pipelines separately
to verify test/production deployment, especially after a production hotfix.
The Mobile signing job is independent of the validation-to-mirror dependency.
Keep the existing required PR checks; the mirror is a post-merge operation.

## Latest-only Azure test delivery

After a successful develop mirror, the GitHub mirror workflow requests cancellation
of older CI preparation stages in this repository's configured Azure YAML
pipeline. It never cancels an entire run or a deployment stage. Manual runs,
other pipelines/repositories, staging and main are excluded. Ancestry is checked
against the exact validated SHA; a newer mirror stops older cleanup.

The existing AZURE_DEVOPS_PAT needs Build read/execute scope and Stop builds
permission in addition to its existing repository permission. Authorization failures fail
the cleanup step without undoing the already successful mirror. No deployment
completion polling is added. Check Azure separately for deployment outcomes.

Before migration, the test deployment reads the Azure develop tip with
System.AccessToken. Superseded commits skip BOTH migration and deployment;
lookup failures stop deployment. Once this gate passes, migration and deployment
finish together even if develop advances. Required validation remains unchanged.

The test deployment stage sets `lockBehavior: runLatest`. Azure DevOps Services creates a stage lock from this property. It serializes test
deployment and drops older waiters on the same branch. The stage lock is managed
in YAML.

Cancellation is a request, not an instantaneous agent release. A queued stage that
Azure cannot cancel in its current state is
reported and left alone; the pre-migration gate still prevents stale deployment.
An already executing deployment is deliberately allowed to complete. Existing
runs from YAML before this change do not have the new gate: do not expect this
policy to retroactively protect or filter their deployment stages.
