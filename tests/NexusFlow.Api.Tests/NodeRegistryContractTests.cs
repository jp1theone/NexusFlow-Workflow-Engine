using Microsoft.VisualStudio.TestTools.UnitTesting;
using NexusFlow.NodeRegistry;

namespace NexusFlow.Api.Tests;

[TestClass]
public sealed class NodeRegistryContractTests
{
    private readonly INodeRegistry _registry = new BuiltInNodeRegistry();

    [TestMethod]
    public void EveryBuiltInNodeHasAUniqueVersionAndDraft202012Schema()
    {
        var descriptors = _registry.GetAll();
        Assert.AreEqual(9, descriptors.Count);
        Assert.AreEqual(descriptors.Count, descriptors.Select(node => node.NodeType).Distinct(StringComparer.Ordinal).Count());

        foreach (var descriptor in descriptors)
        {
            Assert.AreEqual("1.0", descriptor.NodeVersion);
            Assert.AreEqual("https://json-schema.org/draft/2020-12/schema",
                descriptor.ConfigSchema.GetProperty("$schema").GetString());
            Assert.AreEqual("object", descriptor.ConfigSchema.GetProperty("type").GetString());
        }
    }

    [TestMethod]
    public void ConditionAndContinuePortsAreDeclaredByTheRegistry()
    {
        var condition = _registry.Find("Condition", "1.0");

        Assert.IsNotNull(condition);
        CollectionAssert.AreEquivalent(
            new[] { "true", "false", "onError" },
            condition.OutputPorts.Select(port => port.Name).ToArray());
        Assert.IsNull(_registry.Find("Condition", "2.0"));
    }

    [TestMethod]
    public void HttpIdempotencyAndForEachLimitsMatchTheNodeContract()
    {
        var http = _registry.Find("HttpRequest");
        var forEach = _registry.Find("ForEach");

        Assert.IsNotNull(http?.Idempotency);
        CollectionAssert.AreEquivalent(
            new[] { "GET", "HEAD", "OPTIONS", "TRACE", "PUT", "DELETE" },
            http.Idempotency.IdempotentHttpMethods.ToArray());
        CollectionAssert.AreEquivalent(new[] { "POST", "PATCH" }, http.Idempotency.NonIdempotentHttpMethods.ToArray());
        Assert.IsNotNull(forEach);
        Assert.IsFalse(forEach.ConfigSchema.GetProperty("properties").TryGetProperty("bodyNodeCount", out _));
        Assert.AreEqual(1000, forEach.ConfigSchema.GetProperty("properties").GetProperty("maxItems").GetProperty("maximum").GetInt32());
    }
}
