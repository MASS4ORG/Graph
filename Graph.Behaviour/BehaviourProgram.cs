using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MASS4.Graph.Behaviour;

/// <summary>
/// The executable trees of one document. Every tick starts at the root of each tree that should run; nodes that
/// returned <see cref="NodeStatus.Running"/> resume where they were. One program serves every instance, ticking
/// allocates nothing, and ticking different instances concurrently is safe.
/// </summary>
public sealed partial class BehaviourProgram
{
    const byte Pending = 1;
    const byte Current = 2;
    const byte Busy = 1;
    const byte Interrupted = 2;
    const ulong Golden = 0x9E3779B97F4A7C15;

    readonly GraphDocument document;
    readonly BehaviourEntry[] nodes;
    readonly BehaviourTree[] trees;
    readonly StableId[] signals;
    readonly IDataPlane? data;
    readonly Dictionary<ElementId, int> indices;
    readonly InstanceArraySlot<NodeState> states;
    readonly InstanceArraySlot<NodeStatus> parallel;
    readonly InstanceArraySlot<NodeStatus> results;
    readonly InstanceArraySlot<byte> raised;
    readonly InstanceSlot<double> time;
    readonly InstanceSlot<double> delta;
    readonly InstanceSlot<ulong> random;
    readonly InstanceSlot<byte> phase;

    internal BehaviourProgram(
        GraphDocument document,
        BehaviourEntry[] nodes,
        BehaviourTree[] trees,
        StableId[] signals,
        InstanceLayoutBuilder layout,
        IDataPlane? data)
    {
        this.document = document;
        this.nodes = nodes;
        this.trees = trees;
        this.signals = signals;
        this.data = data;
        indices = nodes.Select(static (node, index) => (node.Source.Id, index)).ToDictionary();
        var results = 0;
        foreach (var node in nodes)
        {
            Resolve(node);
            if (node.Kind == BehaviourKind.Parallel)
            {
                node.StatusOffset = results;
                results += node.Children.Length;
            }
            if (node.Part is IBehaviourLeaf leaf)
            {
                node.Memory = new(layout.AddArray<long>((leaf.MemorySize + 7) / 8).Offset, leaf.MemorySize);
                node.State = layout.AddReference<object>();
            }
        }
        states = layout.AddArray<NodeState>(nodes.Length);
        parallel = layout.AddArray<NodeStatus>(results);
        this.results = layout.AddArray<NodeStatus>(trees.Length);
        raised = layout.AddArray<byte>(signals.Length);
        time = layout.Add<double>();
        delta = layout.Add<double>();
        random = layout.Add<ulong>();
        phase = layout.Add<byte>();
        RequiredFeatures = [.. nodes.SelectMany(static node => node.Part?.RequiredFeatures ?? []).Distinct()];
        Trees = [.. trees.Select(static tree => tree.Element)];
    }

    void Resolve(BehaviourEntry node)
    {
        node.Ports = [.. node.Source.Ports.Select(port =>
            data is not null && data.TryResolve(port.Id, out var index) ? index : -1)];
        node.Connected = [.. node.Source.Ports.Select(port => document.GetEdges(port.Id).Count > 0)];
    }

    /// <summary>Context features the document's leaves, guards and scores read.</summary>
    public IReadOnlyList<Type> RequiredFeatures { get; }

    /// <summary>The root and owner nodes the trees hang from.</summary>
    public IReadOnlyList<ElementId> Trees { get; }

    /// <summary>Signals trees may raise or listen to, in the index order of <see cref="IsPending"/>.</summary>
    public IReadOnlyList<StableId> Signals => signals;

    /// <summary>
    /// Makes the instance's random choices repeat: instances with one seed make the same ones. Without a seed each
    /// instance has its own.
    /// </summary>
    public void Seed(InstanceBuffer instances, InstanceHandle instance, long seed) =>
        instances.Get(instance, random) = unchecked((ulong)seed * Golden) | 1;

