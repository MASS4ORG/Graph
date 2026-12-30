namespace MASS4.Graph.Behaviour;

public sealed partial class BehaviourProgram
{
    /// <summary>
    /// The state of a node. Leaves may start instances, which can move the buffer, so never keep the reference across a
    /// call that ticks or aborts a node.
    /// </summary>
    ref NodeState State(Run run, int node) => ref run.Instances.GetSpan(run.Instance, states)[node];

    double Now(Run run) => run.Instances.Get(run.Instance, time);

    BehaviourContext ContextOf(Run run, int node) => new(this, run.Context, run.Instances, run.Instance, node);

    /// <summary>Ticks one node and records whether it still runs, which is what an abort looks at.</summary>
    NodeStatus TickNode(Run run, int index)
    {
        var node = nodes[index];
        var status = node.Kind switch
        {
            BehaviourKind.Sequence => TickOrdered(run, index, node, NodeStatus.Failure),
            BehaviourKind.Selector => TickOrdered(run, index, node, NodeStatus.Success),
            BehaviourKind.Parallel => TickParallel(run, index, node),
            BehaviourKind.RandomChoice => TickRandom(run, index, node),
            BehaviourKind.UtilitySelector => TickUtility(run, index, node),
            BehaviourKind.Leaf => TickLeaf(run, index, (IBehaviourLeaf)node.Part!),
            BehaviourKind.Wait => TickWait(run, index, node),
            BehaviourKind.Raise => TickRaise(run, node),
            BehaviourKind.OnSignal => IsCurrent(run.Instances, run.Instance, node.Signal)
                ? NodeStatus.Success
                : NodeStatus.Failure,
            _ => TickDecorator(run, index, node),
        };
        State(run, index).Active = status == NodeStatus.Running;
        return status;
    }

    NodeStatus TickDecorator(Run run, int index, BehaviourEntry node) =>
        node.Kind switch
        {
            BehaviourKind.Inverter => Invert(TickChild(run, node)),
            BehaviourKind.ForceStatus => TickChild(run, node) == NodeStatus.Running
                ? NodeStatus.Running
                : ((ForceStatusSettings)node.Source.Payload!).Status,
            BehaviourKind.Repeat => TickRepeat(run, index, node),
            BehaviourKind.Timeout => TickTimeout(run, index, node),
            BehaviourKind.Cooldown => TickCooldown(run, index, node),
            BehaviourKind.Guard => TickGuard(run, index, node),
            BehaviourKind.Subtree => TickSubtree(run, node),
            _ => TickChild(run, node),
        };

    /// <summary>
    /// A sequence stops at the first failure and a selector at the first success. A reactive one starts at its first
    /// child on every tick, and aborts the child that was running when it stops earlier than that.
    /// </summary>
    NodeStatus TickOrdered(Run run, int index, BehaviourEntry node, NodeStatus stopOn)
    {
        var state = State(run, index);
        var previous = state.Active ? state.Child : -1;
        for (var i = node.Reactive || previous < 0 ? 0 : previous; i < node.Children.Length; i++)
        {
            var status = TickNode(run, node.Children[i]);
            if (status != NodeStatus.Running && status != stopOn)
            {
                continue;
            }
            if (previous > i)
            {
                Abort(run, node.Children[previous]);
            }
            State(run, index).Child = i;
            return status;
        }
        return Invert(stopOn);
    }

    NodeStatus TickParallel(Run run, int index, BehaviourEntry node)
    {
        var children = node.Children;
        if (children.Length == 0)
        {
            return NodeStatus.Success;
        }
        if (!State(run, index).Active)
        {
            StatusesOf(run, node).Fill(NodeStatus.Running);
        }
        int succeeded = 0, failed = 0;
        for (var i = 0; i < children.Length; i++)
        {
            var status = StatusesOf(run, node)[i];
            if (status == NodeStatus.Running)
            {
                status = TickNode(run, children[i]);
                StatusesOf(run, node)[i] = status;
            }
            succeeded += status == NodeStatus.Success ? 1 : 0;
            failed += status == NodeStatus.Failure ? 1 : 0;
        }
        var result = Decide((ParallelSettings)node.Source.Payload!, succeeded, failed, children.Length);
        if (result != NodeStatus.Running)
        {
            foreach (var child in children)
            {
                Abort(run, child);
            }
        }
        return result;
    }

    static NodeStatus Decide(ParallelSettings settings, int succeeded, int failed, int children)
    {
        if (failed >= ParallelSettings.Needed(settings.Failure, settings.FailureCount, children))
        {
            return NodeStatus.Failure;
        }
        if (succeeded >= ParallelSettings.Needed(settings.Success, settings.SuccessCount, children))
        {
            return NodeStatus.Success;
        }
        return succeeded + failed == children ? NodeStatus.Failure : NodeStatus.Running;
    }

