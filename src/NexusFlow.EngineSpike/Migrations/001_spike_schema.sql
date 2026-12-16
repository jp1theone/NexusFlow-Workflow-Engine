CREATE TABLE IF NOT EXISTS spike_schema_migrations (
    version integer PRIMARY KEY,
    applied_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS spike_executions (
    execution_id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    workflow_snapshot jsonb NOT NULL,
    trigger_input jsonb NOT NULL,
    status text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS spike_tenant_fairness (
    tenant_id uuid PRIMARY KEY,
    last_claimed_at timestamptz NULL
);

CREATE TABLE IF NOT EXISTS spike_execution_steps (
    execution_id uuid NOT NULL REFERENCES spike_executions(execution_id) ON DELETE CASCADE,
    tenant_id uuid NOT NULL,
    node_id text NOT NULL,
    node_type text NOT NULL,
    node_config jsonb NOT NULL,
    status text NOT NULL,
    run_at timestamptz NOT NULL,
    attempt integer NOT NULL DEFAULT 0,
    lease_owner text NULL,
    lease_expires_at timestamptz NULL,
    fencing_token bigint NOT NULL DEFAULT 0,
    side_effect_started_at timestamptz NULL,
    idempotency_key text NULL,
    is_idempotent boolean NOT NULL DEFAULT false,
    output jsonb NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (execution_id, node_id)
);

CREATE INDEX IF NOT EXISTS ix_spike_steps_ready
    ON spike_execution_steps (tenant_id, run_at, execution_id, node_id)
    WHERE status = 'Ready';

CREATE INDEX IF NOT EXISTS ix_spike_steps_expired_lease
    ON spike_execution_steps (lease_expires_at)
    WHERE status = 'Running';

INSERT INTO spike_schema_migrations (version)
VALUES (1)
ON CONFLICT (version) DO NOTHING;
