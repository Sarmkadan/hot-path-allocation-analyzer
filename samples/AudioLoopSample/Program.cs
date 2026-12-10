using AudioLoopSample;

const int SampleRate = 48_000;
const int Channels = 2;

var chain = new EffectChain<SoftClip>(new SineProvider(440f, SampleRate, Channels), new SoftClip(1.5f)) { Volume = 0.8f };
var buffer = new float[512];

var before = GC.GetAllocatedBytesForCurrentThread();
var peak = 0f;
for (var block = 0; block < 1_000; block++)
{
    var read = chain.Read(buffer, 0, buffer.Length);
    for (var i = 0; i < read; i++)
    {
        peak = Math.Max(peak, Math.Abs(buffer[i]));
    }
}

var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
Console.WriteLine($"Rendered 1000 blocks, peak {peak:F3}, allocated {allocated} bytes on the audio loop.");
