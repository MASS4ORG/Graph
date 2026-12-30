using static MASS4.Graph.Behaviour.NodeStatus;
using static MASS4.Graph.Semantics.Tests.BehaviourDomain;

namespace MASS4.Graph.Interpreter.Tests;

/// <summary>Behaviour trees, state machines and dataflow in one document.</summary>
public class BehaviourTests
{
    [Test]
    public async Task AStateRunsItsTreeOnlyWhileItIsCurrent()
    {
        var pawn = Pawn.Build();
        var run = new Runner(pawn.Editor.Document);

        run.Tick();
        run.Graph.Raise(run.Instances, run.Instance, Go.Id);
        run.Tick();
        run.Tick();
        run.Graph.Raise(run.Instances, run.Instance, Stop.Id);
        run.Tick();

        await Assert.That(string.Join(' ', run.Stage.Log))
            .IsEqualTo("Work:enter Work:aborted Flee:enter Flee:aborted Work:enter");
        await Assert.That(run.Observe()[pawn.Calm.NodeId]).IsEqualTo(Running);
        await Assert.That(run.Observe()[pawn.Panic.NodeId]).IsEqualTo(Failure);
    }

    [Test]
    public async Task ALeafMovesTheMachineWithASignal()
    {
        var pawn = Pawn.Build();
        var run = new Runner(pawn.Editor.Document);
        run.Stage.Acts["Work"] = static context =>
        {
            context.Raise(Go.Id);
            return Running;
        };

        run.Tick();
        var during = run.State;
        run.Tick();

        await Assert.That(during).IsEqualTo(pawn.Calm.NodeId);
        await Assert.That(run.State).IsEqualTo(pawn.Panic.NodeId);
        await Assert.That(string.Join(' ', run.Stage.Log)).IsEqualTo("Work:enter Work:aborted Flee:enter");
    }

    [Test]
    public async Task ASelfTransitionStartsTheTreeOver()
    {
        var pawn = Pawn.Build();
        var again = pawn.Editor.AddTransition(StateNodes.Transition, Stop.Id);
        pawn.Editor.Wire(pawn.Calm, 1, again, 0);
        pawn.Editor.Wire(again, 1, pawn.Calm, 0);
        var run = new Runner(pawn.Editor.Document);

        run.Tick();
        run.Graph.Raise(run.Instances, run.Instance, Stop.Id);
        run.Tick();

        await Assert.That(string.Join(' ', run.Stage.Log)).IsEqualTo("Work:enter Work:aborted Work:enter");
    }

    [Test]
    public async Task OneVariableDrivesATransitionAConditionAndDataflow()
    {
        // fear > 0.5 guards the transition, and the same variable feeds the guard of the root tree.
        var pawn = Pawn.Build();
        var editor = pawn.Editor;
        var fear = editor.Variable(Number, 0.0);
        var read = editor.AddNode(DataflowNodes.GetVariable, new VariableReference(fear.Id));
        var limit = editor.AddNode(Constant, new ConstantPayload(0.5));
        var afraid = editor.AddNode(GreaterThan);
        editor.Wire(read, 0, afraid, 0);
        editor.Wire(limit, 0, afraid, 1);
        var flee = editor.AddTransition(Guarded);
        editor.Wire(pawn.Calm, 1, flee, 0);
        editor.Wire(flee, 1, pawn.Panic, 0);
        editor.Wire(afraid, 2, flee, 2);
        var selector = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Selector, reactive: true);
        var guard = editor.Under(selector, Guard, reactive: true);
        editor.Connect(afraid.Port(2), guard.PortId(BehaviourNodes.ConditionKey));
        editor.Step(guard, "Scream");
        editor.Step(selector, "Breathe");
        var run = new Runner(editor.Document);
        run.Stage.Acts["Work"] = context =>
        {
            context.SetVariable(fear.Id, 1.0);
            return Running;
        };

        run.Tick();
        run.Tick();

