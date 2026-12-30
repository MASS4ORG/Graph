namespace MASS4.Graph.Semantics.Tests;

public class BlackboardTests
{
    [Test]
    public async Task VariablesFeedDataflowWithDefaultsAndPerInstanceValues()
    {
        var data = CreateDataflow();
        var editor = CreateEditor(data);
        var gain = Variable(editor, "gain", Number, 3.0);
        var read = editor.AddNode(DataflowNodes.GetVariable, new VariableReference(gain.Id));
        var doubled = editor.AddNode(Scale);
        editor.Wire(read, 0, doubled, 0);
        var layout = new InstanceLayoutBuilder();
        var program = CompileData(data, editor.Document, layout);
        var instances = new InstanceBuffer(layout.Build());
        var tuned = instances.Allocate();
        var stock = instances.Allocate();
        var context = new EvaluationContext();

        var initial = program.Read<double>(context, instances, tuned, doubled.Port(1));
        program.SetVariable(instances, tuned, gain.Id, 5.0);
        var changed = program.Read<double>(context, instances, tuned, doubled.Port(1));
        var untouched = program.Read<double>(context, instances, stock, doubled.Port(1));
        var stored = program.GetVariable<double>(instances, tuned, gain.Id);
        program.Initialize(instances, tuned);
        program.TryResolve(read.Port(0), out var port);
        var boxedWrite = program.TrySetVariable(instances, stock, gain.Id, 7.0);

        await Assert.That(boxedWrite).IsTrue();
        await Assert.That(program.ReadBoxed(context, instances, stock, port)).IsEqualTo(7.0);

        await Assert.That(initial).IsEqualTo(6);
        await Assert.That(changed).IsEqualTo(10);
        await Assert.That(untouched).IsEqualTo(6);
        await Assert.That(stored).IsEqualTo(5);
        await Assert.That(program.Read<double>(context, instances, tuned, doubled.Port(1))).IsEqualTo(6);
        await Assert.That(program.IsCached(doubled.NodeId)).IsTrue();
        await Assert.That(program.ResolvedType(read.Port(0))).IsEqualTo(Number.Id);
        await Assert.That(program.Variables).Contains(gain.Id);
    }

    [Test]
    public async Task ReferenceVariablesAndUntypedWritesWork()
    {
        var data = CreateDataflow();
        var editor = CreateEditor(data);
        var label = Variable(editor, "label", Text, "abc");
        var read = editor.AddNode(DataflowNodes.GetVariable, new VariableReference(label.Id));
        var length = editor.AddNode(TextLength);
        editor.Wire(read, 0, length, 0);
        var layout = new InstanceLayoutBuilder();
        var program = CompileData(data, editor.Document, layout);
        var instances = new InstanceBuffer(layout.Build());
        var instance = instances.Allocate();
        var context = new EvaluationContext();

        var initial = program.Read<double>(context, instances, instance, length.Port(1));
        program.SetVariableReference(instances, instance, label.Id, "abcdef");
        var longer = program.Read<double>(context, instances, instance, length.Port(1));
        var accepted = program.TrySetVariable(instances, instance, label.Id, "xy");
        var rejected = program.TrySetVariable(instances, instance, label.Id, 4.0);
        var unknown = program.TrySetVariable(instances, instance, ElementId.New(), "z");
        program.TryResolve(read.Port(0), out var port);

        await Assert.That(initial).IsEqualTo(3);
        await Assert.That(longer).IsEqualTo(6);
        await Assert.That(accepted).IsTrue();
        await Assert.That(rejected).IsFalse();
        await Assert.That(unknown).IsFalse();
        await Assert.That(program.GetVariableReference<string>(instances, instance, label.Id)).IsEqualTo("xy");
        await Assert.That(program.ReadBoxed(context, instances, instance, port)).IsEqualTo("xy");
        await Assert.That(() => program.GetVariable<double>(instances, instance, label.Id))
            .ThrowsExactly<InvalidOperationException>();
        await Assert.That(() => program.SetVariable(instances, instance, ElementId.New(), 1.0))
            .ThrowsExactly<KeyNotFoundException>();
    }

