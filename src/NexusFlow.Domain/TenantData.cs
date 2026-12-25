namespace NexusFlow.Domain;

public enum TenantMemberStatus
{
    Invited,
    Active,
    Disabled
}

public enum TenantMemberRole
{
    Owner,
    Admin,
    Builder,
    Operator,
    Viewer
}

public sealed record Tenant(Guid TenantId, string DisplayName, DateTimeOffset CreatedAt);

public sealed record TenantMembership(
    Guid TenantId,
    string SubjectId,
    TenantMemberRole Role,
    TenantMemberStatus Status,
    DateTimeOffset CreatedAt);

public sealed record PlanLimits(
    Guid TenantId,
    int MaxConcurrentExecutions,
    int MaxExecutionsPerDay,
    int MaxStepsPerExecution,
    long MaxPayloadBytes,
    long MaxStorageBytes,
    int LogRetentionDays,
    int ResultRetentionDays,
    int EventDeduplicationWindowSeconds,
    int EventDeduplicationRetentionSeconds,
    DateTimeOffset UpdatedAt);

public sealed record WorkflowDraft(
    Guid TenantId,
    Guid WorkflowId,
    string Name,
    string DefinitionJson,
    long DraftEtag,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record WorkflowVersion(
    Guid TenantId,
    Guid WorkflowId,
    int VersionNumber,
    string Status,
    string DefinitionJson,
    string ContentHash,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt);

public sealed record ExecutionRecord(
    Guid TenantId,
    Guid ExecutionId,
    Guid WorkflowId,
    int WorkflowVersionNumber,
    RunStatus Status,
    string TriggerType,
    string TriggerInputJson,
    DateTimeOffset DeadlineAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ExecutionStepRecord(
    Guid TenantId,
    Guid ExecutionId,
    string NodeId,
    StepStatus Status,
    DateTimeOffset RunAt,
    int Attempt,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    long FencingToken,
    DateTimeOffset? SideEffectStartedAt,
    bool IsIdempotent,
    string? ExternalIdempotencyKey,
    string? InputJson,
    string? OutputJson,
    DateTimeOffset UpdatedAt);

public sealed record IdempotencyKeyRecord(
    Guid TenantId,
    byte[] KeyHash,
    byte[] BodyHash,
    Guid ResourceId,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt);
