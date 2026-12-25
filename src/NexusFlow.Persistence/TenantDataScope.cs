namespace NexusFlow.Persistence;

/// <summary>
/// The authenticated subject and requested tenant are untrusted until membership is checked.
/// </summary>
public sealed record TenantDataScope(Guid TenantId, string SubjectId);

public enum TenantRole
{
    Owner,
    Admin,
    Builder,
    Operator,
    Viewer
}
