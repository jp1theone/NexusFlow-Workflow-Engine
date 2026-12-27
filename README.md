# NexusFlow Workflow Engine

NexusFlow is an iPaaS B2B product whose MVP lets a tenant define, validate, publish, and execute versioned workflows that connect business systems. The execution engine is built in-house from the ground up; PostgreSQL is the source of truth, and its use as the scheduling queue remains subject to ADR-WF-001's technical spike.

## Repository structure

- `src/NexusFlow.Domain`: workflow and execution domain types.
- `src/NexusFlow.Validator`: workflow graph validation.
- `src/NexusFlow.ExecutionCore`: execution semantics and orchestration.
- `src/NexusFlow.Scheduler`: scheduling abstractions and due-work claiming.
- `src/NexusFlow.Worker`: background execution process.
- `src/NexusFlow.Api`: HTTP API.
- `src/NexusFlow.AppHost`: local distributed app (API, worker, PostgreSQL, Azurite).
- `contracts/` and `samples/`: shared workflow contract and examples.
- `docs/adr/`: architecture decisions.

## Local development

Prerequisites: .NET 10 SDK and Docker Desktop. Start the local stack with `dotnet run --project src/NexusFlow.AppHost`. PostgreSQL and Blob Storage run locally through containers/emulators.

### Workflow editor prototype

The Sprint 1 Vue 3 prototype lives in `frontend/`. It uses the shared workflow JSON Schema for the starter node palette and validates exported canvas JSON against that contract.

Prerequisites: Node.js 22.12 or later, pnpm 11, and the .NET SDK selected by `global.json` for Kiota client generation.

```powershell
pnpm --dir frontend install
pnpm --dir frontend dev
pnpm --dir frontend lint
pnpm --dir frontend test
pnpm --dir frontend build
dotnet tool restore
pnpm --dir frontend generate:api
```

The generated TypeScript API client is written under `frontend/src/api/generated/` from `contracts/openapi.yaml`.
The generated directory is ignored and excluded from the editor's type-check until the UI starts using the API client; the Sprint 1 editor currently works against the shared workflow schema.

### Sprint 2 recovery and tenant-load harness

The harness in `tools/NexusFlow.SprintHarness/` exercises the isolated Sprint 2 engine spike against a dedicated PostgreSQL database. It queues 25 linear workflows for one tenant and 10 for another, then kills a child process while its HTTP adapter is in flight. PUT recovery must reuse its idempotency key and advance its fencing token; ambiguous POST recovery must become `Unknown`.

Use a disposable database because each run leaves its execution history in the spike tables:

```powershell
$env:NEXUSFLOW_POSTGRES_CONNECTION_STRING = "Host=localhost;Port=5432;Database=nexusflow_harness;Username=postgres;Password=postgres"
dotnet run --project tools/NexusFlow.SprintHarness -- run
```

The harness uses a blocking fake HTTP adapter and does not send network requests. It does not validate a real network partition or production worker behavior; the spike remains isolated from the production runtime.
The CI build runs this harness against its dedicated PostgreSQL service after the engine spike tests.

The API contract and workflow JSON Schema are shared with the frontend work. See [architecture overview](docs/architecture/overview.md), [workflow schema](contracts/workflow.schema.json), and [ADR-WF-003](docs/adr/ADR-WF-003-identity.md).

### Sprint 3 tenant foundation

`src/NexusFlow.Persistence/` contains the first versioned PostgreSQL migration, domain persistence records, tenant-scoped transaction helper, and active membership lookup. The migration creates tenant, membership, PlanLimits, workflow/version, execution/step, and idempotency tables with composite tenant keys and forced RLS. In local Aspire development the API applies the migration on startup.

Production requires an Entra authority and API audience (`Authentication__Authority`, `Authentication__Audience`) plus `ConnectionStrings__nexusflow`. Apply database migrations through the deployment migration step before starting API/Worker. The database login for the API must be a member of `nexusflow_app`, and the Worker login must be a member of `nexusflow_worker`; neither login should own the tables. Configure the client to send `X-Tenant-Id` after the API verifies the bearer token's `sub` against an active membership.

For isolated local API work only, set `Authentication__Development__AllowHeaderIdentity=true` in the Development environment and send `X-Development-Subject`. This scheme is not registered outside Development. It is not an Entra login substitute.

PostgreSQL integration tests require `NEXUSFLOW_POSTGRES_CONNECTION_STRING`; CI runs them against its PostgreSQL service. See [ADR-WF-004](docs/adr/ADR-WF-004-tenant-isolation.md) and [ADR-WF-009](docs/adr/ADR-WF-009-retention.md).

### Sprint 3 workflow drafts and sign in

The editor lists active memberships, selects a tenant, and lists or opens drafts. Builders, Admins and Owners can create and save drafts. Updates send the returned ETag in `If-Match`; a 412 response requires reloading the draft before saving. Drafts may contain incomplete graphs.

For Entra, register the frontend as a SPA with its origin plus `/` as redirect URI, and configure the API's exposed delegated scope. Set these variables in `frontend/.env.local`:

```dotenv
VITE_ENTRA_CLIENT_ID=<spa-application-id>
VITE_ENTRA_TENANT_ID=<directory-id>
VITE_ENTRA_API_SCOPE=api://<api-application-id>/<scope>
```

Configure the API's `Authentication__Authority` and `Authentication__Audience` for the same API registration. The browser uses authorization code with PKCE and sends the access token to the API. Sign in again when the token expires.

For local development, set `VITE_AUTH_MODE=development` in `frontend/.env.local` and enable `Authentication__Development__AllowHeaderIdentity=true` on the API in Development. Seed a tenant and an active membership using a privileged local database connection after migrations; use the same subject entered in the editor:

```sql
INSERT INTO tenants (tenant_id, display_name)
VALUES ('11111111-1111-4111-8111-111111111111', 'Tenant local');
INSERT INTO tenant_memberships (tenant_id, subject_id, role, status)
VALUES ('11111111-1111-4111-8111-111111111111', 'local-builder', 'Builder', 'Active');
```

Run `pnpm --dir frontend dev`. The Vite proxy defaults to `http://localhost:5048`; set `NEXUSFLOW_API_URL` to the API address if it differs. In production serve the frontend and API under the same origin or configure an appropriate reverse proxy. Development identity is available only in Development.

## Status

Initial foundation. Queue technology, deployment infrastructure, and production identity integration are documented decisions or pending validation; they are not represented as completed features.
