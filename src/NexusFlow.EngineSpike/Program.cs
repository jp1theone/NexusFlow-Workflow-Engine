using System.Text.Json;
using NexusFlow.Domain;
using NexusFlow.EngineSpike;

var connectionString = Environment.GetEnvironmentVariable("NEXUSFLOW_POSTGRES_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("Set NEXUSFLOW_POSTGRES_CONNECTION_STRING to run the local spike host.");
    return 2;
}

await using var store = new PostgresSpikeStore(connectionString);
await store.InitializeAsync();

var workflow = new WorkflowDefinition(1, "sprint-2-demo",
    [
        new("trigger", "ManualTrigger", new Dictionary<string, object?>()),
        new("transform", "Transform", new Dictionary<string, object?>()),
        new("end", "End", new Dictionary<string, object?>())
    ],
    [new("trigger", "transform"), new("transform", "end")]);
var input = JsonDocument.Parse("{\"message\":\"durable execution\"}").RootElement.Clone();
var tenantId = Guid.TryParse(Environment.GetEnvironmentVariable("NEXUSFLOW_SPIKE_TENANT_ID"), out var configuredTenant)
    ? configuredTenant
    : Guid.NewGuid();
var execution = await store.CreateExecutionAsync(tenantId, workflow, input);
Console.WriteLine($"Created {execution.ExecutionId} for tenant {tenantId}.");

var worker = new SpikeWorker(store, $"demo-{Environment.MachineName}", new InMemoryIdempotentExternalCall());
while (await worker.RunOneAsync())
{
}

Console.WriteLine($"Execution status: {await store.GetExecutionStatusAsync(execution.ExecutionId)}");
return 0;
