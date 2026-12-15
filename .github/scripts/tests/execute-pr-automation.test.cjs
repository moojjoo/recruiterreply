'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const workflow = fs.readFileSync(path.join(__dirname, '../../workflows/execute-pr-automation.yml'), 'utf8');
const signal = fs.readFileSync(path.join(__dirname, '../../workflows/pr-automation-signal.yml'), 'utf8');

test('pull request changes reach the trusted workflow without pull_request_target', () => {
  // GitHub rejects pull_request_target runs on this public repository at startup.
  for (const source of [workflow, signal]) assert.doesNotMatch(source, /^  pull_request_target:/m);
  const name = signal.match(/^name: (.+)$/m)[1];
  const watched = JSON.parse(workflow.match(/workflow_run:\s*\n\s*workflows: (\[.*\])/)[1]);
  assert.ok(watched.includes(name));
  assert.match(signal, /^  pull_request:$/m);
  for (const type of ['opened', 'ready_for_review', 'synchronize', 'reopened', 'labeled', 'converted_to_draft']) {
    assert.match(signal, new RegExp(`types: \\[.*\\b${type}\\b.*\\]`));
  }
});

test('the pull request signal is unprivileged and passes on no PR content', () => {
  assert.match(signal, /^permissions: \{\}$/m);
  assert.equal(signal.match(/permissions:/g).length, 1);
  assert.doesNotMatch(signal, /\$\{\{|uses:|secrets/);
});

test('trusted workflow accepts owner commands and serializes asynchronous reevaluation', () => {
  assert.match(workflow, /issue_comment:\s*\n\s*types: \[created\]/);
  assert.match(workflow, /concurrency:[\s\S]*cancel-in-progress: true/);
  assert.match(workflow, /context\.payload\.comment\?\.user\?\.login !== ownerLogin/);
  const untrustedBranch = workflow.match(/if \(context\.payload\.comment\?\.user\?\.login !== ownerLogin\) \{([\s\S]*?)\} else if/);
  assert.ok(untrustedBranch && !/\bcontinue\b/.test(untrustedBranch[1]));
  assert.match(workflow, /group: execute-pr-automation-.*pull_request\.number.*workflow_run\.pull_requests\[0\]\.number.*event\.issue\.number/);
  assert.match(workflow, /resolveTargetPullRequestNumber\(context\.eventName, context\.payload\)/);
  assert.match(workflow, /throw new Error\(message\)/);
  assert.doesNotMatch(workflow, /workflow_dispatch:/);
  assert.match(workflow, /pull_request_review:[\s\S]*types: \[submitted, dismissed\]/);
  assert.doesNotMatch(workflow, /pull_request_review_thread:/);
});



test('Dependabot eligibility is evaluated before unmanaged PRs are skipped', () => {
  const classify = workflow.indexOf('policy.classifyDependabotUpdate');
  const skip = workflow.indexOf('!labeled && !managed && !trustedDependabotUpdate');
  assert.ok(classify >= 0 && skip > classify);
  assert.doesNotMatch(workflow, /if \(!labeled && !managed\) continue/);
  assert.match(workflow, /if \(!labeled && managed\)[\s\S]*labels: \['execute-dev'\]/);
  assert.match(workflow, /Dependabot eligibility=/);
  assert.match(workflow, /readiness=/);
});

test('high-risk authorization is invalidated on changed heads or revocation', () => {
  assert.match(workflow, /current\.head\.sha !== full\.head\.sha/);
  assert.match(workflow, /disablePullRequestAutoMerge/);
  assert.match(workflow, /ownerAuthorization:authorization\.authorized/);
});

test('high-risk merge is atomically bound to the re-read head SHA', () => {
  const cleanup = workflow.indexOf("risk === 'high' && item.autoMergeRequest");
  const readiness = workflow.indexOf('policy.validateReadiness');
  const reread = workflow.indexOf('current.head.sha !== full.head.sha');
  const expectedShaMerge = workflow.indexOf("sha:current.head.sha");
  const enable = workflow.indexOf('enablePullRequestAutoMerge');
  assert.ok(cleanup >= 0 && readiness > cleanup && reread > readiness && expectedShaMerge > reread && enable > expectedShaMerge);
  assert.match(workflow, /if \(risk === 'high' && !majorDependabotUpdate\)[\s\S]*github\.rest\.pulls\.merge/);
});

test('protected REST merge has the required least-privilege repository permission', () => {
  assert.match(workflow, /permissions:[\s\S]*contents: write/);
  assert.match(workflow, /github\.rest\.pulls\.merge\([\s\S]*sha:current\.head\.sha/);
  assert.doesNotMatch(workflow, /personal access token/i);
});

test('successful protected merges explicitly dispatch the existing Dev build', () => {
  assert.match(workflow, /permissions:[\s\S]*actions: write/);
  assert.match(workflow, /github\.rest\.actions\.createWorkflowDispatch\(\{owner, repo, workflow_id:'build\.yml', ref:'main'\}\)/);
  assert.match(workflow, /Merged; Dev deployment dispatch failed/);
});

test('publishes a stable native readiness check without automation-ready labels', () => {
  assert.match(workflow, /checks: write/);
  assert.match(workflow, /PR readiness policy/);
  assert.match(workflow, /checks\.create/);
  assert.match(workflow, /checks\.update/);
  assert.doesNotMatch(workflow, /automation-ready/);
});

test('closing links opt in through the shared tested helper, with the repository scope (#807)', () => {
  assert.match(workflow, /const managed = executeDevOptIn\(full, `\$\{owner\}\/\$\{repo\}`\)/);
  assert.match(workflow, /issueNumberFromPullRequest\(full, `\$\{owner\}\/\$\{repo\}`\)/);
  assert.doesNotMatch(workflow, /does not opt a PR into execute-dev/);
  const optIn = workflow.indexOf('executeDevOptIn(full');
  const label = workflow.indexOf("labels: ['execute-dev']");
  assert.ok(optIn >= 0 && label > optIn);
});
