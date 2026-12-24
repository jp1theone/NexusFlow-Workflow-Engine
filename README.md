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

## Status

Initial foundation. Queue technology, deployment infrastructure, and production identity integration are documented decisions or pending validation; they are not represented as completed features.
