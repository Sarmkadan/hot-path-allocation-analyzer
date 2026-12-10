using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace HotPathAllocationAnalyzer.Detectors;

/// <summary>
/// HPA006: <c>foreach</c> loops whose <c>GetEnumerator</c> returns a reference type, typically because the
/// collection is typed as <c>IEnumerable&lt;T&gt;</c> or another interface and the struct enumerator is boxed.
/// </summary>
internal sealed class EnumeratorBoxingDetector : IAllocationDetector
{
    public ImmutableArray<OperationKind> Kinds { get; } = ImmutableArray.Create(OperationKind.Loop);

    public IEnumerable<AllocationFinding> Detect(IOperation operation, DetectionOptions options)
    {
        if (operation is not IForEachLoopOperation { IsAsynchronous: false } loop ||
            loop.Syntax is not CommonForEachStatementSyntax syntax ||
            loop.SemanticModel is not { } model)
        {
            yield break;
        }

        var collection = loop.Collection is IConversionOperation { IsImplicit: true } conversion ? conversion.Operand : loop.Collection;
        var collectionType = collection.Type;
        if (collectionType is null || collectionType.TypeKind == TypeKind.Array || collectionType.SpecialType == SpecialType.System_String)
        {
            yield break;
        }

        var info = model.GetForEachStatementInfo(syntax);
        var enumeratorType = info.GetEnumeratorMethod?.ReturnType;
        if (enumeratorType is null || enumeratorType.IsValueType || enumeratorType.TypeKind == TypeKind.TypeParameter && !enumeratorType.IsReferenceType)
        {
            yield break;
        }

        yield return new AllocationFinding(
            Descriptors.EnumeratorBoxing,
            syntax.Expression.GetLocation(),
            "enumerator",
            [
                collectionType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                enumeratorType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
            ]);
    }
}
