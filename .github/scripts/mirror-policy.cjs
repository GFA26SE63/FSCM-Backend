// Only a merged PR at the current protected branch tip may be mirrored.
module.exports = async ({ github, context, core }) => {
  const branch = context.ref.replace(/^refs\/heads\//, '');
  if (context.eventName !== 'push' || context.payload.deleted ||
      !['develop', 'staging', 'main'].includes(branch)) {
    core.info('Mirror skipped: expected a merge push to develop, staging, or main.');
    return;
  }
  const prs = await github.paginate(github.rest.repos.listPullRequestsAssociatedWithCommit, {
    ...context.repo, commit_sha: context.sha, per_page: 100,
  });
  const pr = prs.find(pr => pr.merged_at && pr.merge_commit_sha === context.sha &&
    pr.base.ref === branch && pr.base.repo.full_name === context.payload.repository.full_name &&
    pr.head.repo?.full_name === pr.base.repo.full_name && (
      (branch === 'develop' && !['develop', 'staging'].includes(pr.head.ref)) ||
      (branch === 'staging' && pr.head.ref === 'develop') ||
      (branch === 'main' && (pr.head.ref === 'staging' ||
        (pr.head.ref.startsWith('hotfix/') && pr.head.ref.length > 7)))
    ));
  if (!pr) {
    core.info('Mirror skipped: no merged PR following the branch flow introduces this commit.');
    return;
  }
  const { data: current } = await github.rest.repos.getBranch({ ...context.repo, branch });
  if (current.commit.sha !== context.sha) {
    core.info('Mirror skipped: a newer commit has superseded this CI run.');
    return;
  }
  core.setOutput('eligible', 'true');
  core.info(`Mirror approved for PR #${pr.number}: ${branch} at ${context.sha}.`);
};
