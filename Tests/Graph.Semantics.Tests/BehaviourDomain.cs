using System.Text.Json;

namespace MASS4.Graph.Semantics.Tests;

/// <summary>A test leaf: it logs its lifecycle and returns its result unless the stage overrides it.</summary>
public sealed record Step(string Name, NodeStatus Result);

/// <summary>What test leaves share with a test: the log, and code that replaces the result of a named leaf.</summary>
public sealed class Stage
{
    public delegate NodeStatus Act(BehaviourContext context);

    public List<string> Log { get; } = [];

    public Dictionary<string, Act> Acts { get; } = [];

    public Dictionary<string, Action<BehaviourContext>> Exits { get; } = [];
}

/// <summary>Node types and builders for behaviour trees over the test domain.</summary>
static class BehaviourDomain
{
    public static readonly NodeType StepNode = new(Id(501), "Step", [BehaviourNodes.Parent()])
    {
        PayloadSerializer = new StepSerializer(),
    };

    public static readonly NodeType Sense = new(Id(502), "Sense",
    [
        BehaviourNodes.Parent(), PortDeclaration.Input(Id(591), "in", Number.Id),
        PortDeclaration.Output(Id(592), "out", Number.Id),
    ])
    {
        PayloadSerializer = new StepSerializer(),
    };

    public static readonly NodeType Condition = BehaviourNodes.CreateCondition(Id(503), "Condition", Bool.Id);
    public static readonly NodeType Guard = BehaviourNodes.CreateGuard(Id(504), "Guard", Bool.Id);
    public static readonly NodeType Score = BehaviourNodes.CreateScore(Id(505), "Score", Number.Id);
    public static readonly NodeType Unbound = new(Id(506), "Unbound", [BehaviourNodes.Parent()]);

    /// <summary>A state that owns a tree.</summary>
    public static readonly NodeType Behaving = new(Id(507), "Behaving",
        [StateNodes.Enter(), StateNodes.Exit(), BehaviourNodes.Child("behaviour")]);

    public static GraphTypeRegistry CreateBehaviourRegistry()
    {
        var registry = CreateRegistry();
        BehaviourNodes.Register(registry);
        BehaviourNodes.Register(registry);
        foreach (var type in new[] { StepNode, Sense, Condition, Guard, Score, Unbound, Behaving })
        {
            registry.NodeTypes.Register(type);
        }
        return registry;
    }

    public static BehaviourSemantics CreateBehaviour() => new BehaviourSemantics()
        .AddLeaf(StepNode.Id, StepLeaf.Instance)
        .AddLeaf(Sense.Id, StepLeaf.Instance)
        .AddLeaf(Condition.Id, ConditionLeaf.Instance)
        .AddGuard(Guard.Id, ConditionGuard.Instance)
        .AddScore(Score.Id, new NumberScore());

    public static GraphEditor CreateTreeEditor(GraphTypeRegistry? registry = null)
    {
        var data = CreateDataflow();
        return new(new(registry ?? CreateBehaviourRegistry()), data.Conversions,
            [.. data.Rules, .. CreateState().Rules, .. CreateBehaviour().Rules]);
    }

    /// <summary>Adds a node under a parent, after its earlier children unless an order is given.</summary>
    public static AddNodeCommand Under(
        this GraphEditor editor,
        AddNodeCommand parent,
        NodeType type,
        object? payload = null,
        int? order = null,
        bool reactive = false,
        double weight = 1,
        StableId? signal = null)
    {
        var children = BehaviourNodes.ChildrenOf(editor.Document, editor.Document.GetNode(parent.NodeId));
        var annotations = new Dictionary<StableId, object>
        {
            [BehaviourNodes.Order.Id] = order ?? children.Count,
            [BehaviourNodes.Weight.Id] = weight,
            [BehaviourNodes.Reactive.Id] = reactive,
        };
        if (signal is { } named)
        {
            annotations[BehaviourNodes.Signal.Id] = named;
        }
        var command = new AddNodeCommand(type, payload ?? type.DefaultPayload?.Invoke()) { Annotations = annotations };
        Require(editor.Execute(command));
        var output = parent.Type.Ports.Single(static port =>
            port.TypeId == BehaviourNodes.FlowTypeId && port.Direction == PortDirection.Output);
        Require(editor.Connect(parent.PortId(output.Key), command.PortId(BehaviourNodes.ParentKey)));
        return command;
    }

    public static AddNodeCommand Step(
        this GraphEditor editor,
        AddNodeCommand parent,
        string name,
        NodeStatus result = NodeStatus.Running,
        double weight = 1) => editor.Under(parent, StepNode, new Step(name, result), weight: weight);