    /// <summary>
    /// Advances an instance by <paramref name="deltaSeconds"/>. When a leaf throws, every running leaf is aborted, so
    /// that it releases what it holds, and the next tick starts at the roots.
    /// </summary>
    /// <param name="context">Ambient services.</param>
    /// <param name="instances">The instance buffer.</param>
    /// <param name="instance">The instance to advance.</param>
    /// <param name="deltaSeconds">Seconds since the instance's previous tick.</param>
    /// <param name="owner">The active owner, such as the current state; trees of other owners stop.</param>
    /// <param name="restart">Whether the owner became active since the last tick, so its tree starts over.</param>
    public void Tick(
        EvaluationContext context,
        InstanceBuffer instances,
        InstanceHandle instance,
        double deltaSeconds,
        ElementId? owner = null,
        bool restart = false)
    {
        var run = new Run(context, instances, instance);
        data?.BeginEvaluation(instances, instance);
        instances.Get(instance, time) += deltaSeconds;
        instances.Get(instance, delta) = deltaSeconds;
        foreach (ref var signal in instances.GetSpan(instance, raised))
        {
            signal = (signal & Pending) != 0 ? Current : (byte)0;
        }
        instances.Get(instance, phase) = Busy;
        try
        {
            TickTrees(run, owner, restart);
        }
        catch
        {
            AbortAll(run);
            throw;
        }
        finally
        {
            var interrupted = (instances.Get(instance, phase) & Interrupted) != 0;
            instances.Get(instance, phase) = 0;
            if (interrupted)
            {
                Interrupt(context, instances, instance);
            }
        }
    }

    /// <summary>Stops the trees that lost their owner before others start, so that they let go first.</summary>
    void TickTrees(Run run, ElementId? owner, bool restart)
    {
        foreach (var tree in trees)
        {
            if (tree.Owner is not null && (restart || tree.Owner != owner))
            {
                Abort(run, tree.Root);
            }
        }
        for (var i = 0; i < trees.Length; i++)
        {
            var status = trees[i].Owner is null || trees[i].Owner == owner
                ? TickNode(run, trees[i].Root)
                : NodeStatus.Failure;
            run.Instances.GetSpan(run.Instance, results)[i] = status;
        }
    }

    /// <summary>
    /// Aborts whatever runs, so that leaves release what they hold, and starts the next tick at the roots. Called by a
    /// leaf of the instance, it takes effect when the tick ends.
    /// </summary>
    public void Interrupt(EvaluationContext context, InstanceBuffer instances, InstanceHandle instance)
    {
        if ((instances.Get(instance, phase) & Busy) != 0)
        {
            instances.Get(instance, phase) |= Interrupted;
            return;
        }
        instances.Get(instance, phase) = Busy;
        try
        {
            AbortAll(new(context, instances, instance));
        }
        finally
        {
            instances.Get(instance, phase) = 0;
        }
    }

    /// <summary>Whether a node returned running on its latest tick and was not aborted since.</summary>
    public bool IsRunning(InstanceBuffer instances, InstanceHandle instance, ElementId node) =>
        indices.TryGetValue(node, out var index) && instances.GetSpan(instance, states)[index].Active;

    /// <summary>
    /// The latest result of the tree under a root or owner node; failure before its first tick and while its owner is
    /// not active.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No tree hangs from the element.</exception>
    public NodeStatus Status(InstanceBuffer instances, InstanceHandle instance, ElementId tree)
    {
        var index = Array.FindIndex(trees, candidate => candidate.Element == tree);
        return index >= 0
            ? instances.GetSpan(instance, results)[index]
            : throw new KeyNotFoundException($"No tree hangs from {tree}.");
    }

    /// <summary>Raises a signal for the next tick; false when it was not registered at compile time.</summary>
    public bool Raise(InstanceBuffer instances, InstanceHandle instance, StableId signal)
    {
        var index = SignalIndex(signal);
        if (index < 0)
        {
            return false;
        }
        instances.GetSpan(instance, raised)[index] |= Pending;
        return true;
    }

    /// <summary>
    /// Whether the signal at an index of <see cref="Signals"/> waits for the next tick; after a tick those are the ones
    /// leaves raised, which backends hand on to the document's other semantics.
    /// </summary>
    public bool IsPending(InstanceBuffer instances, InstanceHandle instance, int signal) =>
        (instances.GetSpan(instance, raised)[signal] & Pending) != 0;

    internal bool IsRaised(InstanceBuffer instances, InstanceHandle instance, StableId signal) =>
        SignalIndex(signal) is var index and >= 0 && IsCurrent(instances, instance, index);

