using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using HotPathAllocationAnalyzer.Detectors;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace HotPathAllocationAnalyzer;

/// <summary>Result of following a call: the chain of methods ending at the first allocation found.</summary>
internal sealed class AllocationPath
{
    public AllocationPath(ImmutableArray<IMethodSymbol> chain, string kind)
    {
        Chain = chain;
        Kind = kind;
    }

    /// <summary>Methods from the direct callee down to the allocating method.</summary>
    public ImmutableArray<IMethodSymbol> Chain { get; }

    /// <summary>Allocation kind found at the end of the chain.</summary>
    public string Kind { get; }

    public string Describe() => string.Join(" -> ", Chain.Select(HotPathContext.Display));
}

/// <summary>
/// Follows calls from a hot path into unannotated methods declared in the same compilation and finds the
/// first hidden allocation reachable within a depth budget. Results are memoized per compilation.
/// </summary>
internal sealed class TransitiveAllocationWalker
{
    private readonly Compilation _compilation;
    private readonly IReadOnlyList<IAllocationDetector> _detectors;
    private readonly int _maxDepth;
    private readonly DetectionOptions _options;
    private readonly ConcurrentDictionary<IMethodSymbol, AllocationPath?> _cache = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<(IMethodSymbol Method, int Depth), AllocationPath?> _memo = new(new MemoKeyComparer());

    public TransitiveAllocationWalker(Compilation compilation, IReadOnlyList<IAllocationDetector> detectors, int maxDepth, DetectionOptions options)
    {
        _compilation = compilation;
        _detectors = detectors;
        _maxDepth = maxDepth;
        _options = options;
    }

    /// <summary>Returns the method a call operation targets when it is eligible for transitive analysis.</summary>
    public static IMethodSymbol? GetCallee(IOperation operation)
    {
        var method = operation switch
        {
            IInvocationOperation invocation => invocation.TargetMethod,
            IObjectCreationOperation creation => creation.Constructor,
            IPropertyReferenceOperation property => GetPropertyAccessor(property),
            IBinaryOperation binary => binary.OperatorMethod,
            IUnaryOperation unary => unary.OperatorMethod,
            IConversionOperation conversion => conversion.OperatorMethod,
            ICompoundAssignmentOperation compound => compound.OperatorMethod,
            IIncrementOrDecrementOperation increment => increment.OperatorMethod,
            _ => null,
        };

        return method?.OriginalDefinition;
    }

    private static IMethodSymbol? GetPropertyAccessor(IPropertyReferenceOperation property)
    {
        var isSimpleAssignmentTarget = property.Parent is ISimpleAssignmentOperation assignment && assignment.Target == property;
        return isSimpleAssignmentTarget ? property.Property.SetMethod : property.Property.GetMethod;
    }

    /// <summary>Finds an allocation reachable from <paramref name="callee"/>, or null when none is found.</summary>
    public AllocationPath? Find(IMethodSymbol callee, CancellationToken cancellationToken) =>
        Find(callee, 1, ImmutableHashSet.Create<IMethodSymbol>(SymbolEqualityComparer.Default), cancellationToken);

    private AllocationPath? Find(IMethodSymbol method, int depth, ImmutableHashSet<IMethodSymbol> visiting, CancellationToken cancellationToken) =>
        Find(method, depth, visiting, out _, cancellationToken);

    // cutByVisiting is set when the search met a method already on the call stack. Such a result depends on that stack,
    // so it is returned but never memoized: the same (method, depth) reached through another stack may answer differently.
    private AllocationPath? Find(IMethodSymbol method, int depth, ImmutableHashSet<IMethodSymbol> visiting, out bool cutByVisiting, CancellationToken cancellationToken)
    {
        cutByVisiting = false;
        if (depth > _maxDepth || HotPathContext.IsAnnotated(method))
        {
            return null;
        }

        if (visiting.Contains(method))
        {
            cutByVisiting = true;
            return null;
        }

        // Only cache results computed with the full remaining budget from the top, so depth limits stay exact.
        if (depth == 1 && _cache.TryGetValue(method, out var cached))
        {
            return cached;
        }

        // The depth is part of the key, so a memoized result holds for every call stack that does not cut it.
        var key = (method, depth);
        if (_memo.TryGetValue(key, out var memoized))
        {
            return memoized;
        }

        var result = Compute(method, depth, visiting.Add(method), out cutByVisiting, cancellationToken);
        if (!cutByVisiting)
        {
            _memo.TryAdd(key, result);
        }

        if (depth == 1)
        {
            _cache.TryAdd(method, result);
        }

        return result;
    }

    private AllocationPath? Compute(IMethodSymbol method, int depth, ImmutableHashSet<IMethodSymbol> visiting, out bool cutByVisiting, CancellationToken cancellationToken)
    {
        cutByVisiting = false;
        var body = GetBody(method, cancellationToken);
        if (body is null)
        {
            return null;
        }

        var operations = HotPathContext.DescendantsAndSelf(body).ToList();
        foreach (var operation in operations)
        {
            foreach (var detector in _detectors)
            {
                if (!detector.Kinds.Contains(operation.Kind))
                {
                    continue;
                }

                var finding = detector.Detect(operation, _options).FirstOrDefault();
                if (finding is not null)
                {
                    return new AllocationPath(ImmutableArray.Create(method), finding.Kind);
                }
            }
        }

        foreach (var operation in operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = GetCallee(operation);
            if (next is null)
            {
                continue;
            }

            var inner = Find(next, depth + 1, visiting, out var innerCut, cancellationToken);
            cutByVisiting |= innerCut;
            if (inner is not null)
            {
                return new AllocationPath(inner.Chain.Insert(0, method), inner.Kind);
            }
        }

        return null;
    }

    private sealed class MemoKeyComparer : IEqualityComparer<(IMethodSymbol Method, int Depth)>
    {
        public bool Equals((IMethodSymbol Method, int Depth) x, (IMethodSymbol Method, int Depth) y) =>
            x.Depth == y.Depth && SymbolEqualityComparer.Default.Equals(x.Method, y.Method);

        public int GetHashCode((IMethodSymbol Method, int Depth) key) =>
            unchecked(SymbolEqualityComparer.Default.GetHashCode(key.Method) * 397 + key.Depth);
    }

    private IOperation? GetBody(IMethodSymbol method, CancellationToken cancellationToken)
    {
        // A call to a partial method binds to the defining part, which has no body; the body lives on the implementation part.
        var declared = method.PartialImplementationPart ?? method;
        if (declared.DeclaringSyntaxReferences.Length == 0)
        {
            return null;
        }

        foreach (var reference in declared.DeclaringSyntaxReferences)
        {
            if (!_compilation.ContainsSyntaxTree(reference.SyntaxTree))
            {
                continue;
            }

            var syntax = reference.GetSyntax(cancellationToken);
            var model = _compilation.GetSemanticModel(reference.SyntaxTree);
            // Methods and constructors resolve to their body operation, expression-bodied getters to the arrow clause.
            var operation = model.GetOperation(syntax, cancellationToken);
            if (operation is not null)
            {
                return operation;
            }
        }

        return null;
    }
}
