namespace MASS4.Graph;

/// <summary>
/// Typed access to data-port values of one graph instance. Dataflow semantics implement it; control and state
/// semantics read guard inputs and write data outputs through it, so the semantics compose in one document without
/// referencing each other.
/// </summary>
public interface IDataPlane
{
    /// <summary>Finds the data-plane index of a port; false for ports that carry no data.</summary>
    bool TryResolve(ElementId portId, out int port);

    /// <summary>Starts a new evaluation of an instance, so values that may change recompute.</summary>
    void BeginEvaluation(InstanceBuffer instances, InstanceHandle instance);

    /// <summary>Returns the current value of a port, evaluating whatever it depends on.</summary>
    T Read<T>(EvaluationContext context, InstanceBuffer instances, InstanceHandle instance, int port)
        where T : unmanaged;

    /// <summary>Returns the current object value of a port, evaluating whatever it depends on.</summary>
    T? ReadReference<T>(EvaluationContext context, InstanceBuffer instances, InstanceHandle instance, int port)
        where T : class;

    /// <summary>Sets an output value produced outside the data plane; values depending on it recompute.</summary>
    void Write<T>(InstanceBuffer instances, InstanceHandle instance, int port, T value) where T : unmanaged;

    /// <summary>Sets an object output value produced outside the data plane; dependents recompute.</summary>
    void WriteReference<T>(InstanceBuffer instances, InstanceHandle instance, int port, T? value) where T : class;

    /// <summary>Returns a blackboard variable's value; data planes without variables throw.</summary>
    /// <exception cref="KeyNotFoundException">The document stores no such variable.</exception>
    T GetVariable<T>(InstanceBuffer instances, InstanceHandle instance, ElementId variableId) where T : unmanaged =>
        throw NoVariables();

    /// <summary>Returns a blackboard variable's object value; data planes without variables throw.</summary>
    /// <exception cref="KeyNotFoundException">The document stores no such variable.</exception>
    T? GetVariableReference<T>(InstanceBuffer instances, InstanceHandle instance, ElementId variableId)
        where T : class => throw NoVariables();

    /// <summary>Sets a blackboard variable; values depending on it recompute.</summary>
    /// <exception cref="KeyNotFoundException">The document stores no such variable.</exception>
    void SetVariable<T>(InstanceBuffer instances, InstanceHandle instance, ElementId variableId, T value)
        where T : unmanaged => throw NoVariables();

    /// <summary>Sets an object blackboard variable; values depending on it recompute.</summary>
    /// <exception cref="KeyNotFoundException">The document stores no such variable.</exception>
    void SetVariableReference<T>(InstanceBuffer instances, InstanceHandle instance, ElementId variableId, T? value)
        where T : class => throw NoVariables();

    /// <summary>Stores a port's current value in a variable of the same type without naming that type.</summary>
    /// <exception cref="InvalidOperationException">The port and the variable hold different types.</exception>
    void CopyToVariable(
        EvaluationContext context,
        InstanceBuffer instances,
        InstanceHandle instance,
        int port,
        ElementId variableId) => throw NoVariables();

    /// <summary>Publishes a variable's value on an output of the same type without naming that type.</summary>
    /// <exception cref="InvalidOperationException">The port and the variable hold different types.</exception>
    void CopyFromVariable(InstanceBuffer instances, InstanceHandle instance, ElementId variableId, int port) =>
        throw NoVariables();

    private static NotSupportedException NoVariables() => new("This data plane stores no variables.");
}