    /// <summary>Adds a variable and a node reading it into an input.</summary>
    public static GraphVariable Feed(
        this GraphEditor editor,
        AddNodeCommand node,
        StableId input,
        PortType type,
        object value)
    {
        var variable = editor.Variable(type, value);
        var read = editor.AddNode(DataflowNodes.GetVariable, new VariableReference(variable.Id));
        Require(editor.Connect(read.Port(0), node.PortId(input)));
        return variable;
    }

    public static GraphVariable Variable(
        this GraphEditor editor,
        PortType type,
        object? value,
        VariableScope scope = VariableScope.Local,
        ElementId? id = null)
    {
        var variable = new GraphVariable(id ?? ElementId.New(), $"v{editor.Document.Variables.Count}", type.Id, scope)
        {
            DefaultValue = value,
        };
        Require(editor.Execute(new SetVariableCommand(variable)));
        return variable;
    }

    static void Require(CommandResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join("; ", result.Diagnostics));
        }
    }

    /// <summary>Logs and counts its ticks in instance memory.</summary>
    sealed class StepLeaf : IBehaviourLeaf
    {
        public static StepLeaf Instance { get; } = new();

        public int MemorySize => sizeof(int);

        public IReadOnlyList<Type> RequiredFeatures => [typeof(Stage)];

        public void OnEnter(BehaviourContext context) => Log(context, "enter");

        public NodeStatus OnTick(BehaviourContext context)
        {
            context.Memory<int>()++;
            var step = (Step)context.Payload!;
            var acts = context.Evaluation.Get<Stage>().Acts;
            return acts.TryGetValue(step.Name, out var act) ? act(context) : step.Result;
        }

        public void OnExit(BehaviourContext context, BehaviourExit reason)
        {
            Log(context, reason switch
            {
                BehaviourExit.Success => "success",
                BehaviourExit.Failure => "failure",
                _ => "aborted",
            });
            if (context.Evaluation.Get<Stage>().Exits.TryGetValue(((Step)context.Payload!).Name, out var exit))
            {
                exit(context);
            }
        }

        static void Log(BehaviourContext context, string what)
        {
            // The allocation test ticks without names, so that it measures the program and not the log.
            if (((Step)context.Payload!).Name is { Length: > 0 } name)
            {
                context.Evaluation.Get<Stage>().Log.Add($"{name}:{what}");
            }
        }
    }

    sealed class NumberScore : IBehaviourScore
    {
        double IBehaviourScore.Score(BehaviourContext context) =>
            context.Read<double>(context.PortIndex(BehaviourNodes.ScoreKey));
    }

    sealed class StepSerializer : IValueSerializer
    {
        public void Write(Utf8JsonWriter writer, object? value) =>
            writer.WriteStringValue($"{((Step)value!).Name}:{((Step)value).Result}");

        public object? Read(JsonElement element) => element.GetString()!.Split(':') is [var name, var result]
            ? new Step(name, Enum.Parse<NodeStatus>(result))
            : null;
    }
}

/// <summary>One instance of a compiled tree and the stage its leaves act on.</summary>
sealed class Actor
{
    readonly BehaviourProgram program;

    public Actor(GraphEditor editor, long? seed = null, Stage? stage = null)
        : this(editor.Document, seed, stage)
    {
    }

    public Actor(GraphDocument document, long? seed = null, Stage? stage = null)
    {
        Stage = stage ?? new();
        Context = new EvaluationContext().Set(Stage);
        var layout = new InstanceLayoutBuilder();
        var diagnostics = new DiagnosticBag();
        Data = CompileData(CreateDataflow(), document, layout);
        program = BehaviourDomain.CreateBehaviour().Compile(document, layout, Data, diagnostics) ??
                  throw new InvalidOperationException(string.Join("; ", diagnostics));
        Instances = new(layout.Build());
        Instance = Instances.Allocate();
        if (seed is { } value)
        {
            program.Seed(Instances, Instance, value);
        }
    }

    public Stage Stage { get; }

    public EvaluationContext Context { get; }

    public DataflowProgram Data { get; }

    public BehaviourProgram Program => program;

    public InstanceBuffer Instances { get; }

    public InstanceHandle Instance { get; }

    public NodeStatus Tick(double seconds = 0.1)
    {
        program.Tick(Context, Instances, Instance, seconds);
        return program.Status(Instances, Instance, program.Trees[0]);
    }

    /// <summary>The first letter of each tick's result.</summary>
    public string Ticks(int count, double seconds = 0.1) =>
        string.Concat(Enumerable.Range(0, count).Select(_ => Tick(seconds).ToString()[0]));

    public void Interrupt() => program.Interrupt(Context, Instances, Instance);

    public void Set<T>(GraphVariable variable, T value) where T : unmanaged =>
        Data.SetVariable(Instances, Instance, variable.Id, value);

    public T Get<T>(GraphVariable variable) where T : unmanaged =>
        Data.GetVariable<T>(Instances, Instance, variable.Id);
}
