using System.Globalization;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

namespace HotPathAllocationAnalyzer.Benchmarks;

/// <summary>
/// Confirms with the memory diagnoser that the patterns the analyzer flags really allocate and that the suggested
/// rewrites do not. Each pair mirrors one rule: closure (HPA001), boxing (HPA002), params (HPA003), LINQ (HPA004),
/// interpolation (HPA005) and enumerator boxing (HPA006).
/// </summary>
[MemoryDiagnoser]
public class AllocationBenchmarks
{
    private readonly float[] _buffer = new float[512];
    private readonly char[] _text = new char[32];
    private readonly List<float> _list = [.. Enumerable.Range(0, 512).Select(i => (float)i)];

    [Benchmark]
    public int ClosureCapture()
    {
        var threshold = 0.5f;
        return Array.FindIndex(_buffer, s => s > threshold);
    }

    [Benchmark]
    public int StaticLambda() => Array.FindIndex(_buffer, static s => s > 0.5f);

    [Benchmark]
    public int BoxedInterface() => Compare((IComparable<float>)1f, 2f);

    [Benchmark]
    public int GenericConstraint() => Compare(1f, 2f);

    [Benchmark]
    public float ParamsArray() => Max(1f, 2f, 3f);

    [Benchmark]
    public float SpanOverload() => Max([1f, 2f, 3f]);

    [Benchmark]
    public float Linq() => _buffer.Sum();

    [Benchmark]
    public float PlainLoop()
    {
        var sum = 0f;
        foreach (var s in _buffer)
        {
            sum += s;
        }

        return sum;
    }

    [Benchmark]
    public int Interpolation() => $"ch{_buffer.Length}".Length;

    [Benchmark]
    public int TryWrite() => _text.AsSpan().TryWrite(CultureInfo.InvariantCulture, $"ch{_buffer.Length}", out var written) ? written : 0;

    [Benchmark]
    public float InterfaceEnumerator() => SumEnumerable(_list);

    [Benchmark]
    public float StructEnumerator()
    {
        var sum = 0f;
        foreach (var s in _list)
        {
            sum += s;
        }

        return sum;
    }

    private static int Compare<T>(T value, float other) where T : IComparable<float> => value.CompareTo(other);

    private static int Compare(IComparable<float> value, float other) => value.CompareTo(other);

    private static float Max(params float[] values) => values.Max();

    private static float Max(ReadOnlySpan<float> values)
    {
        var max = float.MinValue;
        foreach (var v in values)
        {
            max = MathF.Max(max, v);
        }

        return max;
    }

    private static float SumEnumerable(IEnumerable<float> values)
    {
        var sum = 0f;
        foreach (var v in values)
        {
            sum += v;
        }

        return sum;
    }

    public static void Main(string[] args) => BenchmarkSwitcher.FromAssembly(typeof(AllocationBenchmarks).Assembly).Run(args);
}
