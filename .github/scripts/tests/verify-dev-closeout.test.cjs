'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const {REPOSITORY, REPOSITORY_ID} = require('../collect-dev-production-candidate.cjs');
const {verifyDevCloseout} = require('../verify-dev-closeout.cjs');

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
  const acceptance = run(20);
  const evidence = {sha, buildRunId: 10, acceptanceRunId: 20, deploymentId: 30,
    backendDigest: 'sha256:' + 'c'.repeat(64)};
  const payload = eventName === 'issues'
    ? {action: 'labeled', label: {name: 'dev-acceptance-verified'}, issue: {number: 968}}
    : {action: 'completed', workflow_run: structuredClone(acceptance)};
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
    verify: (collector = collect) => verifyDevCloseout(context, api, collector)};
}

for (const event of ['workflow_run', 'issues']) {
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
  workflow_run: {
    'wrong owner': f => { f.context.repo.owner = 'fork'; },
    'wrong repository': f => { f.payload.repository.id = 42; },
    'wrong ref': f => { f.context.ref = 'refs/heads/topic'; },
    'short SHA': f => { f.context.sha = sha.slice(0, 7); },
    'wrong event': f => { f.context.eventName = 'push'; },
    'wrong action': f => { f.payload.action = 'requested'; },
    'missing run': f => { delete f.payload.workflow_run; },
    'fork': f => { f.payload.workflow_run.head_repository.id = 42; },
    'topic branch': f => { f.payload.workflow_run.head_branch = 'topic'; },
    'different SHA': f => { f.payload.workflow_run.head_sha = newer; },
    'PR trigger': f => { f.payload.workflow_run.event = 'pull_request'; },
    'rerun': f => { f.payload.workflow_run.run_attempt = 2; },
    'unfinished': f => { f.payload.workflow_run.status = 'in_progress'; },
    'cancelled': f => { f.payload.workflow_run.conclusion = 'cancelled'; },
  },
})) {
  for (const [label, mutate] of Object.entries(mutations)) {
    test(event + ' rejects ' + label + ' before collecting evidence', async () => {
      const f = fixture(event);
      mutate(f);
      await assert.rejects(f.verify(), /Untrusted closeout context|Expected owner acceptance retry|Invalid acceptance event/);
      assert.deepEqual(f.calls, []);
    });
  }
}

test('a successful but superseded acceptance cannot trigger closeout', async () => {
  const f = fixture('workflow_run');
  f.payload.workflow_run.id = 19;
  await assert.rejects(f.verify(), /Superseded acceptance event/);
  assert.deepEqual(f.calls, ['collect']);
});

test('a partial job page cannot prove there are no duplicates', async () => {
  const f = fixture('issues');
  f.page.total_count++;
  await assert.rejects(f.verify(), /Incomplete build jobs/);
});

for (const [index, [name, step]] of requiredJobs.entries()) {
  for (const change of [{run_id: 20}, {run_attempt: 2}, {head_sha: newer}]) {
    test(name + ' rejects mismatched ' + Object.keys(change)[0], async () => {
      const f = fixture('workflow_run');
      Object.assign(f.jobs[index], change);
      await assert.rejects(f.verify(), /Wrong build job identity/);
    });
  }

  for (const target of [name, step].filter(Boolean)) {
    for (const reason of ['missing', 'duplicate', 'skipped', 'failure', 'unfinished']) {
      test(target + ' blocks closeout when ' + reason, async () => {
        const f = fixture(target === name ? 'workflow_run' : 'issues');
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
