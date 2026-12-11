using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit.Sdk;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

/// <summary>
/// Feeds the analyzer valid code and damaged copies of it. The analyzer runs on every keystroke in the IDE, so
/// no input may make a detector or the transitive walker throw (reported as AD0001).
/// </summary>
public class RobustnessTests
{
    private const string TransitiveConfig = """
        root = true

        [*.cs]
        hot_path_allocation.transitive = true
        """;

    private const int MutantsPerSource = 200;

    private const int TruncationStep = 7;

    /// <summary>Valid sources that together reach every detector and both transitive modes.</summary>
    private static readonly string[] Corpus =
    [
        // HPA001: captured locals, this, method groups (instance, static, local function), primary constructor.
        """
        using System;
        using HotPathAllocation;

        public class ClosureSubject
        {
            private int _gain = 2;

            private int Twice(int x) => x * 2;
            private static int Triple(int x) => x * 3;

            [HotPath]
            public Func<int, int> Capture(int offset) => x => x + offset;

            [HotPath]
            public Func<int, int> Gain() => x => x * _gain;

            [HotPath]
            public Func<int, int> Group() => Twice;

            [HotPath]
            public Func<int, int> StaticGroup() => Triple;

            [HotPath]
            public int Local(int factor)
            {
                int Scale(int x) => x * factor;
                Func<int, int> f = Scale;
                return f(3);
            }
        }
        """,
        // HPA002: boxing, struct receivers, string concatenation, constrained generic calls, Enum.HasFlag, generic callee.
        """
        using System;
        using HotPathAllocation;

        public struct Gain : IComparable<Gain>
        {
            public int Value;

            public int CompareTo(Gain other) => Value.CompareTo(other.Value);

            public override string ToString() => "g";
        }

        public struct Plain
        {
            public int A;
        }

        public enum Flags { None, A = 1, B = 2 }

        public class BoxingSubject
        {
            [HotPath]
            public object Box(float sample) => sample;

            [HotPath]
            public IComparable<Gain> AsInterface(Gain g) => g;

            [HotPath]
            public int Hash(Plain p) => p.GetHashCode();

            [HotPath]
            public string Label(Plain p) => "p" + p;

            [HotPath]
            public bool Has(Flags f) => f.HasFlag(Flags.A);

            [HotPath]
            public int Compare(Gain a, Gain b) => Constrained(a, b);

            [HotPath]
            public object RunValue(int v) => Wrap(v);

            [HotPath]
            public object RunReference(string s) => Wrap(s);

            private static int Constrained<T>(T a, T b) where T : IComparable<T> => a.CompareTo(b);

            private static object Wrap<T>(T value) => value;
        }
        """,
        // HPA003: expanded params arrays with and without span overloads, params span, constructors.
        """
        using System;
        using HotPathAllocation;

        public static class ParamsSubject
        {
            public static int Sum(params int[] values) => values.Length;

            public static int Sum(ReadOnlySpan<int> values) => values.Length;

            private static int Count(params ReadOnlySpan<int> values) => values.Length;

            [HotPath]
            public static int Run() => Sum(1, 2, 3) + Sum(1) + Count(4, 5) + Sum();
        }

        public sealed class Bag
        {
            public Bag(params int[] items) => Items = items;

            public int[] Items { get; }
        }

        public class BagFactory
        {
            [HotPath]
            public Bag Make() => new Bag(1, 2);
        }
        """,
        // HPA004: LINQ method syntax and query syntax.
        """
        using System.Linq;
        using HotPathAllocation;

        public class LinqSubject
        {
            [HotPath]
            public int Run(int[] data)
            {
                var a = data.Sum();
                var b = (from x in data where x > 0 select x).Count();
                var c = from x in data let y = x * 2 orderby y select y;
                return a + b + c.First();
            }

            [HotPath]
            public int Group(int[] data) => data.Where(x => x > 0).Select(x => x * 2).Count();
        }
        """,
        // HPA005: interpolation into TryWrite (int, class and ISpanFormattable holes), plain interpolation, concatenation.
        """
        using System;
        using HotPathAllocation;

        public sealed class Tag
        {
            public override string ToString() => "t";
        }

        public readonly struct Id : ISpanFormattable
        {
            public readonly int Value;

            public Id(int value) => Value = value;

            public string ToString(string? format, IFormatProvider? provider) => Value.ToString(provider);

            public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
                Value.TryFormat(destination, out charsWritten, format, provider);
        }

        public class InterpolationSubject
        {
            [HotPath]
            public bool Write(Span<char> buffer, int channel, out int written) => buffer.TryWrite($"ch{channel}", out written);

            [HotPath]
            public bool WriteTag(Span<char> buffer, Tag tag, Id id, out int written) => buffer.TryWrite($"t{tag}{id}", out written);

            [HotPath]
            public string Label(int channel) => $"ch{channel}" + "x";

            [HotPath]
            public string Append(string a)
            {
                var s = a;
                s += "x";
                return s;
            }
        }
        """,
        // HPA006: foreach over interfaces, arrays, lists and strings.
        """
        using System.Collections.Generic;
        using HotPathAllocation;

        public class EnumerationSubject
        {
            [HotPath]
            public int SumInterface(IEnumerable<int> items)
            {
                var total = 0;
                foreach (var item in items)
                {
                    total += item;
                }

                return total;
            }

            [HotPath]
            public int SumArray(int[] items)
            {
                var total = 0;
                foreach (var item in items)
                {
                    total += item;
                }

                return total;
            }

            [HotPath]
            public int SumList(List<int> items)
            {
                var total = 0;
                foreach (var item in items)
                {
                    total += item;
                }

                return total;
            }

            [HotPath]
            public string Text(string s)
            {
                var n = 0;
                foreach (var c in s)
                {
                    n += c;
                }

                return n.ToString();
            }
        }
        """,
        // HPA007: async methods (default and pooling builder), async lambda and async local function.
        """
        using System;
        using System.Runtime.CompilerServices;
        using System.Threading.Tasks;
        using HotPathAllocation;

        public class AsyncSubject
        {
            [HotPath]
            public async Task<int> Load(int id)
            {
                await Task.Delay(1);
                return id;
            }

            [HotPath]
            [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
            public async ValueTask<int> Pooled(int id)
            {
                await Task.Yield();
                return id;
            }

            [HotPath]
            public Func<Task<int>> Lambda(int id) => async () =>
            {
                await Task.Yield();
                return id;
            };

            [HotPath]
            public Task<int> Local(int id)
            {
                async Task<int> Inner()
                {
                    await Task.Yield();
                    return id;
                }

                return Inner();
            }
        }
        """,
        // Transitive: a three-level chain Tick -> Step -> Helper that ends in a property getter and a constructor.
        """
        using System.Linq;
        using HotPathAllocation;

        public class Meter
        {
            private int _value;

            public Meter(int value)
            {
                object o = value;
                _value = (int)o;
            }

            public string Label => "v" + _value;

            public int Level
            {
                get => _value;
                set => _value = value;
            }
        }

        public class Engine
        {
            [HotPath]
            public int Tick(int[] data) => Step(data);

            private int Step(int[] data) => Helper(data) + new Meter(data.Length).Label.Length;

            private static int Helper(int[] data) => data.Sum() + new Meter(1).Level;
        }
        """,
        // Transitive: calls into a partial method, a generic helper and an extension method in the same compilation.
        """
        using System.Linq;
        using HotPathAllocation;

        public static class Ext
        {
            public static int Total(this int[] d) => d.Sum();
        }

        public partial class Partial
        {
            [HotPath]
            public int Run(int[] d) => Helper(d) + Wrap(d.Length).GetHashCode() + d.Total();

            private static partial int Helper(int[] d);

            private static partial int Helper(int[] d)
            {
                object o = d.Length;
                return (int)o;
            }

            private static object Wrap<T>(T value) => value!;
        }
        """,
        // HPA001 through a primary constructor parameter captured by a lambda.
        """
        using System;
        using HotPathAllocation;

        public class Primary(int gain)
        {
            [HotPath]
            public Func<int, int> Make() => x => x * gain;
        }
        """,
    ];