    [Test]
    public async Task VariablesCoerceLikeOtherValues()
    {
        var data = CreateDataflow();
        var editor = CreateEditor(data);
        var count = Variable(editor, "count", Int, 3);
        var total = new GraphVariable(ElementId.New(), "total", Number.Id, VariableScope.Output);
        editor.Execute(new SetVariableCommand(total));
        var read = editor.AddNode(DataflowNodes.GetVariable, new VariableReference(count.Id));
        var doubled = editor.AddNode(Scale);
        editor.Wire(read, 0, doubled, 0);
        editor.Wire(read, 0, editor.AddNode(DataflowNodes.Output, new VariableReference(total.Id)), 0);
        var layout = new InstanceLayoutBuilder();
        var program = CompileData(data, editor.Document, layout);
        var instances = new InstanceBuffer(layout.Build());
        var instance = instances.Allocate();
        var context = new EvaluationContext();

        await Assert.That(program.Read<double>(context, instances, instance, doubled.Port(1))).IsEqualTo(6);
        await Assert.That(program.ReadOutput<double>(context, instances, instance, total.Id)).IsEqualTo(3);
    }

    [Test]
    public async Task EditorsRejectBrokenOrMistypedVariableReads()
    {
        var data = CreateDataflow();
        var editor = CreateEditor(data);
        var gain = Variable(editor, "gain", Number, 1.0);
        var flag = Variable(editor, "flow", StateNodes.FlowType, null);
        var read = editor.AddNode(DataflowNodes.GetVariable, new VariableReference(gain.Id));
        var negate = editor.AddNode(Not);

        var mistyped = editor.Link(read, 0, negate, 0);
        var dangling = new VariableReference(ElementId.New());
        var missing = editor.Execute(new AddNodeCommand(DataflowNodes.GetVariable, dangling));
        var notData = editor.Execute(new AddNodeCommand(DataflowNodes.GetVariable, new VariableReference(flag.Id)));
        var orphaning = editor.Execute(new RemoveVariableCommand(gain.Id));

        await Assert.That(mistyped.Diagnostics.Single().Id).IsEqualTo(DataflowDiagnosticIds.TypeConflict);
        await Assert.That(missing.Diagnostics.Single().Id).IsEqualTo(DataflowDiagnosticIds.VariableNotFound);
        await Assert.That(notData.Diagnostics.Single().Id).IsEqualTo(DataflowDiagnosticIds.VariableNotData);
        await Assert.That(orphaning.Diagnostics.Single().Id).IsEqualTo(DataflowDiagnosticIds.VariableNotFound);
        await Assert.That(editor.Document.Variables.Count).IsEqualTo(2);
    }

    [Test]
    public async Task VariableReadsRoundTripThroughJson()
    {
        var data = CreateDataflow();
        var editor = CreateEditor(data);
        var gain = Variable(editor, "gain", Number, 2.0);
        editor.AddNode(DataflowNodes.GetVariable, new VariableReference(gain.Id));

        var loaded = GraphJson.Deserialize(GraphJson.Serialize(editor.Document), CreateRegistry()).Document!;

        await Assert.That(loaded.Nodes.Single().Payload).IsEqualTo(new VariableReference(gain.Id));
        await Assert.That(GraphValidator.Validate(loaded, data.Rules).Count).IsEqualTo(0);
    }

