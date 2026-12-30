namespace MASS4.Graph.Behaviour;

/// <summary>The result of ticking one node.</summary>
public enum NodeStatus : byte
{
    /// <summary>The node finished without reaching its goal.</summary>
    Failure,

    /// <summary>The node finished and reached its goal.</summary>
    Success,

    /// <summary>The node needs more ticks.</summary>
    Running,
}

/// <summary>Why a running leaf is leaving the tree.</summary>
public enum BehaviourExit : byte
{
    /// <summary>The leaf finished with <see cref="NodeStatus.Success"/>.</summary>
    Success,

    /// <summary>The leaf finished with <see cref="NodeStatus.Failure"/>.</summary>
    Failure,

    /// <summary>
    /// Something took the leaf away while it was running, such as a higher priority branch, a guard, a timeout or a
    /// state change; it must release what it holds.
    /// </summary>
    Aborted,
}

/// <summary>
/// What a domain binds to a node type. Implementations are stateless and shared by every node and instance.
/// </summary>
public interface IBehaviourPart
{
    /// <summary>Evaluation-context features the node reads; backends refuse to run without them.</summary>
    IReadOnlyList<Type> RequiredFeatures => [];

    /// <summary>Checks a node of this type when its document compiles, such as the variables it names.</summary>
    void Validate(BehaviourValidation validation)
    {
    }
}

/// <summary>
/// The work at a leaf of a tree. For one run on one instance the tree calls <see cref="OnEnter"/>, then
/// <see cref="OnTick"/> until it does not return <see cref="NodeStatus.Running"/>, then <see cref="OnExit"/> exactly
/// once, also when it throws.
/// </summary>
public interface IBehaviourLeaf : IBehaviourPart
{
    /// <summary>Bytes of per-instance memory each leaf keeps during a run; every run starts zeroed.</summary>
    int MemorySize => 0;

    /// <summary>Starts a run, for example by claiming a reservation.</summary>
    void OnEnter(BehaviourContext context)
    {
    }

    /// <summary>Advances the run.</summary>
    NodeStatus OnTick(BehaviourContext context);

    /// <summary>
    /// Ends the run. The leaf of a higher priority branch enters before the leaf it interrupts exits, so release what
    /// this run holds and not whatever the agent holds.
    /// </summary>
    void OnExit(BehaviourContext context, BehaviourExit reason)
    {
    }
}

/// <summary>Decides whether a decorator runs its child.</summary>
public interface IBehaviourGuard : IBehaviourPart
{
    /// <summary>Whether the child may run now.</summary>
    bool Holds(BehaviourContext context);
}

/// <summary>Scores a decorator's child for the utility selector above it.</summary>
public interface IBehaviourScore : IBehaviourPart
{
    /// <summary>How much the child is wanted now; the highest score runs.</summary>
    double Score(BehaviourContext context);
}

/// <summary>
/// Succeeds while the boolean data input declared by <see cref="BehaviourNodes.CreateCondition"/> is true.
/// </summary>
public sealed class ConditionLeaf : IBehaviourLeaf
{
    /// <summary>Shared instance.</summary>
    public static ConditionLeaf Instance { get; } = new();

    /// <inheritdoc />
    public NodeStatus OnTick(BehaviourContext context) =>
        context.Read<bool>(context.PortIndex(BehaviourNodes.ConditionKey)) ? NodeStatus.Success : NodeStatus.Failure;
}

/// <summary>Holds while the boolean data input declared by <see cref="BehaviourNodes.CreateGuard"/> is true.</summary>
public sealed class ConditionGuard : IBehaviourGuard
{
    /// <summary>Shared instance.</summary>
    public static ConditionGuard Instance { get; } = new();

    /// <inheritdoc />
    public bool Holds(BehaviourContext context) =>
        context.Read<bool>(context.PortIndex(BehaviourNodes.ConditionKey));
}

/// <summary>One node being checked while its document compiles.</summary>
public sealed class BehaviourValidation
{
    readonly DiagnosticBag diagnostics;

    internal BehaviourValidation(GraphDocument document, GraphNode node, DiagnosticBag diagnostics)
    {
        Document = document;
        Node = node;
        this.diagnostics = diagnostics;
    }

    /// <summary>The document being compiled.</summary>
    public GraphDocument Document { get; }

    /// <summary>The node being checked.</summary>
    public GraphNode Node { get; }

    /// <summary>Reports a finding that stops the document from compiling.</summary>
    public void Error(string id, string message) => diagnostics.Error(id, Node.Id, message);

    /// <summary>Reports a finding that does not stop the document from compiling.</summary>
    public void Warning(string id, string message) => diagnostics.Warning(id, Node.Id, message);
}

