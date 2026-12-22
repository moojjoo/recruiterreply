# RecruiterReply PostgreSQL schema
Source-derived view of current main, checked 2026-12-21 (Eastern). Not a live database introspection.
19 EF-mapped application tables and 20 declared foreign-key relationships. The two migration-only billing and AI usage tables below are outside the EF snapshot. Selected columns only.

```mermaid
erDiagram
    users ||..o{ user_identities : user_id
    users ||..o{ password_recoveries : user_id
    users ||--o{ organization_members : user_id
    organizations ||--o{ organization_members : organization_id
    users ||..o| career_profiles : user_id
    users ||..o| career_agent_profiles : user_id
    users ||..o| gmail_connections : user_id
    users ||..o{ usage_records : user_id
    users ||..o{ messages : user_id
    users ||..o{ message_analyses : user_id
    users ||..o{ generated_replies : user_id
    messages ||..o{ message_analyses : message_id
    message_analyses ||..o{ generated_replies : analysis_id
    users ||..o{ opportunities : user_id
    users ||..o{ offer_comparisons : user_id
    offer_comparisons ||..o{ comparison_items : comparison_id
    users ||..o{ support_tickets : user_id
    users ||..o{ recruiter_threads : user_id
    users ||..o{ recruiter_emails : user_id
    recruiter_threads |o..o{ recruiter_emails : thread_id_optional

    users {
        uuid id PK
        string email UK
        string auth_provider
        string provider_user_id
        uuid personal_organization_id "nullable; no FK declared"
        string stripe_customer_id UK
        string stripe_subscription_id
        string subscription_tier
        string subscription_status
    }
    user_identities {
        uuid id PK
        uuid user_id FK
        string provider "unique with subject"
        string subject
        string email
        string method "nullable"
        timestamptz revoked_at "nullable"
    }
    organization_members {
        uuid organization_id PK,FK
        uuid user_id PK,FK
        string role
        string status
    }
    career_agent_profiles {
        uuid id PK
        uuid user_id FK,UK
        int consent_version
        string contact_email
        string contact_phone
        jsonb employment
        jsonb qualifications
    }
    support_tickets {
        uuid id PK
        uuid user_id FK
        string status
        string outcome
        jsonb sources
        timestamptz created_at
        timestamptz expires_at
    }
    consent_audit_events {
        uuid event_id PK
        uuid consent_id "indexed; no FK"
        string action
        boolean analytics_enabled
    }
```

