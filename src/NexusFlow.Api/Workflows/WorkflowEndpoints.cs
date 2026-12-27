using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using NexusFlow.Api.Authentication;
using NexusFlow.Domain;
using NexusFlow.Persistence;

namespace NexusFlow.Api.Workflows;

public static class WorkflowEndpoints
{
    private static readonly JsonSerializerOptions DefinitionOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false
    };
    private static readonly HashSet<string> NodeTypes = new(StringComparer.Ordinal)
    {
        "ManualTrigger", "WebhookTrigger", "Condition", "Transform", "ForEach",
        "Merge", "Delay", "HttpRequest", "End"
    };

    public static void MapWorkflowEndpoints(this WebApplication app)
    {
        app.MapGet("/api/tenants", async (HttpContext context, WorkflowRepository repository, CancellationToken ct) =>
        {
            var subject = context.User.FindFirstValue("sub") ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(subject))
                return Results.Problem(statusCode: 403, title: "The access token has no subject.");
            var tenants = await repository.ListTenantsAsync(subject, ct);
            return Results.Ok(tenants.Select(t => new { t.TenantId, t.DisplayName, Role = t.Role.ToString() }));
        }).RequireAuthorization();

        var routes = app.MapGroup("/api/v1/workflows").RequireAuthorization();
        routes.MapGet("", List);
        routes.MapPost("", Create);
        routes.MapGet("/{id:guid}", Get);
        routes.MapPut("/{id:guid}/draft", Update);
    }

    private static TenantDataScope Scope(HttpContext context)
    {
        var tenant = context.GetAuthorizedTenant()
            ?? throw new UnauthorizedAccessException("An authorized tenant is required.");
        return new(tenant.TenantId, tenant.SubjectId);
    }

    private static bool CanWrite(HttpContext context) =>
        context.GetAuthorizedTenant()?.Role is TenantRole.Owner or TenantRole.Admin or TenantRole.Builder;

    private static async Task<IResult> List(HttpContext context, WorkflowRepository repository, CancellationToken ct)
    {
        var limitText = context.Request.Query["limit"].FirstOrDefault();
        var limit = 50;
        if (limitText is not null && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit)
            || limit is < 1 or > 100))
            return Results.Problem(statusCode: 400, title: "Limit must be between 1 and 100.");

        Guid? after = null;
        var cursor = context.Request.Query["cursor"].FirstOrDefault();
        if (cursor is not null)
        {
            if (!Guid.TryParseExact(cursor, "N", out var parsed))
                return Results.Problem(statusCode: 400, title: "Invalid cursor.");
            after = parsed;
        }
        var rows = await repository.ListAsync(Scope(context), after, limit + 1, ct);
        var items = rows.Take(limit).ToArray();
        var nextCursor = rows.Count > limit ? items[^1].WorkflowId.ToString("N") : null;
        return Results.Ok(new { items, nextCursor });
    }

    private static async Task<IResult> Get(Guid id, HttpContext context, WorkflowRepository repository, CancellationToken ct)
    {
        var item = await repository.GetAsync(Scope(context), id, ct);
        return item is null ? Results.NotFound() : Respond(context, item);
    }

    private static async Task<IResult> Create(HttpContext context, JsonElement definition,
        WorkflowRepository repository, CancellationToken ct)
    {
        if (!CanWrite(context)) return Results.Problem(statusCode: 403, title: "Workflow editing requires a builder role.");
        var error = Validate(definition, out var workflow);
        if (error is not null) return error;
        var item = await repository.CreateAsync(Scope(context), workflow!.Name, definition.GetRawText(), ct);
        return Respond(context, item, created: true);
    }

    private static async Task<IResult> Update(Guid id, HttpContext context, JsonElement definition,
        WorkflowRepository repository, CancellationToken ct)
    {
        if (!CanWrite(context)) return Results.Problem(statusCode: 403, title: "Workflow editing requires a builder role.");
        var header = context.Request.Headers.IfMatch.ToString();
        if (header.Length < 3 || header[0] != '"' || header[^1] != '"'
            || !long.TryParse(header[1..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var etag) || etag < 1)
            return Results.Problem(statusCode: 400, title: "A strong If-Match ETag is required.");
        var error = Validate(definition, out var workflow);
        if (error is not null) return error;
        var scope = Scope(context);
        var item = await repository.UpdateAsync(scope, id, etag, workflow!.Name, definition.GetRawText(), ct);
        if (item is not null) return Respond(context, item);
        return await repository.GetAsync(scope, id, ct) is null
            ? Results.NotFound()
            : Results.Problem(statusCode: 412, title: "The draft changed. Reload before saving.");
    }

    private static IResult Respond(HttpContext context, StoredWorkflow item, bool created = false)
    {
        context.Response.Headers.ETag = "\"" + item.Etag.ToString(CultureInfo.InvariantCulture) + "\"";
        var body = new { item.WorkflowId, item.Definition, item.CreatedAt, item.UpdatedAt };
        return created ? Results.Created("/api/v1/workflows/" + item.WorkflowId, body) : Results.Ok(body);
    }

    private static IResult? Validate(JsonElement json, out WorkflowDefinition? workflow)
    {
        workflow = null;
        try { workflow = json.Deserialize<WorkflowDefinition>(DefinitionOptions); }
        catch (JsonException) { }
        catch (InvalidOperationException) { }
        if (workflow is null || workflow.SchemaVersion != 1 || string.IsNullOrWhiteSpace(workflow.Name) || workflow.Name.Length > 200
            || workflow.Nodes is null || workflow.Nodes.Count is < 1 or > 200 || workflow.Edges is null || workflow.Edges.Count > 1000
            || workflow.Nodes.Any(n => n is null || string.IsNullOrWhiteSpace(n.Id) || n.Id.Length > 100
                || n.Type is null || !NodeTypes.Contains(n.Type) || n.Config is null)
            || workflow.Edges.Any(e => e is null || string.IsNullOrWhiteSpace(e.From) || string.IsNullOrWhiteSpace(e.To)))
            return Results.Problem(statusCode: 400, title: "Invalid workflow definition.");
        // Drafts may contain incomplete graphs; publication validation belongs to the validator endpoint.
        return null;
    }
}