/// <summary>What a leaf, guard or score sees while it runs; ports are addressed by their declaration index.</summary>
public readonly ref struct BehaviourContext
{
    readonly BehaviourProgram program;
    readonly int node;

    internal BehaviourContext(
        BehaviourProgram program,
        EvaluationContext evaluation,
        InstanceBuffer instances,
        InstanceHandle instance,
        int node)
    {
        this.program = program;
        this.node = node;
        Evaluation = evaluation;
        Instances = instances;
        Instance = instance;
    }

    /// <summary>Ambient services such as cancellation and typed features.</summary>
    public EvaluationContext Evaluation { get; }

    /// <summary>The instance buffer being ticked.</summary>
    public InstanceBuffer Instances { get; }

    /// <summary>The instance being ticked.</summary>
    public InstanceHandle Instance { get; }

    /// <summary>The node being run.</summary>
    public GraphNode Node => program.NodeAt(node);

    /// <summary>The node payload.</summary>
    public object? Payload => Node.Payload;

    /// <summary>Seconds since the instance's previous tick.</summary>
    public double DeltaSeconds => program.DeltaSeconds(Instances, Instance);

    /// <summary>Seconds of the instance's ticks so far.</summary>
    public double Time => program.Time(Instances, Instance);

    /// <summary>
    /// An object a leaf keeps for this run, such as a path request; empty when a run starts and dropped after it ends.
    /// Only leaves have one.
    /// </summary>
    public object? State
    {
        get => program.GetState(Instances, Instance, node);
        set => program.SetState(Instances, Instance, node, value);
    }

    /// <summary>This leaf's per-instance memory viewed as <typeparamref name="T"/>.</summary>
    /// <exception cref="InvalidOperationException">The leaf type declared less memory than needed.</exception>
    public ref T Memory<T>() where T : unmanaged => ref program.Memory<T>(Instances, Instance, node);

    /// <summary>The next number from 0 to 1 of the instance's random source, which repeats for one seed.</summary>
    public double NextDouble() => program.NextDouble(Instances, Instance);

    /// <summary>Index of the port declared with <paramref name="key"/>.</summary>
    /// <exception cref="KeyNotFoundException">The node has no such port.</exception>
    public int PortIndex(StableId key) => program.PortIndex(node, key);

    /// <summary>Whether an edge attaches to a port; unconnected data inputs read the default value.</summary>
    public bool IsConnected(int port) => program.IsConnected(node, port);

    /// <summary>Reads a data input through the data plane.</summary>
    /// <exception cref="InvalidOperationException">The port carries no data or there is no data plane.</exception>
    public T Read<T>(int port) where T : unmanaged =>
        program.Data(node, port, out var index).Read<T>(Evaluation, Instances, Instance, index);

    /// <summary>Reads an object data input through the data plane.</summary>
    /// <exception cref="InvalidOperationException">The port carries no data or there is no data plane.</exception>
    public T? ReadReference<T>(int port) where T : class =>
        program.Data(node, port, out var index).ReadReference<T>(Evaluation, Instances, Instance, index);

    /// <summary>Writes a data output through the data plane; values depending on it recompute.</summary>
    /// <exception cref="InvalidOperationException">The port carries no data or there is no data plane.</exception>
    public void Write<T>(int port, T value) where T : unmanaged =>
        program.Data(node, port, out var index).Write(Instances, Instance, index, value);

    /// <summary>Writes an object data output through the data plane; values depending on it recompute.</summary>
    /// <exception cref="InvalidOperationException">The port carries no data or there is no data plane.</exception>
    public void WriteReference<T>(int port, T? value) where T : class =>
        program.Data(node, port, out var index).WriteReference(Instances, Instance, index, value);

    /// <summary>Finds a blackboard variable of the document, for its type and default.</summary>
    public bool TryGetVariable(ElementId variable, [NotNullWhen(true)] out GraphVariable? declared) =>
        program.TryGetVariable(variable, out declared);

    /// <summary>Returns a blackboard variable's value.</summary>
    /// <exception cref="KeyNotFoundException">The document stores no such variable.</exception>
    /// <exception cref="InvalidOperationException">The variable is of another type.</exception>
    public T GetVariable<T>(ElementId variable) where T : unmanaged =>
        program.Plane.GetVariable<T>(Instances, Instance, variable);

    /// <summary>Returns a blackboard variable's object value.</summary>
    /// <exception cref="KeyNotFoundException">The document stores no such variable.</exception>
    /// <exception cref="InvalidOperationException">The variable is of another type.</exception>
    public T? GetVariableReference<T>(ElementId variable) where T : class =>
        program.Plane.GetVariableReference<T>(Instances, Instance, variable);

    /// <summary>Sets a blackboard variable; values depending on it recompute.</summary>
    /// <exception cref="KeyNotFoundException">The document stores no such variable.</exception>
    /// <exception cref="InvalidOperationException">The variable is of another type.</exception>
    public void SetVariable<T>(ElementId variable, T value) where T : unmanaged =>
        program.Plane.SetVariable(Instances, Instance, variable, value);

    /// <summary>Sets an object blackboard variable; values depending on it recompute.</summary>
    /// <exception cref="KeyNotFoundException">The document stores no such variable.</exception>
    /// <exception cref="InvalidOperationException">The variable is of another type.</exception>
    public void SetVariableReference<T>(ElementId variable, T? value) where T : class =>
        program.Plane.SetVariableReference(Instances, Instance, variable, value);

    /// <summary>Raises a signal for the next tick, where trees and state machines of the document see it.</summary>
    /// <returns>False when the signal was not registered at compile time.</returns>
    public bool Raise(StableId signal) => program.Raise(Instances, Instance, signal);

    /// <summary>Whether a signal was raised for this tick; unknown signals never are.</summary>
    public bool IsRaised(StableId signal) => program.IsRaised(Instances, Instance, signal);
}
