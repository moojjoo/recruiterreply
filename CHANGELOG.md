# Changelog

User-facing changes to RecruiterReply are recorded here. Published versions correspond to verified Production deployments. See the [release process](docs/RELEASE_PROMOTION.md#changelog-and-public-versions).

No public version has been published yet.

## Unreleased

- You can now sign in to the same account with both email and Google. Add or replace a sign-in method from Profile; you sign in with it and confirm before it is linked, and replacing Google keeps email sign-in working.
- Added an owner-only revenue report with recurring revenue, paid subscriptions, trials, refunds, failed-payment recovery and AI cost by plan, reconciled from Stripe.
- Login now explains when Google or hosted sign-in could not be completed, including how to link Google to an existing account.
- Sign-in: cancelling Google sign-in on the legacy sign-in path now returns to the login page with a message instead of an error page.
- Fixed late or repeated billing notices that could restore an ended plan or end a current one.
