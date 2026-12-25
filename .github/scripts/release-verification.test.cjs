'use strict';

const {test} = require('node:test');
const assert = require('node:assert/strict');
const {findVerifiedRun} = require('./release-verification.cjs');

const sha = 'a'.repeat(40);
const run = {
  id: 11, run_attempt: 2, head_sha: sha, head_repository: {full_name: 'DimonSmart/FigVam'},
  event: 'workflow_dispatch', head_branch: 'main', status: 'completed', conclusion: 'success'
};
const verified = {name: 'Full verification', head_sha: sha, status: 'completed', conclusion: 'success'};

function harness(runs, jobsByRun = {}) {
  const calls = [];
  const actions = {listWorkflowRuns: Symbol(), listJobsForWorkflowRunAttempt: Symbol()};
  const github = {
    rest: {actions},
    async paginate(method, params) {
      calls.push({method, params});
      if (method === actions.listWorkflowRuns) return runs;
      assert.equal(method, actions.listJobsForWorkflowRunAttempt);
      return jobsByRun[params.run_id] || [];
    }
  };
  return {calls, actions, check: () => findVerifiedRun({github, owner: 'DimonSmart', repo: 'FigVam', sha, currentRunId: 99})};
}

test('reuse a completed full main verification for precisely the release commit and attempt', async () => {
  const h = harness([run], {11: [verified]});
  assert.equal(await h.check(), 11);
  assert.deepEqual(h.calls, [
    {method: h.actions.listWorkflowRuns, params: {owner: 'DimonSmart', repo: 'FigVam', workflow_id: 'ci.yml', head_sha: sha, status: 'success', per_page: 100}},
    {method: h.actions.listJobsForWorkflowRunAttempt, params: {owner: 'DimonSmart', repo: 'FigVam', run_id: 11, attempt_number: 2, per_page: 100}}
  ]);
});

test('a previous tag push qualifies only if it actually completed full verification', async () => {
  const tagRun = {...run, event: 'push', head_branch: 'v0.1.3'};
  assert.equal(await harness([tagRun], {11: [verified]}).check(), 11);
  assert.equal(await harness([tagRun], {11: [{...verified, conclusion: 'skipped'}]}).check(), null);
});

test('do not reuse different commits, fork runs, pull requests, current or unsuccessful runs', async () => {
  for (const changes of [
    {head_sha: 'b'.repeat(40)}, {head_repository: {full_name: 'Other/FigVam'}},
    {event: 'pull_request'}, {head_branch: 'feature'}, {id: 99},
    {status: 'in_progress'}, {conclusion: 'failure'}, {run_attempt: 0}, {id: undefined}
  ]) {
    const h = harness([{...run, ...changes}], {11: [verified]});
    assert.equal(await h.check(), null);
    assert.equal(h.calls.length, 1, JSON.stringify(changes));
  }
});

test('compile-only, focused, missing, failed, skipped or wrong-SHA verification cannot authorize a release', async () => {
  for (const jobs of [
    [], [{name: 'build', conclusion: 'success'}], [{name: 'server-focused', conclusion: 'success'}],
    [{...verified, conclusion: 'failure'}], [{...verified, conclusion: 'skipped'}],
    [{...verified, status: 'in_progress'}], [{...verified, head_sha: 'b'.repeat(40)}]
  ]) assert.equal(await harness([run], {11: jobs}).check(), null);
});

test('continue past a successful compile-only run to a qualifying full run', async () => {
  assert.equal(await harness([run, {...run, id: 12}], {11: [{name: 'build', conclusion: 'success'}], 12: [verified]}).check(), 12);
});

test('an API error cannot be mistaken for successful verification', async () => {
  const github = {
    rest: {actions: {listWorkflowRuns: Symbol()}},
    async paginate() { throw new Error('API unavailable'); }
  };
  await assert.rejects(() => findVerifiedRun({github, owner: 'DimonSmart', repo: 'FigVam', sha, currentRunId: 99}), /API unavailable/);
});
