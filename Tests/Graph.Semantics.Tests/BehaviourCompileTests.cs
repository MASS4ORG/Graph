using static MASS4.Graph.Behaviour.NodeStatus;
using static MASS4.Graph.Semantics.Tests.BehaviourDomain;

namespace MASS4.Graph.Semantics.Tests;

/// <summary>What the compiler accepts and reports, and how trees are saved.</summary>
public class BehaviourCompileTests
{
    [Test]
    public async Task ADocumentNeedsOneRootWithAChild()
    {
        var none = CreateTreeEditor();
        none.AddNode(BehaviourNodes.Sequence);
        var several = CreateTreeEditor();
        several.Step(several.AddNode(BehaviourNodes.Root), "A");
        several.AddNode(BehaviourNodes.Root);

        await Assert.That(Errors(none)).IsEqualTo(BehaviourDiagnosticIds.RootCount);
        await Assert.That(Errors(several))
            .IsEqualTo($"{BehaviourDiagnosticIds.RootCount} {BehaviourDiagnosticIds.MissingChild}");
        await Assert.That(new BehaviourSemantics().Participates(CreateTreeEditor().Document)).IsFalse();
    }

    [Test]
    public async Task ANodeHasOneParent()
    {
        var editor = CreateTreeEditor();
        var sequence = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Sequence);
        var other = editor.Under(sequence, BehaviourNodes.Selector);
        var shared = editor.Step(sequence, "A");

        var second = editor.Connect(other.PortId(BehaviourNodes.ChildrenKey), shared.PortId(BehaviourNodes.ParentKey));

