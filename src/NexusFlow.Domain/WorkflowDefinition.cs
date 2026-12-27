namespace NexusFlow.Domain;

public sealed record WorkflowDefinition(
    int SchemaVersion,
    string Name,
    IReadOnlyList<WorkflowNode> Nodes,
    IReadOnlyList<WorkflowEdge> Edges);

public sealed record WorkflowNode(string Id, string Type, IReadOnlyDictionary<string, object?> Config, string? Version = null);

public sealed record WorkflowEdge(string From, string To, string? FromPort = null, string? ToPort = null);
