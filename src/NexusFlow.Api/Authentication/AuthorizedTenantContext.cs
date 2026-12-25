using NexusFlow.Persistence;

namespace NexusFlow.Api.Authentication;

public sealed record AuthorizedTenantContext(Guid TenantId, string SubjectId, TenantRole Role);

public static class HttpContextTenantExtensions
{
    public static AuthorizedTenantContext? GetAuthorizedTenant(this HttpContext context) =>
        context.Items.TryGetValue(typeof(AuthorizedTenantContext), out var value)
            ? value as AuthorizedTenantContext
            : null;
}
