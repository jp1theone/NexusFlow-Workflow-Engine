using System.Diagnostics;
using System.Text.Json;
using NexusFlow.Domain;
using NexusFlow.EngineSpike;

const string connectionVariable = "NEXUSFLOW_POSTGRES_CONNECTION_STRING";
var connectionString = Environment.GetEnvironmentVariable(connectionVariable);
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine($"Set {connectionVariable} to an isolated Sprint 2 test database.");
    return 2;
}

if (args is ["hold-after-intent", var executionId, var leaseText, var workerId])
    return await HoldDuringExternalCallAsync(connectionString, Guid.Parse(executionId),
        TimeSpan.FromMilliseconds(int.Parse(leaseText)), workerId);

if (args is not ["run"])
{
    Console.Error.WriteLine("Usage: dotnet run --project tools/NexusFlow.SprintHarness -- run");
    return 2;
}

await using var store = new PostgresSpikeStore(connectionString);
await store.InitializeAsync();
await VerifyTwoTenantLoadAsync(store);
await VerifyProcessCrashRecoveryAsync(store, connectionString, "PUT", isIdempotent: true);
await VerifyProcessCrashRecoveryAsync(store, connectionString, "POST", isIdempotent: false);
Console.WriteLine("Sprint 2 harness passed: two-tenant load and process-crash recovery.");
return 0;

static async Task VerifyTwoTenantLoadAsync(PostgresSpikeStore store)
{
    var tenantA = Guid.NewGuid();
    var tenantB = Guid.NewGuid();
    var input = JsonDocument.Parse("{\"scenario\":\"two-tenant-load\"}").RootElement.Clone();
    var workflow = LinearWorkflow();

    for (var index = 0; index < 25; index++)
        await store.CreateExecutionAsync(tenantA, workflow, input);
    for (var index = 0; index < 10; index++)
        await store.CreateExecutionAsync(tenantB, workflow, input);

    var firstTenantBClaim = -1;
    var workerId = $"load-{Guid.NewGuid():N}";
    var claims = 0;
    while (true)
    {
        var claim = await store.ClaimNextAsync(workerId, TimeSpan.FromSeconds(5));
        if (claim is null)
            break;
        claims++;
        if (claim.TenantId == tenantB && firstTenantBClaim < 0)
            firstTenantBClaim = claims;
        if (!await store.CompleteStepAsync(claim, claim.Input))
            throw new InvalidOperationException("A current load claim failed its fenced completion.");
    }

    if (firstTenantBClaim == -1 || firstTenantBClaim > 2 || claims != 105)
        throw new InvalidOperationException("Expected both tenants' queued workflow steps to complete.");
    Console.WriteLine($"Two-tenant load passed: 25 workflows for tenant A, 10 for tenant B, {claims} step claims.");
}

static async Task VerifyProcessCrashRecoveryAsync(
    PostgresSpikeStore store,
    string connectionString,
    string method,
    bool isIdempotent)
{
    var tenantId = Guid.NewGuid();
    var input = JsonDocument.Parse("{\"scenario\":\"process-crash\"}").RootElement.Clone();
    var execution = await store.CreateExecutionAsync(tenantId, HttpWorkflow(method), input);
    const int leaseMilliseconds = 1_000;
    using var child = StartChild(connectionString, execution.ExecutionId, leaseMilliseconds);
    var signal = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
    if (signal is null || !signal.StartsWith("IN_FLIGHT:", StringComparison.Ordinal))
        throw new InvalidOperationException("Child process did not reach the simulated external call.");

    var staleStep = await WaitForHttpStepAsync(store, execution.ExecutionId);
    child.Kill(entireProcessTree: true);
    await child.WaitForExitAsync();
    await Task.Delay(leaseMilliseconds + 250);

    var recovered = await store.ClaimNextAsync($"recovery-{Guid.NewGuid():N}", TimeSpan.FromSeconds(5));
    if (isIdempotent)
    {
        if (recovered is null || recovered.NodeId != "request" || !recovered.IsIdempotent
            || recovered.IdempotencyKey != signal["IN_FLIGHT:".Length..]
            || recovered.FencingToken <= staleStep.FencingToken)
            throw new InvalidOperationException("PUT recovery did not preserve its key and advance the fencing token.");

        if (!await store.CompleteStepAsync(recovered, input))
            throw new InvalidOperationException("Recovered PUT claim could not complete.");
        var finisher = new SpikeWorker(store, $"finish-{Guid.NewGuid():N}", new InMemoryIdempotentExternalCall());
        while (await finisher.RunOneAsync()) { }
        if (await store.GetExecutionStatusAsync(execution.ExecutionId) != RunStatus.Completed)
            throw new InvalidOperationException("Recovered PUT workflow did not reach Completed.");
    }
    else
    {
        var steps = await store.GetStepsAsync(execution.ExecutionId);
        if (recovered is not null || steps.Single(step => step.NodeId == "request").Status != StepStatus.Unknown
            || await store.GetExecutionStatusAsync(execution.ExecutionId) != RunStatus.WaitingUnknown)
            throw new InvalidOperationException("Ambiguous POST recovery must become Unknown without a new claim.");
    }

    Console.WriteLine($"Process crash passed for {method}: { (isIdempotent ? "same key reclaimed" : "step marked Unknown") }.");
}

