namespace NexusFlow.Scheduler;

public sealed record DueWorkClaim(Guid WorkId, DateTimeOffset RunAt, string LeaseOwner, DateTimeOffset LeaseUntil);

public static class DueWorkPolicy
{
    /// <summary>A scheduler may claim only unleased work whose persisted run_at is due.</summary>
    public static bool IsDue(DateTimeOffset runAt, DateTimeOffset now, DateTimeOffset? leaseUntil) =>
        runAt <= now && (leaseUntil is null || leaseUntil <= now);
}
