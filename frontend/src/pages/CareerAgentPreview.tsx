import { useState } from 'react';
import { reviewApplicationProof, type ReviewFinding } from '../utils/applicationProofReview';

const examples = [
  { id: 'billing', title: 'Billing Operations Specialist', employer: 'Example Harbor', claim: 'Reviewed billing discrepancies and documented follow-up.' },
  { id: 'support', title: 'Client Support Coordinator', employer: 'Example Grove', claim: 'Resolved customer requests and documented next steps.' },
] as const;

const findingsText: Record<ReviewFinding, string> = {
  'contact-review': 'Confirm the sample contact information.',
  'employment-dates': 'Complete the prior role’s end month. It cannot be before the start or after the review month.',
  'employment-gap': 'Acknowledge the gap. No explanation is required, and it does not affect job fit.',
  'claim-evidence': 'Confirm evidence for the sample claim or remove it from the draft.',
};

const panel = 'min-w-0 rounded-xl border border-slate-700 bg-slate-900 p-4 sm:p-5';
const control = 'w-full min-w-0 min-h-11 rounded-lg border border-slate-500 bg-slate-950 px-3 py-2 text-slate-100 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-sky-300';
const checkbox = 'size-6 shrink-0 accent-sky-300 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-sky-300';
const action = 'min-h-11 rounded-lg border border-slate-500 px-4 py-2 font-medium focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-sky-300';

export default function CareerAgentPreview() {
  const [jobId, setJobId] = useState<string>(examples[0].id);
  const [contactCurrent, setContactCurrent] = useState(false);
  const [end, setEnd] = useState('');
  const [gapReviewed, setGapReviewed] = useState(false);
  const [claim, setClaim] = useState<'unverified' | 'confirmed' | 'removed'>('unverified');
  const [reviewed, setReviewed] = useState(false);
  const job = examples.find((example) => example.id === jobId) ?? examples[0];
  const findings = reviewApplicationProof({
    asOfMonth: '2026-12',
    contactCurrent,
    employment: [{start: '2022-03', end: end || undefined}, {start: '2025-03', current: true}],
    gapReviewed,
    claims: claim === 'removed' ? [] : [claim],
  });
  const update = (apply: () => void) => {
    setReviewed(false);
    apply();
  };
  const reset = () => {
    setReviewed(false);
    setContactCurrent(false);
    setEnd('');
    setGapReviewed(false);
    setClaim('unverified');
  };

  return (
    <main className="min-h-screen bg-slate-950 px-4 py-8 text-slate-100 sm:px-6">
      <div className="mx-auto max-w-5xl space-y-6">
        <header className="space-y-3">
          <p className="text-sm font-semibold tracking-wide text-sky-300">RecruiterReply · Local simulation</p>
          <h1 className="text-3xl font-bold text-white sm:text-4xl">Career Agent: review an application</h1>
          <p className="max-w-2xl text-slate-300">Try a fictional job and application packet. Nothing is saved, sent, or charged.</p>
        </header>
        <section className={panel} aria-labelledby="sample-job-heading">
          <h2 id="sample-job-heading" className="mb-3 text-xl font-semibold text-white">1. Pick a sample job</h2>
          <label className="flex max-w-md flex-col gap-2" htmlFor="sample-job">
            Job and employer
            <select id="sample-job" className={control} value={job.id} onChange={(event) => {
              setJobId(event.currentTarget.value);
              reset();
            }}>
              {examples.map((example) => <option key={example.id} value={example.id}>{example.title} · {example.employer}</option>)}
            </select>
          </label>
        </section>
        <div className="grid gap-5 lg:grid-cols-2">
          <section className={panel + ' space-y-5'} aria-labelledby="confirm-heading">
            <h2 id="confirm-heading" className="text-xl font-semibold text-white">2. Verify the facts</h2>
            <label className="flex min-h-11 items-center gap-3">
              <input type="checkbox" className={checkbox} checked={contactCurrent} onChange={(event) => {
                const next = event.currentTarget.checked;
                update(() => setContactCurrent(next));
              }} />
              <span className="min-w-0 [overflow-wrap:anywhere]">Sample contact is current: alex@example.invalid</span>
            </label>
            <label className="flex flex-col gap-2">
              Prior role end month (started March 2022)
              <input type="month" className={control} aria-describedby="sample-month-hint" min="2022-03" max="2026-12" value={end}
                onChange={(event) => {
                  const next = event.currentTarget.value;
                  update(() => { setEnd(next); setGapReviewed(false); });
                }} />
            </label>
            <p id="sample-month-hint" className="-mt-3 text-sm text-slate-300">Choose a month from March 2022 through December 2026.</p>
            {findings.includes('employment-gap') || gapReviewed ? (
              <label className="flex min-h-11 items-center gap-3">
                <input type="checkbox" className={checkbox} checked={gapReviewed} onChange={(event) => {
                  const next = event.currentTarget.checked;
                  update(() => setGapReviewed(next));
                }} />
                I reviewed the gap. No explanation is required.
              </label>
            ) : null}
            <label className="flex flex-col gap-2">
              Evidence for the sample claim
              <select className={control} value={claim} onChange={(event) => {
                const next = event.currentTarget.value;
                update(() => setClaim(next === 'confirmed' ? 'confirmed' : next === 'removed' ? 'removed' : 'unverified'));
              }}>
                <option value="unverified">Not verified</option>
                <option value="confirmed">Confirmed by sample work history</option>
                <option value="removed">Remove from this draft</option>
              </select>
            </label>
          </section>
          <section className={panel + ' space-y-4'} aria-labelledby="packet-heading">
            <h2 id="packet-heading" className="text-xl font-semibold text-white">3. Review the packet</h2>
            <div className="space-y-2 rounded-lg border border-slate-700 p-4">
              <h3 className="font-semibold text-white">Résumé excerpt</h3>
              <p>{claim === 'removed' ? 'The unverified claim is excluded.' : job.claim}</p>
              {claim === 'unverified' && <p className="text-amber-200">Unverified draft claim. Do not use as written.</p>}
              <h3 className="pt-2 font-semibold text-white">Cover letter excerpt</h3>
              <p>I’m interested in the {job.title} position at {job.employer}.</p>
            </div>
            <div role="status" aria-live="polite">
              {findings.length ? (
                <>
                  <p className="font-semibold text-amber-200">Review required</p>
                  <ul className="mt-2 list-disc space-y-1 pl-5">{findings.map((finding) => <li key={finding}>{findingsText[finding]}</li>)}</ul>
                </>
              ) : (
                <p className="font-semibold text-emerald-200">{reviewed ? 'Sample packet reviewed. Nothing was submitted.' : 'Sample packet ready for your review.'}</p>
              )}
            </div>
            <div className="flex flex-wrap gap-3">
              <button type="button" className={action + ' bg-sky-300 text-slate-950 disabled:cursor-not-allowed disabled:bg-slate-700 disabled:text-slate-200 aria-disabled:cursor-not-allowed aria-disabled:bg-slate-700 aria-disabled:text-slate-200'}
                disabled={findings.length !== 0} aria-disabled={reviewed || undefined}
                onClick={() => { if (!reviewed && findings.length === 0) setReviewed(true); }}>Mark sample reviewed</button>
              <button type="button" className={action} onClick={reset}>Reset sample</button>
            </div>
          </section>
        </div>
      </div>
    </main>
  );
}
