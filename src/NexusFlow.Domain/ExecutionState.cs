namespace NexusFlow.Domain;

public enum RunStatus
{
    Queued,
    Running,
    Waiting,
    WaitingUnknown,
    Completed,
    Failed,
    TimedOut,
    Cancelled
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
    Unknown,
    Cancelled
}

public sealed record StepOutcome(string NodeId, StepStatus Status, DateTimeOffset? RunAt = null);
