namespace MASS4.Graph.Behaviour;

/// <summary>
/// The built-in behaviour-flow port type, node types and annotations, plus helpers for domain node types. A parent's
/// <c>children</c> or <c>child</c> output connects to each child's <c>parent</c> input; siblings run in
/// <see cref="Order"/>.
/// </summary>
public static class BehaviourNodes
{
    /// <summary>Identity of the behaviour-flow port type that joins parents to children.</summary>
    public static StableId FlowTypeId { get; } = Id(0x401);

    /// <summary>The behaviour-flow port type, owned by these semantics.</summary>
    public static PortType FlowType { get; } = new(FlowTypeId, "behaviour flow");

    /// <summary>Key of a node's input from its parent.</summary>
    public static StableId ParentKey { get; } = Id(0x411);

    /// <summary>Key of a composite's output to its children.</summary>
    public static StableId ChildrenKey { get; } = Id(0x412);

    /// <summary>Key of the output to a single child, on decorators, the root and owners.</summary>
    public static StableId ChildKey { get; } = Id(0x413);

    /// <summary>Key of the boolean data input of conditions and guards.</summary>
    public static StableId ConditionKey { get; } = Id(0x414);

    /// <summary>Key of the number data input of scores.</summary>
    public static StableId ScoreKey { get; } = Id(0x415);

    /// <summary>The position among siblings, lowest first; ties resolve by node identity.</summary>
    public static AnnotationType Order { get; } = new(Id(0x421), "order", AnnotationKind.Integer);

    /// <summary>The share of a child in a random choice; 1 when missing.</summary>
    public static AnnotationType Weight { get; } = new(Id(0x422), "weight", AnnotationKind.Number);

    /// <summary>
    /// Whether a sequence, selector or guard decides again on every tick and aborts what stopped being right; without
    /// it the node resumes the child still running.
    /// </summary>
    public static AnnotationType Reactive { get; } = new(Id(0x423), "reactive", AnnotationKind.Boolean);

    /// <summary>The registered signal a raise or on-signal node names.</summary>
    public static AnnotationType Signal { get; } = new(Id(0x424), "signal", AnnotationKind.Signal);

    /// <summary>The entry of the tree that runs on every tick; a document has at most one.</summary>
    public static NodeType Root { get; } = new(Id(0x402), "Root", [Child()]);

    /// <summary>Runs children in order until one fails.</summary>
    public static NodeType Sequence { get; } = new(Id(0x403), "Sequence", [Parent(), Children()]);

    /// <summary>Runs children in order until one succeeds; a reactive one is a priority list.</summary>
    public static NodeType Selector { get; } = new(Id(0x404), "Selector", [Parent(), Children()]);

    /// <summary>Runs all children each tick; its payload is a <see cref="ParallelSettings"/>.</summary>
    public static NodeType Parallel { get; } = new(Id(0x405), "Parallel", [Parent(), Children()])
    {
        PayloadSerializer = BehaviourJson.Serializer(BehaviourJson.Default.ParallelSettings),
        DefaultPayload = static () => new ParallelSettings(ParallelPolicy.RequireAll, ParallelPolicy.RequireOne),
    };

    /// <summary>Picks one child by <see cref="Weight"/> and runs it to its end.</summary>
    public static NodeType RandomChoice { get; } = new(Id(0x406), "Random Choice", [Parent(), Children()]);

    /// <summary>Runs the child with the highest score; its payload is a <see cref="UtilitySettings"/>.</summary>
    public static NodeType UtilitySelector { get; } = new(Id(0x407), "Utility Selector", [Parent(), Children()])
    {
        PayloadSerializer = BehaviourJson.Serializer(BehaviourJson.Default.UtilitySettings),
        DefaultPayload = static () => new UtilitySettings(0.1),
    };

    /// <summary>Swaps the child's success and failure.</summary>
    public static NodeType Inverter { get; } = new(Id(0x408), "Inverter", [Parent(), Child()]);

