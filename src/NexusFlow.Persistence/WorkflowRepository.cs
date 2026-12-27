using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace NexusFlow.Persistence;

public sealed record StoredWorkflow(Guid WorkflowId, JsonElement Definition, long Etag,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record WorkflowSummary(Guid WorkflowId, string Name, DateTimeOffset UpdatedAt);
public sealed record TenantChoice(Guid TenantId, string DisplayName, TenantRole Role);

public sealed class WorkflowRepository(NpgsqlDataSource dataSource)
{
    public async Task<IReadOnlyList<TenantChoice>> ListTenantsAsync(string subject, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var setRole = new NpgsqlCommand("SET LOCAL ROLE nexusflow_app", connection, transaction))
        {
            await setRole.ExecuteNonQueryAsync(ct);
        }
        await using (var setSubject = new NpgsqlCommand(
                         "SELECT set_config('app.subject_id', @subject, true)", connection, transaction))
        {
            setSubject.Parameters.AddWithValue("subject", subject);
            await setSubject.ExecuteNonQueryAsync(ct);
        }
        await using var command = new NpgsqlCommand("""
            SELECT t.tenant_id, t.display_name, m.role FROM tenants t
            JOIN tenant_memberships m ON m.tenant_id = t.tenant_id
            WHERE m.subject_id = @subject AND m.status = 'Active' ORDER BY t.display_name, t.tenant_id
            """, connection, transaction);
        command.Parameters.AddWithValue("subject", subject);
        var result = new List<TenantChoice>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                result.Add(new(reader.GetGuid(0), reader.GetString(1), Enum.Parse<TenantRole>(reader.GetString(2))));
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<IReadOnlyList<WorkflowSummary>> ListAsync(
        TenantDataScope scope, Guid? after, int limit, CancellationToken ct)
    {
        await using var session = await TenantDbSession.OpenAsync(dataSource, scope, ct);
        await using var command = new NpgsqlCommand("""
            SELECT workflow_id, name, updated_at FROM workflows
            WHERE tenant_id = @tenant AND (@after IS NULL OR workflow_id > @after)
            ORDER BY workflow_id LIMIT @limit
            """, session.Connection, session.Transaction);
        command.Parameters.AddWithValue("tenant", scope.TenantId);
        command.Parameters.Add("after", NpgsqlDbType.Uuid).Value = (object?)after ?? DBNull.Value;
        command.Parameters.AddWithValue("limit", limit);
        var items = new List<WorkflowSummary>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                items.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2)));
        await session.CommitAsync(ct);
        return items;
    }

    public async Task<StoredWorkflow?> GetAsync(TenantDataScope scope, Guid id, CancellationToken ct)
    {
        await using var session = await TenantDbSession.OpenAsync(dataSource, scope, ct);
        await using var command = new NpgsqlCommand("""
            SELECT workflow_id, draft_definition::text, draft_etag, created_at, updated_at
            FROM workflows WHERE tenant_id = @tenant AND workflow_id = @id
            """, session.Connection, session.Transaction);
        command.Parameters.AddWithValue("tenant", scope.TenantId);
        command.Parameters.AddWithValue("id", id);
        var item = await ReadAsync(command, ct);
        await session.CommitAsync(ct);
        return item;
    }

    public async Task<StoredWorkflow> CreateAsync(TenantDataScope scope, string name, string json, CancellationToken ct)
    {
        await using var session = await TenantDbSession.OpenAsync(dataSource, scope, ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflows (tenant_id, workflow_id, name, draft_definition)
            VALUES (@tenant, @id, @name, @json)
            RETURNING workflow_id, draft_definition::text, draft_etag, created_at, updated_at
            """, session.Connection, session.Transaction);
        command.Parameters.AddWithValue("tenant", scope.TenantId);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("json", NpgsqlDbType.Jsonb, json);
        var item = await ReadAsync(command, ct) ?? throw new InvalidOperationException("Insert returned no workflow.");
        await session.CommitAsync(ct);
        return item;
    }

    public async Task<StoredWorkflow?> UpdateAsync(
        TenantDataScope scope, Guid id, long etag, string name, string json, CancellationToken ct)
    {
        await using var session = await TenantDbSession.OpenAsync(dataSource, scope, ct);
        await using var command = new NpgsqlCommand("""
            UPDATE workflows SET name = @name, draft_definition = @json,
                draft_etag = draft_etag + 1, updated_at = now()
            WHERE tenant_id = @tenant AND workflow_id = @id AND draft_etag = @etag
            RETURNING workflow_id, draft_definition::text, draft_etag, created_at, updated_at
            """, session.Connection, session.Transaction);
        command.Parameters.AddWithValue("tenant", scope.TenantId);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("etag", etag);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("json", NpgsqlDbType.Jsonb, json);
        var item = await ReadAsync(command, ct);
        await session.CommitAsync(ct);
        return item;
    }

    private static async Task<StoredWorkflow?> ReadAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new(reader.GetGuid(0), JsonSerializer.Deserialize<JsonElement>(reader.GetString(1)),
            reader.GetInt64(2), reader.GetFieldValue<DateTimeOffset>(3), reader.GetFieldValue<DateTimeOffset>(4));
    }
}
