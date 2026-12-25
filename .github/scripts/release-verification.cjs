'use strict';

const VERIFIED_JOB = 'Full verification';

// Pull-request runs report a PR head SHA but normally test a synthetic merge
// commit. Only trusted main dispatches and previous tag pushes prove this SHA.
async function findVerifiedRun({github, owner, repo, sha, currentRunId}) {
  const repository = `${owner}/${repo}`.toLowerCase();
  const runs = await github.paginate(github.rest.actions.listWorkflowRuns, {
    owner, repo, workflow_id: 'ci.yml', head_sha: sha, status: 'success', per_page: 100
  });
  for (const run of runs) {
    if (!Number.isSafeInteger(run.id) || run.id < 1 || run.id === currentRunId || run.head_sha !== sha ||
        run.head_repository?.full_name?.toLowerCase() !== repository ||
        run.status !== 'completed' || run.conclusion !== 'success' ||
        !Number.isSafeInteger(run.run_attempt) || run.run_attempt < 1 ||
        !(run.event === 'push' || (run.event === 'workflow_dispatch' && run.head_branch === 'main'))) continue;

    const jobs = await github.paginate(github.rest.actions.listJobsForWorkflowRunAttempt, {
      owner, repo, run_id: run.id, attempt_number: run.run_attempt, per_page: 100
    });
    if (jobs.some(job => job.name === VERIFIED_JOB && job.head_sha === sha &&
        job.status === 'completed' && job.conclusion === 'success')) return run.id;
  }
  return null;
}

module.exports = { findVerifiedRun };
