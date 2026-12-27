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

        for (var version = 1; version <= 2; version++)
        {
            await using var check = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM nexusflow_schema_migrations WHERE version = @version)", connection, transaction);
            check.Parameters.AddWithValue("version", version);
            if ((bool)(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false))
                continue;

            var resource = version == 1 ? "001_initial_tenant_schema.sql" : "002_subject_tenant_lookup.sql";
            await using var migration = typeof(DatabaseMigrator).Assembly.GetManifestResourceStream(
                "NexusFlow.Persistence.Migrations." + resource)
                ?? throw new InvalidOperationException("Migration was not embedded: " + resource);
            using var reader = new StreamReader(migration);
            var sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await using (var apply = new NpgsqlCommand(sql, connection, transaction))
                await apply.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            await using var record = new NpgsqlCommand(
                "INSERT INTO nexusflow_schema_migrations (version) VALUES (@version)", connection, transaction);
            record.Parameters.AddWithValue("version", version);
            await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
