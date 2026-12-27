using System.Reflection;
using System.Text.Json;

namespace NexusFlow.NodeRegistry;

public sealed class BuiltInNodeRegistry : INodeRegistry
{
    public const string CurrentNodeVersion = "1.0";
    private static readonly NodeRetryPolicyDescriptor DefaultRetry = new(3, "exponential", true, true);
    private static readonly NodePortDescriptor DefaultInput = new("input", "Input", "Incoming workflow data.");
    private static readonly NodePortDescriptor DefaultOutput = new("output", "Output", "Outgoing workflow data.");
    private static readonly NodePortDescriptor ErrorOutput = new("onError", "On error", "Activated when ErrorPolicy is Continue.");
    private static readonly NodeIdempotencyDescriptor HttpIdempotency = new(
        "ByHttpMethod",
        ["GET", "HEAD", "OPTIONS", "TRACE", "PUT", "DELETE"],
        ["POST", "PATCH"],
        "POST and PATCH are non-idempotent unless the destination guarantees a stable idempotency key or natural key.");

    private readonly IReadOnlyList<NodeDescriptor> _nodes =
    [
        Create("ManualTrigger", "Manual trigger", "Triggers", "ManualTrigger.schema.json", [], [DefaultOutput], null, null, null, false,
            ["The trigger input is validated against the inputSchema in its configuration when supplied."]),
        Create("WebhookTrigger", "Webhook trigger", "Triggers", "WebhookTrigger.schema.json", [], [DefaultOutput], null, null, null, false,
            ["The registered webhook endpoint selects the workflow version; endpoint secrets are not node configuration."]),
        Create("Condition", "Condition", "Logic", "Condition.schema.json", [DefaultInput],
            [new("true", "True", "Condition evaluated to true."), new("false", "False", "Condition evaluated to false."), ErrorOutput],
            30, DefaultRetry, null, false, ["Exactly one of true or false is activated after successful evaluation."]),
        Create("Transform", "Transform", "Data", "Transform.schema.json", [DefaultInput], [DefaultOutput, ErrorOutput], 30, DefaultRetry, null, false,
            ["Transform expressions are evaluated by the configured expression engine; arbitrary client code is not accepted."]),
        Create("ForEach", "For each", "Logic", "ForEach.schema.json", [DefaultInput], [DefaultOutput, ErrorOutput], 30, DefaultRetry, null, false,
            ["The expanded step count is maxItems multiplied by the number of nodes in the body graph and must not exceed 5000 per execution.", "Body node count is derived from the workflow graph; it is not user-supplied config.", "maxConcurrency is at most 20."]),
        Create("Merge", "Merge", "Logic", "Merge.schema.json", [DefaultInput], [DefaultOutput, ErrorOutput], 30, DefaultRetry, null, false,
            ["All waits for activated branches to become terminal; skipped branches do not block it.", "If every incoming branch is skipped, Merge is skipped."]),
        Create("Delay", "Delay", "Control", "Delay.schema.json", [DefaultInput], [DefaultOutput, ErrorOutput], null, null, null, false,
            ["Delay duration is at most 86400 seconds in the MVP."]),
        Create("HttpRequest", "HTTP request", "Integrations", "HttpRequest.schema.json", [DefaultInput], [DefaultOutput, ErrorOutput], 30, DefaultRetry, HttpIdempotency, true,
            ["Only HTTP and HTTPS are supported; SSRF protections are enforced by the HTTP executor.", "An ambiguous result after sending a non-idempotent request is Unknown and is not retried automatically."]),
        Create("End", "End", "Control", "End.schema.json", [DefaultInput], [], null, null, null, false,
            ["At least one End must be reachable from an active trigger path."])
    ];

    public IReadOnlyList<NodeDescriptor> GetAll() => _nodes;

    public NodeDescriptor? Find(string nodeType, string? nodeVersion = null) =>
        _nodes.FirstOrDefault(node => string.Equals(node.NodeType, nodeType, StringComparison.Ordinal)
            && (nodeVersion is null || string.Equals(node.NodeVersion, nodeVersion, StringComparison.Ordinal)));

    private static NodeDescriptor Create(
        string nodeType,
        string displayName,
        string category,
        string schemaFile,
        IReadOnlyList<NodePortDescriptor> inputPorts,
        IReadOnlyList<NodePortDescriptor> outputPorts,
        int? timeoutSeconds,
        NodeRetryPolicyDescriptor? retryPolicy,
        NodeIdempotencyDescriptor? idempotency,
        bool hasSideEffects,
        IReadOnlyList<string> validationRules)
    {
        var resourceName = $"NexusFlow.NodeRegistry.Schemas.{schemaFile}";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded node schema '{schemaFile}'.");
        using var document = JsonDocument.Parse(stream);
        return new NodeDescriptor(nodeType, CurrentNodeVersion, displayName, category, document.RootElement.Clone(),
            inputPorts, outputPorts, timeoutSeconds, retryPolicy, idempotency, hasSideEffects, validationRules);
    }
}
