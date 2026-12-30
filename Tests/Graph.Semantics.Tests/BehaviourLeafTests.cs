using static MASS4.Graph.Behaviour.NodeStatus;
using static MASS4.Graph.Semantics.Tests.BehaviourDomain;

namespace MASS4.Graph.Semantics.Tests;

/// <summary>The lifecycle of leaves, and what they see while they run.</summary>
public class BehaviourLeafTests
{
    [Test]
    public async Task InterruptAbortsWhatRunsAndStartsOver()
    {
        var (editor, work) = Single();
        var actor = new Actor(editor);

        actor.Tick();
        var running = actor.Program.IsRunning(actor.Instances, actor.Instance, work.NodeId);
        actor.Interrupt();
        var stopped = actor.Program.IsRunning(actor.Instances, actor.Instance, work.NodeId);
        actor.Tick();

        await Assert.That(running).IsTrue();
        await Assert.That(stopped).IsFalse();
        await Assert.That(string.Join(' ', actor.Stage.Log)).IsEqualTo("Work:enter Work:aborted Work:enter");
    }

    [Test]
    [Arguments(Running, "Work:enter Work:aborted")]
    [Arguments(Success, "Work:enter Work:success")]
    public async Task ALeafThatInterruptsItsInstanceExitsOnce(NodeStatus result, string expected)
    {
        var (editor, _) = Single();
        var actor = new Actor(editor);
        actor.Stage.Acts["Work"] = context =>
        {
            actor.Interrupt();
            return result;
        };

        actor.Tick();

        await Assert.That(string.Join(' ', actor.Stage.Log)).IsEqualTo(expected);
    }

    [Test]
    public async Task ALeafThatInterruptsWhileItIsAbortedExitsOnce()
    {
        var (editor, _) = Single();
        var actor = new Actor(editor);
        actor.Stage.Exits["Work"] = _ => actor.Interrupt();

        actor.Tick();
        actor.Interrupt();

        await Assert.That(string.Join(' ', actor.Stage.Log)).IsEqualTo("Work:enter Work:aborted");
    }

    [Test]
    public async Task AThrowingLeafReleasesEveryRunningLeaf()
    {
        var editor = CreateTreeEditor();
        var parallel = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Parallel);
        editor.Step(parallel, "Calm");
        editor.Step(parallel, "Bomb");
        var actor = new Actor(editor);
        actor.Stage.Acts["Bomb"] = static context =>
            context.Time > 0.15 ? throw new InvalidOperationException("boom") : Running;

        actor.Tick();
        await Assert.That(() => actor.Tick()).ThrowsExactly<InvalidOperationException>();
        actor.Stage.Acts.Clear();

