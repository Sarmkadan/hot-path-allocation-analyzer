using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

/// <summary>
/// Pins which code is hot for a given annotation placement: accessors, local functions, lambdas, nested and partial types,
/// and attributes matched by simple name. Every probe is <c>object o = v;</c> (HPA002) so expectations stay simple.
/// </summary>
public class AnnotationScopeTests
{
    private static string Wrap(string members) => $$"""
        using System;
        using HotPathAllocation;

        public class Subject
        {
        {{members}}
        }
        """;

    [Fact]
    public async Task Property_Attribute_CoversGetterAndSetter()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            public class Subject
            {
                private int _field;

                [HotPath]
                public int Value
                {
                    get { object o = _field; return _field; }
                    set { object o = value; _field = value; }
                }
            }
            """);

        Assert.Equal(["HPA002", "HPA002"], ids);
    }

    [Fact]
    public async Task Indexer_Attribute_CoversAccessor()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            public class Subject
            {
                [HotPath]
                public object this[int index] => index;
            }
            """);

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task Event_Attribute_CoversAddAndRemove()
    {
        var ids = await IdsAsync("""
            using System;
            using HotPathAllocation;

            public class Subject
            {
                [HotPath]
                public event Action Changed
                {
                    add { object o = 1; }
                    remove { object o = 1; }
                }
            }
            """);

        Assert.Equal(["HPA002", "HPA002"], ids);
    }

    [Fact]
    public async Task LocalFunction_InsideHotMethod_IsHot()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public object Run()
                {
                    object Local(int v) => v;
                    return Local(1);
                }
            """));

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task Lambda_InsideHotMethod_IsHot()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public object Run()
                {
                    Func<int, object> f = static v => v;
                    return f(1);
                }
            """));

        Assert.Equal(["HPA002"], ids);
    }

    [Fact(Skip = "Known gap: operations in a local function body report the enclosing method as ContainingSymbol, so an attribute on the local function is never consulted. Fix belongs in AllocationAnalyzer, not GetLevel/OwnLevel.")]
    public async Task LocalFunction_AnnotatedInsideColdMethod_IsHot()
    {
        var ids = await IdsAsync(Wrap("""
                public object Run()
                {
                    [HotPath]
                    object Local(int v) => v;
                    return Local(1);
                }
            """));

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task NestedType_InsideHotType_IsHot()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            [HotPath]
            public class Outer
            {
                public class Inner
                {
                    public object Box(int v) => v;
                }
            }
            """);

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task RecordStruct_Annotated_MembersAreHot()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            [HotPath]
            public readonly record struct Point(int X, int Y)
            {
                public object Box() => X;
            }
            """);

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task Operator_InHotType_IsHot()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            [HotPath]
            public readonly struct V
            {
                public static object operator +(V a, int v) => v;
            }
            """);

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task InstanceAndStaticFieldInitializers_InHotType_AreAnalyzed()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            [HotPath]
            public class Subject
            {
                private object _a = 1;
                private static object s_b = 2;
            }
            """);

        Assert.Equal(["HPA002", "HPA002"], ids);
    }

    [Fact]
    public async Task PartialClass_AttributeOnOnePart_AppliesToBothParts()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            [HotPath]
            public partial class Subject
            {
                public object First(int v) => v;
            }

            public partial class Subject
            {
                public object Second(int v) => v;
            }
            """);

        Assert.Equal(["HPA002", "HPA002"], ids);
    }

    [Fact]
    public async Task AttributeInOtherNamespace_IsRecognized()
    {
        var ids = await IdsAsync("""
            namespace My.Company
            {
                public sealed class HotPathAttribute : System.Attribute { }
            }

            [My.Company.HotPath]
            public class Subject
            {
                public object Box(int v) => v;
            }
            """);

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task AttributeNamedWithoutSuffix_IsRecognized()
    {
        var ids = await IdsAsync("""
            namespace My.Company
            {
                public sealed class NoAlloc : System.Attribute { }
            }

            [My.Company.NoAlloc]
            public class Subject
            {
                public object Box(int v) => v;
            }
            """);

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task SimilarlyNamedAttribute_IsIgnored()
    {
        var ids = await IdsAsync("""
            namespace My.Company
            {
                public sealed class HotPathFooAttribute : System.Attribute { }
                public sealed class MyHotPathAttribute : System.Attribute { }
            }

            [My.Company.HotPathFoo]
            public class Subject
            {
                [My.Company.MyHotPath]
                public object Box(int v) => v;
            }
            """);

        Assert.Empty(ids);
    }

    [Fact]
    public async Task NoAllocOnType_WithHotPathOnMethod_NoAllocWins()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            [NoAlloc]
            public class Subject
            {
                [HotPath]
                public object Run(int v) => Cold.Helper(v);
            }

            public static class Cold
            {
                public static string Helper(int v) => $"{v}";
            }
            """);

        Assert.Equal(["HPA008"], ids);
    }

    [Fact]
    public async Task HotPathOnType_NoAllocOnMethod_MethodIsTransitive()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            [HotPath]
            public class Subject
            {
                [NoAlloc]
                public object Run(int v) => Cold.Helper(v);
            }

            public static class Cold
            {
                public static string Helper(int v) => $"{v}";
            }
            """);

        Assert.Equal(["HPA008"], ids);
    }

    [Fact]
    public async Task ColdMethodInColdType_NextToHotType_IsClean()
    {
        var ids = await IdsAsync("""
            using System;
            using System.Linq;
            using HotPathAllocation;

            public class Cold
            {
                public object Run(int v) => $"{v}" + new[] { v }.Count() + v;
            }

            [HotPath]
            public class Hot
            {
                public int Add(int a, int b) => a + b;
            }
            """);

        Assert.Empty(ids);
    }
}
