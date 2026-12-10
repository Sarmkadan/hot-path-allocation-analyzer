using System.Collections.Generic;
using System.Collections.Immutable;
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

    public IEnumerable<AllocationFinding> Detect(IOperation operation)
    {
        if (operation is IConversionOperation conversion)
        {
            var finding = FromConversion(conversion);
            if (finding is not null)
            {
                yield return finding;
            }
        }
        else if (operation is IInvocationOperation invocation)
        {
            var finding = FromReceiver(invocation);
            if (finding is not null)
            {
                yield return finding;
            }
        }
    }

    private static AllocationFinding? FromConversion(IConversionOperation conversion)
    {
        if (conversion.Language != LanguageNames.CSharp || !conversion.GetConversion().IsBoxing)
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

    private static AllocationFinding? FromReceiver(IInvocationOperation invocation)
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

        return new AllocationFinding(
            Descriptors.Boxing,
            invocation.Instance!.Syntax.GetLocation(),
            "boxing",
            [$"calling '{declaring.Name}.{method.Name}' on '{receiverType.Name}' boxes the receiver; override it on the struct or avoid the call"]);
    }

    private static ImmutableDictionary<string, string?>? GenericConstraintProperties(IConversionOperation conversion)
    {
        if (conversion.Type?.TypeKind != TypeKind.Interface ||
            conversion.Parent is not IArgumentOperation { Parameter: { } parameter } ||
            parameter.RefKind != RefKind.None ||
            parameter.IsParams ||
            parameter.ContainingSymbol is not IMethodSymbol callee)
        {
            return null;
        }

        var eligible = callee.MethodKind == MethodKind.Ordinary &&
                       !callee.IsVirtual && !callee.IsAbstract && !callee.IsOverride && !callee.IsExtern &&
                       callee.ExplicitInterfaceImplementations.IsEmpty &&
                       callee.DeclaringSyntaxReferences.Length == 1 &&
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
