using NexusFlow.Domain;
using System.Text.Json;

namespace NexusFlow.Validator;

public sealed record ValidationIssue(string Code, string Message, string? NodeId = null);

public sealed class WorkflowGraphValidator
{
    private const int MaximumNodes = 200;
    private const int MaximumEdges = 1_000;

    public IReadOnlyList<ValidationIssue> Validate(WorkflowDefinition workflow)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        var issues = new List<ValidationIssue>();
        if (workflow.SchemaVersion != 1)
            issues.Add(new("unsupported_schema_version", "Only schemaVersion 1 is supported."));
        if (string.IsNullOrWhiteSpace(workflow.Name))
            issues.Add(new("name_required", "Workflow name is required."));
        if (workflow.Nodes.Count > MaximumNodes)
            issues.Add(new("node_limit_exceeded", $"A workflow may contain at most {MaximumNodes} nodes."));
        if (workflow.Edges.Count > MaximumEdges)
            issues.Add(new("edge_limit_exceeded", $"A workflow may contain at most {MaximumEdges} edges."));

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in workflow.Nodes)
        {
            if (!ids.Add(node.Id))
                issues.Add(new("duplicate_node_id", $"Node id '{node.Id}' is duplicated.", node.Id));
        }
        foreach (var edge in workflow.Edges)
        {
            if (!ids.Contains(edge.From))
                issues.Add(new("edge_source_missing", $"Edge source '{edge.From}' does not exist."));
            if (!ids.Contains(edge.To))
                issues.Add(new("edge_target_missing", $"Edge target '{edge.To}' does not exist."));
        }

        foreach (var node in workflow.Nodes.Where(node => node.Type == "ForEach"))
        {
            var maxItems = ReadInteger(node.Config, "maxItems");
            var bodyNodeCount = ReadInteger(node.Config, "bodyNodeCount");
            if (maxItems is null or <= 0 || bodyNodeCount is null or <= 0)
            {
                issues.Add(new("foreach_limits_required", "ForEach requires positive maxItems and bodyNodeCount limits.", node.Id));
            }
            else if ((long)maxItems.Value * bodyNodeCount.Value > 5_000)
            {
                issues.Add(new("foreach_step_limit_exceeded", "maxItems × bodyNodeCount must not exceed 5000 steps.", node.Id));
            }
        }

        if (HasCycle(workflow))
            issues.Add(new("cycle_detected", "Workflow graph must be acyclic."));
        return issues;
    }

    private static int? ReadInteger(IReadOnlyDictionary<string, object?> config, string key) =>
        config.TryGetValue(key, out var value) ? value switch
        {
            int number => number,
            long number when number is >= int.MinValue and <= int.MaxValue => (int)number,
            JsonElement { ValueKind: JsonValueKind.Number } element when element.TryGetInt32(out var number) => number,
            _ => null
        } : null;

    private static bool HasCycle(WorkflowDefinition workflow)
    {
        var outgoing = workflow.Edges.Where(edge => workflow.Nodes.Any(node => node.Id == edge.From)
                                                     && workflow.Nodes.Any(node => node.Id == edge.To))
            .GroupBy(edge => edge.From)
            .ToDictionary(group => group.Key, group => group.Select(edge => edge.To).ToArray());
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        bool Visit(string id)
        {
            if (visiting.Contains(id)) return true;
            if (!visited.Add(id)) return false;
            visiting.Add(id);
            if (outgoing.TryGetValue(id, out var targets) && targets.Any(Visit)) return true;
            visiting.Remove(id);
            return false;
        }

        return workflow.Nodes.Any(node => Visit(node.Id));
    }
}
