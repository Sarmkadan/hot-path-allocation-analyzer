using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace HotPathAllocationAnalyzer.Detectors;

/// <summary>
/// HPA005: string interpolation that produces a <see cref="string"/> and non-constant string concatenation.
/// Interpolations bound to an interpolated string handler parameter (for example
/// <c>TryWrite</c> into a span) do not allocate as a whole, but each hole whose value is neither a string,
/// char, primitive nor <c>ISpanFormattable</c> is still reported because the handler boxes or
/// calls <c>ToString</c> on it.
/// </summary>
internal sealed class InterpolationDetector : IAllocationDetector
{
    public ImmutableArray<OperationKind> Kinds { get; } =
        ImmutableArray.Create(OperationKind.InterpolatedString, OperationKind.InterpolatedStringAppendFormatted, OperationKind.Binary, OperationKind.CompoundAssignment);

    public IEnumerable<AllocationFinding> Detect(IOperation operation, DetectionOptions options)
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
        else if (operation is IInterpolatedStringAppendOperation append &&
                 append.Parent is IInterpolatedStringOperation handlerString &&
                 IsInsideHandler(handlerString))
        {
            var value = append.AppendCall.ChildOperations.OfType<IArgumentOperation>().FirstOrDefault(a => a.Parameter?.Name == "value")?.Value;
            if (value is not null && !IsAllocationFreeHoleType(value.Type))
            {
                yield return new AllocationFinding(
                    Descriptors.StringAllocation,
                    value.Syntax.GetLocation(),
                    "interpolation hole",
                    ["interpolation hole", "implement ISpanFormattable on the value or format it outside the hot path"]);
            }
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
        else if (operation is ICompoundAssignmentOperation compound && FromCompoundAssignment(compound) is { } compoundFinding)
        {
            yield return compoundFinding;
        }
    }

    private static AllocationFinding? FromCompoundAssignment(ICompoundAssignmentOperation compound)
    {
        if (compound.OperatorKind != BinaryOperatorKind.Add || compound.Type?.SpecialType != SpecialType.System_String)
        {
            return null;
        }

        return new AllocationFinding(
            Descriptors.StringAllocation,
            compound.Syntax.GetLocation(),
            "string concatenation",
            ["concatenation", "'+=' on a string allocates a new string each time; write into a Span<char> or a pooled buffer"]);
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

    private static bool IsAllocationFreeHoleType(ITypeSymbol? type)
    {
        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return true;
        }

        switch (type.SpecialType)
        {
            case SpecialType.System_String:
            case SpecialType.System_Char:
            case SpecialType.System_Boolean:
            case SpecialType.System_SByte:
            case SpecialType.System_Byte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_IntPtr:
            case SpecialType.System_UIntPtr:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
                return true;
        }

        return IsSpanFormattable(type) || type.AllInterfaces.Any(IsSpanFormattable);
    }

    private static bool IsSpanFormattable(ITypeSymbol type) =>
        type.ToDisplayString() == "System.ISpanFormattable";

    private static bool IsNestedConcatenation(IBinaryOperation binary) =>
        binary.Parent is IBinaryOperation { OperatorKind: BinaryOperatorKind.Add } parent &&
        parent.Type?.SpecialType == SpecialType.System_String ||
        binary.Parent is ICompoundAssignmentOperation compound && FromCompoundAssignment(compound) is not null;
}
