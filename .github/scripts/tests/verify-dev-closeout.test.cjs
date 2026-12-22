'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const {REPOSITORY, REPOSITORY_ID} = require('../collect-dev-production-candidate.cjs');
const {verifyDevCloseout, waitForAcceptance} = require('../verify-dev-closeout.cjs');

const sha = 'a'.repeat(40);
const newer = 'b'.repeat(40);
const [owner, repo] = REPOSITORY.split('/');
const requiredJobs = [
  ['deploy-dev / promote', 'Upload immutable release manifest'],
  ['deploy-dev / dev-browser-smoke', 'Run authenticated Dev smoke suite'],
  ['dispatch-dev-acceptance / dispatch', 'Dispatch authenticated lower-environment validation'],
  ['verify-dev-seo-http'],
];

function fixture(eventName) {
  const passed = {status: 'completed', conclusion: 'success'};
  const run = id => ({...passed, id, head_repository: {id: REPOSITORY_ID}, head_branch: 'main',
    head_sha: sha, event: 'workflow_dispatch', run_attempt: 1});
  const build = run(10);
  const acceptance = {...run(20), repository: {id: REPOSITORY_ID},
    path: '.github/workflows/playwright-authenticated.yml'};
  const evidence = {sha, buildRunId: 10, acceptanceRunId: 20, deploymentId: 30,
    backendDigest: 'sha256:' + 'c'.repeat(64)};
  const payload = eventName === 'issues'
    ? {action: 'labeled', label: {name: 'dev-acceptance-verified'}, issue: {number: 968}}
    : {inputs: {deployed_sha: sha, acceptance_run_id: '20', build_run_id: '10'}};
  payload.repository = {id: REPOSITORY_ID};
  const context = {repo: {owner, repo}, ref: 'refs/heads/main', sha, eventName, payload,
    actor: eventName === 'issues' ? owner : 'github-actions[bot]'};
  const jobs = requiredJobs.map(([name, step]) => ({
    ...passed, name, run_id: 10, run_attempt: 1, head_sha: sha,
    steps: step ? [{...passed, name: step}] : [],
  }));
  const page = {jobs, total_count: jobs.length};
  const main = {object: {sha}};
  const calls = [];
  const responses = new Map([
    ['actions/runs/10', build], ['actions/runs/20', acceptance],
    ['actions/runs/10/jobs?per_page=100', page], ['git/ref/heads/main', main],
  ]);
  const api = {async json(endpoint) {
    calls.push(endpoint);
    assert.ok(responses.has(endpoint), 'Unexpected API request ' + endpoint);
    return structuredClone(responses.get(endpoint));
  }};
  const collect = async (client, revision) => {
    calls.push('collect');
    assert.equal(client, api);
    assert.equal(revision, sha);
    return evidence;
  };
  return {context, payload, build, acceptance, jobs, page, main, calls, evidence,
    wait: sleep => waitForAcceptance(context, api, sleep),
    verify: (collector = collect) => verifyDevCloseout(context, api, collector)};
}

for (const event of ['workflow_dispatch', 'issues']) {
  test(event + ' verifies the exact candidate and checks main last', async () => {
    const f = fixture(event);
    assert.deepEqual(await f.verify(), f.evidence);
    assert.deepEqual(f.calls, ['collect', 'actions/runs/10', 'actions/runs/20',
      'actions/runs/10/jobs?per_page=100', 'git/ref/heads/main']);
  });

  test(event + ' propagates failed artifact verification before reading jobs', async () => {
    const f = fixture(event);
    const failure = new Error('Acceptance digest mismatch');
    await assert.rejects(f.verify(async () => { throw failure; }), error => error === failure);
    assert.deepEqual(f.calls, []);
  });

  test(event + ' rejects a newer main revision even after the jobs pass', async () => {
    const f = fixture(event);
    f.main.object.sha = newer;
    await assert.rejects(f.verify(), /Main advanced/);
  });

  for (const which of ['build', 'acceptance']) {
    for (const [label, change] of Object.entries({
      'another run': {id: 123}, 'a rerun': {run_attempt: 2}, 'another repository': {head_repository: {id: 42}},
      'another commit': {head_sha: newer}, 'an unfinished run': {status: 'in_progress'},
      'a failed run': {conclusion: 'failure'},
    })) {
      test(event + ' blocks ' + which + ' evidence changed to ' + label, async () => {
        const f = fixture(event);
        Object.assign(f[which], change);
        await assert.rejects(f.verify(), /Run identity or attempt changed/);
      });
    }
  }
}

for (const [event, mutations] of Object.entries({
  issues: {
    'another actor': f => { f.context.actor = 'another-user'; },
    'wrong label': f => { f.payload.label.name = 'other'; },
    'removed label': f => { f.payload.action = 'unlabeled'; },
    'missing issue': f => { delete f.payload.issue; },
    'untyped number': f => { f.payload.issue.number = '968'; },
  },
  workflow_dispatch: {
    'wrong owner': f => { f.context.repo.owner = 'fork'; },
    'wrong repository': f => { f.payload.repository.id = 42; },
    'wrong ref': f => { f.context.ref = 'refs/heads/topic'; },
    'short SHA': f => { f.context.sha = sha.slice(0, 7); },
    'wrong event': f => { f.context.eventName = 'push'; },
    'wrong actor': f => { f.context.actor = owner; },
    'old event': f => { f.context.eventName = 'workflow_run'; },
    'missing inputs': f => { delete f.payload.inputs; },
    'different SHA': f => { f.payload.inputs.deployed_sha = newer; },
    'missing SHA': f => { delete f.payload.inputs.deployed_sha; },
    'same run twice': f => { f.payload.inputs.build_run_id = '20'; },
  },
})) {
  for (const [label, mutate] of Object.entries(mutations)) {
    test(event + ' rejects ' + label + ' before collecting evidence', async () => {
      const f = fixture(event);
      mutate(f);
      await assert.rejects(f.verify(), /Untrusted closeout context|Expected owner acceptance retry|Invalid acceptance dispatch/);
      if (event === 'workflow_dispatch') await assert.rejects(f.wait());
      assert.deepEqual(f.calls, []);
    });
  }
}