    [Fact]
    public async Task Corpus_EverySourceCompiles()
    {
        Assert.True(Corpus.Length >= 8);
        foreach (var source in Corpus)
        {
            var document = CreateDocument(source, TransitiveConfig);
            var compilation = (await document.Project.GetCompilationAsync())!;
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToImmutableArray();
            Assert.True(errors.IsEmpty, "Corpus source does not compile: " + string.Join(Environment.NewLine, errors));
        }
    }

    [Fact]
    public async Task Harness_AnalyzerException_FailsTheTest()
    {
        var document = CreateDocument("public class Subject { }");

        await Assert.ThrowsAnyAsync<XunitException>(() =>
            RunAnalyzersAsync(document, ImmutableArray.Create<DiagnosticAnalyzer>(new ThrowingAnalyzer())));
    }

    [Fact]
    public async Task Fuzz_TruncatedSources_NeverCrash()
    {
        var cases = new List<(string Label, string Source)>();
        for (var index = 0; index < Corpus.Length; index++)
        {
            var source = Corpus[index];
            for (var cut = 0; cut < source.Length; cut += TruncationStep)
            {
                cases.Add(($"corpus[{index}] cut at {cut}", source[..cut]));
            }
        }

        var failures = await CrashesAsync(cases);
        Assert.True(failures.IsEmpty, Describe(cases.Count, failures));
    }

