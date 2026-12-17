import { test } from 'node:test';
import assert from 'node:assert/strict';
import { draftAllowed, prepare, propose, verify } from './public-release.mjs';

const sha = 'a'.repeat(40);
const build = { schema_version: 1, repository: 'moojjoo/recruiterreply', status: 'built',
  source_sha: sha, build_run_id: 123, frontend_digest: 'sha256:' + '1'.repeat(64),
  backend_digest: 'sha256:' + '2'.repeat(64) };
const prod = { ...build, environment: 'prod', status: 'success', sha, run_id: 456, run_attempt: 1,
  run_url: 'https://github.com/moojjoo/recruiterreply/actions/runs/456' };
const buildRun = { id: 123, head_sha: sha, head_branch: 'main', conclusion: 'success',
  path: '.github/workflows/build.yml' };
const prodRun = { ...buildRun, id: 456, path: '.github/workflows/promote-prod.yml', run_attempt: 1 };

test('baseline, numeric increments and strongest change', () => {
  assert.equal(propose(null, []), 'v1.0.0');
  const messages = ['fix(ui): label'];
  assert.equal(propose('v1.9.9', messages), 'v1.9.10');
  messages.push('feat(RR-914): footer');
  assert.equal(propose('v1.9.9', messages), 'v1.10.0');
  messages.push('refactor: simplify\n\nBREAKING CHANGE: remove v1');
  assert.equal(propose('v1.9.9', messages), 'v2.0.0');
  assert.throws(() => propose('v1.9.9', messages, 'minor'));
  assert.equal(propose('v1.9.9', ['feat(api)!: change']), 'v2.0.0');
});

test('internal changes skip and unknown messages require review', () => {
  assert.equal(propose('v1.0.0', ['ci: verify']), null);
  assert.throws(() => propose('v1.0.0', ['RR-914: footer']));
  assert.equal(propose('v1.0.0', ['RR-914: footer'], 'minor'), 'v1.1.0');
});

test('dry run requires exact successful promotion evidence', () => {
  verify(build, prod, buildRun, prodRun, sha);
  for (const change of [{ sha: 'b'.repeat(40) }, { frontend_digest: build.backend_digest },
    { backend_digest: undefined }, { status: 'failed' }, { environment: 'dev' }, { run_attempt: 2 }])
    assert.throws(() => verify(build, { ...prod, ...change }, buildRun, prodRun, sha));
  assert.throws(() => verify(build, prod, buildRun, { ...prodRun, conclusion: 'failure' }, sha));
});

test('newer work stays unreleased and edited evidence stops preparation', () => {
  const candidate = '## Unreleased\n\n- One\n\n## v1.0.0 - 2026-01-01\n';
  const current = candidate.replace('- One', '- Two\n- One');
  const result = prepare(candidate, current, 'v1.1.0', '2026-12-17');
  assert.equal(result.entries, '- One');
  assert.equal(result.changelog, current.replace('- One', '\n## v1.1.0 - 2026-12-17\n\n- One'));
  assert.throws(() => prepare(candidate, current.replace('One', 'Edited'), 'v1.1.0', '2026-12-17'));
});

test('preview, mismatched approval, duplicate retry and conflicting versions', () => {
  const approval = 'v1.0.0@' + sha;
  assert.equal(draftAllowed([], 'v1.0.0', sha), false);
  assert.throws(() => draftAllowed([], 'v1.0.0', sha, 'yes'));
  assert.equal(draftAllowed([], 'v1.0.0', sha, approval), true);
  const releases = [{ tag_name: 'v1.0.0', target_commitish: sha }];
  assert.equal(draftAllowed(releases, 'v1.0.0', sha, approval), false);
  assert.throws(() => draftAllowed(releases, 'v1.0.0', 'b'.repeat(40), approval));
});
