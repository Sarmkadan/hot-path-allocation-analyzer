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

    public static string Display(ISymbol symbol) =>
        symbol.ContainingType is { } type ? $"{type.Name}.{symbol.Name}" : symbol.Name;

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
