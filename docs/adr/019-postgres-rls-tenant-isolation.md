---
title: "ADR 019: Postgres RLS as the second barrier for tenant row isolation"
type: architecture
area: data
owner: Kiến trúc nền tảng His.Hope
status: draft
classification: internal
last_reviewed: 2026-12-02
review_cycle: 6m
---

# ADR 019: Postgres RLS as the second barrier for tenant row isolation

## Status

**Proposed**, 2026-12-02. Needs review and approval by someone other than the author (documentation standard). It
supersedes [ADR 009](009-row-level-security-views.md), which used views because CockroachDB had no `CREATE POLICY`.
Production now runs PostgreSQL 16 on Patroni, and those views were never wired to the current services.

## Context

The platform will serve external customers, not only internal entities.
- [ADR 017](017-customer-tenant-type.md) defines the customer tenant and tenant sovereignty.
- [ADR 018](018-tenant-placement-tier.md) keeps the **shared database** (rows isolated by `tenant_key`) as the
  default and makes a **dedicated database** opt-in.

This ADR decides how rows are isolated **inside a shared database**.

Current state (survey 2026-12-02):

| Service | Tenant resolution | Row isolation today |
|---|---|---|
| ManufacturingService | Resolved per request from the token claim `tenant_id`, optionally `X-HisHope-Tenant` (operator with membership); `RequireTenantContext()`; placement routing to a dedicated DB through `HisHopeTenantPlacementDbContextFactory` | `TenantKey` NOT NULL on about 45 business tables; filtering is **hand-written** (`Where TenantKey == …`, about 59 hand-written stamps); no `HasQueryFilter`, no RLS |
| IdentityService | The token's `tenant_id` comes from `tenant_membership` claims (conglomerate clients are bound to one fixed tenant); admin APIs resolve the scope per request (`IamTenantScopeResolver`) | ASP.NET Identity tables have no tenant column; filtering is a manual join on membership claims; one shared DB |
| Commerce, Content | Same as Manufacturing (tenant scope + placement factory) | Hand-written |

Notable gaps:
- Overloads take `string? tenantKey` and drop the filter when it is `null` (`ManufacturingPersistence.GetLotsAsync`, …).
- `WhereTenantMembership`/`WhereTenantActor` return **everything** for an empty tenant set.
- Child tables have no `tenant_key` (transformation_inputs, purchase_order_lines, …).
- Background jobs and consumers process all tenants, or trust the `tenantKey` in the message.
- Some lookups fetch by Id first and check the tenant afterwards, which leaks that the row exists.

With one barrier (application code), one forgotten `Where` exposes another customer's data. That is not acceptable
for external customers, especially in healthcare (Decree 13/2023/ND-CP).

## Decision

### 1. Tenancy model: keep ADR 017/018 and add a second barrier

- Default: shared DB plus `tenant_key`.
- Large or regulated customers, or those with data-residency requirements: a dedicated DB (ADR 018), with the
  same code and only a different connection string.
- Every tenant-scoped table in a **shared** DB must have Postgres **RLS** before the first external customer goes
  live on the shared tier. RLS is the second barrier and does not replace the application filters.
- A dedicated DB also keeps RLS: the same migration and the same policy. The tenant there is fixed, so RLS costs
  almost nothing, and data that is moved between tiers stays isolated.

### 2. Data schema

- `tenant_key text NOT NULL` on **every** tenant-scoped table, **child tables included** (denormalized from the
  parent). Policies must not use subqueries into the parent table: they are slow and easy to get wrong.
- Indexes and unique constraints start with `tenant_key`.
- **Global tables** (no `tenant_key`, no RLS) are declared explicitly in one list per service. Examples:
  - Manufacturing: `uoms`, `uom_conversions`, `outbox_messages`, `event_receipts`.
  - Identity: users, roles, `openiddict_*`, permissions, settings.

  A table missing from that list and lacking `tenant_key` fails CI.

