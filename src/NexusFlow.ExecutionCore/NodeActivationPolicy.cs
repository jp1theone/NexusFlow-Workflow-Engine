using NexusFlow.Domain;

namespace NexusFlow.ExecutionCore;

/// <summary>Determines readiness from persisted upstream outcomes; it performs no I/O.</summary>
public static class NodeActivationPolicy
{
    public static StepStatus Evaluate(bool isRoot, IReadOnlyList<StepStatus> incomingStatuses)
    {
        ArgumentNullException.ThrowIfNull(incomingStatuses);
        if (isRoot)
            return StepStatus.Ready;
        if (incomingStatuses.Count == 0 || incomingStatuses.Any(status => !IsTerminal(status)))
            return StepStatus.Pending;
        if (incomingStatuses.Contains(StepStatus.Cancelled))
            return StepStatus.Cancelled;
        if (incomingStatuses.Contains(StepStatus.Failed))
            return StepStatus.Failed;
        return incomingStatuses.All(status => status == StepStatus.Skipped)
            ? StepStatus.Skipped
            : StepStatus.Ready;
    }

    private static bool IsTerminal(StepStatus status) => status is
        StepStatus.Succeeded or StepStatus.Failed or StepStatus.Skipped or StepStatus.Cancelled;
}