static Process StartChild(string connectionString, Guid executionId, int leaseMilliseconds)
{
    var process = new Process
    {
        StartInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        }
    };
    process.StartInfo.ArgumentList.Add(System.Reflection.Assembly.GetEntryAssembly()!.Location);
    process.StartInfo.ArgumentList.Add("hold-after-intent");
    process.StartInfo.ArgumentList.Add(executionId.ToString());
    process.StartInfo.ArgumentList.Add(leaseMilliseconds.ToString());
    process.StartInfo.ArgumentList.Add($"crash-{Guid.NewGuid():N}");
    process.StartInfo.Environment[connectionVariable] = connectionString;
    process.Start();
    return process;
}

static async Task<int> HoldDuringExternalCallAsync(
    string connectionString,
    Guid executionId,
    TimeSpan lease,
    string workerId)
{
    await using var store = new PostgresSpikeStore(connectionString);
    while (true)
    {
        var claim = await store.ClaimNextAsync(workerId, lease);
        if (claim is null)
            throw new InvalidOperationException("No step was available to drive the child workflow.");
        if (claim.NodeType != "HttpRequest")
        {
            if (!await store.CompleteStepAsync(claim, claim.Input))
                throw new InvalidOperationException("A current child claim failed its fenced completion.");
            continue;
        }

        if (!await store.MarkExternalIntentAsync(claim))
            throw new InvalidOperationException("The child lost its lease before the external call.");
        await new BlockingExternalCall().SendAsync(
            claim.IdempotencyKey ?? throw new InvalidOperationException("HTTP step has no idempotency key."),
            claim.Input,
            CancellationToken.None);
        return 0;
    }
}

static async Task<SpikeStepSnapshot> WaitForHttpStepAsync(PostgresSpikeStore store, Guid executionId)
{
    var limit = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
    while (DateTimeOffset.UtcNow < limit)
    {
        var step = (await store.GetStepsAsync(executionId)).Single(item => item.NodeId == "request");
        if (step.Status == StepStatus.Running && step.FencingToken > 0)
            return step;
        await Task.Delay(50);
    }
    throw new TimeoutException("HTTP step did not enter Running state.");
}

static WorkflowDefinition LinearWorkflow() => new(1, "sprint-2-linear",
    [new("trigger", "ManualTrigger", new Dictionary<string, object?>()),
     new("transform", "Transform", new Dictionary<string, object?>()),
     new("end", "End", new Dictionary<string, object?>())],
    [new("trigger", "transform"), new("transform", "end")]);

static WorkflowDefinition HttpWorkflow(string method) => new(1, "sprint-2-crash",
    [new("trigger", "ManualTrigger", new Dictionary<string, object?>()),
     new("request", "HttpRequest", new Dictionary<string, object?> { ["method"] = method }),
     new("end", "End", new Dictionary<string, object?>())],
    [new("trigger", "request"), new("request", "end")]);

sealed class BlockingExternalCall : ISpikeExternalCall
{
    public async ValueTask<JsonElement> SendAsync(string idempotencyKey, JsonElement input, CancellationToken cancellationToken)
    {
        Console.WriteLine($"IN_FLIGHT:{idempotencyKey}");
        await Console.Out.FlushAsync(cancellationToken);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return input;
    }
}
