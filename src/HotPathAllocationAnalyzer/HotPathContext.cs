using System;
using System.Collections.Generic;
using System.Linq;
using HotPathAllocationAnalyzer.Detectors;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace HotPathAllocationAnalyzer;

/// <summary>How strictly a member is analyzed.</summary>
internal enum HotPathLevel
{
    None,
    HotPath,
    NoAlloc,
}

/// <summary>
/// Symbol helpers that resolve [HotPath] / [NoAlloc] annotations and analyzer options from <c>.editorconfig</c>.
/// </summary>
internal static class HotPathContext
{
    public const string TransitiveOption = "hot_path_allocation.transitive";
    public const string MaxDepthOption = "hot_path_allocation.max_depth";
    public const int DefaultMaxDepth = 4;
    public const string EnumHasFlagAllocatesOption = "hot_path_allocation.enum_hasflag_allocates";

    /// <summary>Resolves the annotation that applies to <paramref name="symbol"/>, walking accessors, local functions and containing types.</summary>
    public static HotPathLevel GetLevel(ISymbol? symbol)
    {
        var best = HotPathLevel.None;
        for (var current = symbol; current is not null && current is not INamespaceSymbol; current = current.ContainingSymbol)
        {
            best = Max(best, OwnLevel(current));
            if (current is IMethodSymbol { AssociatedSymbol: { } associated })
            {
                best = Max(best, OwnLevel(associated));
            }

            if (best == HotPathLevel.NoAlloc)
            {
                break;
            }
        }

        return best;
    }

    /// <summary>
    /// True when <paramref name="symbol"/> or a containing type is marked <c>[CompilerGenerated]</c>. Roslyn's generated-code
    /// analysis only recognises <c>[GeneratedCode]</c>, so such members are skipped here as roots. Callees are not affected.
    /// </summary>
    public static bool IsInCompilerGeneratedMember(ISymbol? symbol)
    {
        for (var current = symbol; current is not null && current is not INamespaceSymbol; current = current.ContainingSymbol)
        {
            if (current.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CompilerGeneratedAttribute"))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns true when the member itself (or its property / type) is annotated, so it is checked on its own.</summary>
    public static bool IsAnnotated(IMethodSymbol method) => GetLevel(method) != HotPathLevel.None;

    public static bool IsTransitiveEnabled(AnalyzerOptions options, SyntaxTree tree)
    {
        var config = options.AnalyzerConfigOptionsProvider.GetOptions(tree);
        if (config.TryGetValue(TransitiveOption, out var value) ||
            options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(TransitiveOption, out value))
        {
            return string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    public static DetectionOptions GetDetectionOptions(AnalyzerOptions options, SyntaxTree tree)
    {
        var config = options.AnalyzerConfigOptionsProvider.GetOptions(tree);
        var enumHasFlagAllocates =
            (config.TryGetValue(EnumHasFlagAllocatesOption, out var value) ||
             options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(EnumHasFlagAllocatesOption, out value)) &&
            string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase);

        return new DetectionOptions(enumHasFlagAllocates);
    }

    public static int GetMaxDepth(AnalyzerOptions options, SyntaxTree tree)
    {
        var config = options.AnalyzerConfigOptionsProvider.GetOptions(tree);
        if ((config.TryGetValue(MaxDepthOption, out var value) ||
             options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(MaxDepthOption, out value)) &&
            int.TryParse(value.Trim(), out var depth) && depth > 0)
        {
            return Math.Min(depth, 16);
        }

        return DefaultMaxDepth;
    }

    /// <summary>
    /// Human-readable name for diagnostics: lambdas show their enclosing member, constructors show as <c>new Type</c>,
    /// accessors and operators use their declaration names. Namespaces and parameter lists are not included.
    /// </summary>
    public static string Display(ISymbol symbol)
    {
        var current = symbol;
        while (current is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction, ContainingSymbol: { } outer })
        {
            current = outer;
        }

        if (current is not IMethodSymbol method)
        {
            return current.ContainingType is { } owner ? $"{owner.Name}.{current.Name}" : current.Name;
        }

        var type = method.ContainingType?.Name;
        switch (method.MethodKind)
        {
            case MethodKind.Constructor:
                return $"new {type}";
            case MethodKind.StaticConstructor:
                return $"static {type}";
            case MethodKind.PropertyGet:
            case MethodKind.PropertySet:
                var accessor = method.MethodKind == MethodKind.PropertyGet ? "get" : "set";
                var member = method.AssociatedSymbol is IPropertySymbol { IsIndexer: true }
                    ? "this[]"
                    : method.AssociatedSymbol?.Name ?? method.Name;
                return $"{Qualify(type, member)}.{accessor}";
            case MethodKind.EventAdd:
            case MethodKind.EventRemove:
            case MethodKind.EventRaise:
                var eventAccessor = method.MethodKind switch
                {
                    MethodKind.EventAdd => "add",
                    MethodKind.EventRemove => "remove",
                    _ => "raise",
                };
                return $"{Qualify(type, method.AssociatedSymbol?.Name ?? method.Name)}.{eventAccessor}";
            case MethodKind.UserDefinedOperator:
                return Qualify(type, $"operator {StripOpPrefix(method.Name)}");
            case MethodKind.Conversion:
                return Qualify(type, $"{StripOpPrefix(method.Name).ToLowerInvariant()} operator");
            case MethodKind.LocalFunction:
                return method.ContainingSymbol is { } host ? $"{Display(host)}.{method.Name}" : method.Name;
            default:
                return Qualify(type, method.Name);
        }
    }

    private static string Qualify(string? type, string member) => type is null ? member : $"{type}.{member}";

    private static string StripOpPrefix(string name) => name.StartsWith("op_", StringComparison.Ordinal) ? name.Substring(3) : name;

    private static HotPathLevel OwnLevel(ISymbol symbol)
    {
        var level = HotPathLevel.None;
        foreach (var attribute in symbol.GetAttributes())
        {
            var name = attribute.AttributeClass?.Name;
            if (name is "NoAllocAttribute" or "NoAlloc")
            {
                return HotPathLevel.NoAlloc;
            }

            if (name is "HotPathAttribute" or "HotPath")
            {
                level = HotPathLevel.HotPath;
            }
        }

        return level;
    }

    private static HotPathLevel Max(HotPathLevel a, HotPathLevel b) => a > b ? a : b;

    public static IEnumerable<IOperation> DescendantsAndSelf(IOperation root)
    {
        var stack = new Stack<IOperation>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            yield return current;
            // Push in reverse so the first child in source order is popped first (pre-order, source order).
            foreach (var child in current.ChildOperations.Reverse())
            {
                stack.Push(child);
            }
        }
    }
}
