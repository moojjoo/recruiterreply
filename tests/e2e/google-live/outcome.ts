/**
 * Sanitized outcome for the attended live Google check (#766).
 *
 * The summary is the only thing the live run prints or saves. It holds the
 * release SHA, the overall result and one coarse label per phase. It never
 * holds an email, an identifier, a full URL, query values or cookie values.
 */
export type PhaseOutcome = 'pass' | 'fail' | 'not-run';

export interface Phase {
  name: string;
  outcome: PhaseOutcome;
  detail?: string;
}

export type LiveCheck = 'dev-google-live-sign-in' | 'dev-email-google-live-link';

export interface RunSummary {
  check: LiveCheck;
  environment: 'dev';
  releaseSha: string;
  startedAt: string;
  outcome: 'pass' | 'fail';
  phases: Phase[];
}

const googleHosts = new Set(['accounts.google.com', 'myaccount.google.com']);
const safeDetail = /^[a-z0-9-]{1,60}$/;

/** Names where the browser stopped using only the kind of origin and a fixed label. */
export function classifyLocation(url: URL, appOrigin: string): string {
  if (url.origin === appOrigin) {
    if (url.pathname === '/api/auth/cognito/callback') return 'app-callback-stalled';
    if (url.pathname === '/login' && url.searchParams.has('error')) return 'app-returned-login-error';
    if (url.pathname === '/login' || url.pathname === '/register') return 'app-login-page';
    return 'app-other-page';
  }
  if (googleHosts.has(url.hostname)) return 'google-handoff-not-finished';
  if (url.hostname === 'app-auth-dev.recruiterreply.com') return 'application-cognito-not-finished';
  if (/\.amazoncognito\.com$/.test(url.hostname)) return 'dev-gate-not-finished';
  return 'unexpected-origin';
}

/**
 * Builds the printable summary. Phases that never started are reported as
 * not-run, and a run passes only when every expected phase passed live.
 */
export function summarizeRun(input: {
  check?: LiveCheck;
  releaseSha: string;
  startedAt: string;
  phases: Phase[];
  expected: string[];
}): RunSummary {
  const seen = new Map(input.phases.map(phase => [phase.name, phase]));
  const phases = input.expected.map((name): Phase => {
    const phase = seen.get(name);
    if (!phase) return { name, outcome: 'not-run' };
    return phase.detail && safeDetail.test(phase.detail)
      ? { name, outcome: phase.outcome, detail: phase.detail }
      : { name, outcome: phase.outcome };
  });
  return {
    check: input.check ?? 'dev-google-live-sign-in',
    environment: 'dev',
    releaseSha: /^[0-9a-f]{40}$/.test(input.releaseSha) ? input.releaseSha : 'invalid',
    startedAt: input.startedAt,
    outcome: phases.length > 0 && phases.every(phase => phase.outcome === 'pass') ? 'pass' : 'fail',
    phases,
  };
}