    /// <summary>Replaces the child's result; its payload is a <see cref="ForceStatusSettings"/>.</summary>
    public static NodeType ForceStatus { get; } = new(Id(0x409), "Force Status", [Parent(), Child()])
    {
        PayloadSerializer = BehaviourJson.Serializer(BehaviourJson.Default.ForceStatusSettings),
        DefaultPayload = static () => new ForceStatusSettings(NodeStatus.Success),
    };

    /// <summary>Runs its child again after it finishes; its payload is a <see cref="RepeatSettings"/>.</summary>
    public static NodeType Repeat { get; } = new(Id(0x40a), "Repeat", [Parent(), Child()])
    {
        PayloadSerializer = BehaviourJson.Serializer(BehaviourJson.Default.RepeatSettings),
        DefaultPayload = static () => new RepeatSettings(0, RepeatUntil.Count),
    };

    /// <summary>Aborts its child when it runs too long; its payload is a <see cref="TimeoutSettings"/>.</summary>
    public static NodeType Timeout { get; } = new(Id(0x40b), "Timeout", [Parent(), Child()])
    {
        PayloadSerializer = BehaviourJson.Serializer(BehaviourJson.Default.TimeoutSettings),
        DefaultPayload = static () => new TimeoutSettings(10),
    };

    /// <summary>Fails for a time after its child finished; its payload is a <see cref="CooldownSettings"/>.</summary>
    public static NodeType Cooldown { get; } = new(Id(0x40c), "Cooldown", [Parent(), Child()])
    {
        PayloadSerializer = BehaviourJson.Serializer(BehaviourJson.Default.CooldownSettings),
        DefaultPayload = static () => new CooldownSettings(5, CooldownAfter.Any),
    };

    /// <summary>Succeeds after a time; its payload is a <see cref="WaitSettings"/>.</summary>
    public static NodeType Wait { get; } = new(Id(0x40d), "Wait", [Parent()])
    {
        PayloadSerializer = BehaviourJson.Serializer(BehaviourJson.Default.WaitSettings),
        DefaultPayload = static () => new WaitSettings(1),
    };

    /// <summary>Raises its <see cref="Signal"/> for the next tick and succeeds.</summary>
    public static NodeType Raise { get; } = new(Id(0x40e), "Raise Signal", [Parent()]);

    /// <summary>Succeeds on a tick its <see cref="Signal"/> was raised for, and fails on others.</summary>
    public static NodeType OnSignal { get; } = new(Id(0x40f), "On Signal", [Parent()]);

    internal static readonly IReadOnlyDictionary<StableId, BehaviourKind> BuiltIn =
        new Dictionary<StableId, BehaviourKind>
        {
            [Root.Id] = BehaviourKind.Root,
            [Sequence.Id] = BehaviourKind.Sequence,
            [Selector.Id] = BehaviourKind.Selector,
            [Parallel.Id] = BehaviourKind.Parallel,
            [RandomChoice.Id] = BehaviourKind.RandomChoice,
            [UtilitySelector.Id] = BehaviourKind.UtilitySelector,
            [Inverter.Id] = BehaviourKind.Inverter,
            [ForceStatus.Id] = BehaviourKind.ForceStatus,
            [Repeat.Id] = BehaviourKind.Repeat,
            [Timeout.Id] = BehaviourKind.Timeout,
            [Cooldown.Id] = BehaviourKind.Cooldown,
            [Wait.Id] = BehaviourKind.Wait,
            [Raise.Id] = BehaviourKind.Raise,
            [OnSignal.Id] = BehaviourKind.OnSignal,
        };

    /// <summary>Declares a node's input from its one parent.</summary>
    public static PortDeclaration Parent() => PortDeclaration.Input(ParentKey, "parent", FlowTypeId);

    /// <summary>Declares a composite's output to its children.</summary>
    public static PortDeclaration Children() => PortDeclaration.Output(ChildrenKey, "children", FlowTypeId);

    /// <summary>
    /// Declares an output to one child. On a node without a behaviour role, such as a state, it makes that node the
    /// owner of a tree, which runs only while the host reports the owner as active.
    /// </summary>
    public static PortDeclaration Child(string name = "child") =>
        new(ChildKey, name, PortDirection.Output, FlowTypeId, PortMultiplicity.Single);

