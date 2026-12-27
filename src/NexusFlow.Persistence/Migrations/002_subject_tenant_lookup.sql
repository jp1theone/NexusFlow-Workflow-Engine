-- Allow an authenticated subject to discover only their own active memberships.
CREATE POLICY membership_subject_lookup ON tenant_memberships FOR SELECT
    USING (subject_id = nullif(current_setting('app.subject_id', true), '') AND status = 'Active');
CREATE POLICY tenant_subject_lookup ON tenants FOR SELECT
    USING (EXISTS (
        SELECT 1 FROM tenant_memberships m
        WHERE m.tenant_id = tenants.tenant_id
          AND m.subject_id = nullif(current_setting('app.subject_id', true), '')
          AND m.status = 'Active'
    ));
CREATE INDEX ix_memberships_subject ON tenant_memberships (subject_id, tenant_id) WHERE status = 'Active';
