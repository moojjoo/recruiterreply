const assert = require('node:assert/strict');
const { ids, inspect, marker, references, markdownCell } = require('./report-dev-reconciliation.cjs');

assert.deepEqual(ids('Refs #320\nDev-Completes: #321', references), [320]);
assert.deepEqual(ids('Refs #320\nDev-Completes: #321', marker), [321]);
assert.deepEqual(ids('Refs #320\nRefs #320', references), [320]);
assert.deepEqual(ids('refs #314\nDEV-COMPLETES: #316', marker), [316]);

function check(body, issue = {}) {
  return inspect({ body }, { number: 320, body: '', labels: [], ...issue });
}
const partial = check('Refs #320\n## Acceptance criteria\n- [ ] Tests', { body: '- [ ] Validate' });
assert(partial.some(x => x.includes('final Dev-Completes')));
assert(partial.includes('unfinished issue acceptance checklist'));
assert(partial.includes('unfinished PR acceptance checklist'));
assert(partial.some(x => x.includes('not independently verified')));

const unheaded = check('Dev-Completes: #320\n- [x] Tests');
assert(unheaded.includes('unfinished PR acceptance checklist'));

const completed = 'Dev-Completes: #320\n## Acceptance criteria\n- [x] Tests';
const pendingValidation = check(completed + '\n## Post-merge validation\n- [ ] Verify Dev');
assert(pendingValidation.includes('unfinished post-merge validation checklist'));
assert(!pendingValidation.includes('unfinished PR acceptance checklist'));

const approved = check(completed, {
  labels: [{ name: 'dev-acceptance-verified' }],
  body: '- [x] Validate'
});
assert(!approved.some(x => x.includes('missing final')));
assert(!approved.some(x => x.includes('missing human-approved')));
assert(!approved.some(x => x.includes('unfinished')));
assert(approved.some(x => x.includes('CI/security')));
assert(approved.some(x => x.includes('Project membership')));

const wrongIssue = check('Dev-Completes: #316', { labels: [{ name: 'dev-acceptance-verified' }] });
assert(wrongIssue.some(x => x.includes('final Dev-Completes')));
assert.deepEqual(check('Refs #320'), check('Refs #320'), 'Repeated inspections are deterministic');
assert.equal(markdownCell('a|b'), 'a\\|b');
assert.equal(markdownCell('a\\\\|b'), 'a\\\\\\\\\\|b');
assert.equal(markdownCell('first\nsecond\r\tcell'), 'first second  cell');
assert.equal(markdownCell(null), '');
assert.equal(markdownCell('error \\\\ outside | table'), 'error \\\\\\\\ outside \\| table');
console.log('Reconciliation report conservative tests passed');
