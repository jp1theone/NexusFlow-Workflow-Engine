# ADR-WF-003: Authentication and tenant identity

- Status: Accepted
- Decision date: 2026-12-13

## Context

NexusFlow is a multi-tenant B2B service. A user may be a member of more than one tenant, so the active tenant must be expressible without treating client input as authorization.

## Decision

Production API authentication uses Microsoft Entra ID access tokens validated by the API as bearer tokens. The SPA performs the interactive OIDC sign-in and sends the API access token; the API does not collect user passwords. Authority and audience are configuration values and are required outside Development. A request may identify the active tenant in `X-Tenant-Id`, but the server verifies that the authenticated `sub` has an active membership and the required role in that tenant before accessing tenant-scoped data. All tenant-owned reads and writes are scoped by the verified tenant context. Local development may use a clearly separated development identity scheme; it must not be enabled in production.

## Consequences

- Tenant context is selected by the client and authorized by the server.
- Tenant membership and role checks are required at every API boundary.
- Tenant identifiers alone are never credentials.
- Production secrets and signing material are managed outside source control.
- The development header identity scheme is registered only in Development and only when explicitly enabled.
- Authentication integration and tenant administration are implemented in their planned sprint; this ADR does not claim those features are already shipped.
