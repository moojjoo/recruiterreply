'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const resolvePolicy = require('../resolve-image-retention-policy.cjs');

const SHA = {
  current: 'a'.repeat(40),
  dev: 'b'.repeat(40),
  test: 'c'.repeat(40),
  prod: 'd'.repeat(40),
  failed: 'e'.repeat(40)
};

function harness(histories) {
  const calls = [];
  return {
    calls,
    github: {
      async graphql(query, {environment, after}) {
        assert.match(query, /first: 100/);
        assert.match(query, /latestStatus/);
        calls.push([environment, after]);
        const rows = histories[environment] || [];
        const start = Number(after);
        const nodes = rows.slice(start, start + 100).map(({sha, state}) => ({
          commitOid: sha, latestStatus: state ? {state: state.toUpperCase()} : null
        }));
        const next = start + nodes.length;
        return {
          repository: {deployments: {
            totalCount: rows.length, nodes, pageInfo: {hasNextPage: next < rows.length, endCursor: String(next)}
          }},
          rateLimit: {remaining: 5000 - calls.length}
        };
      }
    },
    context: {repo: {owner: 'owner', repo: 'repo'}},
    core: {info() {}}
  };
}

test('keeps the in-flight SHA and only successful deployment histories', async () => {
  const tools = harness({
    dev: [{sha: SHA.failed, state: 'failure'}, {sha: SHA.dev, state: 'success'}],
    test: [{sha: SHA.test, state: 'success'}],
    prod: [{sha: SHA.prod, state: 'success'}]
  });
  const policy = await resolvePolicy({
    ...tools, currentEnvironment: 'dev', currentSha: SHA.current
  });
  assert.deepEqual(policy, {
    dev: [SHA.current, SHA.dev], test: [SHA.test], prod: [SHA.prod]
  });
});

test('deduplicates shared SHAs and enforces environment limits', async () => {
  const successful = Array.from({length: 12}, (_, index) => ({
    sha: index.toString(16).padStart(40, '0'), state: 'success'
  }));
  const tools = harness({dev: successful, test: successful, prod: successful});
  const policy = await resolvePolicy(tools);
  assert.equal(policy.dev.length, 10);
  assert.equal(policy.test.length, 5);
  assert.equal(policy.prod.length, 4);
  assert.equal(policy.dev[0], policy.test[0]);
});

test('fails closed when an environment has no successful history', async () => {
  const tools = harness({
    dev: [{sha: SHA.dev, state: 'success'}],
    test: [{sha: SHA.failed, state: 'failure'}],
    prod: [{sha: SHA.prod, state: 'success'}]
  });
  await assert.rejects(resolvePolicy(tools), /No successful test deployment/);
});

test('rejects an invalid in-flight deployment identity', async () => {
  const tools = harness({});
  await assert.rejects(
    resolvePolicy({...tools, currentEnvironment: 'dev', currentSha: 'short'}),
    /full lowercase commit SHA/
  );
});

test('sparse Dev and Prod histories and dense Test history need just 16 requests', async () => {
  const stale = {sha: SHA.failed, state: 'inactive'};
  const dev = Array(1308).fill(stale);
  dev[0] = {sha: SHA.current, state: 'success'};
  dev[1] = {sha: 'short', state: 'success'};
  dev[2] = {sha: SHA.failed, state: null};
  dev[99] = dev[100] = {sha: SHA.dev, state: 'success'};
  dev[1307] = {sha: SHA.prod, state: 'success'};
  const dense = Array.from({length: 142}, (_, i) => ({
    sha: i.toString(16).padStart(40, '0'), state: 'success'
  }));
  const tools = harness({dev, test: dense, prod: Array(73).fill({sha: SHA.prod, state: 'success'})});
  const result = await resolvePolicy({...tools, currentEnvironment: 'dev', currentSha: SHA.current});
  assert.deepEqual(result.dev, [SHA.current, SHA.dev, SHA.prod]);
  assert.deepEqual(result.test, dense.slice(0, 5).map(row => row.sha));
  assert.deepEqual(result.prod, [SHA.prod]);
  assert.equal(tools.calls.length, 16);
  assert.deepEqual(tools.calls.slice(-3), [['dev', '1300'], ['test', null], ['prod', null]]);
});

test('never returns a partial policy after a failed or inconsistent page', async () => {
  for (const corrupt of [
    page => { page.errors = [{message: 'incomplete'}]; },
    page => { page.repository.deployments.nodes[0] = null; },
    page => { delete page.repository.deployments.nodes[0].commitOid; },
    page => { delete page.repository.deployments.nodes[0].latestStatus; },
    page => { page.repository.deployments.pageInfo.hasNextPage = false; },
    page => { page.repository.deployments.pageInfo.endCursor = null; },
    page => { page.repository.deployments.pageInfo.endCursor = '100'; },
    page => { page.rateLimit = {remaining: 0, resetAt: 'later'}; },
    () => { throw new Error('rate limited'); }
  ]) {
    const tools = harness({dev: Array(250).fill({sha: SHA.dev, state: 'success'})});
    const fetch = tools.github.graphql;
    tools.github.graphql = async (...args) => {
      const page = await fetch(...args);
      corrupt(page);
      return page;
    };
    await assert.rejects(resolvePolicy(tools), /Incomplete|Inconsistent|budget exhausted|rate limited/);
    assert.ok(tools.calls.length <= 2);
  }
});

test('EC2 preview excludes successful builds and maintenance jobs from Dev rollback history', async () => {
  const tools = harness({
    dev: [SHA.failed, SHA.current, SHA.dev].map(sha => ({sha, state:'success'})),
    test: [{sha: SHA.test, state:'success'}], prod: [{sha: SHA.prod, state:'success'}]
  });
  const fetch = tools.github.graphql;
  tools.github.graphql = async (...args) => {
    const page = await fetch(...args);
    page.repository.deployments.nodes.forEach((row, i) => {
      row.latestStatus.logUrl = 'https://github.com/owner/repo/actions/runs/42/job/' + i;
    });
    return page;
  };
  tools.github.request = async (endpoint, {job_id}) => ({data: {
    id: Number(job_id), run_id: 42, head_sha: [SHA.failed, SHA.current, SHA.dev][job_id],
    name: ['build', 'retain', 'deploy-dev / promote'][job_id], conclusion: 'success'
  }});
  const args = {...tools, ec2Preview: true};
  assert.deepEqual((await resolvePolicy(args)).dev, [SHA.dev]);
  tools.github.request = async () => ({data: {run_id: 43}});
  await assert.rejects(resolvePolicy(args), /Mismatched Dev deployment/);
});
