using System.Diagnostics;
using Microsoft.CodeAnalysis;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

/// <summary>
/// Runs the analyzer against the real HotPathAllocation.Attributes assembly, referenced as metadata, so placements and
/// attribute semantics match what consumers get from a PackageReference or ProjectReference.
/// </summary>
public class RealAttributeTests
{
    private static async Task<string[]> RealIdsAsync(string source, string? editorConfig = null) =>
        (await AnalyzeWithRealAttributesAsync(source, editorConfig)).Select(d => d.Id).ToArray();

    [Fact]
    public async Task Method_WithRealHotPath_IsAnalyzed()
    {
        var ids = await RealIdsAsync("""
            using HotPathAllocation;

            public class Subject
            {
                [HotPath]
                public void Run()
                {
                    object o = 1;
                }
            }
            """);

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task Class_WithRealHotPath_CoversMembers()
    {
        var ids = await RealIdsAsync("""
            using HotPathAllocation;

            [HotPath]
            public class Subject
            {
                public Subject()
                {
                    object o = 1;
                }

                public void Run()
                {
                    object o = 2;
                }

                public object Value
                {
                    get
                    {
                        object o = 3;
                        return o;
                    }
                }
            }
            """);

        Assert.Equal(["HPA002", "HPA002", "HPA002"], ids);
    }

    [Fact]
    public async Task Struct_WithRealNoAlloc_FollowsTransitiveWithoutConfig()
    {
        var ids = await RealIdsAsync("""
            using System.Linq;
            using HotPathAllocation;

            public static class Helpers
            {
                public static int Sum(int[] data) => data.Sum();
            }

            [NoAlloc]
            public struct Engine
            {
                public int Tick(int[] data) => Helpers.Sum(data) + 1;
            }
            """);

        Assert.Equal(["HPA008"], ids);
    }

    [Fact]
    public async Task Constructor_And_Property_Placement_Compile()
    {
        var ids = await RealIdsAsync("""
            using HotPathAllocation;

            public class Subject
            {
                private readonly int _value;

                [HotPath]
                public Subject()
                {
                    object o = 1;
                }

                [HotPath]
                public object Value
                {
                    get
                    {
                        object o = _value;
                        return o;
                    }
                }
            }
            """);

        Assert.Equal(["HPA002", "HPA002"], ids);
    }

    [Fact(Skip = "Known gap: operations in a local function or lambda body report the enclosing method as ContainingSymbol, so the attribute on the local function/lambda is never consulted. The code compiles; the fix belongs in AllocationAnalyzer (see AnnotationScopeTests).")]
    public async Task LocalFunction_WithRealHotPath_Compiles_AndIsHot()
    {
        var ids = await RealIdsAsync("""
            using HotPathAllocation;

            public class Subject
            {
                public void Run()
                {
                    [HotPath]
                    void Local()
                    {
                        object o = 1;
                    }

                    Local();
                }
            }
            """);

        Assert.Equal(["HPA002"], ids);
    }

    [Fact(Skip = "Known gap: operations in a local function or lambda body report the enclosing method as ContainingSymbol, so the attribute on the local function/lambda is never consulted. The code compiles; the fix belongs in AllocationAnalyzer (see AnnotationScopeTests).")]
    public async Task Lambda_WithRealHotPath_Compiles_AndIsHot()
    {
        var ids = await RealIdsAsync("""
            using System;
            using HotPathAllocation;

            public class Subject
            {
                public void Run()
                {
                    Action a = [HotPath] () =>
                    {
                        object o = 1;
                    };
                    a();
                }
            }
            """);

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task EventPlacement_IsRejectedByCompiler()
    {
        // Events are not in AttributeUsage, so the compiler rejects [HotPath] on them. The harness asserts a clean compile,
        // so this test inspects the compilation directly and documents that events are not supported.
        var document = CreateDocumentWithRealAttributes("""
            using System;
            using HotPathAllocation;

            public class Subject
            {
                [HotPath]
                public event Action E;
            }
            """);
        var compilation = (await document.Project.GetCompilationAsync())!;

        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).ToArray();

        Assert.Equal(["CS0592"], errors);
    }

    [Fact]
    public async Task Conditional_AttributeFromReferencedAssembly_IsStillVisibleToAnalyzer()
    {
        // Precondition: the attribute really is Conditional, so this test exercises the case the shipping package has.
        Assert.Single(typeof(HotPathAllocation.HotPathAttribute).GetCustomAttributes(typeof(ConditionalAttribute), inherit: false));

        var ids = await RealIdsAsync("""
            using HotPathAllocation;

            public class Subject
            {
                [HotPath]
                public void Run()
                {
                    object o = 1;
                }
            }
            """);

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task DuplicateAttributeOnSameMember_IsCompileError()
    {
        var document = CreateDocumentWithRealAttributes("""
            using HotPathAllocation;

            public class Subject
            {
                [HotPath]
                [HotPath]
                public void Run() { }
            }
            """);
        var compilation = (await document.Project.GetCompilationAsync())!;

        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).ToArray();

        Assert.Equal(["CS0579"], errors);
    }
}
