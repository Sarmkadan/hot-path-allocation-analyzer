using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace HotPathAllocationAnalyzer.Detectors;

/// <summary>
/// HPA005: string interpolation that produces a <see cref="string"/> and non-constant string concatenation.
/// Interpolations bound to an interpolated string handler parameter (for example
/// <c>TryWrite</c> into a span) do not allocate and are ignored.
/// </summary>
internal sealed class InterpolationDetector : IAllocationDetector
{
    public ImmutableArray<OperationKind> Kinds { get; } = ImmutableArray.Create(OperationKind.InterpolatedString, OperationKind.Binary);

    public IEnumerable<AllocationFinding> Detect(IOperation operation)
    {
        if (operation.ConstantValue.HasValue)
        {
            yield break;
        }

        if (operation is IInterpolatedStringOperation)
        {
            if (operation.Parent is IInterpolatedStringHandlerCreationOperation || IsInsideHandler(operation))
            {
                yield break;
            }

            yield return new AllocationFinding(
                Descriptors.StringAllocation,
                operation.Syntax.GetLocation(),
                "string interpolation",
                ["interpolation", "format into a Span<char> with TryWrite or precompute the text outside the hot path"]);
        }
        else if (operation is IBinaryOperation { OperatorKind: BinaryOperatorKind.Add } binary &&
                 binary.Type?.SpecialType == SpecialType.System_String &&
                 !IsNestedConcatenation(binary))
        {
            yield return new AllocationFinding(
                Descriptors.StringAllocation,
                operation.Syntax.GetLocation(),
                "string concatenation",
                ["concatenation", "build the text once outside the hot path or write into a Span<char>"]);
        }
    }

    private static bool IsInsideHandler(IOperation operation)
    {
        for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is IInterpolatedStringHandlerCreationOperation)
            {
                return true;
            }

            if (parent is not (IConversionOperation or IInterpolatedStringAdditionOperation or IParenthesizedOperation))
            {
                return false;
            }
        }

        return false;
    }

    private static bool IsNestedConcatenation(IBinaryOperation binary) =>
        binary.Parent is IBinaryOperation { OperatorKind: BinaryOperatorKind.Add } parent &&
        parent.Type?.SpecialType == SpecialType.System_String;
}
