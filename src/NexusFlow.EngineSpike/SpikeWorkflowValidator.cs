using NexusFlow.Domain;
using NexusFlow.ExecutionCore;
using NexusFlow.Validator;

namespace NexusFlow.EngineSpike;

public static class SpikeWorkflowValidator
{
    private static readonly HashSet<string> SupportedTypes = new(StringComparer.Ordinal)
    {
        "ManualTrigger", "Transform", "HttpRequest", "ForEach", "End"
    };

    public static IReadOnlyList<ValidationIssue> Validate(WorkflowDefinition workflow)
    {
        var issues = new List<ValidationIssue>(new WorkflowGraphValidator().Validate(workflow));
        foreach (var node in workflow.Nodes.Where(node => !SupportedTypes.Contains(node.Type)))
            issues.Add(new("unsupported_spike_node", $"Node type '{node.Type}' is outside the Sprint 2 spike.", node.Id));

        var triggers = workflow.Nodes.Where(node => node.Type == "ManualTrigger").ToArray();
        if (triggers.Length != 1)
            issues.Add(new("manual_trigger_count", "The spike requires exactly one ManualTrigger node."));
        foreach (var trigger in triggers.Where(trigger => workflow.Edges.Any(edge => edge.To == trigger.Id)))
            issues.Add(new("manual_trigger_must_be_root", "ManualTrigger cannot have incoming edges in the spike.", trigger.Id));

        foreach (var node in workflow.Nodes.Where(node => node.Type == "ForEach"))
        {
            var maxItems = SpikeJson.ReadConfigValue<int>(SpikeJson.ReadConfig(node), "maxItems");
            var maxConcurrency = SpikeJson.ReadConfigValue<int>(SpikeJson.ReadConfig(node), "maxConcurrency");
            if (maxItems is < 1 or > ForEachExecutor.MaximumSpikeItems)
                issues.Add(new("foreach_spike_item_limit", $"ForEach maxItems must be between 1 and {ForEachExecutor.MaximumSpikeItems} in the spike.", node.Id));
            if (maxConcurrency is < 0 or > ForEachExecutor.MaximumSpikeConcurrency)
                issues.Add(new("foreach_spike_concurrency_limit", $"ForEach maxConcurrency must be 1 to {ForEachExecutor.MaximumSpikeConcurrency}, or omitted for the default.", node.Id));
        }

        var ends = workflow.Nodes.Where(node => node.Type == "End").Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var outgoing = workflow.Edges.GroupBy(edge => edge.From)
            .ToDictionary(group => group.Key, group => group.Select(edge => edge.To).ToArray());
        var queue = new Queue<string>(triggers.Select(trigger => trigger.Id));
        while (queue.TryDequeue(out var current))
        {
            if (!reachable.Add(current) || !outgoing.TryGetValue(current, out var targets))
                continue;
            foreach (var target in targets)
                queue.Enqueue(target);
        }

        if (!ends.Overlaps(reachable))
            issues.Add(new("end_not_reachable", "At least one End node must be reachable from the ManualTrigger."));

        foreach (var node in workflow.Nodes.Where(node => !reachable.Contains(node.Id)))
            issues.Add(new("node_unreachable", $"Node '{node.Id}' is not reachable from the ManualTrigger.", node.Id));

        var incoming = workflow.Edges.GroupBy(edge => edge.To)
            .ToDictionary(group => group.Key, group => group.Select(edge => edge.From).ToArray());
        var canReachEnd = new HashSet<string>(ends, StringComparer.Ordinal);
        var reverseQueue = new Queue<string>(ends);
        while (reverseQueue.TryDequeue(out var current))
        {
            if (!incoming.TryGetValue(current, out var sources))
                continue;
            foreach (var source in sources)
            {
                if (canReachEnd.Add(source))
                    reverseQueue.Enqueue(source);
            }
        }
        foreach (var node in workflow.Nodes.Where(node => reachable.Contains(node.Id) && !canReachEnd.Contains(node.Id)))
            issues.Add(new("path_does_not_reach_end", $"Node '{node.Id}' has a path that does not reach an End.", node.Id));

        return issues;
    }
}
