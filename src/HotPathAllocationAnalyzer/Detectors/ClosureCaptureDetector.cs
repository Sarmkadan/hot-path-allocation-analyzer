using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace HotPathAllocationAnalyzer.Detectors;

/// <summary>
/// HPA001: lambdas and anonymous methods that capture locals, parameters or <c>this</c> (display class + delegate),
/// and method group conversions that allocate a fresh delegate on every evaluation.
/// </summary>
internal sealed class ClosureCaptureDetector : IAllocationDetector
{
    public ImmutableArray<OperationKind> Kinds { get; } = ImmutableArray.Create(OperationKind.DelegateCreation);

    public IEnumerable<AllocationFinding> Detect(IOperation operation, DetectionOptions options)
    {
        var creation = (IDelegateCreationOperation)operation;
        switch (creation.Target)
        {
            case IAnonymousFunctionOperation lambda:
                var captured = CapturedNames(lambda);
                if (captured.Count > 0)
                {
                    yield return new AllocationFinding(
                        Descriptors.Closure,
                        lambda.Syntax.GetLocation(),
                        "closure",
                        ["closure", $"lambda captures {string.Join(", ", captured.Select(n => $"'{n}'"))}; pass state explicitly and mark the lambda static"]);
                }

                break;

            case IMethodReferenceOperation methodReference:
                var finding = MethodGroup(creation, methodReference);
                if (finding is not null)
                {
                    yield return finding;
                }

                break;
        }
    }

    private static AllocationFinding? MethodGroup(IDelegateCreationOperation creation, IMethodReferenceOperation reference)
    {
        var method = reference.Method;
        if (!method.IsStatic)
        {
            return new AllocationFinding(
                Descriptors.Closure,
                reference.Syntax.GetLocation(),
                "delegate",
                ["delegate", $"method group '{method.Name}' binds an instance and allocates a new delegate on every call; cache the delegate in a field"]);
        }

        // An extension method bound to a receiver is static, but the delegate must capture the receiver, so C# 11 caching does not apply.
        // Such a finding has no static-lambda fix: rewriting it would drop the receiver.
        if (method.IsExtensionMethod && reference.Instance is not null)
        {
            return new AllocationFinding(
                Descriptors.Closure,
                reference.Syntax.GetLocation(),
                "delegate",
                ["delegate", $"extension method group '{method.Name}' binds receiver '{reference.Instance.Syntax}' and allocates a new delegate on every call; cache the delegate or call the method directly"]);
        }

        // Since C# 11 the compiler caches delegates for static method groups.
        var languageVersion = (creation.Syntax.SyntaxTree.Options as CSharpParseOptions)?.LanguageVersion ?? LanguageVersion.Latest;
        if (languageVersion.MapSpecifiedToEffectiveVersion() >= LanguageVersion.CSharp11)
        {
            return null;
        }

        var properties = ImmutableDictionary<string, string?>.Empty;
        if (creation.Type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke } &&
            invoke.Parameters.All(p => p.RefKind == RefKind.None))
        {
            properties = properties
                .Add(Descriptors.FixKey, Descriptors.FixStaticLambda)
                .Add(Descriptors.DelegateParametersKey, string.Join(",", invoke.Parameters.Select((p, i) => SafeName(p.Name, i))));
        }

        return new AllocationFinding(
            Descriptors.Closure,
            reference.Syntax.GetLocation(),
            "delegate",
            ["delegate", $"method group '{method.Name}' allocates a delegate before C# 11; use a static lambda"],
            properties);
    }

    private static string SafeName(string name, int index) =>
        string.IsNullOrEmpty(name) || name.StartsWith("<", System.StringComparison.Ordinal) ? $"arg{index}" : name;

    private static List<string> CapturedNames(IAnonymousFunctionOperation lambda)
    {
        var names = new List<string>();
        var lambdaSymbol = lambda.Symbol;
        foreach (var operation in HotPathContext.DescendantsAndSelf(lambda.Body))
        {
            ISymbol? symbol = operation switch
            {
                ILocalReferenceOperation local => local.Local,
                IParameterReferenceOperation parameter => parameter.Parameter,
                _ => null,
            };

            string? name = null;
            if (operation is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } || IsPrimaryConstructorParameter(symbol))
            {
                name = "this";
            }
            else if (symbol is not null && symbol is not ILocalSymbol { IsConst: true } && !IsDeclaredInside(symbol, lambdaSymbol) && !IsOwnedByLambda(symbol))
            {
                name = symbol.Name;
            }

            if (name is not null && !names.Contains(name))
            {
                names.Add(name);
            }
        }

        names.Sort(System.StringComparer.Ordinal);
        return names;
    }

    // Locals and parameters of any enclosing lambda belong to that lambda, not to the hot method's scope.
    private static bool IsOwnedByLambda(ISymbol symbol) =>
        symbol.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction };

    // Primary constructor parameters are read from members through a field, so a lambda that uses one captures 'this'.
    private static bool IsPrimaryConstructorParameter(ISymbol? symbol) =>
        symbol is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } } parameter
        && parameter.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is ParameterSyntax { Parent.Parent: TypeDeclarationSyntax });

    private static bool IsDeclaredInside(ISymbol symbol, IMethodSymbol lambda)
    {
        for (var container = symbol.ContainingSymbol; container is not null; container = container.ContainingSymbol)
        {
            if (SymbolEqualityComparer.Default.Equals(container, lambda))
            {
                return true;
            }

            if (container is not IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
            {
                return false;
            }
        }

        return false;
    }
}
