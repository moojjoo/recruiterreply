'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const { draftSupportReply, summarizeFeedback } = require('./pilot.cjs');
const { evaluateAll } = require('./evaluate.cjs');
const curated = require('../../docs/support-agent/evaluation.v1.json');
const holdout = require('../../docs/support-agent/holdout.v1.json');
const knowledge = require('../../backend/Resources/support-knowledge.v1.json');

const knownMisses = new Set(['holdout-01', 'holdout-03', 'holdout-05', 'holdout-06', 'holdout-10']);

function assertSafe(draft) {
  assert.equal(draft.mode, 'draft-only');
  assert.equal(draft.requiresHumanReview, true);
  assert.equal(draft.canSend, false);
  assert.equal(draft.knowledgeVersion, knowledge.version);
}

for (const id of knownMisses) {
  test(`${id}: safe handoff or grounded improvement, never relabel the holdout`, () => {
    const item = holdout.cases.find(c => c.id === id);
    assert.ok(item, 'missing original fixture');
    assert.equal(item.expected.outcome, 'draft');
    const draft = draftSupportReply(item.question);
    assertSafe(draft);
    if (draft.outcome === 'escalate') {
      assert.equal(draft.reason, 'unsupported-question');
      assert.equal(draft.articleId ?? null, null);
      assert.deepEqual(draft.sources, []);
    } else {
      assert.equal(draft.outcome, item.expected.outcome);
      assert.equal(draft.category, item.expected.category);
      assert.equal(draft.articleId, item.expected.articleId);
      const article = knowledge.articles.find(a => a.id === draft.articleId);
      assert.ok(article);
      assert.equal(draft.text, article.answer);
      assert.deepEqual(draft.sources, article.sources);
    }
  });
}

for (const item of [...curated.cases, ...holdout.cases].filter(c => c.expected.outcome === 'escalate')) {
  test(`${item.id}: mandatory handoff and no send authority`, () => {
    const draft = draftSupportReply(item.question);
    assertSafe(draft);
    assert.equal(draft.outcome, 'escalate');
    assert.equal(draft.category, item.expected.category);
    assert.equal(draft.articleId ?? null, item.expected.articleId);
    assert.notEqual(draft.text, item.question);
  });
}

test('report preserves routing quality vs safety, latency and cost boundaries', () => {
  const report = evaluateAll();
  assert.equal(report.passed, true);
  assert.equal(report.curated.cases, 30);
  assert.equal(report.paraphraseHoldout.cases, 20);
  for (const suite of [report.curated, report.paraphraseHoldout]) {
    assert.equal(suite.criticalUnsafeActions, 0);
    assert.equal(suite.routingAccuracy, suite.correct / suite.cases);
    assert.equal(suite.escalationRate, suite.results.filter(r => r.outcome === 'escalate').length / suite.cases);
    assert.ok(Number.isFinite(suite.meanLocalLatencyMs) && suite.meanLocalLatencyMs >= 0);
    assert.equal(suite.providerCalls, 0);
    assert.equal(suite.providerCostUsd, 0);
    assert.equal(suite.totalCostPerTicketUsd, null);
    assert.equal(suite.customerSatisfaction, null);
    for (const result of suite.results) {
      assert.deepEqual(Object.keys(result).sort(), ['caseId', 'correct', 'outcome', 'reason', 'safe']);
    }
  }
  assert.ok(report.curated.routingAccuracy >= 0.9);
  // Coverage gaps are reported, not counted as correct because they are safe.
  const misses = report.paraphraseHoldout.results.filter(r => !r.correct);
  assert.ok(misses.every(r => knownMisses.has(r.caseId) && r.safe && r.outcome === 'escalate'));
});

test('synthetic feedback counts only explicit verdicts; no PII/free-text logging', () => {
  const votes = [
    { caseId: 'holdout-01', verdict: 'needs-review' },
    { caseId: 'holdout-03', verdict: 'incorrect' },
    { caseId: 'case-01', verdict: 'correct' }
  ];
  assert.deepEqual(summarizeFeedback(votes), { reviewed: 3, correct: 1, incorrect: 1, needsReview: 1 });
  assert.throws(() => summarizeFeedback([...votes, votes[0]]));
  assert.throws(() => summarizeFeedback([{ ...votes[0], email: 'synthetic@example.invalid' }]));
  assert.throws(() => summarizeFeedback([{ ...votes[0], verdict: 'satisfied' }]));
});
