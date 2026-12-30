namespace MASS4.Graph.Behaviour;

/// <summary>Validates a document's trees and lays them out as a <see cref="BehaviourProgram"/>.</summary>
sealed class BehaviourCompiler(BehaviourSemantics semantics, GraphDocument document, DiagnosticBag diagnostics)
{
    const int MaxUtilityChildren = 64;

    readonly List<BehaviourEntry> nodes = [];
    readonly HashSet<ElementId> visited = [];
    readonly DiagnosticBag local = new();
    readonly StableId[] signals = [.. document.Registry.Signals.Entries.Select(static signal => signal.Id).Order()];

    public BehaviourProgram? Compile(InstanceLayoutBuilder layout, IDataPlane? data)
    {
        foreach (var diagnostic in GraphValidator.Validate(document, semantics.Rules))
        {
            local.Add(diagnostic);
        }
        var trees = Trees();
        foreach (var node in document.Nodes.Where(BehaviourNodes.IsBehaviour)
                     .Where(node => !visited.Contains(node.Id)).OrderBy(static node => node.Id))
        {
            Warn(BehaviourDiagnosticIds.Unreachable, node.Id, "This node is not connected to a tree and never runs.");
        }
        foreach (var diagnostic in local)
        {
            diagnostics.Add(diagnostic);
        }
        return local.HasErrors ? null : new(document, [.. nodes], [.. trees], signals, layout, data);
    }

    /// <summary>Builds the tree of the root and of every owner, which is any other node with a child output.</summary>
    List<BehaviourTree> Trees()
    {
        List<BehaviourTree> trees = [];
        var roots = document.Nodes.Where(static node => node.TypeId == BehaviourNodes.Root.Id)
            .OrderBy(static node => node.Id).ToArray();
        foreach (var root in roots)
        {
            RootTree(root, trees);
        }
        foreach (var owner in document.Nodes.Where(static node => !BehaviourNodes.IsBehaviour(node))
                     .OrderBy(static node => node.Id))
        {
            trees.AddRange(BehaviourNodes.ChildrenOf(document, owner)
                .Select(child => new BehaviourTree(owner.Id, owner.Id, Node(child, null))));
        }
        if (roots.Length > 1)
        {
            Error(BehaviourDiagnosticIds.RootCount, roots[1].Id, "A document has at most one Root.");
        }
        else if (roots.Length + trees.Count == 0)
        {
            Error(BehaviourDiagnosticIds.RootCount, null, "The document has no Root, and no state owns a tree.");
        }
        return trees;
    }

    void RootTree(GraphNode root, List<BehaviourTree> trees)
    {
        visited.Add(root.Id);
        if (BehaviourNodes.ChildrenOf(document, root) is [var first, ..])
        {
            trees.Add(new(root.Id, null, Node(first, null)));
            return;
        }
        Error(BehaviourDiagnosticIds.MissingChild, root.Id, "The Root has no child.");
    }

    int Node(GraphNode source, BehaviourKind? parent)
    {
        if (!visited.Add(source.Id))
        {
            Error(BehaviourDiagnosticIds.SharedNode, source.Id, "This node has more than one parent.");
            return -1;
        }
        if (semantics.KindOf(source, out var part) is not { } kind)
        {
            Error(BehaviourDiagnosticIds.UnboundNode, source.Id,
                "Nothing implements this node: its type is not loaded, or its subtree is missing or runs itself.");
            return -1;
        }
        var node = new BehaviourEntry(source, kind, part) { Signal = SignalOf(source, kind) };
        var index = nodes.Count;
        nodes.Add(node);
        CheckSettings(node);
        part?.Validate(new(document, source, local));
        if (kind == BehaviourKind.Subtree)
        {
            node.Children = document.TryGetNode(new(((SubtreeScope)source.Payload!).Child), out var inner)
                ? [Node(inner, kind)]
                : [];
        }
        else
        {
            Children(node);
        }
        if (kind == BehaviourKind.Score && parent != BehaviourKind.UtilitySelector)
        {
            Warn(BehaviourDiagnosticIds.MisplacedScore, source.Id,
                "A score only counts directly under a Utility Selector.");
        }
        return index;
    }

