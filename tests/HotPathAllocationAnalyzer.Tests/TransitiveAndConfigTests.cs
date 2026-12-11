using System.Globalization;
using Microsoft.CodeAnalysis;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

public class TransitiveAndConfigTests
{
    private const string Chain = """
        using System.Linq;
        using HotPathAllocation;

        public class Engine
        {
            [HotPath]
            public int Tick(int[] data) => Step(data);

            private int Step(int[] data) => Helper(data) + 1;

            private static int Helper(int[] data) => data.Sum();
        }
        """;

    private const string TransitiveOn = """
        root = true

        [*.cs]
        hot_path_allocation.transitive = true
        """;

    [Fact]
    public async Task Transitive_DisabledByDefault_NoHpa008()
    {
        Assert.Empty(await IdsAsync(Chain));
    }

    [Fact]
    public async Task Transitive_Enabled_ReportsCallChainAndKind()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Chain, TransitiveOn));

        Assert.Equal("HPA008", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Engine.Tick -> Engine.Step -> Engine.Helper", message, StringComparison.Ordinal);
        Assert.Contains("(LINQ)", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transitive_ReportsFirstAllocationInSourceOrder()
    {
        const string source = """
            using System.Linq;
            using HotPathAllocation;

            public class Engine
            {
                [HotPath]
                public int Tick(int[] d) => Helper(d);

                private static int Helper(int[] d)
                {
                    object o = d.Length;
                    return d.Sum() + o.GetHashCode();
                }
            }
            """;

        var diagnostic = Assert.Single(await AnalyzeAsync(source, TransitiveOn));

        Assert.Equal("HPA008", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("(boxing)", message, StringComparison.Ordinal);
        Assert.DoesNotContain("(LINQ)", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transitive_FollowsFirstCalleeInSourceOrder()
    {
        const string source = """
            using System.Linq;
            using HotPathAllocation;

            public class Engine
            {
                [HotPath]
                public int Tick(int[] d) => Helper(d);

                private static int Helper(int[] d)
                {
                    var a = First(d);
                    var b = Second(d);
                    return a + b;
                }

                private static int First(int[] d) => d.Sum();

                private static int Second(int[] d)
                {
                    object o = 1;
                    return (int)o;
                }
            }
            """;

        var diagnostic = Assert.Single(await AnalyzeAsync(source, TransitiveOn));

        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Engine.Helper -> Engine.First", message, StringComparison.Ordinal);
        Assert.Contains("(LINQ)", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transitive_MaxDepthLimitsTheWalk()
    {
        var config = TransitiveOn + "\nhot_path_allocation.max_depth = 1\n";

        Assert.Empty(await IdsAsync(Chain, config));
    }

    [Fact]
    public async Task Transitive_NoAllocImpliesTransitiveWithoutConfig()
    {
        var ids = await IdsAsync(Chain.Replace("[HotPath]", "[NoAlloc]", StringComparison.Ordinal));

        Assert.Equal(["HPA008"], ids);
    }

    [Fact]
    public async Task Transitive_AnnotatedCalleeIsCheckedOnItsOwnNotThroughCaller()
    {
        var source = Chain.Replace("private static int Helper", "[HotPath] private static int Helper", StringComparison.Ordinal);

        var ids = await IdsAsync(source, TransitiveOn);

        Assert.Equal(["HPA004"], ids);
    }

    [Fact]
    public async Task Transitive_RecursiveCleanMethods_TerminateWithoutReport()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            public class Recursion
            {
                [HotPath]
                public int Tick(int n) => Even(n) ? 1 : 0;

                private static bool Even(int n) => n == 0 || Odd(n - 1);

                private static bool Odd(int n) => n != 0 && Even(n - 1);
            }
            """, TransitiveOn);

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Transitive_PropertyGetterAndConstructor_AreFollowed()
    {
        var diagnostics = await AnalyzeAsync("""
            using HotPathAllocation;

            public class Meter
            {
                private readonly int _value;
                public Meter(int value) { object o = value; _value = (int)o; }
                public string Label => "v" + _value;

                [HotPath]
                public int Tick(int v) => new Meter(v).Label.Length;
            }
            """, TransitiveOn);

        var messages = diagnostics.Where(d => d.Id == "HPA008").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        Assert.Contains(messages, m => m.Contains("(boxing)", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("(string concatenation)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Transitive_PropertySetter_IsFollowed()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync("""
            using HotPathAllocation;

            public class Sensor
            {
                private int _l;
                private string _label = "";
                public int Level { get => _l; set { _l = value; _label = "L" + value; } }

                [HotPath]
                public void Update(int v) { Level = v; }
            }
            """, TransitiveOn));

        Assert.Equal("HPA008", diagnostic.Id);
        Assert.Contains("(string concatenation)", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transitive_CompoundAssignment_FollowsGetter()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync("""
            using HotPathAllocation;

            public class Counter
            {
                private int _l;
                public int Level { get { object o = _l; return (int)o; } set => _l = value; }

                [HotPath]
                public void Bump() { Level += 1; }
            }
            """, TransitiveOn));

        Assert.Equal("HPA008", diagnostic.Id);
        Assert.Contains("(boxing)", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transitive_UserDefinedOperator_IsFollowed()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync("""
            using HotPathAllocation;

            public struct Vec
            {
                public int X;
                public static Vec operator +(Vec a, Vec b) { object o = a.X; return b; }
            }

            public class Math2
            {
                [HotPath]
                public Vec Add(Vec a, Vec b) => a + b;
            }
            """, TransitiveOn));

        Assert.Equal("HPA008", diagnostic.Id);
        Assert.Contains("(boxing)", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transitive_ImplicitConversionOperator_IsFollowed()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync("""
            using System.Linq;
            using HotPathAllocation;

            public struct Meters
            {
                public int Value;
                public static implicit operator int(Meters m) => new[] { m.Value }.Sum();
            }

            public class Reader
            {
                [HotPath]
                public int Read(Meters m) => m;
            }
            """, TransitiveOn));

        Assert.Equal("HPA008", diagnostic.Id);
        Assert.Contains("(LINQ)", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transitive_BuiltInOperators_AreIgnored()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            public class Arith
            {
                [HotPath]
                public double Compute(int a, int b)
                {
                    var x = -a;
                    x++;
                    return (double)(x + b) * 2 - (long)a / b;
                }
            }
            """, TransitiveOn);

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Display_ConstructorAndGetter_AreReadable()
    {
        var diagnostics = await AnalyzeAsync("""
            using HotPathAllocation;

            public class Meter
            {
                private readonly int _value;
                public Meter(int value) { object o = value; _value = (int)o; }
                public string Label => "v" + _value;

                [HotPath]
                public int Tick(int v) => new Meter(v).Label.Length;
            }
            """, TransitiveOn);

        var messages = diagnostics.Where(d => d.Id == "HPA008").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        Assert.Contains(messages, m => m.Contains("'new Meter'", StringComparison.Ordinal) && m.Contains("Meter.Tick -> new Meter", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("'Meter.Label.get'", StringComparison.Ordinal));
        Assert.All(messages, m =>
        {
            Assert.DoesNotContain("..ctor", m, StringComparison.Ordinal);
            Assert.DoesNotContain("get_", m, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Display_CallInsideLambda_UsesEnclosingMember()
    {
        const string source = """
            using System;
            using System.Linq;
            using HotPathAllocation;

            public class Subject
            {
                [HotPath]
                public Func<int[], int> Make() => static d => Helper(d);

                private static int Helper(int[] d) => d.Sum();
            }
            """;

        var diagnostic = Assert.Single(await AnalyzeAsync(source, TransitiveOn));

        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("via Subject.Make -> Subject.Helper", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transitive_PartialMethodImplementedInAnotherFile_IsFollowed()
    {
        const string declaration = """
            using HotPathAllocation;

            public partial class Engine
            {
                [HotPath]
                public int Tick(int[] d) => Helper(d);

                private static partial int Helper(int[] d);
            }
            """;
        const string implementation = """
            public partial class Engine
            {
                private static partial int Helper(int[] d)
                {
                    object o = d.Length;
                    return (int)o;
                }
            }
            """;

        var diagnostic = Assert.Single(await AnalyzeAsync(declaration, TransitiveOn, additionalSources: [("Engine.Helper.cs", implementation)]));

        Assert.Equal("HPA008", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Engine.Tick -> Engine.Helper", message, StringComparison.Ordinal);
        Assert.Contains("(boxing)", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transitive_ExtensionMethodInSameCompilation_IsFollowed()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync("""
            using System.Linq;
            using HotPathAllocation;

            public static class Ext
            {
                public static int Total(this int[] d) => d.Sum();
            }

            public class Engine
            {
                [HotPath]
                public int Tick(int[] d) => d.Total();
            }
            """, TransitiveOn));

        Assert.Equal("HPA008", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Engine.Tick -> Ext.Total", message, StringComparison.Ordinal);
        Assert.Contains("(LINQ)", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transitive_VirtualCall_FollowsDeclaredMethodNotOverride()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            public class Worker
            {
                public virtual int Work(int[] d) => d.Length;
            }

            public class AllocatingWorker : Worker
            {
                public override int Work(int[] d) { object o = d.Length; return (int)o; }
            }

            public class Engine
            {
                [HotPath]
                public int Tick(Worker w, int[] d) => w.Work(d);
            }
            """, TransitiveOn);

        // Known limitation: the walker follows the declared Worker.Work only, so the allocating override is not seen.
        Assert.Empty(ids);
    }

    [Fact]
    public async Task Transitive_VirtualCall_ReportsWhenDeclaredMethodAllocates()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync("""
            using HotPathAllocation;

            public class Worker
            {
                public virtual int Work(int[] d) { object o = d.Length; return (int)o; }
            }

            public class Engine
            {
                [HotPath]
                public int Tick(Worker w, int[] d) => w.Work(d);
            }
            """, TransitiveOn));

        Assert.Equal("HPA008", diagnostic.Id);
        Assert.Contains("Engine.Tick -> Worker.Work", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transitive_InterfaceCall_IsNotFollowedToImplementation()
    {
        var ids = await IdsAsync("""
            using HotPathAllocation;

            public interface IWork
            {
                int Work(int[] d);
            }

            public class Impl : IWork
            {
                public int Work(int[] d) { object o = d.Length; return (int)o; }
            }

            public class Engine
            {
                [HotPath]
                public int Tick(IWork w, int[] d) => w.Work(d);
            }
            """, TransitiveOn);

        // Known limitation: an interface method has no body in the compilation, so implementations are not followed.
        Assert.Empty(ids);
    }

    [Fact]
    public async Task Transitive_SharedHelperFromTwoHotMethods_ReportsBoth()
    {
        var diagnostics = await AnalyzeAsync("""
            using HotPathAllocation;

            public class Shared
            {
                [HotPath]
                public int A(int[] d) => Helper(d);

                [HotPath]
                public int B(int[] d) => Helper(d) + 1;

                private static int Helper(int[] d) { object o = d.Length; return (int)o; }
            }
            """, TransitiveOn);

        var messages = diagnostics.Where(d => d.Id == "HPA008").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(2, messages.Count);
        Assert.Contains(messages, m => m.Contains("Shared.A -> Shared.Helper", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("Shared.B -> Shared.Helper", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Transitive_GenericCallee_IsAnalysedAsOriginalDefinition()
    {
        // Known limitation: GetCallee returns OriginalDefinition, so Wrap<T> is analysed once, generically, and the
        // result is shared by every instantiation. The T -> object conversion is reported even for Wrap<string>,
        // where nothing is boxed; allocations that exist only for specific type arguments are not modelled per instantiation.
        var diagnostics = await AnalyzeAsync("""
            using HotPathAllocation;

            public class Generic
            {
                [HotPath]
                public object RunValue(int v) => Wrap(v);

                [HotPath]
                public object RunReference(string s) => Wrap(s);

                private static object Wrap<T>(T value) => value;
            }
            """, TransitiveOn);

        var messages = diagnostics.Where(d => d.Id == "HPA008").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(2, messages.Count);
        Assert.Contains(messages, m => m.Contains("Generic.RunValue -> Generic.Wrap", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("Generic.RunReference -> Generic.Wrap", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Transitive_DeepChainOfSixteenHelpers_IsReportedAtClampedDepth()
    {
        var config = TransitiveOn + "\nhot_path_allocation.max_depth = 100\n";

        Assert.Equal(["HPA008"], await IdsAsync(LinearChain(16), config));
    }

    [Fact]
    public async Task Transitive_DeepChainBeyondClampedDepth_IsNotReported()
    {
        var config = TransitiveOn + "\nhot_path_allocation.max_depth = 100\n";

        Assert.Empty(await IdsAsync(LinearChain(17), config));
    }

    [Fact]
    public async Task Transitive_ValidMaxDepth_IsHonoured()
    {
        var config = TransitiveOn + "\nhot_path_allocation.max_depth = 5\n";

        Assert.Equal(["HPA008"], await IdsAsync(LinearChain(5), config));
        Assert.Empty(await IdsAsync(LinearChain(6), config));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-3")]
    public async Task Transitive_InvalidMaxDepth_FallsBackToDefaultOfFour(string value)
    {
        var config = TransitiveOn + $"\nhot_path_allocation.max_depth = {value}\n";

        Assert.Equal(["HPA008"], await IdsAsync(LinearChain(4), config));
        Assert.Empty(await IdsAsync(LinearChain(5), config));
    }

    /// <summary>
    /// Builds <c>Tick -> M1 -> M2 -> ... -> M{helpers}</c>, where the last helper allocates a boxed int.
    /// The allocation sits at depth <paramref name="helpers"/> from the hot method.
    /// </summary>
    private static string LinearChain(int helpers)
    {
        var members = Enumerable.Range(1, helpers).Select(i => i < helpers
            ? $"    private static int M{i}(int[] d) => M{i + 1}(d);"
            : $"    private static int M{i}(int[] d) {{ object o = d.Length; return (int)o; }}");

        var methods = string.Join(Environment.NewLine, members);
        return $$"""
            using HotPathAllocation;

            public class Deep
            {
                [HotPath]
                public int Tick(int[] d) => M1(d);

            {{methods}}
            }
            """;
    }

    [Fact]
    public async Task EditorConfig_SeverityOverride_IsApplied()
    {
        var config = """
            root = true

            [*.cs]
            dotnet_diagnostic.HPA002.severity = error
            dotnet_diagnostic.HPA004.severity = none
            """;

        var diagnostics = await AnalyzeAsync("""
            using System.Linq;
            using HotPathAllocation;

            public class C
            {
                [HotPath]
                public object Run(int[] d) => d.Sum();
            }
            """, config);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA002", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void Descriptors_AreUniqueAndCoverHpa001ToHpa008()
    {
        var ids = Descriptors.All.Select(d => d.Id).ToArray();

        Assert.Equal(Enumerable.Range(1, Descriptors.All.Length).Select(i => $"HPA00{i}"), ids);
        Assert.All(Descriptors.All, d => Assert.Equal(DiagnosticSeverity.Warning, d.DefaultSeverity));
    }
}
