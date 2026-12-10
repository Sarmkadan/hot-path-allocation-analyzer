using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace HotPathAllocationAnalyzer.Detectors;

/// <summary>HPA004: calls into <c>System.Linq.Enumerable</c> (method syntax and query syntax).</summary>
internal sealed class LinqDetector : IAllocationDetector
{
    public ImmutableArray<OperationKind> Kinds { get; } = ImmutableArray.Create(OperationKind.Invocation);

    public IEnumerable<AllocationFinding> Detect(IOperation operation, DetectionOptions options)
    {
        var method = ((IInvocationOperation)operation).TargetMethod;
        var type = method.ContainingType;
        if (type is { Name: "Enumerable" } && type.ContainingNamespace?.ToDisplayString() == "System.Linq")
        {
            yield return new AllocationFinding(
                Descriptors.Linq,
                operation.Syntax.GetLocation(),
                "LINQ",
                [method.Name]);
        }
    }
}
