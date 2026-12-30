using static MASS4.Graph.Behaviour.NodeStatus;
using static MASS4.Graph.Semantics.Tests.BehaviourDomain;

namespace MASS4.Graph.Semantics.Tests;

/// <summary>Trees that run other documents' trees.</summary>
public class BehaviourSubtreeTests
{
    [Test]
    public async Task ExposedVariablesAreThePortsOfTheReferencingNode()
    {
        // The subtree doubles its input into its output.
        var tree = CreateTreeEditor();
        var amount = tree.Variable(Number, 1.0, VariableScope.Input);
        var result = tree.Variable(Number, 0.0, VariableScope.Output);
        tree.Under(tree.AddNode(BehaviourNodes.Root), StepNode, new Step("inner", Success));
        var library = new Library(tree);
        var editor = CreateTreeEditor(library.Registry);
        var sequence = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Sequence);
        var wired = editor.Under(sequence, library.TypeOf(tree));
        var idle = editor.Under(sequence, library.TypeOf(tree));
        var input = editor.Feed(wired, new(amount.Id.Value), Number, 4.0);
        var doubled = editor.AddNode(Scale);
        Connect(editor, wired.PortId(new(result.Id.Value)), doubled.Port(0));
        var after = editor.Under(sequence, Sense, new Step("after", Success));
        Connect(editor, doubled.Port(1), after.Port(1));
        var actor = new Actor(library.Inline(editor.Document));
        List<double> seen = [];
        var runs = 0;
        actor.Stage.Acts["inner"] = context =>
        {
            var owner = runs++ % 2 == 0 ? wired : idle;
            var value = context.GetVariable<double>(BehaviourSubtrees.InnerId(owner.NodeId, amount.Id));
            seen.Add(value);
            context.SetVariable(BehaviourSubtrees.InnerId(owner.NodeId, result.Id), value * 2);
            return Success;
        };
        actor.Stage.Acts["after"] = context =>
        {
            seen.Add(context.Read<double>(1));
            return Success;
        };

        await Assert.That(actor.Tick()).IsEqualTo(Success);
        actor.Set(input, 5.0);
        actor.Tick();

