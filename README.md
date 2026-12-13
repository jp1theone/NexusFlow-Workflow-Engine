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

The API contract and workflow JSON Schema are shared with the frontend work. See [architecture overview](docs/architecture/overview.md), [workflow schema](contracts/workflow.schema.json), and [ADR-WF-003](docs/adr/ADR-WF-003-identity.md).

## Status

Initial foundation. Queue technology, deployment infrastructure, and production identity integration are documented decisions or pending validation; they are not represented as completed features.
