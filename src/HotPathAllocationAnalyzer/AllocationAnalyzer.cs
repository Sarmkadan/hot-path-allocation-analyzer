using System.Collections.Generic;
using System.Collections.Immutable;
using HotPathAllocationAnalyzer.Detectors;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace HotPathAllocationAnalyzer;

/// <summary>
/// Reports hidden heap allocations inside members marked <c>[HotPath]</c> or <c>[NoAlloc]</c>.
/// Transitive mode (<c>hot_path_allocation.transitive = true</c>, implied by <c>[NoAlloc]</c>) additionally follows
/// calls into unannotated methods of the same compilation and reports HPA008 with the call chain.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AllocationAnalyzer : DiagnosticAnalyzer
{
    private static readonly IReadOnlyList<IAllocationDetector> s_detectors =
    [
        new ClosureCaptureDetector(),
        new BoxingDetector(),
        new ParamsArrayDetector(),
        new LinqDetector(),
        new InterpolationDetector(),
        new EnumeratorBoxingDetector(),
        new AsyncStateMachineDetector(),
    ];

    private static readonly ImmutableArray<OperationKind> s_callKinds =
        ImmutableArray.Create(OperationKind.Invocation, OperationKind.ObjectCreation, OperationKind.PropertyReference);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Descriptors.All);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        foreach (var detector in s_detectors)
        {
            context.RegisterOperationAction(c => RunDetector(c, detector), detector.Kinds);
        }

        var walkers = new System.Collections.Concurrent.ConcurrentDictionary<int, TransitiveAllocationWalker>();
        var compilation = context.Compilation;
        context.RegisterOperationAction(
            c =>
            {
                var level = HotPathContext.GetLevel(c.ContainingSymbol);
                if (level == HotPathLevel.None)
                {
                    return;
                }

                var tree = c.Operation.Syntax.SyntaxTree;
                if (level != HotPathLevel.NoAlloc && !HotPathContext.IsTransitiveEnabled(c.Options, tree))
                {
                    return;
                }

                var callee = TransitiveAllocationWalker.GetCallee(c.Operation);
                if (callee is null || HotPathContext.IsAnnotated(callee) || SymbolEqualityComparer.Default.Equals(callee, c.ContainingSymbol))
                {
                    return;
                }

                var maxDepth = HotPathContext.GetMaxDepth(c.Options, tree);
                var walker = walkers.GetOrAdd(maxDepth, d => new TransitiveAllocationWalker(compilation, s_detectors, d));
                var path = walker.Find(callee, c.CancellationToken);
                if (path is not null)
                {
                    c.ReportDiagnostic(Diagnostic.Create(
                        Descriptors.Transitive,
                        c.Operation.Syntax.GetLocation(),
                        HotPathContext.Display(callee),
                        path.Kind,
                        $"{HotPathContext.Display(c.ContainingSymbol)} -> {path.Describe()}"));
                }
            },
            s_callKinds);
    }

    private static void RunDetector(OperationAnalysisContext context, IAllocationDetector detector)
    {
        if (HotPathContext.GetLevel(context.ContainingSymbol) == HotPathLevel.None)
        {
            return;
        }

        foreach (var finding in detector.Detect(context.Operation))
        {
            context.ReportDiagnostic(finding.ToDiagnostic());
        }
    }
}