        // The parent input takes one edge, so a second parent replaces or fails and a document never holds two.
        await Assert.That(editor.Document.GetEdges(shared.PortId(BehaviourNodes.ParentKey)).Count).IsEqualTo(1);
        await Assert.That(second.Succeeded ? "" : Errors(editor)).IsEqualTo("");
    }

    [Test]
    public async Task ALoopThatHangsFromNoRootIsUnreachable()
    {
        var editor = CreateTreeEditor();
        editor.Step(editor.AddNode(BehaviourNodes.Root), "A");
        var a = editor.AddNode(BehaviourNodes.Sequence);
        var b = editor.Under(a, BehaviourNodes.Sequence);
        editor.Connect(b.PortId(BehaviourNodes.ChildrenKey), a.PortId(BehaviourNodes.ParentKey));

        await Assert.That(Errors(editor)).IsEqualTo("");
        await Assert.That(Warnings(editor))
            .IsEqualTo($"{BehaviourDiagnosticIds.Unreachable} {BehaviourDiagnosticIds.Unreachable}");
    }

    [Test]
    public async Task IncompleteTreesAreReported()
    {
        var editor = CreateTreeEditor();
        var sequence = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Sequence);
        editor.Under(sequence, BehaviourNodes.Inverter);
        editor.Under(sequence, BehaviourNodes.Selector);
        editor.Under(sequence, Unbound);
        editor.Under(sequence, BehaviourNodes.Raise);
        editor.Under(sequence, StepNode, new Step("tie", Success), order: 0);
        editor.Step(editor.Under(sequence, Score), "scored");

        await Assert.That(Errors(editor)).IsEqualTo(string.Join(' ', BehaviourDiagnosticIds.MissingChild,
            BehaviourDiagnosticIds.InvalidSignal, BehaviourDiagnosticIds.UnboundNode));
        await Assert.That(Warnings(editor)).IsEqualTo(string.Join(' ', BehaviourDiagnosticIds.EmptyComposite,
            BehaviourDiagnosticIds.OrderTie, BehaviourDiagnosticIds.MisplacedScore));
    }

    [Test]
    public async Task SettingsOutOfRangeAreReported()
    {
        (NodeType Type, object? Settings)[] broken =
        [
            (BehaviourNodes.Parallel, new ParallelSettings(ParallelPolicy.RequireCount, ParallelPolicy.RequireOne, 2)),
            (BehaviourNodes.Parallel,
                new ParallelSettings(ParallelPolicy.RequireOne, ParallelPolicy.RequireCount, FailureCount: 0)),
            (BehaviourNodes.UtilitySelector, new UtilitySettings(double.NaN)),
            (BehaviourNodes.ForceStatus, new ForceStatusSettings(Running)),
            (BehaviourNodes.Repeat, new RepeatSettings(-1, RepeatUntil.Count)),
            (BehaviourNodes.Timeout, new TimeoutSettings(-1)),
            (BehaviourNodes.Cooldown, new CooldownSettings(double.PositiveInfinity, CooldownAfter.Any)),
            (BehaviourNodes.Wait, new WaitSettings(1, -1)),
            (BehaviourNodes.Wait, "not settings"),
        ];
        foreach (var (type, settings) in broken)
        {
            var editor = CreateTreeEditor();
            var node = editor.Under(editor.AddNode(BehaviourNodes.Root), type, settings);
            if (type != BehaviourNodes.Wait)
            {
                editor.Step(node, "A");
            }

            await Assert.That(Errors(editor)).IsEqualTo(BehaviourDiagnosticIds.InvalidSettings);
        }
    }

    [Test]
    public async Task WeightsMustBeNumbersOfZeroOrMore()
    {
        var editor = CreateTreeEditor();
        editor.Step(editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.RandomChoice), "A", weight: -1);

        await Assert.That(Errors(editor)).IsEqualTo(BehaviourDiagnosticIds.InvalidSettings);
    }

    [Test]
    public async Task AUtilitySelectorHasALimitOfChildren()
    {
        var editor = CreateTreeEditor();
        var utility = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.UtilitySelector);
        for (var i = 0; i < 65; i++)
        {
            editor.Step(utility, "A");
        }

        await Assert.That(Errors(editor)).IsEqualTo(BehaviourDiagnosticIds.InvalidSettings);
    }

    [Test]
    public async Task EditorsRejectSignalsThatDoNotFit()
    {
        var editor = CreateTreeEditor();
        var annotations = new Dictionary<StableId, object> { [BehaviourNodes.Signal.Id] = Go.Id };
        var unknown = new Dictionary<StableId, object> { [BehaviourNodes.Signal.Id] = Id(499) };

        var misplaced = editor.Execute(new AddNodeCommand(BehaviourNodes.Wait) { Annotations = annotations });
        var unregistered = editor.Execute(new AddNodeCommand(BehaviourNodes.Raise) { Annotations = unknown });

        await Assert.That(misplaced.Diagnostics.Single().Id).IsEqualTo(BehaviourDiagnosticIds.InvalidSignal);
        await Assert.That(unregistered.Diagnostics.Select(static d => d.Id))
            .Contains(BehaviourDiagnosticIds.InvalidSignal);
    }

    [Test]
    public async Task ANodeTypeHasOneRole()
    {
        await Assert.That(() => CreateBehaviour().AddLeaf(StepNode.Id, ConditionLeaf.Instance))
            .ThrowsExactly<ArgumentException>();
        await Assert.That(() => CreateBehaviour().AddLeaf(BehaviourNodes.Wait.Id, ConditionLeaf.Instance))
            .ThrowsExactly<ArgumentException>();
    }

    [Test]
    public async Task PartsCheckTheirNodes()
    {
        var editor = CreateTreeEditor();
        editor.Under(editor.AddNode(BehaviourNodes.Root), Unbound);
        var diagnostics = new DiagnosticBag();

        var program = CreateBehaviour().AddLeaf(Unbound.Id, new Picky())
            .Compile(editor.Document, new(), null, diagnostics);

        await Assert.That(program).IsNull();
        await Assert.That(diagnostics.Select(static d => d.Id)).IsEquivalentTo(["T1", "T2"]);
    }

    [Test]
    public async Task TreesSurviveSaving()
    {
        var editor = CreateTreeEditor();
        var parallel = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Parallel,
            new ParallelSettings(ParallelPolicy.RequireCount, ParallelPolicy.RequireAll, 2));
        editor.Under(parallel, BehaviourNodes.Raise, signal: Go.Id);
        editor.Step(editor.Under(parallel, BehaviourNodes.Repeat, new RepeatSettings(2, RepeatUntil.Failure)), "A");
        editor.Under(editor.Under(parallel, BehaviourNodes.Cooldown), BehaviourNodes.Wait, new WaitSettings(2, 0.5));
        var saved = GraphJson.Serialize(editor.Document);

        var loaded = GraphJson.Deserialize(saved, CreateBehaviourRegistry());

        await Assert.That(loaded.Diagnostics.Count).IsEqualTo(0);
        await Assert.That(GraphJson.Serialize(loaded.Document!)).IsEqualTo(saved);
        await Assert.That(loaded.Document!.Nodes.Select(static node => node.Payload)
                .OfType<ParallelSettings>().Single())
            .IsEqualTo(new ParallelSettings(ParallelPolicy.RequireCount, ParallelPolicy.RequireAll, 2));
        await Assert.That(new Actor(loaded.Document!).Tick()).IsEqualTo(Running);
    }

    static string Errors(GraphEditor editor) => Codes(editor, DiagnosticSeverity.Error);

    static string Warnings(GraphEditor editor) => Codes(editor, DiagnosticSeverity.Warning);

    static string Codes(GraphEditor editor, DiagnosticSeverity severity)
    {
        var diagnostics = new DiagnosticBag();
        CreateBehaviour().Compile(editor.Document, new(), null, diagnostics);
        return string.Join(' ', diagnostics.Where(found => found.Severity == severity).Select(static found => found.Id)
            .Order(StringComparer.Ordinal));
    }

    sealed class Picky : IBehaviourLeaf
    {
        public NodeStatus OnTick(BehaviourContext context) => Success;

        public void Validate(BehaviourValidation validation)
        {
            validation.Error("T1", $"{validation.Document.Nodes.Count} nodes");
            validation.Warning("T2", validation.Node.TypeId.ToString());
        }
    }
}