    Span<NodeStatus> StatusesOf(Run run, BehaviourEntry node) =>
        run.Instances.GetSpan(run.Instance, parallel).Slice(node.StatusOffset, node.Children.Length);

    NodeStatus TickRandom(Run run, int index, BehaviourEntry node)
    {
        if (node.Children.Length == 0)
        {
            return NodeStatus.Failure;
        }
        if (!State(run, index).Active)
        {
            State(run, index).Child = Pick(node.Weights, NextDouble(run.Instances, run.Instance));
        }
        return TickNode(run, node.Children[State(run, index).Child]);
    }

    /// <summary>The child a roll from 0 to 1 falls on; children count equally when no weight is above 0.</summary>
    static int Pick(double[] weights, double roll)
    {
        var total = weights.Sum();
        if (total <= 0)
        {
            return (int)(roll * weights.Length);
        }
        var last = 0;
        roll *= total;
        for (var i = 0; i < weights.Length; i++)
        {
            if (weights[i] <= 0)
            {
                continue;
            }
            roll -= weights[i];
            last = i;
            if (roll < 0)
            {
                break;
            }
        }
        return last;
    }

    /// <summary>
    /// Runs the best scored child. The running child keeps going unless another beats it by the hysteresis, and a child
    /// that fails hands over to the next best.
    /// </summary>
    NodeStatus TickUtility(Run run, int index, BehaviourEntry node)
    {
        var children = node.Children;
        Span<double> scores = stackalloc double[children.Length];
        for (var i = 0; i < children.Length; i++)
        {
            scores[i] = ScoreOf(run, children[i]);
        }
        var state = State(run, index);
        var current = state.Active ? state.Child : -1;
        var candidate = Favourite(scores, current, ((UtilitySettings)node.Source.Payload!).Hysteresis);
        for (var tried = 0UL; candidate >= 0; candidate = Best(scores, tried))
        {
            tried |= 1UL << candidate;
            if (current >= 0 && candidate != current)
            {
                Abort(run, children[current]);
                current = -1;
            }
            var status = TickNode(run, children[candidate]);
            if (status != NodeStatus.Failure)
            {
                State(run, index).Child = candidate;
                return status;
            }
        }
        return NodeStatus.Failure;
    }

    double ScoreOf(Run run, int child)
    {
        var value = nodes[child].Part is IBehaviourScore score ? score.Score(ContextOf(run, child)) : 0;
        return double.IsNaN(value) ? double.NegativeInfinity : value;
    }

    /// <summary>The child to run: the best, unless the current one is close enough to it.</summary>
    static int Favourite(ReadOnlySpan<double> scores, int current, double hysteresis)
    {
        var best = Best(scores, 0);
        return current >= 0 && !(scores[best] > scores[current] + hysteresis) ? current : best;
    }

    /// <summary>The highest score not tried yet, or -1.</summary>
    static int Best(ReadOnlySpan<double> scores, ulong tried)
    {
        var best = -1;
        for (var i = 0; i < scores.Length; i++)
        {
            if ((tried >> i & 1) == 0 && (best < 0 || scores[i] > scores[best]))
            {
                best = i;
            }
        }
        return best;
    }

    NodeStatus TickChild(Run run, BehaviourEntry node) => TickNode(run, node.Children[0]);

    static NodeStatus Invert(NodeStatus status) => status switch
    {
        NodeStatus.Success => NodeStatus.Failure,
        NodeStatus.Failure => NodeStatus.Success,
        _ => status,
    };

    /// <summary>Runs the child once per tick, so that a child that finishes at once cannot spin the tick.</summary>
    NodeStatus TickRepeat(Run run, int index, BehaviourEntry node)
    {
        var settings = (RepeatSettings)node.Source.Payload!;
        var status = TickChild(run, node);
        if (status == NodeStatus.Running)
        {
            return status;
        }
        var exhausted = ++State(run, index).Counter >= settings.Count && settings.Count > 0;
        var result = Decide(settings.Until, status, exhausted);
        if (result != NodeStatus.Running)
        {
            State(run, index).Counter = 0;
        }
        return result;
    }

    /// <summary>What a repeat returns after its child finished a run.</summary>
    static NodeStatus Decide(RepeatUntil until, NodeStatus status, bool exhausted)
    {
        var ended = status == (until == RepeatUntil.Success ? NodeStatus.Success : NodeStatus.Failure);
        if (!ended && !exhausted)
        {
            return NodeStatus.Running;
        }
        return until == RepeatUntil.Failure ? NodeStatus.Success : status;
    }

