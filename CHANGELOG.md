# Changelog

User-facing changes to RecruiterReply are recorded here. Published versions correspond to verified Production deployments. See the [release process](docs/RELEASE_PROMOTION.md#changelog-and-public-versions).

No public version has been published yet.

## Unreleased

- Fixed missing Stripe processing fees in the owner revenue report for newly processed invoices.

- Fixed delayed subscription updates that could restore an old plan or show a payment as overdue after recovery.
- Fixed a billing issue where a delayed Checkout notification could switch an upgraded account back to its previous plan.
- The footer shows the deployed version so you can include it in support requests.
- RecruiterReply-branded colors, logos and light/dark backgrounds now apply to the Dev Cognito hosted sign-in and password-reset pages.
- You can now sign in to the same account with both email and Google. Add or replace a sign-in method from Profile; you sign in with it and confirm before it is linked, and replacing Google keeps email sign-in working.
- Login now explains when Google or hosted sign-in could not be completed, including how to link Google to an existing account.
- Sign-in: cancelling Google sign-in on the legacy sign-in path now returns to the login page with a message instead of an error page.
- Fixed late or repeated billing notices that could restore an ended plan or end a current one.
