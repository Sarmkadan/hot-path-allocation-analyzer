using Microsoft.CodeAnalysis;

namespace HotPathAllocationAnalyzer;

/// <summary>
/// Diagnostic identifiers and descriptors. Every rule defaults to Warning and can be tuned per rule with
/// <c>dotnet_diagnostic.HPA00x.severity</c> in <c>.editorconfig</c>.
/// </summary>
public static class Descriptors
{
    public const string ClosureId = "HPA001";
    public const string BoxingId = "HPA002";
    public const string ParamsArrayId = "HPA003";
    public const string LinqId = "HPA004";
    public const string StringAllocationId = "HPA005";
    public const string EnumeratorBoxingId = "HPA006";
    public const string AsyncStateMachineId = "HPA007";
    public const string TransitiveId = "HPA008";

    /// <summary>Property key carrying the code fix kind that applies to a diagnostic.</summary>
    public const string FixKey = "HpaFix";
    public const string FixStaticLambda = "static-lambda";
    public const string FixSpanOverload = "span-overload";
    public const string FixGenericConstraint = "generic-constraint";

    /// <summary>Property key carrying the comma separated delegate parameter names for the static lambda fix.</summary>
    public const string DelegateParametersKey = "HpaDelegateParameters";

    private const string Category = "Performance";

    public static readonly DiagnosticDescriptor Closure = Create(
        ClosureId,
        "Closure or delegate allocation in hot path",
        "Hot path allocates a {0}: {1}");

    public static readonly DiagnosticDescriptor Boxing = Create(
        BoxingId,
        "Boxing in hot path",
        "Hot path allocates a box: {0}");

    public static readonly DiagnosticDescriptor ParamsArray = Create(
        ParamsArrayId,
        "Implicit params array in hot path",
        "Hot path allocates a params array for '{0}': {1}");

    public static readonly DiagnosticDescriptor Linq = Create(
        LinqId,
        "LINQ in hot path",
        "Hot path allocates through LINQ '{0}': iterators and delegates are heap objects; use a plain loop");

    public static readonly DiagnosticDescriptor StringAllocation = Create(
        StringAllocationId,
        "String allocation in hot path",
        "Hot path allocates a string ({0}): {1}");

    public static readonly DiagnosticDescriptor EnumeratorBoxing = Create(
        EnumeratorBoxingId,
        "Boxed enumerator in hot path",
        "Hot path allocates an enumerator: foreach over '{0}' calls GetEnumerator returning '{1}'; iterate the concrete type or use a for loop");

    public static readonly DiagnosticDescriptor AsyncStateMachine = Create(
        AsyncStateMachineId,
        "Async state machine in hot path",
        "Hot path allocates an async state machine in '{0}': {1}");

    public static readonly DiagnosticDescriptor Transitive = Create(
        TransitiveId,
        "Hot path calls an allocating method",
        "Hot path calls '{0}' which allocates ({1}) via {2}; annotate the callee with [HotPath] or remove the allocation");

    public static DiagnosticDescriptor[] All { get; } =
    [
        Closure, Boxing, ParamsArray, Linq, StringAllocation, EnumeratorBoxing, AsyncStateMachine, Transitive,
    ];

    private static DiagnosticDescriptor Create(string id, string title, string message) =>
        new(id, title, message, Category, DiagnosticSeverity.Warning, isEnabledByDefault: true,
            description: "Reports hidden heap allocations inside members marked [HotPath] or [NoAlloc].");
}
