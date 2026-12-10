import test from 'node:test';
import assert from 'node:assert/strict';
import { reviewApplicationProof } from './applicationProofReview.ts';

const baseline = {
  asOfMonth: '2026-12', contactCurrent: true, gapReviewed: false,
  employment: [{ start: '2024-02', current: true }], claims: ['confirmed'],
};
const check = (changes) => reviewApplicationProof({ ...baseline, ...changes });

test('clear evidence produces no findings, not submission permission', () => assert.deepEqual(check({}), []));
test('unconfirmed contact and application claims require review', () => assert.deepEqual(
  check({ contactCurrent: false, claims: ['confirmed', 'unverified', 'missing'] }),
  ['contact-review', 'claim-evidence'],
));
test('missing, impossible, backwards and future dates require review', () => {
  for (const employment of [
    [{ current: true }], [{ start: '2026-13', current: true }],
    [{ start: '2026-09', end: '2026-02' }], [{ start: '2027-01', current: true }],
    [{ start: '2024-01', current: true, end: '2026-12' }],
    [{ start: '2024-01' }],
  ]) assert.deepEqual(check({ employment }), ['employment-dates']);
});
test('six-month gap prompts acknowledgment without requiring an explanation', () => {
  const employment = [{ start: '2020-01', end: '2024-01' }, { start: '2024-08', current: true }];
  assert.deepEqual(check({ employment }), ['employment-gap']);
  assert.deepEqual(check({ employment, gapReviewed: true }), []);
});
test('overlapping or adjacent roles do not fabricate gaps', () => assert.deepEqual(check({ employment: [
  { start: '2026-04', current: true }, { start: '2025-10', end: '2026-01' },
  { start: '2025-02', end: '2026-03' },
] }), []));
test('incomplete dates suppress apparent gaps until corrected', () => assert.deepEqual(check({ employment: [
  { start: '2024-01', end: '2024-06' }, { start: '2024-07' },
] }), ['employment-dates']));
test('recent gaps use the explicit calendar date and the six-month boundary', () => {
  assert.deepEqual(check({ employment: [{ start: '2025-01', end: '2026-06' }] }), ['employment-gap']);
  assert.deepEqual(check({ employment: [{ start: '2025-01', end: '2026-07' }] }), []);
});