### 3. Policy (fail closed)

```sql
ALTER TABLE manufacturing_lots ENABLE ROW LEVEL SECURITY;
ALTER TABLE manufacturing_lots FORCE ROW LEVEL SECURITY;      -- also applies to the table owner
CREATE POLICY tenant_isolation ON manufacturing_lots
  USING      (tenant_key = NULLIF(current_setting('app.tenant_key', true), ''))
  WITH CHECK (tenant_key = NULLIF(current_setting('app.tenant_key', true), ''));
```

- When `app.tenant_key` is unset, `current_setting(..., true)` returns NULL and the policy returns **0 rows**;
  writes are refused. `NULLIF` maps the interceptor's empty "no tenant" value to NULL as well, so a row with an
  empty `tenant_key` cannot be written either.
- Policies are created by an EF migration. A shared helper (`His.Hope.Persistence`) emits the policy for every
  table marked as tenant-scoped, so it is never written by hand.

### 4. Setting the tenant per connection

- An EF Core `DbConnectionInterceptor` runs `SELECT set_config('app.tenant_key', $1, false)` in `ConnectionOpened`.
  The value comes from `IHisHopeTenantContext` / `HisHopeTenantScope.Current`.
- With no tenant it sets an empty string, which fails closed.
- Npgsql keeps its default `No Reset On Close=false`, so `DISCARD ALL` clears the value when the connection returns
  to the pool. A startup self-check refuses to run if the connection string disables the reset.
- The value is set at session level when the connection opens (before any transaction starts) and is rewritten on
  every open, so `SET LOCAL` is not needed.

### 5. Database roles

| Role | RLS | Used by |
|---|---|---|
| Service runtime (Vault dynamic user, ZT 2.7) | **Subject to RLS**: not the table owner, `NOBYPASSRLS` | Every request and every per-tenant job |
| Table owner (migrations) | **Subject to RLS** (FORCE applies to the owner) | Schema migrations run as the same owner role as the runtime; there is no `BYPASSRLS` migrator, because `BYPASSRLS` on the owner would disable RLS for the runtime too. A cross-tenant data migration lifts FORCE on its tables for the migration transaction only (`WithTenantRlsSuspended`) |
| `<db>_cross_tenant` (NOLOGIN group, a separate Vault role) | Its own policy `TO <db>_cross_tenant USING (true)`, **read** only | Fan-out jobs, HQ analytics, audit-read pairs (ADR 017 §3); every lease is audited |
| `<db>_reader` / `<db>_writer` (humans, Database Access) | Subject to RLS | Section 7 below |

Cross-tenant work is never done by setting a special `app.tenant_key` value, because any role can set a GUC. It
always runs under a separate role.

### 6. Background jobs and messages

- Jobs loop over tenants and set `app.tenant_key` for each one; no transaction spans more than one tenant.
- A consumer takes the tenant from the message **envelope**, which the producer signs or stamps, and not from the
  business payload. Without a tenant it rejects the message to the DLQ.

### 7. Human access (Database Access, openship)

- A grant on a shared-tier DB may carry a `tenant_key`. The gateway runs
  `set_config('app.tenant_key', …, false)` when the session opens and refuses `set_config`/`SET` for
  `app.tenant_key` in user statements; the guard already blocks `SET`.
- Cross-tenant access requires break-glass with four-eyes approval.
- Secret columns are closed by column privileges (db-access-design.md §19, applied 2026-12-02). RLS filters
  **rows**, not **columns**, so the two complement each other.

### 8. IdentityService

- The core Identity tables are **global**: one user can belong to several tenants through `tenant_membership`.
  No RLS on them.
- Isolation for Identity stays in the application (`IamTenantScopeResolver`), with these required fixes:
  - an empty tenant set → **deny** (`WhereTenantMembership`, `WhereTenantActor`, `GetUsersQuery`);
  - a token's `tenant_id` is chosen deterministically, not as the first claim;
  - a user created by a tenant admin gets that tenant's membership.
