# ADR-WF-013: Versioned node contract and registry

- Status: Accepted for the Sprint 4 MVP contract
- Date: 2026-12-11
- Decision owners: Senior backend owner

## Context

The graph validator and visual editor need one authoritative description of every supported node. The same configuration schema must drive server validation and editor forms, while the execution engine needs explicit ports, timeouts, retry defaults, side-effect information, and HTTP idempotency behavior.

## Decision

The API owns a code-defined `INodeRegistry`. Each descriptor exposes `nodeType`, `nodeVersion`, `displayName`, `category`, a JSON Schema 2020-12 `configSchema`, input and output ports, default timeout and retry policy, idempotency metadata, `hasSideEffects`, and validation rules. The current built-in node version is `1.0` for all nine MVP types.

`GET /api/v1/node-types` returns the complete catalog. It requires an authenticated user but no active tenant because it contains global product metadata and reads no tenant data. The endpoint remains under the private API and does not allow anonymous access.

The workflow `version` property is optional for backwards compatibility with existing drafts. When omitted, consumers resolve it to `1.0`; a supplied version must match an available descriptor. New clients should write the explicit version. Published workflow snapshots retain the node version they were authored against.

Condition exposes `true` and `false` outputs. Executable nodes that support `ErrorPolicy.Continue` expose `onError`. HTTP idempotency is determined from the effective method: GET, HEAD, OPTIONS, TRACE, PUT, and DELETE are idempotent by HTTP semantics; POST and PATCH are not unless the destination guarantees a stable idempotency key or natural key. An ambiguous result after sending a non-idempotent request is `Unknown` and must not be retried automatically.

Descriptor defaults use the product contract: three maximum attempts with exponential backoff and jitter, honoring `Retry-After` where supported; HTTP timeout defaults to 30 seconds and is capped at five minutes; Delay is capped at 24 hours; ForEach allows at most 1000 items and concurrency 20. Product capacity values are provisional where the v0.6 document marks them provisional.

The schemas describe configuration shape only. Graph-wide rules such as reachability, port compatibility, the 5000 expanded-step limit, and branch activation remain Graph Validator responsibilities. ForEach `bodyNodeCount` is calculated from its body subgraph; it is not a field supplied by a client. Secrets are represented by connection references and never appear in node configuration schemas.

## Consequences

- The Junior validator and editor can consume a stable descriptor instead of maintaining duplicate node metadata.
- Schema changes that alter configuration compatibility require a new `nodeVersion`; existing published snapshots keep their original version.
- Adding an executable node requires a descriptor, schema, ports, and validation rules before it is exposed by the API.
- The Sprint 4 registry describes metadata and does not itself execute nodes or validate JSON Schema instances; those remain separate modules.

## Alternatives considered

- Duplicating node metadata in the API and frontend was rejected because the copies would drift.
- Making every schema permissive was rejected because it would make the public contract unable to catch misspelled or unsupported configuration fields.
- Requiring `version` immediately was rejected because existing workflow drafts and samples omit it.
