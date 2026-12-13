namespace NexusFlow.Domain;

public enum RunStatus
{
    Queued,
    Running,
    Waiting,
    Succeeded,
    Failed,
    Canceled,
    Unknown
}

public enum StepStatus
{
    Pending,
    Ready,
    Running,
    WaitingRetry,
    Succeeded,
    Failed,
    Skipped,
    Unknown
}

public sealed record StepOutcome(string NodeId, StepStatus Status, DateTimeOffset? RunAt = null);
