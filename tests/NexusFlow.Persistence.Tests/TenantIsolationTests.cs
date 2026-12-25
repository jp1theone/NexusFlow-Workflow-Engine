using Microsoft.VisualStudio.TestTools.UnitTesting;
using NexusFlow.Persistence;
using Npgsql;

namespace NexusFlow.Persistence.Tests;

[TestClass]
[DoNotParallelize]
public sealed class TenantIsolationTests
{
    private static NpgsqlDataSource? _dataSource;
    private static string? _connectionString;

    [ClassInitialize]
    public static async Task Initialize(TestContext _)
    {
        _connectionString = Environment.GetEnvironmentVariable("NEXUSFLOW_POSTGRES_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(_connectionString))
        {
            return;
        }

        _dataSource = NpgsqlDataSource.Create(_connectionString);
        await new DatabaseMigrator(_dataSource).ApplyAsync();
    }

    [ClassCleanup]
    public static async Task Cleanup()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task MembershipLookupRequiresAnActiveMembershipInSelectedTenant()
    {
        EnsureDatabase();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var subject = $"test-subject-{Guid.NewGuid():N}";
        await SeedTenantAsync(tenantA, subject, "Builder", "Active");
        await SeedTenantAsync(tenantB, subject, "Viewer", "Disabled");

        var repository = new TenantMembershipRepository(_dataSource!);
        Assert.AreEqual(TenantRole.Builder, await repository.FindActiveRoleAsync(tenantA, subject));
        Assert.IsNull(await repository.FindActiveRoleAsync(tenantB, subject));
        Assert.IsNull(await repository.FindActiveRoleAsync(Guid.NewGuid(), subject));
    }

    [TestMethod]
    public async Task RlsHidesOtherTenantsAndLocalContextDoesNotLeakAcrossPooledConnections()
    {
        EnsureDatabase();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var workflowA = Guid.NewGuid();
        var workflowB = Guid.NewGuid();
        await SeedWorkflowAsync(tenantA, workflowA);
        await SeedWorkflowAsync(tenantB, workflowB);

        Assert.AreEqual(1, await CountVisibleWorkflowsAsync(tenantA));
        Assert.AreEqual(1, await CountVisibleWorkflowsAsync(tenantB));
        Assert.AreEqual(0, await CountVisibleWorkflowsAsync(null));
        Assert.AreEqual(0, await TryUpdateOtherTenantWorkflowAsync(tenantA, tenantB, workflowB));
    }

    [TestMethod]
    public async Task TenantSessionRechecksMembershipInsideTheRlsTransaction()
    {
        EnsureDatabase();
        var tenantId = Guid.NewGuid();
        var subjectId = $"session-subject-{Guid.NewGuid():N}";
        await SeedTenantAsync(tenantId, subjectId, "Builder", "Active");

        await using (var session = await TenantDbSession.OpenAsync(_dataSource!, new TenantDataScope(tenantId, subjectId)))
        {
            await using var count = new NpgsqlCommand("SELECT count(*) FROM tenants", session.Connection, session.Transaction);
            Assert.AreEqual(1L, (long)(await count.ExecuteScalarAsync())!);
            await session.CommitAsync();
        }

        await SeedTenantAsync(tenantId, subjectId, "Builder", "Disabled");
        await Assert.ThrowsExceptionAsync<UnauthorizedAccessException>(() =>
            TenantDbSession.OpenAsync(_dataSource!, new TenantDataScope(tenantId, subjectId)));
    }

    [TestMethod]
    public async Task MigrationCanBeAppliedMoreThanOnce()
    {
        EnsureDatabase();
        var migrator = new DatabaseMigrator(_dataSource!);
        await migrator.ApplyAsync();
        await migrator.ApplyAsync();
    }

    private static void EnsureDatabase()
    {
        if (_dataSource is null)
        {
            Assert.Inconclusive(
                "Set NEXUSFLOW_POSTGRES_CONNECTION_STRING to run the PostgreSQL tenant integration tests.");
        }
    }

    private static async Task SeedTenantAsync(Guid tenantId, string subject, string role, string status)
    {
        await using var connection = await _dataSource!.OpenConnectionAsync();
        await using (var tenant = new NpgsqlCommand(
                         "INSERT INTO tenants (tenant_id, display_name) VALUES (@tenant_id, 'Tenant test') ON CONFLICT DO NOTHING",
                         connection))
        {
            tenant.Parameters.AddWithValue("tenant_id", tenantId);
            await tenant.ExecuteNonQueryAsync();
        }

        await using var membership = new NpgsqlCommand("""
            INSERT INTO tenant_memberships (tenant_id, subject_id, role, status)
            VALUES (@tenant_id, @subject_id, @role, @status)
            ON CONFLICT (tenant_id, subject_id) DO UPDATE SET role = EXCLUDED.role, status = EXCLUDED.status
            """, connection);
        membership.Parameters.AddWithValue("tenant_id", tenantId);
        membership.Parameters.AddWithValue("subject_id", subject);
        membership.Parameters.AddWithValue("role", role);
        membership.Parameters.AddWithValue("status", status);
        await membership.ExecuteNonQueryAsync();
    }

    private static async Task SeedWorkflowAsync(Guid tenantId, Guid workflowId)
    {
        await using var connection = await _dataSource!.OpenConnectionAsync();
        await using (var tenant = new NpgsqlCommand(
                         "INSERT INTO tenants (tenant_id, display_name) VALUES (@tenant_id, 'Tenant test') ON CONFLICT DO NOTHING",
                         connection))
        {
            tenant.Parameters.AddWithValue("tenant_id", tenantId);
            await tenant.ExecuteNonQueryAsync();
        }

        await using var workflow = new NpgsqlCommand("""
            INSERT INTO workflows (tenant_id, workflow_id, name, draft_definition)
            VALUES (@tenant_id, @workflow_id, 'Workflow test', '{}'::jsonb)
            """, connection);
        workflow.Parameters.AddWithValue("tenant_id", tenantId);
        workflow.Parameters.AddWithValue("workflow_id", workflowId);
        await workflow.ExecuteNonQueryAsync();
    }

    private static async Task<int> CountVisibleWorkflowsAsync(Guid? tenantId)
    {
        await using var connection = await _dataSource!.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var setRole = new NpgsqlCommand("SET LOCAL ROLE nexusflow_app", connection, transaction))
        {
            await setRole.ExecuteNonQueryAsync();
        }

        if (tenantId is not null)
        {
            await using var setTenant = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant_id, true)", connection, transaction);
            setTenant.Parameters.AddWithValue("tenant_id", tenantId.Value.ToString());
            await setTenant.ExecuteNonQueryAsync();
        }

