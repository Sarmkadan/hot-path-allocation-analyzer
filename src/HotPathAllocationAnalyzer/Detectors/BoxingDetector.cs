using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;

namespace HotPathAllocationAnalyzer.Detectors;

/// <summary>
/// HPA002: boxing conversions (value type to object, interface, Enum or ValueType) and calls of
/// non-overridden object members on a value type receiver.
/// </summary>
internal sealed class BoxingDetector : IAllocationDetector
{
    public ImmutableArray<OperationKind> Kinds { get; } = ImmutableArray.Create(OperationKind.Conversion, OperationKind.Invocation);

    public IEnumerable<AllocationFinding> Detect(IOperation operation, DetectionOptions options)
    {
        if (operation is IConversionOperation conversion)
        {
            var finding = FromConversion(conversion, options);
            if (finding is not null)
            {
                yield return finding;
            }
        }
        else if (operation is IInvocationOperation invocation)
        {
            var finding = FromReceiver(invocation, options);
            if (finding is not null)
            {
                yield return finding;
            }
        }
    }

    private static AllocationFinding? FromConversion(IConversionOperation conversion, DetectionOptions options)
    {
        if (conversion.Language != LanguageNames.CSharp || !conversion.GetConversion().IsBoxing)
        {
            return null;
        }

        // The argument of Enum.HasFlag is typed Enum, but the JIT intrinsic never boxes it.
        if (!options.EnumHasFlagAllocates && conversion.Parent is IArgumentOperation { Parent: IInvocationOperation call } && IsEnumHasFlag(call.TargetMethod))
        {
            return null;
        }

        var source = conversion.Operand.Type;
        var target = conversion.Type;
        if (source is null || target is null)
        {
            return null;
        }

        var sourceName = source.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var targetName = target.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

        // The compiler calls ToString() on value-type concatenation operands in constrained form, so only types
        // without their own ToString() override box. Nullable<T> always boxes.
        if (IsStringConcatenationOperand(conversion) &&
            source is INamedTypeSymbol { OriginalDefinition.SpecialType: not SpecialType.System_Nullable_T } named)
        {
            if (DeclaresToString(named))
            {
                return null;
            }

            return new AllocationFinding(
                Descriptors.Boxing,
                conversion.Operand.Syntax.GetLocation(),
                "boxing",
                [$"'{sourceName}' has no ToString() override, so concatenation boxes it; override ToString or format it explicitly"]);
        }

        var properties = GenericConstraintProperties(conversion);
        var hint = properties is null
            ? "keep the value strongly typed or use a generic overload"
            : "make the callee generic with a constraint instead of taking the interface";

        return new AllocationFinding(
            Descriptors.Boxing,
            conversion.Operand.Syntax.GetLocation(),
            "boxing",
            [$"'{sourceName}' is converted to '{targetName}'; {hint}"],
            properties);
    }

    private static AllocationFinding? FromReceiver(IInvocationOperation invocation, DetectionOptions options)
    {
        var receiverType = invocation.Instance?.Type;
        var method = invocation.TargetMethod;
        if (receiverType is null || !receiverType.IsValueType || method.IsStatic)
        {
            return null;
        }

        var declaring = method.ContainingType;
        if (declaring.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType or SpecialType.System_Enum))
        {
            return null;
        }

        if (IsEnumHasFlag(method) && !options.EnumHasFlagAllocates)
        {
            return null;
        }

        if (declaring.SpecialType == SpecialType.System_Object && method.Name == "GetType")
        {
            // GetType is non-virtual, so the receiver is boxed even when it is a type parameter constrained to a struct.
            return new AllocationFinding(
                Descriptors.Boxing,
                invocation.Instance!.Syntax.GetLocation(),
                "boxing",
                ["GetType() on a struct always boxes the receiver; use typeof(...) or a generic type check instead"]);
        }
        else if (receiverType is ITypeParameterSymbol)
        {
            // Constrained calls on a type parameter (T.Equals, T.GetHashCode) do not box at the call site.
            return null;
        }

        return new AllocationFinding(
            Descriptors.Boxing,
            invocation.Instance!.Syntax.GetLocation(),
            "boxing",
            [$"calling '{declaring.Name}.{method.Name}' on '{receiverType.Name}' boxes the receiver; override it on the struct or avoid the call"]);
    }

    private static bool IsStringConcatenationOperand(IConversionOperation conversion) => conversion.Parent switch
    {
        IBinaryOperation binary => binary.OperatorKind == BinaryOperatorKind.Add && IsString(binary.Type),
        ICompoundAssignmentOperation compound => compound.OperatorKind == BinaryOperatorKind.Add && IsString(compound.Type),
        _ => false,
    };

    private static bool IsString(ITypeSymbol? type) => type?.SpecialType == SpecialType.System_String;

    private static bool DeclaresToString(INamedTypeSymbol type) =>
        type.GetMembers("ToString").OfType<IMethodSymbol>().Any(
            m => m.IsOverride && m.Parameters.IsEmpty && SymbolEqualityComparer.Default.Equals(m.ContainingType, type));

    private static bool IsEnumHasFlag(IMethodSymbol method) =>
        method.Name == "HasFlag" && method.ContainingType.SpecialType == SpecialType.System_Enum;

    private static ImmutableDictionary<string, string?>? GenericConstraintProperties(IConversionOperation conversion)
    {
        if (conversion.Type?.TypeKind != TypeKind.Interface ||
            conversion.Parent is not IArgumentOperation { Parameter: { } parameter } ||
            parameter.RefKind != RefKind.None ||
            parameter.IsParams ||
            parameter.HasExplicitDefaultValue ||
            parameter.NullableAnnotation == NullableAnnotation.Annotated ||
            parameter.ContainingSymbol is not IMethodSymbol callee)
        {
            return null;
        }

        var eligible = callee.MethodKind == MethodKind.Ordinary &&
                       !callee.IsVirtual && !callee.IsAbstract && !callee.IsOverride && !callee.IsExtern &&
                       callee.ExplicitInterfaceImplementations.IsEmpty &&
                       callee.DeclaringSyntaxReferences.Length == 1 &&
                       callee.PartialDefinitionPart is null && callee.PartialImplementationPart is null &&
                       !callee.ContainingType.TypeKind.Equals(TypeKind.Interface);
        if (!eligible || IsInterfaceImplementation(callee))
        {
            return null;
        }

        return ImmutableDictionary<string, string?>.Empty.Add(Descriptors.FixKey, Descriptors.FixGenericConstraint);
    }

    private static bool IsInterfaceImplementation(IMethodSymbol method)
    {
        foreach (var iface in method.ContainingType.AllInterfaces)
        {
            foreach (var member in iface.GetMembers(method.Name))
            {
                if (SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
