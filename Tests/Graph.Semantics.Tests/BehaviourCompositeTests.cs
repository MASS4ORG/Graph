using static MASS4.Graph.Behaviour.NodeStatus;
using static MASS4.Graph.Semantics.Tests.BehaviourDomain;

namespace MASS4.Graph.Semantics.Tests;

/// <summary>How composites and decorators run their children.</summary>
public class BehaviourCompositeTests
{
    [Test]
    public async Task OrderedCompositesStopAtTheDecidingChild()
    {
        var sequence = Tree(BehaviourNodes.Sequence, ("A", Success), ("B", Failure), ("C", Success));
        var selector = Tree(BehaviourNodes.Selector, ("A", Failure), ("B", Success), ("C", Success));

        await Assert.That(sequence.Tick()).IsEqualTo(Failure);
        await Assert.That(selector.Tick()).IsEqualTo(Success);
        await Assert.That(string.Join(' ', sequence.Stage.Log)).IsEqualTo("A:enter A:success B:enter B:failure");
        await Assert.That(string.Join(' ', selector.Stage.Log)).IsEqualTo("A:enter A:failure B:enter B:success");
    }

    [Test]
    public async Task ChildrenRunByOrderAndNotByTheOrderTheyWereConnectedIn()
    {
        var editor = CreateTreeEditor();
        var sequence = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Sequence);
        editor.Under(sequence, StepNode, new Step("late", Success), order: 5);
        editor.Under(sequence, StepNode, new Step("early", Success), order: -1);
        var actor = new Actor(editor);

        actor.Tick();

