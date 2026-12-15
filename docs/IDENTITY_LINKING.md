# Linking email and Google sign-in to one profile (#712)

One RecruiterReply profile (`users.id`) can have one active **email** sign-in and one active
**Google** sign-in. Both open the same profile, organizations, plan and Stripe records. Email
address equality never links anything.

## Data model

`user_identities` keeps one row per Cognito subject:

| Column | Meaning |
| --- | --- |
| `method` | `email` or `google`, proven by the signed ID token. `NULL` marks a row written before #712. |
| `revoked_at` | Set when the method is replaced. The row stays so the subject can never sign in or be linked again. |

Indexes (migration `AddIdentityCredentialMethods`, additive):

- `(provider, subject)` unique for every row, revoked included.
- `(user_id, provider, method)` unique where `method IS NOT NULL AND revoked_at IS NULL`.
- `(user_id, provider)` unique where `method IS NULL AND revoked_at IS NULL`, so pre-#712 rows stay one per profile.

The old `(user_id, provider)` index is dropped only after the new ones exist. Existing rows are not
rewritten. `Down` fails, and changes nothing, once any profile has two identity rows; running it on
a persistent database needs separate approval.

## How the method is decided

Cognito puts a signed `identities` claim only on federated users. RecruiterReply never links users
inside the pool (`AdminLinkProviderForUser`), so:

- no `identities` claim: `email`;
- exactly one identity with `providerType` `Google`: `google`;
- anything else: unclassified, and the sign-in fails.

The username prefix, email domain and requested provider are never used to decide the method.
A link must prove the method it asked for. A Google sign-in started with `identity_provider=Google`
must return a Google token.

A pre-#712 row is classified by its owner's next verified sign-in. Adding a method is refused while
the profile still has an unclassified row.

## Linking flow

1. **Start** `POST /api/auth/cognito/link/start?method=google|email&replaceExisting=`: needs a BFF
   session whose signed `auth_time` is under 15 minutes old. The OAuth state is bound to the user and
   to a hash of the initiating session cookie. Email linking opens the managed login page with
   `prompt=login`, so the user must prove the email credential.
2. **Callback**: checks user, session binding, issuer, fresh `auth_time` and method. It commits
   nothing. It stores a pending link in an encrypted `HttpOnly` cookie
   (`__Host-rr_link_pending`, 5 minutes) with a fingerprint of the profile's active identities, then
   sends the user to `/profile?link=confirm`.
3. **Confirm** `POST /api/auth/cognito/link/confirm` (CSRF protected): the cookie is cleared first,
   so it is single-use. The commit runs in a serializable transaction and rechecks the user, the
   session binding, recent authentication, the identity fingerprint, global ownership and legacy
   pointers. Replacing a method revokes the old row and writes the new one in the same transaction.
   If the current session used the replaced identity, that session is revoked and the user signs in
   again.
4. **Cancel** `POST /api/auth/cognito/link/cancel` only clears the cookie.

Sessions are checked against `revoked_at` on every request, so sessions of a replaced identity stop
working at once. Lost races (unique violations, serialization failures) fail closed with no partial
change. Audit logs carry the user id, method, outcome and hashed subjects only.

`GET /api/auth/identities` lists active methods with masked emails for the Profile page.

## What this does not do

- It does not merge two existing populated profiles, or reconcile historical duplicate profiles.
- It does not change the Cognito pool, invite-only enrollment or MFA. A Google-only user can add
  email sign-in only if the pool already lets them sign in with an email credential.
- It does not remove a method without replacing it.

## Tests

- `CognitoLinkingControllerTests`, `CognitoMethodClassificationTests`: the flow and every fail-closed case.
- `IdentityLinkPostgresTests` (real PostgreSQL, set `IDENTITY_LINK_TEST_DATABASE_URL` to a disposable
  database): migration preserves legacy rows, constraints, concurrent claims, rollback, and Down
  refusing to drop data.
