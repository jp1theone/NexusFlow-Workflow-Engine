using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NexusFlow.Domain;
using NexusFlow.ExecutionCore;

namespace NexusFlow.EngineSpike.Tests;

[TestClass]
public sealed class ExecutionCoreTests
{
    [TestMethod]
    public async Task ForEachPreservesOrderAndCapsConcurrency()
    {
        var items = Enumerable.Range(0, 100).Select(value => JsonSerializer.SerializeToElement(value)).ToArray();
        var result = await ForEachExecutor.ExecuteAsync(items, 100, 5,
            async (item, _, token) =>
            {
                await Task.Delay(2, token);
                return item;
            });

        Assert.AreEqual(100, result.Items.Length);
        Assert.IsTrue(result.MaximumObservedConcurrency <= 5);
        Assert.IsTrue(result.MaximumObservedConcurrency > 1);
        CollectionAssert.AreEqual(items.Select(item => item.GetInt32()).ToArray(),
            result.Items.Select(item => item.GetInt32()).ToArray());
    }

    [TestMethod]
    public void NonIdempotentHttpMethodsAreNotRetrySafeAfterSend()
    {
        foreach (var method in new[] { "POST", "PATCH" })
            Assert.IsFalse(HttpMethodIdempotency.IsIdempotent(method));
        foreach (var method in new[] { "GET", "HEAD", "OPTIONS", "TRACE", "PUT", "DELETE" })
            Assert.IsTrue(HttpMethodIdempotency.IsIdempotent(method));
        Assert.IsTrue(HttpMethodIdempotency.IsIdempotent("POST", destinationHonorsIdempotencyKey: true));
    }

    [TestMethod]
    public void UnknownIsNotTerminalForActivation()
    {
        Assert.AreEqual(StepStatus.Pending,
            NodeActivationPolicy.Evaluate(false, [StepStatus.Unknown]));
        Assert.AreEqual(StepStatus.Skipped,
            NodeActivationPolicy.Evaluate(false, [StepStatus.Skipped, StepStatus.Skipped]));
    }
}