        await Assert.That(actor.Stage.Log[0]).IsEqualTo("early:enter");
    }

    [Test]
    public async Task ASequenceResumesAtTheRunningChild()
    {
        var actor = Tree(BehaviourNodes.Sequence, ("A", Success), ("B", Running));
        actor.Stage.Acts["B"] = static context => context.Memory<int>() < 3 ? Running : Success;

        await Assert.That(actor.Ticks(3)).IsEqualTo("RRS");
        await Assert.That(string.Join(' ', actor.Stage.Log)).IsEqualTo("A:enter A:success B:enter B:success");
    }

    [Test]
    public async Task AReactiveSelectorPreemptsAndAbortsTheLowerPriority()
    {
        var editor = CreateTreeEditor();
        var selector = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Selector, reactive: true);
        var guard = editor.Under(selector, Guard, reactive: true);
        var drafted = editor.Feed(guard, BehaviourNodes.ConditionKey, Bool, false);
        editor.Step(guard, "Draft");
        editor.Step(selector, "Work");
        var actor = new Actor(editor);

        actor.Tick();
        actor.Set(drafted, true);
        actor.Tick();
        actor.Set(drafted, false);
        actor.Tick();

        await Assert.That(string.Join(' ', actor.Stage.Log))
            .IsEqualTo("Work:enter Draft:enter Work:aborted Draft:aborted Work:enter");
    }

    [Test]
    public async Task AReactiveSequenceWatchesItsConditions()
    {
        var editor = CreateTreeEditor();
        var sequence = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Sequence, reactive: true);
        var free = editor.Feed(editor.Under(sequence, Condition), BehaviourNodes.ConditionKey, Bool, true);
        editor.Step(sequence, "Haul");
        var actor = new Actor(editor);

        await Assert.That(actor.Tick()).IsEqualTo(Running);
        actor.Set(free, false);
        await Assert.That(actor.Tick()).IsEqualTo(Failure);
        await Assert.That(string.Join(' ', actor.Stage.Log)).IsEqualTo("Haul:enter Haul:aborted");
    }

    [Test]
    [Arguments(ParallelPolicy.RequireAll, 1, ParallelPolicy.RequireOne, 1, "SSS", Success)]
    [Arguments(ParallelPolicy.RequireAll, 1, ParallelPolicy.RequireOne, 1, "RSF", Failure)]
    [Arguments(ParallelPolicy.RequireAll, 1, ParallelPolicy.RequireOne, 1, "RSS", Running)]
    [Arguments(ParallelPolicy.RequireOne, 1, ParallelPolicy.RequireAll, 1, "RSF", Success)]
    [Arguments(ParallelPolicy.RequireCount, 2, ParallelPolicy.RequireCount, 2, "RSF", Running)]
    [Arguments(ParallelPolicy.RequireCount, 2, ParallelPolicy.RequireCount, 2, "RSS", Success)]
    [Arguments(ParallelPolicy.RequireCount, 2, ParallelPolicy.RequireCount, 2, "RFF", Failure)]
    [Arguments(ParallelPolicy.RequireAll, 1, ParallelPolicy.RequireAll, 1, "SSF", Failure)]
    public async Task ParallelDecidesByItsPolicies(
        ParallelPolicy success,
        int successCount,
        ParallelPolicy failure,
        int failureCount,
        string children,
        NodeStatus expected)
    {
        var editor = CreateTreeEditor();
        var parallel = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Parallel,
            new ParallelSettings(success, failure, successCount, failureCount));
        foreach (var child in children)
        {
            editor.Step(parallel, child.ToString(), child == 'S' ? Success : child == 'F' ? Failure : Running);
        }
        var actor = new Actor(editor);

        await Assert.That(actor.Tick()).IsEqualTo(expected);
        await Assert.That(actor.Stage.Log.Contains("R:aborted"))
            .IsEqualTo(expected != Running && children.Contains('R'));
    }

    [Test]
    public async Task ParallelDoesNotRunFinishedChildrenAgain()
    {
        var actor = Tree(BehaviourNodes.Parallel, ("Quick", Success), ("Slow", Running));
        actor.Stage.Acts["Slow"] = static context => context.Memory<int>() < 3 ? Running : Success;

        await Assert.That(actor.Ticks(3)).IsEqualTo("RRS");
        await Assert.That(actor.Stage.Log.Count(static entry => entry == "Quick:enter")).IsEqualTo(1);
    }

    [Test]
    public async Task RandomChoiceFollowsWeightsAndRepeatsWithASeed()
    {
        var editor = CreateTreeEditor();
        var choice = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.RandomChoice);
        editor.Step(choice, "Heavy", Success, 3);
        editor.Step(choice, "Light", Success);
        editor.Step(choice, "Never", Success, 0);
        var first = Picks(5);

        await Assert.That(Picks(5)).IsEqualTo(first);
        await Assert.That(Picks(6)).IsNotEqualTo(first);
        await Assert.That(first).DoesNotContain("N");
        await Assert.That(first.Count(static pick => pick == 'H')).IsBetween(260, 340);

        string Picks(long seed)
        {
            var actor = new Actor(editor, seed);
            actor.Ticks(400);
            return string.Concat(actor.Stage.Log
                .Where(static entry => entry.EndsWith("enter", StringComparison.Ordinal))
                .Select(static entry => entry[0]));
        }
    }

    [Test]
    public async Task RandomChoiceKeepsItsPickWhileItRunsAndTreatsZeroWeightsAsEqual()
    {
        var editor = CreateTreeEditor();
        var choice = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.RandomChoice);
        editor.Step(choice, "A", weight: 0);
        editor.Step(choice, "B", weight: 0);
        HashSet<string> picks = [];
        for (var seed = 0; seed < 20; seed++)
        {
            var actor = new Actor(editor, seed);
            actor.Ticks(10);
            picks.Add(actor.Stage.Log.Single());
        }

        await Assert.That(picks).IsEquivalentTo(["A:enter", "B:enter"]);
    }

    [Test]
    public async Task UtilitySwitchesOnlyBeyondTheHysteresis()
    {
        var editor = CreateTreeEditor();
        var utility = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.UtilitySelector);
        var hunger = Scored(editor, utility, "Eat", 0.2, Running);
        Scored(editor, utility, "Idle", 0.3, Running);
        var actor = new Actor(editor);

        actor.Tick();
        actor.Set(hunger, 0.35);
        actor.Tick();
        actor.Set(hunger, 0.9);
        actor.Tick();
        actor.Set(hunger, double.NaN);
        actor.Tick();

        await Assert.That(string.Join(' ', actor.Stage.Log))
            .IsEqualTo("Idle:enter Idle:aborted Eat:enter Eat:aborted Idle:enter");
    }

    [Test]
    public async Task UtilityFallsBackToTheNextBestAndFailsWhenAllDo()
    {
        var editor = CreateTreeEditor();
        var utility = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.UtilitySelector);
        Scored(editor, utility, "Best", 0.9, Failure);
        editor.Step(utility, "Unscored", Failure);
        Scored(editor, utility, "Good", 0.4, Failure);
        var actor = new Actor(editor);

        await Assert.That(actor.Tick()).IsEqualTo(Failure);
        await Assert.That(string.Join(' ', actor.Stage.Log)).IsEqualTo(
            "Best:enter Best:failure Good:enter Good:failure Unscored:enter Unscored:failure");
    }

    [Test]
    [Arguments(null, Success, Failure)]
    [Arguments(null, Failure, Success)]
    [Arguments(null, Running, Running)]
    [Arguments(Success, Failure, Success)]
    [Arguments(Success, Running, Running)]
    [Arguments(Failure, Success, Failure)]
    public async Task ResultsAreSwappedOrForced(NodeStatus? forced, NodeStatus child, NodeStatus expected)
    {
        var actor = forced is { } status
            ? Decorated(BehaviourNodes.ForceStatus, new ForceStatusSettings(status), child)
            : Decorated(BehaviourNodes.Inverter, null, child);

        await Assert.That(actor.Tick()).IsEqualTo(expected);
    }

    [Test]
    public async Task RepeatEndsByCountSuccessOrFailure()
    {
        var counted = Decorated(BehaviourNodes.Repeat, new RepeatSettings(3, RepeatUntil.Count), Success);
        var broken = Decorated(BehaviourNodes.Repeat, new RepeatSettings(3, RepeatUntil.Count), Failure);
        var retried = Decorated(BehaviourNodes.Repeat, new RepeatSettings(2, RepeatUntil.Success), Failure);
        var untilFailure = Decorated(BehaviourNodes.Repeat, new RepeatSettings(0, RepeatUntil.Failure), Success);
        var runs = 0;
        untilFailure.Stage.Acts["P"] = _ => ++runs < 3 ? Success : Failure;
        var untilSuccess = Decorated(BehaviourNodes.Repeat, new RepeatSettings(0, RepeatUntil.Success), Success);

        await Assert.That(counted.Ticks(6)).IsEqualTo("RRSRRS");
        await Assert.That(broken.Tick()).IsEqualTo(Failure);
        await Assert.That(retried.Ticks(2)).IsEqualTo("RF");
        await Assert.That(untilFailure.Ticks(3)).IsEqualTo("RRS");
        await Assert.That(untilSuccess.Tick()).IsEqualTo(Success);
    }

    [Test]
    public async Task ATimeoutAbortsAChildThatRunsTooLong()
    {
        var slow = Decorated(BehaviourNodes.Timeout, new TimeoutSettings(1), Running);
        var quick = Decorated(BehaviourNodes.Timeout, new TimeoutSettings(1), Success);

        await Assert.That(slow.Ticks(3, 0.5)).IsEqualTo("RRF");
        await Assert.That(string.Join(' ', slow.Stage.Log)).IsEqualTo("P:enter P:aborted");
        await Assert.That(quick.Tick(5)).IsEqualTo(Success);
    }

    [Test]
    [Arguments(CooldownAfter.Any, Success, true)]
    [Arguments(CooldownAfter.Any, Failure, true)]
    [Arguments(CooldownAfter.Success, Success, true)]
    [Arguments(CooldownAfter.Success, Failure, false)]
    [Arguments(CooldownAfter.Failure, Failure, true)]
    [Arguments(CooldownAfter.Failure, Success, false)]
    public async Task ACooldownBlocksItsChildAfterTheChosenResults(CooldownAfter after, NodeStatus result, bool blocks)
    {
        var actor = Decorated(BehaviourNodes.Cooldown, new CooldownSettings(2, after), result);

        var letter = result.ToString()[0];
        await Assert.That(actor.Ticks(3, 1)).IsEqualTo($"{letter}{(blocks ? 'F' : letter)}{letter}");
        await Assert.That(actor.Stage.Log.Count(static entry => entry == "P:enter")).IsEqualTo(blocks ? 2 : 3);
    }

    [Test]
    [Arguments(false, Running)]
    [Arguments(true, Failure)]
    public async Task AGuardChecksAtTheStartOrOnEveryTick(bool reactive, NodeStatus afterChange)
    {
        var editor = CreateTreeEditor();
        var guard = editor.Under(editor.AddNode(BehaviourNodes.Root), Guard, reactive: reactive);
        var open = editor.Feed(guard, BehaviourNodes.ConditionKey, Bool, true);
        editor.Step(guard, "Work");
        var actor = new Actor(editor);

        actor.Tick();
        actor.Set(open, false);

        await Assert.That(actor.Tick()).IsEqualTo(afterChange);
        await Assert.That(actor.Stage.Log.Contains("Work:aborted")).IsEqualTo(reactive);
    }

    [Test]
    public async Task WaitsLastTheirTimeWithASeededVariance()
    {
        var editor = CreateTreeEditor();
        var sequence = editor.Under(editor.AddNode(BehaviourNodes.Root), BehaviourNodes.Sequence);
        editor.Under(sequence, BehaviourNodes.Wait, new WaitSettings(1));
        editor.Under(sequence, BehaviourNodes.Wait, new WaitSettings(1));
        var varied = CreateTreeEditor();
        varied.Under(varied.AddNode(BehaviourNodes.Root), BehaviourNodes.Wait, new WaitSettings(1, 0.5));
        var lengths = Enumerable.Range(0, 20).Select(Length).ToArray();

        await Assert.That(new Actor(editor).Ticks(5, 0.5)).IsEqualTo("RRRRS");
        await Assert.That(lengths.All(static ticks => ticks is >= 51 and <= 152)).IsTrue();
        await Assert.That(lengths.Distinct().Count()).IsGreaterThan(1);
        await Assert.That(Length(3)).IsEqualTo(lengths[3]);

        int Length(int seed)
        {
            var actor = new Actor(varied, seed);
            var ticks = 1;
            while (actor.Tick(0.01) == Running)
            {
                ticks++;
            }
            return ticks;
        }
    }

    [Test]
    public async Task EmptyCompositesHaveAResult()
    {
        await Assert.That(Tree(BehaviourNodes.Sequence).Tick()).IsEqualTo(Success);
        await Assert.That(Tree(BehaviourNodes.Selector).Tick()).IsEqualTo(Failure);
        await Assert.That(Tree(BehaviourNodes.Parallel).Tick()).IsEqualTo(Success);
        await Assert.That(Tree(BehaviourNodes.RandomChoice).Tick()).IsEqualTo(Failure);
        await Assert.That(Tree(BehaviourNodes.UtilitySelector).Tick()).IsEqualTo(Failure);
    }

    static Actor Tree(NodeType composite, params (string Name, NodeStatus Result)[] steps)
    {
        var editor = CreateTreeEditor();
        var parent = editor.Under(editor.AddNode(BehaviourNodes.Root), composite);
        foreach (var (name, result) in steps)
        {
            editor.Step(parent, name, result);
        }
        return new(editor);
    }

    static Actor Decorated(NodeType decorator, object? settings, NodeStatus child)
    {
        var editor = CreateTreeEditor();
        editor.Step(editor.Under(editor.AddNode(BehaviourNodes.Root), decorator, settings), "P", child);
        return new(editor);
    }

    static GraphVariable Scored(GraphEditor editor, AddNodeCommand parent, string name, double score, NodeStatus result)
    {
        var node = editor.Under(parent, Score);
        var variable = editor.Feed(node, BehaviourNodes.ScoreKey, Number, score);
        editor.Step(node, name, result);
        return variable;
    }
}
