const test = require('node:test');
const assert = require('node:assert/strict');
const {issueNumberFromPullRequest, linkedIssueNumbers, acceptanceChecklistComplete, ensureIssueLink} = require('./pr-issue-linking.cjs');

test('detects issue number from managed branch names', () => {
  assert.equal(issueNumberFromPullRequest({head: {ref: 'feature/451-auto-close-linked-issues'}}), 451);
  assert.equal(issueNumberFromPullRequest({head: {ref: 'fix/22-auth'}}), 22);
});

test('detects issue number from execute command when branch is generic', () => {
  assert.equal(issueNumberFromPullRequest({head: {ref: 'work'}, body: 'Implemented via /execute 451'}), 451);
});

test('adds a partial link until acceptance criteria are complete', () => {
  const body = '## Acceptance criteria\n- [ ] Verify CI';
  assert.equal(acceptanceChecklistComplete(body), false);
  assert.match(ensureIssueLink(body, 451), /Refs #451/);
  assert.deepEqual(linkedIssueNumbers(ensureIssueLink(body, 451)), [451]);
});

test('adds the guarded completion marker only for a complete checklist', () => {
  const body = '## Acceptance criteria\n- [x] Verify CI';
  assert.equal(acceptanceChecklistComplete(body), true);
  assert.match(ensureIssueLink(body, 451), /Dev-Completes: #451/);
});

test('does not duplicate an existing issue link', () => {
  const body = '## Acceptance criteria\n- [x] Verify CI\n\nDev-Completes: #451';
  assert.equal(ensureIssueLink(body, 451), body);
});

for (const verb of ['Closes', 'Fixes', 'Resolves']) {
  test(verb + ' identifies a single same-repository issue on a labeled docs branch', () => {
    assert.equal(issueNumberFromPullRequest({head:{ref:'docs/example'}, body:verb + ' #805.'}), 805);
  });
}
test('consistent routing hints agree; conflicting hints fail closed', () => {
  const head = {ref:'fix/805-example'};
  assert.equal(issueNumberFromPullRequest({head, body:'Closes #805\n\n/execute 805'}), 805);
  for (const body of ['Closes #806', '/execute 806', 'Closes #805, #806', 'Closes other/project#805']) {
    assert.equal(issueNumberFromPullRequest({head, body}), null);
  }
});
test('quoted, commented, fenced and inline examples are not issue links', () => {
  const body = ['> Closes #3', '<!-- Fixes #4 -->', '```', 'Resolves #5', '```', '`/execute 6`', '    Fixes #7', 'Closes #805'].join('\n');
  assert.equal(issueNumberFromPullRequest({body}), 805);
});
test('multi-issue and pull-style cross-repository references are not eligible routing', () => {
  for (const body of ['Fixes #805\nResolves #806', 'Closes #805, resolves #806', 'Fixes owner/other#805', 'Fixes #0']) {
    assert.equal(issueNumberFromPullRequest({body}), null);
  }
});
test('past-tense and mid-sentence closing keywords count toward the single link', () => {
  for (const body of ['Fixed #805', 'Resolved: #805.', 'This closes #805.', 'Closed #805 after review']) {
    assert.equal(issueNumberFromPullRequest({head:{ref:'claude/example'}, body}), 805, body);
  }
  assert.equal(issueNumberFromPullRequest({head:{ref:'fix/805-example'}, body:'This fixes #805 for docs.'}), 805);
  assert.equal(issueNumberFromPullRequest({body:'This fixes a flaky docs check.\nCloses #805'}), 805);
});
test('any conflicting or cross-repository closing keyword fails closed', () => {
  const head = {ref:'fix/805-example'};
  for (const body of ['Fixed #806', 'This also closes #806.', 'Resolves owner/other#805 too', 'fixes https://github.com/owner/other/issues/805', 'Closes #805\nand fixed #806']) {
    assert.equal(issueNumberFromPullRequest({head, body}), null, body);
  }
});