        await Assert.That(actor.Tick()).IsEqualTo(Running);
        await Assert.That(string.Join(' ', actor.Stage.Log)).IsEqualTo(
            "Calm:enter Bomb:enter Calm:aborted Bomb:aborted Calm:enter Bomb:enter");
    }

    [Test]
    public async Task StateAndMemoryBelongToOneRunOfOneLeaf()
    {
        var editor = CreateTreeEditor();
        var parallel = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Parallel);
        editor.Step(parallel, "A");
        editor.Step(parallel, "B");
        var actor = new Actor(editor);
        List<string> released = [];
        foreach (var name in new[] { "A", "B" })
        {
            actor.Stage.Acts[name] = context =>
            {
                context.State ??= $"{name}{context.Memory<int>()}";
                return Running;
            };
            actor.Stage.Exits[name] = context => released.Add($"{context.State}/{context.Memory<int>()}");
        }

        actor.Ticks(2);
        actor.Interrupt();
        actor.Tick();
        actor.Interrupt();

        await Assert.That(string.Join(' ', released)).IsEqualTo("A1/2 B1/2 A1/1 B1/1");
    }

    [Test]
    public async Task LeavesReadAndWriteDataPortsAndVariables()
    {
        var editor = CreateTreeEditor();
        var sequence = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Sequence);
        var first = editor.Under(sequence, Sense, new Step("first", Success));
        var second = editor.Under(sequence, Sense, new Step("second", Success));
        var input = editor.Feed(first, Id(591), Number, 3.0);
        var doubled = editor.AddNode(Scale);
        editor.Wire(first, 2, doubled, 0);
        editor.Wire(doubled, 1, second, 1);
        var note = editor.Variable(Text, "none");
        var actor = new Actor(editor);
        List<double> seen = [];
        actor.Stage.Acts["first"] = context =>
        {
            context.Write(2, context.Read<double>(1) + 1);
            context.SetVariable(input.Id, 10.0);
            context.SetVariableReference(note.Id, "written");
            return Success;
        };
        actor.Stage.Acts["second"] = context =>
        {
            seen.Add(context.Read<double>(1));
            seen.Add(context.GetVariable<double>(input.Id));
            seen.Add(context.DeltaSeconds);
            seen.Add(context.IsConnected(1) && !context.IsConnected(2) ? 1 : 0);
            seen.Add(context.TryGetVariable(note.Id, out var declared) && declared.TypeId == Text.Id ? 1 : 0);
            seen.Add(context.GetVariableReference<string>(note.Id)!.Length);
            return Success;
        };

        await Assert.That(actor.Tick(0.25)).IsEqualTo(Success);
        await Assert.That(string.Join(' ', seen.Select(static value => value * 4))).IsEqualTo("32 40 1 4 4 28");
    }

    [Test]
    public async Task MisuseOfTheContextIsRejected()
    {
        var (editor, _) = Single();
        var actor = new Actor(editor);
        List<Type> thrown = [];
        actor.Stage.Acts["Work"] = context =>
        {
            thrown.Add(Catch(context, static c => c.Memory<long>() = 1));
            thrown.Add(Catch(context, static c => c.Read<double>(0)));
            thrown.Add(Catch(context, static c => c.PortIndex(Id(1))));
            thrown.Add(Catch(context, static c => c.SetVariable(ElementId.New(), 1.0)));
            return Success;
        };

        actor.Tick();

        await Assert.That(thrown).IsEquivalentTo(
        [
            typeof(InvalidOperationException), typeof(InvalidOperationException), typeof(KeyNotFoundException),
            typeof(KeyNotFoundException),
        ]);
        await Assert.That(() => actor.Program.Status(actor.Instances, actor.Instance, ElementId.New()))
            .ThrowsExactly<KeyNotFoundException>();

        static Type Catch(BehaviourContext context, Action<BehaviourContext> act)
        {
            try
            {
                act(context);
                return typeof(void);
            }
            catch (Exception exception)
            {
                return exception.GetType();
            }
        }
    }

    [Test]
    public async Task SignalsRaisedInATreeAreHeardOnTheNextTickOnly()
    {
        var editor = CreateTreeEditor();
        var selector = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Selector);
        editor.Under(selector, BehaviourNodes.OnSignal, signal: Go.Id);
        var sequence = editor.Under(selector, BehaviourNodes.Sequence);
        editor.Under(sequence, BehaviourNodes.Raise, signal: Go.Id);
        editor.Step(sequence, "Heard", Failure);
        var actor = new Actor(editor);
        List<bool> heard = [];
        actor.Stage.Acts["Heard"] = context =>
        {
            heard.Add(context.IsRaised(Go.Id));
            heard.Add(context.IsRaised(Stop.Id));
            heard.Add(context.Raise(Stop.Id));
            heard.Add(context.Raise(Id(499)));
            return Failure;
        };

        await Assert.That(actor.Ticks(3)).IsEqualTo("FSF");
        await Assert.That(string.Join(' ', heard))
            .IsEqualTo("False False True False False False True False");
        await Assert.That(actor.Program.Raise(actor.Instances, actor.Instance, Id(499))).IsFalse();
        await Assert.That(actor.Program.Raise(actor.Instances, actor.Instance, Go.Id)).IsTrue();
        await Assert.That(actor.Tick()).IsEqualTo(Success);
    }

    [Test]
    public async Task ThousandInstancesTickWithoutAllocating()
    {
        var editor = CreateTreeEditor();
        var parallel = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Parallel,
            new ParallelSettings(ParallelPolicy.RequireAll, ParallelPolicy.RequireAll));
        var selector = editor.Under(parallel, BehaviourNodes.Selector, reactive: true);
        var guard = editor.Under(selector, Guard, reactive: true);
        var flag = editor.Feed(guard, BehaviourNodes.ConditionKey, Bool, false);
        editor.Step(guard, "");
        editor.Step(selector, "");
        var utility = editor.Under(parallel, BehaviourNodes.UtilitySelector);
        var score = editor.Under(utility, Score);
        editor.Feed(score, BehaviourNodes.ScoreKey, Number, 0.5);
        editor.Step(editor.Under(score, BehaviourNodes.Repeat), "", Success);
        editor.Under(editor.Under(parallel, BehaviourNodes.Cooldown, new CooldownSettings(0.2, CooldownAfter.Any)),
            BehaviourNodes.Wait, new WaitSettings(0.1, 0.05));
        editor.Step(editor.Under(parallel, BehaviourNodes.RandomChoice), "");
        var actor = new Actor(editor);
        var handles = Enumerable.Range(0, 1000).Select(_ => actor.Instances.Allocate()).ToArray();

        Frames(2);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Frames(10);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsEqualTo(0);

        void Frames(int count)
        {
            for (var frame = 0; frame < count; frame++)
            {
                foreach (var handle in handles)
                {
                    actor.Data.SetVariable(actor.Instances, handle, flag.Id, frame % 2 == 0);
                    actor.Program.Tick(actor.Context, actor.Instances, handle, 0.1);
                }
            }
        }
    }

    [Test]
    public async Task ALeafMayAddInstancesWhileItRuns()
    {
        var (editor, _) = Single();
        var actor = new Actor(editor);
        actor.Stage.Acts["Work"] = context =>
        {
            for (var i = 0; i < 100; i++)
            {
                context.Instances.Allocate();
            }
            return Running;
        };

        await Assert.That(actor.Ticks(3)).IsEqualTo("RRR");
        await Assert.That(actor.Stage.Log.Count).IsEqualTo(1);
    }

    static (GraphEditor Editor, AddNodeCommand Work) Single()
    {
        var editor = CreateTreeEditor();
        var sequence = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Sequence);
        return (editor, editor.Step(sequence, "Work"));
    }
}