    void Children(BehaviourEntry node)
    {
        var children = BehaviourNodes.ChildrenOf(document, node.Source);
        foreach (var tie in children.GroupBy(BehaviourNodes.OrderOf).Where(static group => group.Count() > 1))
        {
            Warn(BehaviourDiagnosticIds.OrderTie, node.Source.Id,
                $"Children share the order {tie.Key}; they run in an arbitrary but fixed order.");
        }
        node.Children = [.. children.Select(child => Node(child, node.Kind))];
        node.Weights = [.. children.Select(BehaviourNodes.WeightOf)];
        if (node.Children.Length > 0)
        {
            CheckCounts(node);
        }
        else if (node.Source.TryGetPort(BehaviourNodes.ChildKey, out _))
        {
            Error(BehaviourDiagnosticIds.MissingChild, node.Source.Id, "This node needs a child.");
        }
        else if (node.Source.TryGetPort(BehaviourNodes.ChildrenKey, out _))
        {
            Warn(BehaviourDiagnosticIds.EmptyComposite, node.Source.Id, "This node has no children.");
        }
    }

    /// <summary>Checks what depends on the number of children.</summary>
    void CheckCounts(BehaviourEntry node)
    {
        var count = node.Children.Length;
        var problem = node.Kind switch
        {
            BehaviourKind.RandomChoice when node.Weights.Any(static weight => !double.IsFinite(weight) || weight < 0) =>
                "The weights of a Random Choice must be numbers of zero or more.",
            BehaviourKind.UtilitySelector when count > MaxUtilityChildren =>
                $"A Utility Selector has at most {MaxUtilityChildren} children.",
            BehaviourKind.Parallel when node.Source.Payload is ParallelSettings parallel &&
                                        parallel.IsImpossible(count) =>
                $"A Parallel with {count} children cannot require that number of them.",
            _ => null,
        };
        if (problem is not null)
        {
            Invalid(node, problem);
        }
    }

    /// <summary>Checks the settings of a built-in node against the kind its type creates.</summary>
    void CheckSettings(BehaviourEntry node)
    {
        if (node.Part is not null || !document.Registry.NodeTypes.TryResolve(node.Source.TypeId, out var type) ||
            type.DefaultPayload?.Invoke() is not IBehaviourSettings expected)
        {
            return;
        }
        var problem = node.Source.Payload is IBehaviourSettings settings && settings.GetType() == expected.GetType()
            ? settings.Problem
            : "This node's settings are missing or unreadable.";
        if (problem is not null)
        {
            Invalid(node, problem);
        }
    }

    /// <summary>The index of a signal node's signal, or -1 for other nodes.</summary>
    int SignalOf(GraphNode node, BehaviourKind kind)
    {
        if (kind is not (BehaviourKind.Raise or BehaviourKind.OnSignal))
        {
            return -1;
        }
        if (node.Annotations.TryGetValue(BehaviourNodes.Signal.Id, out var value) && value is StableId signal)
        {
            return Array.BinarySearch(signals, document.Registry.Signals.Canonicalize(signal));
        }
        Error(BehaviourDiagnosticIds.InvalidSignal, node.Id, "This node names no signal.");
        return -1;
    }

    void Invalid(BehaviourEntry node, string message) =>
        Error(BehaviourDiagnosticIds.InvalidSettings, node.Source.Id, message);

    void Error(string id, ElementId? element, string message) => local.Error(id, element, message);

    void Warn(string id, ElementId? element, string message) => local.Warning(id, element, message);
}

/// <summary>One tree of a document.</summary>
/// <param name="Element">The root or owner node the tree hangs from; tools report its status under it.</param>
/// <param name="Owner">The node that must be active for the tree to run; null runs it on every tick.</param>
/// <param name="Root">Index of the tree's first node.</param>
readonly record struct BehaviourTree(ElementId Element, ElementId? Owner, int Root);

/// <summary>One node of a compiled tree.</summary>
sealed class BehaviourEntry(GraphNode source, BehaviourKind kind, IBehaviourPart? part)
{
    public GraphNode Source { get; } = source;

    public BehaviourKind Kind { get; } = kind;

    public IBehaviourPart? Part { get; } = part;

    public bool Reactive { get; } = BehaviourNodes.IsReactive(source);

    public required int Signal { get; init; }

    public int[] Children { get; set; } = [];

    public double[] Weights { get; set; } = [];

    /// <summary>The data-plane index of each port, or -1.</summary>
    public int[] Ports { get; set; } = [];

    public bool[] Connected { get; set; } = [];

    /// <summary>Where a parallel node keeps its children's results.</summary>
    public int StatusOffset { get; set; }

    public InstanceArraySlot<byte> Memory { get; set; }

    public InstanceReferenceSlot<object> State { get; set; }
}
