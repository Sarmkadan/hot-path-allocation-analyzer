using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
        if (type is { Name: "Enumerable" } && IsSystemLinq(type.ContainingNamespace))
        {
            yield return new AllocationFinding(
                Descriptors.Linq,
                GetCallNameLocation(operation.Syntax),
                "LINQ",
                [method.Name]);
        }
    }

    /// <summary>Points at the called member name (<c>Where</c> in <c>a.Where(...)</c>), falling back to the whole syntax node.</summary>
    private static Location GetCallNameLocation(SyntaxNode syntax)
    {
        if (syntax is InvocationExpressionSyntax invocation)
        {
            switch (invocation.Expression)
            {
                case MemberAccessExpressionSyntax memberAccess:
                    return memberAccess.Name.GetLocation();
                case MemberBindingExpressionSyntax memberBinding:
                    return memberBinding.Name.GetLocation();
                case IdentifierNameSyntax identifier:
                    return identifier.GetLocation();
            }
        }

        return syntax.GetLocation();
    }

    private static bool IsSystemLinq(INamespaceSymbol? ns) =>
        ns is { Name: "Linq", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };
}
