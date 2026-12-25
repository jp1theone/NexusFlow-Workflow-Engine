# Architecture overview

## Product and MVP

NexusFlow is a B2B iPaaS for connecting tenant business systems with configurable workflows. The MVP provides a visual workflow definition, validation, publication/versioning, event and manual triggers, and durable execution with retries, delays, and execution history. NexusFlow owns its workflow runtime and scheduler; no third-party workflow engine is the execution authority.

## Runtime shape

The API and Worker are separate .NET processes in a modular solution. Domain owns workflow and run concepts; Validator checks graph structure and limits; ExecutionCore applies node and run semantics; Scheduler claims due work; API handles authenticated commands and queries; Worker drives background execution. PostgreSQL is the durable source of truth. Its initial use as the queue is subject to the Sprint 2 evidence in ADR-WF-001.

## Tenant data access

The API validates Entra access tokens. A private API request selects the active tenant using `X-Tenant-Id`; the server requires an Active membership for the authenticated `sub` before it passes a tenant context to application code. Tenant data access occurs in a short PostgreSQL transaction with `SET LOCAL ROLE` and transaction-local `app.tenant_id`; Row-Level Security is forced on tenant-owned tables. The API and Worker use separate restricted database roles. The local development identity header is available only when `Authentication:Development:AllowHeaderIdentity=true` in the Development environment.

## Graph activation and skipped propagation

A node becomes Ready only after all incoming dependencies have a terminal outcome and its activation rule is satisfied. A root trigger is Ready when its trigger event is accepted. A regular node is Ready when every required incoming edge has delivered a value. A Condition activates only the selected outgoing branch; edges on other branches propagate Skipped. A downstream node whose required inputs are all Skipped becomes Skipped, recursively. A Merge evaluates only after every declared input is terminal; if every input is Skipped, the Merge is Skipped. A Merge with at least one active input follows its configured policy and does not wait for values from skipped branches.

## HTTP retry and ambiguous outcomes

Classify transport failure by whether request bytes could have reached the remote server. A failure proven to occur before sending is safe to retry. A timeout or 5xx after sending has an ambiguous outcome: retry only if the operation is idempotent; otherwise mark the step Unknown and require explicit resolution. `isIdempotent` is determined from the HTTP method: GET, HEAD, OPTIONS, PUT, and DELETE are treated as idempotent; POST and PATCH are not unless an explicit downstream idempotency key/contract is configured. A 5xx alone does not prove the side effect did not occur.

## Run and step states

Run states: `Queued`, `Running`, `Waiting` (no runnable work until a due time or external resolution), `Succeeded`, `Failed`, `Canceled`, and `Unknown`. Step states include `Pending`, `Ready`, `Running`, `WaitingRetry`, `Succeeded`, `Failed`, `Skipped`, and `Unknown`. A worker may claim due runs/steps only when `run_at <= now` and the item is claimable; the claim and lease are persisted atomically. A delayed step is not runnable before its `run_at`.

An Unknown step in a completed run remains Unknown until a resolution command. `resolve` records an audited operator decision and outcome; if resolved as succeeded, graph propagation resumes; if resolved as failed, normal failure handling resumes. `retry` explicitly reopens the run, retries the Unknown step, and recalculates the run timeout from the original run deadline unless an audited operator override supplies a new deadline. These commands must be idempotent and concurrency-safe.

## Tenant and versions

The client may identify the active tenant context. The server accepts it only after verifying the authenticated principal's active membership and role for that tenant; tenant identifiers in requests never grant access on their own. A workflow has at most one Published version. Publishing a new version archives the previous one. A webhook is bound to an explicit published version at creation/configuration time; updates must be explicit and audited, so an in-flight request cannot silently switch versions.

## Shared frontend dependency

The frontend can build against `contracts/openapi.yaml` and `contracts/workflow.schema.json`. This is a contract dependency for the Junior's UI/API client tasks. Keep both contracts versioned and review breaking changes with both owners.
