using HotPathAllocation;

namespace AudioLoopSample;

/// <summary>Same shape as NAudio's ISampleProvider: the audio thread calls Read for every buffer.</summary>
public interface ISampleProvider
{
    int Channels { get; }

    int Read(float[] buffer, int offset, int count);
}

/// <summary>Generates a sine wave without allocating.</summary>
public sealed class SineProvider(float frequency, int sampleRate, int channels) : ISampleProvider
{
    private double _phase;

    public int Channels { get; } = channels;

    [HotPath]
    public int Read(float[] buffer, int offset, int count)
    {
        var step = 2 * Math.PI * frequency / sampleRate;
        for (var i = 0; i < count; i += Channels)
        {
            var value = (float)Math.Sin(_phase);
            for (var c = 0; c < Channels && i + c < count; c++)
            {
                buffer[offset + i + c] = value;
            }

            _phase += step;
        }

        return count;
    }
}

/// <summary>Per-sample effect applied by <see cref="EffectChain{TEffect}"/>.</summary>
public interface IEffect
{
    float Process(float sample);
}

public struct SoftClip(float drive) : IEffect
{
    public readonly float Process(float sample) => MathF.Tanh(sample * drive);
}

/// <summary>
/// Allocation-free volume + effect stage. The effect is a generic struct parameter, so calls to
/// <see cref="IEffect.Process"/> are constrained calls without boxing.
/// </summary>
public sealed class EffectChain<TEffect>(ISampleProvider source, TEffect effect) : ISampleProvider
    where TEffect : struct, IEffect
{
    private readonly TEffect _effect = effect;

    public float Volume { get; set; } = 1f;

    public int Channels => source.Channels;

    [HotPath]
    public int Read(float[] buffer, int offset, int count)
    {
        var read = source.Read(buffer, offset, count);
        var span = buffer.AsSpan(offset, read);
        for (var i = 0; i < span.Length; i++)
        {
            span[i] = _effect.Process(span[i] * Volume);
        }

        return read;
    }
}

/// <summary>
/// What not to do on an audio thread. Building this project shows HPA warnings for each hidden allocation:
/// a capturing lambda, LINQ, boxing through the interface, string formatting and a call into a helper that allocates.
/// </summary>
public sealed class NaiveMeterProvider(ISampleProvider source) : ISampleProvider
{
    public int Channels => source.Channels;

    public string LastLabel { get; private set; } = string.Empty;

    [HotPath]
    public int Read(float[] buffer, int offset, int count)
    {
        var read = source.Read(buffer, offset, count);
        var threshold = 0.5f;
        var loud = buffer.Skip(offset).Take(read).Count(s => s > threshold);
        buffer[offset] = Apply(new SoftClip(2f), buffer[offset]);
        LastLabel = $"{loud} loud samples";
        Log(read);
        return read;
    }

    private static float Apply(IEffect effect, float sample) => effect.Process(sample);

    private static void Log(int read) => Console.Out.Write(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} {1}", "read", read));
}