        await Assert.That(string.Join(' ', seen)).IsEqualTo("4 1 16 5 1 20");
    }

    [Test]
    public async Task EveryReferenceHasPrivateVariablesAndExternalOnesAreShared()
    {
        var shared = ElementId.New();
        var tree = CreateTreeEditor();
        var count = tree.Variable(Number, 0.0);
        tree.Variable(Number, 0.0, VariableScope.External, shared);
        tree.Under(tree.AddNode(BehaviourNodes.Root), StepNode, new Step("inner", Success));
        var library = new Library(tree);
        var editor = CreateTreeEditor(library.Registry);
        editor.Variable(Number, 0.0, VariableScope.External, shared);
        var sequence = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Sequence);
        AddNodeCommand[] references =
            [editor.Under(sequence, library.TypeOf(tree)), editor.Under(sequence, library.TypeOf(tree))];
        var inlined = library.Inline(editor.Document);
        var actor = new Actor(inlined);
        var runs = 0;
        actor.Stage.Acts["inner"] = context =>
        {
            foreach (var id in new[] { BehaviourSubtrees.InnerId(references[runs++ % 2].NodeId, count.Id), shared })
            {
                context.SetVariable(id, context.GetVariable<double>(id) + 1);
            }
            return Success;
        };

        actor.Ticks(3);

        await Assert.That(actor.Data.GetVariable<double>(actor.Instances, actor.Instance, shared)).IsEqualTo(6);
        foreach (var reference in references)
        {
            await Assert.That(actor.Data.GetVariable<double>(actor.Instances, actor.Instance,
                BehaviourSubtrees.InnerId(reference.NodeId, count.Id))).IsEqualTo(3);
        }
        await Assert.That(inlined.Variables.Count).IsEqualTo(3);
    }

    [Test]
    public async Task NestedTreesThatShareAVariableIdentityStayApart()
    {
        // A copied document keeps its identities, so a tree and the tree it runs may declare the same variable.
        var id = ElementId.New();
        var inner = CreateTreeEditor();
        inner.Variable(Number, 1.0, VariableScope.Input, id);
        inner.Step(inner.AddNode(BehaviourNodes.Root), "leaf");
        var registry = CreateBehaviourRegistry();
        var innerType = BehaviourSubtrees.CreateNodeType(inner.Document, "inner");
        registry.NodeTypes.Register(innerType);
        var outer = CreateTreeEditor(registry);
        outer.Variable(Number, 2.0, VariableScope.Input, id);
        var nested = outer.Under(outer.AddNode(BehaviourNodes.Root), innerType);
        Connect(outer, outer.AddNode(DataflowNodes.GetVariable, new VariableReference(id)).Port(0),
            nested.PortId(new(id.Value)));
        var outerType = BehaviourSubtrees.CreateNodeType(outer.Document, "outer");
        registry.NodeTypes.Register(outerType);
        var editor = CreateTreeEditor(registry);
        var reference = editor.Under(editor.AddNode(BehaviourNodes.Root), outerType);
        editor.Feed(reference, new(id.Value), Number, 9.0);
        var actor = new Actor(BehaviourSubtrees.Inline(editor.Document,
            type => type == innerType.Id ? inner.Document : type == outerType.Id ? outer.Document : null));

        await Assert.That(actor.Tick()).IsEqualTo(Running);

        var outerId = BehaviourSubtrees.InnerId(reference.NodeId, id);
        await Assert.That(actor.Data.GetVariable<double>(actor.Instances, actor.Instance, outerId)).IsEqualTo(9);
        await Assert.That(actor.Data.Variables.Count).IsEqualTo(3);
        await Assert.That(actor.Data.Variables.Except([outerId]).Select(variable =>
                actor.Data.GetVariable<double>(actor.Instances, actor.Instance, variable)))
            .IsEquivalentTo([9.0, 9.0]);
    }

    [Test]
    public async Task AnAbortReachesIntoASubtree()
    {
        var tree = CreateTreeEditor();
        tree.Step(tree.Under(tree.AddNode(BehaviourNodes.Root), BehaviourNodes.Sequence), "inner");
        var library = new Library(tree);
        var editor = CreateTreeEditor(library.Registry);
        editor.Under(editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Timeout, new TimeoutSettings(1)),
            library.TypeOf(tree));
        var actor = new Actor(library.Inline(editor.Document));

        await Assert.That(actor.Ticks(3, 0.5)).IsEqualTo("RRF");
        await Assert.That(string.Join(' ', actor.Stage.Log)).IsEqualTo("inner:enter inner:aborted");
    }

    [Test]
    public async Task TreesThatRunThemselvesOrAreMissingDoNotCompile()
    {
        var registry = CreateBehaviourRegistry();
        var editor = CreateTreeEditor(registry);
        var self = BehaviourSubtrees.CreateNodeType(editor.Document, "self");
        registry.NodeTypes.Register(self);
        editor.Under(editor.AddNode(BehaviourNodes.Root), self);

        Func<StableId, GraphDocument?>[] finders = [id => id == self.Id ? editor.Document : null, static _ => null];
        foreach (var find in finders)
        {
            var inlined = BehaviourSubtrees.Inline(editor.Document, find);
            var diagnostics = new DiagnosticBag();
            var program = CreateBehaviour().Compile(inlined, new(), null, diagnostics);

            await Assert.That(ReferenceEquals(inlined, editor.Document)).IsTrue();
            await Assert.That(program).IsNull();
            await Assert.That(diagnostics.Single().Id).IsEqualTo(BehaviourDiagnosticIds.UnboundNode);
        }
    }

    [Test]
    public async Task ASavedScopeWithoutItsTreeDoesNotRun()
    {
        // Authored documents hold no scope; one that does names nodes that are not there.
        var tree = CreateTreeEditor();
        tree.Step(tree.AddNode(BehaviourNodes.Root), "inner");
        var library = new Library(tree);
        var editor = CreateTreeEditor(library.Registry);
        editor.Under(editor.AddNode(BehaviourNodes.Root), library.TypeOf(tree),
            new SubtreeScope(Guid.NewGuid(), [], []));

        await Assert.That(new Actor(editor).Tick()).IsEqualTo(Failure);
    }

    static void Connect(GraphEditor editor, ElementId from, ElementId to)
    {
        var result = editor.Connect(from, to);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join("; ", result.Diagnostics));
        }
    }

    /// <summary>One tree registered as a node type.</summary>
    sealed class Library
    {
        readonly GraphEditor tree;
        readonly NodeType type;

        public Library(GraphEditor tree)
        {
            this.tree = tree;
            Registry = CreateBehaviourRegistry();
            type = BehaviourSubtrees.CreateNodeType(tree.Document, "subtree");
            Registry.NodeTypes.Register(type);
        }

        public GraphTypeRegistry Registry { get; }

        public NodeType TypeOf(GraphEditor _) => type;

        public GraphDocument Inline(GraphDocument document) =>
            BehaviourSubtrees.Inline(document, id => id == type.Id ? tree.Document : null);
    }
}