    NodeStatus TickTimeout(Run run, int index, BehaviourEntry node)
    {
        ref var state = ref State(run, index);
        if (!state.Active)
        {
            state.Stamp = Now(run);
        }
        var status = TickChild(run, node);
        if (status != NodeStatus.Running ||
            Now(run) - State(run, index).Stamp < ((TimeoutSettings)node.Source.Payload!).Seconds)
        {
            return status;
        }
        Abort(run, node.Children[0]);
        return NodeStatus.Failure;
    }

    NodeStatus TickCooldown(Run run, int index, BehaviourEntry node)
    {
        var state = State(run, index);
        if (!state.Active && Now(run) < state.Stamp)
        {
            return NodeStatus.Failure;
        }
        var status = TickChild(run, node);
        var settings = (CooldownSettings)node.Source.Payload!;
        if (status != NodeStatus.Running && (settings.After == CooldownAfter.Any ||
            (settings.After == CooldownAfter.Success) == (status == NodeStatus.Success)))
        {
            State(run, index).Stamp = Now(run) + settings.Seconds;
        }
        return status;
    }

    NodeStatus TickGuard(Run run, int index, BehaviourEntry node)
    {
        var running = State(run, index).Active;
        if ((node.Reactive || !running) && !((IBehaviourGuard)node.Part!).Holds(ContextOf(run, index)))
        {
            Abort(run, node.Children[0]);
            return NodeStatus.Failure;
        }
        return TickChild(run, node);
    }

    /// <summary>Hands the exposed inputs in before the subtree ticks and its outputs out after.</summary>
    NodeStatus TickSubtree(Run run, BehaviourEntry node)
    {
        var scope = (SubtreeScope)node.Source.Payload!;
        for (var i = 0; i < scope.Inputs.Count; i++)
        {
            Plane.TryResolve(new(scope.Inputs[i].Port), out var port);
            Plane.CopyToVariable(run.Context, run.Instances, run.Instance, port, new(scope.Inputs[i].Variable));
        }
        var status = node.Children.Length > 0 ? TickChild(run, node) : NodeStatus.Failure;
        for (var i = 0; i < scope.Outputs.Count; i++)
        {
            Plane.TryResolve(new(scope.Outputs[i].Port), out var port);
            Plane.CopyFromVariable(run.Instances, run.Instance, new(scope.Outputs[i].Variable), port);
        }
        return status;
    }

    NodeStatus TickWait(Run run, int index, BehaviourEntry node)
    {
        if (!State(run, index).Active)
        {
            var settings = (WaitSettings)node.Source.Payload!;
            var spread = settings.Variance > 0
                ? (NextDouble(run.Instances, run.Instance) * 2 - 1) * settings.Variance
                : 0;
            State(run, index).Stamp = Now(run);
            State(run, index).Duration = Math.Max(0, settings.Seconds + spread);
        }
        return Now(run) - State(run, index).Stamp >= State(run, index).Duration
            ? NodeStatus.Success
            : NodeStatus.Running;
    }

    NodeStatus TickRaise(Run run, BehaviourEntry node)
    {
        run.Instances.GetSpan(run.Instance, raised)[node.Signal] |= Pending;
        return NodeStatus.Success;
    }

    NodeStatus TickLeaf(Run run, int index, IBehaviourLeaf leaf)
    {
        if (!State(run, index).Active)
        {
            run.Instances.GetSpan(run.Instance, nodes[index].Memory).Clear();
            // Before the call, so that a leaf that throws while entering is exited too.
            State(run, index).Active = true;
            leaf.OnEnter(ContextOf(run, index));
        }
        var status = leaf.OnTick(ContextOf(run, index));
        if (status != NodeStatus.Running)
        {
            Exit(run, index, leaf, status == NodeStatus.Success ? BehaviourExit.Success : BehaviourExit.Failure);
        }
        return status;
    }

    void Exit(Run run, int index, IBehaviourLeaf leaf, BehaviourExit reason)
    {
        // Before the call, so that a leaf that throws while exiting is not exited again.
        State(run, index).Active = false;
        try
        {
            leaf.OnExit(ContextOf(run, index), reason);
        }
        finally
        {
            run.Instances.SetReference(run.Instance, nodes[index].State, null);
        }
    }

    /// <summary>Takes a running node, and what runs below it, out of the tree.</summary>
    void Abort(Run run, int index)
    {
        ref var state = ref State(run, index);
        if (!state.Active)
        {
            return;
        }
        state.Active = false;
        state.Counter = 0;
        if (nodes[index].Part is IBehaviourLeaf leaf)
        {
            Exit(run, index, leaf, BehaviourExit.Aborted);
            return;
        }
        // Children that do not run ignore it, so there is no need to know which one does.
        foreach (var child in nodes[index].Children)
        {
            Abort(run, child);
        }
    }
}
