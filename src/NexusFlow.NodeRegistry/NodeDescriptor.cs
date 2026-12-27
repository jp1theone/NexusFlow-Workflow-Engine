using System.Text.Json;

namespace NexusFlow.NodeRegistry;

public sealed record NodePortDescriptor(string Name, string DisplayName, string Description);

public sealed record NodeRetryPolicyDescriptor(
    int MaxAttempts,
    string Backoff,
    bool Jitter,
    bool HonorsRetryAfter);

public sealed record NodeIdempotencyDescriptor(
    string Strategy,
    IReadOnlyList<string> IdempotentHttpMethods,
    IReadOnlyList<string> NonIdempotentHttpMethods,
    string Description);

public sealed record NodeDescriptor(
    string NodeType,
    string NodeVersion,
    string DisplayName,
    string Category,
    JsonElement ConfigSchema,
    IReadOnlyList<NodePortDescriptor> InputPorts,
    IReadOnlyList<NodePortDescriptor> OutputPorts,
    int? DefaultTimeoutSeconds,
    NodeRetryPolicyDescriptor? DefaultRetryPolicy,
    NodeIdempotencyDescriptor? Idempotency,
    bool HasSideEffects,
    IReadOnlyList<string> ValidationRules);
