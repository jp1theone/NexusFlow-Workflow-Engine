# ADR-WF-004: Tenant isolation in PostgreSQL

- **Status:** Accepted for the Sprint 3 schema
- **Date:** 2026-12-24

## Context

Every tenant-owned row must be isolated even when a query forgets an explicit tenant predicate. API requests may select an active tenant, but only an authenticated active membership authorizes that selection. Connections are pooled, so session-level tenant state can leak between requests.

## Decision

- Tenant-owned tables carry `tenant_id`; composite keys and foreign keys begin with `tenant_id`.
- PostgreSQL Row-Level Security is enabled and forced on tenant-owned tables. Policies compare `tenant_id` with `current_setting('app.tenant_id', true)`.
- Each tenant data operation starts a short transaction, applies `SET LOCAL ROLE nexusflow_app`, sets `app.tenant_id` with transaction-local `set_config`, and performs the data query before commit.
- The API resolves `X-Tenant-Id` only after validating the bearer token and an Active `TenantMemberships` row for the token subject. Missing membership returns 403.
- The Worker uses a separate restricted database role and applies tenant context in each transaction.
- Local header identity is available only in Development when explicitly enabled. It is never registered in other environments.

## Consequences

- A pooled connection returns to the pool without a tenant setting because `set_config(..., true)` and `SET LOCAL ROLE` are transaction scoped.
- Deployment must grant the API login membership in `nexusflow_app` and the Worker login membership in `nexusflow_worker`; neither login should own tenant tables or bypass RLS.
- Tenant creation and membership provisioning are administrative operations and must use a controlled provisioning path; a client-supplied tenant ID is never sufficient authorization.
- Sprint 3 integration tests exercise two tenants over pooled connections and assert that an unset tenant context sees no tenant rows.
