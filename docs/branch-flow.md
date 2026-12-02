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
