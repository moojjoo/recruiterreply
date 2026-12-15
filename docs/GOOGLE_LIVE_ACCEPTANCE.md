# Live Google sign-in acceptance (Dev)

Issue #766 adds a repeatable, attended browser check of Google sign-in against
the exact Dev release. It adds coverage for #649 and the exact-release
acceptance work in #694. It does not replace either of them.

## Three independent checks

| Check | Where | Counts as live Google? |
| --- | --- | --- |
| Dev gate and native application email sign-in | `playwright.auth.config.ts`, `tests/e2e/dev-authenticated.spec.ts` | No. Google is never used there. |
| Google provider fixtures: provider selection, callback session, logout, rejected or colliding callback | `tests/e2e/cognito-google.spec.ts`, `tests/e2e/google-provider-session.spec.ts`, `CognitoGoogleCallbackTests` | No. These are synthetic and run in routine CI. |
| Live Google sign-in | `playwright.google-live.config.ts`, `tests/e2e/google-live/` | Yes. Reported on its own as pass, fail or not-run. |

A mock, a saved browser session, a Gmail or Calendar connector, or a direct
API call never counts as a live Google pass, because none of them goes
through the Google redirect flow.

## Before a run

- Use the dedicated, non-personal Google test account only. Its owner keeps
  its password and recovery details; they are never stored in this
  repository, in GitHub secrets, or in an Actions log.
- Find the full SHA of the release now deployed to Dev from the
  "Dev is deployed and ready to validate" summary of the `build.yml` run.
- Use a supported, visible browser: Google Chrome (default) or Microsoft
  Edge. The run uses a fresh browser profile each time.
- Dev only. Do not point this at Test or Production.

## Run it

From the repository root in WSL, with a desktop browser available:

```bash
npm ci --ignore-scripts
export PLAYWRIGHT_ENV=dev
export RR_RELEASE_SHA=<full 40-character deployed Dev SHA>
export GOOGLE_LIVE_EXPECTED_EMAIL=<the dedicated Google test account address>
# Optional: GOOGLE_LIVE_BROWSER_CHANNEL=msedge, GOOGLE_LIVE_HANDOFF_MINUTES=10,
# GOOGLE_LIVE_RESULT_PATH=/tmp/google-live-result.json
npx playwright test --config=playwright.google-live.config.ts
```

The config refuses to start in CI or for any environment other than Dev.

## The one-time sign-in handoff

The terminal prints a `Handoff:` line each time the browser needs the person.

1. **Dev gate.** Sign in to the Dev gate in the browser window with your own
   gate account.
2. **Google.** The test opens RecruiterReply's login page and selects
   `Continue with Google`. Complete Google's sign-in, consent, MFA or any
   security challenge directly on Google's pages. Do not bypass a Google
   security control. If Google refuses the browser, the run fails at
   `google-sign-in` and nothing else is tried.
3. **Return sign-in.** After the app-only logout, the test selects
   `Continue with Google` again. If Google shows an account chooser, pick
   the same test account.

The test never types, reads or saves a credential. Each handoff waits up to
`GOOGLE_LIVE_HANDOFF_MINUTES` (10 by default).

## What it verifies

| Phase | Pass means |
| --- | --- |
| `dev-gate` | A fresh browser is sent to the gate, and returns to RecruiterReply after sign-in. |
| `google-sign-in` | `Continue with Google` goes through the application Cognito domain and Google, and returns to a signed-in RecruiterReply page. |
| `app-session` | `/api/auth/me` returns the intended test profile, the HttpOnly application session cookie exists, and no browser-readable token is stored. |
| `app-only-logout` | Logout removes the application session, while the Dev gate stays active: a protected page lands on RecruiterReply's own login page. |
| `return-sign-in` | Google sign-in again returns the same application profile. |

Not linking a colliding profile silently is covered by controlled fixtures,
not by the live account: `CognitoGoogleCallbackTests` checks that a Google
identity whose email already belongs to another profile gets no session and
no link, and `google-provider-session.spec.ts` checks the message that the
login page then shows.

## Linking check (#712)

`GOOGLE_LIVE_CHECK=link` runs a second attended check instead: one Dev email
account links the dedicated Google test account, and both sign-in methods then
open the same profile.

Before running it:

- Have a Dev **email** test account in the application pool that you control.
  Using the same address as the Google test account keeps the #766 check's
  expected-email test valid afterwards.
- The Google test account must not already be linked to any Dev profile. A
  Google identity is linked to at most one profile, and a replaced one can
  never be linked again, so this check fails with `google-already-linked` or
  at `confirm-link` if a previous #766 run created a Google-only profile for
  it. Run the linking check first, or use a Google account that has never
  signed in to Dev.

```bash
export PLAYWRIGHT_ENV=dev
export RR_RELEASE_SHA=<full 40-character deployed Dev SHA>
export GOOGLE_LIVE_CHECK=link
npx playwright test --config=playwright.google-live.config.ts
```

| Phase | Pass means |
| --- | --- |
| `dev-gate` | As above. |
| `email-sign-in` | `Continue with email` returns a signed-in profile that lists an email method and no Google method. |
| `link-google` | Profile's `Link Google account` goes through Google and returns to `/profile?link=confirm`. Nothing is linked yet. |
| `confirm-link` | `Link Google sign-in` links it; the profile lists both methods and is unchanged. |
| `google-returns-same-profile` | After app-only logout, Google sign-in opens the same profile. |
| `email-returns-same-profile` | After app-only logout, email sign-in opens the same profile. |

This must happen within 15 minutes of the email sign-in: linking needs a
recent sign-in.

## Output

The run prints one `GOOGLE_LIVE_RESULT` JSON line, and writes the same JSON to
`GOOGLE_LIVE_RESULT_PATH` if set. It holds only the check name, environment,
release SHA, start time, overall outcome, and each phase's outcome with a
fixed failure label such as `google-handoff-not-finished`. It never holds an
email, a profile ID, a full URL, callback parameters, cookies or page
contents. Traces, screenshots and videos are off, and the browser profile is
discarded when the run ends.

## Live run record

Add a row after each attended run.

| Date (UTC) | Check | Release SHA | Outcome | Notes |
| --- | --- | --- | --- | --- |
| Not yet run | sign-in (#766) | | not-run | |
| Not yet run | link (#712) | | not-run | |
