'use strict';

const VERIFIED_JOB = 'Full verification';
const verifiedTreeStep = tree => `Verified tree ${tree}`;

async function findVerifiedRun({github, owner, repo, sha, tree, currentRunId}) {
  const repository = `${owner}/${repo}`.toLowerCase();
  const sameRepository = value => value?.full_name?.toLowerCase() === repository;

  async function find(head, eligible, matchesTree = () => true) {
    const runs = await github.paginate(github.rest.actions.listWorkflowRuns, {
      owner, repo, workflow_id: 'ci.yml', head_sha: head, status: 'success', per_page: 100
    });
    for (const run of runs) {
      if (!Number.isSafeInteger(run.id) || run.id < 1 || run.id === currentRunId || run.head_sha !== head ||
          !sameRepository(run.head_repository) || run.status !== 'completed' || run.conclusion !== 'success' ||
          !Number.isSafeInteger(run.run_attempt) || run.run_attempt < 1 || !eligible(run)) continue;

      const jobs = await github.paginate(github.rest.actions.listJobsForWorkflowRunAttempt, {
        owner, repo, run_id: run.id, attempt_number: run.run_attempt, per_page: 100
      });
      if (jobs.some(job => job.name === VERIFIED_JOB && job.head_sha === head &&
          job.status === 'completed' && job.conclusion === 'success' && matchesTree(job))) return run.id;
    }
    return null;
  }

  // A full main dispatch or previous tag verification proves the exact commit.
  const exact = await find(sha, run => run.event === 'push' ||
    (run.event === 'workflow_dispatch' && run.head_branch === 'main'));
  if (exact !== null) return exact;

  // PR run/job head_sha is the branch tip, not the synthetic merge checkout.
  // Only accept a merged, same-repository PR and the actual tested Git tree
  // recorded by its successful Full verification job. Old or missing evidence
  // simply causes the normal full release CI to run.
  if (!/^[0-9a-f]{40}$/.test(tree ?? '')) return null;
  const pulls = await github.paginate(github.rest.repos.listPullRequestsAssociatedWithCommit, {
    owner, repo, commit_sha: sha, per_page: 100
  });
  for (const pr of pulls) {
    if (!pr.merged_at || pr.merge_commit_sha !== sha || pr.base?.ref !== 'main' ||
        !sameRepository(pr.base?.repo) || !sameRepository(pr.head?.repo) ||
        !/^[0-9a-f]{40}$/.test(pr.head?.sha ?? '')) continue;
    const matched = await find(pr.head.sha, run => run.event === 'pull_request',
      job => job.steps?.some(step => step.name === verifiedTreeStep(tree) &&
        step.status === 'completed' && step.conclusion === 'success'));
    if (matched !== null) return matched;
  }
  return null;
}

module.exports = { findVerifiedRun };
