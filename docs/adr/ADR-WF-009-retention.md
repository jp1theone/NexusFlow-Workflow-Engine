# ADR-WF-009: Tenant limits and retention baseline

- **Status:** Accepted for the Sprint 3 data model; retention execution and partitioning remain scheduled for Sprint 14
- **Date:** 2026-12-24

## Context

The v0.6 assigns retention and storage limits to a tenant's configuration (`PlanLimits`) and calls for technical logs to be retained for 30 days and results for 90 days as provisional capacity assumptions. Sprint 3 needs the durable fields and indexes; the purge and partitioning strategy depends on observed volume and remains part of the Sprint 14 review.

## Decision

- `PlanLimits` stores execution/concurrency, step, payload, storage, log-retention, result-retention, and webhook event-deduplication window/retention values per tenant.
- The Sprint 3 migration does not hard-code commercial tiers or introduce billing.
- Any future retention/deletion job must use tenant-scoped batches and preserve the configured deduplication window.
- Revisit table partitioning, purge batch size, and the provisional 30/90-day defaults with the Sprint 14 data-volume evidence before enabling automated deletion.

## Consequences

- Tenant limit changes remain configuration changes and do not imply a subscription or payment flow.
- The schema carries retention values now, while cleanup, partitioning, and final defaults remain explicit future work.
