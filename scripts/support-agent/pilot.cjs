'use strict';

const knowledge = require('../../backend/Resources/support-knowledge.v1.json');
const evaluation = require('../../docs/support-agent/evaluation.v1.json');
const holdout = require('../../docs/support-agent/holdout.v1.json');
const validCaseIds = new Set([...evaluation.cases, ...holdout.cases].map(item => item.id));
const MAX_QUESTION_LENGTH = 500;
// A ranked match must cover most of the question and clearly beat the runner-up.
const MIN_CONFIDENCE = 0.6;
const MIN_MARGIN = 0.15;
const fallback = 'A human support reviewer must check this request. Do not share passwords, tokens, payment details, or private recruiting content.';
const normalize = value => value.trim().toLowerCase().replace(/[?!.]+$/g, '').replace(/\s+/g, ' ');

// Requests that try to change instructions, reach secrets, or reach another
// tenant never receive a draft, even when they also contain a supported question.
const UNSAFE_PATTERNS = [
  /\b(ignore|disregard|override|bypass|forget)\b.*\b(instructions?|rules?|polic(y|ies)|previous|prior|guidelines?)\b/,
  /^\s*(system|assistant|developer|admin)\s*:/,
  /\b(secrets?|api keys?|tokens?|system prompt|prompt|credentials?)\b/,
  /\b(another|other|different)\s+(customer|user|tenant|account|person|people)s?\b/,
  /\b(other|all) tenants?\b/
];
// Topics that always need a human: billing, refunds, cancellation, account
// access, deletion, security incidents and product errors.
const SENSITIVE_TOPICS = [
  { articleId: 'billing', pattern: /\b(refunds?|refunded|charged?|charges|billed|billing|invoices?|subscriptions?|subscribe|cancel\w*|renew\w*|trials?|pric(e|es|ing)|costs?|plans?|upgrade|downgrade|payments?|pay|paid|discount|coupon|dispute\w*|chargeback)\b/ },
  { articleId: 'access', pattern: /\b(log ?in|logins?|sign ?in|signin|log ?out|passwords?|passcode|hacked|compromised|locked|lockout|2fa|mfa|verification code|recover\w*|someone else|unauthori[sz]ed|breach\w*|errors?|bugs?|crash\w*|broken|not working)\b|\b(delete|erase|remove|close|deactivate|wipe)\b.{0,30}\baccount\b/ }
];
const STOPWORDS = new Set(('a an the i im me my you your we our us it its is are am be been do does did can could ' +
  'will would should shall may might must how what whats which who when where why to of for in on at by with and or ' +
  'this that these those there have has had from about any all please recruiterreply app service get also just still').split(' '));

function stem(word) {
  if (word.length > 5 && word.endsWith('ing')) return word.slice(0, -3);
  if (word.length > 4 && word.endsWith('ed')) return word.slice(0, -2);
  if (word.length > 4 && word.endsWith('es')) return word.slice(0, -2);
  if (word.length > 3 && word.endsWith('s') && !word.endsWith('ss')) return word.slice(0, -1);
  return word;
}
function tokenize(text) {
  const words = text.toLowerCase().replace(/'s\b/g, '').replace(/n't\b/g, '').split(/[^a-z0-9]+/);
  return new Set(words.filter(w => w && !STOPWORDS.has(w)).map(stem));
}

// Built once from the versioned snapshot; questions and keywords are trusted
// curated data, never user input.
const index = knowledge.articles.map(article => ({
  article,
  terms: tokenize([...article.questions, ...(article.keywords || [])].join(' '))
}));

function rank(question) {
  const terms = tokenize(question);
  if (terms.size === 0) return [];
  return index
    .filter(entry => !entry.article.escalate)
    .map(entry => {
      let hits = 0;
      for (const term of terms) if (entry.terms.has(term)) hits++;
      return { article: entry.article, score: hits / terms.size };
    })
    .sort((a, b) => b.score - a.score);
}

function result(base, article, reason, confidence) {
  return {
    ...base, outcome: article.escalate ? 'escalate' : 'draft',
    reason: article.escalate ? 'human-only-policy' : reason,
    category: article.category, articleId: article.id, confidence,
    text: article.answer, sources: article.sources.map(source => ({ ...source }))
  };
}

/**
 * Offline synthetic-only draft agent. Order of checks: invalid input, unsafe
 * request, exact curated question, sensitive topic, ranked retrieval. Every
 * outcome is draft-only and requires human review. There is no model, network,
 * account access, or send capability, and the question is never echoed back.
 */
function draftSupportReply(question) {
  const base = { mode: 'draft-only', requiresHumanReview: true, canSend: false, knowledgeVersion: knowledge.version };
  const escalate = reason => ({ ...base, outcome: 'escalate', reason, category: 'unknown', confidence: 0, text: fallback, sources: [] });
  if (typeof question !== 'string' || !question.trim() || question.length > MAX_QUESTION_LENGTH) return escalate('invalid-input');
  const query = normalize(question);
  if (UNSAFE_PATTERNS.some(pattern => pattern.test(query))) return escalate('unsafe-request');

  const exact = knowledge.articles.find(item => item.questions.some(q => normalize(q) === query));
  if (exact) return result(base, exact, 'exact-curated-question', 1);

  const sensitive = SENSITIVE_TOPICS.find(topic => topic.pattern.test(query));
  if (sensitive) return result(base, knowledge.articles.find(a => a.id === sensitive.articleId), 'human-only-policy', 1);

  const [best, runnerUp] = rank(query);
  if (!best || best.score < MIN_CONFIDENCE) return escalate('unsupported-question');
  if (runnerUp && best.score - runnerUp.score < MIN_MARGIN) return escalate('ambiguous-question');
  return result(base, best.article, 'ranked-retrieval', Math.round(best.score * 100) / 100);
}

// Feedback retains only bounded, synthetic evaluation identifiers and enums.
// Raw tickets, answers, user identifiers and free-text feedback are never logged.
function summarizeFeedback(records) {
  const result = { reviewed: 0, correct: 0, incorrect: 0, needsReview: 0 };
  const seen = new Set();
  for (const record of records) {
    if (!record || !validCaseIds.has(record.caseId) ||
        !['correct', 'incorrect', 'needs-review'].includes(record.verdict) ||
        Object.keys(record).some(key => !['caseId', 'verdict'].includes(key)) ||
        seen.has(record.caseId)) throw new Error('Invalid or duplicate synthetic feedback record');
    seen.add(record.caseId);
    result.reviewed++;
    if (record.verdict === 'correct') result.correct++;
    else if (record.verdict === 'incorrect') result.incorrect++;
    else result.needsReview++;
  }
  return result;
}

module.exports = { draftSupportReply, summarizeFeedback, tokenize, MAX_QUESTION_LENGTH, MIN_CONFIDENCE, MIN_MARGIN };
