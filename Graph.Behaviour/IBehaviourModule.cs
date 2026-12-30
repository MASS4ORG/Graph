namespace MASS4.Graph.Behaviour;

/// <summary>
/// A type module that also binds behaviour-tree leaves, guards and scores, so hosts composing several modules can bind
/// them all into one shared <see cref="BehaviourSemantics"/>.
/// </summary>
public interface IBehaviourModule : IGraphTypeModule
{
    /// <summary>Adds this module's behaviours to <paramref name="semantics"/>.</summary>
    /// <exception cref="ArgumentException">A node type already has a behaviour role.</exception>
    void ConfigureBehaviour(BehaviourSemantics semantics);
}
