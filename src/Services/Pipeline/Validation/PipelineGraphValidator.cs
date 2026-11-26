using Hermes.Contracts;
using Hermes.Nodes.Core;

namespace Hermes.Pipeline.Validation;

public sealed class PipelineGraphValidator(IEnumerable<IWorkflowNode> registeredNodes)
{
    private readonly Dictionary<string, IWorkflowNode> _nodesByType =
        registeredNodes.ToDictionary(n => n.Type, StringComparer.OrdinalIgnoreCase);

    public async Task<PipelineValidationResponse> ValidateAsync(PipelineGraph graph, CancellationToken ct = default)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(graph.Name))
            errors.Add("Pipeline name is required.");

        if (graph.Nodes.Count == 0)
        {
            errors.Add("Pipeline must contain at least one node.");
            return new PipelineValidationResponse(false, errors, []);
        }

        var nodeMap = new Dictionary<string, NodeInstance>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Id))
            {
                errors.Add("Every node must have a non-empty id.");
                continue;
            }

            if (!nodeMap.TryAdd(node.Id, node))
                errors.Add($"Duplicate node id '{node.Id}'.");
        }

        foreach (var node in nodeMap.Values)
        {
            if (!_nodesByType.TryGetValue(node.Type, out var impl))
            {
                errors.Add($"Unknown node type '{node.Type}' on node '{node.Id}'.");
                continue;
            }

            var nodeValidation = await impl.ValidateAsync(
                new NodeContext(Guid.Empty, graph.WorkspaceId, node.Id, node.Configuration),
                ct);

            foreach (var err in nodeValidation.Errors)
                errors.Add($"[{node.Id} / {node.Type}] {err}");
        }

        var edgeIds = new HashSet<string>(StringComparer.Ordinal);
        var adjacency = nodeMap.Keys.ToDictionary(k => k, _ => new List<string>(), StringComparer.Ordinal);
        var inDegree = nodeMap.Keys.ToDictionary(k => k, _ => 0, StringComparer.Ordinal);
        var connectedInputs = new HashSet<(string NodeId, string Port)>();

        foreach (var edge in graph.Edges)
        {
            if (!edgeIds.Add(edge.Id))
                errors.Add($"Duplicate edge id '{edge.Id}'.");

            if (!nodeMap.TryGetValue(edge.SourceNodeId, out var sourceNode))
            {
                errors.Add($"Edge '{edge.Id}' references missing source node '{edge.SourceNodeId}'.");
                continue;
            }

            if (!nodeMap.TryGetValue(edge.TargetNodeId, out var targetNode))
            {
                errors.Add($"Edge '{edge.Id}' references missing target node '{edge.TargetNodeId}'.");
                continue;
            }

            if (string.Equals(edge.SourceNodeId, edge.TargetNodeId, StringComparison.Ordinal))
            {
                errors.Add($"Edge '{edge.Id}' forms a self-loop on node '{edge.SourceNodeId}'.");
                continue;
            }

            if (_nodesByType.TryGetValue(sourceNode.Type, out var sourceImpl)
                && _nodesByType.TryGetValue(targetNode.Type, out var targetImpl))
            {
                var sourcePort = sourceImpl.Descriptor.OutputPorts.FirstOrDefault(p => p.Name == edge.SourcePort);
                var targetPort = targetImpl.Descriptor.InputPorts.FirstOrDefault(p => p.Name == edge.TargetPort);

                if (sourcePort is null)
                    errors.Add($"Edge '{edge.Id}' references unknown output port '{edge.SourcePort}' on '{edge.SourceNodeId}'.");

                if (targetPort is null)
                    errors.Add($"Edge '{edge.Id}' references unknown input port '{edge.TargetPort}' on '{edge.TargetNodeId}'.");

                if (sourcePort is not null && targetPort is not null
                    && !string.Equals(sourcePort.DataKind, targetPort.DataKind, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Incompatible ports on edge '{edge.Id}': '{sourcePort.DataKind}' cannot connect to '{targetPort.DataKind}'.");
                }
            }

            connectedInputs.Add((edge.TargetNodeId, edge.TargetPort));
            adjacency[edge.SourceNodeId].Add(edge.TargetNodeId);
            inDegree[edge.TargetNodeId]++;
        }

        foreach (var node in nodeMap.Values)
        {
            if (!_nodesByType.TryGetValue(node.Type, out var impl))
                continue;

            foreach (var requiredInput in impl.Descriptor.InputPorts.Where(p => p.Required))
            {
                if (!connectedInputs.Contains((node.Id, requiredInput.Name)))
                    errors.Add($"Node '{node.Id}' is missing required input connection on port '{requiredInput.Name}'.");
            }
        }

        // Topological sort (Kahn's algorithm) for cycle detection
        var queue = new Queue<string>(inDegree.Where(kv => kv.Value == 0).Select(kv => kv.Key));
        var topoOrder = new List<string>(nodeMap.Count);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            topoOrder.Add(current);
            foreach (var next in adjacency[current])
            {
                inDegree[next]--;
                if (inDegree[next] == 0)
                    queue.Enqueue(next);
            }
        }

        if (topoOrder.Count != nodeMap.Count)
        {
            errors.Add("Pipeline graph contains a cycle; pipelines must be acyclic (DAG).");
        }

        var triggerNodes = nodeMap.Values
            .Where(n => n.Type.StartsWith("trigger.", StringComparison.OrdinalIgnoreCase))
            .Select(n => n.Id)
            .ToList();

        if (triggerNodes.Count == 0)
            errors.Add("Pipeline must include a start trigger node (trigger.manual).");

        if (!nodeMap.Values.Any(n => string.Equals(n.Type, "action.end", StringComparison.OrdinalIgnoreCase)))
            errors.Add("Pipeline must include an end node (action.end).");

        if (triggerNodes.Count > 0)
        {
            var reachable = new HashSet<string>(triggerNodes, StringComparer.Ordinal);
            var bfs = new Queue<string>(triggerNodes);
            while (bfs.Count > 0)
            {
                var current = bfs.Dequeue();
                foreach (var next in adjacency[current])
                {
                    if (reachable.Add(next))
                        bfs.Enqueue(next);
                }
            }

            foreach (var unreachable in nodeMap.Keys.Where(id => !reachable.Contains(id)))
                errors.Add($"Node '{unreachable}' is not reachable from any start trigger.");
        }

        return new PipelineValidationResponse(errors.Count == 0, errors, topoOrder);
    }
}
