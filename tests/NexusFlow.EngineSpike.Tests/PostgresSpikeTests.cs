using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NexusFlow.Domain;

namespace NexusFlow.EngineSpike.Tests;

[TestClass]
public sealed class PostgresSpikeTests
{
    [TestMethod]
    public async Task ExternalCallRecoveryUsesIdempotencyAndFencing()
    {
        RequireDockerSpikeOptIn();
        await using var store = new PostgresSpikeStore(GetConnectionString());
        await store.InitializeAsync();

        var tenantId = Guid.NewGuid();
        var input = JsonDocument.Parse("{\"value\":1}").RootElement.Clone();
        var idempotent = await store.CreateExecutionAsync(tenantId, Workflow("PUT"), input);
        var trigger = await store.ClaimNextAsync("worker-a", TimeSpan.FromSeconds(2));
        Assert.IsNotNull(trigger);
        Assert.AreEqual("trigger", trigger.NodeId);
        Assert.IsTrue(await store.CompleteStepAsync(trigger, input));

        var staleClaim = await store.ClaimNextAsync("worker-a", TimeSpan.FromMilliseconds(100));
        Assert.IsNotNull(staleClaim);
        Assert.AreEqual("request", staleClaim.NodeId);
        Assert.IsTrue(await store.MarkExternalIntentAsync(staleClaim));
        await Task.Delay(150);
        var recoveredClaim = await store.ClaimNextAsync("worker-b", TimeSpan.FromSeconds(2));
        Assert.IsNotNull(recoveredClaim);
        Assert.AreEqual("request", recoveredClaim.NodeId);
        Assert.IsTrue(recoveredClaim.IsIdempotent);
        Assert.AreEqual(staleClaim.IdempotencyKey, recoveredClaim.IdempotencyKey);
        Assert.IsTrue(recoveredClaim.FencingToken > staleClaim.FencingToken);
        Assert.IsFalse(await store.CompleteStepAsync(staleClaim, input), "A stale worker must not write after recovery.");
        Assert.IsTrue(await store.CompleteStepAsync(recoveredClaim, input));
        var end = await store.ClaimNextAsync("worker-b", TimeSpan.FromSeconds(2));
        Assert.IsNotNull(end);
        Assert.AreEqual("end", end.NodeId);
        Assert.IsTrue(await store.CompleteStepAsync(end, input));
        Assert.AreEqual(RunStatus.Completed, await store.GetExecutionStatusAsync(idempotent.ExecutionId));

        var ambiguous = await store.CreateExecutionAsync(tenantId, Workflow("POST"), input);
        trigger = await store.ClaimNextAsync("worker-a", TimeSpan.FromSeconds(2));
        Assert.IsNotNull(trigger);
        Assert.IsTrue(await store.CompleteStepAsync(trigger, input));
        var postClaim = await store.ClaimNextAsync("worker-a", TimeSpan.FromMilliseconds(100));
        Assert.IsNotNull(postClaim);
        Assert.IsTrue(await store.MarkExternalIntentAsync(postClaim));
        await Task.Delay(150);
        Assert.IsNull(await store.ClaimNextAsync("worker-b", TimeSpan.FromSeconds(2)));
        Assert.AreEqual(StepStatus.Unknown,
            (await store.GetStepsAsync(ambiguous.ExecutionId)).Single(step => step.NodeId == "request").Status);
        Assert.AreEqual(RunStatus.WaitingUnknown, await store.GetExecutionStatusAsync(ambiguous.ExecutionId));
    }

    [TestMethod]
    public async Task FairClaimAllowsOtherTenantToProgress()
    {
        RequireDockerSpikeOptIn();
        await using var store = new PostgresSpikeStore(GetConnectionString());
        await store.InitializeAsync();

        var input = JsonDocument.Parse("{}").RootElement.Clone();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        await store.CreateExecutionAsync(tenantA, Workflow("GET"), input);
        await store.CreateExecutionAsync(tenantA, Workflow("GET"), input);
        await store.CreateExecutionAsync(tenantB, Workflow("GET"), input);

        var first = await store.ClaimNextAsync("worker-a", TimeSpan.FromSeconds(5));
        var second = await store.ClaimNextAsync("worker-b", TimeSpan.FromSeconds(5));
        Assert.IsNotNull(first);
        Assert.IsNotNull(second);
        Assert.AreNotEqual(first.TenantId, second.TenantId,
            "A tenant with queued work must progress before a tenant receives a second claim.");
        Assert.IsTrue(await store.CompleteStepAsync(first, first.Input));
        Assert.IsTrue(await store.CompleteStepAsync(second, second.Input));
        while (await store.ClaimNextAsync("worker-drain", TimeSpan.FromSeconds(5)) is { } claim)
            Assert.IsTrue(await store.CompleteStepAsync(claim, claim.Input));
    }

    private static void RequireDockerSpikeOptIn()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NEXUSFLOW_POSTGRES_CONNECTION_STRING")))
            Assert.Inconclusive("Set NEXUSFLOW_POSTGRES_CONNECTION_STRING to run PostgreSQL integration scenarios.");
    }

    private static string GetConnectionString() =>
        Environment.GetEnvironmentVariable("NEXUSFLOW_POSTGRES_CONNECTION_STRING")!;

    private static WorkflowDefinition Workflow(string method) => new(1, "spike",
        [
            new("trigger", "ManualTrigger", new Dictionary<string, object?>()),
            new("request", "HttpRequest", new Dictionary<string, object?> { ["method"] = method }),
            new("end", "End", new Dictionary<string, object?>())
        ],
        [new("trigger", "request"), new("request", "end")]);
}
