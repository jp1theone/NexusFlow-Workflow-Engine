using NexusFlow.NodeRegistry;

namespace NexusFlow.Api.NodeTypes;

public static class NodeTypeEndpoints
{
    public static IEndpointRouteBuilder MapNodeTypeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/v1/node-types", (INodeRegistry registry) => Results.Ok(registry.GetAll()))
            .WithName("ListNodeTypes")
            .WithTags("Node types")
            .RequireAuthorization();
        return endpoints;
    }
}