        await Assert.That(run.State).IsEqualTo(pawn.Panic.NodeId);
        await Assert.That(run.Stage.Log.Contains("Breathe:aborted")).IsTrue();
        await Assert.That(run.Program.IsRunning(run.Instances, run.Instance, guard.NodeId)).IsTrue();
    }

    [Test]
    public async Task StoppingAnInstanceReleasesWhatRuns()
    {
        var run = new Runner(Pawn.Build().Editor.Document);

        run.Tick();
        run.Graph.Stop(run.Context, run.Instances, run.Instance);

        await Assert.That(string.Join(' ', run.Stage.Log)).IsEqualTo("Work:enter Work:aborted");
        await Assert.That(run.Graph.RequiredFeatures).Contains(typeof(Stage));
        await Assert.That(run.Graph.RequiredFeatures.Count(static type => type == typeof(StateTime))).IsEqualTo(1);
    }

    [Test]
    public async Task SignalsReachATreeWithoutAStateMachine()
    {
        var editor = CreateTreeEditor();
        editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.OnSignal, signal: Go.Id);
        var run = new Runner(editor.Document);

        await Assert.That(run.Graph.Raise(run.Instances, run.Instance, Go.Id)).IsTrue();
        await Assert.That(run.Graph.Raise(run.Instances, run.Instance, Id(499))).IsFalse();
        run.Tick();
        await Assert.That(run.Observe().Values).Contains(Success);
        await Assert.That(run.Graph.StateMachine).IsNull();
    }

    [Test]
    public async Task AnInterpreterWithoutBehaviourIgnoresTrees()
    {
        var pawn = Pawn.Build();

        var graph = (InterpretedGraph)new GraphInterpreter(CreateDataflow(), null, CreateState().AddState(Behaving.Id,
            new Still())).Compile(pawn.Editor.Document).Graph!;

        await Assert.That(graph.Behaviour).IsNull();
    }

    [Test]
    public async Task TheInterpreterMatchesItselfOnAComposedDocument()
    {
        var pawn = Pawn.Build();
        var fear = pawn.Editor.Variable(Number, 0.0);
        pawn.Editor.Under(pawn.Editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Wait, new WaitSettings(1, 0.5));
        var scenario = new Scenario("behaviour", 3,
        [
            new EvaluateStep(0.1), new RaiseStep(Go.Id, Instance: 1), new EvaluateStep(0.4),
            new SetVariableStep(fear.Id, 1.0), new RaiseStep(Stop.Id), new EvaluateStep(0.4), new EvaluateStep(0.4),
        ])
        {
            CreateContext = static () => new EvaluationContext().Set(new Stage()),
        };

        var report = await DifferentialHarness.CompareAsync(new(pawn.Editor.Document), CreateInterpreter(),
            CreateInterpreter(), scenario);

        await Assert.That(report.Equivalent).IsTrue();
    }

    static GraphInterpreter CreateInterpreter() => new(CreateDataflow(), CreateControl(),
        CreateState().AddState(Behaving.Id, new Still()), CreateBehaviour());

    /// <summary>Entry → Calm ↔ Panic by the Go and Stop signals; each state owns a tree of one leaf.</summary>
    sealed record Pawn(GraphEditor Editor, AddNodeCommand Calm, AddNodeCommand Panic)
    {
        public static Pawn Build()
        {
            var editor = CreateTreeEditor();
            var entry = editor.AddNode(StateNodes.Entry);
            var calm = editor.AddNode(Behaving);
            var panic = editor.AddNode(Behaving);
            var alarm = editor.AddTransition(StateNodes.Transition, Go.Id);
            var relax = editor.AddTransition(StateNodes.Transition, Stop.Id);
            editor.Wire(entry, 0, calm, 0);
            editor.Wire(calm, 1, alarm, 0);
            editor.Wire(alarm, 1, panic, 0);
            editor.Wire(panic, 1, relax, 0);
            editor.Wire(relax, 1, calm, 0);
            editor.Step(calm, "Work");
            editor.Step(panic, "Flee");
            return new(editor, calm, panic);
        }
    }

    sealed class Still : IStateNode;

    sealed class Runner
    {
        public Runner(GraphDocument document)
        {
            var result = CreateInterpreter().Compile(document);
            Graph = (InterpretedGraph?)result.Graph ??
                    throw new InvalidOperationException(string.Join("; ", result.Diagnostics));
            Context = new EvaluationContext().Set(Stage).Set(new StateTime { DeltaSeconds = 0.1 });
            Instances = new(Graph.InstanceLayout);
            Instance = Instances.Allocate();
            Graph.Initialize(Context, Instances, Instance);
        }

        public InterpretedGraph Graph { get; }

        public BehaviourProgram Program => Graph.Behaviour!;

        public Stage Stage { get; } = new();

        public EvaluationContext Context { get; }

        public InstanceBuffer Instances { get; }

        public InstanceHandle Instance { get; }

        public ElementId State => Graph.StateMachine!.CurrentState(Instances, Instance).Id;

        public void Tick() => Graph.EvaluateAsync(Context, Instances, Instance).AsTask().GetAwaiter().GetResult();

        public Dictionary<ElementId, object?> Observe()
        {
            List<GraphObservation> observations = [];
            Graph.Observe(Context, Instances, Instance, observations);
            return observations.ToDictionary(static seen => seen.Element, static seen => seen.Value);
        }
    }
}