        await using var count = new NpgsqlCommand("SELECT count(*) FROM workflows", connection, transaction);
        var visible = Convert.ToInt32(await count.ExecuteScalarAsync());
        await transaction.CommitAsync();
        return visible;
    }

    private static async Task<int> TryUpdateOtherTenantWorkflowAsync(Guid activeTenantId, Guid otherTenantId, Guid workflowId)
    {
        await using var connection = await _dataSource!.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var setRole = new NpgsqlCommand("SET LOCAL ROLE nexusflow_app", connection, transaction))
        {
            await setRole.ExecuteNonQueryAsync();
        }

        await using (var setTenant = new NpgsqlCommand(
                         "SELECT set_config('app.tenant_id', @tenant_id, true)", connection, transaction))
        {
            setTenant.Parameters.AddWithValue("tenant_id", activeTenantId.ToString());
            await setTenant.ExecuteNonQueryAsync();
        }

        await using var update = new NpgsqlCommand(
            "UPDATE workflows SET name = 'cross-tenant-write' WHERE tenant_id = @tenant_id AND workflow_id = @workflow_id",
            connection, transaction);
        update.Parameters.AddWithValue("tenant_id", otherTenantId);
        update.Parameters.AddWithValue("workflow_id", workflowId);
        var affected = await update.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        return affected;
    }
}
