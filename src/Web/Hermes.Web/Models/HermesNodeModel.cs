using Blazor.Diagrams.Core.Geometry;
using Blazor.Diagrams.Core.Models;
using Hermes.Contracts;

namespace Hermes.Web.Models;

public sealed class HermesNodeModel : NodeModel
{
    public HermesNodeModel(
        string nodeId,
        NodeDefinition definition,
        Point position,
        Dictionary<string, object?>? initialConfig = null)
        : base(position)
    {
        NodeId = nodeId;
        Definition = definition;
        Title = $"{definition.DisplayName} ({nodeId})";

        if (initialConfig is not null)
        {
            foreach (var kv in initialConfig)
                Configuration[kv.Key] = kv.Value;
        }

        foreach (var field in definition.UiSchema)
        {
            if (!Configuration.ContainsKey(field.Key) && field.DefaultValue is not null)
                Configuration[field.Key] = field.DefaultValue;
        }

        foreach (var input in definition.InputPorts)
        {
            var port = AddPort(PortAlignment.Left);
            InputPorts[input.Name] = port;
            PortNames[port] = input.Name;
        }

        foreach (var output in definition.OutputPorts)
        {
            var port = AddPort(PortAlignment.Right);
            OutputPorts[output.Name] = port;
            PortNames[port] = output.Name;
        }
    }

    public string NodeId { get; }
    public NodeDefinition Definition { get; }
    public Dictionary<string, object?> Configuration { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, PortModel> InputPorts { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, PortModel> OutputPorts { get; } = new(StringComparer.Ordinal);
    public Dictionary<PortModel, string> PortNames { get; } = new();
}
