DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'nexusflow_app') THEN
        EXECUTE 'CREATE ROLE nexusflow_app NOLOGIN';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'nexusflow_worker') THEN
        EXECUTE 'CREATE ROLE nexusflow_worker NOLOGIN';
    END IF;
END
$$;

CREATE TABLE tenants (
    tenant_id uuid PRIMARY KEY,
    display_name text NOT NULL CHECK (length(trim(display_name)) > 0),
    created_at timestamptz NOT NULL DEFAULT now()
);
ALTER TABLE tenants ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenants FORCE ROW LEVEL SECURITY;
CREATE POLICY tenants_isolation ON tenants
    USING (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid);

CREATE TABLE tenant_memberships (
    tenant_id uuid NOT NULL REFERENCES tenants (tenant_id) ON DELETE CASCADE,
    subject_id text NOT NULL,
    role text NOT NULL CHECK (role IN ('Owner', 'Admin', 'Builder', 'Operator', 'Viewer')),
    status text NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Invited', 'Disabled')),
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, subject_id)
);

CREATE TABLE plan_limits (
    tenant_id uuid PRIMARY KEY REFERENCES tenants (tenant_id) ON DELETE CASCADE,
    max_concurrent_executions integer NOT NULL CHECK (max_concurrent_executions > 0),
    max_executions_per_day integer NOT NULL CHECK (max_executions_per_day > 0),
    max_steps_per_execution integer NOT NULL CHECK (max_steps_per_execution > 0),
    max_payload_bytes bigint NOT NULL CHECK (max_payload_bytes > 0),
    max_storage_bytes bigint NOT NULL CHECK (max_storage_bytes > 0),
    log_retention_days integer NOT NULL CHECK (log_retention_days > 0),
    result_retention_days integer NOT NULL CHECK (result_retention_days > 0),
    event_deduplication_window_seconds integer NOT NULL CHECK (event_deduplication_window_seconds > 0),
    event_deduplication_retention_seconds integer NOT NULL CHECK (event_deduplication_retention_seconds > 0),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE workflows (
    tenant_id uuid NOT NULL REFERENCES tenants (tenant_id) ON DELETE CASCADE,
    workflow_id uuid NOT NULL,
    name text NOT NULL CHECK (length(trim(name)) > 0),
    draft_definition jsonb NOT NULL,
    draft_etag bigint NOT NULL DEFAULT 1 CHECK (draft_etag > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, workflow_id)
);

CREATE TABLE workflow_versions (
    tenant_id uuid NOT NULL,
    workflow_id uuid NOT NULL,
    version_number integer NOT NULL CHECK (version_number > 0),
    status text NOT NULL CHECK (status IN ('Validated', 'Published', 'Archived')),
    definition jsonb NOT NULL,
    content_hash text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    published_at timestamptz NULL,
    PRIMARY KEY (tenant_id, workflow_id, version_number),
    FOREIGN KEY (tenant_id, workflow_id) REFERENCES workflows (tenant_id, workflow_id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX ux_workflow_one_published_version
    ON workflow_versions (tenant_id, workflow_id)
    WHERE status = 'Published';

CREATE TABLE executions (
    tenant_id uuid NOT NULL,
    execution_id uuid NOT NULL,
    workflow_id uuid NOT NULL,
    workflow_version_number integer NOT NULL,
    status text NOT NULL CHECK (status IN ('Queued', 'Running', 'Waiting', 'WaitingUnknown', 'Completed', 'Failed', 'TimedOut', 'Cancelled')),
    trigger_type text NOT NULL,
    trigger_input jsonb NOT NULL DEFAULT '{}'::jsonb,
    deadline_at timestamptz NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, execution_id),
    FOREIGN KEY (tenant_id, workflow_id, workflow_version_number)
        REFERENCES workflow_versions (tenant_id, workflow_id, version_number)
);

CREATE INDEX ix_executions_tenant_created ON executions (tenant_id, created_at DESC, execution_id);

CREATE TABLE execution_steps (
    tenant_id uuid NOT NULL,
    execution_id uuid NOT NULL,
    node_id text NOT NULL,
    status text NOT NULL CHECK (status IN ('Pending', 'Ready', 'Running', 'WaitingRetry', 'Succeeded', 'Failed', 'Skipped', 'Unknown', 'Cancelled')),
    run_at timestamptz NOT NULL,
    attempt integer NOT NULL DEFAULT 0 CHECK (attempt >= 0),
    lease_owner text NULL,
    lease_expires_at timestamptz NULL,
    fencing_token bigint NOT NULL DEFAULT 0 CHECK (fencing_token >= 0),
    side_effect_started_at timestamptz NULL,
    is_idempotent boolean NOT NULL DEFAULT false,
    external_idempotency_key text NULL,
    input jsonb NULL,
    output jsonb NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, execution_id, node_id),
    FOREIGN KEY (tenant_id, execution_id) REFERENCES executions (tenant_id, execution_id) ON DELETE CASCADE
);

CREATE INDEX ix_execution_steps_ready
    ON execution_steps (tenant_id, run_at, execution_id, node_id)
    WHERE status IN ('Ready', 'WaitingRetry');
CREATE INDEX ix_execution_steps_expired_lease
    ON execution_steps (tenant_id, lease_expires_at, execution_id, node_id)
    WHERE status = 'Running';

CREATE TABLE idempotency_keys (
    tenant_id uuid NOT NULL REFERENCES tenants (tenant_id) ON DELETE CASCADE,
    key_hash bytea NOT NULL,
    body_hash bytea NOT NULL,
    resource_id uuid NOT NULL,
    expires_at timestamptz NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, key_hash)
);
CREATE INDEX ix_idempotency_keys_expiry ON idempotency_keys (tenant_id, expires_at);

ALTER TABLE tenant_memberships ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_memberships FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_memberships_isolation ON tenant_memberships
    USING (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE plan_limits ENABLE ROW LEVEL SECURITY;
ALTER TABLE plan_limits FORCE ROW LEVEL SECURITY;
CREATE POLICY plan_limits_isolation ON plan_limits
    USING (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE workflows ENABLE ROW LEVEL SECURITY;
ALTER TABLE workflows FORCE ROW LEVEL SECURITY;
CREATE POLICY workflows_isolation ON workflows
    USING (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE workflow_versions ENABLE ROW LEVEL SECURITY;
ALTER TABLE workflow_versions FORCE ROW LEVEL SECURITY;
CREATE POLICY workflow_versions_isolation ON workflow_versions
    USING (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE executions ENABLE ROW LEVEL SECURITY;
ALTER TABLE executions FORCE ROW LEVEL SECURITY;
CREATE POLICY executions_isolation ON executions
    USING (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE execution_steps ENABLE ROW LEVEL SECURITY;
ALTER TABLE execution_steps FORCE ROW LEVEL SECURITY;
CREATE POLICY execution_steps_isolation ON execution_steps
    USING (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE idempotency_keys ENABLE ROW LEVEL SECURITY;
ALTER TABLE idempotency_keys FORCE ROW LEVEL SECURITY;
CREATE POLICY idempotency_keys_isolation ON idempotency_keys
    USING (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid);

GRANT USAGE ON SCHEMA public TO nexusflow_app, nexusflow_worker;
GRANT SELECT, INSERT, UPDATE, DELETE ON tenants, tenant_memberships, plan_limits, workflows,
    workflow_versions, executions, execution_steps, idempotency_keys TO nexusflow_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON executions, execution_steps TO nexusflow_worker;
GRANT SELECT ON tenants, tenant_memberships, plan_limits, workflows, workflow_versions TO nexusflow_worker;
