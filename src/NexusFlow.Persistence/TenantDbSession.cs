using Npgsql;

namespace NexusFlow.Persistence;

/// <summary>Applies the tenant context and restricted database role for one transaction.</summary>
public sealed class TenantDbSession : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;

    private TenantDbSession(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        _connection = connection;
        _transaction = transaction;
    }

    public NpgsqlConnection Connection => _connection;
    public NpgsqlTransaction Transaction => _transaction;

    public static async Task<TenantDbSession> OpenAsync(
        NpgsqlDataSource dataSource,
        TenantDataScope scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(scope.SubjectId))
        {
            throw new ArgumentException("An authenticated subject and non-empty tenant ID are required.", nameof(scope));
        }

        var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (var setRole = new NpgsqlCommand("SET LOCAL ROLE nexusflow_app", connection, transaction))
            {
                await setRole.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var setTenant = new NpgsqlCommand(
                             "SELECT set_config('app.tenant_id', @tenant_id, true)", connection, transaction))
            {
                setTenant.Parameters.AddWithValue("tenant_id", scope.TenantId.ToString());
                await setTenant.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var verifyMembership = new NpgsqlCommand("""
                             SELECT EXISTS (
                                 SELECT 1 FROM tenant_memberships
                                 WHERE tenant_id = @tenant_id AND subject_id = @subject_id AND status = 'Active')
                             """, connection, transaction))
            {
                verifyMembership.Parameters.AddWithValue("tenant_id", scope.TenantId);
                verifyMembership.Parameters.AddWithValue("subject_id", scope.SubjectId);
                var isActive = (bool)(await verifyMembership.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
                if (!isActive)
                {
                    throw new UnauthorizedAccessException("The subject does not have an active membership in this tenant.");
                }
            }

            return new TenantDbSession(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task CommitAsync(CancellationToken cancellationToken = default) =>
        await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync().ConfigureAwait(false);
        await _connection.DisposeAsync().ConfigureAwait(false);
    }
}
