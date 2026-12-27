using System.Security.Claims;
using NexusFlow.Persistence;

namespace NexusFlow.Api.Authentication;

public sealed class TenantMembershipMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, TenantMembershipRepository memberships)
    {
        if (!context.Request.Path.StartsWithSegments("/api/v1"))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        // The authenticated node catalog is global metadata and does not operate on tenant data.
        if (HttpMethods.IsGet(context.Request.Method)
            && string.Equals(context.Request.Path.Value, "/api/v1/node-types", StringComparison.OrdinalIgnoreCase))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            await Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "A valid access token is required.")
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (!Guid.TryParse(context.Request.Headers["X-Tenant-Id"].FirstOrDefault(), out var tenantId))
        {
            await Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "A valid X-Tenant-Id header is required.")
                .ExecuteAsync(context)
                .ConfigureAwait(false);
            return;
        }

        var subjectId = context.User.FindFirstValue("sub")
                        ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(subjectId))
        {
            await Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The access token has no subject.")
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        var role = await memberships.FindActiveRoleAsync(tenantId, subjectId, context.RequestAborted)
            .ConfigureAwait(false);
        if (role is null)
        {
            await Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The user is not an active member of this tenant.")
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        context.Items[typeof(AuthorizedTenantContext)] = new AuthorizedTenantContext(tenantId, subjectId, role.Value);
        await next(context).ConfigureAwait(false);
    }
}
