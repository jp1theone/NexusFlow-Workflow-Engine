# ADR-WF-003: Authentication and tenant identity

- Status: Accepted
- Decision date: 2026-12-13

## Context

NexusFlow is a multi-tenant B2B service. A user may be a member of more than one tenant, so the active tenant must be expressible without treating client input as authorization.

## Decision

Production API authentication uses Microsoft Entra ID access tokens validated by the API. A request may identify the active tenant, but the server verifies that the authenticated subject has an active membership and the required role in that tenant before accessing tenant-scoped data. All tenant-owned reads and writes are scoped by the verified tenant context. Local development may use a clearly separated development identity scheme; it must not be enabled in production.

## Consequences

- Tenant context is selected by the client and authorized by the server.
- Tenant membership and role checks are required at every API boundary.
- Tenant identifiers alone are never credentials.
- Production secrets and signing material are managed outside source control.
- Authentication integration and tenant administration are implemented in their planned sprint; this ADR does not claim those features are already shipped.
