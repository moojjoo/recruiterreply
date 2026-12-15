# Google sign-in through Cognito

RecruiterReply's active Dev/Test authentication path uses the Cognito BFF. The
application BFF identity authority is separate from the Dev/Test perimeter
Cognito pool; perimeter credentials are never used as application credentials.
The frontend must start Google through `/api/auth/cognito/start?provider=Google`.

The legacy `/api/auth/google/*` JWT routes return 410 wherever the BFF is enabled
and fully configured, even if `LegacyAuth:Enabled` is true. Dev also sets
`LEGACY_AUTH_ENABLED: "false"` in `infra/aws/docker-compose.multi-env.yml`, which
retires `/api/auth/login` and `/api/auth/register` as well. The BFF is not enabled in
Production, so legacy sign-in keeps working there.

## Cognito configuration

For each application environment that enables Google, create a Google OAuth
web application and configure its callback to the application Cognito user-pool
domain:

```text
https://<cognito-domain>/oauth2/idpresponse
```

Add Google as a social identity provider on the application pool using
the client ID and secret stored in the approved environment configuration. The
BFF app client must then include both providers:

```hcl
cognito_bff_supported_identity_providers = {
  dev  = ["COGNITO", "Google"]
  test = ["COGNITO", "Google"]
}
```

The provider must exist in the user pool before applying the app-client
provider list. Do not commit Google credentials or place them in frontend
configuration. Keep Production provider setup and enablement separately
approved.

## Application behavior

- `Continue with Google` passes `provider=Google` to the Cognito BFF.
- `Continue with email` opens the normal Cognito hosted sign-in page.
- PKCE, state, nonce, secure cookies, and server-side session creation remain
  unchanged.
- A Google identity whose email already belongs to another account is not
  silently linked; explicit account-linking work is required separately.

## Existing-account linking

An existing authenticated user can link or replace Google from Profile using
the explicit `POST /api/auth/cognito/link/start` flow. The link target and the
replacement intent are bound into protected OAuth state, and the callback
requires the same recently authenticated user. The backend rejects identities
already linked to another user. A different Cognito subject on the same account
can be replaced only after explicit confirmation. Matching email addresses
alone never link accounts, and sessions for the replaced subject are rejected.

## Validation

1. Confirm the target Cognito app client lists `COGNITO` and `Google`.
2. Confirm the Google app callback exactly matches the Cognito
   `oauth2/idpresponse` URL.
3. Start Google from both `/login` and `/register` in Dev.
4. Verify the callback creates only the RecruiterReply session cookie and
   returns to `/dashboard`.
5. Verify email login, logout, invalid state, and same-email account behavior.

The repeatable, attended Dev check of steps 3 to 5 with the dedicated Google
test account is described in [GOOGLE_LIVE_ACCEPTANCE.md](GOOGLE_LIVE_ACCEPTANCE.md).

Three checks cover different things. None of them replaces another.

| Check | What it proves | When it runs |
| --- | --- | --- |
| Synthetic tests: `CognitoGoogleSessionFlowTests` and `tests/e2e/google-signin-check.spec.ts` | New and returning sign-in, same-email refusal, app-only logout, and no token in the browser, against a synthetic provider | Every PR |
| Dev configuration: `tests/e2e/dev-authenticated.spec.ts` | The deployed app selects Google or email in Cognito, and the legacy Google routes return 410 | After each Dev deployment |
| Live Google sign-in: the attended Playwright check in [GOOGLE_LIVE_ACCEPTANCE.md](GOOGLE_LIVE_ACCEPTANCE.md), or `scripts/dev-google-signin-check.cjs` below | A real Google account signs in on the deployed release | When a person runs it |

### Alternative: run the live Google check with the standalone script

Prefer the attended check in [GOOGLE_LIVE_ACCEPTANCE.md](GOOGLE_LIVE_ACCEPTANCE.md). This script is a lighter alternative that needs only Chrome and `npm ci`.

You need a Google account used only for testing, with no account in Dev under the same
email unless that account was created through Google. You also need Dev gate access and a
computer with Chrome. Plan for 10 minutes, with no Dev deployment running.

1. In the repository, run `npm ci`.
2. Run `read -r DEV_GOOGLE_TEST_EMAIL && export DEV_GOOGLE_TEST_EMAIL`, then type the
   test account's email. This keeps it out of shell history.
3. Run `node scripts/dev-google-signin-check.cjs`. A Chrome window opens with no saved
   sign-ins. For Edge, add `--channel=msedge`.
4. In that window, complete the Dev gate sign-in.
5. The script clicks **Continue with Google**. Complete the Google sign-in, consent, and
   any security challenge yourself.
6. The script checks the session, logs out of the app, and clicks **Continue with
   Google** again. Complete any Google pages that appear.
7. Copy the one-line result into the issue. It contains only the release SHA, outcome,
   phase, and reason.

| Outcome | Meaning |
| --- | --- |
| `pass` | First sign-in, app-only logout, and return sign-in all worked on that release |
| `fail` | The app, Cognito, or Google configuration did not behave as required; see `phase` and `reason` |
| `not-run` | No conclusion. For example, nobody completed the Google pages, or the release changed |

Google can refuse a browser that a script opened. The result is then `not-run` with
`google-refused-this-browser`. Do not change browser settings to get past it. Do these
steps by hand in an ordinary private window instead, and record them in the issue as a
manual check with the release SHA:

1. Sign in to the Dev gate, then select **Continue with Google** on `/login`. The
   dashboard opens with the test account's name.
2. In the browser's developer tools, confirm that Local storage has no `authToken` and
   that `__Host-rr_session` is marked HttpOnly and Secure.
3. Select **Logout**. The login page opens without asking for the Dev gate again.
4. Select **Continue with Google** again. The same account opens.

Close the window when you finish. Do not save screenshots, traces, or browser storage.
