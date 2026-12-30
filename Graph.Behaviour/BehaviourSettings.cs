using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace MASS4.Graph.Behaviour;

/// <summary>Settings that say what is wrong with them.</summary>
interface IBehaviourSettings
{
    /// <summary>What is out of range, or null.</summary>
    string? Problem { get; }

    static string? CheckFinite(double value, string name) =>
        double.IsFinite(value) && value >= 0 ? null : $"{name} must be a number of zero or more.";
}

/// <summary>When a parallel node decides.</summary>
public enum ParallelPolicy
{
    /// <summary>As soon as one child has that result.</summary>
    RequireOne,

    /// <summary>When every child has that result.</summary>
    RequireAll,

    /// <summary>As soon as a set number of children have that result.</summary>
    RequireCount,
}

/// <summary>
/// Runs every child on each tick until the policies decide; children still running are then aborted. It fails when all
/// children finished and neither policy is met.
/// </summary>
/// <param name="Success">When the node succeeds.</param>
/// <param name="Failure">When the node fails; it is checked first.</param>
/// <param name="SuccessCount">How many children must succeed for <see cref="ParallelPolicy.RequireCount"/>.</param>
/// <param name="FailureCount">How many children must fail for <see cref="ParallelPolicy.RequireCount"/>.</param>
public sealed record ParallelSettings(
    ParallelPolicy Success,
    ParallelPolicy Failure,
    int SuccessCount = 1,
    int FailureCount = 1) : IBehaviourSettings
{
    string? IBehaviourSettings.Problem => null;

    /// <summary>Whether a policy asks for a number that this many children cannot reach.</summary>
    internal bool IsImpossible(int children) =>
        IsImpossible(Success, SuccessCount, children) || IsImpossible(Failure, FailureCount, children);

    static bool IsImpossible(ParallelPolicy policy, int count, int children) =>
        policy == ParallelPolicy.RequireCount && (count < 1 || count > children);

    internal static int Needed(ParallelPolicy policy, int count, int children) => policy switch
    {
        ParallelPolicy.RequireOne => 1,
        ParallelPolicy.RequireAll => children,
        _ => count,
    };
}

/// <summary>Runs the child with the highest score.</summary>
/// <param name="Hysteresis">
/// How much higher another child's score must be to take over from the running child, so near-equal scores do not make
/// an agent dither.
/// </param>
public sealed record UtilitySettings(double Hysteresis) : IBehaviourSettings
{
    string? IBehaviourSettings.Problem => IBehaviourSettings.CheckFinite(Hysteresis, "The hysteresis");
}

/// <summary>Replaces the result of a child that finished.</summary>
/// <param name="Status">The result reported instead.</param>
public sealed record ForceStatusSettings(NodeStatus Status) : IBehaviourSettings
{
    string? IBehaviourSettings.Problem =>
        Status == NodeStatus.Running ? "A result cannot be forced to Running." : null;
}

/// <summary>What ends a repeat node.</summary>
public enum RepeatUntil
{
    /// <summary>The child ran <c>Count</c> times (forever for 0); a failure of the child fails the node.</summary>
    Count,

    /// <summary>The child succeeded; the node fails after <c>Count</c> failed attempts (never for 0).</summary>
    Success,

    /// <summary>The child failed; the node succeeds, also after <c>Count</c> successful runs (never for 0).</summary>
    Failure,
}

/// <summary>Runs its child again after it finishes, once per tick.</summary>
/// <param name="Count">How many runs; 0 means no limit.</param>
/// <param name="Until">What ends the repetition.</param>
public sealed record RepeatSettings(int Count, RepeatUntil Until) : IBehaviourSettings
{
    string? IBehaviourSettings.Problem => Count < 0 ? "The repeat count cannot be negative." : null;
}

/// <summary>Fails its child, aborting it, when it runs too long.</summary>
/// <param name="Seconds">The longest the child may run.</param>
public sealed record TimeoutSettings(double Seconds) : IBehaviourSettings
{
    string? IBehaviourSettings.Problem => IBehaviourSettings.CheckFinite(Seconds, "Seconds");
}

/// <summary>Which results of the child start a cooldown.</summary>
public enum CooldownAfter
{
    /// <summary>Any result.</summary>
    Any,

    /// <summary>Only success.</summary>
    Success,

    /// <summary>Only failure.</summary>
    Failure,
}

/// <summary>Fails without running its child for a time after the child finished.</summary>
/// <param name="Seconds">The cooldown.</param>
/// <param name="After">Which results of the child start it.</param>
public sealed record CooldownSettings(double Seconds, CooldownAfter After) : IBehaviourSettings
{
    string? IBehaviourSettings.Problem => IBehaviourSettings.CheckFinite(Seconds, "Seconds");
}

/// <summary>A leaf that succeeds after a time.</summary>
/// <param name="Seconds">Seconds to wait.</param>
/// <param name="Variance">Up to this many seconds, more or less, chosen by the instance's random source.</param>
public sealed record WaitSettings(double Seconds, double Variance = 0) : IBehaviourSettings
{
    string? IBehaviourSettings.Problem => IBehaviourSettings.CheckFinite(Seconds, "Seconds") ??
                                          IBehaviourSettings.CheckFinite(Variance, "The variance");
}

/// <summary>
/// Joins an inlined subtree to the node that runs it; <see cref="BehaviourSubtrees.Inline"/> writes it into the
/// document that compiles, and authored documents never hold it.
/// </summary>
/// <param name="Child">The subtree's first node.</param>
/// <param name="Inputs">What the subtree receives when a tick enters it.</param>
/// <param name="Outputs">What the subtree hands out when a tick leaves it.</param>
public sealed record SubtreeScope(
    Guid Child,
    IReadOnlyList<SubtreeBinding> Inputs,
    IReadOnlyList<SubtreeBinding> Outputs);

/// <summary>One exposed variable of a subtree and the port of the referencing node that carries it.</summary>
/// <param name="Port">Identity of the port.</param>
/// <param name="Variable">Identity of the inlined variable.</param>
public sealed record SubtreeBinding(Guid Port, Guid Variable);

/// <summary>
/// The settings' JSON contract, generated so that trimmed and native builds can read it. Settings that miss a part are
/// unreadable, which the compiler reports, instead of half empty.
/// </summary>
[JsonSourceGenerationOptions(UseStringEnumConverter = true, RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(ParallelSettings))]
[JsonSerializable(typeof(UtilitySettings))]
[JsonSerializable(typeof(ForceStatusSettings))]
[JsonSerializable(typeof(RepeatSettings))]
[JsonSerializable(typeof(TimeoutSettings))]
[JsonSerializable(typeof(CooldownSettings))]
[JsonSerializable(typeof(WaitSettings))]
[JsonSerializable(typeof(SubtreeScope))]
sealed partial class BehaviourJson : JsonSerializerContext
{
    internal static IValueSerializer Serializer<T>(JsonTypeInfo<T> info) => new JsonTypeInfoSerializer<T>(info);
}
