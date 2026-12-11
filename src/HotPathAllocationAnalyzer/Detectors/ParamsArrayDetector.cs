using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;

namespace HotPathAllocationAnalyzer.Detectors;

/// <summary>
/// HPA003: calls in expanded form where the compiler creates a <c>params T[]</c> array implicitly.
/// </summary>
internal sealed class ParamsArrayDetector : IAllocationDetector
{
    public ImmutableArray<OperationKind> Kinds { get; } = ImmutableArray.Create(OperationKind.Invocation, OperationKind.ObjectCreation);

    public IEnumerable<AllocationFinding> Detect(IOperation operation, DetectionOptions options)
    {
        var (method, arguments) = operation switch
        {
            IInvocationOperation invocation => (invocation.TargetMethod, invocation.Arguments),
            IObjectCreationOperation { Constructor: { } constructor } creation => (constructor, creation.Arguments),
            _ => (null, ImmutableArray<IArgumentOperation>.Empty),
        };

        if (method is null)
        {
            yield break;
        }

        foreach (var argument in arguments)
        {
            if (argument.ArgumentKind != ArgumentKind.ParamArray ||
                argument.Parameter?.Type is not IArrayTypeSymbol arrayType ||
                argument.Value is not IArrayCreationOperation { Initializer: { } initializer } ||
                initializer.ElementValues.Length == 0)
            {
                continue;
            }

            var properties = HasSpanOverload(method, argument.Parameter, arrayType, operation.SemanticModel, operation.Syntax.SpanStart) && SupportsCollectionExpressions(operation)
                ? ImmutableDictionary<string, string?>.Empty.Add(Descriptors.FixKey, Descriptors.FixSpanOverload)
                : null;
            var hint = properties is null
                ? "pass a cached array or add a ReadOnlySpan overload"
                : "a ReadOnlySpan overload exists; pass a collection expression";

            yield return new AllocationFinding(
                Descriptors.ParamsArray,
                operation.Syntax.GetLocation(),
                "params array",
                [method.Name, $"{initializer.ElementValues.Length} argument(s) are copied into a new {arrayType.ElementType.Name}[]; {hint}"],
                properties);
        }
    }

    private static bool SupportsCollectionExpressions(IOperation operation) =>
        (operation.Syntax.SyntaxTree.Options as CSharpParseOptions)?.LanguageVersion.MapSpecifiedToEffectiveVersion() >= LanguageVersion.CSharp12;

    private static bool HasSpanOverload(IMethodSymbol method, IParameterSymbol paramsParameter, IArrayTypeSymbol arrayType, SemanticModel? model, int position)
    {
        var candidates = method.MethodKind == MethodKind.Constructor
            ? method.ContainingType.InstanceConstructors.Cast<ISymbol>()
            : method.ContainingType.GetMembers(method.Name);
        foreach (var candidate in candidates.OfType<IMethodSymbol>())
        {
            if (SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, method.OriginalDefinition) ||
                candidate.Parameters.Length != method.Parameters.Length ||
                candidate.TypeParameters.Length != method.TypeParameters.Length ||
                candidate.IsStatic != method.IsStatic ||
                model is null ||
                !model.IsAccessible(position, candidate))
            {
                continue;
            }

            var matches = true;
            for (var i = 0; i < candidate.Parameters.Length && matches; i++)
            {
                var candidateParameter = candidate.Parameters[i];
                var candidateType = candidateParameter.Type;
                if (i == paramsParameter.Ordinal)
                {
                    matches = candidateType is INamedTypeSymbol { Name: "ReadOnlySpan", Arity: 1 } span &&
                              span.ContainingNamespace?.ToDisplayString() == "System" &&
                              (SymbolEqualityComparer.Default.Equals(span.TypeArguments[0], arrayType.ElementType) ||
                               span.TypeArguments[0].TypeKind == TypeKind.TypeParameter);
                }
                else
                {
                    var methodParameter = method.Parameters[i];
                    matches = candidateParameter.RefKind == methodParameter.RefKind &&
                              (SymbolEqualityComparer.Default.Equals(candidateType, methodParameter.Type) ||
                               candidateType is ITypeParameterSymbol candidateTypeParameter &&
                               methodParameter.Type is ITypeParameterSymbol methodTypeParameter &&
                               candidateTypeParameter.Ordinal == methodTypeParameter.Ordinal);
                }
            }

            if (matches)
            {
                return true;
            }
        }

        return false;
    }
}