    [Fact]
    public async Task Fuzz_RandomDeletionsAndDuplications_NeverCrash()
    {
        var cases = new List<(string Label, string Source)>();
        for (var index = 0; index < Corpus.Length; index++)
        {
            cases.AddRange(Mutants(Corpus[index], index));
        }

        var failures = await CrashesAsync(cases);
        Assert.True(failures.IsEmpty, Describe(cases.Count, failures));
    }

    /// <summary>
    /// Deterministic mutants of one source: each one deletes a random 1-12 character span or duplicates a random line.
    /// Every source gets its own <see cref="Random"/> seeded with 12345, so a given mutant always has the same text.
    /// </summary>
    private static IEnumerable<(string Label, string Source)> Mutants(string source, int index)
    {
        var random = new Random(12345);
        var lines = source.Split('\n');
        for (var i = 0; i < MutantsPerSource; i++)
        {
            if (random.Next(2) == 0)
            {
                var length = random.Next(1, 13);
                var start = random.Next(0, source.Length - length + 1);
                yield return ($"corpus[{index}] mutant {i}: delete [{start}, {start + length})", source.Remove(start, length));
            }
            else
            {
                var line = random.Next(lines.Length);
                var duplicated = lines.Take(line + 1).Concat([lines[line]]).Concat(lines.Skip(line + 1));
                yield return ($"corpus[{index}] mutant {i}: duplicate line {line}", string.Join("\n", duplicated));
            }
        }
    }

    /// <summary>Analyzes every case that may not compile and returns the ones where an analyzer threw.</summary>
    private static async Task<ConcurrentBag<(string Label, string Source, string Message)>> CrashesAsync(IReadOnlyList<(string Label, string Source)> cases)
    {
        var failures = new ConcurrentBag<(string Label, string Source, string Message)>();
        await Parallel.ForEachAsync(cases, async (item, _) =>
        {
            try
            {
                await AnalyzeAllowingCompileErrorsAsync(item.Source, TransitiveConfig);
            }
            catch (XunitException exception)
            {
                failures.Add((item.Label, item.Source, exception.Message));
            }
        });

        return failures;
    }

    private static string Describe(int total, ConcurrentBag<(string Label, string Source, string Message)> failures)
    {
        var first = failures.OrderBy(f => f.Label, StringComparer.Ordinal).FirstOrDefault();
        return $"{failures.Count} of {total} inputs made the analyzer throw. First: {first.Label}{Environment.NewLine}{first.Message}{Environment.NewLine}Input:{Environment.NewLine}{first.Source}";
    }

    // The RS rules that police shipped analyzers (release tracking, extended rules, RS1038/RS1041 on Workspaces) do not apply
    // to this test-only analyzer, which exists solely to throw.
#pragma warning disable RS1036, RS1038, RS1041, RS2008
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class ThrowingAnalyzer : DiagnosticAnalyzer
    {
        private static readonly DiagnosticDescriptor s_rule = new("TST001", "Throws", "Throws", "Test", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(s_rule);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSyntaxTreeAction(_ => throw new InvalidOperationException("boom from analyzer"));
        }
    }
#pragma warning restore RS1036, RS1038, RS1041, RS2008
}
