using System.Text.Json;
using NexusFlow.Domain;

namespace NexusFlow.EngineSpike;

public sealed record SpikeExecutionCreated(Guid ExecutionId, Guid TenantId, RunStatus Status);

public sealed record ClaimedSpikeStep(
    Guid ExecutionId,
    Guid TenantId,
    string NodeId,
    string NodeType,
    JsonElement Config,
    JsonElement Input,
    JsonElement TriggerInput,
    WorkflowDefinition Workflow,
    string WorkerId,
    long FencingToken,
    DateTimeOffset LeaseExpiresAt,
    string? IdempotencyKey,
    bool IsIdempotent);

public sealed record SpikeStepSnapshot(
    string NodeId,
    string NodeType,
    StepStatus Status,
    int Attempt,
    long FencingToken,
    JsonElement? Output);

public interface ISpikeExternalCall
{
    ValueTask<JsonElement> SendAsync(
        string idempotencyKey,
        JsonElement input,
        CancellationToken cancellationToken);
}

public static class SpikeJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static JsonElement Clone(JsonElement element) =>
        JsonDocument.Parse(element.GetRawText()).RootElement.Clone();

    public static JsonElement FromObject<T>(T value) => JsonSerializer.SerializeToElement(value, Options);

    public static JsonElement ReadConfig(WorkflowNode node) => JsonSerializer.SerializeToElement(node.Config, Options);

    public static T? ReadConfigValue<T>(JsonElement config, string name)
    {
        if (!config.TryGetProperty(name, out var value))
            return default;
        try
        {
            return value.Deserialize<T>(Options);
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