    [Test]
    public async Task DeclaredOutputsAreReadByVariableIdentity()
    {
        var data = CreateDataflow();
        var editor = CreateEditor(data);
        var gain = Variable(editor, "gain", Number, 3.0);
        var result = Variable(editor, "result", Number, -1.0, VariableScope.Output);
        var label = Variable(editor, "label", Text, "idle", VariableScope.Output);
        var read = editor.AddNode(DataflowNodes.GetVariable, new VariableReference(gain.Id));
        var doubled = editor.AddNode(Scale);
        var output = editor.AddNode(DataflowNodes.Output, new VariableReference(result.Id));
        editor.Wire(read, 0, doubled, 0);
        editor.Wire(doubled, 1, output, 0);
        var layout = new InstanceLayoutBuilder();
        var program = CompileData(data, editor.Document, layout);
        var instances = new InstanceBuffer(layout.Build());
        var instance = instances.Allocate();
        var context = new EvaluationContext();

        var computed = program.ReadOutput<double>(context, instances, instance, result.Id);
        var typed = program.TrySetVariable(instances, instance, gain.Id, 5.0);
        var mistyped = program.TrySetVariable(instances, instance, gain.Id, 5);
        var unknown = program.TrySetVariable(instances, instance, ElementId.New(), 5.0);

        await Assert.That(computed).IsEqualTo(6);
        await Assert.That(typed).IsTrue();
        await Assert.That(mistyped).IsFalse();
        await Assert.That(unknown).IsFalse();
        await Assert.That(program.ReadOutput<double>(context, instances, instance, result.Id)).IsEqualTo(10);
        await Assert.That(program.ReadOutputBoxed(context, instances, instance, result.Id)).IsEqualTo(10.0);
        await Assert.That(program.ReadOutputReference<string>(context, instances, instance, label.Id))
            .IsEqualTo("idle");
        await Assert.That(program.ReadOutputBoxed(context, instances, instance, label.Id)).IsEqualTo("idle");
        await Assert.That(program.Outputs.Count).IsEqualTo(2);
        await Assert.That(() => program.ReadOutput<double>(context, instances, instance, gain.Id))
            .ThrowsExactly<KeyNotFoundException>();
    }

    [Test]
    public async Task OutputNodesMustTargetOneOutputAndOutputsAreNotReadable()
    {
        var data = CreateDataflow();
        var editor = CreateEditor(data);
        var gain = Variable(editor, "gain", Number, 1.0);
        var result = Variable(editor, "result", Number, 0.0, VariableScope.Output);
        var unused = Variable(editor, "unused", Number, 0.0, VariableScope.Output);
        editor.AddNode(DataflowNodes.Output, new VariableReference(result.Id));

        var notOutput = editor.Execute(new AddNodeCommand(DataflowNodes.Output, new VariableReference(gain.Id)));
        var twice = editor.Execute(new AddNodeCommand(DataflowNodes.Output, new VariableReference(result.Id)));
        var readBack = editor.Execute(new AddNodeCommand(DataflowNodes.GetVariable, new VariableReference(result.Id)));
        var warnings = GraphValidator.Validate(editor.Document, data.Rules);

        await Assert.That(notOutput.Diagnostics.Single().Id).IsEqualTo(DataflowDiagnosticIds.OutputScope);
        await Assert.That(twice.Diagnostics.Single().Id).IsEqualTo(DataflowDiagnosticIds.OutputRedefined);
        await Assert.That(readBack.Diagnostics.Single().Id).IsEqualTo(DataflowDiagnosticIds.OutputRead);
        await Assert.That(warnings.Where(d => d.Id == DataflowDiagnosticIds.OutputUndefined).Select(d => d.ElementId))
            .IsEquivalentTo([(ElementId?)result.Id, unused.Id]);
    }

    [Test]
    public async Task ProgramsListTheFeaturesTheirNodesRequire()
    {
        var data = CreateDataflow();
        var editor = CreateEditor(data);
        editor.AddNode(Speed);
        editor.AddNode(Constant, new ConstantPayload(1));

        var program = CompileData(data, editor.Document, new());

        await Assert.That(program.RequiredFeatures).IsEquivalentTo([typeof(Locomotion)]);
    }

    static GraphVariable Variable(
        GraphEditor editor,
        string name,
        PortType type,
        object? value,
        VariableScope scope)
    {
        var variable = new GraphVariable(ElementId.New(), name, type.Id, scope) { DefaultValue = value };
        editor.Execute(new SetVariableCommand(variable));
        return variable;
    }

    static GraphVariable Variable(GraphEditor editor, string name, PortType type, object? value)
    {
        var variable = new GraphVariable(ElementId.New(), name, type.Id, VariableScope.Input) { DefaultValue = value };
        editor.Execute(new SetVariableCommand(variable));
        return variable;
    }
}
