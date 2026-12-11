using System.Globalization;
using AudioLoopSample;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

/// <summary>
/// Ties the analyzer's verdict on samples/AudioLoopSample to the bytes the runtime actually allocates on the audio loop.
/// </summary>
[Collection("allocation-sensitive")]
public class SampleRuntimeAllocationTests
{
    private const string EditorConfig = """
        root = true

        [*.cs]
        hot_path_allocation.transitive = true
        """;

    // Same prefix as SampleGoldenTests: the sample relies on implicit usings for Math/MathF and LINQ.
    private const string ImplicitUsings = "using System; using System.Collections.Generic; using System.Linq; ";

    private const int SampleRate = 48_000;
    private const int Channels = 2;
    private const int BlockSize = 512;
    private const int Blocks = 200;

    /// <summary>
    /// Returns the bytes allocated on the calling thread by one run of <paramref name="body"/>, after <paramref name="warmup"/>
    /// has run twice to settle JIT tiering and a full GC has cleared earlier garbage. The counter is per thread, so this is exact
    /// only while no other work runs on this thread and the test collection is not parallelized.
    /// </summary>
    private static long Measure(Action warmup, Action body)
    {
        warmup();
        warmup();
        GC.Collect();
        GC.WaitForPendingFinalizers();

        var before = GC.GetAllocatedBytesForCurrentThread();
        body();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void ReadBlocks(ISampleProvider provider, float[] buffer, int blocks)
    {
        for (var block = 0; block < blocks; block++)
        {
            provider.Read(buffer, 0, buffer.Length);
        }
    }

    [Fact]
    public void SineProvider_Read_AllocatesZeroBytes()
    {
        var provider = new SineProvider(440f, SampleRate, Channels);
        var buffer = new float[BlockSize];

        var allocated = Measure(() => ReadBlocks(provider, buffer, Blocks), () => ReadBlocks(provider, buffer, Blocks));

        Assert.Equal(0L, allocated);
    }

    [Fact]
    public void EffectChain_Read_AllocatesZeroBytes()
    {
        var chain = new EffectChain<SoftClip>(new SineProvider(440f, SampleRate, Channels), new SoftClip(1.5f));
        var buffer = new float[BlockSize];

        var allocated = Measure(() => ReadBlocks(chain, buffer, Blocks), () => ReadBlocks(chain, buffer, Blocks));

        Assert.Equal(0L, allocated);
    }

    [Fact]
    public void NaiveMeterProvider_Read_Allocates()
    {
        var meter = new NaiveMeterProvider(new SineProvider(440f, SampleRate, Channels));
        var buffer = new float[BlockSize];

        var allocated = Measure(() => ReadBlocks(meter, buffer, 1), () => ReadBlocks(meter, buffer, 10));

        Assert.True(allocated > 0, $"NaiveMeterProvider.Read allocated {allocated} bytes; the sample documents it as allocating.");
    }

    [Fact]
    public async Task AnalyzerVerdictMatchesRuntime()
    {
        var source = ReadSampleWithoutNaiveMeter();

        var diagnostics = await AnalyzeAsync(ImplicitUsings + source, EditorConfig);

        Assert.Empty(diagnostics.Select(d => $"{d.Id}: {d.GetMessage(CultureInfo.InvariantCulture)}"));
    }

    /// <summary>
    /// Returns SampleProviders.cs with the NaiveMeterProvider class removed, so only the providers the sample claims are
    /// allocation-free remain. Asserts the hot members are still present so an empty or truncated file cannot pass.
    /// </summary>
    private static string ReadSampleWithoutNaiveMeter()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root, "samples", "AudioLoopSample", "SampleProviders.cs"));

        var marker = source.IndexOf("What not to do on an audio thread", StringComparison.Ordinal);
        Assert.True(marker >= 0, "NaiveMeterProvider doc comment not found in SampleProviders.cs.");
        var naiveStart = source.LastIndexOf("/// <summary>", marker, StringComparison.Ordinal);
        var clean = source[..naiveStart];

        Assert.Equal(2, clean.Split("[HotPath]", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("NaiveMeterProvider", clean, StringComparison.Ordinal);
        return clean;
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "hot-path-allocation-analyzer.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("Repository root (hot-path-allocation-analyzer.slnx) not found above " + AppContext.BaseDirectory);
    }
}

[CollectionDefinition("allocation-sensitive", DisableParallelization = true)]
public static class AllocationSensitiveTests
{
}
