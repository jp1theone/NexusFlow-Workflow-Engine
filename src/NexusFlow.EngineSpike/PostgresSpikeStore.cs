using System.Reflection;
using System.Text.Json;
using NexusFlow.Domain;
using NexusFlow.ExecutionCore;
using Npgsql;
using NpgsqlTypes;

namespace NexusFlow.EngineSpike;

/// <summary>
/// Temporary durable queue used only by ADR-WF-001's Sprint 2 spike.
/// It intentionally does not implement production RLS, heartbeats, or migrations beyond v1.
/// </summary>
public sealed class PostgresSpikeStore(string connectionString) : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource = NpgsqlDataSource.Create(connectionString);

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = assembly.GetManifestResourceNames()
            .Single(name => name.EndsWith("Migrations.001_spike_schema.sql", StringComparison.Ordinal));
        await using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded migration '{resourceName}' was not found.");
        using var reader = new StreamReader(stream);
        var sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<SpikeExecutionCreated> CreateExecutionAsync(
        Guid tenantId,
        WorkflowDefinition workflow,
        JsonElement triggerInput,
        CancellationToken cancellationToken = default)
    {
        var issues = SpikeWorkflowValidator.Validate(workflow);
        if (issues.Count > 0)
            throw new ArgumentException(string.Join(Environment.NewLine, issues.Select(issue => issue.Message)), nameof(workflow));

        var executionId = Guid.NewGuid();
        var workflowJson = JsonSerializer.Serialize(workflow, SpikeJson.Options);
        var createdAt = DateTimeOffset.UtcNow;
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var executionCommand = new NpgsqlCommand(
            """
            INSERT INTO spike_executions (execution_id, tenant_id, workflow_snapshot, trigger_input, status, created_at, updated_at)
            VALUES (@execution_id, @tenant_id, @workflow_snapshot, @trigger_input, 'Queued', @created_at, @created_at)
            """, connection, transaction))
        {
            executionCommand.Parameters.AddWithValue("execution_id", executionId);
            executionCommand.Parameters.AddWithValue("tenant_id", tenantId);
            AddJsonb(executionCommand, "workflow_snapshot", workflowJson);
            AddJsonb(executionCommand, "trigger_input", triggerInput.GetRawText());
            executionCommand.Parameters.AddWithValue("created_at", createdAt);
            await executionCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var node in workflow.Nodes)
        {
            var config = JsonSerializer.SerializeToElement(node.Config, SpikeJson.Options);
            var isHttp = node.Type == "HttpRequest";
            var idempotent = isHttp && HttpMethodIdempotency.FromConfig(config);
            var idempotencyKey = isHttp ? $"{executionId:N}/{node.Id}" : null;
            var status = node.Type == "ManualTrigger" ? "Ready" : "Pending";
            await using var stepCommand = new NpgsqlCommand(
                """
                INSERT INTO spike_execution_steps
                    (execution_id, tenant_id, node_id, node_type, node_config, status, run_at, idempotency_key, is_idempotent)
                VALUES
                    (@execution_id, @tenant_id, @node_id, @node_type, @node_config, @status, @run_at, @idempotency_key, @is_idempotent)
                """, connection, transaction);
            stepCommand.Parameters.AddWithValue("execution_id", executionId);
            stepCommand.Parameters.AddWithValue("tenant_id", tenantId);
            stepCommand.Parameters.AddWithValue("node_id", node.Id);
            stepCommand.Parameters.AddWithValue("node_type", node.Type);
            AddJsonb(stepCommand, "node_config", config.GetRawText());
            stepCommand.Parameters.AddWithValue("status", status);
            stepCommand.Parameters.AddWithValue("run_at", createdAt);
            stepCommand.Parameters.AddWithValue("idempotency_key", (object?)idempotencyKey ?? DBNull.Value);
            stepCommand.Parameters.AddWithValue("is_idempotent", idempotent);
            await stepCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var fairnessCommand = new NpgsqlCommand(
            "INSERT INTO spike_tenant_fairness (tenant_id) VALUES (@tenant_id) ON CONFLICT (tenant_id) DO NOTHING",
            connection,
            transaction))
        {
            fairnessCommand.Parameters.AddWithValue("tenant_id", tenantId);
            await fairnessCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SpikeExecutionCreated(executionId, tenantId, RunStatus.Queued);
    }

    public async Task<ClaimedSpikeStep?> ClaimNextAsync(
        string workerId,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workerId))
            throw new ArgumentException("Worker id is required.", nameof(workerId));
        if (leaseDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));

        var now = DateTimeOffset.UtcNow;
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await RecoverExpiredClaimsAsync(connection, transaction, now, cancellationToken).ConfigureAwait(false);

        Guid? tenantId;
        await using (var tenantCommand = new NpgsqlCommand(
            """
            SELECT fairness.tenant_id
            FROM spike_tenant_fairness AS fairness
            WHERE EXISTS (
                SELECT 1
                FROM spike_execution_steps AS step
                WHERE step.tenant_id = fairness.tenant_id
                  AND step.status = 'Ready'
                  AND step.run_at <= @now
            )
            ORDER BY fairness.last_claimed_at NULLS FIRST, fairness.tenant_id
            LIMIT 1
            FOR UPDATE OF fairness SKIP LOCKED
            """, connection, transaction))
        {
            tenantCommand.Parameters.AddWithValue("now", now);
            var result = await tenantCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            tenantId = result is Guid id ? id : null;
        }

        if (tenantId is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        Guid executionId;
        string nodeId;
        await using (var candidateCommand = new NpgsqlCommand(
            """
            SELECT execution_id, node_id
            FROM spike_execution_steps
            WHERE tenant_id = @tenant_id AND status = 'Ready' AND run_at <= @now
            ORDER BY run_at, execution_id, node_id
            LIMIT 1
            FOR UPDATE SKIP LOCKED
            """, connection, transaction))
        {
            candidateCommand.Parameters.AddWithValue("tenant_id", tenantId.Value);
            candidateCommand.Parameters.AddWithValue("now", now);
            await using var reader = await candidateCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                await reader.DisposeAsync().ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }
            executionId = reader.GetGuid(0);
            nodeId = reader.GetString(1);
        }

        var leaseExpiresAt = now + leaseDuration;
        string nodeType;
        string nodeConfigJson;
        string workflowJson;
        string triggerJson;
        string? idempotencyKey;
        bool isIdempotent;
        long fencingToken;
        await using (var claimCommand = new NpgsqlCommand(
            """
            UPDATE spike_execution_steps AS step
            SET status = 'Running',
                attempt = step.attempt + 1,
                lease_owner = @worker_id,
                lease_expires_at = @lease_expires_at,
                fencing_token = step.fencing_token + 1,
                updated_at = @now
            FROM spike_executions AS execution
            WHERE step.execution_id = @execution_id
              AND step.node_id = @node_id
              AND step.status = 'Ready'
              AND execution.execution_id = step.execution_id
            RETURNING step.node_type, step.node_config::text, execution.workflow_snapshot::text,
                      execution.trigger_input::text, step.idempotency_key, step.is_idempotent, step.fencing_token
            """, connection, transaction))
        {
            claimCommand.Parameters.AddWithValue("worker_id", workerId);
            claimCommand.Parameters.AddWithValue("lease_expires_at", leaseExpiresAt);
            claimCommand.Parameters.AddWithValue("now", now);
            claimCommand.Parameters.AddWithValue("execution_id", executionId);
            claimCommand.Parameters.AddWithValue("node_id", nodeId);
            await using var reader = await claimCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("The selected spike step could not be claimed.");
            nodeType = reader.GetString(0);
            nodeConfigJson = reader.GetString(1);
            workflowJson = reader.GetString(2);
            triggerJson = reader.GetString(3);
            idempotencyKey = reader.IsDBNull(4) ? null : reader.GetString(4);
            isIdempotent = reader.GetBoolean(5);
            fencingToken = reader.GetInt64(6);
        }

        await using (var fairnessCommand = new NpgsqlCommand(
            "UPDATE spike_tenant_fairness SET last_claimed_at = @now WHERE tenant_id = @tenant_id",
            connection,
            transaction))
        {
            fairnessCommand.Parameters.AddWithValue("now", now);
            fairnessCommand.Parameters.AddWithValue("tenant_id", tenantId.Value);
            await fairnessCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var executionCommand = new NpgsqlCommand(
            "UPDATE spike_executions SET status = 'Running', updated_at = @now WHERE execution_id = @execution_id",
            connection,
            transaction))
        {
            executionCommand.Parameters.AddWithValue("now", now);
            executionCommand.Parameters.AddWithValue("execution_id", executionId);
            await executionCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var workflow = JsonSerializer.Deserialize<WorkflowDefinition>(workflowJson, SpikeJson.Options)
            ?? throw new InvalidOperationException("The persisted workflow snapshot could not be read.");
        var triggerInput = ParseJson(triggerJson);
        var config = ParseJson(nodeConfigJson);
        var outputs = await ReadOutputsAsync(connection, transaction, executionId, cancellationToken).ConfigureAwait(false);
        var incoming = workflow.Edges.Where(edge => edge.To == nodeId).ToArray();
        var input = incoming.Length switch
        {
            0 => SpikeJson.Clone(triggerInput),
            1 when outputs.TryGetValue(incoming[0].From, out var output) => SpikeJson.Clone(output),
            1 => ParseJson("null"),
            _ => SpikeJson.FromObject(incoming.Select(edge => outputs.TryGetValue(edge.From, out var output)
                ? output
                : ParseJson("null")).ToArray())
        };

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ClaimedSpikeStep(executionId, tenantId.Value, nodeId, nodeType, config, input,
            triggerInput, workflow, workerId, fencingToken, leaseExpiresAt, idempotencyKey, isIdempotent);
    }

    public async Task<bool> MarkExternalIntentAsync(
        ClaimedSpikeStep claim,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            UPDATE spike_execution_steps
            SET side_effect_started_at = COALESCE(side_effect_started_at, @now), updated_at = @now
            WHERE execution_id = @execution_id AND node_id = @node_id
              AND status = 'Running' AND lease_owner = @worker_id
              AND fencing_token = @fencing_token AND lease_expires_at > @now
            """, connection);
        AddClaimParameters(command, claim);
        command.Parameters.AddWithValue("now", now);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task<bool> CompleteStepAsync(
        ClaimedSpikeStep claim,
        JsonElement output,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var completeCommand = new NpgsqlCommand(
            """
            UPDATE spike_execution_steps
            SET status = 'Succeeded', output = @output, lease_owner = NULL, lease_expires_at = NULL,
                updated_at = @now
            WHERE execution_id = @execution_id AND node_id = @node_id
              AND status = 'Running' AND lease_owner = @worker_id
              AND fencing_token = @fencing_token AND lease_expires_at > @now
            """, connection, transaction))
        {
            AddClaimParameters(completeCommand, claim);
            AddJsonb(completeCommand, "output", output.GetRawText());
            completeCommand.Parameters.AddWithValue("now", now);
            if (await completeCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }
        }

        await RefreshGraphAndExecutionStatusAsync(connection, transaction, claim.ExecutionId, claim.Workflow, now, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<RunStatus> GetExecutionStatusAsync(Guid executionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT status FROM spike_executions WHERE execution_id = @execution_id", connection);
        command.Parameters.AddWithValue("execution_id", executionId);
        var status = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string
            ?? throw new KeyNotFoundException($"Execution '{executionId}' was not found.");
        return Enum.Parse<RunStatus>(status, ignoreCase: false);
    }

    public async Task<IReadOnlyList<SpikeStepSnapshot>> GetStepsAsync(
        Guid executionId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT node_id, node_type, status, attempt, fencing_token, output::text
            FROM spike_execution_steps
            WHERE execution_id = @execution_id
            ORDER BY node_id
            """, connection);
        command.Parameters.AddWithValue("execution_id", executionId);
        var steps = new List<SpikeStepSnapshot>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var output = reader.IsDBNull(5) ? (JsonElement?)null : ParseJson(reader.GetString(5));
            steps.Add(new(reader.GetString(0), reader.GetString(1),
                Enum.Parse<StepStatus>(reader.GetString(2), ignoreCase: false),
                reader.GetInt32(3), reader.GetInt64(4), output));
        }
        return steps;
    }

    private static async Task RecoverExpiredClaimsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using (var recoverCommand = new NpgsqlCommand(
            """
            UPDATE spike_execution_steps
            SET status = CASE
                    WHEN side_effect_started_at IS NOT NULL AND NOT is_idempotent THEN 'Unknown'
                    ELSE 'Ready'
                END,
                lease_owner = NULL,
                lease_expires_at = NULL,
                updated_at = @now
            WHERE status = 'Running' AND lease_expires_at <= @now
            """, connection, transaction))
        {
            recoverCommand.Parameters.AddWithValue("now", now);
            await recoverCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var executionsCommand = new NpgsqlCommand(
            """
            UPDATE spike_executions AS execution
            SET status = CASE
                    WHEN EXISTS (SELECT 1 FROM spike_execution_steps step
                                 WHERE step.execution_id = execution.execution_id AND step.status = 'Unknown')
                    THEN 'WaitingUnknown'
                    ELSE 'Running'
                END,
                updated_at = @now
            WHERE EXISTS (SELECT 1 FROM spike_execution_steps step
                          WHERE step.execution_id = execution.execution_id
                            AND step.updated_at = @now AND step.status IN ('Ready', 'Unknown'))
            """, connection, transaction);
        executionsCommand.Parameters.AddWithValue("now", now);
        await executionsCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task RefreshGraphAndExecutionStatusAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid executionId,
        WorkflowDefinition workflow,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string> statuses;
        do
        {
            statuses = await ReadStatusesAsync(connection, transaction, executionId, cancellationToken).ConfigureAwait(false);
            var changed = false;
            foreach (var node in workflow.Nodes)
            {
                if (!statuses.TryGetValue(node.Id, out var status) || status != "Pending")
                    continue;
                var dependencies = workflow.Edges.Where(edge => edge.To == node.Id).Select(edge => edge.From).ToArray();
                if (dependencies.Length == 0 || dependencies.Any(id => !statuses.TryGetValue(id, out var dependencyStatus)
                    || !IsTerminal(dependencyStatus)))
                    continue;

                var dependencyStatuses = dependencies.Select(id => statuses[id]).ToArray();
                var newStatus = dependencyStatuses.All(value => value == "Skipped")
                    ? "Skipped"
                    : dependencyStatuses.Contains("Failed", StringComparer.Ordinal)
                        ? "Failed"
                        : dependencyStatuses.Contains("Cancelled", StringComparer.Ordinal)
                            ? "Cancelled"
                            : "Ready";
                await using var updateCommand = new NpgsqlCommand(
                    "UPDATE spike_execution_steps SET status = @status, updated_at = @now WHERE execution_id = @execution_id AND node_id = @node_id AND status = 'Pending'",
                    connection,
                    transaction);
                updateCommand.Parameters.AddWithValue("status", newStatus);
                updateCommand.Parameters.AddWithValue("now", now);
                updateCommand.Parameters.AddWithValue("execution_id", executionId);
                updateCommand.Parameters.AddWithValue("node_id", node.Id);
                changed |= await updateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
            }
            if (!changed)
                break;
        } while (true);

        statuses = await ReadStatusesAsync(connection, transaction, executionId, cancellationToken).ConfigureAwait(false);
        var runStatus = statuses.Values.Contains("Unknown", StringComparer.Ordinal)
            ? RunStatus.WaitingUnknown
            : statuses.Values.Contains("Failed", StringComparer.Ordinal)
                ? RunStatus.Failed
                : statuses.Values.Contains("Cancelled", StringComparer.Ordinal)
                    ? RunStatus.Cancelled
                    : statuses.Values.All(IsTerminal)
                        ? RunStatus.Completed
                        : statuses.Values.Any(value => value is "Ready" or "Running")
                            ? RunStatus.Running
                            : RunStatus.Waiting;
        await using var runCommand = new NpgsqlCommand(
            "UPDATE spike_executions SET status = @status, updated_at = @now WHERE execution_id = @execution_id",
            connection,
            transaction);
        runCommand.Parameters.AddWithValue("status", runStatus.ToString());
        runCommand.Parameters.AddWithValue("now", now);
        runCommand.Parameters.AddWithValue("execution_id", executionId);
        await runCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Dictionary<string, string>> ReadStatusesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid executionId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT node_id, status FROM spike_execution_steps WHERE execution_id = @execution_id",
            connection,
            transaction);
        command.Parameters.AddWithValue("execution_id", executionId);
        var statuses = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            statuses[reader.GetString(0)] = reader.GetString(1);
        return statuses;
    }

    private static async Task<Dictionary<string, JsonElement>> ReadOutputsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid executionId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT node_id, output::text FROM spike_execution_steps WHERE execution_id = @execution_id AND status = 'Succeeded' AND output IS NOT NULL",
            connection,
            transaction);
        command.Parameters.AddWithValue("execution_id", executionId);
        var outputs = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            outputs[reader.GetString(0)] = ParseJson(reader.GetString(1));
        return outputs;
    }

    private static bool IsTerminal(string status) => status is "Succeeded" or "Failed" or "Skipped" or "Cancelled";

    private static JsonElement ParseJson(string value) => JsonDocument.Parse(value).RootElement.Clone();

    private static void AddJsonb(NpgsqlCommand command, string name, string value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = value });

    private static void AddClaimParameters(NpgsqlCommand command, ClaimedSpikeStep claim)
    {
        command.Parameters.AddWithValue("execution_id", claim.ExecutionId);
        command.Parameters.AddWithValue("node_id", claim.NodeId);
        command.Parameters.AddWithValue("worker_id", claim.WorkerId);
        command.Parameters.AddWithValue("fencing_token", claim.FencingToken);
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();
}
