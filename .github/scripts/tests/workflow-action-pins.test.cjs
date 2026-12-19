'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');

const workflowsDir = path.resolve(__dirname, '../../workflows');
const pinnedUses = [];
const workflowPrefix = 'moojjoo/recruiterreply/.github/workflows/';
// IAM trusts these reusable workflows at a reviewed commit, without an upstream release tag.
const trustedWorkflowSha = '03f2edf7e952b6adc7ce2a877c459429fa1f6f47';

for (const file of fs.readdirSync(workflowsDir).filter(name => name.endsWith('.yml'))) {
  const contents = fs.readFileSync(path.join(workflowsDir, file), 'utf8');
  for (const [lineNumber, line] of contents.split(/\r?\n/).entries()) {
    const match = line.match(/\buses:\s+([^\s#]+)\s*(?:#\s*(v\d+))?/);
    if (!match || match[1].startsWith('./')) continue;
    pinnedUses.push({file, lineNumber: lineNumber + 1, reference: match[1], version: match[2]});
  }
}

test('only reviewed isolated Dev callers use same-repository workflow pins', () => {
  const actual = pinnedUses.filter(use => use.reference.startsWith(workflowPrefix))
    .map(({file, reference}) => [file, reference]).sort();
  const expected = ['provision', 'recover'].map(mode => [
    `terraform-isolated-dev-request-${mode}.yml`,
    `${workflowPrefix}terraform-isolated-dev-${mode}.yml@${trustedWorkflowSha}`,
  ]);
  expected.unshift([
    'isolated-dev-recovery-rehearsal.yml',
    `${workflowPrefix}isolated-dev-recovery-writer.yml@9c9297ffb967ed450a2000c9fca771254cdabc7f`,
  ]);
  assert.deepEqual(actual, expected);
});

test('every external workflow action is pinned to a full commit SHA with a version comment', () => {
  const externalUses = pinnedUses.filter(use => !use.reference.startsWith(workflowPrefix));
  assert.ok(externalUses.length > 0);
  for (const use of externalUses) {
    assert.match(use.reference, /^[^@]+@[0-9a-f]{40}$/, `${use.file}:${use.lineNumber}`);
    assert.match(use.version || '', /^v\d+$/, `${use.file}:${use.lineNumber} should retain its upstream version comment`);
  }
});
