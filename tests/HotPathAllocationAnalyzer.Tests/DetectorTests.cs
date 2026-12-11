using System.Globalization;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

public class DetectorTests
{
    private static string Wrap(string members) => $$"""
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using HotPathAllocation;

        public class Subject
        {
        {{members}}
        }
        """;

    [Fact]
    public async Task Closure_CapturingLocal_ReportsHpa001WithCapturedName()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public Func<int, int> Make(int offset) => x => x + offset;
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA001", diagnostic.Id);
        Assert.Contains("'offset'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closure_CapturingThis_ReportsThis()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private int _gain = 2;

                [HotPath]
                public Func<int, int> Make() => x => x * _gain;
            """));

        Assert.Contains("'this'", Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closure_StaticLambdaOrNoCapture_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public int Run()
                {
                    const int k = 3;
                    Func<int, int> a = static x => x + 1;
                    Func<int, int> b = x => { var y = x * k; return y; };
                    return a(1) + b(2);
                }
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Closure_InstanceMethodGroup_ReportsDelegateAllocation()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private int Twice(int x) => x * 2;

                [HotPath]
                public Func<int, int> Make() => Twice;
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA001", diagnostic.Id);
        Assert.Contains("delegate", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closure_StaticMethodGroup_IsCleanOnCSharp11ButReportedOnCSharp10()
    {
        var source = Wrap("""
                private static int Twice(int x) => x * 2;

                [HotPath]
                public Func<int, int> Make() => Twice;
            """);

        Assert.Empty(await IdsAsync(source));
        Assert.Equal(["HPA001"], await IdsAsync(source, languageVersion: Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp10));
    }

    [Fact]
    public async Task Closure_LambdaInsideLambda_CapturingOnlyOuterLambdaLocal_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public Func<Func<int>> Make() => () => { int local = 1; return () => local; };
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Closure_InnerLambdaCapturingHotScopeThroughOuterLambda_ReportsOnceWithoutOuterLocal()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public Func<int, Func<int>> Make(int offset) => a => () => a + offset;
            """));

        // The outer lambda starts first in the source and captures 'offset' to build the inner closure; the inner lambda is the last one.
        var ordered = diagnostics.OrderBy(d => d.Location.SourceSpan.Start).ToList();
        Assert.Equal(2, ordered.Count);
        Assert.All(ordered, d => Assert.Equal("HPA001", d.Id));
        var inner = ordered[1].GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("lambda captures 'offset'", inner, StringComparison.Ordinal);
        Assert.DoesNotContain("'a'", inner, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closure_LambdaCapturingPrimaryConstructorParameter_ReportsThis()
    {
        var diagnostics = await AnalyzeAsync("""
            using System;
            using HotPathAllocation;

            public class Subject(int gain)
            {
                [HotPath]
                public Func<int, int> Make() => x => x * gain;
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA001", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("lambda captures 'this'", message, StringComparison.Ordinal);
        Assert.DoesNotContain("'gain'", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closure_NonStaticLocalFunctionUsedAsDelegate_ReportsDelegateAllocation()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public Func<int, int> Make(int factor)
                {
                    int Scale(int x) => x * factor;
                    return Scale;
                }
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA001", diagnostic.Id);
        Assert.Contains("method group 'Scale' binds an instance", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closure_StaticLocalFunctionMethodGroup_ReportedOnCSharp10()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public Func<int, int> Make()
                {
                    static int Twice(int x) => x * 2;
                    return Twice;
                }
            """), languageVersion: Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp10);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA001", diagnostic.Id);
        Assert.Contains("method group 'Twice' allocates a delegate before C# 11", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnannotatedMethod_IsNeverReported()
    {
        var ids = await IdsAsync(Wrap("""
                public string Cold(int value, IEnumerable<int> items)
                {
                    object boxed = value;
                    Func<int> f = () => value;
                    return $"{value}" + items.Count() + boxed;
                }
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task HotPathOnType_AppliesToAllMembers()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            [HotPath]
            public struct Mixer
            {
                public object Box(int value) => value;
                public int Property { get { object o = 1; return (int)o; } }
            }
            """);

        Assert.Equal(["HPA002", "HPA002"], ids);
    }

    [Fact]
    public async Task Boxing_ValueTypeToObject_ReportsHpa002()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public object Box(float sample) => sample;
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA002", diagnostic.Id);
        Assert.Contains("'float' is converted to 'object'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Boxing_StructToInterface_ReportsHpa002()
    {
        var ids = await IdsAsync(Wrap("""
                public struct Gain : IComparable<Gain> { public int CompareTo(Gain other) => 0; }

                [HotPath]
                public IComparable<Gain> AsInterface(Gain g) => g;
            """));

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task Boxing_NonOverriddenObjectMethodOnStruct_ReportsReceiverBoxing()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public struct Plain { public int A; }

                [HotPath]
                public int Hash(Plain p) => p.GetHashCode();
            """));

        Assert.Contains("boxes the receiver", Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Boxing_GenericConstrainedCall_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                public struct Gain : IComparable<Gain> { public int CompareTo(Gain other) => 0; }

                private static int Compare<T>(T a, T b) where T : IComparable<T> => a.CompareTo(b);

                [HotPath]
                public int Run(Gain a, Gain b) => Compare(a, b);
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Boxing_ConstrainedStructTypeParameterEqualsAndHashCode_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public int Hash<T>(T a) where T : struct => a.GetHashCode();

                [HotPath]
                public bool Same<T>(T a, T b) where T : struct, IEquatable<T> => a.Equals(b);
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Boxing_EnumHasFlag_IsCleanByDefault()
    {
        var ids = await IdsAsync(Wrap("""
                public enum Flags { None, A = 1, B = 2 }

                [HotPath]
                public bool Has(Flags f) => f.HasFlag(Flags.A);
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Boxing_EnumHasFlag_ReportedWhenOptionEnabled()
    {
        const string config = """
            root = true

            [*.cs]
            hot_path_allocation.enum_hasflag_allocates = true
            """;
        var diagnostics = await AnalyzeAsync(Wrap("""
                public enum Flags { None, A = 1, B = 2 }

                [HotPath]
                public bool Has(Flags f) => f.HasFlag(Flags.A);
            """), config);

        Assert.Contains(
            diagnostics,
            d => d.Id == "HPA002" && d.GetMessage(CultureInfo.InvariantCulture).Contains("'Enum.HasFlag'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Boxing_GetTypeOnStruct_ReportsDedicatedHint()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Wrap("""
                public struct Plain { public int A; }

                [HotPath]
                public string Name(Plain p) => p.GetType().Name;
            """)));

        Assert.Equal("HPA002", diagnostic.Id);
        Assert.Contains("GetType() on a struct always boxes", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Boxing_PrimitiveInConcatenation_ReportsOnlyHpa005()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public string Label(int v) => "v" + v;
            """));

        Assert.Equal(["HPA005"], ids);
    }

    [Fact]
    public async Task Boxing_OverridingStructInConcatenation_IsNotBoxing()
    {
        var ids = await IdsAsync(Wrap("""
                public struct Tag { public override string ToString() => "x"; }

                [HotPath]
                public string Label(Tag t) => "t" + t;
            """));

        Assert.Equal(["HPA005"], ids);
    }

    [Fact]
    public async Task Boxing_PlainStructInConcatenation_StillReportsHpa002()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public struct Plain { public int A; }

                [HotPath]
                public string Label(Plain p) => "p" + p;
            """));

        Assert.Contains(
            diagnostics,
            d => d.Id == "HPA002" && d.GetMessage(CultureInfo.InvariantCulture).Contains("no ToString() override", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Boxing_EnumInConcatenation_StillReportsHpa002()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public string Label(DayOfWeek day) => "d" + day;
            """));

        Assert.Contains(
            diagnostics,
            d => d.Id == "HPA002" && d.GetMessage(CultureInfo.InvariantCulture).Contains("no ToString() override", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Boxing_ObjectAssignment_StillReported()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public object Box(int v)
                {
                    object o = v;
                    return o;
                }
            """));

        Assert.Equal(["HPA002"], ids);
    }

    [Fact]
    public async Task Boxing_NullableToObject_Reports()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Wrap("""
                [HotPath]
                public object Box(int? v) => v;
            """)));

        Assert.Equal("HPA002", diagnostic.Id);
        // Nullable flow analysis annotates the target as 'object?' because a null int? boxes to a null object.
        Assert.Contains("'int?' is converted to 'object", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Boxing_EnumToSystemEnum_Reports()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Wrap("""
                [HotPath]
                public Enum AsEnum(DayOfWeek d) => d;
            """)));

        Assert.Equal("HPA002", diagnostic.Id);
        Assert.Contains("'DayOfWeek' is converted to 'Enum'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Boxing_StructToValueType_Reports()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Wrap("""
                public struct Plain { public int A; }

                [HotPath]
                public ValueType AsValue(Plain p) => p;
            """)));

        Assert.Equal("HPA002", diagnostic.Id);
        Assert.Contains("'Plain' is converted to 'ValueType'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Boxing_UnconstrainedTypeParameterToObject_Reports()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Wrap("""
                [HotPath]
                public object Box<T>(T v) => v;
            """)));

        Assert.Equal("HPA002", diagnostic.Id);
        // The operand is annotated 'T?' because an unconstrained T may be null.
        Assert.Contains("'T?' is converted to 'object", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Boxing_ClassConstrainedTypeParameter_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public object Box<T>(T v) where T : class => v;
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Boxing_ReferenceConversions_AreClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public object AsObject(string s) => s;

                [HotPath]
                public IEnumerable<int> AsEnumerable(int[] values) => values;
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Boxing_ArgumentToObjectParameter_ReportsAtArgument()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Wrap("""
                private static void Use(object o) { }

                [HotPath]
                public void Run(int value) => Use(value * 2);
            """)));

        Assert.Equal("HPA002", diagnostic.Id);
        Assert.Equal("value * 2", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Contains("keep the value strongly typed", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Boxing_UserDefinedConversionToInterfaceHolder_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                public interface IHolder { }
                public sealed class Holder : IHolder { }
                public struct Gain { public static implicit operator Holder(Gain g) => new Holder(); }

                [HotPath]
                public IHolder AsHolder(Gain g) => (Holder)g;
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Boxing_FixOffered_ForPrivateStaticSourceCallee()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public interface IFilter { bool Accept(int x); }
                public struct Gain : IFilter { public bool Accept(int x) => x > 0; }

                private static bool Check(IFilter filter) => filter.Accept(1);

                [HotPath]
                public bool Run(Gain g) => Check(g);
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA002");
        Assert.True(diagnostic.Properties.TryGetValue(Descriptors.FixKey, out var fix));
        Assert.Equal(Descriptors.FixGenericConstraint, fix);
        Assert.Contains("make the callee generic", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Boxing_FixNotOffered_ForVirtualCallee()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public interface IFilter { bool Accept(int x); }
                public struct Gain : IFilter { public bool Accept(int x) => x > 0; }

                public virtual bool Check(IFilter filter) => filter.Accept(1);

                [HotPath]
                public bool Run(Gain g) => Check(g);
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA002");
        Assert.False(diagnostic.Properties.TryGetValue(Descriptors.FixKey, out _));
    }

    [Fact]
    public async Task Boxing_FixNotOffered_ForOverride()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public interface IFilter { bool Accept(int x); }
                public struct Gain : IFilter { public bool Accept(int x) => x > 0; }

                public class Baseline
                {
                    public virtual bool Check(IFilter filter) => true;
                }

                public class Derived : Baseline
                {
                    public override bool Check(IFilter filter) => filter.Accept(1);

                    [HotPath]
                    public bool Run(Gain g) => Check(g);
                }
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA002");
        Assert.False(diagnostic.Properties.TryGetValue(Descriptors.FixKey, out _));
    }

    [Fact]
    public async Task Boxing_FixNotOffered_ForImplicitInterfaceImplementation()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public interface IFilter { bool Accept(int x); }
                public struct Gain : IFilter { public bool Accept(int x) => x > 0; }

                public interface IRule { bool Apply(IFilter filter); }
                public sealed class Rule : IRule
                {
                    public bool Apply(IFilter filter) => filter.Accept(1);
                }

                private readonly Rule _rule = new Rule();

                [HotPath]
                public bool Run(Gain g) => _rule.Apply(g);
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA002");
        Assert.False(diagnostic.Properties.TryGetValue(Descriptors.FixKey, out _));
    }

    [Fact]
    public async Task Boxing_FixNotOffered_ForInterfaceDeclaredMethod()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public interface IFilter { bool Accept(int x); }
                public struct Gain : IFilter { public bool Accept(int x) => x > 0; }

                public interface IRule { bool Apply(IFilter filter) => filter.Accept(1); }
                public sealed class Rule : IRule { }

                private readonly IRule _rule = new Rule();

                [HotPath]
                public bool Run(Gain g) => _rule.Apply(g);
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA002");
        Assert.False(diagnostic.Properties.TryGetValue(Descriptors.FixKey, out _));
    }

    [Fact]
    public async Task Boxing_FixNotOffered_ForInParameter()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public interface IFilter { bool Accept(int x); }
                public struct Gain : IFilter { public bool Accept(int x) => x > 0; }

                private static bool Check(in IFilter filter) => filter.Accept(1);

                [HotPath]
                public bool Run(Gain g) => Check(g);
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA002");
        Assert.False(diagnostic.Properties.TryGetValue(Descriptors.FixKey, out _));
    }

    [Fact]
    public async Task Boxing_FixNotOffered_ForParamsInterfaceArray()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public interface IFilter { bool Accept(int x); }
                public struct Gain : IFilter { public bool Accept(int x) => x > 0; }

                private static int Count(params IFilter[] filters) => filters.Length;

                [HotPath]
                public int Run(Gain g) => Count(g);
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA002");
        Assert.False(diagnostic.Properties.TryGetValue(Descriptors.FixKey, out _));
    }

    [Fact]
    public async Task Boxing_FixNotOffered_ForMetadataCallee()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private readonly System.Collections.Generic.List<IComparable> _items = new();

                [HotPath]
                public void Run() => _items.Add(5);
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA002");
        Assert.False(diagnostic.Properties.TryGetValue(Descriptors.FixKey, out _));
    }

    [Fact]
    public async Task Boxing_FixNotOffered_ForPartialMethodWithTwoDeclarations()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public interface IFilter { bool Accept(int x); }
                public struct Gain : IFilter { public bool Accept(int x) => x > 0; }

                public partial class Inner
                {
                    private static partial bool Check(IFilter filter);
                    private static partial bool Check(IFilter filter) => filter.Accept(1);

                    [HotPath]
                    public bool Run(Gain g) => Check(g);
                }
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA002");
        Assert.False(diagnostic.Properties.TryGetValue(Descriptors.FixKey, out _));
    }

    [Fact]
    public async Task Boxing_FixNotOffered_ForConstructorParameter()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public interface IFilter { bool Accept(int x); }
                public struct Gain : IFilter { public bool Accept(int x) => x > 0; }

                public sealed class Holder
                {
                    public Holder(IFilter filter) { }
                }

                [HotPath]
                public Holder Make(Gain g) => new Holder(g);
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA002");
        Assert.False(diagnostic.Properties.TryGetValue(Descriptors.FixKey, out _));
    }

    [Fact]
    public async Task ParamsArray_ExpandedCall_ReportsHpa003WithCount()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private static int Sum(params int[] values) => values.Length;

                [HotPath]
                public int Run() => Sum(1, 2, 3);
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA003", diagnostic.Id);
        Assert.Contains("3 argument(s)", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ParamsArray_EmptyOrExplicitArray_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                private static readonly int[] s_cached = [1, 2];
                private static int Sum(params int[] values) => values.Length;

                [HotPath]
                public int Run() => Sum() + Sum(s_cached);
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task ParamsArray_ParamsSpan_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                private static int Sum(params ReadOnlySpan<int> values) => values.Length;

                [HotPath]
                public int Run() => Sum(1, 2, 3);
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task ParamsArray_ConstructorCall_ReportsHpa003()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public sealed class Bus
                {
                    public Bus(params int[] ids) => Count = ids.Length;
                    public int Count { get; }
                }

                [HotPath]
                public int Run() => new Bus(1, 2).Count;
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.Contains("2 argument(s)", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ParamsArray_ObjectParams_ReportsParamsAndBoxing()
    {
        var ids = await IdsAsync(Wrap("""
                private static string Format(string format, params object[] args) => format;

                [HotPath]
                public string Run(int a, int b, int c, int d) => Format("{0}{1}{2}{3}", a, b, c, d);
            """));

        Assert.Equal(1, ids.Count(id => id == "HPA003"));
        Assert.Equal(4, ids.Count(id => id == "HPA002"));
    }

    [Fact]
    public async Task ParamsArray_HintWithoutSpanOverload()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private static int Sum(params int[] values) => values.Length;

                [HotPath]
                public int Run() => Sum(1, 2, 3);
            """));

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.Contains("pass a cached array", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.False(diagnostic.Properties.ContainsKey(Descriptors.FixKey));
    }

    [Fact]
    public async Task ParamsArray_HintWithSpanOverload_CSharp12()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private static int Sum(params int[] values) => values.Length;
                private static int Sum(ReadOnlySpan<int> values) => values.Length;

                [HotPath]
                public int Run() => Sum(1, 2, 3);
            """), languageVersion: Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp12);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.Contains("pass a collection expression", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(Descriptors.FixSpanOverload, diagnostic.Properties[Descriptors.FixKey]);
    }

    [Fact]
    public async Task ParamsArray_SpanOverloadButCSharp11_NoFixProperty()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private static int Sum(params int[] values) => values.Length;
                private static int Sum(ReadOnlySpan<int> values) => values.Length;

                [HotPath]
                public int Run() => Sum(1, 2, 3);
            """), languageVersion: Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp11);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.False(diagnostic.Properties.ContainsKey(Descriptors.FixKey));
    }

    [Fact]
    public async Task ParamsArray_SpanOverloadWithDifferentLeadingParameter_NoFixProperty()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private static float Mix(float gain, params float[] x) => gain * x.Length;
                private static float Mix(double gain, ReadOnlySpan<float> x) => (float)gain * x.Length;

                [HotPath]
                public float Run(float a) => Mix(0.5f, a, a);
            """), languageVersion: Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp12);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.False(diagnostic.Properties.ContainsKey(Descriptors.FixKey));
    }

    [Fact]
    public async Task ParamsArray_StaticVersusInstanceOverload_NoFixProperty()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private static float Mix(params float[] x) => x.Length;
                private float Mix(ReadOnlySpan<float> x) => x.Length;

                [HotPath]
                public float Run(float a) => Mix(a, a);
            """), languageVersion: Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp12);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.False(diagnostic.Properties.ContainsKey(Descriptors.FixKey));
    }

    [Fact]
    public async Task ParamsArray_GenericSpanOverload_HasFixProperty()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private static int Mix<T>(params T[] x) => x.Length;
                private static int Mix<T>(ReadOnlySpan<T> x) => x.Length;

                [HotPath]
                public int Run(float a) => Mix(a, a);
            """), languageVersion: Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp12);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.Equal(Descriptors.FixSpanOverload, diagnostic.Properties[Descriptors.FixKey]);
    }

    [Fact]
    public async Task Linq_MethodAndQuerySyntax_ReportHpa004()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public int Run(int[] data)
                {
                    var a = data.Sum();
                    var b = (from x in data where x > 0 select x).Count();
                    return a + b;
                }
            """));

        var linq = diagnostics.Where(d => d.Id == "HPA004").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        Assert.Contains(linq, m => m.Contains("'Sum'", StringComparison.Ordinal));
        Assert.Contains(linq, m => m.Contains("'Where'", StringComparison.Ordinal));
        Assert.Contains(linq, m => m.Contains("'Count'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Interpolation_ToString_ReportsHpa005()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public string Label(int channel) => $"ch{channel}";
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA005", diagnostic.Id);
        Assert.Contains("interpolation", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interpolation_IntoSpanHandler_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public bool Write(Span<char> buffer, int channel, out int written) =>
                    buffer.TryWrite($"ch{channel}", out written);
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Interpolation_ClassHoleIntoSpanHandler_ReportsHpa005()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public sealed class Tag { }

                [HotPath]
                public bool Write(Span<char> buffer, Tag tag, out int written) =>
                    buffer.TryWrite($"t{tag}", out written);
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA005", diagnostic.Id);
        Assert.Contains("interpolation hole", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interpolation_IntHoleIntoSpanHandler_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public bool Write(Span<char> buffer, int channel, out int written) =>
                    buffer.TryWrite($"ch{channel}", out written);
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Interpolation_SpanFormattableStructHoleIntoSpanHandler_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                public readonly struct Id : ISpanFormattable
                {
                    public readonly int Value;

                    public Id(int value) => Value = value;

                    public string ToString(string? format, IFormatProvider? provider) => Value.ToString(provider);

                    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
                        Value.TryFormat(destination, out charsWritten, format, provider);
                }

                [HotPath]
                public bool Write(Span<char> buffer, Id id, out int written) =>
                    buffer.TryWrite($"id{id}", out written);
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Concatenation_ReportsOncePerExpression_AndConstantsAreClean()
    {
        var ids = await IdsAsync(Wrap("""
                private const string Prefix = "a" + "b";

                [HotPath]
                public string Join(string x, string y, string z) => x + y + z + Prefix;
            """));

        Assert.Equal(["HPA005"], ids);
    }

    [Fact]
    public async Task Concatenation_CompoundAssignment_ReportsHpa005()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private string _log = "";

                [HotPath]
                public void Add(string s) { _log += s; }
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA005", diagnostic.Id);
        Assert.Contains("'+='", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Concatenation_CompoundWithNestedAdd_ReportsOnce()
    {
        var ids = await IdsAsync(Wrap("""
                private string _log = "";

                [HotPath]
                public void Add(string s) { _log += s + "!"; }
            """));

        Assert.Equal(["HPA005"], ids);
    }

    [Fact]
    public async Task Concatenation_NumericCompoundAssignment_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                private int _total;

                [HotPath]
                public void Add(int value) { _total += value; }
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Concatenation_DelegateCompoundAssignment_IsNotHpa005()
    {
        var ids = await IdsAsync(Wrap("""
                private Action _handler = () => { };

                [HotPath]
                public void Add(Action h) { _handler += h; }
            """));

        Assert.DoesNotContain("HPA005", ids);
    }

    [Fact]
    public async Task EnumeratorBoxing_InterfaceTypedCollection_ReportsHpa006()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public int Run(IEnumerable<int> items)
                {
                    var total = 0;
                    foreach (var item in items) { total += item; }
                    return total;
                }
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA006", diagnostic.Id);
        Assert.Contains("IEnumerator<int>", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnumeratorBoxing_ConcreteListArrayAndSpan_AreClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public int Run(List<int> list, int[] array, ReadOnlySpan<int> span, string text)
                {
                    var total = 0;
                    foreach (var i in list) { total += i; }
                    foreach (var i in array) { total += i; }
                    foreach (var i in span) { total += i; }
                    foreach (var c in text) { total += c; }
                    return total;
                }
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Async_TaskMethod_ReportsHpa007WithHint()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public async Task<int> ReadAsync(Task<int> source) => await source;
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA007", diagnostic.Id);
        Assert.Contains("'ReadAsync'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("ValueTask", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Async_PoolingBuilder_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
                public async ValueTask<int> ReadAsync(ValueTask<int> source) => await source;
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Async_DefaultValueTaskBuilderAttribute_StillReportsHpa007()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.AsyncValueTaskMethodBuilder<>))]
                public async ValueTask<int> ReadAsync(ValueTask<int> source) => await source;
            """));

        Assert.Equal(["HPA007"], ids);
    }

    [Fact]
    public async Task Async_NonGenericPoolingBuilder_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder))]
                public async ValueTask Read(ValueTask source) => await source;
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Async_CustomBuilderOutsideBcl_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(MyBuilders.MyValueTaskBuilder<>))]
                public async ValueTask<int> ReadAsync(ValueTask<int> source) => await source;
            """) + """

            namespace MyBuilders
            {
                public sealed class MyValueTaskBuilder<T>
                {
                    private readonly System.Threading.Tasks.TaskCompletionSource<T> _completion = new();

                    public static MyValueTaskBuilder<T> Create() => new();

                    public System.Threading.Tasks.ValueTask<T> Task => new(_completion.Task);

                    public void Start<TStateMachine>(ref TStateMachine stateMachine)
                        where TStateMachine : System.Runtime.CompilerServices.IAsyncStateMachine
                        => stateMachine.MoveNext();

                    public void SetStateMachine(System.Runtime.CompilerServices.IAsyncStateMachine stateMachine) { }

                    public void SetException(System.Exception exception) => _completion.TrySetException(exception);

                    public void SetResult(T result) => _completion.TrySetResult(result);

                    public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
                        where TAwaiter : System.Runtime.CompilerServices.INotifyCompletion
                        where TStateMachine : System.Runtime.CompilerServices.IAsyncStateMachine
                        => throw new System.NotSupportedException();

                    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
                        where TAwaiter : System.Runtime.CompilerServices.ICriticalNotifyCompletion
                        where TStateMachine : System.Runtime.CompilerServices.IAsyncStateMachine
                        => throw new System.NotSupportedException();
                }
            }
            """);

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Async_LambdaInsideHotPath_ReportsHpa007()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public Func<Task> Make() => static async () => await Task.Yield();
            """));

        Assert.Equal(["HPA007"], ids);
    }

    [Fact]
    public async Task Async_LocalFunction_ReportsHpa007WithName()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public int Run()
                {
                    async Task<int> Inner() => await Task.FromResult(1);
                    return Inner().GetAwaiter().GetResult();
                }
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA007", diagnostic.Id);
        Assert.Contains("in 'Inner'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Async_AsyncVoidMethod_HintMentionsAsyncVoid()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public async void Fire(Task source) => await source;
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA007", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Fire'", message, StringComparison.Ordinal);
        Assert.Contains("async void", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Async_AsyncIAsyncEnumerableIterator_ReportsHpa007WithGenericHint()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public async IAsyncEnumerable<int> Stream()
                {
                    yield return 1;
                    await Task.Yield();
                }
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA007", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("in 'Stream'", message, StringComparison.Ordinal);
        Assert.Contains("keep async code outside the hot path", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Async_ValueTaskWithoutBuilder_HintSuggestsPoolingBuilder()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public async ValueTask Read(ValueTask source) => await source;
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA007", diagnostic.Id);
        Assert.Contains(
            "ValueTask still boxes the state machine on asynchronous completion; add [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]",
            diagnostic.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }
}
