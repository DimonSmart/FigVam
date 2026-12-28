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

const tree = 'c'.repeat(40);
const prHead = 'd'.repeat(40);
const repoRef = {full_name: 'DimonSmart/FigVam'};
const mergedPr = {
  merged_at: '2026-12-25T14:26:09Z', merge_commit_sha: sha,
  base: {ref: 'main', repo: repoRef}, head: {sha: prHead, repo: repoRef}
};
const prRun = {...run, id: 21, event: 'pull_request', head_branch: 'feature', head_sha: prHead};
const treeStep = {name: `Verified tree ${tree}`, status: 'completed', conclusion: 'success'};
const prVerified = {...verified, head_sha: prHead, steps: [treeStep]};

function prHarness({pulls = [mergedPr], runs = [prRun], jobs = [prVerified], releaseTree = tree} = {}) {
  const calls = [];
  const actions = {listWorkflowRuns: Symbol(), listJobsForWorkflowRunAttempt: Symbol()};
  const repos = {listPullRequestsAssociatedWithCommit: Symbol()};
  const github = {
    rest: {actions, repos},
    async paginate(method, params) {
      calls.push({method, params});
      if (method === repos.listPullRequestsAssociatedWithCommit) {
        assert.equal(params.commit_sha, sha);
        return pulls;
      }
      if (method === actions.listWorkflowRuns) return params.head_sha === prHead ? runs : [];
      assert.equal(method, actions.listJobsForWorkflowRunAttempt);
      assert.equal(params.run_id, prRun.id);
      assert.equal(params.attempt_number, prRun.run_attempt);
      return jobs;
    }
  };
  return {calls, actions, repos, check: () => findVerifiedRun({
    github, owner: 'DimonSmart', repo: 'FigVam', sha, tree: releaseTree, currentRunId: 99
  })};
}

test('reuse a merged main PR only with evidence of the exact tested source tree', async () => {
  const h = prHarness();
  assert.equal(await h.check(), prRun.id);
  assert.deepEqual(h.calls.map(c => c.method), [
    h.actions.listWorkflowRuns, h.repos.listPullRequestsAssociatedWithCommit,
    h.actions.listWorkflowRuns, h.actions.listJobsForWorkflowRunAttempt
  ]);
});

test('different source tree, old workflow or incomplete tree evidence requires full tests', async () => {
  for (const steps of [[], undefined, [{...treeStep, name: 'Verified tree ' + prHead}],
    [{...treeStep, conclusion: 'skipped'}], [{...treeStep, status: 'in_progress'}]]) {
    assert.equal(await prHarness({jobs: [{...prVerified, steps}]}).check(), null);
  }
  assert.equal(await prHarness({releaseTree: prHead}).check(), null);
  assert.equal(await prHarness({releaseTree: ''}).check(), null);
});

test('do not reuse an open PR, unrelated merge, non-main target or PR from a fork', async () => {
  for (const changes of [
    {merged_at: null}, {merge_commit_sha: prHead}, {base: {...mergedPr.base, ref: 'dev'}},
    {base: {...mergedPr.base, repo: {full_name: 'other/FigVam'}}},
    {head: {...mergedPr.head, repo: {full_name: 'other/FigVam'}}}
  ]) {
    const h = prHarness({pulls: [{...mergedPr, ...changes}]});
    assert.equal(await h.check(), null);
    assert.equal(h.calls.length, 2);
  }
});

test('PR build-only, wrong head, unsuccessful runs and wrong-attempt jobs cannot authorize release', async () => {
  for (const jobs of [[], [{...prVerified, name: 'build'}], [{...prVerified, conclusion: 'failure'}],
    [{...prVerified, conclusion: 'skipped'}], [{...prVerified, head_sha: sha}]]) {
    assert.equal(await prHarness({jobs}).check(), null);
  }
  for (const changes of [{event: 'workflow_dispatch'}, {head_sha: sha}, {conclusion: 'failure'},
    {head_repository: {full_name: 'other/FigVam'}}, {id: 99}]) {
    assert.equal(await prHarness({runs: [{...prRun, ...changes}]}).check(), null);
  }
});

test('deploy explicitly overrides implicit success() for skipped ancestor verification', () => {
  const {readFileSync} = require('node:fs');
  const {join} = require('node:path');
  const workflow = readFileSync(join(__dirname, '../workflows/ci.yml'), 'utf8');
  // A reused verified release skips Full verification. A successful publication
  // must still authorize deployment, while failed/skipped publication cannot.
  assert.match(workflow, /^  deploy-dev:\r?\n    needs: publish-image\r?\n    if: \$\{\{ !cancelled\(\) && needs\.publish-image\.result == 'success' \}\}/m);
  assert.match(workflow, /needs\.release-verification\.result == 'success' &&\s*\(needs\.full-verification\.result == 'success' \|\|\s*\(needs\.release-verification\.outputs\.reuse == 'true' && needs\.full-verification\.result == 'skipped'\)\)/);
});
