using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MASS4.Graph.Behaviour;

/// <summary>
/// Runs one document's tree as a node of another. The contract is the subgraph contract of
/// <see cref="Subgraphs.CreateNodeType"/>: input and output variables of the subtree are ports of the node running it.
/// Every other variable is private to that node and keeps its value between runs, except external ones: the host binds
/// those, so documents that declare the same external variable share it.
/// </summary>
public static partial class BehaviourSubtrees
{
    /// <summary>Creates the node type that runs a tree; its identity is the tree's asset identity.</summary>
    /// <param name="tree">The document holding the tree under its root node.</param>
    /// <param name="displayName">Human-readable name.</param>
    public static NodeType CreateNodeType(GraphDocument tree, string displayName) =>
        new(tree.AssetId, displayName,
            [BehaviourNodes.Parent(), .. Subgraphs.CreateNodeType(tree, displayName).Ports])
        {
            PayloadSerializer = BehaviourJson.Serializer(BehaviourJson.Default.SubtreeScope),
        };

    /// <summary>
    /// Returns the document to compile: a copy in which every node that runs a tree is joined to a private copy of that
    /// tree. A node whose tree is missing, has no single first node or runs itself stays as it is, which the compiler
    /// reports.
    /// </summary>
    /// <param name="document">The authored document, which stays unchanged.</param>
    /// <param name="find">Finds the document of a tree by its asset identity.</param>
    /// <returns>The copy, or the same instance when no node runs a tree.</returns>
    public static GraphDocument Inline(GraphDocument document, Func<StableId, GraphDocument?> find)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(find);
        return Inlined(document, find, [document.AssetId]) is { } json
            ? GraphJson.Deserialize(json.ToJsonString(), document.Registry).Document!
            : document;
    }

    /// <summary>
    /// The identity an element of a tree has in the inlined document, for tools that show what runs in a subtree.
    /// </summary>
    /// <param name="node">The node that runs the tree, as identified in the inlined document.</param>
    /// <param name="element">The element in the tree's own document.</param>
    public static ElementId InnerId(ElementId node, ElementId element)
    {
        Span<byte> source = stackalloc byte[32];
        node.Value.TryWriteBytes(source);
        element.Value.TryWriteBytes(source[16..]);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(source, hash);
        return new(new Guid(hash[..16]));
    }

    /// <summary>The document with its subtrees inlined, or null when it runs none.</summary>
    static JsonObject? Inlined(GraphDocument document, Func<StableId, GraphDocument?> find, List<StableId> path)
    {
        JsonObject? json = null;
        foreach (var node in document.Nodes.Where(BehaviourNodes.IsBehaviour).OrderBy(static node => node.Id))
        {
            if (path.Contains(node.TypeId) || find(node.TypeId) is not { } tree ||
                !TryGetEntry(tree, out var root, out var first))
            {
                continue;
            }
            path.Add(node.TypeId);
            var content = Inlined(tree, find, path) ?? Parse(tree);
            path.RemoveAt(path.Count - 1);
            json ??= Parse(document);
            Add(json, Rename(content, node.Id), root, node.Id);
            var saved = json["nodes"]!.AsArray().First(saved => (string?)saved!["id"] == node.Id.ToString())!;
            saved["payload"] = JsonSerializer.SerializeToNode(ScopeOf(document, node, tree, first),
                BehaviourJson.Default.SubtreeScope);
        }
        return json;
    }

    static bool TryGetEntry(
        GraphDocument tree,
        [NotNullWhen(true)] out GraphNode? root,
        [NotNullWhen(true)] out GraphNode? first)
    {
        root = tree.Nodes.Where(static node => node.TypeId == BehaviourNodes.Root.Id).ToArray() is [var only]
            ? only
            : null;
        first = root is null ? null : BehaviourNodes.ChildrenOf(tree, root).FirstOrDefault();
        return first is not null;
    }

    /// <summary>Joins connected inputs and all outputs to the inlined variables; other inputs keep defaults.</summary>
    static SubtreeScope ScopeOf(GraphDocument document, GraphNode node, GraphDocument tree, GraphNode first)
    {
        List<SubtreeBinding> inputs = [];
        List<SubtreeBinding> outputs = [];
        foreach (var port in node.Ports)
        {
            var variable = new ElementId(port.Declaration.Key.Value);
            if (!tree.TryGetVariable(variable, out _))
            {
                continue;
            }
            var binding = new SubtreeBinding(port.Id.Value, InnerId(node.Id, variable).Value);
            if (port.Direction == PortDirection.Output)
            {
                outputs.Add(binding);
            }
            else if (document.GetEdges(port.Id).Count > 0)
            {
                inputs.Add(binding);
            }
        }
        return new(InnerId(node.Id, first.Id).Value, inputs, outputs);
    }

    /// <summary>
    /// Gives every element of a tree the identity it has under <paramref name="owner"/>. Payloads refer to elements by
    /// identity too, so the whole text is rewritten.
    /// </summary>
    static JsonObject Rename(JsonObject content, ElementId owner)
    {
        var elements = new[] { "variables", "nodes", "edges" }.SelectMany(name => content[name]!.AsArray())
            .Where(static element => (string?)element!["scope"] != "external")
            .SelectMany(static element =>
                (element!["ports"]?.AsArray() ?? []).Select(static port => port!).Append(element))
            .Select(static element => (string)element["id"]!)
            .ToHashSet();
        var text = Identity().Replace(content.ToJsonString(),
            match => elements.Contains(match.Value)
                ? InnerId(owner, ElementId.Parse(match.Value)).ToString()
                : match.Value);
        return JsonNode.Parse(text)!.AsObject();
    }

    /// <summary>Adds a renamed tree without its root; its exposed variables become private ones.</summary>
    static void Add(JsonObject target, JsonObject content, GraphNode root, ElementId owner)
    {
        var rootId = InnerId(owner, root.Id).ToString();
        var rootPorts = root.Ports.Select(port => InnerId(owner, port.Id).ToString()).ToHashSet();
        var variables = target["variables"]!.AsArray();
        foreach (var variable in Take(content, "variables"))
        {
            if (variables.Any(known => (string?)known!["id"] == (string?)variable["id"]))
            {
                continue;
            }
            if ((string?)variable["scope"] != "external")
            {
                variable["scope"] = "local";
            }
            variables.Add((JsonNode)variable);
        }
        foreach (var node in Take(content, "nodes").Where(node => (string?)node["id"] != rootId))
        {
            target["nodes"]!.AsArray().Add((JsonNode)node);
        }
        foreach (var edge in Take(content, "edges").Where(edge => !rootPorts.Contains((string)edge["source"]!)))
        {
            target["edges"]!.AsArray().Add((JsonNode)edge);
        }
    }

    static JsonObject[] Take(JsonObject content, string name)
    {
        var array = content[name]!.AsArray();
        JsonObject[] elements = [.. array.Select(static element => element!.AsObject())];
        array.Clear();
        return elements;
    }

    static JsonObject Parse(GraphDocument document) =>
        JsonNode.Parse(GraphJson.Serialize(document, new() { IncludeLayout = false }))!.AsObject();

    // Port keys name declarations, not elements, even when one equals the identity of a variable of the same document.
    [GeneratedRegex("""(?<!"id":"[0-9a-f-]{36}","key":")[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}""")]
    private static partial Regex Identity();
}
