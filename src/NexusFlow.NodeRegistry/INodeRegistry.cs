namespace NexusFlow.NodeRegistry;

public interface INodeRegistry
{
    IReadOnlyList<NodeDescriptor> GetAll();

    NodeDescriptor? Find(string nodeType, string? nodeVersion = null);
}
