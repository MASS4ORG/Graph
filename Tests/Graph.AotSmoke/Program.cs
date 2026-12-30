using MASS4.Graph;
using MASS4.Graph.Behaviour;
using MASS4.Graph.Dataflow;
using MASS4.Graph.Interpreter;
using MASS4.Graph.Samples.Compositor;
using MASS4.Graph.Samples.Compositor.Generated;
using MASS4.Graph.Samples.Fsm;
using MASS4.Graph.Samples.Fsm.Generated;
using MASS4.Graph.Samples.Shader;
using MASS4.Graph.Samples.Shader.Generated;

var shader = new ShaderModule();
var materials = new GraphTypeRegistry().Add(shader);
var material = MaterialExample.Build(shader.CreateDataflow(), materials);
var guard = new GuardModule();
var states = new GraphTypeRegistry().Add(guard);
var machine = GeneratedGuardExample.Build(guard, states);
var compositor = new CompositorModule();
var frames = new GraphTypeRegistry().Add(compositor);
var composition = CompositionExample.Build(compositor.CreateDataflow(), frames);
Check(material.Document, materials, new(shader.CreateDataflow()));
Check(machine.Document, states, new(guard.CreateDataflow(), state: guard.CreateState()));
Check(composition.Document, frames, new(compositor.CreateDataflow()));
CheckTypedTrigger(machine, states, guard);
CheckCompiled("material.graph.json", materials, new(shader.CreateDataflow()), MaterialGraph.Backend,
    new EvaluationContext().Set(new Fragment()));
CheckCompiled("guard.graph.json", states, new(guard.CreateDataflow(), state: guard.CreateState()), GuardGraph.Backend,
    new EvaluationContext().Set(new MASS4.Graph.State.StateTime { DeltaSeconds = .1 }));
CheckCompiled("composition.graph.json", frames, new(compositor.CreateDataflow()), CompositionGraph.Backend,
    new EvaluationContext().Set(new Timeline { Seconds = .5 }).Set(new RenderSettings { Width = 4, Height = 3 }));
CheckBehaviour();
Console.WriteLine("The three generated samples and a behaviour tree registered, persisted, compiled and ran with " +
                  "reflection disabled.");

static void Check(GraphDocument document, GraphTypeRegistry registry, GraphInterpreter interpreter)
{
    var saved = GraphJson.Serialize(document);
    var loaded = GraphJson.Deserialize(saved, registry);
    if (loaded.Diagnostics.Count != 0 || interpreter.Compile(loaded.Document!).Graph is null)
    {
        throw new InvalidOperationException("Generated registration failed the AOT contract.");
    }
}

static void CheckTypedTrigger(GuardExample example, GraphTypeRegistry registry, GuardModule module)
{
    var loaded = GraphJson.Deserialize(GraphJson.Serialize(example.Document), registry).Document!;
    var graph = new GraphInterpreter(module.CreateDataflow(), state: module.CreateState()).Compile(loaded).Graph!;
    var instances = new InstanceBuffer(graph.InstanceLayout);
    var instance = instances.Allocate();
    var context = new EvaluationContext().Set(new MASS4.Graph.State.StateTime { DeltaSeconds = .1 });
    graph.Initialize(context, instances, instance);
    var raised = SeePlayer.Raise(graph, instances, instance);
    var evaluation = graph.EvaluateAsync(context, instances, instance);
    if (!raised || !evaluation.IsCompleted || ((InterpretedGraph)graph).StateMachine!.CurrentState(instances, instance).Id != example.Chase)
    {
        throw new InvalidOperationException("Typed triggers failed the AOT contract.");
    }
    evaluation.GetAwaiter().GetResult();
}

static void CheckBehaviour()
{
    var registry = new GraphTypeRegistry();
    BehaviourNodes.Register(registry);
    var tree = Saved(registry, BehaviourNodes.Wait);
    var subtree = BehaviourSubtrees.CreateNodeType(tree, "Subtree");
    registry.NodeTypes.Register(subtree);
    var document = Saved(registry, subtree);
    var graph = new GraphInterpreter(new DataflowSemantics(), null, null, new BehaviourSemantics())
        .Compile(BehaviourSubtrees.Inline(document, id => id == tree.AssetId ? tree : null)).Graph;
    var seen = graph is null
        ? []
        : Run(graph, new EvaluationContext().Set(new MASS4.Graph.State.StateTime { DeltaSeconds = 2 }));
    if (seen is not [{ Value: NodeStatus.Running }])
    {
        throw new InvalidOperationException("Behaviour trees failed the AOT contract.");
    }
}

static GraphDocument Saved(GraphTypeRegistry registry, NodeType first)
{
    var editor = new GraphEditor(new(registry));
    var root = new AddNodeCommand(BehaviourNodes.Root);
    var child = new AddNodeCommand(first, first.DefaultPayload?.Invoke());
    editor.Execute(root);
    editor.Execute(child);
    editor.Connect(root.PortId(BehaviourNodes.ChildKey), child.PortId(BehaviourNodes.ParentKey));
    return GraphJson.Deserialize(GraphJson.Serialize(editor.Document), registry).Document!;
}

static void CheckCompiled(string asset, GraphTypeRegistry registry, GraphInterpreter interpreter, IGraphBackend backend,
    EvaluationContext context)
{
    var document = GraphJson.Deserialize(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", asset)), registry).Document!;
    var expected = Run(interpreter.Compile(document).Graph!, context);
    var compiled = backend.CompileAsync(new(document));
    var actual = compiled.IsCompleted ? Run(compiled.Result.Graph!, context) : [];
    if (expected.Count == 0 || expected.Count != actual.Count ||
        expected.Zip(actual).Any(static pair => pair.First.Element != pair.Second.Element ||
            (pair.First.Value is not Frame && !Equals(pair.First.Value, pair.Second.Value))))
    {
        throw new InvalidOperationException($"The generated backend of {asset} diverged from the interpreter.");
    }
}

static List<GraphObservation> Run(ICompiledGraph graph, EvaluationContext context)
{
    var instances = new InstanceBuffer(graph.InstanceLayout);
    var instance = instances.Allocate();
    graph.Initialize(context, instances, instance);
    var evaluation = graph.EvaluateAsync(context, instances, instance);
    if (!evaluation.IsCompleted)
    {
        throw new InvalidOperationException("Backends evaluate synchronously.");
    }
    evaluation.GetAwaiter().GetResult();
    List<GraphObservation> observations = [];
    graph.Observe(context, instances, instance, observations);
    return observations;
}
