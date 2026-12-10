export type Evidence = 'confirmed' | 'missing' | 'unverified';

export interface EmploymentPeriod {
  // Calendar months in YYYY-MM. A current role has no end month.
  start?: string;
  end?: string;
  current?: boolean;
}

export interface ApplicationProofInput {
  asOfMonth: string;
  contactCurrent: boolean;
  employment: readonly EmploymentPeriod[];
  gapReviewed: boolean;
  claims: readonly Evidence[];
}

export type ReviewFinding = 'contact-review' | 'employment-dates' | 'employment-gap' | 'claim-evidence';

const monthNumber = (month?: string): number | null => {
  if (!month || !/^\d{4}-(0[1-9]|1[0-2])$/.test(month)) return null;
  return Number(month.slice(0, 4)) * 12 + Number(month.slice(5, 7)) - 1;
};

// A review result is not authorization to send, a hiring score or a finding
// that a candidate is ineligible. Gaps require acknowledgment, not disclosure.
export function reviewApplicationProof(input: ApplicationProofInput): ReviewFinding[] {
  const findings: ReviewFinding[] = [];
  if (!input.contactCurrent) findings.push('contact-review');
  const asOf = monthNumber(input.asOfMonth);
  const spans: [number, number][] = [];
  let incomplete = asOf === null;
  for (const period of input.employment) {
    const start = monthNumber(period.start);
    const end = period.current && period.end === undefined ? asOf : monthNumber(period.end);
    if (asOf === null || start === null || end === null || start > end || end > asOf
      || (period.current && period.end !== undefined)) {
      incomplete = true;
    } else {
      spans.push([start, end]);
    }
  }
  if (incomplete) findings.push('employment-dates');
  spans.sort((a, b) => a[0] - b[0]);
  let latest: number | undefined;
  let gap = false;
  for (const [start, end] of spans) {
    if (latest !== undefined && start - latest - 1 >= 6) gap = true;
    latest = latest === undefined ? end : Math.max(latest, end);
  }
  if (latest !== undefined && asOf !== null && asOf - latest >= 6) gap = true;
  // Incomplete dates may cover apparent gaps. Ask for those dates first.
  if (!incomplete && gap && !input.gapReviewed) findings.push('employment-gap');
  if (input.claims.some((claim) => claim !== 'confirmed')) findings.push('claim-evidence');
  return findings;
}