## Evidence
- [EF model](https://github.com/moojjoo/recruiterreply/blob/f8d7c448cbb53ce09c394da42e6d1f32d0ac63da/backend/Data/RecruiterReplyDbContext.cs)
- [Migration snapshot](https://github.com/moojjoo/recruiterreply/blob/f8d7c448cbb53ce09c394da42e6d1f32d0ac63da/backend/Migrations/RecruiterReplyDbContextModelSnapshot.cs)
- Pinned snapshot blob: 5d405440b23ec3866f1c5b0484a8a22666da4213.
- [Identity credential methods migration](https://github.com/moojjoo/recruiterreply/blob/f8d7c448cbb53ce09c394da42e6d1f32d0ac63da/backend/Migrations/20261214193457_AddIdentityCredentialMethods.cs)
- [Support tickets migration](https://github.com/moojjoo/recruiterreply/blob/f8d7c448cbb53ce09c394da42e6d1f32d0ac63da/backend/Migrations/20261215172600_AddSupportTickets.cs)
- [BFF session storage](https://github.com/moojjoo/recruiterreply/blob/f8d7c448cbb53ce09c394da42e6d1f32d0ac63da/backend/Services/BffSessionStore.cs): DynamoDB, not PostgreSQL.

## Reading the diagram
Every modeled FK uses cascade delete. Required parent is exactly one; its children can be zero or more.
A user has at most one career profile, one Career Agent profile and one Gmail connection (unique user_id indexes).
Recruiter email thread_id is optional; an email need not have a recruiter_threads parent.
organization_members joins users and organizations via a composite primary key.
Messages/analyses/replies each also carry their own required user_id FK.
Consent audit is standalone, not linked to users by a database FK.
users.personal_organization_id is stored but no relationship is declared in this model/snapshot.
No FK connects comparison_items to opportunities or recruiter_threads to gmail_connections.

## Key constraints
- users.email unique (ordinary string index, not proof of case-insensitive identity semantics).
- users(auth_provider, provider_user_id) unique; stripe_customer_id unique.
- `user_identities(provider, subject)` remains unique, including revoked rows.
- Active identities with a null `method` are unique on `(user_id, provider)`. Active identities with a non-null `method` are unique on `(user_id, provider, method)`. Both partial indexes exclude rows with a non-null `revoked_at`.
- usage_records(user_id, feature, period_start) unique.
- recruiter_threads(user_id, gmail_thread_id) unique.
- recruiter_emails(user_id, gmail_message_id) unique.
- message_analyses competitiveness_score checked between 1 and 10.
- `support_tickets` indexes cover `(user_id, status)`, `(status, created_at)` and `expires_at`.

## Tables created by SQL migrations outside the EF snapshot

| Table | Selected fields and constraints |
| --- | --- |
| [`stripe_billing_events`](https://github.com/moojjoo/recruiterreply/blob/f8d7c448cbb53ce09c394da42e6d1f32d0ac63da/backend/Migrations/20261214200000_AddStripeBillingEvents.cs) | `stripe_event_id` is the primary key. A partial unique index on `(fact_type, object_id)` applies to paid invoices and refunds. [A later migration](https://github.com/moojjoo/recruiterreply/blob/f8d7c448cbb53ce09c394da42e6d1f32d0ac63da/backend/Migrations/20261215180000_AddStripeBillingFeesAndTax.cs) adds nullable, nonnegative `fee_minor` and `tax_minor` columns; null means unknown, not zero. No declared foreign keys. |
| [`ai_usage_costs`](https://github.com/moojjoo/recruiterreply/blob/f8d7c448cbb53ce09c394da42e6d1f32d0ac63da/backend/Migrations/20261214210000_AddAiUsageCosts.cs) | `id` is the primary key. Records usage and costs by model and feature; nullable `user_id` has no declared foreign key. |

## Scope caveats
This document describes the code model, not a verified deployed database. No live schema metadata or customer rows were read.
No customer rows, credentials or tokens were accessed. EF migration-history metadata table is omitted.
Unmerged experiments are outside the scope of this diagram.
Current subscription fields remain on `users` in the EF model. The migration-only ledger records billing facts separately.


## Maintaining this diagram
Update this file **in the same pull request** whenever entities, EF mappings, migrations, or the migration snapshot change. This is a manual review contract, not an installed automatic generator or CI check.

- [ ] Compare `backend/Data/RecruiterReplyDbContext.cs`, entity types and `backend/Migrations/RecruiterReplyDbContextModelSnapshot.cs` after generating migrations normally.
- [ ] Enumerate every `ToTable` and `HasForeignKey` in the snapshot. Reconcile the table/relationship counts, names and endpoints.
- [ ] Recheck nullable foreign keys, composite primary keys and unique indexes; do not infer a relationship from an `*_id` column alone.
- [ ] Use Mermaid `--` only for identifying relationships (FK belongs to child PK); use `..` otherwise. Recheck cardinality separately.
- [ ] Update selected key fields, important constraints, immutable source links, reviewed date and snapshot blob fingerprint. A blob ID identifies file contents, not a release or deployment.
- [ ] Review migrations containing raw SQL for schema objects outside the EF model. Explicitly document any additional scope or exclusions.
- [ ] Preview this Mermaid block in GitHub and independently compare it with the changed model/snapshot before approving the PR.
- [ ] Keep experimental/unmerged models out of the current diagram. Do not label it live unless read-only catalog metadata was actually checked for a named environment/release.
- [ ] Record the diagram update or a reasoned “no diagram change” in every schema-changing PR.

Current manual verification: the table/FK inventory and nullable/unique constraints were compared with both model and snapshot, with the migration-only tables checked against their SQL definitions. No live DB test or automatic drift check is claimed. The historical [DATABASE_SCHEMA.md](DATABASE_SCHEMA.md) contains earlier design SQL and is not the current EF-model inventory.