for (const field of ['acceptance_run_id', 'build_run_id']) {
  test('superseded ' + field + ' cannot trigger closeout', async () => {
    const f = fixture('workflow_dispatch');
    f.payload.inputs[field] = '19';
    await assert.rejects(f.verify(), /Superseded/);
    assert.deepEqual(f.calls, ['collect']);
  });

  test('malformed or missing ' + field + ' rejected before any request', async () => {
    for (const id of [undefined, 20, '0', '-1', '001', '1e2', '1/jobs', '9007199254740993']) {
      const f = fixture('workflow_dispatch');
      f.payload.inputs[field] = id;
      await assert.rejects(f.verify(), /Invalid acceptance dispatch/);
      await assert.rejects(f.wait(), /Invalid acceptance dispatch/);
      assert.deepEqual(f.calls, []);
    }
  });
}

test('owner retry verifies directly and cannot enter the polling job', async () => {
  const f = fixture('issues');
  await assert.rejects(f.wait(), /Only dispatched closeout/);
  assert.deepEqual(f.calls, []);
});

test('successful acceptance returns immediately', async () => {
  const f = fixture('workflow_dispatch');
  await f.wait(() => assert.fail('unexpected sleep'));
  assert.deepEqual(f.calls, ['actions/runs/20']);
});

test('pending acceptance waits for successful completion on the same run', async () => {
  const f = fixture('workflow_dispatch');
  Object.assign(f.acceptance, {status: 'queued', conclusion: null});
  await f.wait(() => {
    if (f.calls.length === 1) f.acceptance.status = 'in_progress';
    else Object.assign(f.acceptance, {status: 'completed', conclusion: 'success'});
  });
  assert.deepEqual(f.calls, Array(3).fill('actions/runs/20'));
});

test('pending acceptance times out within fifteen minutes', async () => {
  const f = fixture('workflow_dispatch');
  Object.assign(f.acceptance, {status: 'in_progress', conclusion: null});
  let elapsed = 0;
  await assert.rejects(f.wait(ms => { elapsed += ms; }), /Timed out/);
  assert.ok(elapsed > 0 && elapsed <= 15 * 60_000);
});

for (const [label, change] of Object.entries({
  'wrong ID': {id: 21}, 'wrong repository': {repository: {id: 42}}, 'fork': {head_repository: {id: 42}},
  'topic branch': {head_branch: 'topic'}, 'wrong SHA': {head_sha: newer}, 'rerun': {run_attempt: 2},
  'wrong workflow': {path: '.github/workflows/build.yml'}, 'PR trigger': {event: 'pull_request'},
})) {
  test('poll rejects ' + label + ' even after a valid first response', async () => {
    const f = fixture('workflow_dispatch');
    Object.assign(f.acceptance, {status: 'in_progress', conclusion: null});
    await assert.rejects(f.wait(() => Object.assign(f.acceptance, change, {
      status: 'completed', conclusion: 'success',
    })), /Untrusted acceptance run/);
    assert.equal(f.calls.length, 2);
  });
}

for (const conclusion of ['failure', 'skipped', 'cancelled', 'timed_out', null]) {
  test('poll fails immediately on completed acceptance with conclusion ' + conclusion, async () => {
    const f = fixture('workflow_dispatch');
    f.acceptance.conclusion = conclusion;
    await assert.rejects(f.wait(() => assert.fail('unexpected sleep')), /Acceptance did not pass/);
    assert.equal(f.calls.length, 1);
  });
}

test('a partial job page cannot prove there are no duplicates', async () => {
  const f = fixture('issues');
  f.page.total_count++;
  await assert.rejects(f.verify(), /Incomplete build jobs/);
});

for (const [index, [name, step]] of requiredJobs.entries()) {
  for (const change of [{run_id: 20}, {run_attempt: 2}, {head_sha: newer}]) {
    test(name + ' rejects mismatched ' + Object.keys(change)[0], async () => {
      const f = fixture('workflow_dispatch');
      Object.assign(f.jobs[index], change);
      await assert.rejects(f.verify(), /Wrong build job identity/);
    });
  }

  for (const target of [name, step].filter(Boolean)) {
    for (const reason of ['missing', 'duplicate', 'skipped', 'failure', 'unfinished']) {
      test(target + ' blocks closeout when ' + reason, async () => {
        const f = fixture(target === name ? 'workflow_dispatch' : 'issues');
        const items = target === name ? f.jobs : f.jobs[index].steps;
        const item = items.find(entry => entry.name === target);
        if (reason === 'missing') items.splice(items.indexOf(item), 1);
        else if (reason === 'duplicate') items.push({...item});
        else if (reason === 'unfinished') item.status = 'in_progress';
        else item.conclusion = reason;
        f.page.total_count = f.jobs.length;
        await assert.rejects(f.verify(), error => error.message.includes(target));
      });
    }
  }
}