    /// <summary>
    /// Creates a leaf type that succeeds while its boolean data input is true. The domain owns the boolean port type;
    /// bind the result with <see cref="ConditionLeaf"/>.
    /// </summary>
    public static NodeType CreateCondition(StableId id, string displayName, StableId boolTypeId) =>
        new(id, displayName, [Parent(), PortDeclaration.Input(ConditionKey, "condition", boolTypeId)]);

    /// <summary>
    /// Creates a decorator type that runs its child only while its boolean data input is true. The domain owns the
    /// boolean port type; bind the result with <see cref="ConditionGuard"/>.
    /// </summary>
    public static NodeType CreateGuard(StableId id, string displayName, StableId boolTypeId) =>
        new(id, displayName, [Parent(), Child(), PortDeclaration.Input(ConditionKey, "condition", boolTypeId)]);

    /// <summary>
    /// Creates a decorator type that scores its child for the utility selector above it from a number data input. The
    /// domain owns the number port type; bind the result to an <see cref="IBehaviourScore"/>.
    /// </summary>
    public static NodeType CreateScore(StableId id, string displayName, StableId numberTypeId) =>
        new(id, displayName, [Parent(), Child(), PortDeclaration.Input(ScoreKey, "score", numberTypeId)]);

    /// <summary>
    /// Registers the behaviour-flow port type, the annotations and the built-in node types. Later calls on the same
    /// registry do nothing.
    /// </summary>
    public static void Register(GraphTypeRegistry registry)
    {
        if (registry.NodeTypes.TryResolve(Root.Id, out var registered) && ReferenceEquals(registered, Root))
        {
            return;
        }
        registry.PortTypes.Register(FlowType);
        foreach (var annotation in new[] { Order, Weight, Reactive, Signal })
        {
            registry.Annotations.Register(annotation);
        }
        foreach (var type in new[]
                 {
                     Root, Sequence, Selector, Parallel, RandomChoice, UtilitySelector, Inverter, ForceStatus, Repeat,
                     Timeout, Cooldown, Wait, Raise, OnSignal,
                 })
        {
            registry.NodeTypes.Register(type);
        }
    }

    /// <summary>Whether a node is part of a tree: the root, or a node with a parent input.</summary>
    public static bool IsBehaviour(GraphNode node) =>
        node.TypeId == Root.Id || node.TryGetPort(ParentKey, out _);

    /// <summary>The children of a node in run order: by <see cref="Order"/>, then by identity.</summary>
    public static IReadOnlyList<GraphNode> ChildrenOf(GraphDocument document, GraphNode parent) =>
    [
        .. parent.Ports.Where(static port => port.TypeId == FlowTypeId && port.Direction == PortDirection.Output)
            .SelectMany(port => document.GetEdges(port.Id))
            .Select(edge => document.GetNode(document.GetPort(edge.Target).NodeId))
            .OrderBy(OrderOf).ThenBy(static child => child.Id),
    ];

    /// <summary>The node's <see cref="Order"/> annotation, or 0.</summary>
    public static int OrderOf(GraphNode node) =>
        node.Annotations.TryGetValue(Order.Id, out var value) && value is int order ? order : 0;

    /// <summary>The node's <see cref="Weight"/> annotation, or 1.</summary>
    public static double WeightOf(GraphNode node) =>
        node.Annotations.TryGetValue(Weight.Id, out var value) && value is double weight ? weight : 1;

    /// <summary>Whether the node has a true <see cref="Reactive"/> annotation.</summary>
    public static bool IsReactive(GraphNode node) =>
        node.Annotations.TryGetValue(Reactive.Id, out var value) && value is true;

    static StableId Id(int value) => new(new Guid($"4d415353-3447-5241-5048-{value:x12}"));
}

enum BehaviourKind
{
    Root,
    Sequence,
    Selector,
    Parallel,
    RandomChoice,
    UtilitySelector,
    Inverter,
    ForceStatus,
    Repeat,
    Timeout,
    Cooldown,
    Wait,
    Raise,
    OnSignal,
    Leaf,
    Guard,
    Score,
    Subtree,
}
