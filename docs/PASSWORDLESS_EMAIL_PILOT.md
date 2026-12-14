# Passwordless email code pilot (Dev only, #737)

**Status: built, off.** Nothing changes until the owner enables it and applies Terraform for Dev.

## What it is

On the RecruiterReply application's Cognito managed-login page, a user enters their email and can
choose **a one-time code sent to that email** instead of their password. They type the code on the
same page. There are no sign-in links in the mail.

This is a first sign-in factor, not a second factor after a password, a sign-up confirmation, or a
change to the Dev gate. Email codes are **not** phishing-resistant MFA.

The code is created, sent, checked and expired by Cognito. RecruiterReply never sees it, so it
cannot reach app logs, analytics or test artifacts. The app receives the same signed tokens as a
password sign-in for the same Cognito user, so the sign-in opens the same profile (#712 method
`email`).

## Why it fits this pool

| Requirement (AWS) | Dev application pool |
| --- | --- |
| Essentials or Plus feature plan | `ESSENTIALS` |
| MFA must not be required ("OTP authentication flows aren't compatible with required MFA") | `mfa_configuration = "OFF"` |
| Managed login v2 | `app-auth-dev.recruiterreply.com`, `managed_login_version = 2` (a precondition enforces it) |
| App client allows `ALLOW_USER_AUTH` | Set on the BFF client only while the pilot is on |

The separate Dev **gate** pool (MFA on) is not touched. Google sign-in and password sign-in stay
available.

Sources: [Authentication flows](https://docs.aws.amazon.com/cognito/latest/developerguide/amazon-cognito-user-pools-authentication-flow-methods.html),
[Manage authentication methods](https://docs.aws.amazon.com/cognito/latest/developerguide/authentication-flows-selection-sdk.html),
[Managed login options](https://docs.aws.amazon.com/cognito/latest/developerguide/authentication-flows-selection-managedlogin.html).

## Turning it on (owner approval required)

1. In `infra/aws/terraform/global/terraform.tfvars` set
   `application_passwordless_email_otp_environments = ["dev"]`. Only `dev` is accepted.
2. Plan and review. Expected changes, and nothing else:
   - `module.application_identity["dev"].aws_cognito_user_pool.application`: `sign_in_policy` with `PASSWORD` and `EMAIL_OTP`.
   - `module.cognito_bff["dev"].aws_cognito_user_pool_client.bff`: `explicit_auth_flows` set to
     `ALLOW_USER_AUTH`, `ALLOW_USER_SRP_AUTH`, `ALLOW_REFRESH_TOKEN_AUTH`. Check the plan's
     current value first. Any flow it drops, such as `ALLOW_CUSTOM_AUTH`, must be unused.
3. Apply through the owner-gated Dev process. The read-only Dev app-pool plan workflow only
   accepts its own allowlisted fields, so it will reject this plan by design.

## Turning it off

Set the variable back to `[]` and apply. The sign-in policy returns to password only. Password and
Google sign-in are unaffected throughout. Sessions already issued stay valid until they expire.

## Dev acceptance run (record results here)

Use the dedicated Dev test identities only. Record the release SHA and outcomes only, never codes,
mail content, cookies or callback parameters.

| Check | Expected | Result |
| --- | --- | --- |
| New Dev test user signs in with an email code | Lands on dashboard, new profile | not run |
| Returning user signs in with an email code | Same profile ID as their password sign-in | not run |
| Wrong code | Rejected on the Cognito page | not run |
| Expired code | Rejected | not run |
| Reused code | Rejected | not run |
| Repeated wrong codes | Cognito throttles or locks the attempt | not run |
| Resend | Throttled by Cognito | not run |
| Mail not delivered | User can choose password or Google instead | not run |
| Google and password sign-in | Still work | not run |
| Mail | Selectable digits and plain instructions | not run |
