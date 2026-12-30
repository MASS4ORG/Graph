namespace MASS4.Graph.Behaviour;

/// <summary>
/// Behaviour-tree semantics: trees of composites, decorators and leaves that are ticked and keep per-instance state.
/// Leaves, guards and scores read and write data through an <see cref="IDataPlane"/>, and a node of other semantics,
/// such as a state, may own a tree, so behaviour trees compose with dataflow and state machines in one document.
/// </summary>
public sealed class BehaviourSemantics
{
    readonly Dictionary<StableId, IBehaviourPart> parts = [];

    /// <summary>Creates behaviour semantics with the built-in composites, decorators and leaves bound.</summary>
    public BehaviourSemantics() => Rules = [new BehaviourSignalRule()];

    /// <summary>Rules editors run on every change: signals are registered and sit on signal nodes.</summary>
    public IReadOnlyList<IGraphRule> Rules { get; }

    /// <summary>Binds a leaf to a node type.</summary>
    /// <exception cref="ArgumentException">The node type already has a behaviour role.</exception>
    public BehaviourSemantics AddLeaf(StableId nodeTypeId, IBehaviourLeaf leaf) => Add(nodeTypeId, leaf);

    /// <summary>Binds a guard to a decorator type.</summary>
    /// <exception cref="ArgumentException">The node type already has a behaviour role.</exception>
    public BehaviourSemantics AddGuard(StableId nodeTypeId, IBehaviourGuard guard) => Add(nodeTypeId, guard);

    /// <summary>Binds a score to a decorator type.</summary>
    /// <exception cref="ArgumentException">The node type already has a behaviour role.</exception>
    public BehaviourSemantics AddScore(StableId nodeTypeId, IBehaviourScore score) => Add(nodeTypeId, score);

    /// <summary>Whether the document contains any node of a tree.</summary>
    public bool Participates(GraphDocument document) => document.Nodes.Any(BehaviourNodes.IsBehaviour);

    /// <summary>
    /// Validates the document's trees and builds their per-instance program, reserving slots in
    /// <paramref name="layout"/>. Data ports and variables resolve through <paramref name="data"/>.
    /// </summary>
    /// <returns>The program, or null when the document has errors.</returns>
    public BehaviourProgram? Compile(
        GraphDocument document,
        InstanceLayoutBuilder layout,
        IDataPlane? data,
        DiagnosticBag diagnostics) =>
        new BehaviourCompiler(this, document, diagnostics).Compile(layout, data);

    internal BehaviourKind? KindOf(GraphNode node, out IBehaviourPart? part)
    {
        part = null;
        if (BehaviourNodes.BuiltIn.TryGetValue(node.TypeId, out var kind))
        {
            return kind;
        }
        if (parts.TryGetValue(node.TypeId, out part))
        {
            return part switch
            {
                IBehaviourLeaf => BehaviourKind.Leaf,
                IBehaviourGuard => BehaviourKind.Guard,
                _ => BehaviourKind.Score,
            };
        }
        return node.Payload is SubtreeScope ? BehaviourKind.Subtree : null;
    }

    BehaviourSemantics Add(StableId nodeTypeId, IBehaviourPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (BehaviourNodes.BuiltIn.ContainsKey(nodeTypeId) || !parts.TryAdd(nodeTypeId, part))
        {
            throw new ArgumentException($"Node type {nodeTypeId} already has a behaviour role.", nameof(nodeTypeId));
        }
        return this;
    }
}

/// <summary>Diagnostic codes reported by behaviour semantics.</summary>
public static class BehaviourDiagnosticIds
{
    /// <summary>The document has several root nodes, or trees that nothing runs.</summary>
    public const string RootCount = "MG6001";

    /// <summary>A node has more than one parent, or is its own ancestor.</summary>
    public const string SharedNode = "MG6002";

    /// <summary>A root or decorator has no child.</summary>
    public const string MissingChild = "MG6003";

    /// <summary>A composite has no children.</summary>
    public const string EmptyComposite = "MG6004";

    /// <summary>A node is not connected to a tree and never runs.</summary>
    public const string Unreachable = "MG6005";

    /// <summary>A node's settings are missing, unreadable or out of range.</summary>
    public const string InvalidSettings = "MG6006";

    /// <summary>Siblings share an order, so identity decides between them.</summary>
    public const string OrderTie = "MG6007";

    /// <summary>A score is not directly under a utility selector.</summary>
    public const string MisplacedScore = "MG6008";

    /// <summary>A signal node names no registered signal, or a signal annotation sits on another node.</summary>
    public const string InvalidSignal = "MG6009";

    /// <summary>A node of a tree has no behaviour: its implementation or its subtree is missing.</summary>
    public const string UnboundNode = "MG6010";
}

/// <summary>Rejects signal annotations on anything but signal nodes, and signals that are not registered.</summary>
sealed class BehaviourSignalRule : IGraphRule
{
    public void Validate(GraphValidationContext context)
    {
        foreach (var node in context.AffectedNodes)
        {
            if (!node.Annotations.TryGetValue(BehaviourNodes.Signal.Id, out var value))
            {
                continue;
            }
            if (node.TypeId != BehaviourNodes.Raise.Id && node.TypeId != BehaviourNodes.OnSignal.Id)
            {
                context.Report(new(BehaviourDiagnosticIds.InvalidSignal, DiagnosticSeverity.Error, node.Id,
                    "Signal annotations belong on signal nodes only."));
            }
            else if (value is not StableId signal || !context.Graph.Registry.Signals.TryResolve(signal, out _))
            {
                context.Report(new(BehaviourDiagnosticIds.InvalidSignal, DiagnosticSeverity.Error, node.Id,
                    $"{value} is not a registered signal."));
            }
        }
    }
}
