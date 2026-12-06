# Security Policy

## Supported versions

RecruiterReply is a hosted service. Security fixes are applied to the current production release at [recruiterreply.com](https://recruiterreply.com/) and maintained on this repository’s `main` branch. Older releases, archived commits, and forks do not receive separate security backports. Please report an issue in an older version if you believe it also affects the current service or code.

## Report a vulnerability privately

Email [robert.dannelly@dannellysolutions.com](mailto:robert.dannelly@dannellysolutions.com) with the subject **RecruiterReply security report**. If you see **Report a vulnerability** on the repository’s [Security Advisories page](https://github.com/moojjoo/recruiterreply/security/advisories), you may use that private form instead.

Please include:

- The affected page, endpoint, component, or commit, and when you observed the issue.
- What happened, what you expected, and the potential impact.
- Enough detail to reproduce it safely, with screenshots or logs redacted.
- A way to contact you privately for follow-up.

Do not post vulnerability details in public issues, pull requests, or discussions. Do not send passwords, one-time codes, tokens, payment details, or other people’s data. You do not need to access real customer data to demonstrate impact.

## What to expect

We aim to acknowledge reports within **five business days**. We’ll review the report, ask for more information if needed, and share meaningful updates as we investigate. If confirmed, we’ll prioritize the fix based on impact and coordinate disclosure with you. If the report is a duplicate, out of scope, or not reproducible, we’ll explain what we can and let you know if additional evidence would help. The acknowledgment target is not a guaranteed fix date.

Please keep the details private while we investigate. If you have a disclosure deadline, include it in your initial report so we can coordinate.

## Scope and testing boundaries

Reports concerning the RecruiterReply application, its API, this repository, or deployment configuration are welcome. Relevant issues include unauthorized access to accounts or data, weaknesses in sign-in or account linking, disclosure of secrets, billing integrity issues, and vulnerabilities affecting the release process.

Use systems and accounts you own or have explicit permission to test. Do not access other users’ data, disrupt the service, or attempt to bypass restricted environment access. Report issues in third-party services to their maintainers; also let us know privately if you believe RecruiterReply is affected.
