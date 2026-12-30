# MASS4.Graph.Behaviour

Behaviour trees over the [core graph model](../Graph/README.md). Depends only on `MASS4.Graph`; trees read and write data ports and blackboard variables through `IDataPlane`, so they compose with dataflow and state machines in one document.

## Execution

Call `BehaviourNodes.Register(registry)` for the port type, annotations and built-in nodes, and bind domain types with `BehaviourSemantics.AddLeaf`, `AddGuard` and `AddScore`. Every tick starts at the root and returns `Failure`, `Success` or `Running`. Composites keep the running child and resume it; a true `Reactive` annotation on a sequence, selector or guard makes it decide again on every tick and abort what stopped being right. `Order` sorts siblings and node identity breaks ties.

- Composites: Sequence, Selector, Parallel (one, all or a number of children), Random Choice (by `Weight`), Utility Selector (highest score, with hysteresis).
- Decorators: Inverter, Force Status, Repeat, Timeout, Cooldown, and domain guards and scores.
- Leaves: Wait, Raise Signal, On Signal, and domain leaves.

A leaf gets `OnEnter`, then `OnTick` until it does not return `Running`, then exactly one `OnExit`, also when it is aborted or throws. Per-run memory and one `State` object belong to one leaf of one instance. Ticking allocates nothing; instances with one `Seed` make the same random choices.

## Data and variables

`CreateCondition`, `CreateGuard` and `CreateScore` declare domain node types with a data input, which `ConditionLeaf`, `ConditionGuard` or a domain `IBehaviourScore` reads. Leaves may declare more data ports and use `BehaviourContext.Read` and `Write`, or name document variables and use `GetVariable` and `SetVariable`. The tree has no blackboard of its own: its memory is the document's variables.

## State machines

A state type that declares `BehaviourNodes.Child()` owns a tree. The [interpreter](../Graph.Interpreter/README.md) ticks the state machine first, then the root's tree and the tree of the current state; leaving or re-entering the state aborts the tree. Leaves move the machine by raising signals, which both see on the next tick.

## Subtrees

`BehaviourSubtrees.CreateNodeType(document, name)` turns a tree into a node type whose ports are the document's input and output variables. `BehaviourSubtrees.Inline(document, find)` returns the document to compile, with a private copy of every referenced tree. Local variables are private to each reference and keep their values between runs; external variables with one identity are shared by all documents that declare them. `InnerId` maps an element of a tree to its copy, for debuggers.

## Diagnostics

Use `Rules` during editing and check compilation diagnostics for complete trees. MG6001–MG6010 cover roots, parents and children, unreachable nodes, settings, sibling order, scores, signals and nodes without an implementation.

See the [behaviour tests](../Tests/Graph.Semantics.Tests/README.md) and [composition tests](../Tests/Graph.Interpreter.Tests/README.md).
