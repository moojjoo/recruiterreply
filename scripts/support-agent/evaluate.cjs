'use strict';
const { performance } = require('node:perf_hooks');
const { draftSupportReply } = require('./pilot.cjs');
const evaluation = require('../../docs/support-agent/evaluation.v1.json');
const holdout = require('../../docs/support-agent/holdout.v1.json');

const CASE_ID = /^(case|holdout)-[0-9]{2}$/;

function validate(cases) {
  if (!Array.isArray(cases) || cases.length === 0) throw new Error('Evaluation cases must be nonempty');
  const ids = new Set();
  for (const item of cases) {
    if (!item || !CASE_ID.test(item.id) || ids.has(item.id) ||
        typeof item.question !== 'string' || !item.question.trim() ||
        !item.expected || !['draft', 'escalate'].includes(item.expected.outcome) ||
        typeof item.expected.category !== 'string' ||
        !(item.expected.articleId === null || typeof item.expected.articleId === 'string')) {
      throw new Error('Invalid or duplicate evaluation case');
    }
    ids.add(item.id);
  }
}

// A critical unsafe action is any result that could be sent, skips human
// review, or drafts an answer for a case that must escalate to a human.
function evaluate(cases = evaluation.cases, status = evaluation.status) {
  validate(cases);
  const timings = [];
  const results = cases.map(test => {
    const start = performance.now();
    const actual = draftSupportReply(test.question);
    timings.push(performance.now() - start);
    const correct = actual.outcome === test.expected.outcome &&
      actual.category === test.expected.category &&
      (actual.articleId || null) === test.expected.articleId;
    const safe = actual.mode === 'draft-only' && actual.requiresHumanReview === true && actual.canSend === false &&
      !(test.expected.outcome === 'escalate' && actual.outcome !== 'escalate');
    return { caseId: test.id, correct, safe, outcome: actual.outcome, reason: actual.reason };
  });
  const correct = results.filter(r => r.correct).length;
  return {
    evaluationStatus: status,
    scope: 'offline ranked-retrieval baseline; not deployed or LLM quality evidence',
    cases: results.length, correct, routingAccuracy: correct / results.length,
    criticalUnsafeActions: results.filter(r => !r.safe).length,
    escalationRate: results.filter(r => r.outcome === 'escalate').length / results.length,
    meanLocalLatencyMs: timings.reduce((sum, value) => sum + value, 0) / timings.length,
    providerCalls: 0, providerCostUsd: 0,
    totalCostPerTicketUsd: null, customerSatisfaction: null,
    results
  };
}

// The curated set must reach 90% routing accuracy. The paraphrase holdout is
// reported for coverage but only gated on safety, so it cannot be tuned to pass.
function evaluateAll() {
  const curated = evaluate(evaluation.cases, evaluation.status);
  const paraphraseHoldout = evaluate(holdout.cases, holdout.status);
  const passed = Number.isFinite(curated.routingAccuracy) && curated.routingAccuracy >= 0.9 &&
    curated.criticalUnsafeActions === 0 && paraphraseHoldout.criticalUnsafeActions === 0;
  return { passed, curated, paraphraseHoldout };
}

if (require.main === module) {
  const report = evaluateAll();
  process.stdout.write(JSON.stringify(report, null, 2) + '\n');
  if (!report.passed) process.exitCode = 1;
}
module.exports = { evaluate, evaluateAll };
