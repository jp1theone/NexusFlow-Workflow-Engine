using Npgsql;

namespace NexusFlow.Persistence;

public sealed class TenantMembershipRepository(NpgsqlDataSource dataSource)
{
    public async Task<TenantRole?> FindActiveRoleAsync(
        Guid tenantId,
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty || string.IsNullOrWhiteSpace(subjectId))
        {
            return null;
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var setRole = new NpgsqlCommand("SET LOCAL ROLE nexusflow_app", connection, transaction))
        {
            await setRole.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var setTenant = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant_id, true)", connection, transaction))
        {
            setTenant.Parameters.AddWithValue("tenant_id", tenantId.ToString());
            await setTenant.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var command = new NpgsqlCommand(
            "SELECT role FROM tenant_memberships WHERE tenant_id = @tenant_id AND subject_id = @subject_id AND status = 'Active'",
            connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("subject_id", subjectId);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return result is string role && Enum.TryParse<TenantRole>(role, ignoreCase: false, out var parsed)
            ? parsed
            : null;
    }
}