- A customer that needs a fully separate identity namespace (its own email/username space) gets a dedicated tier or
  a separate Identity realm. That is a separate ADR.

### 9. Verification

- An integration test per tenant-scoped table: tenant A cannot read, update or delete tenant B's rows, and writing a
  row with another tenant's `tenant_key` is refused.
- A CI check reads the migrations or the catalog: every table with `tenant_key` has RLS enabled and forced plus the
  `tenant_isolation` policy; every other table is on the global list.
- The Database Access Advisor gets the rule `tenant_table_without_rls`, which flags a table that has `tenant_key`
  but lacks RLS, FORCE or a policy. It does not suggest a one-click `ENABLE ROW LEVEL SECURITY`.

## Rollout plan

| Phase | Work | Done when |
|---|---|---|
| P0 (now) | Fix the fail-open filters (nullable overloads, empty set), add `tenant_key` to child tables, global list, Advisor rule, CI check (report-only) | Tests pass; CI report lists the gaps |
| P1 | Interceptor + migration helper; RLS for Manufacturing in staging behind a flag `TenantRls:Enabled`; `<db>_cross_tenant` role for fan-out jobs | Leak tests pass; p95 latency rises less than 5% |
| P2 | Manufacturing production; CI check set to blocking | Before the first external customer on the shared tier |
| P3 | Commerce, Content; Identity fixes (section 8); tenant-scoped Database Access grants (section 7) | Same criteria |
| P4 | External-customer readiness: onboarding/offboarding runbook ([customer-tenant-onboarding](../operations/customer-tenant-onboarding.vi.md)), shared→dedicated move runbook ([tenant-move-shared-to-dedicated](../runbooks/tenant-move-shared-to-dedicated.vi.md)), tenant-isolation pentest ([plan](../security/tenant-isolation-pentest-plan.vi.md)), Decree 13 DPIA per customer (openship compliance) | Pentest report with no open high finding; first customer onboarded through the checklist with evidence |

## Consequences

**Positive**
- A missing `Where` in code no longer leaks another tenant's data; the DB returns 0 rows.
- Customers get a clear answer on data isolation, and the dedicated tier remains for those who need it.
- Human access can be scoped per tenant.

**Negative / costs**
- Every connection needs one extra `set_config` (sub-millisecond); each policy adds one predicate, which an index
  starting with `tenant_key` absorbs.
- Migrations and cross-tenant jobs need separate roles, so operations get more complex.
- Child tables need an extra column and data backfill.
- Debugging needs `app.tenant_key` set correctly; with the wrong value you see "no data" instead of an error.

## Alternatives considered

| Alternative | Reason rejected |
|---|---|
| Keep application filters only (status quo) | Single barrier; the survey already found fail-open paths |
| EF Core `HasQueryFilter` only | Still in the application; `IgnoreQueryFilters`, raw SQL and other tools (console, BI) bypass it. Allowed as an extra layer, not a replacement for RLS |
| Schema per tenant | Migrations multiply with the tenant count; pooling gets worse; no stronger than RLS for the same operating cost |
| Database per tenant for everyone | Too expensive for small customers; kept as the opt-in tier (ADR 018) |
| RLS views (ADR 009) | Built for CockroachDB; native Postgres RLS is simpler and covers writes (`WITH CHECK`) |

## References

- [ADR 017: customer tenant](017-customer-tenant-type.md), [ADR 018: placement tier](018-tenant-placement-tier.md)
- `src/Shared/AspNetCore/His.Hope.AspNetCore/Tenancy/*`, `src/Shared/Persistence/His.Hope.Persistence/Tenancy/*`
- openship `docs/security/db-access-design.md` §19 (column privileges for humans)
- PostgreSQL 16: Row Security Policies, `set_config`, `FORCE ROW LEVEL SECURITY`
