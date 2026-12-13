'use strict';

// A reusable workflow may not request more than its caller job grants. GitHub
// checks every job statically, ignoring `if`, and rejects the whole run with
// startup_failure before any job starts, so nothing else catches a mismatch.

const assert = require('node:assert/strict');
const {readFileSync, readdirSync} = require('node:fs');
const {join} = require('node:path');
const test = require('node:test');

const LEVELS = {none: 0, read: 1, write: 2};
const ALL = '*';
const directory = join(__dirname, '../../workflows');
const workflows = Object.fromEntries(readdirSync(directory)
  .filter(name => /\.ya?ml$/.test(name))
  .map(name => [name, readFileSync(join(directory, name), 'utf8')]));

/** Read the `permissions` key at one exact indent; null when it is not declared. */
function permissionsAt(lines, indent) {
  const key = new RegExp(`^ {${indent}}permissions:\\s*(.*?)\\s*(?:#.*)?$`);
  const start = lines.findIndex(line => key.test(line));
  if (start === -1) return null;
  const inline = key.exec(lines[start])[1];
  if (inline === '{}') return {};
  if (inline === 'read-all' || inline === 'write-all') return {[ALL]: inline.slice(0, -4)};
  assert.equal(inline, '', `Unsupported permissions syntax: ${inline}`);

  const permissions = {};
  for (const line of lines.slice(start + 1)) {
    if (/^\s*(?:#.*)?$/.test(line)) continue;
    if (line.search(/\S/) <= indent) break;
    const entry = /^\s+([a-z-]+):\s*(none|read|write)\s*(?:#.*)?$/.exec(line);
    assert.ok(entry, `Unsupported permissions entry: ${line.trim()}`);
    permissions[entry[1]] = entry[2];
  }
  return permissions;
}

function parse(source) {
  const lines = source.split(/\r?\n/);
  const jobsStart = lines.findIndex(line => /^jobs:\s*(?:#.*)?$/.test(line));
  assert.ok(jobsStart >= 0, 'Workflow has no jobs');
  const jobs = [];
  for (const line of lines.slice(jobsStart + 1)) {
    if (/^[^\s#]/.test(line)) break;
    const name = /^ {2}([\w-]+):\s*(?:#.*)?$/.exec(line);
    if (name) jobs.push({name: name[1], lines: []});
    else jobs.at(-1)?.lines.push(line);
  }
  return {
    permissions: permissionsAt(lines, 0),
    jobs: jobs.map(job => ({
      name: job.name,
      permissions: permissionsAt(job.lines, 4),
      uses: job.lines.map(line => /^ {4}uses:\s*\.\/\.github\/workflows\/(\S+)/.exec(line)?.[1]).find(Boolean),
    })),
  };
}

const level = (permissions, scope) => LEVELS[permissions[scope] ?? permissions[ALL] ?? 'none'];

/** Compare every local reusable-workflow call with what the called file requests. */
function checkCalls(sources) {
  const calls = [];
  const violations = [];
  for (const [file, source] of Object.entries(sources)) {
    const caller = parse(source);
    for (const job of caller.jobs.filter(candidate => candidate.uses)) {
      const call = `${file}#${job.name} -> ${job.uses}`;
      calls.push(call);
      const granted = job.permissions ?? caller.permissions;
      if (!granted) {
        violations.push(`${call}: caller permissions must be explicit`);
        continue;
      }
      const called = parse(sources[job.uses]);
      const requests = [['workflow', called.permissions],
        ...called.jobs.map(target => [target.name, target.permissions])];
      for (const [origin, requested] of requests) {
        for (const scope of Object.keys(requested || {})) {
          if (level(requested, scope) > level(granted, scope)) {
            violations.push(`${call}: ${origin} requests ${scope}: ${requested[scope]}`);
          }
        }
      }
    }
  }
  return {calls, violations};
}

test('every caller grants everything its reusable workflow requests', () => {
  const {calls, violations} = checkCalls(workflows);
  assert.deepEqual(violations, []);
  // Listed in full so a parsing gap cannot silently drop a caller.
  assert.deepEqual(calls.sort(), [
    'build.yml#deploy-dev -> promote.yml',
    'build.yml#dispatch-dev-acceptance -> dispatch-lower-acceptance.yml',
    'promote-prod.yml#promote -> promote.yml',
    'promote-test.yml#dispatch-test-acceptance -> dispatch-lower-acceptance.yml',
    'promote-test.yml#promote -> promote.yml',
    'rollback-prod.yml#rollback -> promote.yml',
  ]);
  const references = Object.values(workflows).join('\n')
    .match(/^\s*(?:-\s*)?uses:\s*["']?\.\/\.github\/workflows\//gm);
  assert.equal(references.length, calls.length);
});

test('the regression that blocked Production deploy and rollback is detected', () => {
  const widened = {...workflows,
    'promote.yml': workflows['promote.yml'].replace(/^  actions: read$/m, '  actions: write')};
  assert.notEqual(widened['promote.yml'], workflows['promote.yml']);
  const {violations} = checkCalls(widened);
  for (const caller of ['promote-prod.yml#promote', 'rollback-prod.yml#rollback']) {
    assert.ok(violations.includes(`${caller} -> promote.yml: workflow requests actions: write`), caller);
  }
});

test('a job-level request is checked even when the job would be skipped', () => {
  const called = `on:
  workflow_call:
permissions:
  contents: read
jobs:
  never:
    if: false
    permissions:
      actions: write # only for one environment
    runs-on: ubuntu-24.04
`;
  const caller = permissions => `on: push
${permissions}
jobs:
  call:
    uses: ./.github/workflows/called.yml
`;
  const check = permissions => checkCalls({'called.yml': called, 'caller.yml': caller(permissions)}).violations;
  assert.deepEqual(check('permissions:\n  contents: read\n  actions: read'),
    ['caller.yml#call -> called.yml: never requests actions: write']);
  assert.deepEqual(check('permissions:\n  contents: read\n  actions: write'), []);
  assert.deepEqual(check('permissions: write-all'), []);
  assert.equal(check('permissions: {}').length, 2);
  assert.equal(check('').length, 1);
});

test('Production workflows never receive Actions write', () => {
  for (const name of ['promote-prod.yml', 'rollback-prod.yml', 'promote.yml']) {
    assert.doesNotMatch(workflows[name], /actions: write|write-all/, name);
  }
});