    internal IDataPlane Plane =>
        data ?? throw new InvalidOperationException("The program has no data plane.");

    internal GraphNode NodeAt(int node) => nodes[node].Source;

    internal double DeltaSeconds(InstanceBuffer instances, InstanceHandle instance) => instances.Get(instance, delta);

    internal double Time(InstanceBuffer instances, InstanceHandle instance) => instances.Get(instance, time);

    internal object? GetState(InstanceBuffer instances, InstanceHandle instance, int node) =>
        instances.GetReference(instance, LeafAt(node).State);

    internal void SetState(InstanceBuffer instances, InstanceHandle instance, int node, object? value) =>
        instances.SetReference(instance, LeafAt(node).State, value);

    internal ref T Memory<T>(InstanceBuffer instances, InstanceHandle instance, int node) where T : unmanaged
    {
        var slot = LeafAt(node).Memory;
        if (Unsafe.SizeOf<T>() > slot.Length)
        {
            throw new InvalidOperationException(
                $"'{NodeAt(node).TypeId}' declares {slot.Length} bytes of memory, not enough for {typeof(T).Name}.");
        }
        return ref MemoryMarshal.AsRef<T>(instances.GetSpan(instance, slot)[..Unsafe.SizeOf<T>()]);
    }

    internal int PortIndex(int node, StableId key)
    {
        var ports = NodeAt(node).Ports;
        for (var i = 0; i < ports.Count; i++)
        {
            if (ports[i].Declaration.Key == key)
            {
                return i;
            }
        }
        throw new KeyNotFoundException($"Node {NodeAt(node).Id} has no port {key}.");
    }

    internal bool IsConnected(int node, int port) => nodes[node].Connected[port];

    internal IDataPlane Data(int node, int port, out int index)
    {
        index = nodes[node].Ports[port];
        return index >= 0 ? Plane : throw new InvalidOperationException("The port carries no data.");
    }

    internal bool TryGetVariable(ElementId variable, [NotNullWhen(true)] out GraphVariable? declared) =>
        document.TryGetVariable(variable, out declared);

    /// <summary>SplitMix64: one 64-bit slot of state per instance, and the same numbers on every platform.</summary>
    internal double NextDouble(InstanceBuffer instances, InstanceHandle instance)
    {
        ref var state = ref instances.Get(instance, random);
        if (state == 0)
        {
            state = unchecked((ulong)(instance.Index + 1) * Golden) | 1;
        }
        state = unchecked(state + Golden);
        var mixed = state;
        mixed = unchecked((mixed ^ (mixed >> 30)) * 0xBF58476D1CE4E5B9);
        mixed = unchecked((mixed ^ (mixed >> 27)) * 0x94D049BB133111EB);
        return ((mixed ^ (mixed >> 31)) >> 11) * (1.0 / (1UL << 53));
    }

    BehaviourEntry LeafAt(int node) =>
        nodes[node].Part is IBehaviourLeaf
            ? nodes[node]
            : throw new InvalidOperationException("Only leaves keep memory and state.");

    int SignalIndex(StableId signal) =>
        Array.BinarySearch(signals, document.Registry.Signals.Canonicalize(signal));

    bool IsCurrent(InstanceBuffer instances, InstanceHandle instance, int signal) =>
        (instances.GetSpan(instance, raised)[signal] & Current) != 0;

    void AbortAll(Run run)
    {
        // A node above a leaf that threw does not know what runs below it, so each node is aborted by itself.
        for (var i = 0; i < nodes.Length; i++)
        {
            Abort(run, i);
        }
    }

    /// <summary>The instance being ticked and the ambient services.</summary>
    readonly record struct Run(EvaluationContext Context, InstanceBuffer Instances, InstanceHandle Instance);

    struct NodeState
    {
        /// <summary>Whether the node returned running on its latest tick and was not aborted since.</summary>
        public bool Active;

        /// <summary>The running child of a composite, or the choice of a random or utility one.</summary>
        public int Child;

        /// <summary>Runs finished by a repeat.</summary>
        public int Counter;

        /// <summary>When a timeout or wait started; when a cooldown ends.</summary>
        public double Stamp;

        /// <summary>How long a wait lasts.</summary>
        public double Duration;
    }
}
