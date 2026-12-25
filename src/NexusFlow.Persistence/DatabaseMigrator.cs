using Npgsql;

namespace NexusFlow.Persistence;

public sealed class DatabaseMigrator(NpgsqlDataSource dataSource)
{
    public async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var bootstrap = new NpgsqlCommand(
                         "CREATE TABLE IF NOT EXISTS nexusflow_schema_migrations (version integer PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())",
                         connection, transaction))
        {
            await bootstrap.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var lockCommand = new NpgsqlCommand(
                         "SELECT pg_advisory_xact_lock(hashtext('nexusflow_schema_migrations'))", connection, transaction))
        {
            await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var check = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM nexusflow_schema_migrations WHERE version = 1)", connection, transaction);
        if ((bool)(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var assembly = typeof(DatabaseMigrator).Assembly;
        await using var migration = assembly.GetManifestResourceStream(
            "NexusFlow.Persistence.Migrations.001_initial_tenant_schema.sql")
            ?? throw new InvalidOperationException("Initial tenant schema migration was not embedded.");
        using var reader = new StreamReader(migration);
        var sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await using (var apply = new NpgsqlCommand(sql, connection, transaction))
        {
            await apply.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var record = new NpgsqlCommand(
                         "INSERT INTO nexusflow_schema_migrations (version) VALUES (1)", connection, transaction))
        {
            await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
